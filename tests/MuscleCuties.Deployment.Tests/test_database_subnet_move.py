"""Pins the subnet cutover plan.

The instance cannot be moved in place, so the private group only becomes real through a
point-in-time restore. The plan must refuse a no-op, target the exported group and security
group, and restore with public access off. The tool must not carry a delete or an alias move.
"""

import importlib.util
import io
import json
import pathlib
import unittest
from unittest import mock


ROOT = pathlib.Path(__file__).resolve().parents[2]
PRIVATE_GROUP = "musclecuties-staging-private-db-subnets"
SECURITY_GROUP = "sg-09b215dfd1d40dd47"


def load_tool():
    path = ROOT / "tools" / "deployment" / "move_database_to_private_subnets.py"
    spec = importlib.util.spec_from_file_location("move_database_to_private_subnets", path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


class SubnetMoveTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.tool = load_tool()
        cls.outputs = {
            "PrivateDbSubnetGroupName": PRIVATE_GROUP,
            "DbSecurityGroupId": SECURITY_GROUP,
        }

    def _instance(self, group="default-vpc-02c2c07f0bf07f145"):
        return {
            "DBInstanceIdentifier": "musclecuties-staging-db",
            "DBSubnetGroup": {"DBSubnetGroupName": group},
            "VpcSecurityGroups": [{"VpcSecurityGroupId": SECURITY_GROUP, "Status": "active"}],
            "DBInstanceClass": "db.t4g.micro",
            "Engine": "postgres",
            "EngineVersion": "17.5",
            "AllocatedStorage": 20,
            "StorageType": "gp2",
        }

    def test_the_plan_restores_into_the_exported_private_group(self):
        plan = self.tool.plan_restore(self._instance(), self.outputs, "musclecuties-staging-db-private")

        self.assertEqual(PRIVATE_GROUP, plan["target_subnet_group"])
        self.assertEqual(SECURITY_GROUP, plan["target_security_group"])
        self.assertEqual("default-vpc-02c2c07f0bf07f145", plan["source_subnet_group"])

    def test_the_restore_is_point_in_time_and_never_public(self):
        plan = self.tool.plan_restore(self._instance(), self.outputs, "musclecuties-staging-db-private")
        arguments = self.tool.restore_arguments(plan)
        rendered = " ".join(arguments)

        self.assertIn("--no-publicly-accessible", arguments)
        self.assertNotIn("--publicly-accessible", arguments)
        self.assertIn("--use-latest-restorable-time", arguments)
        self.assertIn(PRIVATE_GROUP, arguments)
        self.assertIn(SECURITY_GROUP, arguments)
        # The tool creates; deleting or repointing is an explicit owner step elsewhere.
        self.assertNotIn("delete-db-instance", rendered)
        self.assertNotIn("update-alias", rendered)

    def test_an_instance_already_on_the_private_group_is_not_restored(self):
        with self.assertRaises(SystemExit):
            self.tool.plan_restore(
                self._instance(group=PRIVATE_GROUP), self.outputs, "musclecuties-staging-db-private"
            )

    def test_the_target_must_differ_from_the_source(self):
        with self.assertRaises(SystemExit):
            self.tool.plan_restore(
                self._instance(), self.outputs, "musclecuties-staging-db"
            )

    def test_only_rds_saying_the_instance_is_absent_counts_as_missing(self):
        # A credential or transport failure used to read as "the source instance does not exist".
        with mock.patch.object(
            self.tool,
            "_aws",
            side_effect=self.tool.CutoverError(
                "An error occurred (AccessDeniedException) when calling the DescribeDBInstances operation"
            ),
        ):
            with self.assertRaises(self.tool.CutoverError):
                self.tool.load_instance("musclecuties-staging-db", "us-east-2")

        with mock.patch.object(
            self.tool,
            "_aws",
            side_effect=self.tool.CutoverError(
                "An error occurred (DBInstanceNotFound) when calling the DescribeDBInstances operation"
            ),
        ):
            self.assertEqual({}, self.tool.load_instance("musclecuties-staging-db", "us-east-2"))

    def test_the_apply_report_reads_the_source_status_instead_of_assuming_it(self):
        restored = {
            "DBInstanceIdentifier": "musclecuties-staging-db-private",
            "DBSubnetGroup": {"DBSubnetGroupName": PRIVATE_GROUP},
            "Endpoint": {"Address": "db.example.internal"},
            "PubliclyAccessible": False,
        }
        source = self._instance()
        source["DBInstanceStatus"] = "stopped"

        with mock.patch.object(self.tool, "load_outputs", return_value=self.outputs), mock.patch.object(
            self.tool, "load_instance", side_effect=[source, {}, source]
        ), mock.patch.object(
            self.tool, "wait_until_available", return_value=restored
        ), mock.patch.object(
            self.tool, "_aws"
        ) as restore, mock.patch("sys.stdout", new_callable=io.StringIO) as stdout:
            code = self.tool.main(["apply", "--confirm"])

        self.assertEqual(0, code)
        restore.assert_called_once()
        report = stdout.getvalue()
        summary = json.loads(report[report.rfind("\n{") + 1 :])
        self.assertEqual("stopped", summary["source_instance_status"])
        self.assertEqual("db.example.internal", summary["endpoint"])
        self.assertNotIn("source_instance_still_running", report)


if __name__ == "__main__":
    unittest.main()
