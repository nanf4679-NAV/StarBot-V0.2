"""A private llama.cpp instance owned by the desktop application."""

from dataclasses import replace
import http.client
import os
from pathlib import Path
import re
import secrets
import socket
import subprocess
import threading
import time

from providers import ProviderError


KEY = 'AGY_MANAGED_ENGINE_KEY'
MODEL = 'qwen-local'


def reserve_port():
    with socket.socket() as port:
        port.bind(('127.0.0.1', 0))
        return port.getsockname()[1]


class LocalInference:
    def __init__(self, data):
        self.folder = Path(os.environ.get('AGY_LOCAL_ENGINE_DIR', data / 'inference')).resolve()
        self.log_path = data / 'inference.log'
        self.lock = threading.Lock()
        self.process = None
        self.port = None
        self.booted = threading.Event()
        self.stopping = threading.Event()
        self.state = 'loading'
        self.device = ''
        self.message = '正在启动本机模型'
        self.token = secrets.token_urlsafe(32)
        os.environ[KEY] = self.token
        self.thread = threading.Thread(target=self.boot, daemon=True)

    def start(self):
        self.thread.start()

    def status(self):
        with self.lock:
            if self.state == 'ready' and self.process.poll() is not None:
                return {'state': 'error', 'message': '本机推理进程已退出，请重启应用。', 'device': ''}
            return {'state': self.state, 'message': self.message, 'device': self.device}

    def role(self, role):
        self.booted.wait(timeout=100)
        state = self.status()
        if state['state'] != 'ready':
            raise ProviderError(state['message'])
        return replace(role, provider='llamacpp', endpoint=f'http://127.0.0.1:{self.port}',
                       model=MODEL, api_key_env=KEY)

    def boot(self):
        try:
            configured = os.environ.get('AGY_LOCAL_MODEL_FILE')
            model = (Path(configured) if configured else self.folder / 'model.gguf')
            if not model.is_file():
                self.fail('本机模型资源缺失。请运行项目附带的 Setup-Local-Model.ps1。')
                return
            for name in ('vulkan', 'cpu'):
                exe = self.folder / name / 'llama-server.exe'
                if self.stopping.is_set():
                    return
                if exe.is_file() and self.launch(exe, model.resolve(), name):
                    return
            self.fail(f'本机模型无法启动。日志位于 {self.log_path}。')
        except (OSError, subprocess.SubprocessError, ValueError) as exc:
            self.fail(f'本机模型启动失败：{exc.__class__.__name__}。')
        finally:
            self.booted.set()

    def fail(self, message):
        with self.lock:
            self.state = 'error'
            self.message = message

    def launch(self, exe, model, backend):
        port = reserve_port()
        options = ['--n-gpu-layers', '0']
        device = 'CPU'
        if backend == 'vulkan':
            probe = subprocess.run([str(exe), '--list-devices'], capture_output=True, text=True, errors='replace',
                                   cwd=exe.parent, timeout=8, creationflags=subprocess.CREATE_NO_WINDOW)
            devices = probe.stdout + probe.stderr
            found = re.search(r'\b(Vulkan\d+):\s*([^\r\n]*NVIDIA[^\r\n]*)', devices, re.I)
            if not found:
                return False
            device = found[2].split('(')[0].strip()
            options = ['--device', found[1], '--n-gpu-layers', '99', '--flash-attn', 'on']
        self.log_path.parent.mkdir(parents=True, exist_ok=True)
        with self.log_path.open('ab') as stdout:
            process = subprocess.Popen([str(exe), '--model', str(model), '--alias', MODEL,
                                        '--host', '127.0.0.1', '--port', str(port), '--api-key', self.token,
                                        '--no-webui', '--ctx-size', '16384', '--parallel', '2', *options],
                                       cwd=exe.parent, stdin=subprocess.DEVNULL, stdout=stdout,
                                       stderr=subprocess.STDOUT, creationflags=subprocess.CREATE_NO_WINDOW)
        with self.lock:
            self.process = process
        for _ in range(110):
            if process.poll() is not None or self.stopping.is_set():
                break
            client = http.client.HTTPConnection('127.0.0.1', port, timeout=0.5)
            try:
                client.request('GET', '/health', headers={'Authorization': f'Bearer {self.token}'})
                if client.getresponse().status == 200:
                    with self.lock:
                        self.port = port
                        self.state = 'ready'
                        self.device = device
                        self.message = f'本机模型就绪 · {device}'
                    return True
            except (OSError, http.client.HTTPException):
                pass
            finally:
                client.close()
            time.sleep(0.35)
        self.terminate(process)
        return False

    @staticmethod
    def terminate(process):
        if process and process.poll() is None:
            process.terminate()
            try:
                process.wait(timeout=4)
            except subprocess.TimeoutExpired:
                process.kill()
                process.wait(timeout=4)

    def close(self):
        self.stopping.set()
        with self.lock:
            process = self.process
        self.terminate(process)
        if self.thread.is_alive():
            self.thread.join(timeout=2)
