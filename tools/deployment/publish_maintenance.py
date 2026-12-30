#!/usr/bin/env python3
"""Inspect and publish the in-VPC database maintenance function.

The release preflight is only meaningful when the function runs the candidate release's own
model. Invoking whatever binary the environment happened to hold proved that *some* build was
compatible with the database, not this one. This helper packages nothing; it inspects the zip
the build produced and updates the deployed function from it, waiting until Lambda reports the
same CodeSha256 so the caller can invoke it knowing which model it compares.

Exit codes:
  0  the package is valid and (for publish) the deployed digest matches
  1  the package is invalid, or the function never reported the candidate digest
  2  invalid usage
"""

from __future__ import annotations

import argparse
import base64
import hashlib
import json
import math
import os
import subprocess
import sys
import time
import zipfile

DEFAULT_REGION = "us-east-2"
DEFAULT_FUNCTION = "musclecuties-db-maintenance"

#: A deployable package must carry the handler assembly, its runtime configuration and the
#: RDS root bundle the function uses under SSL Mode=VerifyFull.
REQUIRED_ENTRIES = (
    "MuscleCuties.DbMaintenance.Lambda.dll",
    "MuscleCuties.DbMaintenance.Lambda.runtimeconfig.json",
    "certs/global-bundle.pem",
)

#: Private material must never ship in a Lambda package.
FORBIDDEN_SUFFIXES = (".key", ".pfx", ".p12")
FORBIDDEN_NAMES = ("server.key", "private.key", "private.pem")


class PackageError(SystemExit):
    """The package cannot be deployed as the maintenance candidate."""


def _is_symlink(info: zipfile.ZipInfo) -> bool:
    return (info.external_attr >> 16) & 0o170000 == 0o120000


def inspect_zip(zip_path: str) -> dict:
    """Return the digest Lambda will compare and refuse a package that cannot run."""
    if not os.path.isfile(zip_path):
        raise PackageError(f"package not found: {zip_path}")

    digest = hashlib.sha256()
    with open(zip_path, "rb") as handle:
        for chunk in iter(lambda: handle.read(1024 * 1024), b""):
            digest.update(chunk)
    raw_digest = digest.digest()

    try:
        with zipfile.ZipFile(zip_path) as archive:
            infos = archive.infolist()
            names = {info.filename for info in infos}
            missing = [entry for entry in REQUIRED_ENTRIES if entry not in names]
            if missing:
                raise PackageError(
                    "package is missing required entries: " + ", ".join(missing)
                )
            for info in infos:
                if _is_symlink(info):
                    raise PackageError(f"package contains a symlink: {info.filename}")
                base = info.filename.rsplit("/", 1)[-1].lower()
                if base in FORBIDDEN_NAMES or base.endswith(FORBIDDEN_SUFFIXES):
                    raise PackageError(
                        f"package contains private key material: {info.filename}"
                    )
    except zipfile.BadZipFile as error:
        raise PackageError(f"package is not a zip archive: {error}") from error

    return {
        "zip_path": os.path.abspath(zip_path),
        "zip_bytes": os.path.getsize(zip_path),
        "zip_sha256": raw_digest.hex(),
        # Lambda reports CodeSha256 as base64 of the raw SHA-256 digest.
        "zip_sha256_base64": base64.b64encode(raw_digest).decode("ascii"),
    }


def _aws(arguments: list[str], region: str) -> subprocess.CompletedProcess:
    return subprocess.run(
        ["aws", *arguments, "--region", region, "--output", "json"],
        capture_output=True,
        text=True,
        check=False,
    )


def publish(zip_path: str, function: str, region: str, timeout_seconds: float) -> int:
    """Update the function from the local package and wait for the digest to match."""
    info = inspect_zip(zip_path)
    expected = info["zip_sha256_base64"]
    print(
        json.dumps(
            {
                "function": function,
                "zip_sha256": info["zip_sha256"],
                "zip_sha256_base64": expected,
                "zip_bytes": info["zip_bytes"],
            }
        ),
        file=sys.stderr,
    )

    update = _aws(
        [
            "lambda",
            "update-function-code",
            "--function-name",
            function,
            "--zip-file",
            f"fileb://{info['zip_path']}",
        ],
        region,
    )
    if update.returncode != 0:
        print(
            f"the maintenance function could not be updated: {(update.stderr or '').strip()}",
            file=sys.stderr,
        )
        return 1

    deadline = time.monotonic() + timeout_seconds
    last_status = None
    while True:
        inspection = _aws(
            ["lambda", "get-function-configuration", "--function-name", function], region
        )
        if inspection.returncode == 0:
            try:
                configuration = json.loads(inspection.stdout or "{}")
            except ValueError:
                configuration = {}
            if isinstance(configuration, dict):
                last_status = configuration.get("LastUpdateStatus")
                if last_status == "Failed":
                    # A rejected update keeps the old digest, so waiting for the deadline would report a
                    # timeout instead of Lambda's own reason.
                    reason = configuration.get("LastUpdateStatusReason") or "no reason reported"
                    print(
                        f"the maintenance function rejected the candidate package ({reason}); "
                        f"the preflight must not run another build's model.",
                        file=sys.stderr,
                    )
                    return 1
                if (
                    configuration.get("CodeSha256") == expected
                    and last_status in (None, "Successful")
                ):
                    print(
                        f"maintenance function {function} now serves the candidate package "
                        f"({expected})."
                    )
                    return 0
        if time.monotonic() >= deadline:
            print(
                f"the maintenance function did not report the candidate digest before the "
                f"timeout (last status: {last_status}). The preflight must not run another "
                f"build's model.",
                file=sys.stderr,
            )
            return 1
        time.sleep(2)


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    subparsers = parser.add_subparsers(dest="action", required=True)

    inspect_parser = subparsers.add_parser("inspect", help="validate a maintenance package")
    inspect_parser.add_argument("--zip", required=True)

    publish_parser = subparsers.add_parser("publish", help="update and verify the function")
    publish_parser.add_argument("--zip", required=True)
    publish_parser.add_argument(
        "--function",
        default=os.environ.get("DB_MAINTENANCE_FUNCTION", DEFAULT_FUNCTION),
    )
    publish_parser.add_argument(
        "--region",
        default=os.environ.get(
            "AWS_REGION", os.environ.get("AWS_DEFAULT_REGION", DEFAULT_REGION)
        ),
    )
    publish_parser.add_argument(
        "--timeout",
        default=os.environ.get("MAINTENANCE_PUBLISH_TIMEOUT_SECONDS", "300"),
    )

    args = parser.parse_args(argv)

    if args.action == "inspect":
        try:
            print(json.dumps(inspect_zip(args.zip)))
            return 0
        except PackageError as error:
            print(f"invalid maintenance package: {error}", file=sys.stderr)
            return 1

    try:
        timeout_seconds = float(args.timeout)
    except ValueError:
        print(f"--timeout is not a number: {args.timeout}", file=sys.stderr)
        return 2
    if not math.isfinite(timeout_seconds) or timeout_seconds < 0:
        print(f"--timeout must be a non-negative finite number: {args.timeout}", file=sys.stderr)
        return 2

    try:
        return publish(args.zip, args.function, args.region, timeout_seconds)
    except PackageError as error:
        print(f"invalid maintenance package: {error}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
