"""An explicitly enabled, paired TLS endpoint for the Android companion."""
from datetime import datetime, timedelta, timezone
from hashlib import sha256
import base64
import http.client
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import ipaddress
import json
from pathlib import Path
import re
import secrets
import socket
import ssl
import sys
import threading
import time
from urllib.parse import urlsplit

from cryptography import x509
from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import ec
from cryptography.x509.oid import NameOID

from configuration import protect
from machine import atomic_write

PORT = 17934
GET = {'/api/settings', '/api/runs', '/api/run', '/api/search', '/api/memories', '/api/predict-next', '/api/artifact', '/api/attachment', '/api/engine', '/api/models', '/api/voice/status'}
POST = {'/api/tuning', '/api/runs', '/api/groups', '/api/sessions', '/api/approval', '/api/cancel', '/api/voice/offer', '/api/voice/task', '/api/voice/summary', '/api/voice/transcribe', '/api/voice/tts', '/api/voice/fast-turn', '/api/memories', '/api/attachments'}
PRIVATE = [ipaddress.ip_network(net) for net in ('10.0.0.0/8', '172.16.0.0/12', '192.168.0.0/16')]

def addresses():
    return sorted({row[4][0] for row in socket.getaddrinfo(socket.gethostname(), None, socket.AF_INET)
                   if any(ipaddress.ip_address(row[4][0]) in net for net in PRIVATE)},
                  key=lambda addr: (not addr.startswith('192.168.'), addr))

def tls_identity(directory):
    certfile, keyfile = directory / 'tablet-cert.pem', directory / 'tablet-key.pem'
    secretfile = directory / 'tablet-tls.json'
    if not (certfile.exists() and keyfile.exists() and secretfile.exists()):
        key = ec.generate_private_key(ec.SECP256R1())
        name = x509.Name([x509.NameAttribute(NameOID.COMMON_NAME, 'Agy Workbench')])
        now = datetime.now(timezone.utc)
        cert = (x509.CertificateBuilder().subject_name(name).issuer_name(name).public_key(key.public_key())
                .serial_number(x509.random_serial_number()).not_valid_before(now - timedelta(days=1))
                .not_valid_after(now + timedelta(days=3650)).sign(key, hashes.SHA256()))
        password = secrets.token_urlsafe(32).encode()
        atomic_write(keyfile, key.private_bytes(serialization.Encoding.PEM, serialization.PrivateFormat.PKCS8,
                                                serialization.BestAvailableEncryption(password)).decode(), True)
        atomic_write(certfile, cert.public_bytes(serialization.Encoding.PEM).decode(), True)
        atomic_write(secretfile, json.dumps(base64.b64encode(protect(password)).decode()), True)
    password = protect(base64.b64decode(json.loads(secretfile.read_text())), decrypt=True)
    ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    ctx.minimum_version = ssl.TLSVersion.TLSv1_2
    ctx.load_cert_chain(certfile, keyfile, password)
    cert = x509.load_pem_x509_certificate(certfile.read_bytes())
    return ctx, cert.fingerprint(hashes.SHA256()).hex()

class TabletServer(ThreadingHTTPServer):
    def handle_error(self, request, client_address):
        if not isinstance(sys.exc_info()[1], (ssl.SSLError, ConnectionError, TimeoutError)):
            super().handle_error(request, client_address)


class TabletLink:
    def __init__(self, desktop, directory):
        self.desktop = desktop
        self.directory = Path(directory)
        self.file = self.directory / 'tablets.json'
        self.prefs = json.loads(self.file.read_text('utf-8')) if self.file.exists() else {}
        self.devices = self.prefs.setdefault('devices', {})
        self.lock = threading.RLock()
        self.listener = None
        self.pending = {}
        self.pin = ''
        self.pair_until = 0

    def save(self):
        atomic_write(self.file, json.dumps(self.prefs, ensure_ascii=False), True)

    def start(self, host, port=PORT):
        context, self.pin = tls_identity(self.directory)
        server = TabletServer((host, port), TabletHandler)
        server.link = self
        server.tls = context
        self.listener = server
        threading.Thread(target=server.serve_forever, daemon=True).start()

    def close(self):
        if self.listener:
            self.listener.shutdown()
            self.listener.server_close()
            self.listener = None
        self.pending.clear()

    def control(self, action='status', value=''):
        with self.lock:
            hosts = addresses()
            self.pair_until = time.monotonic() + 12 if action != 'dismiss' else 0
            if action == 'enable' and not self.listener:
                if value not in hosts:
                    raise ValueError('请连接家庭 Wi-Fi，并选择电脑在该网络上的地址。')
                self.start(value)
                self.prefs['host'] = value
                self.save()
            elif action == 'disable':
                self.close()
                self.prefs.pop('host', None)
                self.save()
            self.expire()
            if action in ('approve','deny'):
                item = self.pending.pop(value, None)
                if not item or not item.get('code'):
                    raise ValueError('这次配对已过期，请在平板上重试。')
                if action == 'approve':
                    self.devices[value] = item['name']
                    self.save()
            elif action == 'revoke':
                self.devices.pop(value, None)
                self.save()
            return {'address': self.listener.server_address[0] if self.listener else '', 'hosts': hosts,
                    'pending': [{'id': k, 'code': v['code'], 'name': v['name']} for k,v in self.pending.items() if v.get('code')],
                    'devices': [{'id': k, 'name': v} for k,v in self.devices.items()]}

    def expire(self):
        self.pending = {k:v for k,v in self.pending.items() if v['until'] > time.monotonic()}

    def pair(self, step, data):
        fingerprint = data.get('id')
        proof = data.get('proof')
        if not all(isinstance(v,str) and re.fullmatch('[0-9a-f]{64}',v) for v in (fingerprint,proof)):
            raise ValueError('配对请求无效。')
        with self.lock:
            self.expire()
            if self.pair_until <= time.monotonic():
                raise ValueError('请先在电脑上打开「连接平板」。')
            if step == '/pair':
                name = data.get('name')
                if (not isinstance(name,str) or len(self.pending) >= 5 or fingerprint in self.pending
                        or fingerprint in self.devices):
                    raise ValueError('请稍后重新配对。')
                challenge = secrets.token_hex(32)
                self.pending[fingerprint] = {'commit':proof, 'challenge':challenge, 'name':name.strip()[:60] or 'Android',
                                             'until':time.monotonic() + 120}
                return {'challenge':challenge}
            item = self.pending.get(fingerprint)
            if not item or not secrets.compare_digest(sha256(proof.encode()).hexdigest(), item['commit']):
                raise ValueError('配对已过期，请重试。')
            transcript = ':'.join((self.pin, fingerprint, item['challenge'], proof))
            item['code'] = str(int(sha256(transcript.encode()).hexdigest()[:12], 16) % 100000000).zfill(8)
            return {'pending':True}

class TabletHandler(BaseHTTPRequestHandler):
    def setup(self):
        self.request.settimeout(8)
        self.request = self.server.tls.wrap_socket(self.request, server_side=True)
        super().setup()

    def log_message(self, *args):
        pass

    def reply(self, status, obj):
        body = json.dumps(obj, ensure_ascii=False).encode()
        self.send_response(status)
        self.send_header('Content-Type','application/json; charset=utf-8')
        self.send_header('Content-Length',str(len(body)))
        self.send_header('Cache-Control','no-store')
        self.end_headers()
        self.wfile.write(body)

    def handle_api(self):
        link = self.server.link
        route = urlsplit(self.path)
        path = route.path
        if route.scheme or route.netloc or self.headers.get('Origin'):
            return self.reply(403, {'error':'请使用已配对的平板客户端。'})
        body = None
        if self.command == 'POST':
            if self.headers.get_content_type() != 'application/json':
                return self.reply(415, {'error':'请求格式无效。'})
            try:
                size = int(self.headers.get('Content-Length', '0'))
                limit = 11_000_000 if path == '/api/attachments' else 50000
                if not 0 < size <= limit:
                    raise ValueError()
                body = self.rfile.read(size)
                data = json.loads(body)
                if not isinstance(data,dict):
                    raise ValueError()
            except (ValueError,OSError):
                return self.reply(400, {'error':'请求格式无效。'})
        secret = self.headers.get('X-Device-Token','')
        if self.command == 'POST' and path in ('/pair','/pair-confirm'):
            try:
                return self.reply(202, link.pair(path, data))
            except ValueError as exc:
                return self.reply(400, {'error':str(exc)})
        if self.command == 'POST' and path == '/pair-state':
            identity = data.get('id')
            with link.lock:
                return self.reply(200, {'paired':isinstance(identity,str) and identity in link.devices})
        key = sha256(secret.encode()).hexdigest()
        with link.lock:
            paired = key in link.devices
        if not paired:
            return self.reply(403, {'error':'请先在电脑上确认配对。'})
        if self.command == 'GET' and path == '/paired':
            return self.reply(200, {'paired':True})
        if path not in (POST if self.command == 'POST' else GET):
            return self.reply(404, {'error':'此操作需要在电脑上进行。'})
        upstream = http.client.HTTPConnection('127.0.0.1',link.desktop.server_port,timeout=30 if path in ('/api/attachments','/api/attachment') else 20)
        try:
            upstream.request(self.command,self.path,body,{'X-Workbench-Token':link.desktop.token,
                                                           'Content-Type':'application/json'})
            response = upstream.getresponse()
            result = json.loads(response.read())
            if path == '/api/settings' and response.status == 200:
                result.update(token='', surface='tablet', connections=False, providers={})
                result['host_state'] = {
                    **(result.get('host_state') or {}),
                    'connected_via': 'desktop_lan',
                    'pc_online': True,
                    'standby_active': False,
                    'active_host_label': '本机电脑（局域网直连）',
                }
                relay = getattr(link.desktop, 'relay', None)
                if relay:
                    fallback = relay.tablet_fallback()
                    if fallback:
                        result['relay_fallback'] = fallback
                for role in result['roles']:
                    for field in ('system','key_configured','api_key_env','endpoint','skills'):
                        role.pop(field,None)
            self.reply(response.status,result)
        except (OSError,ValueError,http.client.HTTPException):
            self.reply(502, {'error':'电脑暂时没有响应。'})
        finally:
            upstream.close()

    do_GET = handle_api
    do_POST = handle_api
