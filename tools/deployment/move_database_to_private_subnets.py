#!/usr/bin/env python3
"""Restore the staging database into the network stack's no-route subnet group.

The instance cannot be moved in place: RDS refuses to change an instance's subnet group
within the same VPC, refuses to edit the VPC's default group, and CloudFormation treats
DBSubnetGroupName as replacement-required. The supported route is a point-in-time restore
into a new instance pointed at the exported private group, which changes the endpoint and
loses writes made after the restore point.

This tool only creates the restored instance. It never deletes the source instance and never
moves traffic: cutting the API and maintenance function over to the new endpoint is a separate,
explicit step (secrets, then the stacks that resolve them).

  python3 tools/deployment/move_database_to_private_subnets.py plan
  python3 tools/deployment/move_database_to_private_subnets.py apply --confirm
"""

from __future__ import annotations

import argparse
import json
import os
import subprocess
import sys
import time

DEFAULT_REGION = "us-east-2"
DEFAULT_SOURCE = "musclecuties-staging-db"
DEFAULT_TARGET = "musclecuties-staging-db-private"
NETWORK_STACK = "MuscleCuties-Network"


class CutoverError(Exception):
    """The restore plan is not safe or not applicable."""


def _aws(arguments: list[str], region: str) -> dict:
    region_args = [] if "--region" in arguments else ["--region", region]
    completed = subprocess.run(
        ["aws", *arguments, *region_args, "--output", "json"],
        capture_output=True,
        text=True,
        check=False,
    )
    if completed.returncode != 0:
        raise CutoverError((completed.stderr or "").strip() or "aws command failed")
    try:
        return json.loads(completed.stdout or "{}")
    except ValueError as error:
        raise CutoverError(f"aws returned unreadable JSON: {error}") from error


def load_outputs(region: str) -> dict:
    """Read the network stack's exported private group and security group."""
    stacks = _aws(["cloudformation", "describe-stacks", "--stack-name", NETWORK_STACK], region)
    outputs = {
        entry["OutputKey"]: entry["OutputValue"]
        for entry in stacks["Stacks"][0].get("Outputs", [])
    }
    for key in ("PrivateDbSubnetGroupName", "DbSecurityGroupId"):
        if not outputs.get(key):
            raise CutoverError(f"{NETWORK_STACK} does not export {key}")
    return outputs


def load_instance(identifier: str, region: str) -> dict:
    """Return the instance, or {} only when RDS itself says it does not exist.

    Any other failure (credentials, region, transport) is raised: treating it as an absent
    instance would report a permission problem as "the source database does not exist".
    """
    try:
        described = _aws(["rds", "describe-db-instances", "--db-instance-identifier", identifier], region)
    except CutoverError as error:
        if "DBInstanceNotFound" in str(error):
            return {}
        raise
    instances = described.get("DBInstances") or []
    return instances[0] if instances else {}


def plan_restore(instance: dict, outputs: dict, target_identifier: str) -> dict:
    """Describe the restore, refusing a no-op and a target that is not new."""
    if not instance:
        raise CutoverError("the source instance does not exist")

    source_identifier = instance["DBInstanceIdentifier"]
    source_group = instance["DBSubnetGroup"]["DBSubnetGroupName"]
    private_group = outputs["PrivateDbSubnetGroupName"]

    if source_group == private_group:
        raise SystemExit(
            f"{source_identifier} is already in {private_group}; no restore is needed"
        )
    if target_identifier == source_identifier:
        raise SystemExit("the restored instance must have its own identifier")

    return {
        "source_identifier": source_identifier,
        "target_identifier": target_identifier,
        "source_subnet_group": source_group,
        "target_subnet_group": private_group,
        "target_security_group": outputs["DbSecurityGroupId"],
        "instance_class": instance["DBInstanceClass"],
        "engine": instance["Engine"],
        "engine_version": instance["EngineVersion"],
        "allocated_storage": instance["AllocatedStorage"],
        "storage_type": instance["StorageType"],
        "availability_zone": instance.get("AvailabilityZone"),
    }


def restore_arguments(plan: dict, region: str = DEFAULT_REGION) -> list[str]:
    """The restore command. Creates a new instance; deletion and traffic are separate steps."""
    arguments = [
        "rds",
        "restore-db-instance-to-point-in-time",
        "--source-db-instance-identifier",
        plan["source_identifier"],
        "--target-db-instance-identifier",
        plan["target_identifier"],
        "--db-instance-class",
        plan["instance_class"],
        "--db-subnet-group-name",
        plan["target_subnet_group"],
        "--vpc-security-group-ids",
        plan["target_security_group"],
        "--use-latest-restorable-time",
        "--no-publicly-accessible",
        "--region",
        region,
    ]
    if plan.get("availability_zone"):
        arguments.extend(["--availability-zone", plan["availability_zone"]])
    return arguments


def wait_until_available(identifier: str, region: str, timeout_seconds: int = 5400) -> dict:
    deadline = time.monotonic() + timeout_seconds
    while True:
        instance = load_instance(identifier, region)
        status = instance.get("DBInstanceStatus")
        if status == "available":
            return instance
        if status in ("failed", "incompatible-parameters", "incompatible-network"):
            raise CutoverError(f"{identifier} reached {status}")
        if time.monotonic() >= deadline:
            raise CutoverError(
                f"{identifier} was still {status or 'unknown'} after {timeout_seconds}s"
            )
        time.sleep(15)


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("action", choices=("plan", "apply"))
    parser.add_argument("--confirm", action="store_true", help="required with apply")
    parser.add_argument("--source", default=DEFAULT_SOURCE)
    parser.add_argument("--target", default=DEFAULT_TARGET)
    parser.add_argument(
        "--region",
        default=os.environ.get("AWS_REGION", DEFAULT_REGION),
    )
    args = parser.parse_args(argv)

    region = args.region
    try:
        outputs = load_outputs(region)
        instance = load_instance(args.source, region)
        plan = plan_restore(instance, outputs, args.target)

        if args.action == "plan":
            print(json.dumps(plan, indent=2))
            return 0

        if not args.confirm:
            print("apply creates a new database instance; pass --confirm to proceed", file=sys.stderr)
            return 2

        if load_instance(args.target, region):
            raise CutoverError(f"{args.target} already exists; refusing to restore over it")

        print(json.dumps(plan, indent=2))
        _aws(restore_arguments(plan, region), region)
        restored = wait_until_available(args.target, region)
        endpoint = (restored.get("Endpoint") or {}).get("Address")
        # Read back rather than assume: the source is retained, and its actual status is what an
        # operator acts on before decommissioning it.
        source = load_instance(args.source, region)
        print(
            json.dumps(
                {
                    "target_identifier": args.target,
                    "endpoint": endpoint,
                    "subnet_group": (restored.get("DBSubnetGroup") or {}).get("DBSubnetGroupName"),
                    "publicly_accessible": restored.get("PubliclyAccessible"),
                    "source_identifier": args.source,
                    "source_instance_status": (source or {}).get("DBInstanceStatus", "unknown"),
                },
                indent=2,
            )
        )
        return 0
    except (CutoverError, SystemExit) as error:
        print(f"subnet restore refused or failed: {error}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
