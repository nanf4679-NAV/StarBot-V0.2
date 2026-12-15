"""Serve the local workbench in a browser or behind the Antigravity Sidecar SDK."""

import argparse
import base64
import binascii
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import logging
import os
from pathlib import Path
import re
import secrets
import shutil
import sys
import threading
from urllib.parse import parse_qs, urlsplit
from urllib.request import url2pathname
import webbrowser

from agent_importers import import_external_items, scan_external_agents
from attachments import AttachmentError
from configuration import ConnectionSettings, refresh_roles
from connectors import OFFICIAL_API_PRESETS, PROVIDERS, codex_skills
from engine import RequestError, Store, Workbench, invoke, invoke_tool_step, read_roles
from image_gen import image_gen_public_status
from machine import Toolbox, ToolError
from p2p_cli_sandbox import P2pCliError
from p2p_iroh import P2pChatService
from providers import ProviderError
from relay_sync import RelaySync
from turbo_engine import BATCH_PRESETS, run_instant_action, scan_folder_for_batch
from voice import VoiceError, VoiceService


ROOT = Path(__file__).resolve().parent
WEB = ROOT / 'web'
STATIC = {'/avatars.js': ('avatars.js', 'text/javascript'), '/shell.js': ('shell.js','text/javascript'), '/voice.js': ('voice.js','text/javascript'), '/': ('index.html', 'text/html'), '/app.js': ('app.js', 'text/javascript'),
          '/inspector.js': ('inspector.js','text/javascript'), '/styles.css': ('styles.css', 'text/css')}


class Handler(BaseHTTPRequestHandler):
    server_version = 'AgyWorkbench/0.2'

    def setup(self):
        self.timeout = 12
        super().setup()

    def address_ok(self):
        port = self.server.server_port
        return self.headers.get('Host') in (f'127.0.0.1:{port}', f'localhost:{port}')

    def token_ok(self):
        key = self.headers.get('X-Workbench-Token', '')
        return secrets.compare_digest(key.encode('utf-8'), self.server.token.encode('ascii'))

    def send_bytes(self, status, body, kind):
        self.send_response(status)
        self.send_header('Content-Type', f'{kind}; charset=utf-8')
        self.send_header('Content-Length', str(len(body)))
        self.send_header('Cache-Control', 'no-store')
        self.send_header('X-Content-Type-Options', 'nosniff')
        self.send_header('Referrer-Policy', 'no-referrer')
        self.send_header('Content-Security-Policy', "default-src 'self'; img-src 'self' data:; "
                         "object-src 'none'; base-uri 'none'; frame-ancestors 'none'")
        self.end_headers()
        try:
            self.wfile.write(body)
        except (ConnectionResetError, BrokenPipeError):
            pass

    def json(self, status, obj):
        self.send_bytes(status, json.dumps(obj, ensure_ascii=False).encode('utf-8'), 'application/json')

    def _host_state(self):
        relay = getattr(self.server, 'relay', None)
        return {
            'connected_via': 'desktop',
            'pc_online': True,
            'standby_active': False,
            'active_host_label': '本机电脑',
            'relay_enabled': bool(relay and relay.config.get('enabled')),
            'relay_connected': bool(relay and relay.connected),
            'server_model': relay.server_model if relay else None,
        }

    @staticmethod
    def _pointer_markers(raw):
        import computer_use
        try:
            since = int(raw)
        except (TypeError, ValueError):
            since = 0
        return computer_use.list_pointer_markers(since)

    def _enrich_run(self, run, totals):
        """Per-request cache only. Never reuse a total across sessions or context resets."""
        app = self.server.workbench
        rid = run['id']
        if run['status'] == 'running':
            if app.toolbox:
                run['approval'] = app.toolbox.pending(rid)
            run['live'] = app.output(rid)
        if app.toolbox:
            run['artifacts'] = app.artifacts(rid).names()
        if run.get('room'):
            key = (run['room'], run.get('session') or 'main', run.get('epoch'))
            if key not in totals:
                totals[key] = app.store.session_usage(*key)
            run['session_usage'] = totals[key]

    def do_GET(self):
        url = urlsplit(self.path)
        app = self.server.workbench
        private = self.server.bridge or (app.toolbox and url.path.startswith('/api/'))
        if not self.address_ok() or (private and not self.token_ok()):
            return self.json(403, {'error': '仅限本地工作台访问。'})
        if url.path == '/api/settings':
            roles = self.server.connections.public_roles(app) if self.server.connections else [r.public() for r in app.roles.values()]
            return self.json(200, {'token': '' if self.server.bridge else self.server.token,
                                   'voice_available': self.server.voice is not None,
                                   'roles': roles,
                                   'providers': PROVIDERS,
                                   'api_presets': self.server.connections.public_api_presets() if self.server.connections else OFFICIAL_API_PRESETS,
                                   'subagent': app.subagent_status(self.server.connections),
                                   'image_gen': image_gen_public_status(app.image_gen_store, self.server.connections),
                                   'turbo': app.turbo_status(self.server.connections),
                                   'permissions': app.permissions.read_policy(),
                                   'browser': app.browser_agent.status(),
                                   'cloud_pc': app.cloud_pc.public_status(check_online=False),
                                   'connections': self.server.connections is not None,
                                   'desktop': app.toolbox is not None,
                                   'surface': 'sidecar' if self.server.bridge else 'desktop' if app.toolbox else 'browser',
                                   'workspace': app.toolbox.current() if app.toolbox else '',
                                   'host_state': self._host_state()})
        if url.path == '/api/pointer-markers':
            return self.json(200, self._pointer_markers(parse_qs(url.query).get('since', ['0'])[0]))
        if url.path == '/api/relay' and getattr(self.server, 'relay', None):
            return self.json(200, self.server.relay.status())
        if url.path == '/api/voice/status':
            try:
                svc = self.server.voice or VoiceService(app.store.database.parent)
                return self.json(200, {
                    **svc.settings(connections=self.server.connections, workbench=app),
                    'memory_prompt': app.store.memory_prompt_block(),
                    'members': [
                        {'id': role.id, 'name': role.name, 'description': role.description} for role in app.roles.values()
                        if role.provider != 'demo'
                    ],
                })
            except VoiceError as exc:
                return self.json(400, {'error': str(exc)})
        if url.path == '/api/memories':
            params = parse_qs(url.query)
            room = params.get('room', [''])[0]
            session = params.get('session', ['main'])[0]
            scope = params.get('scope', [''])[0] or None
            return self.json(200, {
                'memories': app.store.list_memories(scope=scope, room=room or None, session=session if room else None),
                'long_term': app.store.list_memories(limit=120, scope='long_term'),
                'short_term': app.store.list_memories(limit=24, scope='short_term', room=room or None, session=session if room else None),
                'categories': list(app.store.MEMORY_CATEGORIES),
            })
        if url.path == '/api/predict-next':
            params = parse_qs(url.query)
            room = params.get('room', [''])[0]
            session = params.get('session', ['main'])[0]
            return self.json(200, app.predict_next_prompt(room, session, connections=self.server.connections))
        if url.path == '/api/models' and self.server.connections:
            try:
                return self.json(200,self.server.connections.model_choices(app,parse_qs(url.query).get('role',[''])[0]))
            except (RequestError, ProviderError, OSError) as exc:
                return self.json(400,{'error':str(exc)})
        if url.path == '/api/engine' and app.toolbox:
            state = self.server.inference.status() if self.server.inference else None
            return self.json(200, {'inference': state})
        if url.path == '/api/skills' and app.toolbox:
            try:
                return self.json(200, {'skills': codex_skills(app.toolbox.current())})
            except ProviderError as exc:
                return self.json(400, {'error': str(exc)})
        if url.path == '/api/mcp':
            return self.json(200, app.mcp_manager.public_state())
        if url.path == '/api/agent-skills':
            ws = app.toolbox.current() if app.toolbox else ''
            return self.json(200, {'skills': app.skill_manager.list_skills(ws)})
        if url.path == '/api/agent-rules':
            ws = app.toolbox.current() if app.toolbox else ''
            return self.json(200, {'rules': app.rule_manager.list_rules(ws)})
        if url.path == '/api/extensions/scan':
            ws = app.toolbox.current() if app.toolbox else ''
            return self.json(200, scan_external_agents(
                ws,
                mcp_manager=app.mcp_manager,
                skill_manager=app.skill_manager,
                rule_manager=app.rule_manager,
            ))
        if url.path == '/api/agent-hooks':
            return self.json(200, app.agent_sync.list_agents())
        if url.path == '/api/sessions/import/scan':
            params = parse_qs(url.query)
            job_id = params.get('job_id', [''])[0].strip()
            if not job_id:
                return self.json(400, {'error': '缺少扫描任务 ID。'})
            try:
                return self.json(200, app.session_importer.get_scan_status(job_id))
            except ValueError as exc:
                return self.json(404, {'error': str(exc)})
        if url.path == '/api/subagents/config':
            return self.json(200, app.subagent_status(self.server.connections))
        if url.path == '/api/cloud-pc/status':
            params = parse_qs(url.query)
            check_online = params.get('check_online', ['0'])[0] in ('1', 'true', 'yes')
            return self.json(200, app.cloud_pc.public_status(check_online=check_online))
        if url.path == '/api/p2p/status':
            params = parse_qs(url.query)
            refresh = params.get('refresh_docker', ['0'])[0] in ('1', 'true', 'yes')
            return self.json(200, self.server.p2p.get_status(refresh_docker=refresh))
        if url.path.startswith('/api/p2p/files/'):
            fid = url.path[len('/api/p2p/files/'):].strip().strip('/')
            rec = self.server.p2p.get_file_record(fid)
            if not rec or not rec.get('localPath') or not Path(rec['localPath']).is_file():
                return self.json(404, {'error': '附件不存在或已被清理。'})
            fpath = Path(rec['localPath'])
            total_size = fpath.stat().st_size
            mime = rec.get('mimeType') or 'application/octet-stream'
            range_hdr = (self.headers.get('Range') or '').strip()
            start, end = 0, total_size - 1
            status_code = 200
            if range_hdr.startswith('bytes='):
                try:
                    spec = range_hdr[6:].split(',')[0].strip()
                    s_part, e_part = spec.split('-', 1)
                    if s_part:
                        start = max(0, int(s_part))
                        end = min(total_size - 1, int(e_part)) if e_part else total_size - 1
                    elif e_part:
                        suffix = int(e_part)
                        start = max(0, total_size - suffix)
                        end = total_size - 1
                    if start <= end < total_size:
                        status_code = 206
                except ValueError:
                    start, end, status_code = 0, total_size - 1, 200
            length = max(0, end - start + 1)
            self.send_response(status_code)
            self.send_header('Content-Type', mime)
            self.send_header('Accept-Ranges', 'bytes')
            self.send_header('Content-Length', str(length))
            if status_code == 206:
                self.send_header('Content-Range', f'bytes {start}-{end}/{total_size}')
            self.send_header('X-Content-Type-Options', 'nosniff')
            self.send_header('Cache-Control', 'private, max-age=3600')
            self.end_headers()
            try:
                with fpath.open('rb') as fh:
                    fh.seek(start)
                    remaining = length
                    while remaining > 0:
                        buf = fh.read(min(256 * 1024, remaining))
                        if not buf:
                            break
                        self.wfile.write(buf)
                        remaining -= len(buf)
            except (ConnectionResetError, BrokenPipeError):
                pass
            return
        if url.path == '/api/p2p/events':
            sub = self.server.p2p.subscribe()
            self.send_response(200)
            self.send_header('Content-Type', 'text/event-stream; charset=utf-8')
            self.send_header('Cache-Control', 'no-cache')
            self.send_header('Connection', 'keep-alive')
            self.end_headers()
            try:
                init_line = 'data: ' + json.dumps({'type': 'status', 'data': self.server.p2p.get_status()}, ensure_ascii=False) + '\n\n'
                self.wfile.write(init_line.encode('utf-8'))
                self.wfile.flush()
                while True:
                    try:
                        evt = sub.get(timeout=15.0)
                        line = 'data: ' + json.dumps(evt, ensure_ascii=False) + '\n\n'
                        self.wfile.write(line.encode('utf-8'))
                        self.wfile.flush()
                    except Exception as exc:
                        if exc.__class__.__name__ == 'Empty':
                            self.wfile.write(b': ping\n\n')
                            self.wfile.flush()
                            continue
                        break
            except (ConnectionResetError, BrokenPipeError, OSError):
                pass
            finally:
                self.server.p2p.unsubscribe(sub)
            return
        if url.path == '/api/image-gen/config':
            return self.json(200, image_gen_public_status(app.image_gen_store, self.server.connections))
        if url.path == '/api/knowledge':
            params = parse_qs(url.query)
            q = params.get('q', [''])[0].strip()
            res = {'sources': app.knowledge_base.list_sources()}
            if q:
                res['query'] = q
                res['hits'] = app.knowledge_base.search(q, top_k=8)
            return self.json(200, res)
        if url.path == '/api/automations':
            return self.json(200, {
                'jobs': app.automations.list_jobs(),
                'notifications': app.automations.pop_notifications(),
            })
        if url.path == '/api/permissions':
            params = parse_qs(url.query)
            cat = params.get('category', [''])[0].strip()
            dec = params.get('decision', [''])[0].strip()
            return self.json(200, {
                **app.permissions.public_state(),
                'audit': app.permissions.list_audit(limit=150, category=cat, decision=dec),
            })
        if url.path == '/api/checkpoints':
            params = parse_qs(url.query)
            rid = params.get('run_id', [''])[0].strip()
            return self.json(200, {'checkpoints': app.checkpoints.list_checkpoints(run_id=rid, limit=50)})
        if url.path == '/api/browser':
            return self.json(200, app.browser_agent.status())
        if url.path == '/api/turbo/status':
            return self.json(200, app.turbo_status(self.server.connections))
        if url.path == '/api/turbo/workflows':
            return self.json(200, {'workflows': app.workflow_manager.list_workflows()})
        if url.path == '/api/turbo/batch':
            params = parse_qs(url.query)
            bid = params.get('id', [''])[0].strip()
            if bid:
                job = app.batch_manager.get_batch(bid)
                if not job:
                    return self.json(404, {'error': '找不到指定的批量任务。'})
                return self.json(200, job)
            return self.json(200, {'batches': app.batch_manager.list_batches(limit=20), 'presets': list(BATCH_PRESETS)})
        if url.path == '/api/turbo/batch/export':
            params = parse_qs(url.query)
            bid = params.get('id', [''])[0].strip()
            fmt = params.get('format', ['markdown'])[0].strip()
            try:
                return self.json(200, app.batch_manager.export_batch(bid, fmt))
            except ValueError as exc:
                return self.json(400, {'error': str(exc)})
        if url.path == '/api/workspace-files':
            ws = app.toolbox.current() if app.toolbox else ''
            items = []
            if ws and Path(ws).is_dir():
                root_p = Path(ws)
                skip = {'.git', 'node_modules', 'bin', 'obj', '__pycache__', '.venv', 'build', 'dist'}
                for dp, dns, fns in os.walk(root_p):
                    dns[:] = sorted(d for d in dns if d not in skip and not d.startswith('.'))[:30]
                    rel_dir = Path(dp).relative_to(root_p)
                    if str(rel_dir) != '.':
                        items.append(str(rel_dir).replace('\\', '/') + '/')
                    for fn in sorted(fns)[:60]:
                        rel_f = (rel_dir / fn) if str(rel_dir) != '.' else Path(fn)
                        items.append(str(rel_f).replace('\\', '/'))
                        if len(items) >= 160:
                            break
                    if len(items) >= 160:
                        break
            return self.json(200, {'workspace': ws, 'files': items})
        if url.path == '/api/search':
            q = parse_qs(url.query).get('q', [''])[0].strip()
            return self.json(200, {'query': q, 'results': app.store.search(q)})
        if url.path == '/api/task-list':
            query = parse_qs(url.query)
            try:
                page = app.store.task_page(query.get('view', ['recent'])[0], query.get('before', [None])[0])
                if app.toolbox:
                    for item in page['items']:
                        if item['status'] == 'running':
                            item['awaiting_approval'] = bool(app.toolbox.pending(item['id']))
                return self.json(200, page)
            except RequestError as exc:
                return self.json(400, {'error': str(exc)})
        if url.path == '/api/runs':
            query = parse_qs(url.query)
            room = query.get('room', [None])[0]
            detail = query.get('detail', [''])[0]
            try:
                session = query.get('session', ['main'])[0]
                data = {}
                if room is not None:
                    app.room(room)
                    data['sessions'] = app.store.sessions(room)
                    if session == 'latest':
                        session = data['sessions'][0]['id']
                    data.update(session=session, epoch=app.store.epoch(room, session))
                data['runs'] = app.store.recent(room, session=session, before=query.get('before', [None])[0],
                                                detail=detail)
                if (room and detail == 'page') or (room is None and detail == 'machine'):
                    totals = {}
                    for run in data['runs']:
                        self._enrich_run(run, totals)
                    return self.json(200, data)
                if app.artifact_root and detail != 'sidebar':
                    for r_item in data['runs']:
                        try:
                            r_item['artifacts'] = app.artifacts(r_item['id']).names()
                        except Exception:
                            r_item['artifacts'] = []
                if room is None:
                    data['groups'] = app.store.groups(app.roles)
                    data['directory'] = [[r.id,r.name,r.description,r.avatar] for r in app.roles.values()]
                    data['active'] = [{**item, 'awaiting_approval': bool(app.toolbox and app.toolbox.pending(item['id']))}
                                      for item in app.store.recent(running_only=True)]
                    data['host_state'] = self._host_state()
                    auto_notifs = app.automations.pop_notifications()
                    if auto_notifs:
                        data['automation_notifications'] = auto_notifs
                return self.json(200, data)
            except RequestError as exc:
                return self.json(404, {'error': str(exc)})
        if url.path == '/api/run':
            query = parse_qs(url.query)
            run_id = query.get('id', [''])[0]
            if not re.fullmatch(r'[a-f0-9]{32}', run_id):
                return self.json(404, {'error': '找不到该任务。'})
            rev = query.get('if_running_rev', [''])[0]
            if re.fullmatch('[0-9]{1,18}', rev) and app.store.unchanged_running(run_id, int(rev)):
                # Events, usage and status changes all bump sync_rev. Live deltas do not.
                run = {'tick': True, 'id': run_id, 'live': app.output(run_id)}
                if app.toolbox:
                    run['approval'] = app.toolbox.pending(run_id)
                    run['artifacts'] = app.artifacts(run_id).names()
            else:
                run = app.store.get(run_id)
                if run is None:
                    return self.json(404, {'error': '找不到该任务。'})
                self._enrich_run(run, {})
            if 'markers_since' in query:
                run['pointer_markers'] = self._pointer_markers(query['markers_since'][0])
            return self.json(200, run)
        if url.path == '/api/attachment':
            params = parse_qs(url.query)
            att_id = params.get('id', [''])[0]
            try:
                meta, raw = app.attachments.load_raw(att_id)
            except (AttachmentError, OSError) as exc:
                return self.json(404, {'error': str(exc)})
            if params.get('raw', [''])[0] == '1':
                self.send_response(200)
                self.send_header('Content-Type', meta['mime'])
                self.send_header('Content-Length', str(len(raw)))
                self.send_header('Cache-Control', 'private, max-age=3600')
                self.send_header('X-Content-Type-Options', 'nosniff')
                self.end_headers()
                try:
                    self.wfile.write(raw)
                except (ConnectionResetError, BrokenPipeError):
                    pass
                return
            return self.json(200, {**meta, 'data_b64': base64.b64encode(raw).decode('ascii')})
        if url.path == '/api/artifact' and app.toolbox:
            params = parse_qs(url.query)
            try:
                run_id = params.get('id', [''])[0]
                name = params.get('name', [''])[0]
                file = app.artifacts(run_id).preview(name)
            except (ToolError, OSError) as exc:
                return self.json(404, {'error': str(exc)})
            if params.get('raw', [''])[0] == '1':
                if file.get('base64'):
                    raw = base64.b64decode(file['base64'])
                elif file.get('path') and Path(file['path']).is_file():
                    raw = Path(file['path']).read_bytes()
                else:
                    raw = None
                if raw is not None:
                    self.send_response(200)
                    self.send_header('Content-Type', file.get('mime', 'application/octet-stream'))
                    self.send_header('Content-Length', str(len(raw)))
                    self.send_header('Cache-Control', 'private, max-age=3600')
                    self.send_header('X-Content-Type-Options', 'nosniff')
                    self.end_headers()
                    try:
                        self.wfile.write(raw)
                    except (ConnectionResetError, BrokenPipeError):
                        pass
                    return
            return self.json(200, file)
        if url.path == '/preload.js' and not self.server.bridge:
            return self.send_bytes(200, b'', 'text/javascript')
        if url.path in STATIC and not self.server.bridge:
            filename, kind = STATIC[url.path]
            return self.send_bytes(200, (WEB / filename).read_bytes(), kind)
        return self.json(404, {'error': '页面不存在。'})

    def do_POST(self):
        origin = self.headers.get('Origin')
        if (not self.address_ok() or not self.token_ok()
                or (origin is not None and origin != f'http://{self.headers["Host"]}')):
            try:
                cl = int(self.headers.get('Content-Length', '0'))
                if 0 < cl <= 4096:
                    self.rfile.read(cl)
            except (ValueError, OSError):
                pass
            return self.json(403, {'error': '请从本地工作台的页面发起请求。'})
        app = self.server.workbench
        if (self.path not in (
                '/api/runs', '/api/groups', '/api/sessions', '/api/attachments', '/api/memories', '/api/predict-next',
                '/api/voice/summary', '/api/voice/transcribe', '/api/voice/tts', '/api/voice/fast-turn', '/api/subagents/config', '/api/subagents/run',
                '/api/cloud-pc/config', '/api/cloud-pc/tool',
                '/api/p2p/config', '/api/p2p/ticket', '/api/p2p/join', '/api/p2p/leave',
                '/api/p2p/send', '/api/p2p/upload', '/api/p2p/invoke', '/api/p2p/clear',
                '/api/p2p/pin/refresh', '/api/p2p/approvals/decide', '/api/p2p/trusted/revoke',
                '/api/image-gen/config', '/api/extensions/import', '/api/agent-rules',
                '/api/agent-hooks/sync', '/api/agent-hooks/remove',
                '/api/sessions/import/scan', '/api/sessions/import/apply',
                '/api/mcp', '/api/agent-skills', '/api/knowledge', '/api/automations',
                '/api/permissions', '/api/checkpoints', '/api/browser',
                '/api/turbo/config', '/api/turbo/scan-folder', '/api/turbo/batch',
                '/api/turbo/workflows', '/api/turbo/instant',
            ) and not (app.toolbox and self.path in ('/api/approval', '/api/cancel', '/api/scope'))
                and not (self.server.voice and self.path in ('/api/voice/settings','/api/voice/offer','/api/voice/task'))
                and not (getattr(self.server, 'relay', None) and self.path == '/api/relay')
                and not (self.path in ('/api/connections','/api/tuning','/api/provider-models') and self.server.connections)):
            return self.json(404, {'error': '接口不存在。'})
        if self.headers.get_content_type() != 'application/json':
            return self.json(415, {'error': '请求需要使用 JSON。'})
        try:
            size = int(self.headers.get('Content-Length', '0'))
            limit = (
                145_000_000 if self.path == '/api/p2p/upload'
                else 65_000_000 if self.path == '/api/attachments'
                else 11_000_000 if self.path == '/api/voice/transcribe'
                else 500_000 if self.path in ('/api/turbo/batch', '/api/turbo/instant', '/api/subagents/run')
                else 50000
            )
            if not 1 <= size <= limit:
                return self.json(413, {'error': '上传文件或音频超过大小限制。' if self.path in ('/api/attachments', '/api/voice/transcribe') else '任务内容超出长度限制。'})
            try:
                payload = json.loads(self.rfile.read(size))
            except ValueError as exc:
                raise RequestError('请求 JSON 格式无效。') from exc
            if self.path == '/api/mcp':
                act = (payload or {}).get('action', 'upsert')
                if act == 'upsert':
                    return self.json(200, app.mcp_manager.upsert_server(payload))
                if act == 'toggle':
                    return self.json(200, app.mcp_manager.toggle_server(payload.get('id', ''), bool(payload.get('enabled'))))
                if act == 'delete':
                    return self.json(200, app.mcp_manager.delete_server(payload.get('id', '')))
                if act == 'probe':
                    ws = app.toolbox.current() if app.toolbox else ''
                    return self.json(200, app.mcp_manager.probe_server(payload.get('id', ''), workspace_root=ws))
                raise RequestError('未知的 MCP 操作。')
            if self.path == '/api/agent-skills':
                act = (payload or {}).get('action', 'upsert')
                ws = app.toolbox.current() if app.toolbox else ''
                if act == 'upsert':
                    app.skill_manager.upsert_skill(payload)
                    return self.json(200, {'skills': app.skill_manager.list_skills(ws)})
                if act == 'toggle':
                    app.skill_manager.toggle_skill(payload.get('id', ''), bool(payload.get('always_on')), workspace_root=ws)
                    return self.json(200, {'skills': app.skill_manager.list_skills(ws)})
                if act == 'delete':
                    app.skill_manager.delete_skill(payload.get('id', ''))
                    return self.json(200, {'skills': app.skill_manager.list_skills(ws)})
                raise RequestError('未知的技能操作。')
            if self.path == '/api/agent-rules':
                act = (payload or {}).get('action', 'upsert')
                ws = app.toolbox.current() if app.toolbox else ''
                if act == 'upsert':
                    app.rule_manager.upsert_rule(payload)
                    return self.json(200, {'rules': app.rule_manager.list_rules(ws)})
                if act == 'toggle':
                    app.rule_manager.toggle_rule(payload.get('id', ''), bool(payload.get('enabled', True)), workspace_root=ws)
                    return self.json(200, {'rules': app.rule_manager.list_rules(ws)})
                if act == 'delete':
                    app.rule_manager.delete_rule(payload.get('id', ''))
                    return self.json(200, {'rules': app.rule_manager.list_rules(ws)})
                raise RequestError('未知的规则操作。')
            if self.path == '/api/extensions/import':
                ws = app.toolbox.current() if app.toolbox else ''
                keys = (payload or {}).get('item_keys') or []
                res = import_external_items(
                    keys, ws,
                    mcp_manager=app.mcp_manager,
                    skill_manager=app.skill_manager,
                    rule_manager=app.rule_manager,
                )
                return self.json(200, res)
            if self.path == '/api/agent-hooks/sync':
                p = payload if isinstance(payload, dict) else {}
                aid = str(p.get('agent_id') or '').strip().lower()
                if not aid:
                    raise RequestError('请指定要同步的原生编码代理。')
                ws = app.toolbox.current() if app.toolbox else ''
                try:
                    res = app.agent_sync.sync_agent(
                        aid,
                        rules=app.rule_manager.list_rules(ws),
                        memories=app.store.list_memories(limit=40, scope='long_term'),
                        skills=app.skill_manager.list_skills(ws),
                        mcp_servers=app.mcp_manager.list_servers(),
                        sync_rules=bool(p.get('sync_rules', True)),
                        sync_skills=bool(p.get('sync_skills', True)),
                        sync_hooks=bool(p.get('sync_hooks', True)),
                        sync_mcp=bool(p.get('sync_mcp', False)),
                    )
                except ValueError as exc:
                    raise RequestError(str(exc)) from exc
                return self.json(200, res)
            if self.path == '/api/agent-hooks/remove':
                p = payload if isinstance(payload, dict) else {}
                aid = str(p.get('agent_id') or '').strip().lower()
                if not aid:
                    raise RequestError('请指定要撤回同步的原生编码代理。')
                try:
                    res = app.agent_sync.remove_sync(aid)
                except ValueError as exc:
                    raise RequestError(str(exc)) from exc
                return self.json(200, res)
            if self.path == '/api/sessions/import/scan':
                p = payload if isinstance(payload, dict) else {}
                lim = max(10, min(150, int(p.get('limit_per_source') or 60)))
                sync_flag = bool(p.get('sync', False))
                return self.json(200, app.session_importer.start_scan(limit_per_source=lim, sync=sync_flag))
            if self.path == '/api/sessions/import/apply':
                p = payload if isinstance(payload, dict) else {}
                job_id = str(p.get('job_id') or '').strip()
                keys = p.get('keys') if isinstance(p.get('keys'), list) else []
                target_role = str(p.get('target_role') or 'lead').strip() or 'lead'
                refresh_existing = bool(p.get('refresh_existing', True))
                try:
                    res = app.session_importer.import_sessions(
                        app,
                        job_id=job_id,
                        keys=keys,
                        target_role=target_role,
                        refresh_existing=refresh_existing,
                    )
                except ValueError as exc:
                    raise RequestError(str(exc)) from exc
                return self.json(200, res)
            if self.path == '/api/image-gen/config':
                try:
                    app.image_gen_store.update(payload or {})
                except ValueError as exc:
                    raise RequestError(str(exc)) from exc
                return self.json(200, image_gen_public_status(app.image_gen_store, self.server.connections))
            if self.path == '/api/knowledge':
                act = (payload or {}).get('action', 'add')
                if act == 'add':
                    return self.json(200, app.knowledge_base.add_source(payload.get('path', ''), payload.get('name', '')))
                if act == 'remove':
                    return self.json(200, app.knowledge_base.remove_source(payload.get('id', '')))
                if act == 'reindex':
                    stats = app.knowledge_base.reindex(payload.get('id', ''))
                    return self.json(200, {'ok': True, 'stats': stats, 'sources': app.knowledge_base.list_sources()})
                if act == 'search':
                    q = str(payload.get('query') or '').strip()
                    hits = app.knowledge_base.search(q, top_k=int(payload.get('top_k') or 8))
                    return self.json(200, {'query': q, 'hits': hits})
                raise RequestError('未知的知识库操作。')
            if self.path == '/api/automations':
                act = (payload or {}).get('action', 'upsert')
                if act == 'upsert':
                    return self.json(200, app.automations.upsert_job(payload))
                if act == 'toggle':
                    return self.json(200, app.automations.toggle_job(payload.get('id', ''), bool(payload.get('enabled'))))
                if act == 'delete':
                    return self.json(200, app.automations.delete_job(payload.get('id', '')))
                if act == 'run_now':
                    return self.json(200, app.automations.run_now(payload.get('id', '')))
                raise RequestError('未知的自动化操作。')
            if self.path == '/api/permissions':
                act = (payload or {}).get('action', 'update')
                if act == 'update':
                    return self.json(200, {**app.permissions.update_policy(payload), 'audit': app.permissions.list_audit(limit=150)})
                if act == 'clear_audit':
                    app.permissions.clear_audit()
                    return self.json(200, {**app.permissions.public_state(), 'audit': []})
                raise RequestError('未知的权限策略操作。')
            if self.path == '/api/checkpoints':
                from checkpoints import RollbackConflictError
                act = (payload or {}).get('action', 'rollback')
                if act == 'rollback':
                    cid = str(payload.get('id') or '')
                    force = bool(payload.get('force', False))
                    try:
                        res = app.checkpoints.rollback(cid, force=force)
                    except RollbackConflictError as exc:
                        return self.json(200, {
                            'ok': False,
                            'conflict': True,
                            'conflicts': exc.conflicts,
                            'error': str(exc),
                            'checkpoints': app.checkpoints.list_checkpoints(limit=50),
                        })
                    app.permissions.record_audit(
                        role='user', category='workspace_write', action='一键回滚检查点' + ('（强制覆盖）' if force else ''),
                        target=cid, decision='user_approved', detail=res.get('summary', ''),
                    )
                    return self.json(200, {**res, 'checkpoints': app.checkpoints.list_checkpoints(limit=50)})
                raise RequestError('未知的检查点操作。')
            if self.path == '/api/browser':
                act = (payload or {}).get('action', 'status')
                if act == 'open':
                    res = app.browser_agent.open_url(payload.get('url', 'https://www.bing.com'), visible=bool(payload.get('visible', True)))
                    return self.json(200, {**app.browser_agent.status(), 'snapshot': res['snapshot']})
                if act == 'snapshot':
                    res = app.browser_agent.snapshot()
                    return self.json(200, {**app.browser_agent.status(), 'snapshot': res['snapshot']})
                if act == 'click':
                    res = app.browser_agent.click(payload.get('target', ''))
                    return self.json(200, {**app.browser_agent.status(), 'snapshot': res['snapshot']})
                if act == 'type':
                    res = app.browser_agent.type_text(payload.get('target', ''), payload.get('text', ''), bool(payload.get('press_enter', False)))
                    return self.json(200, {**app.browser_agent.status(), 'snapshot': res['snapshot']})
                if act == 'scroll':
                    res = app.browser_agent.scroll(payload.get('direction', 'down'), int(payload.get('pixels') or 650))
                    return self.json(200, {**app.browser_agent.status(), 'snapshot': res['snapshot']})
                if act == 'screenshot':
                    png = app.browser_agent.screenshot_png()
                    return self.json(200, {**app.browser_agent.status(), 'png_b64': base64.b64encode(png).decode('ascii')})
                if act == 'close':
                    app.browser_agent.close()
                    return self.json(200, app.browser_agent.status())
                return self.json(200, app.browser_agent.status())
            if self.path == '/api/subagents/config':
                return self.json(200, app.update_subagent_config(payload, self.server.connections))
            if self.path == '/api/cloud-pc/config':
                return self.json(200, app.cloud_pc.update_prefs(payload or {}))
            if self.path == '/api/cloud-pc/tool':
                if not isinstance(payload, dict) or not isinstance(payload.get('tool'), str):
                    raise RequestError('缺少有效的云电脑工具名称。')
                return self.json(200, app.execute_cloud_pc_tool_for_session(
                    str(payload.get('session_id') or ''),
                    payload['tool'],
                    payload.get('arguments') or {},
                ))
            if self.path == '/api/turbo/config':
                cfg = app.turbo_config.update(payload)
                return self.json(200, {'ok': True, 'config': cfg, 'turbo': app.turbo_status(self.server.connections)})
            if self.path == '/api/turbo/scan-folder':
                files = scan_folder_for_batch(
                    (payload or {}).get('folder', ''),
                    glob_pattern=(payload or {}).get('glob', '*'),
                    max_items=int((payload or {}).get('max_items') or 100),
                )
                return self.json(200, {'ok': True, 'count': len(files), 'files': files})
            if self.path == '/api/turbo/batch':
                act = str((payload or {}).get('action') or 'start').strip().lower()
                if act == 'start':
                    return self.json(202, app.batch_manager.start_batch(payload, workbench=app, connections=self.server.connections))
                if act == 'cancel':
                    return self.json(200, app.batch_manager.cancel_batch(str((payload or {}).get('id') or '')))
                if act == 'delete':
                    return self.json(200, app.batch_manager.delete_batch(str((payload or {}).get('id') or '')))
                raise RequestError('未知的批量任务操作。')
            if self.path == '/api/turbo/workflows':
                act = str((payload or {}).get('action') or 'upsert').strip().lower()
                if act == 'upsert':
                    return self.json(200, app.workflow_manager.upsert_workflow(payload))
                if act == 'delete':
                    return self.json(200, app.workflow_manager.delete_workflow(str((payload or {}).get('id') or '')))
                raise RequestError('未知的流水线操作。')
            if self.path == '/api/turbo/instant':
                return self.json(200, run_instant_action(payload, workbench=app, connections=self.server.connections))
            if self.path == '/api/subagents/run':
                if not isinstance(payload, dict) or not isinstance(payload.get('session_id'), str):
                    raise RequestError('缺少有效的子代理会话标识。')
                return self.json(200, app.run_subagent_batch_for_session(
                    payload['session_id'], payload.get('tasks'), payload.get('max_concurrency')
                ))
            if self.path == '/api/voice/transcribe':
                svc = self.server.voice or VoiceService(app.store.database.parent)
                return self.json(200, svc.transcribe(payload, connections=self.server.connections))
            if self.path == '/api/voice/tts':
                svc = self.server.voice or VoiceService(app.store.database.parent)
                return self.json(200, svc.synthesize(payload, connections=self.server.connections))
            if self.path == '/api/voice/fast-turn':
                svc = self.server.voice or VoiceService(app.store.database.parent)
                res = svc.fast_voice_turn(payload, workbench=app, connections=self.server.connections)
                if getattr(self.server, 'relay', None) and res.get('run_id'):
                    self.server.relay.nudge()
                return self.json(200, res)
            if self.path == '/api/p2p/config':
                try:
                    return self.json(200, self.server.p2p.update_config(payload))
                except (RuntimeError, ValueError) as exc:
                    raise RequestError(str(exc)) from exc
            if self.path == '/api/p2p/ticket':
                try:
                    body = payload if isinstance(payload, dict) else {}
                    return self.json(200, self.server.p2p.create_room_ticket(
                        body.get('room_name'),
                        reset_room=bool(body.get('reset_room', False)),
                    ))
                except (RuntimeError, ValueError) as exc:
                    raise RequestError(str(exc)) from exc
            if self.path == '/api/p2p/join':
                try:
                    body = payload if isinstance(payload, dict) else {}
                    ticket = str(body.get('ticket') or '')
                    pin = str(body.get('pin') or '')
                    return self.json(200, self.server.p2p.join_room_by_ticket(ticket, pin=pin))
                except P2pCliError as exc:
                    return self.json(400, {'error': exc.message, 'code': exc.code})
                except (RuntimeError, ValueError) as exc:
                    raise RequestError(str(exc)) from exc
            if self.path == '/api/p2p/pin/refresh':
                try:
                    return self.json(200, self.server.p2p.refresh_pairing_pin())
                except (RuntimeError, ValueError) as exc:
                    raise RequestError(str(exc)) from exc
            if self.path == '/api/p2p/approvals/decide':
                try:
                    body = payload if isinstance(payload, dict) else {}
                    return self.json(200, self.server.p2p.decide_join_approval(
                        str(body.get('approval_id') or ''),
                        allow=bool(body.get('allow')),
                    ))
                except (RuntimeError, ValueError) as exc:
                    raise RequestError(str(exc)) from exc
            if self.path == '/api/p2p/trusted/revoke':
                body = payload if isinstance(payload, dict) else {}
                return self.json(200, self.server.p2p.revoke_trusted_peer(str(body.get('node_id') or '')))
            if self.path == '/api/p2p/leave':
                return self.json(200, self.server.p2p.leave_room())
            if self.path == '/api/p2p/clear':
                return self.json(200, self.server.p2p.clear_local_messages())
            if self.path == '/api/p2p/send':
                try:
                    body = payload if isinstance(payload, dict) else {}
                    return self.json(200, self.server.p2p.send_chat_message(
                        str(body.get('content') or ''),
                        human_only=bool(body.get('human_only') or body.get('humanOnly')),
                        target_node_id=str(body.get('target_node_id') or ''),
                        target_cli_id=str(body.get('target_cli_id') or ''),
                        room_id=body.get('room_id'), room_version=body.get('room_version'),
                    ))
                except (RuntimeError, ValueError) as exc:
                    raise RequestError(str(exc)) from exc
            if self.path == '/api/p2p/upload':
                try:
                    body = payload if isinstance(payload, dict) else {}
                    file_path = str(body.get('path') or '').strip()
                    raw_bytes = None
                    if not file_path:
                        b64 = body.get('data_b64')
                        if isinstance(b64, str) and b64:
                            try:
                                raw_bytes = base64.b64decode(b64, validate=True)
                            except ValueError as exc:
                                raise RequestError('文件编码无效，请重新选择上传。') from exc
                    return self.json(200, self.server.p2p.send_file_attachment(
                        file_path=file_path,
                        raw_bytes=raw_bytes,
                        file_name=str(body.get('name') or ''),
                        mime_type=str(body.get('mime') or ''),
                        caption=str(body.get('caption') or ''),
                        human_only=bool(body.get('human_only') or body.get('humanOnly')),
                        room_id=body.get('room_id'), room_version=body.get('room_version'),
                    ))
                except (RuntimeError, ValueError) as exc:
                    raise RequestError(str(exc)) from exc
            if self.path == '/api/p2p/invoke':
                try:
                    body = payload if isinstance(payload, dict) else {}
                    return self.json(200, self.server.p2p.invoke_ai(
                        target_node_id=str(body.get('target_node_id') or self.server.p2p._node_id),
                        cli_id=str(body.get('cli_id') or ''),
                        question=str(body.get('question') or ''),
                        room_id=body.get('room_id'), room_version=body.get('room_version'),
                    ))
                except (RuntimeError, ValueError) as exc:
                    raise RequestError(str(exc)) from exc
            if self.path == '/api/attachments':
                if not isinstance(payload, dict) or not isinstance(payload.get('data_b64'), str):
                    raise RequestError('请提供有效的文件或图片内容。')
                try:
                    # Decode ASCII directly and release the encoded string before saving.
                    raw_bytes = binascii.a2b_base64(payload.pop('data_b64'), strict_mode=True)
                except ValueError as exc:
                    raise RequestError('文件编码无效，请重新选择上传。') from exc
                meta = app.attachments.save_upload(payload.get('name', 'file'), payload.get('mime', ''), raw_bytes)
                return self.json(201, meta)
            if self.path == '/api/memories':
                return self.json(200, app.manage_memories(payload))
            if self.path == '/api/predict-next':
                room = str((payload or {}).get('room') or '')
                session = str((payload or {}).get('session') or 'main')
                return self.json(200, app.predict_next_prompt(room, session, connections=self.server.connections))
            if self.path == '/api/voice/summary':
                res = app.save_voice_summary(payload)
                if getattr(self.server, 'relay', None) and res.get('saved'):
                    self.server.relay.nudge()
                return self.json(200, res)
            if self.path == '/api/relay':
                action = payload.get('action', 'status') if isinstance(payload, dict) else 'status'
                return self.json(200, self.server.relay.control(action, payload))
            if self.path == '/api/voice/settings':
                return self.json(200, self.server.voice.configure(payload, connections=self.server.connections, workbench=app))
            if self.path == '/api/voice/task':
                res = app.voice_task(payload)
                if getattr(self.server, 'relay', None):
                    self.server.relay.nudge()
                return self.json(200,res)
            if self.path == '/api/voice/offer':
                return self.json(200,self.server.voice.offer(payload))
            if self.path == '/api/tuning':
                res = self.server.connections.tune(app,payload)
                if getattr(self.server, 'relay', None):
                    self.server.relay.nudge()
                return self.json(200,res)
            if self.path == '/api/provider-models':
                return self.json(200, self.server.connections.fetch_provider_models(app, payload))
            if self.path == '/api/connections':
                res = self.server.connections.update(app, payload)
                if getattr(self.server, 'relay', None):
                    self.server.relay.nudge()
                return self.json(200, res)
            if self.path == '/api/sessions':
                res = app.change_session(payload)
                if getattr(self.server, 'relay', None):
                    self.server.relay.nudge()
                return self.json(200, res)
            if self.path == '/api/groups':
                res = app.add_group(payload)
                if getattr(self.server, 'relay', None):
                    self.server.relay.nudge()
                return self.json(201, res)
            if self.path == '/api/scope':
                if not self.server.bridge or not isinstance(payload, dict) or not isinstance(payload.get('uri'), str):
                    raise RequestError('请选择 Antigravity 当前本机项目。')
                uri = urlsplit(payload['uri'])
                if uri.scheme != 'file' or uri.netloc not in ('', 'localhost') or uri.query or uri.fragment:
                    raise RequestError('Sidecar 只支持本机项目目录。')
                return self.json(200, {'workspace': app.toolbox.choose(url2pathname(uri.path))})
            if self.path == '/api/approval':
                if not isinstance(payload, dict):
                    raise RequestError('审批格式无效。')
                app.toolbox.decide(
                    payload.get('run'),
                    payload.get('id'),
                    payload.get('allow'),
                    approve_all=bool(payload.get('approve_all', False)),
                )
                if getattr(self.server, 'relay', None):
                    self.server.relay.nudge()
                return self.json(200, {'ok': True})
            if self.path == '/api/cancel':
                if not isinstance(payload, dict):
                    raise RequestError('取消任务参数无效。')
                cancelled = []
                if isinstance(payload.get('run'), str) and payload['run'].strip():
                    app.toolbox.cancel_run(payload['run'].strip())
                    cancelled.append(payload['run'].strip())
                elif isinstance(payload.get('room'), str) and payload['room'].strip():
                    cancelled = app.cancel_room_runs(payload['room'].strip(), str(payload.get('session') or '').strip())
                else:
                    raise RequestError('取消任务参数无效。')
                return self.json(200, {'ok': True, 'cancelled': cancelled})
            run_id = app.start(payload)
            if getattr(self.server, 'relay', None):
                self.server.relay.nudge()
        except (RequestError, AttachmentError, ToolError, ProviderError, VoiceError) as exc:
            return self.json(400, {'error': str(exc)})
        except OSError as exc:
            return self.json(500, {'error': str(exc)})
        except (ValueError, TimeoutError) as exc:
            msg = str(exc).strip()
            return self.json(400, {'error': msg[:400] if msg else '请求格式无效。'})
        return self.json(202, {'id': run_id})

    def log_message(self, fmt, *args):
        return


class LocalWorkbenchServer(ThreadingHTTPServer):
    # Buffer a burst of local tab, progress and tool requests. Execution slots remain bounded.
    request_queue_size = 128


def create_server(roles, data_dir, port=0, *, bridge=False, toolbox=None, inference=None, config=None):
    server = LocalWorkbenchServer(('127.0.0.1', port), Handler)
    try:
        store = Store(data_dir / 'workbench.sqlite3')
        store.recover('desktop', roles)
        store.repair_verification_notices()
        connections = ConnectionSettings(config, data_dir) if config else None
        def model_provider(role, phase, messages, local, runtime):
            if role.provider == 'bundled' and runtime == 'configured' and inference:
                role = inference.role(role)
            return invoke(role, phase, messages, local, runtime,
                          connections.read_key if connections else lambda _: None)

        def model_tool_step(role, phase, messages, local, tool_schemas):
            if role.provider == 'bundled' and inference:
                role = inference.role(role)
            return invoke_tool_step(role, phase, messages, local, tool_schemas,
                                    connections.read_key if connections else lambda _: None)

        server.workbench = Workbench(store, roles, model_provider, toolbox=toolbox, tool_caller=model_tool_step)
        server.p2p = P2pChatService(
            data_dir,
            local_workspace_getter=(lambda: toolbox.current() if toolbox else ''),
        )
        server.voice = VoiceService(data_dir) if toolbox and not bridge else None
        server.relay = RelaySync(server.workbench, data_dir) if toolbox and not bridge else None
        server.inference = inference
        server.connections = connections
        server.token = secrets.token_urlsafe(32)
        server.bridge = bridge
        server.workbench.set_subagent_bridge(
            f'http://127.0.0.1:{server.server_port}/api/subagents/run',
            server.token,
            connections,
        )
    except BaseException:
        server.server_close()
        raise
    return server


def main():
    parser = argparse.ArgumentParser(description='Agy 本地协作工作台')
    parser.add_argument('--port', type=int, default=8765)
    parser.add_argument('--config', type=Path, default=ROOT / 'roles.json')
    parser.add_argument('--data-dir', type=Path, default=ROOT / 'data')
    parser.add_argument('--open', action='store_true', help='打开默认浏览器')
    parser.add_argument('--bridge', action='store_true', help=argparse.SUPPRESS)
    args = parser.parse_args()
    if not 0 <= args.port <= 65535:
        parser.error('端口需在 0–65535 之间。')
    logging.basicConfig(level=logging.INFO, format='%(levelname)s %(message)s')
    try:
        args.data_dir.mkdir(parents=True, exist_ok=True)
        toolbox = Toolbox(args.data_dir / 'machine.json', default=args.data_dir / 'workspace') if args.bridge else None
        # 无论浏览器预览还是 Sidecar 桥接模式，都在 data_dir 内维护独立 roles.json 副本并启用连接设置接口，
        # 确保源码快速启动后也能直接通过界面配置模型 API Key，且绝不污染源码仓库目录
        runtime_config = args.data_dir / 'roles.json'
        if not runtime_config.exists():
            shutil.copyfile(args.config, runtime_config)
        refresh_roles(runtime_config, args.config)
        roles = read_roles(runtime_config)
        server = create_server(roles, args.data_dir, args.port, bridge=args.bridge, toolbox=toolbox,
                               config=runtime_config)
    except (ValueError, OSError, TypeError, ProviderError) as exc:
        parser.exit(1, f'启动失败：{exc}\n')
    with server:
        url = f'http://127.0.0.1:{server.server_port}'
        if args.bridge:
            print(json.dumps({'port': server.server_port, 'token': server.token}), flush=True)

            def stop_after_parent():
                sys.stdin.buffer.read()
                server.shutdown()

            threading.Thread(target=stop_after_parent, daemon=True).start()
        else:
            print(f'Agy Workbench: {url}', flush=True)
            if args.open:
                threading.Thread(target=webbrowser.open, args=(url,), daemon=True).start()
        try:
            server.serve_forever()
        except KeyboardInterrupt:
            pass
        finally:
            if getattr(server, 'p2p', None):
                server.p2p.shutdown()


if __name__ == '__main__':
    main()
