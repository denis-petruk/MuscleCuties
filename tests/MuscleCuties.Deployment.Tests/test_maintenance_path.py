"""Pins the release workflows to the in-VPC maintenance path.

The database admits 5432 only from the API Lambda's security group, so a GitHub-hosted
runner cannot run DbMaintenance directly. A workflow that still exported a connection string
would now fail with exit 3 — and would tempt someone to reopen a CIDR instead. These tests
keep both release workflows on the deployed maintenance function, keep the IAM grant that
lets them invoke it, and keep the exit codes the workflow branches on mapped correctly.
"""

import importlib.util
import io
import os
import re
import unittest
from contextlib import redirect_stderr
from pathlib import Path
from unittest import mock

ROOT = Path(__file__).resolve().parents[2]
WORKFLOWS = ROOT / ".github" / "workflows"


def load_helper():
    path = ROOT / "tools" / "deployment" / "invoke_maintenance.py"
    spec = importlib.util.spec_from_file_location("invoke_maintenance", path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


class MaintenancePathTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.workflow_texts = {
            name: (WORKFLOWS / name).read_text(encoding="utf-8")
            for name in ("db-release.yml", "backend-release.yml")
        }
        cls.helper = load_helper()

    def test_release_workflows_open_no_database_connection(self):
        for name, text in self.workflow_texts.items():
            self.assertNotIn("DATABASE_CONNECTION_STRING", text, name)
            self.assertNotIn("ConnectionStrings__PostgreSql", text, name)
            self.assertNotIn("dotnet run", text, name)
            self.assertNotIn("src/MuscleCuties.DbMaintenance", text, name)
            self.assertIn("invoke_maintenance.py", text, name)

    def test_schema_operations_run_through_the_maintenance_function(self):
        release = self.workflow_texts["db-release.yml"]
        for command in ("migrate", "seed", "dbcheck"):
            self.assertIn(f"--command {command}", release)
        preflight = self.workflow_texts["backend-release.yml"]
        self.assertIn("--command dbcheck", preflight)

    def test_the_release_publishes_its_own_maintenance_package_first(self):
        # A preflight that runs another release's binary proves nothing about this candidate.
        build = (WORKFLOWS / "backend-build.yml").read_text(encoding="utf-8")
        self.assertIn("MuscleCuties.DbMaintenance.Lambda.zip", build)
        self.assertIn("publish_maintenance.py inspect", build)

        release = self.workflow_texts["backend-release.yml"]
        self.assertIn("publish_maintenance.py publish", release)
        self.assertLess(
            release.index("Publish this release's maintenance function"),
            release.index("Require the beta database to match this release"),
        )

        db_release = self.workflow_texts["db-release.yml"]
        self.assertIn("publish_maintenance.py publish", db_release)
        self.assertLess(
            db_release.index("Publish and verify the maintenance package"),
            db_release.index("--command migrate"),
        )

    def test_the_audit_row_separates_the_trusted_target_from_the_caller(self):
        handler = (ROOT / "services" / "MuscleCuties.DbMaintenance.Lambda" / "Function.cs").read_text(
            encoding="utf-8"
        )
        self.assertIn("target_function_arn", handler)
        self.assertIn("NormalizeCaller", handler)
        migration = (
            ROOT / "src" / "MuscleCuties.Infrastructure.PostgreSql" / "Persistence" / "Schema"
            / "014_maintenance_audit_caller.sql"
        ).read_text(encoding="utf-8")
        self.assertIn("ADD COLUMN IF NOT EXISTS target_function_arn", migration)

    def test_the_helper_sends_the_caller_context(self):
        context = self.helper.caller_context(
            {
                "GITHUB_REPOSITORY": "denis-petruk/MuscleCutiesDev",
                "GITHUB_WORKFLOW": "ci",
                "GITHUB_JOB": "deploy_beta",
                "GITHUB_RUN_ID": "42",
                "GITHUB_ACTOR": "ana",
            }
        )
        self.assertEqual(
            "github: denis-petruk/MuscleCutiesDev: ci/deploy_beta: run 42: actor ana", context
        )
        self.assertEqual("local-cli", self.helper.caller_context({}))

    def test_the_maintenance_credential_is_separate_from_the_api(self):
        template = (ROOT / "infra" / "cloudformation" / "maintenance.yaml").read_text(encoding="utf-8")
        self.assertIn("Default: musclecuties/staging/db-maintenance", template)
        self.assertNotIn("musclecuties/staging/backend-api/env", template)

        # The function takes the connection string only from the environment value the maintenance
        # template resolves, so it must never fall back to the API's secret.
        handler = (ROOT / "services" / "MuscleCuties.DbMaintenance.Lambda" / "Function.cs").read_text(
            encoding="utf-8"
        )
        self.assertNotIn("musclecuties/staging/backend-api/env", handler)
        app = (ROOT / "infra" / "cloudformation" / "app.yaml").read_text(encoding="utf-8")
        self.assertIn("Default: musclecuties/staging/backend-api/env", app)

        provisioning = (ROOT / "services" / "postgresql" / "maintenance-login.sql").read_text(
            encoding="utf-8"
        )
        self.assertIn("GRANT musclecuties_migrator TO musclecuties_maintenance_login", provisioning)
        self.assertNotIn("GRANT musclecuties_app TO musclecuties_maintenance_login", provisioning)

    def test_the_beta_role_trust_is_pinned_to_main(self):
        # The beta environment alone does not say which branch may use it.
        identity = (ROOT / "infra" / "cloudformation" / "identity.yaml").read_text(encoding="utf-8")
        role = identity.split("GitHubActionsBetaDeployRole:", 1)[1].split("Policies:", 1)[0]
        self.assertIn("token.actions.githubusercontent.com:ref: refs/heads/main", role)
        self.assertIn("token.actions.githubusercontent.com:sub", role)

    def test_the_deploy_role_may_invoke_the_maintenance_function(self):
        identity = (ROOT / "infra" / "cloudformation" / "identity.yaml").read_text(encoding="utf-8")
        role = identity.split("GitHubActionsBetaDeployRole:", 1)[1]
        self.assertIn("InvokeDatabaseMaintenance", role)
        self.assertIn("lambda:InvokeFunction", role)
        self.assertIn("${DbMaintenanceFunctionName}", role)

    def test_the_function_monitors_the_lock_and_cancels_on_loss(self):
        # session-lock-runner killed its child when the lock session vanished; a Lambda cannot,
        # so the function polls ownership and cancels the command instead.
        handler = (ROOT / "services" / "MuscleCuties.DbMaintenance.Lambda" / "Function.cs").read_text(
            encoding="utf-8"
        )
        self.assertIn("MonitorLockOwnershipAsync", handler)
        self.assertIn("HasSessionLockAsync", handler)
        self.assertIn("cancellation.Cancel()", handler)
        self.assertIn("result is not accepted", handler)

    def test_the_function_still_holds_the_deployment_lock(self):
        # session-lock-runner cannot wrap a Lambda invocation, so the guarantee it provided must
        # live inside the function instead of being dropped with the old runner step.
        handler = (ROOT / "services" / "MuscleCuties.DbMaintenance.Lambda" / "Function.cs").read_text(
            encoding="utf-8"
        )
        self.assertIn("pg_try_advisory_lock", handler)
        self.assertIn("DeploymentAdvisoryLock.ClassId", handler)
        self.assertIn("allowInLambda: true", handler)

    def test_exit_codes_keep_their_meaning(self):
        for code in (0, 1, 2, 3, 4):
            translated, _ = self.helper.translate(
                {"Command": "dbcheck", "ExitCode": code, "Output": "", "Error": ""}, [], "dbcheck"
            )
            self.assertEqual(code, translated)
        # A code outside the CLI's contract is not a schema verdict either.
        self.assertEqual(3, self.helper.translate({"ExitCode": 42}, [], "dbcheck")[0])
        self.assertEqual(3, self.helper.translate({"Output": "no exit code"}, [], "dbcheck")[0])

    def test_a_held_lock_is_reported_as_retry_later_not_drift(self):
        # The function's busy code is 4. Reading it as 1 would send the operator to the migration
        # workflow while another run still holds the lock, and every branch would hit the same lock.
        code, lines = self.helper.translate(
            {
                "Command": "migrate",
                "ExitCode": 4,
                "Output": "",
                "Error": "Another database maintenance run holds the deployment advisory lock; "
                         "nothing was executed and no schema was compared.",
                "AuditError": None,
            },
            [],
            "migrate",
        )
        self.assertEqual(4, code)
        self.assertEqual(4, self.helper.BUSY_LOCK_EXIT_CODE)
        self.assertTrue(any("retry" in line.lower() for line in lines), lines)
        self.assertFalse(any("does not match this release" in line.lower() for line in lines), lines)

    def test_a_result_that_does_not_belong_to_this_command_is_not_success(self):
        # Only a response that names this command and carries a real integer exit code can conclude
        # anything. bool is an int in Python, so `{"ExitCode": false}` would otherwise read as 0.
        for response in (
            {"Command": "dbcheck", "ExitCode": False},
            {"Command": "seed", "ExitCode": 0},
            {"ExitCode": 0},
            ["dbcheck"],
            "unexpected",
        ):
            code, lines = self.helper.translate(response, [], "dbcheck")
            self.assertEqual(3, code, response)
            self.assertTrue(any("not schema drift" in line for line in lines), (response, lines))

    def test_the_caller_outlasts_the_function_timeout(self):
        # A shorter read timeout failed the step while the handler kept migrating; the function's
        # own limit is the ceiling the caller must wait past.
        template = (
            ROOT / "infra" / "cloudformation" / "maintenance.yaml"
        ).read_text(encoding="utf-8")
        configured = int(re.search(r"\n  Timeout:\n    Type: Number\n    Default: (\d+)", template).group(1))
        self.assertGreater(self.helper.CLI_READ_TIMEOUT_SECONDS, configured)

    def test_an_invocation_failure_is_never_reported_as_drift(self):
        # A missing function, a denied grant, a transport failure or an unreadable response all mean
        # the schema was never compared. Mapping them to 1 made the release workflow print "the schema
        # does not match; run the migration workflow" for an infrastructure fault -- the same wrong
        # diagnosis this helper was introduced to remove.
        for diagnostics in (["AccessDeniedException: not authorized"], []):
            code, lines = self.helper.translate(None, diagnostics, "dbcheck")
            self.assertEqual(3, code)
            self.assertTrue(any("not schema drift" in line for line in lines), lines)
        _, lines = self.helper.translate(None, ["AccessDeniedException: not authorized"], "dbcheck")
        self.assertTrue(any("AccessDeniedException" in line for line in lines), lines)

    def test_a_missing_aws_cli_exits_three_with_the_not_drift_reason(self):
        # End to end through main(): the process exit code is what the workflow branches on.
        with mock.patch.dict(os.environ, {"PATH": "/nonexistent"}), redirect_stderr(io.StringIO()) as error:
            code = self.helper.main(["--command", "dbcheck", "--region", "us-east-2"])
        self.assertEqual(3, code)
        self.assertIn("could not be run", error.getvalue())
        self.assertIn("not schema drift", error.getvalue())

    def test_unreachable_output_keeps_the_contract_and_the_reason(self):
        code, lines = self.helper.translate(
            {
                "Command": "migrate",
                "ExitCode": 3,
                "Output": '{"status":"unreachable","failure":"timeout"}',
                "Error": "No session was established",
                "AuditError": None,
            },
            [],
            "migrate",
        )
        self.assertEqual(3, code)
        self.assertTrue(any("unreachable" in line for line in lines))
        self.assertTrue(any("No session" in line for line in lines))

    def test_unknown_commands_are_rejected_before_any_invocation(self):
        with self.assertRaises(SystemExit) as raised:
            self.helper.main(["--command", "dbinit"])
        self.assertEqual(2, raised.exception.code)


if __name__ == "__main__":
    unittest.main()
