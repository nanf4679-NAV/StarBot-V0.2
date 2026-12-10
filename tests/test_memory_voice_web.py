"""第 3–6 步综合测试：小伴记忆本、语音通话纪要沉淀、音色/按键说话偏好、联网实时检索。"""

import http.client
import json
from pathlib import Path
import tempfile
import threading
import time
import unittest
from unittest.mock import patch

import app as web_app
from engine import read_roles
from machine import Toolbox
from voice import VoiceService
import web_search


class MemoryVoiceAndWebSearchTests(unittest.TestCase):
    def test_memory_crud_auto_capture_and_prompt_injection(self):
        root = Path(__file__).resolve().parent.parent
        roles = read_roles(root / 'roles.json')
        captured_systems = []

        def fake_provider(role, phase, messages, local, runtime):
            captured_systems.append(messages[0]['content'])
            return '好的，我牢牢记住了！'

        with tempfile.TemporaryDirectory() as tmp:
            p = Path(tmp)
            tools = Toolbox(p / 'ws.json', default=p / 'ws')
            server = web_app.create_server(roles, p, port=0, toolbox=tools)
            server.workbench.provider = fake_provider
            t = threading.Thread(target=server.serve_forever, daemon=True)
            t.start()
            try:
                port = server.server_port
                hdrs = {'Content-Type': 'application/json', 'X-Workbench-Token': server.token}

                def req(method, path, body=None):
                    conn = http.client.HTTPConnection('127.0.0.1', port, timeout=10)
                    try:
                        conn.request(method, path, json.dumps(body).encode('utf-8') if body is not None else None, hdrs)
                        r = conn.getresponse()
                        return r.status, json.loads(r.read())
                    finally:
                        conn.close()

                # 1. 手动新增 + 置顶
                st, res = req('POST', '/api/memories', {
                    'action': 'add', 'category': '称呼与身份', 'content': '叫我阿星，喜欢宇宙与编程'
                })
                self.assertEqual(st, 200)
                mem_id = res['item']['id']
                st, res = req('POST', '/api/memories', {'action': 'pin', 'id': mem_id})
                self.assertTrue(res['item']['pinned'])

                # 2. 对话自动捕获明确记忆 + 系统提示词自动注入记忆本
                st, started = req('POST', '/api/runs', {
                    'mode': 'chat', 'room': 'role:lead', 'role': 'lead',
                    'runtime': 'demo', 'local': True,
                    'prompt': '请记住我正在设计一款太空冒险游戏',
                })
                self.assertEqual(st, 202)
                rid = started['id']
                for _ in range(40):
                    _, run = req('GET', f'/api/run?id={rid}')
                    if run['status'] in ('done', 'failed'):
                        break
                    time.sleep(0.05)
                self.assertEqual(run['status'], 'done')
                self.assertTrue(captured_systems)
                self.assertIn('叫我阿星，喜欢宇宙与编程', captured_systems[0])
                self.assertIn('正在设计一款太空冒险游戏', captured_systems[0])

                # 3. 语音状态接口自动携带 memory_prompt、voice_name 与 ptt_mode
                st, vst = req('GET', '/api/voice/status')
                self.assertEqual(st, 200)
                self.assertIn('叫我阿星', vst['memory_prompt'])
                self.assertEqual(vst['voice_name'], 'Tina')
                self.assertFalse(vst['ptt_mode'])
                self.assertGreaterEqual(len(vst['voices']), 6)

                # 4. 通话纪要沉淀回文字会话
                st, sum_res = req('POST', '/api/voice/summary', {
                    'duration_sec': 95,
                    'room': 'role:lead',
                    'lines': [
                        {'speaker': '小伴', 'text': '喂～阿星，今天过得怎么样？'},
                        {'speaker': '你', 'text': '记住我明天下午三点要参加航模社活动'},
                    ],
                })
                self.assertEqual(st, 200)
                self.assertTrue(sum_res['saved'])
                _, sum_run = req('GET', f'/api/run?id={sum_res["run_id"]}')
                self.assertIn('语音通话纪要', sum_run['result'])
                self.assertIn('01:35', sum_run['prompt'])
                self.assertIsNotNone(sum_res.get('memory'))

                # 5. 删除记忆
                st, del_res = req('POST', '/api/memories', {'action': 'delete', 'id': mem_id})
                self.assertEqual(st, 200)
                self.assertFalse(any(m['id'] == mem_id for m in del_res['memories']))
            finally:
                server.shutdown()
                server.server_close()

    def test_voice_preferences_persist_without_key_reentry(self):
        with tempfile.TemporaryDirectory() as tmp:
            svc = VoiceService(Path(tmp))
            res = svc.configure({'voice_name': 'Ethan', 'ptt_mode': True})
            self.assertEqual(res['voice_name'], 'Ethan')
            self.assertTrue(res['ptt_mode'])
            # 重新实例化验证持久化
            again = VoiceService(Path(tmp)).settings()
            self.assertEqual(again['voice_name'], 'Ethan')
            self.assertTrue(again['ptt_mode'])

    def test_web_search_parsers_and_engine_privacy_gate(self):
        bing_html = (
            '<ul><li class="b_algo"><h2><a href="https://example.com/star">星穹探测最新进展</a></h2>'
            '<p>最新探测器已于今天清晨顺利入轨。</p></li></ul>'
        )
        hits = web_search._parse_bing_html(bing_html, 5)
        self.assertEqual(len(hits), 1)
        self.assertEqual(hits[0]['title'], '星穹探测最新进展')

        ddg_html = (
            '<div class="result"><a class="result__a" href="https://duckduckgo.com/l/?uddg=https%3A%2F%2Fexample.org%2Fnews">今日天文速报</a>'
            '<a class="result__snippet">今晚可见明亮流星雨。</a></div>'
        )
        ddg_hits = web_search._parse_ddg_html(ddg_html, 5)
        self.assertEqual(ddg_hits[0]['url'], 'https://example.org/news')
        ctx = web_search.format_search_context('流星雨', ddg_hits)
        self.assertIn('今日天文速报', ctx)

        # 验证 engine.py 在非本地模式触发联网注入、在 local=True 时严格禁止联网
        root = Path(__file__).resolve().parent.parent
        roles = read_roles(root / 'roles.json')
        seen_prompts = []

        def fake_provider(role, phase, messages, local, runtime):
            seen_prompts.append((local, messages[-1]['content']))
            return '已根据最新资料整理完毕。'

        with tempfile.TemporaryDirectory() as tmp, patch('engine.live_web_search', return_value=hits) as mock_search:
            server = web_app.create_server(roles, Path(tmp), port=0)
            server.workbench.provider = fake_provider
            t = threading.Thread(target=server.serve_forever, daemon=True)
            t.start()
            try:
                port = server.server_port
                hdrs = {'Content-Type': 'application/json', 'X-Workbench-Token': server.token}

                def post_run(local_flag):
                    conn = http.client.HTTPConnection('127.0.0.1', port, timeout=10)
                    try:
                        conn.request('POST', '/api/runs', json.dumps({
                            'mode': 'chat', 'room': 'role:research', 'role': 'research',
                            'runtime': 'demo', 'local': local_flag, 'web_search': True,
                            'prompt': '今天有什么航天新闻？',
                        }).encode(), hdrs)
                        rid = json.loads(conn.getresponse().read())['id']
                        for _ in range(40):
                            conn.request('GET', f'/api/run?id={rid}', headers=hdrs)
                            run = json.loads(conn.getresponse().read())
                            if run['status'] in ('done', 'failed'):
                                return run
                            time.sleep(0.05)
                    finally:
                        conn.close()

                # 非本地模式 -> 允许联网
                r_online = post_run(False)
                self.assertEqual(r_online['status'], 'done')
                self.assertEqual(mock_search.call_count, 1)
                self.assertIn('星穹探测最新进展', seen_prompts[-1][1])
                self.assertTrue(any(e['phase'] == 'web_search' for e in r_online['events']))

                # 本地隐私模式 -> 严格跳过联网
                r_local = post_run(True)
                self.assertEqual(r_local['status'], 'done')
                self.assertEqual(mock_search.call_count, 1)  # 未再次调用
                self.assertNotIn('星穹探测最新进展', seen_prompts[-1][1])
            finally:
                server.shutdown()
                server.server_close()


if __name__ == '__main__':
    unittest.main()
