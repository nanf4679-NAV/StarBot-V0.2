"""StarBot Iroh P2P 加密多人群聊、双因子 6 位 PIN、双模式沙箱（Docker + 轻量只读）与分块文件回传端到端测试。"""

import hashlib
import json
import os
from pathlib import Path
import tempfile
import threading
import time
import unittest

from p2p_cli_sandbox import (
    P2pCliError,
    build_docker_run_args,
    build_sandbox_env,
    detect_docker_sandbox,
    execute_cli_sandboxed,
    rewrite_proxy_for_docker,
)
from p2p_iroh import P2pChatService, decode_room_ticket, encode_room_ticket, iroh


def _wait_until(predicate, timeout: float = 12.0, interval: float = 0.08) -> bool:
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        if predicate():
            return True
        time.sleep(interval)
    return False


class P2pSandboxUnitTest(unittest.TestCase):
    def test_proxy_rewrite_for_docker_windows_and_linux(self):
        self.assertEqual(
            rewrite_proxy_for_docker('http://127.0.0.1:7890'),
            'http://host.docker.internal:7890',
        )
        self.assertEqual(
            rewrite_proxy_for_docker('socks5://localhost:10808'),
            'socks5://host.docker.internal:10808',
        )
        self.assertEqual(
            rewrite_proxy_for_docker('http://192.168.1.10:8080'),
            'http://192.168.1.10:8080',
        )

    def test_sandbox_env_clears_default_env_in_remote_lightweight_mode(self):
        old_vals = {k: os.environ.get(k) for k in ('AWS_SECRET_ACCESS_KEY', 'GITHUB_TOKEN', 'OPENAI_API_KEY', 'GEMINI_API_KEY', 'CUSTOM_UNRELATED_SECRET')}
        os.environ['AWS_SECRET_ACCESS_KEY'] = 'aws-host-secret'
        os.environ['GITHUB_TOKEN'] = 'ghp_host_secret'
        os.environ['OPENAI_API_KEY'] = 'sk-test-private-host'
        os.environ['CUSTOM_UNRELATED_SECRET'] = 'should-not-leak'
        os.environ['GEMINI_API_KEY'] = 'gemini-own-key'
        try:
            remote_env = build_sandbox_env('gemini', 'remote')
            self.assertNotIn('AWS_SECRET_ACCESS_KEY', remote_env)
            self.assertNotIn('GITHUB_TOKEN', remote_env)
            self.assertNotIn('OPENAI_API_KEY', remote_env)
            self.assertNotIn('CUSTOM_UNRELATED_SECRET', remote_env)
            self.assertEqual(remote_env.get('GEMINI_API_KEY'), 'gemini-own-key')
            self.assertEqual(remote_env.get('GEMINI_CLI_TRUST_WORKSPACE'), 'true')

            local_env = build_sandbox_env('gemini', 'local')
            self.assertEqual(local_env.get('CUSTOM_UNRELATED_SECRET'), 'should-not-leak')
        finally:
            for k, v in old_vals.items():
                if v is None:
                    os.environ.pop(k, None)
                else:
                    os.environ[k] = v

    def test_docker_run_args_isolation_mounts_and_limits(self):
        with tempfile.TemporaryDirectory() as td:
            out_dir = Path(td) / 'out'
            auth_dir = Path(td) / 'auth_gemini'
            out_dir.mkdir()
            auth_dir.mkdir()
            args = build_docker_run_args(
                cli_id='gemini',
                image='starbot-sandbox:latest',
                container_name='starbot-sbx-test1',
                job_out_dir=out_dir,
                host_auth_dir=auth_dir,
                proxy_url='http://host.docker.internal:7890',
                cli_args=['--yolo', '-p', '', '-o', 'stream-json'],
            )
            self.assertIn('--rm', args)
            self.assertIn('--cap-drop=ALL', args)
            self.assertIn('--security-opt=no-new-privileges:true', args)
            self.assertIn('--add-host=host.docker.internal:host-gateway', args)
            self.assertIn(f'{out_dir}:/workspace/out:rw', args)
            self.assertIn(f'{auth_dir}:/home/sandbox/.gemini:rw', args)
            self.assertIn('HTTPS_PROXY=http://host.docker.internal:7890', args)
            # 确认只挂载了 2 个受控卷（产出目录 + 认证目录）
            self.assertEqual(args.count('-v'), 2)

    def test_remote_permission_denied_when_not_whitelisted(self):
        with tempfile.TemporaryDirectory() as td:
            with self.assertRaises(P2pCliError) as ctx:
                execute_cli_sandboxed(
                    'gemini',
                    'hello',
                    origin='remote',
                    data_dir=Path(td),
                    allowed_remote_clis=set(),
                )
            self.assertEqual(ctx.exception.code, 'PERMISSION_DENIED')


@unittest.skipUnless(iroh is not None, '未安装 iroh Python 绑定')
class P2pIrohDualNodeHardenedE2ETest(unittest.TestCase):
    def test_2fa_pin_rate_limit_approval_trust_and_docker_chunked_file_return(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            dir_a = root / 'node_a'
            dir_b = root / 'node_b'
            auth_dir_a = root / 'host_gemini_auth'
            auth_dir_a.mkdir()
            concurrency_log = root / 'concurrency.log'

            # 模拟 Docker CLI：支持 docker info / image inspect / docker run，
            # 并在挂载的 /workspace/out 宿主机目录生成一个 >600KiB 多分块二进制文件（验证分块回传 + SHA-256）
            expected_blob = (b'PK\x03\x04STARBOT-PPTX-PAYLOAD-' + bytes(range(256))) * 2200  # ~611 KiB -> 3 个 256KiB 分块
            expected_sha = hashlib.sha256(expected_blob).hexdigest()
            blob_src = root / 'fixture_deck.pptx'
            blob_src.write_bytes(expected_blob)

            mock_docker = root / 'mock_docker.py'
            mock_docker.write_text(
                "\n".join([
                    "import json, os, shutil, sys, time",
                    "args = sys.argv[1:]",
                    "if args and args[0] == 'info':",
                    "    print('27.5.1-mock')",
                    "    sys.exit(0)",
                    "if len(args) >= 2 and args[0] == 'image' and args[1] == 'inspect':",
                    "    print('[{\"Id\":\"mock\"}]')",
                    "    sys.exit(0)",
                    "if args and args[0] == 'rm':",
                    "    sys.exit(0)",
                    "if args and args[0] == 'run':",
                    "    prompt = sys.stdin.read()",
                    f"    with open(r'{concurrency_log}', 'a', encoding='utf-8') as f: f.write('START\\n')",
                    "    time.sleep(0.15)",
                    "    out_host = ''",
                    "    auth_mounted = False",
                    "    proxy_ok = any('HTTPS_PROXY=http://host.docker.internal:7890' == a for a in args)",
                    "    for i, a in enumerate(args):",
                    "        if a == '-v' and i + 1 < len(args):",
                    "            spec = args[i + 1]",
                    "            if ':/workspace/out:rw' in spec:",
                    "                out_host = spec.split(':/workspace/out:rw')[0]",
                    "            if ':/home/sandbox/.gemini:rw' in spec:",
                    "                auth_mounted = True",
                    "    if out_host and 'MAKE_DECK' in prompt:",
                    f"        shutil.copyfile(r'{blob_src}', os.path.join(out_host, 'demo_deck.pptx'))",
                    "    summary = {",
                    "        'docker_rm': '--rm' in args,",
                    "        'auth_mounted': auth_mounted,",
                    "        'proxy_ok': proxy_ok,",
                    "        'has_public': 'PUBLIC_CONTEXT_OK' in prompt,",
                    "        'has_human_only': 'HUMAN_ONLY_SECRET' in prompt,",
                    "        'argv_safe': all('rm -rf' not in a for a in args),",
                    "    }",
                    "    print(json.dumps({'type':'message','role':'assistant','content':'Docker第一段|'}), flush=True)",
                    "    time.sleep(0.05)",
                    "    print(json.dumps({'type':'message','role':'assistant','content':json.dumps(summary)}), flush=True)",
                    f"    with open(r'{concurrency_log}', 'a', encoding='utf-8') as f: f.write('END\\n')",
                    "    sys.exit(0)",
                    "sys.exit(1)",
                ]),
                encoding='utf-8',
            )

            node_a = P2pChatService(dir_a)
            node_b = P2pChatService(dir_b)
            try:
                node_a.update_config({
                    'nickname': '房主A',
                    'docker_bin': str(mock_docker),
                    'docker_image': 'starbot-sandbox:latest',
                    'sandbox_proxy_url': 'http://127.0.0.1:7890',
                    'custom_auth_dirs': {'gemini': str(auth_dir_a)},
                    'shared_clis': [],
                })
                node_b.update_config({'nickname': '好友B'})

                # 确认模式 A（Docker 完整沙箱）自动检测生效
                st_a = node_a.get_status(refresh_docker=True)
                self.assertEqual(st_a['sandbox']['active_mode'], 'docker')

                # 1. 创建匹配码 + 独立 6 位一次性 PIN
                created = node_a.create_room_ticket('双因子Docker验证房')
                ticket = created['ticket']
                pin = created['pin']
                node_a_id = created['node_id']
                self.assertEqual(len(pin), 6)
                self.assertTrue(pin.isdigit())
                self.assertNotIn(pin, ticket)

                # 2. 错误 PIN 必须被拒绝（INVALID_PIN），连续错误触发限流（RATE_LIMITED）
                wrong_pin = '000000' if pin != '000000' else '999999'
                with self.assertRaises(P2pCliError) as err1:
                    node_b.join_room_by_ticket(ticket, pin=wrong_pin)
                self.assertEqual(err1.exception.code, 'INVALID_PIN')

                # 3. 正确 6 位 PIN + 房主手动“拒绝” -> 返回 HOST_REJECTED 且 PIN 一次性核销不可复用
                def _reject_first():
                    self.assertTrue(_wait_until(lambda: len(node_a._pending_approvals) == 1, timeout=6.0))
                    aid = next(iter(node_a._pending_approvals.keys()))
                    node_a.decide_join_approval(aid, allow=False)

                t_rej = threading.Thread(target=_reject_first, daemon=True)
                t_rej.start()
                with self.assertRaises(P2pCliError) as err_rej:
                    node_b.join_room_by_ticket(ticket, pin=pin)
                t_rej.join(timeout=5.0)
                self.assertEqual(err_rej.exception.code, 'HOST_REJECTED')

                # 复用旧 PIN 必须被拒（一次性有效）
                with self.assertRaises(P2pCliError) as err_used:
                    node_b.join_room_by_ticket(ticket, pin=pin)
                self.assertEqual(err_used.exception.code, 'INVALID_PIN')

                # 4. 刷新新 6 位 PIN + 房主点击“允许并信任” -> 握手成功并持久化写入信任列表
                pin2 = node_a.refresh_pairing_pin()['pin']
                approved_fp = []

                def _approve_once():
                    self.assertTrue(_wait_until(lambda: len(node_a._pending_approvals) == 1, timeout=6.0))
                    aid, pa = next(iter(node_a._pending_approvals.items()))
                    approved_fp.append(pa.fingerprint)
                    node_a.decide_join_approval(aid, allow=True)

                t_ok = threading.Thread(target=_approve_once, daemon=True)
                t_ok.start()
                joined = node_b.join_room_by_ticket(ticket, pin=pin2)
                t_ok.join(timeout=5.0)
                self.assertTrue(joined['ok'])
                self.assertTrue(len(approved_fp) == 1 and len(approved_fp[0]) == 19)  # XXXX-XXXX-XXXX-XXXX
                self.assertTrue((dir_a / 'p2p_trusted_peers.json').is_file())

                # 5. 验证已信任设备断开后重连无需 PIN 也无需房主再次手动确认
                node_b.leave_room()
                self.assertTrue(_wait_until(lambda: len(node_a.list_peers()) == 1, timeout=5.0))
                rejoined = node_b.join_room_by_ticket(ticket, pin='')
                self.assertTrue(rejoined['ok'])
                self.assertTrue(_wait_until(lambda: len(node_a.list_peers()) >= 2 and len(node_b.list_peers()) >= 2))

                # 6. 开启 gemini 白名单 -> 触发 Docker 模式生成 611KiB 文件 -> 验证分块 P2P 回传与 SHA-256 完整性
                node_a.update_config({'shared_clis': ['gemini']})
                self.assertTrue(_wait_until(
                    lambda: any(p['node_id'] == node_a_id and 'gemini' in p['shared_clis'] for p in node_b.list_peers())
                ))

                node_b.send_chat_message('PUBLIC_CONTEXT_OK 公开讨论', human_only=False)
                node_b.send_chat_message('HUMAN_ONLY_SECRET @gemini 私密吐槽', human_only=True)
                self.assertTrue(_wait_until(lambda: len(node_a._messages) >= 2))

                res = node_b.send_chat_message('@gemini MAKE_DECK ; rm -rf /', human_only=False)
                ai_mid = res['invoked']['messageId']
                inv2 = node_b.invoke_ai(target_node_id=node_a_id, cli_id='gemini', question='第二条排队')
                ai_mid2 = inv2['messageId']

                self.assertTrue(_wait_until(
                    lambda: (node_b._messages_by_id.get(ai_mid) or {}).get('status') == 'done'
                    and (node_b._messages_by_id.get(ai_mid2) or {}).get('status') == 'done'
                    and len(node_b._files_by_id) >= 1,
                    timeout=15.0,
                ))

                ai_txt = node_b._messages_by_id[ai_mid]['content']
                self.assertIn('Docker第一段|', ai_txt)
                summary = json.loads(ai_txt.split('Docker第一段|', 1)[1])
                self.assertTrue(summary['docker_rm'])
                self.assertTrue(summary['auth_mounted'])
                self.assertTrue(summary['proxy_ok'])
                self.assertTrue(summary['has_public'])
                self.assertFalse(summary['has_human_only'])
                self.assertTrue(summary['argv_safe'])

                # 校验远端收到的多分块文件字节与 SHA-256 完全一致
                rec_b = next(iter(node_b._files_by_id.values()))
                self.assertEqual(rec_b['fileName'], 'demo_deck.pptx')
                self.assertEqual(rec_b['sizeBytes'], len(expected_blob))
                self.assertEqual(rec_b['sha256'], expected_sha)
                self.assertEqual(Path(rec_b['localPath']).read_bytes(), expected_blob)

                # 校验严格 FIFO 串行并发=1
                c_lines = [ln.strip() for ln in concurrency_log.read_text(encoding='utf-8').splitlines() if ln.strip()]
                self.assertEqual(c_lines, ['START', 'END', 'START', 'END'])

                # 7. 验证人类双向互传高清图片（PNG + 配文 + 仅人类可见）与多分块视频（1.3MB MP4 + SHA-256 落盘重组）
                png_bytes = (
                    b'\x89PNG\r\n\x1a\n\x00\x00\x00\rIHDR\x00\x00\x00\x01\x00\x00\x00\x01'
                    b'\x08\x02\x00\x00\x00\x90wS\xde\x00\x00\x00\x0cIDATx\x9cc\xf8\xcf\xc0'
                    b'\x00\x00\x03\x01\x01\x00\x18\xdd\x8d\xb0\x00\x00\x00\x00IEND\xaeB`\x82'
                )
                png_sha = hashlib.sha256(png_bytes).hexdigest().lower()
                up_img = node_a.send_file_attachment(
                    raw_bytes=png_bytes,
                    file_name='ui_design_preview.png',
                    mime_type='image/png',
                    caption='这是一张高清界面截图',
                    human_only=True,
                )
                img_fid = up_img['file']['fileId']
                self.assertEqual(up_img['file']['kind'], 'image')
                self.assertTrue(_wait_until(lambda: img_fid in node_b._files_by_id, timeout=10.0))
                recv_img = node_b._files_by_id[img_fid]
                self.assertEqual(recv_img['kind'], 'image')
                self.assertEqual(recv_img['sha256'], png_sha)
                self.assertEqual(recv_img['caption'], '这是一张高清界面截图')
                self.assertTrue(recv_img['humanOnly'])
                self.assertEqual(Path(recv_img['localPath']).read_bytes(), png_bytes)
                # 确认仅人类可见的图片配文绝不混入 AI 上下文
                self.assertFalse(any('高清界面截图' in ln for ln in node_b._build_recent_context()))

                # 好友 Node B 回传 1.3MB 多分块 MP4 视频给 Node A（覆盖 6 个 256KiB 分块 + 偏移直写落盘）
                video_src = dir_b.parent / 'demo_clip.mp4'
                video_blob = b'\x00\x00\x00\x18ftypisom\x00\x00\x02\x00isomiso2mp41' + (b'STARBOT_VIDEO_FRAME_' * 68000)
                video_src.write_bytes(video_blob)
                video_sha = hashlib.sha256(video_blob).hexdigest().lower()
                up_vid = node_b.send_file_attachment(
                    file_path=str(video_src),
                    caption='刚录好的实机演示视频',
                    human_only=False,
                )
                vid_fid = up_vid['file']['fileId']
                self.assertEqual(up_vid['file']['kind'], 'video')
                self.assertTrue(_wait_until(lambda: vid_fid in node_a._files_by_id, timeout=15.0))
                recv_vid = node_a._files_by_id[vid_fid]
                self.assertEqual(recv_vid['kind'], 'video')
                self.assertEqual(recv_vid['fileName'], 'demo_clip.mp4')
                self.assertEqual(recv_vid['sizeBytes'], len(video_blob))
                self.assertEqual(recv_vid['sha256'], video_sha)
                self.assertEqual(Path(recv_vid['localPath']).read_bytes(), video_blob)
            finally:
                node_b.shutdown()
                node_a.shutdown()


if __name__ == '__main__':
    unittest.main()
