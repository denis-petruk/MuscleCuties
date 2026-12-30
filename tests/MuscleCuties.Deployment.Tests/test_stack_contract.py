#!/usr/bin/env python3
"""Offline checks that the CloudFormation templates agree with the release workflow.

A stack update reinstalls whatever CodeS3Bucket/CodeS3Key resolve to, so the templates must
not point at a package the release workflow does not write, and must not carry a default key
that would roll the live code back.
"""
import importlib.util
import json
from pathlib import Path
import re
import unittest

ROOT = Path(__file__).resolve().parents[2]
APP = ROOT / 'infra' / 'cloudformation' / 'app.yaml'
MAINTENANCE = ROOT / 'infra' / 'cloudformation' / 'maintenance.yaml'
WORKFLOW_DIR = ROOT / '.github' / 'workflows'
DEFAULTS = ROOT / 'services' / 'MuscleCuties.Server' / 'aws-lambda-tools-defaults.json'
SERVER_SETTINGS = ROOT / 'services' / 'MuscleCuties.Server' / 'appsettings.json'
DEPLOYER = ROOT / 'tools' / 'deployment' / 'deploy_release.py'


def template_environment_names(template):
    block = template.split('        Variables:\n', 1)[1].split('      Tags:', 1)[0]
    return re.findall(r'^          ([A-Za-z_][A-Za-z0-9_]*):', block, re.M)


def load_deployer():
    spec = importlib.util.spec_from_file_location('deploy_release', DEPLOYER)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def parameter_block(template, name):
    match = re.search(r'\n  ' + name + r':\n((?:    .*\n|\n)*?)(?=\n?  [A-Za-z]\w*:\n|\nResources:)', template)
    assert match, name + ' is not a declared parameter'
    return match.group(1)


class StackContractTests(unittest.TestCase):
    def setUp(self):
        self.app = APP.read_text(encoding='utf-8')
        self.maintenance = MAINTENANCE.read_text(encoding='utf-8')
        self.workflow = (WORKFLOW_DIR / 'backend-release.yml').read_text(encoding='utf-8')

    def test_the_code_bucket_is_the_one_the_release_workflow_writes_to(self):
        uploaded = re.search(r'AWS_RELEASE_BUCKET: (\S+)', self.workflow)
        self.assertIsNotNone(uploaded)
        default = re.search(r'Default: (\S+)', parameter_block(self.app, 'CodeS3Bucket'))
        self.assertIsNotNone(default, 'CodeS3Bucket must have a default that names the release bucket')
        self.assertEqual(default.group(1), uploaded.group(1))

    def test_the_maintenance_code_bucket_is_the_same_release_bucket(self):
        uploaded = re.search(r'AWS_RELEASE_BUCKET: (\S+)', self.workflow).group(1)
        default = re.search(r'Default: (\S+)', parameter_block(self.maintenance, 'CodeS3Bucket'))
        self.assertEqual(default.group(1), uploaded)

    def test_the_function_reads_its_bucket_from_the_parameter(self):
        self.assertIn('S3Bucket: !Ref CodeS3Bucket', self.app)
        self.assertNotIn('-release-artifacts-', self.app.split('Resources:', 1)[1])

    def test_the_code_key_has_no_default_so_a_stack_update_cannot_reinstall_an_old_package(self):
        self.assertNotIn('Default:', parameter_block(self.app, 'CodeS3Key'))
        self.assertNotIn('Default:', parameter_block(self.maintenance, 'CodeS3Key'))

    def test_no_template_points_at_the_missing_runbook(self):
        for path in [APP, MAINTENANCE]:
            self.assertNotIn('RUNBOOK-lambda-cutover', path.read_text(encoding='utf-8'), path.name)

    def test_the_deployer_checks_exactly_the_names_the_template_sets(self):
        deployer = load_deployer()
        checked = set(deployer.REQUIRED_ENVIRONMENT_NAMES) | set(deployer.OPTIONAL_ENVIRONMENT_NAMES)
        self.assertEqual(checked, set(template_environment_names(self.app)))
        self.assertEqual(len(deployer.REQUIRED_ENVIRONMENT_NAMES) + len(deployer.OPTIONAL_ENVIRONMENT_NAMES),
                         len(template_environment_names(self.app)), 'a name is checked twice or not at all')

    def test_active_key_ids_match_the_key_names_the_template_sets(self):
        names = template_environment_names(self.app)
        receipt_keys = [n.split('__')[-1] for n in names if n.startswith('EmailReceipts__PublicKeys__')]
        challenge_keys = [n.split('__')[-1] for n in names if n.startswith('EmailChallenges__HmacKeys__')]
        settings = json.loads(SERVER_SETTINGS.read_text(encoding='utf-8'))
        self.assertEqual(receipt_keys, [settings['EmailReceipts']['ActiveKeyId']])
        self.assertEqual(challenge_keys, [settings['EmailChallenges']['ActiveHmacKeyId']])

    def test_lambda_tools_defaults_match_the_deployed_template(self):
        defaults = json.loads(DEFAULTS.read_text(encoding='utf-8'))
        self.assertEqual(defaults['function-timeout'], int(re.search(r'\n      Timeout: (\d+)', self.app).group(1)))
        self.assertEqual(defaults['function-memory-size'], int(re.search(r'\n      MemorySize: (\d+)', self.app).group(1)))
        self.assertEqual(defaults['function-runtime'], re.search(r'\n      Runtime: (\S+)', self.app).group(1))
        self.assertEqual(defaults['function-architecture'], 'arm64')
        environment = defaults['environment-variables']
        self.assertIn('"ASPNETCORE_ENVIRONMENT"="Staging"', environment)
        self.assertNotIn('Production', environment)
        self.assertNotIn('Lambda__DatabasePool', environment,
                         'the template does not set these; a dotnet lambda deploy would replace the whole map')


if __name__ == '__main__':
    unittest.main()
