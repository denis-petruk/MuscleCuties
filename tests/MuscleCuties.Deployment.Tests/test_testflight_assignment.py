"""Tests for the TestFlight build-assignment step and its workflow wiring.

The App Store Connect calls themselves are owner-only; these tests cover the pure parts
(der signature encoding, group selection) and assert the workflow always assigns the build
after upload while the API key is still staged.
"""

import base64
import json
import os
import pathlib
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest import mock

ROOT = pathlib.Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools" / "deployment"))

import assign_testflight_build as tool  # noqa: E402


def group(identifier, name, internal):
    """Build one betaGroups resource shaped like the App Store Connect response."""
    return {"id": identifier, "type": "betaGroups", "attributes": {"name": name, "isInternalGroup": internal}}


class DerEncodingTests(unittest.TestCase):
    """The openssl signature is DER; App Store Connect needs the raw r||s pair."""

    def test_short_form_integers_are_left_padded_to_32_bytes(self):
        der = bytes([0x30, 0x06, 0x02, 0x01, 0x01, 0x02, 0x01, 0x02])
        raw = tool.der_to_raw(der)
        self.assertEqual(64, len(raw))
        self.assertEqual(1, raw[31])
        self.assertEqual(2, raw[63])

    def test_non_sequence_input_is_rejected(self):
        with self.assertRaises(ValueError):
            tool.der_to_raw(bytes([0x31, 0x00]))


class GroupSelectionTests(unittest.TestCase):
    def test_omitted_group_defaults_to_internal_only(self):
        groups = [group("1", "Internal", True), group("2", "External", False), group("3", "Team", True)]
        self.assertEqual(["1", "3"], [g["id"] for g in tool.choose_groups(groups, None)])

    def test_explicit_internal_only_excludes_external_lookalike(self):
        groups = [group("1", "Internal", True), group("2", "internal-only", False)]
        self.assertEqual(["1"], [g["id"] for g in tool.choose_groups(groups, "internal-only")])

    def test_internal_only_fails_without_verified_internal_group(self):
        with self.assertRaisesRegex(SystemExit, "verified internal"):
            tool.choose_groups([group("1", "External", False)], "internal-only")

    def test_unknown_type_fails_closed_even_with_internal_group(self):
        with self.assertRaisesRegex(SystemExit, "unknown beta group type"):
            tool.choose_groups([group("1", "Internal", True), group("2", "Unknown", None)], "internal-only")

    def test_named_internal_group_matches_case_insensitively(self):
        self.assertEqual(["1"], [g["id"] for g in tool.choose_groups([group("1", "Internal", True)], " internal ")])

    def test_external_unknown_blank_and_ambiguous_names_rejected(self):
        groups = [group("1", "Internal", True), group("2", "External", False), group("3", "Duplicate", True), group("4", "Duplicate", True)]
        for name in ("External", "Missing", "", "  ", "Duplicate"):
            with self.subTest(name=name), self.assertRaises(SystemExit):
                tool.choose_groups(groups, name)

    def test_environment_external_group_cannot_override_safe_default(self):
        with mock.patch.dict(os.environ, {"TESTFLIGHT_GROUP": "External"}):
            self.assertEqual("internal-only", tool.parse_args([]).group)
        self.assertEqual("External", tool.parse_args(["--group", "External"]).group)
        with self.assertRaises(SystemExit):
            tool.choose_groups([group("2", "External", False)], "External")


def build_link(build_id):
    return {"data": [{"type": "builds", "id": build_id}]}


class AssignmentTests(unittest.TestCase):
    def setUp(self):
        self.internal = group("1", "Internal", True)
        self.external = group("2", "External", False)
        self.groups = [self.internal, self.external]

    def test_internal_relationship_verified_without_post(self):
        with mock.patch.object(tool, "list_groups", return_value=self.groups), \
                mock.patch.object(tool, "api_request", side_effect=[(200, build_link("build-1")), (200, build_link("older"))]) as request:
            self.assertEqual(0, tool.assign_build("https://api.example", lambda: "token", [self.internal], "build-1", app_id="app"))
        self.assertEqual(["GET", "GET"], [call.args[2] for call in request.call_args_list])

    def test_external_selected_group_rejected_before_any_network(self):
        with mock.patch.object(tool, "api_request") as request, self.assertRaises(SystemExit):
            tool.assign_build("https://api.example", lambda: "token", [self.external], "build-1", app_id="app")
        request.assert_not_called()

    def test_external_build_relationship_refused(self):
        with mock.patch.object(tool, "list_groups", return_value=self.groups), \
                mock.patch.object(tool, "api_request", side_effect=[(200, build_link("build-1")), (200, build_link("build-1"))]) as request, \
                self.assertRaisesRegex(SystemExit, "external or unknown"):
            tool.assign_build("https://api.example", lambda: "token", [self.internal], "build-1", app_id="app")
        self.assertTrue(all(call.args[2] == "GET" for call in request.call_args_list))

    def test_paginated_relationship_is_not_treated_as_complete(self):
        with mock.patch.object(tool, "api_request", return_value=(200, {"data": [], "links": {"next": "another-page"}})), \
                self.assertRaisesRegex(SystemExit, "incomplete"):
            tool.read_build_group_ids("https://api.example", "token", "build-1", self.groups)

    def test_missing_relationship_retries_read_only_then_succeeds(self):
        clock = [0]
        def sleep(seconds):
            clock[0] += seconds
        with mock.patch.object(tool, "list_groups", return_value=self.groups) as refresh, \
                mock.patch.object(tool, "api_request", side_effect=[(200, {"data": []}), (200, {"data": []}),
                    (200, build_link("build-1")), (200, {"data": []})]) as request:
            self.assertEqual(0, tool.assign_build("https://api.example", lambda: "token", [self.internal], "build-1",
                                                 retry_seconds=10, poll_seconds=5, sleep=sleep, now=lambda: clock[0], app_id="app"))
        self.assertEqual(2, refresh.call_count)
        self.assertTrue(all(call.args[2] == "GET" for call in request.call_args_list))

    def test_manual_missing_relationship_not_claimed_available(self):
        with mock.patch.object(tool, "list_groups", return_value=self.groups), \
                mock.patch.object(tool, "api_request", return_value=(200, {"data": []})), \
                self.assertRaisesRegex(SystemExit, "not verified"):
            tool.assign_build("https://api.example", lambda: "token", [self.internal], "build-1",
                              retry_seconds=0, app_id="app")

    def test_newly_external_group_refresh_refuses_build_relationship(self):
        changed = group("1", "WasInternal", False)
        with mock.patch.object(tool, "list_groups", return_value=[changed,self.external]), \
                mock.patch.object(tool, "api_request") as request, self.assertRaisesRegex(SystemExit,"not verified internal"):
            tool.assign_build("https://api.example", lambda: "token", [self.internal], "build-1", app_id="app")
        request.assert_not_called()

    def test_beta_app_review_is_disabled(self):
        with mock.patch.object(tool, "api_request") as request, self.assertRaisesRegex(SystemExit, "disabled"):
            tool.submit_for_beta_review("https://api.example", "token", "build-1")
        request.assert_not_called()


class ProcessingTests(unittest.TestCase):
    def test_ambiguous_or_wrong_build_cannot_be_reported_valid(self):
        for rows in ([{"id":"build", "attributes":{"version":"wrong", "processingState":"VALID"}}],
                     [{"id":"one"},{"id":"two"}]):
            with self.subTest(rows=rows), mock.patch.object(tool,"api_request",return_value=(200,{"data": rows})), self.assertRaises(SystemExit):
                tool.wait_for_build("https://api.example", lambda:"token", "app", "wanted", 20, 1)

    def test_exact_valid_build(self):
        rows=[{"id":"build","attributes":{"version":"wanted","processingState":"VALID"}}]
        with mock.patch.object(tool,"api_request",return_value=(200,{"data":rows})):
            self.assertEqual("build",tool.wait_for_build("https://api.example",lambda:"token","app","wanted",20,1))

@unittest.skipUnless(shutil.which("openssl"), "openssl is required to sign the App Store Connect token")
class TokenTests(unittest.TestCase):
    """The generated JWT uses ES256 and carries the issuer and audience Apple expects."""

    def test_token_header_and_claims(self):
        with tempfile.TemporaryDirectory() as directory:
            key = pathlib.Path(directory) / "AuthKey_TEST.p8"
            subprocess.run(
                ["openssl", "ecparam", "-name", "prime256v1", "-genkey", "-noout", "-out", str(key)],
                check=True, capture_output=True,
            )
            token = tool.make_token(str(key), "KEYID", "issuer-id")
        header_part, payload_part, signature_part = token.split(".")
        header = json.loads(base64.urlsafe_b64decode(header_part + "=="))
        payload = json.loads(base64.urlsafe_b64decode(payload_part + "=="))
        self.assertEqual({"alg": "ES256", "kid": "KEYID", "typ": "JWT"}, header)
        self.assertEqual("issuer-id", payload["iss"])
        self.assertEqual("appstoreconnect-v1", payload["aud"])
        self.assertEqual(64, len(base64.urlsafe_b64decode(signature_part + "==")))


class CommandLineTests(unittest.TestCase):
    """The release step invokes the module through main(), so its entry points must exist."""

    def test_flags_become_the_tool_inputs(self):
        args = tool.parse_args([
            "--key", "/tmp/AuthKey_KEY.p8", "--key-id", "KEY", "--issuer", "issuer-id",
            "--build-number", "20261127.120000", "--group", "External",
        ])
        self.assertEqual("/tmp/AuthKey_KEY.p8", args.key)
        self.assertEqual("KEY", args.key_id)
        self.assertEqual("issuer-id", args.issuer)
        self.assertEqual("20261127.120000", args.build_number)
        self.assertEqual("External", args.group)
        self.assertEqual(tool.DEFAULT_ASSIGN_RETRY_SECONDS, args.assign_retry_seconds)


class EndToEndTests(unittest.TestCase):
    def test_main_internal_only_verifies_exact_relationship_without_any_post(self):
        groups = [group("1", "Internal", True), group("2", "External", False)]
        calls = []
        def fake_request(base, token, method, path, query=None, body=None):
            calls.append((method,path))
            if path == "/v1/apps":
                return 200, {"data":[{"id":"app"}]}
            if path == "/v1/betaGroups":
                return 200, {"data":groups}
            if path == "/v1/builds":
                return 200, {"data":[{"id":"build-1","attributes":{"version":"20261127.120000","processingState":"VALID"}}]}
            if path == "/v1/betaGroups/1/relationships/builds":
                return 200, build_link("build-1")
            if path == "/v1/betaGroups/2/relationships/builds":
                return 200, {"data":[]}
            raise AssertionError(path)
        with mock.patch.object(tool,"api_request",side_effect=fake_request), mock.patch.object(tool,"make_token", return_value="token"):
            tool.main(["--key","k.p8","--key-id","KEY","--issuer","issuer-id","--build-number","20261127.120000","--group","internal-only"])
        self.assertTrue(all(method == "GET" for method,path in calls))
        self.assertIn(("GET","/v1/betaGroups/1/relationships/builds"), calls)
        self.assertIn(("GET","/v1/betaGroups/2/relationships/builds"), calls)


class WorkflowWiringTests(unittest.TestCase):
    """The release workflow must assign the build after upload, before the key is deleted."""

    def setUp(self):
        self.workflow = (ROOT / ".github" / "workflows" / "mobile-release.yml").read_text()

    def test_assignment_runs_after_upload(self):
        upload = self.workflow.index("Upload to TestFlight")
        assignment = self.workflow.index("assign_testflight_build.py")
        self.assertGreater(assignment, upload)
        self.assertIn("--group internal-only", self.workflow)

    def test_release_distribution_is_explicit_and_internal_only(self):
        self.assertIn("inputs.testflight_group == 'internal-only'", self.workflow)
        self.assertIn("github.event_name == 'workflow_dispatch'", self.workflow)
        self.assertIn("--group internal-only", self.workflow)
        self.assertNotIn("vars.TESTFLIGHT_GROUP", self.workflow)

    def test_key_is_still_staged_when_assignment_runs(self):
        assignment = self.workflow.index("assign_testflight_build.py")
        cleanup = self.workflow.index("Remove the signing material")
        self.assertGreater(cleanup, assignment)


if __name__ == "__main__":
    unittest.main()
