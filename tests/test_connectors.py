from dataclasses import replace
import io
import json
import os
from pathlib import Path
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

from configuration import ConnectionSettings, protect
from connectors import api_chat, https_endpoint, responses_text
from engine import read_roles
from providers import ProviderError


class ConnectorTests(unittest.TestCase):
    def test_grok_uses_responses_and_ignores_reasoning_items(self):
        data = {'output': [{'type': 'reasoning', 'content': [{'type': 'output_text', 'text': 'private'}]},
                           {'type': 'message', 'content': [{'type': 'output_text', 'text': 'actual'}]}]}
        self.assertEqual(responses_text(data), 'actual')
        role = SimpleNamespace(provider='grok', model='test-model', endpoint=None, api_key_env=None, thinking='low')
        with patch('connectors.http.client.HTTPSConnection') as factory:
            conn = factory.return_value
            conn.getresponse.return_value = SimpleNamespace(status=200, read=io.BytesIO(json.dumps(data).encode()).read)
            self.assertEqual(api_chat(role, [{'role': 'user', 'content': 'probe'}], lambda _: 'test-key'), 'actual')
            factory.assert_called_once_with('api.x.ai', 443, timeout=180)
            method, path, body, headers = conn.request.call_args.args
            self.assertEqual((method, path), ('POST', '/v1/responses'))
            self.assertFalse(json.loads(body)['store'])
            self.assertEqual(headers['Authorization'], 'Bearer test-key')

    def test_custom_api_rejects_credentials_and_insecure_url(self):
        for url in ('http://api.example.com/v1', 'https://user@api.example.com/v1', 'https://api.example.com/v1?key=abc'):
            with self.subTest(url=url), self.assertRaises(ProviderError):
                https_endpoint(url)
        self.assertEqual(https_endpoint('https://api.example.com/v1').path, '/v1')

    @unittest.skipUnless(os.name == 'nt', 'Windows DPAPI')
    def test_key_encrypted_and_bound_to_configured_base(self):
        with tempfile.TemporaryDirectory() as folder:
            home = Path(folder)
            service = ConnectionSettings(home/'roles.json', home)
            role = replace(read_roles(Path(__file__).parents[1]/'roles.json')['lead'], provider='openai',
                           endpoint='https://example.com/v1', model='test-model')
            service.vault.mkdir()
            cipher = protect(b'not-a-real-key')
            self.assertNotIn(b'not-a-real-key', cipher)
            service.key_path(role).write_bytes(cipher)
            self.assertEqual(service.read_key(role), 'not-a-real-key')
            self.assertIsNone(service.read_key(replace(role, endpoint='https://other.example/v1')))
