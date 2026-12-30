#!/usr/bin/env python3
"""Offline tests for the GitHub Lambda deployer using a fake AWS CLI."""
import base64
import hashlib
import io
import json
import os
from pathlib import Path
import subprocess
import tempfile
import re
import unittest
import zipfile

ROOT = Path(__file__).resolve().parents[2]
SCRIPT = ROOT / 'tools/deployment/deploy_release.py'
FAKE_AWS = r'''#!/usr/bin/env python3
import json, os, sys
args = sys.argv[1:]
state_path = os.environ['FAKE_STATE']
state = json.loads(open(state_path).read()) if os.path.exists(state_path) else {}
service, operation = args[0], args[1]
function = args[args.index('--function-name') + 1] if '--function-name' in args else 'unknown'
target = os.environ['TARGET_SERVER_B64']
old = os.environ['OLD_B64']
bucket_state = state.setdefault(function, {'updated': False, 'alias': '6'})
def save():
    open(state_path, 'w').write(json.dumps(state))
if service == 'sts':
    print(json.dumps({'Account': os.environ['ACCOUNT']}))
elif operation == 'get-function-configuration':
    print(json.dumps({'State': 'Active', 'LastUpdateStatus': 'Successful',
                      'CodeSha256': target if bucket_state['updated'] else old,
                      'RevisionId': 'rev-2' if bucket_state['updated'] else 'rev-1',
                      'Environment': {'Variables': {name: os.environ.get('FAKE_VALUE', 'x')
                                                    for name in json.loads(os.environ.get('FAKE_ENV_NAMES', '[]'))}},
                      'Version': '$LATEST'}))
elif operation == 'update-function-code':
    if os.environ.get('FAKE_SCENARIO') == 'mismatch':
        print(json.dumps({'CodeSha256': 'wrong'}))
    else:
        bucket_state['updated'] = True
        save()
        print(json.dumps({'CodeSha256': target}))
elif operation == 'wait':
    sys.exit(0)
elif operation == 'publish-version':
    print(json.dumps({'Version': '7'}))
elif operation == 'get-alias':
    print(json.dumps({'FunctionVersion': bucket_state['alias'], 'RevisionId': 'alias-rev'}))
elif operation == 'update-alias':
    version = args[args.index('--function-version') + 1]
    bucket_state['alias'] = version
    save()
    print(json.dumps({'FunctionVersion': version}))
elif operation == 'get-function':
    qualifier = args[args.index('--qualifier') + 1]
    print(json.dumps({'Configuration': {'CodeSha256': old if qualifier == '6' else target,
                                        'Version': qualifier}}))
else:
    print('unsupported fake operation', file=sys.stderr)
    sys.exit(3)
'''


# Synthetic values for the packaged settings. They exist only in these tests, never in the repo.
COMPLETE_SETTINGS = {
    'Authentication': {'Issuer': 'synthetic-issuer', 'Audience': 'synthetic-audience'},
    'EmailReceipts': {'Issuer': 'synthetic-issuer', 'Audience': 'synthetic-audience',
                      'ActiveKeyId': 'synthetic-key'},
    'EmailChallenges': {'ActiveHmacKeyId': 'synthetic-key'},
    'AppleSignIn': {'TeamId': 'synthetic-team', 'KeyId': 'synthetic-key'},
}


class DeployTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.root = Path(self.tmp.name)
        self.fake = self.root / 'aws'
        self.fake.write_text(FAKE_AWS)
        self.fake.chmod(0o755)
        self.state = self.root / 'state.json'
        self.source = 'a' * 40
        self.tree = 'b' * 40
        self.env = dict(os.environ,
                        TARGET_ENV='beta', AWS_REGION='us-east-2', ACCOUNT='123456789012',
                        AWS_ACCOUNT_ID='123456789012',
                        SOURCE_SHA=self.source, SOURCE_TREE_SHA=self.tree,
                        SERVER_FUNCTION='fn-server', SERVER_ALIAS='live',
                        REPORT_PATH=str(self.root / 'report.json'),
                        MC_TEST_AWS_EXECUTABLE=str(self.fake),
                        FAKE_STATE=str(self.state), FAKE_SCENARIO='happy',
                        OLD_B64=base64.b64encode(hashlib.sha256(b'old').digest()).decode())
        self.env['FAKE_ENV_NAMES'] = json.dumps(self.template_environment_names())
        self.env['FAKE_VALUE'] = 'SENTINEL-VALUE-NOT-FOR-LOGS'
        self.use_package(COMPLETE_SETTINGS)
        # These tests describe an offline deploy driven by explicit inputs. A real GitHub run exports
        # GITHUB_EVENT_NAME/GITHUB_REPOSITORY, and the deployer correctly refuses a non-dispatch event,
        # so the inherited values would replace the case under test with manual_release_required.
        for name in [key for key in self.env if key.startswith('GITHUB_')]:
            del self.env[name]

    def template_environment_names(self):
        # The names come from the stack template, so a renamed variable fails here, not in a release.
        template = (ROOT / 'infra' / 'cloudformation' / 'app.yaml').read_text(encoding='utf-8')
        block = template.split('        Variables:\n', 1)[1].split('      Tags:', 1)[0]
        return re.findall(r'^          ([A-Za-z_][A-Za-z0-9_]*):', block, re.M)

    def package_bytes(self, settings):
        buffer = io.BytesIO()
        with zipfile.ZipFile(buffer, 'w') as archive:
            archive.writestr('appsettings.json', json.dumps(settings))
            archive.writestr('MuscleCuties.Server.dll', b'synthetic package')
        return buffer.getvalue()

    def use_package(self, settings):
        self.server = self.make_component('Server', self.package_bytes(settings))
        self.env.update(self.server['env'])
        self.env['TARGET_SERVER_B64'] = self.server['b64']

    def make_component(self, name, payload):
        zip_path = self.root / (name + '.zip')
        zip_path.write_bytes(payload)
        digest = hashlib.sha256(payload).digest()
        b64 = base64.b64encode(digest).decode()
        manifest = self.root / (name + '-manifest.json')
        manifest.write_text(json.dumps({
            'source_sha': self.source, 'tree_sha': self.tree,
            'zip_sha256': digest.hex(), 'zip_sha256_base64': b64,
            'zip_bytes': len(payload)}))
        obj = self.root / (name + '-object.json')
        obj.write_text(json.dumps({
            'bucket': 'release-bucket',
            'key': f'lambda/{name}/{self.source}/{digest.hex()}/{name}.zip',
            'version_id': 'v1', 'zip_sha256': digest.hex(),
            'zip_sha256_base64': b64, 'zip_bytes': len(payload)}))
        return {
            'b64': b64,
            'env': {
                'SERVER_FUNCTION': 'fn-server',
                'SERVER_ALIAS': 'live',
                'SERVER_ZIP': str(zip_path),
                'SERVER_MANIFEST': str(manifest),
                'SERVER_OBJECT': str(obj),
            },
        }

    def test_the_release_accepts_the_development_repository(self):
        # Run 48644048735 stopped with release_status=blocked code=repository_mismatch because the
        # deployer compared GITHUB_REPOSITORY with the public submission repository.
        self.env['GITHUB_EVENT_NAME'] = 'workflow_dispatch'
        self.env['GITHUB_REF'] = 'refs/heads/main'
        self.env['GITHUB_WORKFLOW_REF'] = 'denis-petruk/MuscleCutiesDev/.github/workflows/ci.yml@refs/heads/main'
        self.env['GITHUB_REPOSITORY'] = 'denis-petruk/MuscleCutiesDev'
        result = self.run_deploy()
        self.assertNotIn('repository_mismatch', result.stdout)

    def test_the_release_refuses_another_repository(self):
        self.env['GITHUB_EVENT_NAME'] = 'workflow_dispatch'
        self.env['GITHUB_REF'] = 'refs/heads/main'
        self.env['GITHUB_WORKFLOW_REF'] = 'denis-petruk/MuscleCutiesDev/.github/workflows/ci.yml@refs/heads/main'
        self.env['GITHUB_REPOSITORY'] = 'denis-petruk/MuscleCuties'
        result = self.run_deploy()
        self.assertIn('repository_mismatch', result.stdout)

    def run_deploy(self):
        return subprocess.run([ 'python3', str(SCRIPT), 'deploy' ], env=self.env,
                              capture_output=True, text=True)

    def run_rollback(self):
        return subprocess.run([ 'python3', str(SCRIPT), 'rollback' ], env=self.env,
                              capture_output=True, text=True)

    def report(self):
        return json.loads((self.root / 'report.json').read_text())

    def test_server_is_verified(self):
        result = self.run_deploy()
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        report = self.report()
        self.assertEqual(report['status'], 'verified')
        self.assertEqual(report['components']['server']['post_code_sha256'], self.server['b64'])
        self.assertEqual(report['components']['server']['previous_alias_version'], '6')
        self.assertEqual(report['components']['server']['post_version'], '7')

    def test_digest_mismatch_never_reports_verified(self):
        self.env['FAKE_SCENARIO'] = 'mismatch'
        result = self.run_deploy()
        self.assertNotEqual(result.returncode, 0)
        report = self.report()
        self.assertNotEqual(report['status'], 'verified')
        self.assertEqual(report['failure_code'], 'lambda_update_hash_mismatch')
        self.assertEqual(report['recovery'], 'manual_rollback_required')
        self.assertFalse((report['components']['server']['post_code_sha256']))

    def test_alias_rollback_restores_previous_version(self):
        self.assertEqual(self.run_deploy().returncode, 0)
        # Both aliases now point at 7; roll back to the recorded 6 / old digest.
        self.env['FAKE_SCENARIO'] = 'rollback'
        result = self.run_rollback()
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        report = self.report()
        self.assertEqual(report['status'], 'rolled_back')
        self.assertEqual(report['rollback']['server']['restored_version'], '6')

    def test_missing_alias_fails_before_mutation(self):
        self.env.pop('SERVER_ALIAS')
        result = self.run_deploy()
        self.assertNotEqual(result.returncode, 0)
        report = self.report()
        self.assertEqual(report['status'], 'blocked')
        self.assertEqual(report['failure_code'], 'missing_server_alias')
        self.assertFalse(report['mutation_attempted'])


    def test_main_dispatch_can_release_explicitly(self):
        self.env['GITHUB_EVENT_NAME'] = 'workflow_dispatch'
        self.env['GITHUB_REF'] = 'refs/heads/main'
        self.env['GITHUB_WORKFLOW_REF'] = 'denis-petruk/MuscleCutiesDev/.github/workflows/ci.yml@refs/heads/main'
        self.env['GITHUB_REPOSITORY'] = 'denis-petruk/MuscleCutiesDev'
        result = self.run_deploy()
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual(self.report()['status'], 'verified')

    def test_malformed_or_wrong_hosted_context_blocks_before_mutation(self):
        good = {'GITHUB_EVENT_NAME': 'workflow_dispatch', 'GITHUB_REF': 'refs/heads/main',
                'GITHUB_WORKFLOW_REF': 'denis-petruk/MuscleCutiesDev/.github/workflows/ci.yml@refs/heads/main',
                'GITHUB_REPOSITORY': 'denis-petruk/MuscleCutiesDev'}
        for missing in good:
            with self.subTest(missing=missing):
                self.env.update(good)
                self.env.pop(missing)
                self.env['GITHUB_ACTIONS'] = 'true'
                result = self.run_deploy()
                self.assertNotEqual(result.returncode, 0)
                self.assertFalse(self.report()['mutation_attempted'])
        self.env.update(good)
        self.env['GITHUB_WORKFLOW_REF'] = 'denis-petruk/MuscleCutiesDev/.github/workflows/backend-release.yml@refs/heads/main'
        result = self.run_deploy()
        self.assertNotEqual(result.returncode, 0)
        self.assertFalse(self.report()['mutation_attempted'])

    def test_hosted_rollback_refuses_push_before_mutation(self):
        self.assertEqual(self.run_deploy().returncode, 0)
        self.env['GITHUB_EVENT_NAME'] = 'push'
        self.env['GITHUB_REF'] = 'refs/heads/main'
        result = self.run_rollback()
        self.assertNotEqual(result.returncode, 0)
        self.assertIn('manual_release_required', result.stdout)

    def test_other_events_are_refused_before_mutation(self):
        for event, ref in (('push', 'refs/heads/feature'), ('push', 'refs/heads/main'), ('pull_request', 'refs/heads/main'), ('workflow_dispatch', 'refs/heads/feature')):
            with self.subTest(event=event, ref=ref):
                self.env['GITHUB_EVENT_NAME'] = event
                self.env['GITHUB_REF'] = ref
                result = self.run_deploy()
                self.assertNotEqual(result.returncode, 0)
                report = self.report()
                self.assertEqual(report['failure_code'], 'manual_release_required')
                self.assertFalse(report['mutation_attempted'])


    def test_all_required_names_present_passes_without_warnings(self):
        result = self.run_deploy()
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertNotIn('configuration_warning', result.stdout)
        self.assertNotIn('missing_configuration', self.report())

    def test_one_missing_required_name_blocks_before_any_mutation(self):
        names = [n for n in self.template_environment_names() if n != 'EmailChallenges__HmacKeys__v20261020a']
        self.env['FAKE_ENV_NAMES'] = json.dumps(names)
        result = self.run_deploy()
        self.assertNotEqual(result.returncode, 0)
        report = self.report()
        self.assertEqual(report['failure_code'], 'missing_configuration')
        self.assertEqual(report['missing_configuration']['server']['environment'],
                         ['EmailChallenges__HmacKeys__v20261020a'])
        self.assertFalse(report['mutation_attempted'])
        self.assertFalse(self.state.exists(), 'no update-function-code or alias call may run')
        self.assertIn('EmailChallenges__HmacKeys__v20261020a', result.stdout)

    def test_a_missing_required_setting_blocks_and_is_named(self):
        settings = json.loads(json.dumps(COMPLETE_SETTINGS))
        del settings['EmailReceipts']['Issuer']
        self.use_package(settings)
        result = self.run_deploy()
        self.assertNotEqual(result.returncode, 0)
        self.assertEqual(self.report()['missing_configuration']['server']['settings'], ['EmailReceipts:Issuer'])
        self.assertFalse(self.state.exists())

    def test_missing_optional_names_warn_and_do_not_block(self):
        names = [n for n in self.template_environment_names() if n not in ('FDC_API_KEY', 'AppleSignIn__PrivateKeyPem')]
        self.env['FAKE_ENV_NAMES'] = json.dumps(names)
        result = self.run_deploy()
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        report = self.report()
        self.assertEqual(report['status'], 'verified')
        warned = report['configuration_warnings']['server']
        self.assertEqual(warned['environment'], ['AppleSignIn__PrivateKeyPem', 'FDC_API_KEY'])
        self.assertIn('configuration_warning', result.stdout)

    def test_a_value_from_the_environment_satisfies_a_packaged_setting_name(self):
        settings = {'Authentication': {'Issuer': 'i', 'Audience': 'a'}}
        self.use_package(settings)
        self.env['FAKE_ENV_NAMES'] = json.dumps(self.template_environment_names() + [
            'EmailReceipts__Issuer', 'EmailReceipts__Audience', 'EmailReceipts__ActiveKeyId',
            'EmailChallenges__ActiveHmacKeyId'])
        result = self.run_deploy()
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)

    def test_no_configuration_value_is_ever_printed_or_reported(self):
        self.env['FAKE_ENV_NAMES'] = json.dumps(self.template_environment_names()[:-1])
        result = self.run_deploy()
        text = result.stdout + result.stderr + (self.root / 'report.json').read_text()
        self.assertNotIn('SENTINEL-VALUE-NOT-FOR-LOGS', text)


class WorkflowContractTests(unittest.TestCase):
    """The workflow YAML and the deployer must agree; they are one system."""

    WORKFLOW = ROOT / '.github' / 'workflows' / 'backend-release.yml'
    SCRIPT = ROOT / 'tools' / 'deployment' / 'deploy_release.py'

    SECRETS = ('IOS_DISTRIBUTION_CERTIFICATE_P12', 'IOS_DISTRIBUTION_CERTIFICATE_PASSWORD',
               'IOS_PROVISIONING_PROFILE', 'ASC_API_KEY_ID', 'ASC_API_ISSUER_ID',
               'ASC_API_PRIVATE_KEY')

    def setUp(self):
        self.workflow = self.WORKFLOW.read_text()
        self.script = self.SCRIPT.read_text()
        self.ci = (ROOT / '.github' / 'workflows' / 'ci.yml').read_text()
        self.mobile = (ROOT / '.github' / 'workflows' / 'mobile-release.yml').read_text()
        self.assign = (ROOT / '.github' / 'workflows' / 'assign-testflight-build.yml').read_text()

    def job_block(self, workflow_text, job):
        match = re.search(r'\n  ' + job + r':\n(.*?)(?=\n  [a-z_]+:|\Z)', workflow_text, re.S)
        self.assertIsNotNone(match, job + ' is not wired into the workflow')
        return match.group(1)

    def step_script(self, workflow_text, step):
        # The checks are shell inside the workflows, so the tests extract and run that exact shell
        # rather than a copy of its logic that could drift from what Actions executes.
        start = workflow_text.index('      - name: ' + step)
        run_at = workflow_text.index('        run: |\n', start) + len('        run: |\n')
        script = []
        for line in workflow_text[run_at:].splitlines():
            if line.strip() and not line.startswith('          '):
                break
            script.append(line[10:])
        return '\n'.join(script)

    def gate_script(self):
        return self.step_script(self.ci, 'Check the TestFlight secrets')

    def run_gate(self, present):
        return self.run_script(self.gate_script(), present)

    def run_script(self, script, present):
        with tempfile.TemporaryDirectory() as tmp:
            output = Path(tmp) / 'output'
            summary = Path(tmp) / 'summary'
            output.touch()
            summary.touch()
            env = {name: value for name, value in os.environ.items()
                   if not name.startswith('GITHUB_')}
            for name in self.SECRETS:
                env.pop(name, None)
            for name in present:
                env[name] = 'set'
            env['GITHUB_OUTPUT'] = str(output)
            env['GITHUB_STEP_SUMMARY'] = str(summary)
            result = subprocess.run(['bash', '-c', script], env=env,
                                    capture_output=True, text=True)
            return result, output.read_text(), summary.read_text()

    def run_classifier(self, payload):
        # Run the workflow's own classifier shell against an API-shaped job record. The stub `gh`
        # returns the payload, so a wrong REST field name such as `.startedAt` (the real API is
        # snake_case) would change the decision and fail the caller's assertions.
        script = self.step_script(self.ci, 'Classify the cancelled check')
        with tempfile.TemporaryDirectory() as tmp:
            tools = Path(tmp)
            gh = tools / 'gh'
            gh.write_text('#!/bin/sh\ncat "$FAKE_GH_JSON"\n')
            gh.chmod(0o755)
            jobs = tools / 'jobs.json'
            jobs.write_text(json.dumps(payload))
            output = tools / 'output'
            summary = tools / 'summary'
            output.touch()
            summary.touch()
            env = {name: value for name, value in os.environ.items()
                   if not name.startswith('GITHUB_')}
            env.update(PATH=str(tools) + os.pathsep + env.get('PATH', ''),
                       FAKE_GH_JSON=str(jobs), RUNNER_TEMP=str(tools),
                       GITHUB_OUTPUT=str(output), GITHUB_STEP_SUMMARY=str(summary),
                       GITHUB_REPOSITORY='owner/repo', GITHUB_RUN_ID='1')
            result = subprocess.run(['bash', '-c', script], env=env,
                                    capture_output=True, text=True)
            return result, output.read_text().strip(), summary.read_text()

    def step_blocks(self, job_text):
        # Key each step by its name and keep the whole block, so a test can compare bodies.
        # A job block also carries the top-level comments that follow it, so cut the last step
        # at the first blank line + top-level comment (the next job's preamble).
        blocks = {}
        for part in job_text.split('\n      - name: ')[1:]:
            name = part.split('\n', 1)[0].strip()
            blocks[name] = re.split(r'\n\n  #', '      - name: ' + part, maxsplit=1)[0].rstrip()
        return blocks

    def test_a_queued_ios_cancellation_is_retried_once_but_a_build_cancellation_is_not(self):
        # The xcode-27 image is a shared queue, and GitHub cancels a queued job before any runner
        # takes it. That is a queue problem and gets exactly one retry; a cancellation after the
        # first step started must fail the gate instead of repeating a 45-minute build, and the
        # retry job must stay absent unless `verify_ios_compile` was cancelled.
        # The decision runs on Ubuntu so the queue explanation is logged even if the retry
        # never reaches a runner from the saturated xcode-27 queue.
        check = self.job_block(self.ci, 'verify_ios_compile_retry_check')
        self.assertIn('needs: verify_ios_compile\n', check)
        # A bare `needs.verify_ios_compile.result == 'cancelled'` gets GitHub's implicit
        # success() check, which is false for a cancelled dependency, so the decision job would
        # be skipped in exactly the case it exists for. The status function drops that check.
        self.assertIn("if: ${{ !cancelled() && needs.verify_ios_compile.result == 'cancelled' }}", check)
        self.assertIn('runs-on: ubuntu-latest', check)
        self.assertIn('actions: read', check)
        self.assertIn('retry: ${{ steps.queue.outputs.retry }}', check)

        retry = self.job_block(self.ci, 'verify_ios_compile_retry')
        self.assertIn('needs: [verify_ios_compile, verify_ios_compile_retry_check]', retry)
        self.assertIn("if: ${{ !cancelled() && needs.verify_ios_compile_retry_check.outputs.retry == 'true' }}", retry)
        self.assertIn('runs-on: xcode-27', retry)
        self.assertEqual(self.ci.count('runs-on: xcode-27'), 2, 'the retry must be the only clone')
        required = self.job_block(self.ci, 'required')
        self.assertIn('verify_ios_compile_retry', required)
        self.assertIn('needs.verify_ios_compile_retry.result', required)

        # The retry must replace the cancelled check with the same work, not with a no-op.
        # Compare every step body, not just its name: a different dotnet version, action SHA or
        # build argument would pass a name check but compile something other than the check.
        original = self.job_block(self.ci, 'verify_ios_compile')
        original_steps = self.step_blocks(original)
        retry_steps = self.step_blocks(retry)
        for step in ('Checkout repository', 'Set up .NET SDK 10.0.403 for Xcode 27.1',
                     'Install MAUI iOS workload', 'Report Xcode version',
                     'Compile iOS app (simulator, unsigned)'):
            self.assertIn(step, original_steps)
            self.assertIn(step, retry_steps)
            self.assertEqual(original_steps[step], retry_steps[step], step + ' drifted from the original check')

        job = {'name': 'verify_ios_compile', 'conclusion': 'cancelled',
               'started_at': None, 'steps': []}
        started = dict(job, started_at='2026-12-10T10:00:00Z',
                       steps=[{'started_at': '2026-12-10T10:00:01Z'}])
        cases = (
            ('queued', {'jobs': [job]}, 0, 'retry=true', 'queue problem'),
            ('queued with declared but unstarted steps',
             {'jobs': [dict(job, steps=[{'started_at': None}, {'started_at': None}])]},
             0, 'retry=true', 'queue problem'),
            ('latest attempt is the queued one', {'jobs': [started, dict(job)]},
             0, 'retry=true', 'queue problem'),
            ('started', {'jobs': [started]}, 1, '', 'not a queued cancellation'),
            # A job that left the queue but had not reached a step is not requeued either: only
            # a cancellation before GitHub assigned a runner is a queue problem.
            ('started before any step',
             {'jobs': [dict(job, started_at='2026-12-10T10:00:00Z')]},
             1, '', 'not a queued cancellation'),
            ('started two steps',
             {'jobs': [dict(started, steps=[{'started_at': '2026-12-10T10:00:01Z'}] * 2)]},
             1, '', 'not a queued cancellation'),
            ('failed',
             {'jobs': [dict(started, conclusion='failure')]}, 1, '', 'not a queued cancellation'),
            ('re-run succeeded',
             {'jobs': [dict(started, conclusion='success')]}, 1, '', 'not a queued cancellation'),
            ('job missing', {'jobs': []}, 1, '', 'not a queued cancellation'),
        )
        for label, payload, expected_exit, expected_output, expected_text in cases:
            with self.subTest(label):
                result, output, summary = self.run_classifier(payload)
                self.assertEqual(expected_exit, result.returncode, result.stdout + result.stderr)
                self.assertEqual(expected_output, output)
                self.assertIn(expected_text, result.stdout + summary)

    def test_the_required_gate_accepts_only_a_successful_queued_retry(self):
        # This is the decision that lets a release ship, so run the exact shell. Without this,
        # an edit of the iOS branch could pass a cancelled check with a skipped or failed retry.
        script = self.step_script(self.ci, 'Evaluate required check results')
        script = re.sub(r"\$\{\{\s*needs\.([a-z_]+)\.result\s*\}\}", r"$RESULT_\1", script)
        self.assertNotIn('${{', script)
        base = {'verify_source': 'success', 'verify_tests': 'success',
                'verify_static': 'success', 'verify_ios_compile': 'success',
                'verify_ios_compile_retry': 'skipped', 'postgres_verify': 'success'}
        cases = (
            ('all passed', {}, 0, 'All required checks passed'),
            ('queued cancellation retried',
             {'verify_ios_compile': 'cancelled', 'verify_ios_compile_retry': 'success'},
             0, 'queue problem'),
            ('second queue cancellation',
             {'verify_ios_compile': 'cancelled', 'verify_ios_compile_retry': 'cancelled'},
             1, 'both cancelled in the xcode-27 queue'),
            ('retry did not run',
             {'verify_ios_compile': 'cancelled', 'verify_ios_compile_retry': 'skipped'},
             1, 'did not run'),
            ('retry ran but failed',
             {'verify_ios_compile': 'cancelled', 'verify_ios_compile_retry': 'failure'},
             1, 'not a queue problem'),
            ('iOS failed, retry succeeded',
             {'verify_ios_compile': 'failure', 'verify_ios_compile_retry': 'success'},
             1, 'verify_ios_compile failed'),
            ('static failed', {'verify_static': 'failure'}, 1, 'verify_static failed'),
        )
        for label, overrides, expected_exit, expected_text in cases:
            with self.subTest(label):
                results = dict(base, **overrides)
                env = {name: value for name, value in os.environ.items()
                       if not name.startswith('GITHUB_')}
                env.update({f'RESULT_{name}': value for name, value in results.items()})
                result = subprocess.run(['bash', '-c', script], env=env,
                                        capture_output=True, text=True)
                self.assertEqual(expected_exit, result.returncode, result.stdout + result.stderr)
                self.assertIn(expected_text, result.stdout)

    def test_queue_cancellation_scenarios_log_retry_and_outcome(self):
        # The three operator-visible outcomes: one retry that succeeds, a second queue
        # cancellation that stops after it, and a real compile failure that is never retried.
        # Feed API-shaped records through the classifier's own shell, then run the gate shell.
        queued = {'jobs': [{'name': 'verify_ios_compile', 'conclusion': 'cancelled',
                            'started_at': None, 'steps': []}]}
        result, output, summary = self.run_classifier(queued)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual(output, 'retry=true')
        self.assertIn('cancelled while it waited in the xcode-27 queue', result.stdout)
        self.assertIn('no step ever started', result.stdout)
        self.assertIn('Retrying the check once', result.stdout)
        self.assertIn('queue problem, not an app or pipeline failure', summary)

        gate = self.step_script(self.ci, 'Evaluate required check results')
        gate = re.sub(r"\$\{\{\s*needs\.([a-z_]+)\.result\s*\}\}", r"$RESULT_\1", gate)
        base = {'verify_source': 'success', 'verify_tests': 'success',
                'verify_static': 'success', 'verify_ios_compile': 'success',
                'verify_ios_compile_retry': 'skipped', 'postgres_verify': 'success'}

        def run_gate(overrides):
            env = {name: value for name, value in os.environ.items()
                   if not name.startswith('GITHUB_')}
            env.update({f'RESULT_{name}': value for name, value in dict(base, **overrides).items()})
            return subprocess.run(['bash', '-c', gate], env=env,
                                  capture_output=True, text=True)

        retried = run_gate({'verify_ios_compile': 'cancelled',
                            'verify_ios_compile_retry': 'success'})
        self.assertEqual(retried.returncode, 0, retried.stdout)
        self.assertIn('queue problem, not a compile failure', retried.stdout)
        self.assertIn('compiled the app successfully', retried.stdout)

        stopped = run_gate({'verify_ios_compile': 'cancelled',
                            'verify_ios_compile_retry': 'cancelled'})
        self.assertNotEqual(stopped.returncode, 0)
        self.assertIn('both cancelled in the xcode-27 queue', stopped.stdout)
        self.assertIn('queue problem, not a compile failure', stopped.stdout)
        self.assertIn('limited to one attempt', stopped.stdout)

        failed = run_gate({'verify_ios_compile': 'failure'})
        self.assertNotEqual(failed.returncode, 0)
        self.assertIn('verify_ios_compile failed', failed.stdout)
        self.assertNotIn('queue problem', failed.stdout)

    def test_a_skipped_retry_cannot_skip_the_release_jobs(self):
        # verify_ios_compile_retry is normally skipped, and a skipped job anywhere in the needs
        # graph makes an `if` without a status function evaluate success() as false. Run
        # 48787769474 passed `required` and then skipped every release job. Each release
        # condition must carry a status function and check the gate result itself.
        for job in ('release_ios_precondition', 'release_backend_beta'):
            block = self.job_block(self.ci, job)
            self.assertNotIn('\n    if: github.event_name', block, job)
            self.assertIn('!cancelled()', block, job)
            self.assertIn("needs.required.result == 'success'", block, job)
        ios = self.job_block(self.ci, 'release_ios_testflight')
        self.assertIn('!cancelled()', ios)
        self.assertIn("needs.release_ios_precondition.result == 'success'", ios)
        self.assertIn("needs.release_ios_precondition.outputs.ready == 'true'", ios)

    def test_artifact_component_matches_the_key_prefix_the_deployer_requires(self):
        # validate_component expects lambda/<spec name>/<sha>/<digest>/, so the upload step has to
        # file the object under exactly that name. It once filed under MuscleCuties.Server, which
        # failed the release after the upload had already succeeded.
        self.assertIn('component("Server"', self.script)
        self.assertIn('ARTIFACT_COMPONENT: Server\n', self.workflow)
        self.assertNotIn('ARTIFACT_COMPONENT: MuscleCuties.Server', self.workflow)

    def test_deploy_step_supplies_every_required_variable(self):
        required = ['TARGET_ENV', 'AWS_REGION', 'SERVER_FUNCTION', 'SERVER_ALIAS',
                    'SERVER_ZIP', 'SERVER_MANIFEST', 'SERVER_OBJECT', 'REPORT_PATH', 'HEALTH_URL']
        for name in required:
            self.assertIn('\n          ' + name + ':', self.workflow,
                          name + ' is read by the deployer but never supplied by the workflow')

    def test_artifact_paths_named_by_the_deployer_are_produced_upstream(self):
        # Every file the deploy step names must actually be written by the packaging job or by the
        # upload step; a rename in either place would otherwise only surface during a real release.
        build = (ROOT / '.github' / 'workflows' / 'backend-build.yml').read_text()
        produced = build + self.workflow
        for name in ('SERVER_ZIP', 'SERVER_MANIFEST', 'SERVER_OBJECT'):
            match = re.search(r'\n          ' + name + r': (\S+)', self.workflow)
            self.assertIsNotNone(match, name + ' is never supplied')
            base = match.group(1).rsplit('/', 1)[-1]
            self.assertIn(base, produced, base + ' is named but never produced')

    def test_hosted_mutation_workflows_only_reusable_from_gated_ci(self):
        for workflow in (self.workflow, self.mobile):
            self.assertNotRegex(workflow, r"(?m)^  workflow_dispatch:")
        for job in ('upload_artifacts', 'deploy_beta', 'rollback_beta'):
            block = self.job_block(self.workflow, job)
            self.assertIn("github.event_name == 'workflow_dispatch'", block)
            self.assertIn("github.ref == 'refs/heads/main'", block)
            self.assertIn("github.workflow_ref == 'denis-petruk/MuscleCutiesDev/.github/workflows/ci.yml@refs/heads/main'", block)
        self.assertIn("github.workflow_ref == 'denis-petruk/MuscleCutiesDev/.github/workflows/ci.yml@refs/heads/main'", self.mobile)

    def test_ci_releases_only_after_the_required_gate_on_main(self):
        # Deploying off a failed CI run is the failure this guards: each release job must wait for
        # the aggregate `required` job and must never run for a branch push or a pull request.
        backend = self.job_block(self.ci, 'release_backend_beta')
        self.assertIn('needs: required', backend)
        self.assertIn("github.event_name == 'workflow_dispatch'", backend)
        self.assertIn('inputs.release_internal_beta == true', backend)
        self.assertNotIn("github.event_name == 'push'", backend)
        self.assertIn("github.ref == 'refs/heads/main'", backend)
        self.assertIn('uses: ./.github/workflows/backend-release.yml', backend)

        gate = self.job_block(self.ci, 'release_ios_precondition')
        self.assertIn('needs: required', gate)
        self.assertIn("github.event_name == 'workflow_dispatch'", gate)
        self.assertIn('inputs.release_internal_beta == true', gate)
        self.assertNotIn("github.event_name == 'push'", gate)
        self.assertIn("github.ref == 'refs/heads/main'", gate)
        self.assertIn('ready: ${{ steps.secrets.outputs.ready }}', gate)

        ios = self.job_block(self.ci, 'release_ios_testflight')
        self.assertIn('needs: [required, release_ios_precondition, release_backend_beta]', ios)
        self.assertIn("needs.release_backend_beta.result == 'success'", ios)
        self.assertIn('inputs.release_internal_beta == true', ios)
        self.assertIn('testflight_group: internal-only', ios)
        self.assertRegex(self.ci, r'release_internal_beta:\n(?:[^\n]*\n){2}\s*default: false')
        self.assertIn("needs.release_ios_precondition.outputs.ready == 'true'", ios)
        self.assertIn('uses: ./.github/workflows/mobile-release.yml', ios)

    def test_missing_apple_secrets_skip_only_testflight_with_a_notice(self):
        # Absent secrets must skip the iOS release with an actionable notice, not fail the run and
        # not let the Lambda release wait on a gate that has nothing to do with it.
        for present in ((), self.SECRETS[:-1]):
            with self.subTest(present=len(present)):
                result, output, summary = self.run_gate(present)
                self.assertEqual(result.returncode, 0, result.stderr)
                self.assertEqual(output.strip(), 'ready=false')
                self.assertIn('skipped', summary)
                self.assertNotIn('docs/', summary)
                self.assertIn('Settings → Secrets and variables → Actions', summary)
                self.assertIn('::warning::', result.stdout)
                missing = [name for name in self.SECRETS if name not in present]
                for name in missing:
                    self.assertIn(name, summary)
                if present:
                    self.assertNotIn(present[0], summary)
        backend = self.job_block(self.ci, 'release_backend_beta')
        for reference in ('release_ios_precondition', 'release_ios_testflight'):
            self.assertNotIn(reference, backend,
                             'the backend release must not wait on the iOS gate')

    def test_present_apple_secrets_make_the_testflight_job_run(self):
        result, output, summary = self.run_gate(self.SECRETS)
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(output.strip(), 'ready=true')
        self.assertEqual(summary.strip(), '')
        self.assertNotIn('::warning::', result.stdout)
        # The gate adds nothing to the release itself: the same reusable workflow still builds and
        # uploads, so the signing logic exists in exactly one place.
        ios = self.job_block(self.ci, 'release_ios_testflight')
        self.assertIn('uses: ./.github/workflows/mobile-release.yml', ios)
        self.assertNotIn('dotnet publish', self.ci)
        self.assertNotIn('altool', self.ci)

    def test_manual_dispatch_reports_every_missing_apple_secret_at_once(self):
        # A dispatch has no gate job to skip it, so the workflow's own first step must name every
        # missing secret in one notice rather than fail at the first step that needs one.
        script = self.step_script(self.mobile, 'Check the TestFlight secrets')
        self.assertLess(self.mobile.index('- name: Check the TestFlight secrets'),
                        self.mobile.index('- name: Checkout repository'))
        result, _, summary = self.run_script(script, ())
        self.assertNotEqual(result.returncode, 0)
        self.assertIn('::error::TestFlight upload blocked', result.stdout)
        self.assertNotIn('docs/', summary)
        for name in self.SECRETS:
            self.assertIn(name, summary)
            self.assertIn(name, result.stdout)
        result, _, summary = self.run_script(script, self.SECRETS)
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(summary.strip(), '')
        self.assertNotIn('::error::', result.stdout)

    def test_the_apple_secret_list_exists_once_and_matches_the_ci_gate(self):
        # The new step is the only presence check: the old per-step checks could only ever report
        # one secret at a time, and both lists must name the same six so they cannot drift apart.
        self.assertNotIn('is not set: add it as a repository secret', self.mobile)
        start = self.mobile.index('- name: Check the TestFlight secrets')
        end = self.mobile.index('- name: Checkout repository')
        listed = set(re.findall(r'\n          ([A-Z][A-Z0-9_]+): \$\{\{ secrets\.',
                                self.mobile[start:end]))
        gate = set(re.findall(r'\n          ([A-Z][A-Z0-9_]+): \$\{\{ secrets\.',
                              self.job_block(self.ci, 'release_ios_precondition')))
        self.assertEqual(listed, set(self.SECRETS))
        self.assertEqual(gate, listed)

    def test_a_slow_app_store_connect_does_not_fail_the_release(self):
        # Build 20261211.134726 became assignable 27m42s after upload; the 900s window failed
        # twice. Both assignment paths keep a 40-minute window, inside the 100-minute job.
        for workflow in (self.mobile, self.assign):
            self.assertIn('--assign-retry-seconds 2400', workflow)
            self.assertNotIn('docs/', workflow)
        ios = self.job_block(self.mobile, 'release_ios')
        self.assertIn('timeout-minutes: 100', ios)
        self.assertNotIn('docs/', self.job_block(self.ci, 'release_ios_precondition'))

    def test_oidc_jobs_request_id_token(self):
        for job in ('upload_artifacts', 'deploy_beta', 'rollback_beta'):
            start = self.workflow.index(job + ':')
            self.assertIn('id-token: write', self.workflow[start:start + 900], job)


    def test_ios_certificate_is_validated_before_import(self):
        # The empty-secret failure must name the secret before security import, and an expired
        # identity must fail here rather than at codesign with a less specific message.
        start = self.mobile.index('- name: Import the distribution identity')
        end = self.mobile.index('- name: Install the App Store provisioning profile')
        step = self.mobile[start:end]
        for check in ('[ ! -s "$p12" ]', 'openssl pkcs12 -in "$p12" -noout',
                      'x509 -noout -checkend 0'):
            self.assertIn(check, step)
        self.assertLess(step.index('[ ! -s "$p12" ]'), step.index('security import "$p12"'))

    def test_certificate_failure_names_the_secret_that_is_wrong(self):
        # A container that is not a .p12 and a password that does not open a real .p12 need
        # different secrets replaced. One message for both sent an operator to the wrong one.
        start = self.mobile.index('- name: Import the distribution identity')
        end = self.mobile.index('- name: Install the App Store provisioning profile')
        step = self.mobile[start:end]
        self.assertIn('does not decode to a PKCS#12 container', step)
        self.assertIn('does not open IOS_DISTRIBUTION_CERTIFICATE_P12', step)
        self.assertNotIn('is not a valid PKCS#12 file for', step)
        self.assertLess(step.index('od -An -tx1 -N1'), step.index('security import "$p12"'))

    def test_a_failed_openssl_parse_is_not_fatal_before_the_import(self):
        # The runner's openssl is LibreSSL, which reports "Error outputting keys and
        # certificates" for containers security import still accepts, so that message alone
        # must not block a release. Only a password complaint is decisive there; a real import
        # failure and an empty identity set are reported by security itself.
        start = self.mobile.index('- name: Import the distribution identity')
        end = self.mobile.index('- name: Install the App Store provisioning profile')
        step = self.mobile[start:end]
        self.assertIn('::notice::openssl cannot read this .p12', step)
        self.assertIn('security import could not add IOS_DISTRIBUTION_CERTIFICATE_P12', step)
        self.assertIn('0 valid identities found', step)

    def test_backend_release_checks_the_database_schema_before_the_alias_moves(self):
        # A model change without its migration let the deploy cut the alias over and then fail
        # readiness (release_status=partial, manual rollback required). The schema is now proven
        # against this release's own model before the first mutation.
        deploy = self.job_block(self.workflow, 'deploy_beta')
        preflight = deploy.index('- name: Require the beta database to match this release')
        self.assertLess(preflight, deploy.index('- name: Deploy and verify the configured Lambda functions'))
        step = deploy[deploy.index('- name: Require the beta database to match this release'):
                      deploy.index('- name: Deploy and verify the configured Lambda functions')]
        guard = self.step_script(deploy, 'Require the beta database to match this release')
        # The runner has no route to the database, so the check goes through the in-VPC
        # maintenance function rather than exporting a connection string to the job.
        self.assertIn('tools/deployment/invoke_maintenance.py', step)
        self.assertIn('python3 "$MAINTENANCE_INVOKER" --command dbcheck', guard)
        self.assertNotIn('DATABASE_CONNECTION_STRING', guard)
        self.assertIn('The alias has not been moved.', guard)

    def test_the_preflight_does_not_call_an_unreachable_database_schema_drift(self):
        # dbcheck exit 3 means no session was opened (transport, TLS, credentials or a bad connection
        # string), so the schema was never compared. Blaming drift sent the operator to the migration
        # workflow for a connectivity problem.
        deploy = self.job_block(self.workflow, 'deploy_beta')
        guard = self.step_script(deploy, 'Require the beta database to match this release')
        unreachable = guard.index('"$status" -eq 3')
        drift = guard.index('does not match this release' + "'" + 's schema model')
        self.assertLess(unreachable, drift)
        self.assertIn('not schema drift', guard)
        self.assertIn('Do not run the migration workflow for this.', guard)
        self.assertIn('dbcheck exit $status', guard)

    def test_the_preflight_stops_with_the_right_diagnosis_on_every_exit_code(self):
        # Run the step's own shell with a stub invoker: exit 3 must stop as connectivity, exit 1 as drift
        # and exit 0 as success. Asserting on strings in the YAML alone would miss a branch that fell through.
        deploy = self.job_block(self.workflow, 'deploy_beta')
        guard = self.step_script(deploy, 'Require the beta database to match this release')
        cases = (
            (0, 0, None, None),
            (1, 1, 'does not match this release', 'could not be reached'),
            (3, 1, 'could not be reached', 'does not match this release'),
            # The function refusing before it compared anything (busy lock) must never be drift.
            (4, 1, 'refused the schema check', 'does not match this release'),
        )
        for exit_code, expected_exit, expected_text, forbidden in cases:
            with tempfile.TemporaryDirectory() as tmp:
                stub = Path(tmp) / 'invoke_maintenance.py'
                stub.write_text('import sys\nsys.exit(' + str(exit_code) + ')\n')
                env = {name: value for name, value in os.environ.items()
                       if not name.startswith('GITHUB_')}
                env['DB_MAINTENANCE_FUNCTION'] = 'synthetic'
                env['MAINTENANCE_INVOKER'] = str(stub)
                result = subprocess.run(['bash', '-c', guard], env=env,
                                        capture_output=True, text=True)
                self.assertEqual(expected_exit, result.returncode, result.stdout + result.stderr)
                if expected_text:
                    self.assertIn(expected_text, result.stdout)
                    self.assertNotIn(forbidden, result.stdout)
                else:
                    self.assertNotIn('::error::', result.stdout)


if __name__ == '__main__':
    unittest.main()
