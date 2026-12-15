"""Offline native-adapter tests. No executable discovery, real agents or tokens required."""

from dataclasses import replace
import io
import json
import os
from pathlib import Path
import queue
import tempfile
import threading
import time
import unittest
from unittest.mock import MagicMock, patch

import agent_sync
import connectors
from configuration import ConnectionSettings
from engine import RequestError, Role, Store, Workbench, invoke, read_roles
from machine import Toolbox
import metering
import model_catalog
import providers
from providers import ProviderError


ROOT = Path(__file__).resolve().parents[1]
TASK = [{'role': 'user', 'content': '读一下说明文档'}]


def fake_harness_desktop(local):
    """Reproduce the Windows desktop carrier layout without any runnable program."""
    app = local / 'Programs' / 'DeepSeek Harness'
    shim = app / 'resources' / 'runtime' / 'cli' / 'bin' / 'dsh.cmd'
    shim.parent.mkdir(parents=True)
    (app / 'DeepSeek Harness.exe').touch()
    (app / 'resources' / 'app.asar').touch()
    shim.write_text(
        '@echo off\nsetlocal DisableDelayedExpansion\nset "ELECTRON_RUN_AS_NODE=1"\n'
        r'"%~dp0..\..\..\..\DeepSeek Harness.exe" --expose-internals '
        r'"%~dp0..\..\..\app.asar\dsh\node_modules\@deepseek-ai\dsh-desktop-host\lib\cli.js" %*'
        '\nexit /b %errorlevel%\n', encoding='utf-8')
    return app, shim


class WorkspaceRoutingTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.workspace = self.root / '一个项目'
        self.box = Toolbox(self.root / 'prefs.json', default=self.workspace)
        self.db = Store(self.root / 'test.db')
        self.calls = []

    def capture(self, role, phase, messages, *_):
        self.calls.append(role)
        if role.native_event:
            role.native_event('工具进度')
        return '收到'

    def run_role(self, backend, *, mode='chat', **extra):
        roles = read_roles(ROOT / 'roles.json')
        roles['builder'] = replace(roles['builder'], provider=backend)
        app = Workbench(self.db, roles, self.capture, toolbox=self.box)
        self.calls.clear()
        run_id = app.start(dict(
            mode=mode, runtime='configured', local=False, force_flagship=True,
            room='group:team' if mode == 'group' else 'role:builder', role='builder',
            prompt='@builder 请读取文档', **extra,
        ))
        deadline = time.monotonic() + 5
        while app.running_ids and time.monotonic() < deadline:
            time.sleep(.01)
        run = self.db.get(run_id)
        self.assertEqual(run['status'], 'done', run['error'])
        self.assertEqual(len(self.calls), 1)
        self.assertTrue(any(e['phase'] == 'native_tool' and e['text'] == '工具进度'
                            and e['role'] == 'builder' for e in run['events']))
        role = self.calls[0]
        self.assertIsNotNone(role.cancel_check)
        self.assertIsNotNone(role.on_cancel_hook)
        self.assertIsNone(roles['builder'].workspace, 'workspace must be scoped to one turn')
        if backend == 'deepseek_harness':
            self.assertIsNone(role.model)
            self.assertIsNone(role.thinking)
            self.assertNotIn(roles['builder'].model, str(run['events']))
        return role

    def test_workspace_snapshot_for_chat_and_mentioned_group_member(self):
        for backend in ('codex', 'acp', 'claude_code', 'deepseek_harness'):
            for mode in ('chat', 'group'):
                with self.subTest(backend=backend, mode=mode):
                    role = self.run_role(backend, mode=mode, allow_cloud_tools=True)
                    self.assertEqual(Path(role.workspace), self.workspace)
                    self.assertFalse(role.allow_computer_use)

    def test_read_only_without_access_even_if_edits_are_requested(self):
        for backend in ('codex', 'acp', 'claude_code', 'deepseek_harness'):
            with self.subTest(backend=backend):
                role = self.run_role(backend, allow_cloud_tools=False, allow_workspace_edits=True)
                self.assertIsNone(role.workspace)
                self.assertFalse(role.allow_computer_use)

    def test_computer_use_never_grants_unattended_edits(self):
        for backend in ('claude_code', 'deepseek_harness'):
            with self.subTest(backend=backend):
                role = self.run_role(backend, computer_use=True)
                self.assertEqual(Path(role.workspace), self.workspace)
                self.assertFalse(role.allow_computer_use)
                self.assertIsNone(role.permission_handler)


class NativeDiscoveryTests(unittest.TestCase):
    def setUp(self):
        self.root = Path(self.enterContext(tempfile.TemporaryDirectory())) / '本机 工具'
        self.root.mkdir()
        self.env = self.enterContext(patch('os.environ', dict(os.environ) | {
            'PATH': str(self.root), 'APPDATA': str(self.root), 'LOCALAPPDATA': str(self.root),
            'AGY_CODEX_CLI': '', 'CODEX_CLI': '',
            'AGY_CLI': '', 'CLAUDE_CLI': '', 'DSH_CLI': '', 'DSH_HEADLESS_CLI': '',
            'DSH_AGENT_TOKEN_FILE': str(self.root / 'no-service'),
        }))
        self.enterContext(patch('pathlib.Path.home', return_value=self.root))
        self.enterContext(patch('subprocess.Popen', side_effect=AssertionError('unexpected spawn')))
        self.enterContext(patch('subprocess.run', side_effect=AssertionError('unexpected command')))
        self.enterContext(patch('http.client.HTTPConnection', side_effect=AssertionError('unexpected request')))
        self.manager = agent_sync.AgentHookSyncManager(self.root, home_dir=self.root)

    def executable(self, name):
        path = self.root / (name + '.cmd' if os.name == 'nt' else name)
        path.touch()
        path.chmod(0o755)
        return path

    def detect(self, provider):
        return self.manager._detect_agent(agent_sync._AGENT_MAP[provider])

    def settings_app(self):
        settings = ConnectionSettings(self.root / 'roles.json', self.root)
        self.enterContext(patch.object(settings, 'public_api_presets', return_value=[]))
        roles = {
            name: Role(name, name, '职责', '提示', provider, model='legacy-model', thinking='high')
            for name, provider in [('lead', 'demo'), ('research', 'acp'), ('builder', 'codex'),
                                   ('verifier', 'claude_code'), ('writer', 'deepseek_harness')]
        }
        return settings, Workbench(Store(self.root / 'test.db'), roles, MagicMock())

    def test_apply_unconfigured_preserves_custom_native_commands(self):
        settings, app = self.settings_app()
        for key in ('AGY_CLI', 'AGY_CODEX_CLI', 'CLAUDE_CLI', 'DSH_HEADLESS_CLI'):
            self.env[key] = f' "{self.executable(key)}" '
        result = settings.update(app, {'id': 'lead', 'provider': 'codex', 'model': 'new',
                                       'apply_scope': 'unconfigured'})
        self.assertEqual(result['applied_roles'], ['lead'])
        for role_id in ('research', 'builder', 'verifier', 'writer'):
            self.assertEqual(app.roles[role_id].model, 'legacy-model')
        self.env['CODEX_CLI'] = self.env.pop('AGY_CODEX_CLI')
        self.assertTrue(settings._role_is_usable(app.roles['builder']))
        self.env['DSH_CLI'] = self.env.pop('DSH_HEADLESS_CLI')
        self.assertTrue(settings._role_is_usable(app.roles['writer']))

    def test_apply_unconfigured_uses_service_metadata_and_skips_invalid_commands(self):
        settings, app = self.settings_app()
        self.executable('antigravity')
        self.executable('codex')
        self.executable('dsh')
        self.env['CODEX_CLI'] = self.env['DSH_HEADLESS_CLI'] = str(self.root / 'missing.exe')
        token = self.root / 'service-file'
        self.env['DSH_AGENT_TOKEN_FILE'] = f'"{token}"'
        token.touch()
        self.assertFalse(settings._role_is_usable(app.roles['writer']))
        token.write_text('stub', encoding='utf-8')
        with patch.object(Path, 'read_text', side_effect=AssertionError('do not read tokens')):
            result = settings.update(app, {'id': 'lead', 'provider': 'demo', 'apply_scope': 'unconfigured'})
        self.assertEqual(result['applied_roles'], ['lead', 'research', 'builder', 'verifier'])
        self.assertEqual(app.roles['writer'].provider, 'deepseek_harness')

    def test_harness_shows_default_but_keeps_saved_fields_after_tune_and_edit(self):
        settings, app = self.settings_app()
        settings.update(app, {'id': 'lead', 'name': '总管'})
        opts = settings.model_choices(app, 'writer')
        self.assertEqual((opts['model'], opts['thinking']), ('default', None))
        self.assertEqual([(m['id'], m['levels']) for m in opts['choices']], [('default', [])])
        tune = dict(id='writer', provider='deepseek_harness', model='default', thinking=None,
                    previous_model='default', previous_thinking=None)
        with self.assertRaises(RequestError):
            settings.tune(app, dict(tune, thinking='high'))
        with self.assertRaises(RequestError):
            settings.tune(app, dict(tune, model='deepseek-chat'))
        settings.tune(app, tune)
        visible = next(r for r in settings.public_roles(app) if r['id'] == 'writer')
        self.assertEqual((visible['model'], visible['thinking']), ('default', None))
        settings.update(app, dict(visible, name='新名字'))
        for role in (app.roles['writer'], read_roles(settings.path)['writer']):
            self.assertEqual((role.name, role.model, role.thinking), ('新名字', 'legacy-model', 'high'))

    def test_changing_provider_or_endpoint_does_not_carry_an_implicit_key_env(self):
        settings, app = self.settings_app()
        original = {'id': 'lead', 'provider': 'openai', 'endpoint': 'https://a.invalid/v1',
                    'api_key_env': 'STAR_TEST_KEY'}
        settings.update(app, original)
        settings.update(app, {'id': 'lead', 'name': '改名', 'endpoint': 'https://a.invalid/v1/'})
        self.assertEqual(app.roles['lead'].api_key_env, 'STAR_TEST_KEY')
        settings.update(app, {'id': 'lead', 'endpoint': 'https://b.invalid/v1'})
        self.assertIsNone(app.roles['lead'].api_key_env)
        settings.update(app, original)
        settings.update(app, {'id': 'builder', 'provider': 'grok', 'apply_scope': 'all'})
        self.assertIsNone(app.roles['lead'].api_key_env)

    def test_key_import_only_fills_missing_roles_and_saves_for_requested_destination(self):
        settings, app = self.settings_app()
        app.roles = {key: replace(role, provider='bundled') for key, role in app.roles.items()}
        app.roles['writer'] = replace(app.roles['writer'], provider='demo')
        original_lead = app.roles['lead']
        payload = {'id': 'lead', 'provider': 'openai', 'endpoint': 'https://api.invalid/v1',
                   'model': 'new', 'key': 'stub', 'apply_scope': 'unconfigured', 'only_unconfigured': True}
        with patch.object(settings, '_save_vault_key') as save:
            result = settings.update(app, payload)
        save.assert_called_once_with('openai', payload['endpoint'], 'stub')
        self.assertEqual(result['applied_roles'], ['writer'])
        self.assertEqual(app.roles['lead'], original_lead)
        self.assertEqual(app.roles['writer'].model, 'new')
        with patch.object(settings, '_save_vault_key') as save, patch('configuration.atomic_write') as write:
            with patch.object(settings, 'configured', return_value=True):
                result = settings.update(app, dict(payload, key='rotated'))
        self.assertEqual(result['applied_roles'], [])
        save.assert_called_once_with('openai', payload['endpoint'], 'rotated')
        write.assert_not_called()
        result = settings.update(app, dict(payload, key='', only_unconfigured=False))
        self.assertIn('lead', result['applied_roles'])
        self.assertEqual(app.roles['lead'].provider, 'openai')

    def test_acp_detection_catalog_and_chat_use_same_command(self):
        self.executable('antigravity')
        self.assertFalse(self.detect('acp')[0], 'an editor alone is not the ACP command')
        agy = self.executable('agy')
        custom = self.executable('custom')
        for value, expected in [('', agy), (' "custom" ', custom), (f' "{custom}" ', custom)]:
            with self.subTest(setting=value):
                self.env['AGY_CLI'] = value
                self.assertTrue(self.detect('acp')[0])
                with patch('subprocess.run') as run:
                    run.return_value.stdout = 'sample-high\tSample (high)\nsample-low\tSample (low)\n'
                    run.return_value.returncode = 0
                    self.assertEqual(model_catalog.acp_models(), [
                        {'id': 'sample', 'label': 'Sample', 'levels': ['low', 'high']}])
                    self.assertEqual(run.call_args.args[0], [str(expected), 'models'])
                role = Role('lead', '总管', '', '', 'acp')
                with patch('subprocess.Popen', side_effect=OSError('stub launch')) as spawn:
                    with self.assertRaisesRegex(ProviderError, '无法启动'):
                        providers.acp_chat(role, TASK)
                    self.assertEqual(spawn.call_args.args[0][0], str(expected))

    def test_invalid_setting_never_picks_another_program(self):
        for provider, setting, command in [('acp', 'AGY_CLI', 'agy'), ('claude_code', 'CLAUDE_CLI', 'claude'),
                                            ('deepseek_harness', 'DSH_CLI', 'dsh')]:
            with self.subTest(setting=setting):
                self.executable(command)
                self.env[setting] = str(self.root / 'missing.exe')
                self.assertFalse(self.detect(provider)[0])
        with self.assertRaises(ProviderError):
            model_catalog.acp_models()
        with self.assertRaises(ProviderError):
            connectors.claude_code_chat(Role('lead', '总管', '', '', 'claude_code'), TASK)

    @unittest.skipUnless(os.name == 'nt', 'Windows executable suffixes')
    def test_windows_only_local_executables_and_quoted_path_directories(self):
        exe = self.executable('agy')
        self.env['PATH'] = f'"{self.root}"'
        self.assertTrue(self.detect('acp')[0])
        self.assertEqual(providers.resolve_cli_command('agy'), str(exe))
        for name in ('agy.ps1', 'agy.txt'):
            script = self.root / name
            script.touch()
            self.env['AGY_CLI'] = str(script)
            self.assertFalse(self.detect('acp')[0])

    def test_invalid_headless_override_and_custom_token_location(self):
        self.executable('dsh')
        self.env['DSH_HEADLESS_CLI'] = str(self.root / 'missing.cmd')
        installed, running, hint = self.detect('deepseek_harness')
        self.assertFalse(installed or running)
        self.assertIn('DSH_HEADLESS_CLI', hint)
        service = self.root / 'custom-token'
        service.touch()
        self.env['DSH_AGENT_TOKEN_FILE'] = f' "{service}" '
        self.assertFalse(self.detect('deepseek_harness')[1])
        service.write_text('stub', encoding='utf-8')
        with patch('agent_sync._dsh_health_ok', return_value=True), \
                patch.object(Path, 'read_text', side_effect=AssertionError('do not read tokens')):
            installed, running, hint = self.detect('deepseek_harness')
        self.assertTrue(installed and running)
        self.assertIn('DSH_HEADLESS_CLI', hint)
        self.assertEqual(connectors._dsh_token_file(), service)

    @unittest.skipUnless(os.name == 'nt', 'Windows DeepSeek Harness desktop carrier')
    def test_harness_desktop_beats_path_wrapper_but_respects_explicit_command(self):
        self.env.pop('DSH_AGENT_TOKEN_FILE')
        self.env.pop('DSH_AGENT_API', None)
        wrapper = self.executable('dsh')
        wrapper.write_text('node dsh-task.mjs %*', encoding='utf-8')
        _, shim = fake_harness_desktop(self.root)
        self.assertEqual(connectors._dsh_desktop_binary(), str(shim))
        self.assertEqual(connectors._native_cli_binary('DSH_CLI', 'dsh'), str(shim))
        self.assertEqual(connectors._dsh_headless_binary(str(shim)), str(shim))
        with patch('agent_sync._dsh_token_file', side_effect=AssertionError('unexpected legacy service')):
            installed, running, hint = self.detect('deepseek_harness')
        self.assertTrue(installed)
        self.assertFalse(running)
        self.assertIn('桌面版内置 CLI', hint)
        self.assertIn('只读', hint)
        self.env['DSH_CLI'] = f'"{wrapper}"'
        self.assertEqual(connectors._native_cli_binary('DSH_CLI', 'dsh'), str(wrapper))
        self.assertFalse(connectors._dsh_headless_binary(str(wrapper)))
        custom = self.executable('custom')
        self.env['DSH_HEADLESS_CLI'] = str(custom)
        self.assertEqual(connectors._dsh_headless_binary(str(shim)), str(custom))

    @unittest.skipUnless(os.name == 'nt', 'Windows DeepSeek Harness desktop carrier')
    def test_harness_desktop_requires_complete_install_and_matching_launcher(self):
        app, shim = fake_harness_desktop(self.root)
        for path in (app / 'DeepSeek Harness.exe', app / 'resources' / 'app.asar', shim):
            with self.subTest(missing=path.name):
                contents = path.read_bytes()
                path.unlink()
                self.assertEqual(connectors._dsh_desktop_binary(), '')
                path.write_bytes(contents)
        shim.write_text('node dsh-task.mjs %*', encoding='utf-8')
        self.assertEqual(connectors._dsh_desktop_binary(), '')
        self.assertFalse(connectors._dsh_headless_binary(str(shim)))

    def test_bad_local_service_address_cannot_break_discovery(self):
        token = self.root / 'stub'
        token.write_text('stub', encoding='utf-8')
        self.env['DSH_AGENT_TOKEN_FILE'] = str(token)
        for url in ('http://[', 'http://localhost:abc', 'http://localhost:0', 'https://example.invalid'):
            with self.subTest(url=url):
                self.env['DSH_AGENT_API'] = url
                self.assertFalse(self.detect('deepseek_harness')[1])


class CliDiscoveryTests(unittest.TestCase):
    def test_codex_explicit_precedence(self):
        with patch('os.environ', dict(os.environ) | {'AGY_CODEX_CLI': ' "first" ', 'CODEX_CLI': 'second'}), \
                patch('connectors.resolve_cli_command', side_effect=lambda name: name):
            self.assertEqual(connectors.codex_binary(), 'first')
            os.environ.pop('AGY_CODEX_CLI')
            self.assertEqual(connectors.codex_binary(), 'second')

    @unittest.skipUnless(os.name == 'nt', 'Windows npm launchers')
    def test_codex_npm_shim_not_on_path(self):
        with tempfile.TemporaryDirectory() as tmp, \
                patch('os.environ', dict(os.environ) | {'APPDATA': tmp, 'LOCALAPPDATA': tmp, 'PATH': tmp,
                                        'AGY_CODEX_CLI': '', 'CODEX_CLI': ''}):
            exe = Path(tmp) / 'npm' / 'codex.cmd'
            exe.parent.mkdir()
            exe.touch()
            self.assertEqual(connectors.codex_binary(), str(exe))

    def test_dsh_requires_matching_shim_and_package(self):
        with tempfile.TemporaryDirectory() as tmp, patch('os.environ', dict(os.environ) | {'DSH_HEADLESS_CLI': ''}):
            root = Path(tmp)
            exe = root / 'dsh.cmd'
            manifest = root / 'node_modules' / '@deepseek-ai' / 'dsh' / 'package.json'
            manifest.parent.mkdir(parents=True)
            manifest.write_text('{"name":"@deepseek-ai/dsh"}', encoding='utf-8')
            exe.write_text('dispatch-one-argument', encoding='utf-8')
            self.assertFalse(connectors._dsh_headless_binary(exe))
            exe.write_text(r'node_modules\@deepseek-ai\dsh\dist\index.js', encoding='utf-8')
            self.assertEqual(connectors._dsh_headless_binary(exe), str(exe.resolve()))
            manifest.write_text('{}', encoding='utf-8')
            self.assertFalse(connectors._dsh_headless_binary(exe))

    def test_harness_runner_auth_rejection_is_not_desktop_logout(self):
        for status in (401, 403):
            with self.subTest(status=status), patch('connectors.http.client.HTTPConnection') as http:
                http.return_value.getresponse.return_value.status = status
                with self.assertRaisesRegex(ProviderError, '本机服务拒绝了连接') as error:
                    connectors._dsh_http_task('http://127.0.0.1:7000/task', 'stub', 'hello')
                self.assertNotIn('登录', str(error.exception))
                http.return_value.close.assert_called_once()

    def test_http_cancellation_interrupts_socket_and_unregisters_hook(self):
        cancelled = threading.Event()
        closed = threading.Event()
        unhook = MagicMock()
        hooks = []
        with patch('connectors.http.client.HTTPConnection') as connection:
            conn = connection.return_value
            resp = conn.getresponse.return_value
            resp.status = 200

            def read(_):
                cancelled.set()
                hooks[0]()
                return b'{"reply":"late"}'

            conn.close.side_effect = closed.set
            resp.read.side_effect = read
            with self.assertRaisesRegex(ProviderError, '停止'):
                connectors._dsh_http_task(
                    'http://127.0.0.1:8800/task', 'stub', 'test',
                    cancel_check=cancelled.is_set, on_cancel_hook=lambda fn: hooks.append(fn) or unhook,
                )
            self.assertTrue(closed.wait(2))
            self.assertTrue(conn.sock.shutdown.called)
            unhook.assert_called_once()


class ModelListCredentialsTests(unittest.TestCase):
    def setUp(self):
        root = Path(self.enterContext(tempfile.TemporaryDirectory()))
        self.settings = ConnectionSettings(root / 'roles.json', root)
        self.app = MagicMock()
        self.app.roles = {'lead': Role('lead', '总管', '', '', 'openai', endpoint='https://test.invalid/v1',
                                      api_key_env='STAR_TEST_KEY')}
        self.enterContext(patch('os.environ', {'STAR_TEST_KEY': 'role', 'DEEPSEEK_API_KEY': 'preset',
                                               'XAI_API_KEY': 'xai', 'OPENCODE_API_KEY': 'go'}))
        self.vault = self.enterContext(patch.object(self.settings, 'read_key_for', return_value=None))
        self.fetch = self.enterContext(patch('configuration.fetch_remote_models', return_value=['stub']))

    def key_sent(self, **params):
        self.settings.fetch_provider_models(self.app, params)
        return self.fetch.call_args.args[1]

    def test_only_matching_preset_or_role_can_supply_implicit_key(self):
        self.assertEqual(self.key_sent(preset='deepseek'), 'preset')
        self.assertEqual(self.key_sent(preset='deepseek', endpoint='https://api.deepseek.com/v1/'), 'preset')
        self.assertEqual(self.key_sent(role_id='lead', endpoint='https://test.invalid/v1/'), 'role')
        for endpoint in ('https://other.invalid/v1', 'https://test.invalid/V1',
                         'https://test.invalid:444/v1', 'https://test.invalid/v1/subpath'):
            with self.subTest(endpoint=endpoint):
                self.assertEqual(self.key_sent(role_id='lead', preset='deepseek', endpoint=endpoint), '')
        self.assertEqual(self.key_sent(preset='deepseek', provider='ollama', endpoint='http://127.0.0.1'), '')
        self.assertEqual(self.key_sent(role_id='lead', provider='lmstudio', endpoint='https://test.invalid/v1'), '')
        self.assertEqual(self.key_sent(preset='deepseek', provider='codex', endpoint='https://api.deepseek.com/v1'), '')

    def test_fixed_provider_vault_and_env_are_scoped_to_official_address(self):
        for provider, key in [('grok', 'xai'), ('opencode', 'go')]:
            with self.subTest(provider=provider):
                self.vault.return_value = None
                self.assertEqual(self.key_sent(provider=provider), key)
                self.assertEqual(self.key_sent(provider=provider, endpoint='https://other.invalid/v1'), '')
                self.vault.return_value = 'stored'
                self.assertEqual(self.key_sent(provider=provider), 'stored')
                self.vault.reset_mock()
                self.assertEqual(self.key_sent(provider=provider, endpoint='https://other.invalid/v1'), '')
                self.vault.assert_not_called()

    def test_explicit_and_destination_specific_keys_still_work(self):
        self.vault.return_value = 'destination'
        self.assertEqual(self.key_sent(preset='deepseek', endpoint='https://other.invalid/v1'), 'destination')
        self.vault.assert_called_once_with('openai', 'https://other.invalid/v1')
        self.vault.reset_mock()
        self.assertEqual(self.key_sent(preset='deepseek', endpoint='https://other.invalid/v1', key='override'), 'override')
        self.vault.assert_not_called()


def fake_process(*events, exit_code=0, stderr=''):
    p = MagicMock()
    p.stdin = io.StringIO()
    p.stdout = io.StringIO(''.join(json.dumps(e, ensure_ascii=False) + '\n' for e in events))
    p.stderr = io.StringIO(stderr)
    p.returncode = p.wait.return_value = p.poll.return_value = exit_code
    return p


class NativeWorkbenchStreamTests(unittest.TestCase):
    """Run Workbench and the real adapters with in-memory RPC frames and JSON lines."""

    def setUp(self):
        root = Path(self.enterContext(tempfile.TemporaryDirectory()))
        self.root = root
        self.enterContext(patch('os.environ', {
            'AGY_ACP_POOL': '0', 'DSH_HEADLESS_CLI': 'stub', 'DSH_AGENT_TOKEN_FILE': str(root / 'absent'),
        }))
        self.enterContext(patch.object(Path, 'home', return_value=root))
        for target in ('subprocess.Popen', 'http.client.HTTPConnection', 'http.client.HTTPSConnection'):
            self.enterContext(patch(target, side_effect=AssertionError('unexpected process or connection')))
        self.enterContext(patch('connectors.codex_binary', return_value='stub'))
        self.enterContext(patch('connectors._native_cli_binary', side_effect=lambda name, *args: name))
        self.enterContext(patch('connectors._spawn_cli', side_effect=self.json_lines))
        self.enterContext(patch('connectors._finish_cli_job', return_value=True))
        self.enterContext(patch.object(providers.ACP, '__init__', self.init_rpc))
        self.enterContext(patch.object(providers.ACP, 'send', self.send_rpc))
        self.enterContext(patch.object(providers.ACP, 'close', lambda client: None))

    @staticmethod
    def init_rpc(client, command, cwd, **opts):
        client.counter = 0
        client.inbox = queue.Queue()
        client.cancel_check = opts.get('cancel_check')

    @staticmethod
    def send_rpc(client, packet):
        # Keep request(), next_notification() and their actual cancellation checks in the loop.
        method = packet['method']
        if method == 'initialized':
            return
        result = {'initialize': {'protocolVersion': 1}, 'thread/start': {'thread': {'id': 't'}},
                  'session/new': {'sessionId': 's'}, 'session/prompt': {'stopReason': 'end_turn'},
                  'turn/start': {}}[method]
        if method == 'session/prompt':
            for kind, text in [('agent_thought_chunk', '准备中'), ('agent_message_chunk', '回复完成')]:
                update = {'sessionUpdate': kind, 'content': {'type': 'text', 'text': text}}
                client.inbox.put({'method': 'session/update', 'params': {'sessionId': 's', 'update': update}})
        client.inbox.put({'id': packet['id'], 'result': result})
        if method == 'turn/start':
            for kind, data in [
                ('item/reasoning/textDelta', {'delta': '准备中'}),
                ('item/agentMessage/delta', {'delta': '回复完成'}),
                ('item/completed', {'item': {'type': 'agentMessage', 'text': '回复完成'}}),
                ('turn/completed', {'turn': {'status': 'completed'}}),
            ]:
                client.inbox.put({'method': kind, 'params': {'threadId': 't', **data}})

    def json_lines(self, argv, **opts):
        if argv[0] == 'CLAUDE_CLI':
            return fake_process(
                {'type': 'stream_event', 'event': {'type': 'content_block_delta',
                    'delta': {'type': 'thinking_delta', 'thinking': '准备中'}}},
                {'type': 'stream_event', 'event': {'type': 'content_block_delta',
                    'delta': {'type': 'text_delta', 'text': '回复完成'}}},
                {'type': 'result', 'result': '回复完成'})
        self.assertEqual(argv[0], 'DSH_HEADLESS_CLI')
        return fake_process(
            {'type': 'session', 'cwd': str(opts['cwd']), 'sessionId': 's'},
            {'type': 'thinking', 'text': '准备中'}, {'type': 'text', 'text': '回复完成'},
            {'type': 'final', 'reason': {'kind': 'completed'}, 'sessionId': 's', 'text': '回复完成'})

    def check_turn(self, backend, mode, cancel):
        roles = read_roles(ROOT / 'roles.json')
        roles['builder'] = replace(roles['builder'], provider=backend, model=None, thinking=None, skills=())
        box = Toolbox(self.root / 'settings.json', default=self.root / 'ws')
        wb = Workbench(Store(self.root / f'{backend}.db'), roles, invoke, toolbox=box)
        ready, release = threading.Event(), threading.Event()
        append = wb.append_output

        def pause_on_reply(rid, member, kind, text):
            append(rid, member, kind, text)
            if kind == 'reply' and text:
                ready.set()
                release.wait(timeout=6)

        wb.append_output = pause_on_reply
        rid = wb.start(dict(mode=mode, room='group:team' if mode == 'group' else 'role:builder',
                            role='builder', prompt='@builder 流式测试', runtime='configured',
                            force_flagship=True, local=False, allow_cloud_tools=True))
        try:
            self.assertTrue(ready.wait(timeout=4), wb.store.get(rid)['error'])
            live = {part['kind']: part['text'] for part in wb.output(rid)}
            self.assertEqual(live, {'thought': '准备中', 'reply': '回复完成'})
            if cancel:
                box.cancel_run(rid)
        finally:
            release.set()
            deadline = time.monotonic() + 5
            while wb.running_ids and time.monotonic() < deadline:
                time.sleep(.01)
        self.assertFalse(wb.running_ids or wb.live_output or box.cancel_hooks)
        run = wb.store.get(rid)
        self.assertEqual(run['roles'], ['builder'])
        if cancel:
            self.assertIn(run['status'], ('failed', 'cancelled'))
            self.assertFalse(run['result'])
            self.assertIn('停止', run['error'])
        else:
            self.assertEqual(run['status'], 'done', run['error'])
            self.assertEqual(run['result'].count('回复完成'), 1)

    def check_backends(self, mode, cancel):
        for backend in ('codex', 'acp', 'claude_code', 'deepseek_harness'):
            with self.subTest(backend=backend):
                self.check_turn(backend, mode, cancel)

    def test_chat_stream(self):
        self.check_backends('chat', False)

    def test_chat_stop_during_stream(self):
        self.check_backends('chat', True)

    def test_group_stream(self):
        self.check_backends('group', False)

    def test_group_stop_during_stream(self):
        self.check_backends('group', True)


class NativeCliAdapterTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.output, self.events, self.thought = [], [], []
        self.role = Role(
            'builder', '助手', '实施', '你是助手', 'claude_code', workspace=str(self.root),
            stream_reply=self.output.append, stream_thought=self.thought.append, native_event=self.events.append,
        )
        self.dsh = replace(self.role, provider='deepseek_harness', model='legacy-model', thinking='high')
        self.env = self.enterContext(patch('os.environ', dict(os.environ) | {
            'LOCALAPPDATA': str(self.root), 'DSH_CLI': '', 'DSH_AGENT_API': '',
            'DSH_AGENT_TOKEN_FILE': str(self.root / 'no-token'),
            'DSH_HEADLESS_CLI': 'fake-headless',
        }))
        self.resolve = self.enterContext(patch('connectors._native_cli_binary', return_value='fake-cli'))
        self.spawn = self.enterContext(patch('connectors.subprocess.Popen'))
        self.stop = self.enterContext(patch('connectors._terminate_proc_tree'))
        self.health = self.enterContext(patch('connectors._dsh_health_ok', return_value=False))
        self.http = self.enterContext(patch('connectors._dsh_http_task'))

    def test_claude_restricts_tools_and_reports_tool_once(self):
        tool = {'type': 'tool_use', 'name': 'Read', 'id': 'call-a', 'input': {'details': 'not-for-log'}}
        self.spawn.return_value = fake_process(
            {'type': 'stream_event', 'event': {'type': 'content_block_start', 'content_block': tool}},
            {'type': 'assistant', 'message': {'content': [tool]}},
            {'type': 'stream_event', 'event': {'type': 'content_block_delta',
                                             'delta': {'type': 'text_delta', 'text': '结果'}}},
            {'type': 'result', 'result': '结果'},
        )
        self.assertEqual(connectors.claude_code_chat(self.role, TASK), '结果')
        argv = self.spawn.call_args.args[0]
        self.assertEqual(self.spawn.call_args.kwargs['cwd'], str(self.root))
        self.assertIn('--restricted', argv)
        self.assertIn('--strict-mcp-config', argv)
        self.assertEqual(argv[argv.index('--tools') + 1], 'Read,Glob,Grep')
        self.assertNotIn('--allowedTools', argv)
        self.assertEqual(self.events, ['Claude Code · Read'])
        self.assertEqual(self.output, ['结果'])

    def test_claude_chat_outside_project_uses_scratch_and_no_local_tools(self):
        self.spawn.return_value = fake_process({'type': 'result', 'result': '收到'})
        self.assertEqual(connectors.claude_code_chat(replace(self.role, workspace=None), TASK), '收到')
        argv = self.spawn.call_args.args[0]
        self.assertNotEqual(self.spawn.call_args.kwargs['cwd'], str(self.root))
        self.assertEqual(argv[argv.index('--tools') + 1], '')
        self.assertEqual(self.output, ['收到'])

    def test_large_prompt_and_stream_do_not_block_each_other(self):
        drained = threading.Event()
        written = threading.Event()
        prompt_size = 160_000
        text = 'x' * prompt_size
        process = fake_process()

        class Input(io.StringIO):
            def write(self, value):
                if drained.wait(2) and value.endswith(text):
                    written.set()
                return len(value)

        def output():
            event = {'type': 'stream_event', 'event': {'type': 'content_block_delta',
                     'delta': {'type': 'text_delta', 'text': '进'}}}
            for _ in range(400):
                yield json.dumps(event)
            drained.set()
            written.wait(2)
            yield json.dumps({'type': 'result', 'result': '已完成'})

        process.stdout = output()
        process.stdin = Input()
        self.spawn.return_value = process
        reply = connectors.claude_code_chat(self.role, [{'role': 'user', 'content': text}])
        self.assertTrue(written.is_set())
        self.assertEqual(self.output, ['进'] * 400)
        self.assertEqual(reply, '已完成')
        self.assertTrue(process.stdin.closed)

    def test_claude_bad_exit_rejects_partial_text(self):
        self.spawn.return_value = fake_process(
            {'type': 'assistant', 'message': {'content': [{'type': 'text', 'text': '未完成'}]}},
            exit_code=1,
        )
        with self.assertRaises(ProviderError):
            connectors.claude_code_chat(self.role, TASK)

    def test_claude_requires_a_valid_terminal_result_even_on_zero_exit(self):
        partial = {'type': 'stream_event', 'event': {'type': 'content_block_delta',
                   'delta': {'type': 'text_delta', 'text': '未完成'}}}
        for tail in ['', '{"type":"result","result":"secret', '{"type":"result","result":null}',
                     '{"type":"result","subtype":"error_max_turns","result":"secret"}']:
            with self.subTest(tail=tail):
                proc = fake_process()
                proc.stdout = io.StringIO(json.dumps(partial) + '\n' + tail)
                self.spawn.return_value = proc
                self.spawn.reset_mock()
                with self.assertRaises(ProviderError) as error:
                    connectors.claude_code_chat(self.role, TASK)
                self.assertNotIn('secret', str(error.exception))
                self.spawn.assert_called_once()

    def test_old_claude_never_retried_with_looser_permissions(self):
        self.spawn.return_value = fake_process(exit_code=1, stderr='unknown option --restricted\nsensitive text')
        with self.assertRaisesRegex(ProviderError, '更新') as error:
            connectors.claude_code_chat(self.role, TASK)
        self.assertNotIn('sensitive', str(error.exception))
        self.spawn.assert_called_once()

    def test_headless_keeps_final_even_with_earlier_commentary_and_incomplete_usage(self):
        events = self.example_stream()
        del events[3]['usage']
        events[5]['text'] = '早期进度'
        self.spawn.return_value = fake_process(*events)
        with metering.capture() as usage:
            self.assertEqual(connectors.deepseek_harness_chat(self.dsh, TASK), '完成')
        self.assertTrue(usage['estimated'])

    def test_legacy_prompt_file_used_for_chat_only_and_removed_afterwards(self):
        self.env.pop('DSH_HEADLESS_CLI', None)
        self.resolve.return_value = str(self.root / 'custom-wrapper.cmd')

        def launch(argv, **kwargs):
            file = Path(argv[1])
            self.assertNotEqual(file.parent, self.root)
            self.assertEqual(file.parent, Path(kwargs['cwd']))
            self.assertIn(TASK[0]['content'], file.read_text(encoding='utf-8'))
            proc = fake_process()
            proc.stdout = io.StringIO('收到\n')
            return proc

        self.spawn.side_effect = launch
        with metering.capture() as usage:
            self.assertEqual(connectors.deepseek_harness_chat(replace(self.dsh, workspace=None), TASK), '收到')
        self.assertNotIn('model', usage)
        self.assertFalse(Path(self.spawn.call_args.args[0][1]).exists())
        self.assertEqual(self.output, ['收到'])

    def test_cancel_hook_wakes_reader_and_is_unregistered(self):
        stopped = threading.Event()
        unhook = MagicMock()
        hooks = []

        def delayed_stdout():
            hooks[0]()
            stopped.wait(timeout=2)
            yield '{}'

        self.spawn.return_value = fake_process()
        self.spawn.return_value.stdout = delayed_stdout()
        self.stop.side_effect = lambda proc: stopped.set()
        with self.assertRaisesRegex(ProviderError, '停止'):
            connectors.deepseek_harness_chat(replace(self.dsh, on_cancel_hook=lambda fn: hooks.append(fn) or unhook),
                                            TASK)
        unhook.assert_called_once()
        self.assertTrue(stopped.is_set())
        self.assertEqual(self.output, [])

    def example_stream(self, reason='completed'):
        return [
            {'type': 'session', 'cwd': str(self.root), 'sessionId': 's'},
            {'type': 'tool_call', 'tool': 'read_file', 'input': {'body': 'private'}},
            {'type': 'tool_result', 'status': 'completed', 'result': 'private'},
            {'type': 'status', 'phase': 'step_end', 'usage': {'inputTokens': 11, 'outputTokens': 7}},
            {'type': 'thinking', 'text': '准备中'},
            {'type': 'text', 'text': '完成'},
            {'type': 'status', 'phase': 'step_end', 'usage': {'inputTokens': 32, 'outputTokens': 9}},
            {'type': 'final', 'sessionId': 's', 'reason': {'kind': reason}, 'text': '完成'},
        ]

    def test_official_headless_requires_the_requested_project_and_read_only(self):
        self.spawn.return_value = fake_process(*self.example_stream())
        with metering.capture() as usage:
            self.assertEqual(connectors.deepseek_harness_chat(self.dsh, TASK), '完成')
        self.assertEqual((usage['input'], usage['output']), (43, 16))
        self.assertNotIn('model', usage)
        self.health.assert_not_called()
        self.http.assert_not_called()
        argv = self.spawn.call_args.args[0]
        self.assertEqual(self.spawn.call_args.kwargs['cwd'], str(self.root))
        self.assertIn('headless', argv)
        self.assertIn('--json', argv)
        self.assertEqual(argv[argv.index('--permission-mode') + 1], 'read-only')
        self.assertEqual(argv[argv.index('--approval-policy') + 1], 'never')
        self.assertNotIn(TASK[0]['content'], str(argv))
        self.assertEqual(self.output, ['完成'])
        self.assertEqual(self.thought, ['准备中'])
        self.assertEqual(self.events, ['DeepSeek Harness · read_file'])

    @unittest.skipUnless(os.name == 'nt', 'Windows DeepSeek Harness desktop carrier')
    def test_desktop_login_overlay_is_private_to_one_read_only_invocation(self):
        for key in ('DSH_CLI', 'DSH_HEADLESS_CLI', 'DSH_AGENT_API', 'DSH_AGENT_TOKEN_FILE', 'ELECTRON_RUN_AS_NODE'):
            self.env.pop(key, None)
        local = self.root / '本机 应用'
        self.env['LOCALAPPDATA'] = str(local)
        app, shim = fake_harness_desktop(local)
        self.resolve.return_value = str(shim)
        self.health.return_value = True
        token = self.enterContext(patch('connectors._dsh_token_file')).return_value
        token.is_file.return_value = True
        token.read_text.side_effect = AssertionError('do not read legacy token for desktop CLI')
        self.enterContext(patch('pathlib.Path.home', return_value=self.root))
        project, temp = self.root / '项目 测试', self.root / '临时 目录'
        project.mkdir()
        temp.mkdir()
        self.enterContext(patch('tempfile.tempdir', str(temp)))
        entry = app / 'resources' / 'app.asar' / 'dsh' / 'node_modules' / '@deepseek-ai' / 'dsh-desktop-host' / 'lib' / 'cli.js'
        overlays = []

        def launch(argv, **kwargs):
            overlay = Path(argv[6])
            self.assertTrue(overlay.is_absolute())
            self.assertFalse(overlay.is_relative_to(project))
            self.assertEqual(list(map(str, argv)), [
                str(app / 'DeepSeek Harness.exe'), '--expose-internals', str(entry),
                '--profile', 'headless', '--patch', str(overlay), '--json',
                '--permission-mode', 'read-only', '--approval-policy', 'never', '-',
            ])
            self.assertEqual(kwargs['env']['ELECTRON_RUN_AS_NODE'], '1')
            self.assertNotIn('ELECTRON_RUN_AS_NODE', os.environ)
            self.assertEqual(overlay.read_text(encoding='utf-8').strip().splitlines(), [
                '- id: credentials', '  disabled: false',
                '- id: authorization', '  disabled: false',
                '- id: deepseek-account', '  disabled: false',
            ])
            overlays.append(overlay)
            cwd = Path(kwargs['cwd'])
            if workspace:
                self.assertEqual(cwd, project)
            else:
                self.assertTrue(cwd.is_relative_to(temp))
            if fail:
                return fake_process({'type': 'error', 'message': 'ACCOUNT_SIGN_IN_REQUIRED'}, exit_code=1)
            frames = self.example_stream()
            frames[0]['cwd'] = str(cwd)
            return fake_process(*frames)

        self.spawn.side_effect = launch
        for workspace, fail in ((None, False), (str(project), False), (str(project), True)):
            with self.subTest(workspace=workspace, fail=fail):
                self.spawn.reset_mock()
                role = replace(self.dsh, workspace=workspace)
                if fail:
                    with self.assertRaises(ProviderError):
                        connectors.deepseek_harness_chat(role, TASK)
                else:
                    self.assertEqual(connectors.deepseek_harness_chat(role, TASK), '完成')
                self.spawn.assert_called_once()
                self.assertFalse(overlays[-1].exists())
                self.assertNotIn('ELECTRON_RUN_AS_NODE', os.environ)
        self.assertEqual(len(set(overlays)), 3)
        token.read_text.assert_not_called()
        self.health.assert_not_called()
        self.http.assert_not_called()

    def test_harness_errors_do_not_conclude_desktop_signed_out_or_echo_details(self):
        for diagnostic in (r'cannot read C:\login\private-file', 'request id 401234 interrupted',
                           'unauthorized', 'ACCOUNT_SIGN_IN_REQUIRED',
                           'Sign in to DeepSeek to use the account provider. '
                           'The request destination must allow account authentication.'):
            with self.subTest(diagnostic=diagnostic):
                error = connectors._cli_failure('DeepSeek Harness', diagnostic + ' private-detail')
                self.assertIsInstance(error, ProviderError)
                self.assertNotIn('需要登录', str(error))
                self.assertNotIn('private-detail', str(error))

    def test_headless_rejects_wrong_folder_failed_or_missing_final_without_fallback(self):
        files = self.example_stream()
        for data, code in [
            ([dict(files[0], cwd=str(self.root / 'wrong')), *files[1:]], 0),
            (self.example_stream(reason='error'), 0),
            (files[:-1], 0), (files, 1),
            ([{'type': 'error', 'message': 'unknown option --permission-mode'}], 1),
        ]:
            with self.subTest(code=code, count=len(data)):
                self.spawn.reset_mock()
                self.spawn.return_value = fake_process(*data, exit_code=code)
                with self.assertRaises(ProviderError):
                    connectors.deepseek_harness_chat(self.dsh, TASK)
                self.spawn.assert_called_once()
                self.http.assert_not_called()

    def test_no_legacy_forwarder_for_workspace(self):
        self.env.pop('DSH_HEADLESS_CLI', None)
        self.resolve.return_value = str(self.root / 'custom-wrapper.cmd')
        self.health.return_value = True
        with self.assertRaisesRegex(ProviderError, 'DSH_HEADLESS_CLI'):
            connectors.deepseek_harness_chat(self.dsh, TASK)
        self.spawn.assert_not_called()
        self.http.assert_not_called()
        self.health.assert_not_called()

    def test_http_chat_reports_tool_names_only(self):
        token = self.root / 'fake-token'
        token.write_text('stub', encoding='utf-8')
        self.env['DSH_AGENT_TOKEN_FILE'] = str(token)
        self.health.return_value = True
        self.http.return_value = {'reply': '答复', 'tools': [{'name': 'Read', 'input': 'private'}]}
        with metering.capture() as usage:
            self.assertEqual(connectors.deepseek_harness_chat(replace(self.dsh, workspace=None), TASK), '答复')
        self.assertNotIn('model', usage)
        self.assertEqual(self.events, ['DeepSeek Harness · Read'])
        self.spawn.assert_not_called()

    def test_harness_preserves_actual_model_when_reported(self):
        frames = self.example_stream()
        frames[-1]['model'] = 'headless-actual'
        self.spawn.return_value = fake_process(*frames)
        with metering.capture() as usage:
            connectors.deepseek_harness_chat(self.dsh, TASK)
        self.assertEqual(usage['model'], 'headless-actual')
        token = self.root / 'fake-token'
        token.write_text('stub', encoding='utf-8')
        self.env['DSH_AGENT_TOKEN_FILE'] = str(token)
        self.health.return_value = True
        self.http.return_value = {'reply': '答复', 'model': 'http-actual'}
        with metering.capture() as usage:
            connectors.deepseek_harness_chat(replace(self.dsh, workspace=None), TASK)
        self.assertEqual(usage['model'], 'http-actual')

    def test_cancellation_before_spawn_does_not_start_model_or_read_config(self):
        for role, method in [(self.role, connectors.claude_code_chat), (self.dsh, connectors.deepseek_harness_chat)]:
            with self.assertRaisesRegex(ProviderError, '停止'):
                method(replace(role, cancel_check=lambda: True), TASK)
            self.spawn.assert_not_called()
            self.http.assert_not_called()
            self.health.assert_not_called()

    def test_cancel_while_waiting_for_output_kills_process_and_discards_pending_reply(self):
        cancelled = threading.Event()
        stopped = threading.Event()

        def delayed_stdout():
            cancelled.set()
            stopped.wait(timeout=2)
            yield json.dumps({'type': 'result', 'result': '不应再交付'})

        self.stop.side_effect = lambda proc: stopped.set()
        self.spawn.return_value = fake_process()
        self.spawn.return_value.stdout = delayed_stdout()
        with self.assertRaisesRegex(ProviderError, '停止'):
            connectors.claude_code_chat(replace(self.role, cancel_check=cancelled.is_set), TASK)
        self.assertTrue(stopped.is_set())
        self.assertEqual(self.output, [])


if __name__ == '__main__':
    unittest.main()
