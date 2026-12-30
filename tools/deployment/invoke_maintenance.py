#!/usr/bin/env python3
"""Run one database maintenance command through the in-VPC maintenance Lambda.

The database admits 5432 only from the API Lambda's security group, so a GitHub-hosted
runner has no route to it. This script is the sanctioned replacement for the old
`dotnet run ... dbcheck` steps in the release workflows: it invokes the deployed function
with one allowlisted command and reads the contract JSON it returns.

Exit codes mirror DbMaintenance so existing workflow branches keep their meaning:
  0  success
  1  the command failed, or the schema is incompatible
  2  invalid usage (the function refused the command)
  3  no database session was established, so no schema was compared
  4  the function refused before comparing anything (another run holds the deployment lock)

An invocation that produces no result — the function is missing, the grant is denied, the CLI
or the transport fails, or the response is unreadable — also exits 3: nothing was compared.
The release workflow branches on 3 with "not schema drift"; mapping such a failure to 1 would
tell the operator to run migrations for an infrastructure problem.

The function's refusal semantics are untouched: the CLI still refuses to run inside Lambda,
and only an explicit invocation of the allowlisted maintenance function runs a command.
"""

from __future__ import annotations

import argparse
import json
import os
import subprocess
import sys
import tempfile

DEFAULT_REGION = "us-east-2"

#: maintenance.yaml's Timeout default: the handler cannot run longer, so the caller must outwait it.
#: A shorter read timeout reported failure while a valid migration kept running.
FUNCTION_TIMEOUT_SECONDS = 900
CLI_READ_TIMEOUT_SECONDS = FUNCTION_TIMEOUT_SECONDS + 60


def caller_context(environment: dict | None = None) -> str:
    """Describe the caller for the audit row.

    This value is an untrusted claim supplied by whoever invokes the function; the function
    sanitizes and bounds it, and records the trusted target ARN separately. CloudTrail is the
    authoritative caller record.
    """
    environment = os.environ if environment is None else environment
    repository = (environment.get("GITHUB_REPOSITORY") or "").strip()
    if not repository:
        return "local-cli"
    workflow = (environment.get("GITHUB_WORKFLOW") or "").strip() or "unknown-workflow"
    job = (environment.get("GITHUB_JOB") or "").strip() or "unknown-job"
    run_id = (environment.get("GITHUB_RUN_ID") or "").strip() or "unknown-run"
    actor = (environment.get("GITHUB_ACTOR") or "").strip() or "unknown-actor"
    return f"github: {repository}: {workflow}/{job}: run {run_id}: actor {actor}"


def _invoke(function: str, command: str, region: str) -> tuple[dict, list[str]]:
    """Invoke the function and return (response payload, diagnostic lines)."""
    payload = json.dumps({"command": command, "RequestedBy": caller_context()})
    with tempfile.NamedTemporaryFile("w", suffix=".json", delete=False) as handle:
        response_path = handle.name
    try:
        try:
            invocation = subprocess.run(
                [
                    "aws", "lambda", "invoke",
                    "--function-name", function,
                    "--region", region,
                    "--cli-binary-format", "raw-in-base64-out",
                    "--cli-read-timeout", str(CLI_READ_TIMEOUT_SECONDS),
                    "--payload", payload,
                    "--output", "json",
                    response_path,
                ],
                capture_output=True,
                text=True,
                check=False,
            )
        except OSError as error:
            # No CLI, or a sandbox that cannot exec it: there is no result, so no schema statement.
            return {}, [f"the AWS CLI could not be run ({type(error).__name__})"]
        if invocation.returncode != 0:
            return {}, [invocation.stderr.strip() or "aws lambda invoke failed"]
        try:
            with open(response_path, encoding="utf-8") as handle:
                payload_text = handle.read()
        except OSError as error:
            return {}, [f"the invocation response could not be read ({type(error).__name__})"]
        try:
            metadata = json.loads(invocation.stdout or "{}")
        except ValueError:
            return {}, ["the invocation metadata could not be read"]
        if not isinstance(metadata, dict):
            return {}, ["the invocation metadata was not an object"]
        if metadata.get("FunctionError"):
            return {}, [f"the function raised {metadata['FunctionError']}"]
        if not payload_text.strip():
            return {}, ["the function returned an empty response"]
        try:
            return json.loads(payload_text), []
        except ValueError:
            return {}, ["the function returned a response that is not JSON"]
    finally:
        try:
            os.unlink(response_path)
        except OSError:
            pass


#: DbMaintenance's exit code for "no session was opened, so no schema was compared". A failed
#: invocation means exactly that, so it must reach the workflow's connectivity branch rather than
#: the drift branch, which sends the operator to the migration workflow for an infrastructure fault.
NO_SESSION_EXIT_CODE = 3

#: The function refused before running anything because another invocation holds the deployment lock.
#: It is neither a schema verdict (1) nor a connectivity failure (3): the caller retries later.
BUSY_LOCK_EXIT_CODE = 4

NOT_DRIFT = "No schema was compared; this is not schema drift."


def _no_result(diagnostics: list[str], reason: str) -> tuple[int, list[str]]:
    """No usable result means no schema was compared, so it can never be drift."""
    return NO_SESSION_EXIT_CODE, [*(diagnostics or [reason]), NOT_DRIFT]


def translate(response: dict | None, diagnostics: list[str], command: str) -> tuple[int, list[str]]:
    """Map one invocation's result to (exit code, lines to print)."""
    if not response:
        return _no_result(diagnostics, "the maintenance function returned no result")
    if not isinstance(response, dict):
        return _no_result(diagnostics, "the maintenance function returned a response that is not an object")
    if str(response.get("Command") or "") != command:
        # A result for another command proves nothing about this one, whatever its exit code says.
        return _no_result(diagnostics, "the maintenance function answered for a different command")
    exit_code = response.get("ExitCode")
    if isinstance(exit_code, bool) or not isinstance(exit_code, int):
        # bool is an int in Python: `{"ExitCode": false}` must not read as success.
        return _no_result(diagnostics, "the maintenance function returned no usable exit code")

    output = str(response.get("Output") or "").strip()
    error = str(response.get("Error") or "").strip()
    lines = [line for line in (output, error) if line]
    if response.get("AuditError"):
        lines.append(f"The run was not audited ({response['AuditError']}).")
    if exit_code != 0:
        lines.insert(0, f"Maintenance command '{command}' exited {exit_code}.")
    if exit_code == BUSY_LOCK_EXIT_CODE:
        lines.append(
            "Another maintenance run holds the deployment advisory lock; wait for it to finish and retry. "
            "Nothing was executed and no schema was compared."
        )
    if exit_code in (0, 1, 2, 3, BUSY_LOCK_EXIT_CODE):
        return exit_code, lines
    return NO_SESSION_EXIT_CODE, [
        *lines,
        f"The maintenance function returned exit code {exit_code}, which this helper cannot "
        f"interpret, so no schema result is available. {NOT_DRIFT}",
    ]


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--command", required=True, choices=("dbcheck", "migrate", "seed"))
    parser.add_argument(
        "--function",
        default=os.environ.get("DB_MAINTENANCE_FUNCTION", "musclecuties-db-maintenance"),
        help="Lambda function name (default: $DB_MAINTENANCE_FUNCTION or musclecuties-db-maintenance)",
    )
    parser.add_argument(
        "--region",
        default=os.environ.get("AWS_REGION", os.environ.get("AWS_DEFAULT_REGION", DEFAULT_REGION)),
    )
    args = parser.parse_args(argv)

    response, diagnostics = _invoke(args.function, args.command, args.region)
    exit_code, lines = translate(response, diagnostics, args.command)
    stream = sys.stdout if exit_code == 0 else sys.stderr
    for line in lines:
        print(line, file=stream)
    return exit_code


if __name__ == "__main__":
    raise SystemExit(main())
