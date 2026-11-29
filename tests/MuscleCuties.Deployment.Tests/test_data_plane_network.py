"""Pins the data plane to Lambda-only access.

The database used to be publicly accessible and its security group admitted a single
operator CIDR so a workstation or GitHub-hosted runner could run DbMaintenance. The
network now lives in its own stack; these tests keep the door from coming back: no
internet route, no public endpoint, and one ingress source, the backend Lambda's group.
"""

import re
import unittest
from pathlib import Path


class DataPlaneNetworkTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        template_dir = Path(__file__).resolve().parents[2] / "infra" / "cloudformation"
        cls.network_text = (template_dir / "network.yaml").read_text(encoding="utf-8")
        cls.data_text = (template_dir / "data.yaml").read_text(encoding="utf-8")
        cls.app_text = (template_dir / "app.yaml").read_text(encoding="utf-8")

    def _resource_block(self, text, logical_id):
        """Return the text of one top-level resource, up to the next sibling."""
        marker = f"\n  {logical_id}:"
        self.assertIn(marker, text)
        body = text.split(marker, 1)[1]
        sibling = re.search(r"\n  (?=\S)", body)
        return body[: sibling.start()] if sibling else body

    def test_database_is_not_publicly_accessible(self):
        postgres = self._resource_block(self.data_text, "Postgres")
        self.assertIn("PubliclyAccessible: false", postgres)
        self.assertNotIn("PubliclyAccessible: true", self.data_text)

    def test_database_uses_the_private_network_by_export(self):
        postgres = self._resource_block(self.data_text, "Postgres")
        self.assertIn("- !ImportValue MuscleCuties-DbSecurityGroupId", postgres)
        # RDS refuses to move an existing instance to another subnet group in the same VPC
        # (InvalidVPCNetworkStateFault), so the group is a parameter. Since the 2026-11-27
        # point-in-time restore the live instance is the restored one, and its default is the
        # exported private group rather than the default VPC group it could never leave in place.
        self.assertIn("DBSubnetGroupName: !Ref DbSubnetGroupName", postgres)
        parameter = self.data_text.split("\n  DbSubnetGroupName:", 1)[1].split(
            "\n  Postgres:", 1
        )[0]
        self.assertIn(
            "Default: musclecuties-network-privatedbsubnetgroup-isrof8p0hnbh", parameter
        )
        self.assertIn("InvalidVPCNetworkStateFault", parameter)
        # The instance is a parameter too: a DB identifier is immutable, so adopting the
        # restored instance is an import, not a property update.
        self.assertIn("DBInstanceIdentifier: !Ref DbInstanceIdentifier", postgres)
        identifier = self.data_text.split("\n  DbInstanceIdentifier:", 1)[1].split(
            "\n  Postgres:", 1
        )[0]
        self.assertIn("Default: musclecuties-staging-db-private", identifier)
        self.assertNotIn("musclecuties-${Environment}-db", postgres)
        # The data stack must stay importable: it may only contain the existing resources.
        for unrelated in ("AWS::EC2::Subnet", "AWS::EC2::SecurityGroup", "AWS::RDS::DBSubnetGroup"):
            self.assertNotIn(f"Type: {unrelated}", self.data_text)

    def test_the_security_group_admits_only_the_backend_lambda(self):
        group = self._resource_block(self.network_text, "DbSecurityGroup")
        self.assertIn("SourceSecurityGroupId: !Ref BackendSecurityGroup", group)
        self.assertIn("FromPort: 5432", group)
        self.assertIn("ToPort: 5432", group)
        for text in (self.network_text, self.data_text):
            self.assertNotIn("CidrIp", text)
            self.assertNotIn("0.0.0.0/0", text)
            self.assertNotIn("/32", text)

    def test_database_subnets_have_no_internet_route(self):
        for logical_id in ("DbPrivateSubnetA", "DbPrivateSubnetB"):
            subnet = self._resource_block(self.network_text, logical_id)
            self.assertIn("Type: AWS::EC2::Subnet", subnet)
            self.assertIn("MapPublicIpOnLaunch: false", subnet)
        # The association is what overrides the default VPC's internet-routed main table.
        self.assertIn("AWS::EC2::SubnetRouteTableAssociation", self.network_text)
        # A route table with no routes is only private while nothing adds a route.
        self.assertIsNone(
            re.search(r"Type: AWS::EC2::Route\s*$", self.network_text, re.MULTILINE)
        )

    def test_the_private_network_is_exported_for_the_data_stack(self):
        self.assertIn("Name: MuscleCuties-PrivateDbSubnetGroupName", self.network_text)
        self.assertIn("Name: MuscleCuties-DbSecurityGroupId", self.network_text)

    def test_the_legacy_public_access_is_gone(self):
        # The hand-managed group carried the operator CIDR; the default VPC group was the
        # public path. Neither may come back, and the legacy group's id must not appear at
        # all. The default group's name survives only as the live-value default of the
        # DbSubnetGroupName parameter, never as an ingress or route.
        for text in (self.network_text, self.data_text):
            self.assertNotIn("sg-0921332c15883d1d9", text)
            self.assertNotIn("CidrIp", text)
            self.assertNotIn("/32", text)

    def test_the_backend_lambda_is_in_the_same_vpc_and_group(self):
        self.assertIn("VpcConfig:", self.app_text)
        self.assertIn("Default: sg-03fbb100b48b6e76b", self.app_text)
        network_default = (
            self.network_text.split("  BackendSecurityGroup:", 1)[1]
            .split("Default:", 1)[1]
            .split("\n", 1)[0]
            .strip()
        )
        self.assertEqual(network_default, "sg-03fbb100b48b6e76b")


if __name__ == "__main__":
    unittest.main()
