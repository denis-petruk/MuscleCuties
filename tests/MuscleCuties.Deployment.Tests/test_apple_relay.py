#!/usr/bin/env python3
"""Offline checks of the Apple relay: what it lets through, and that the server calls it by its real name."""
import json
from pathlib import Path
import re
import textwrap
import unittest
from unittest import mock

ROOT = Path(__file__).resolve().parents[2]
TEMPLATE = (ROOT / 'infra' / 'cloudformation' / 'apple-relay.yaml').read_text(encoding='utf-8')
SETTINGS = ROOT / 'services' / 'MuscleCuties.Server' / 'appsettings.json'


def load_relay():
    source = TEMPLATE.split('ZipFile: |\n', 1)[1].split('\n  BackendInvokeRelayPolicy:', 1)[0]
    module = {}
    exec(textwrap.dedent(source), module)
    return module


class AppleRelayTests(unittest.TestCase):
    def setUp(self):
        self.relay = load_relay()

    def call(self, event, status=200, body=b'{}'):
        with mock.patch('http.client.HTTPSConnection') as connection:
            connection.return_value.getresponse.return_value.status = status
            connection.return_value.getresponse.return_value.read.return_value = body
            return self.relay['handler'](event, None), connection

    def test_a_revocation_reaches_apple_unchanged(self):
        answer, connection = self.call(
            {'method': 'POST', 'path': '/auth/revoke', 'body': 'token=a%2Bb'}, 400, b'{"error":"x"}')
        self.assertEqual(answer, {'status': 400, 'body': '{"error":"x"}'})
        self.assertEqual(connection.call_args.args, ('appleid.apple.com',))
        connection.return_value.request.assert_called_once_with(
            'POST', '/auth/revoke', body=b'token=a%2Bb',
            headers={'Content-Type': 'application/x-www-form-urlencoded'})

    def test_other_calls_are_refused_before_any_connection(self):
        for method, path in [('GET', '/auth/revoke'), ('POST', '/auth/keys'), ('GET', '/'), (None, None)]:
            with mock.patch('http.client.HTTPSConnection') as connection, self.assertRaises(ValueError):
                self.relay['handler']({'method': method, 'path': path}, None)
            connection.assert_not_called()

    def test_the_relay_stays_outside_the_vpc_and_has_no_public_url(self):
        resources = TEMPLATE.split('\nResources:', 1)[1]
        self.assertNotIn('VpcConfig:', resources)
        self.assertNotIn('AWS::Lambda::Url', resources)
        self.assertNotIn('AWS::Lambda::Permission', resources)

    def test_the_server_names_the_function_the_template_creates(self):
        name = re.search(r'  FunctionName:\n    Type: String\n    Default: (\S+)', TEMPLATE).group(1)
        settings = json.loads(SETTINGS.read_text(encoding='utf-8'))
        self.assertEqual(settings['AppleSignIn']['RelayFunctionName'], name)


if __name__ == '__main__':
    unittest.main()
