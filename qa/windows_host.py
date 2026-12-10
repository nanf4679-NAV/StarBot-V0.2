"""Hidden Windows host for the UI handoff check. All test state is temporary."""

import json
from pathlib import Path
import sys
import tempfile
import threading
import time

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

import webview
from app import ROOT, create_server
from desktop import DesktopBridge
from engine import read_roles
from machine import Toolbox


class TestBridge(DesktopBridge):
    def window_snapshot(self):
        from System import Action

        form = self._window.native
        result = {}

        def read():
            result.update(left=form.Left, top=form.Top, width=form.Width, height=form.Height,
                          pinned=form.TopMost, visible=form.Visible, rounded=form.Region is not None)

        form.Invoke(Action(read))
        return result


def fixture_reply(role, phase, messages, local, runtime):
    if phase == 'conversation' and '清单' in messages[-1]['content']:
        return json.dumps({'delegate': 'builder', 'task': '整理周末清单'})
    if phase == 'work':
        time.sleep(2)
        return '带水和外套。'
    if phase == 'finish':
        return json.dumps({'summary': '实施员写好了周末清单。'})
    return '收到你的消息。'


def main():
    with tempfile.TemporaryDirectory(prefix='agy-ui-') as folder:
        data = Path(folder)
        config = data / 'roles.json'
        config.write_bytes((ROOT / 'roles.json').read_bytes())
        toolbox = Toolbox(data / 'machine.json', default=data / 'workspace')
        with create_server(read_roles(config), data, config=config, toolbox=toolbox) as server:
            server.workbench.provider = fixture_reply
            service = threading.Thread(target=server.serve_forever, daemon=True)
            service.start()
            bridge = TestBridge(toolbox, config, None, server.workbench.store)
            url = f'http://127.0.0.1:{server.server_port}/#session={server.token}'
            bridge._window = webview.create_window('Agy UI QA', url, js_api=bridge, hidden=True,
                                                   width=1180, height=800, min_size=(820, 600))
            webview.settings['REMOTE_DEBUGGING_PORT'] = int(sys.argv[1])

            def stop_with_test_runner():
                sys.stdin.buffer.read()
                bridge._window.destroy()

            try:
                webview.start(stop_with_test_runner, gui='edgechromium', private_mode=True)
            finally:
                server.shutdown()
                service.join()


if __name__ == '__main__':
    main()
