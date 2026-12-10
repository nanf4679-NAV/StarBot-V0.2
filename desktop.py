"""Windows desktop host for Agy Workbench."""

import argparse
import ctypes
from hashlib import sha256
import json
import logging
import os
from pathlib import Path
import shutil
import subprocess
import threading

import webview

from app import ROOT, create_server
from configuration import refresh_roles
from tablet import TabletLink, addresses
from verification import challenge_for_turn
from window_layout import DesktopLayout
from engine import read_roles
from inference import LocalInference
from machine import Toolbox, ToolError, atomic_write


class DesktopBridge:
    def __init__(self, toolbox, config, tablets, store):
        self._store = store
        self._tablets = tablets
        self._toolbox = toolbox
        self._config = config
        self._window = None
        self._layout = DesktopLayout()

    def assistant_layout(self, mode):
        return self._layout.change(self._window, mode)

    def open_google_verification(self, run_id):
        try:
            if not isinstance(run_id,str) or len(run_id)!=32:
                return {'error':'找不到这次验证请求。'}
            url = challenge_for_turn(self._store.verification_events(run_id))
            if not url:
                return {'error':'未找到这轮请求的验证地址。请打开 Antigravity，用同一账号发一条消息，按 Google 提示操作。'}
            os.startfile(url)
            return {'ok':True}
        except (OSError, ValueError):
            return {'error':'无法打开验证页。请在 Antigravity 中完成同一账号的验证。'}

    def tablet_control(self, action='status', value=''):
        try:
            return self._tablets.control(action, value)
        except (OSError, ValueError) as exc:
            return {'error': str(exc)}

    def choose_workspace(self):
        try:
            folder = self._window.create_file_dialog(webview.FileDialog.FOLDER, directory=self._toolbox.current())
            if not folder:
                return {'workspace': self._toolbox.current()}
            return {'workspace': self._toolbox.choose(folder[0])}
        except (OSError, ToolError) as exc:
            return {'error': str(exc)}

    def open_roles(self):
        notepad = Path(os.environ['SystemRoot']) / 'System32/notepad.exe'
        try:
            subprocess.Popen([str(notepad), str(self._config)], stdin=subprocess.DEVNULL,
                             stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        except OSError:
            return {'error': f'请手动打开 {self._config}'}
        return {'message': '角色配置已打开。保存后重新启动应用。'}


def desktop_notice(message):
    ctypes.windll.user32.MessageBoxW(None, message, 'Agy Workbench', 0x40)


def run_window(data_dir):
    data_dir.mkdir(parents=True, exist_ok=True)
    config = data_dir / 'roles.json'
    refresh_roles(config, ROOT / 'roles.json')
    logging.basicConfig(filename=data_dir / 'desktop.log', encoding='utf-8', level=logging.WARNING)
    toolbox = Toolbox(data_dir / 'machine.json', default=data_dir / 'workspace')
    roles = read_roles(config)
    inference = LocalInference(data_dir) if any(role.provider == 'bundled' for role in roles.values()) else None
    with create_server(roles, data_dir, toolbox=toolbox, inference=inference, config=config) as server:
        thread = threading.Thread(target=server.serve_forever, daemon=True)
        thread.start()
        tablets = TabletLink(server, data_dir)
        if server.relay:
            server.relay.tablets = tablets
        try:
            address_hint = tablets.prefs.get('host')
            if address_hint and address_hint in addresses():
                try:
                    tablets.start(address_hint)
                except OSError:
                    logging.warning('平板连接未能自动启用', exc_info=True)
            if server.relay and server.relay.config.get('enabled'):
                server.relay.start()
            if inference:
                inference.start()
            bridge = DesktopBridge(toolbox, config, tablets, server.workbench.store)
            address = f'http://127.0.0.1:{server.server_port}/#session={server.token}'
            bridge._window = webview.create_window('Agy Workbench', address, js_api=bridge, width=1240,
                                                    height=850, min_size=(820, 600), background_color='#f7f5ef')
            webview.settings['ALLOW_DOWNLOADS'] = True
            webview.settings['OPEN_EXTERNAL_LINKS_IN_BROWSER'] = True
            webview.start(gui='edgechromium', private_mode=True)
        finally:
            if server.relay:
                server.relay.close()
            tablets.close()
            server.shutdown()
            thread.join(timeout=2)
            if inference:
                inference.close()


def main():
    parser = argparse.ArgumentParser(description='Agy Workbench for Windows')
    parser.add_argument('--data-dir', type=Path, default=Path(os.environ['LOCALAPPDATA']) / 'Agy Workbench')
    directory = parser.parse_args().data_dir.resolve()
    digest = sha256(str(directory).casefold().encode('utf-8')).hexdigest()[:24]
    kernel = ctypes.WinDLL('kernel32', use_last_error=True)
    kernel.CreateMutexW.argtypes = (ctypes.c_void_p, ctypes.c_int, ctypes.c_wchar_p)
    kernel.CreateMutexW.restype = ctypes.c_void_p
    kernel.CloseHandle.argtypes = (ctypes.c_void_p,)
    mutex = kernel.CreateMutexW(None, False, f'Local\\AgyWorkbench-{digest}')
    try:
        if not mutex:
            raise OSError('Windows 无法创建应用实例。')
        if ctypes.get_last_error() == 183:
            return desktop_notice('Agy Workbench 已经打开。请从任务栏切换到现有窗口。')
        run_window(directory)
    except Exception as exc:
        logging.exception('Desktop startup failed')
        desktop_notice(f'启动失败。\n\n{exc}\n\n配置与日志目录：\n{directory}')
    finally:
        if mutex:
            kernel.CloseHandle(mutex)


if __name__ == '__main__':
    main()
