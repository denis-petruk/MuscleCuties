"""Pins the candidate binding: the release publishes its own maintenance package and verifies it.

Invoking a separately deployed function proved only that some binary was compatible with the
database, so an older function could pass the preflight while the candidate needed a migration.
The deploy now updates the function from the build's zip and waits for CodeSha256 to match.
"""

import base64
import importlib.util
import io
import os
import pathlib
import tempfile
import unittest
import zipfile
from contextlib import redirect_stderr
from unittest import mock


ROOT = pathlib.Path(__file__).resolve().parents[2]
REQUIRED = (
    "MuscleCuties.DbMaintenance.Lambda.dll",
    "MuscleCuties.DbMaintenance.Lambda.runtimeconfig.json",
    "certs/global-bundle.pem",
)

FAKE_AWS = """#!/usr/bin/env python3
import base64, hashlib, json, os, sys
arguments = sys.argv[1:]
with open(os.environ["FAKE_AWS_LOG"], "a", encoding="utf-8") as log:
    log.write(" ".join(arguments) + "\\n")
if arguments[:2] == ["lambda", "update-function-code"]:
    path = next(a for a in arguments if a.startswith("fileb://"))[len("fileb://"):]
    digest = base64.b64encode(hashlib.sha256(open(path, "rb").read()).digest()).decode()
    with open(os.environ["FAKE_AWS_DIGEST"], "w", encoding="utf-8") as handle:
        handle.write(digest)
    print("{}")
elif arguments[:2] == ["lambda", "get-function-configuration"]:
    digest = os.environ.get("FAKE_AWS_FORCED_DIGEST", "")
    if not digest:
        try:
            digest = open(os.environ["FAKE_AWS_DIGEST"], encoding="utf-8").read()
        except OSError:
            digest = ""
    print(json.dumps({
        "LastUpdateStatus": os.environ.get("FAKE_AWS_LAST_UPDATE_STATUS", "Successful"),
        "LastUpdateStatusReason": os.environ.get("FAKE_AWS_LAST_UPDATE_REASON", ""),
        "CodeSha256": digest,
    }))
sys.exit(0)
"""


def load_helper():
    path = ROOT / "tools" / "deployment" / "publish_maintenance.py"
    spec = importlib.util.spec_from_file_location("publish_maintenance", path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


class MaintenancePublishTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.helper = load_helper()

    def setUp(self):
        self._directory = tempfile.TemporaryDirectory()
        self.root = pathlib.Path(self._directory.name)

    def tearDown(self):
        self._directory.cleanup()

    def _zip(self, name="package.zip", *, missing=None, symlink=False, key=False):
        path = self.root / name
        with zipfile.ZipFile(path, "w") as archive:
            for required in REQUIRED:
                if required != missing:
                    archive.writestr(required, b"content")
            if symlink:
                info = zipfile.ZipInfo("link")
                info.external_attr = 0o120777 << 16
                archive.writestr(info, "")
            if key:
                archive.writestr("certs/server.key", b"-----BEGIN RSA PRIVATE KEY-----")
        return path

    def test_inspection_reports_the_digest_lambda_will_compare(self):
        info = self.helper.inspect_zip(str(self._zip()))
        expected = base64.b64encode(bytes.fromhex(info["zip_sha256"])).decode()

        self.assertEqual(64, len(info["zip_sha256"]))
        self.assertEqual(expected, info["zip_sha256_base64"])
        self.assertGreater(info["zip_bytes"], 0)

    def test_inspection_rejects_a_package_without_the_handler_or_certificate(self):
        for missing in REQUIRED:
            with self.subTest(missing=missing):
                with self.assertRaises(SystemExit):
                    self.helper.inspect_zip(str(self._zip(missing=missing)))

    def test_inspection_rejects_links_and_private_keys(self):
        for options in ({"symlink": True}, {"key": True}):
            with self.subTest(**options):
                with self.assertRaises(SystemExit):
                    self.helper.inspect_zip(str(self._zip(**options)))

    def _fake_aws(self):
        executable = self.root / "aws"
        executable.write_text(FAKE_AWS, encoding="utf-8")
        executable.chmod(0o755)
        return self.root, self.root / "calls.log", self.root / "digest"

    def _publish(self, *, forced_digest=None, timeout="1", last_update_status=None, reason=None):
        archive = self._zip("publish.zip")
        root, log, digest = self._fake_aws()
        environment = {
            "PATH": str(root) + os.pathsep + os.environ.get("PATH", ""),
            "FAKE_AWS_LOG": str(log),
            "FAKE_AWS_DIGEST": str(digest),
        }
        if forced_digest:
            environment["FAKE_AWS_FORCED_DIGEST"] = forced_digest
        if last_update_status:
            environment["FAKE_AWS_LAST_UPDATE_STATUS"] = last_update_status
        if reason:
            environment["FAKE_AWS_LAST_UPDATE_REASON"] = reason
        with mock.patch.dict(os.environ, environment), redirect_stderr(io.StringIO()) as error:
            code = self.helper.main(
                ["publish", "--zip", str(archive), "--function", "synthetic", "--timeout", timeout]
            )
        self.error = error.getvalue()
        return code, log.read_text(encoding="utf-8") if log.exists() else ""

    def test_publish_updates_from_the_local_zip_and_verifies_the_digest(self):
        code, log = self._publish()

        self.assertEqual(0, code)
        self.assertIn("lambda update-function-code", log)
        self.assertIn("fileb://", log)
        self.assertIn("lambda get-function-configuration", log)

    def test_publish_fails_when_the_function_does_not_report_the_digest(self):
        code, _ = self._publish(forced_digest="not-the-candidate", timeout="0")

        self.assertEqual(1, code)
        self.assertIn("did not report the candidate digest", self.error)

    def test_publish_stops_as_soon_as_lambda_reports_a_failed_update(self):
        # A rejected update keeps the old digest, so waiting for the deadline would report a misleading
        # timeout instead of Lambda's own reason.
        code, log = self._publish(last_update_status="Failed", reason="synthetic failure")

        self.assertEqual(1, code)
        self.assertIn("synthetic failure", self.error)
        self.assertEqual(1, log.count("get-function-configuration"))

    def test_a_non_numeric_timeout_is_rejected_before_any_aws_call(self):
        code, log = self._publish(timeout="soon")

        self.assertEqual(2, code)
        self.assertIn("--timeout is not a number", self.error)
        self.assertEqual("", log)


if __name__ == "__main__":
    unittest.main()
