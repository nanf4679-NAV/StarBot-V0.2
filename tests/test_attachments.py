"""多模态附件存储、文档解析与全模型识图适配测试。"""

import base64
import http.client
import io
import json
from pathlib import Path
import struct
import tempfile
import threading
import time
import unittest
import zipfile
import zlib

import app as web_app
from attachments import AttachmentError, AttachmentStore, detect_image_meta
import connectors
from engine import Store, Workbench, read_roles
import providers


def make_tiny_png(width=4, height=3):
    """用纯标准库构造合法 PNG 图片字节。"""
    def chunk(tag, payload):
        crc = zlib.crc32(tag + payload) & 0xFFFFFFFF
        return struct.pack('>I', len(payload)) + tag + payload + struct.pack('>I', crc)

    ihdr = struct.pack('>IIBBBBB', width, height, 8, 2, 0, 0, 0)
    raw_rows = b''.join(b'\x00' + b'\x40\x80\xff' * width for _ in range(height))
    idat = zlib.compress(raw_rows)
    return b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', ihdr) + chunk(b'IDAT', idat) + chunk(b'IEND', b'')


def make_sample_docx(paragraphs):
    buf = io.BytesIO()
    body = ''.join(f'<w:p><w:r><w:t>{p}</w:t></w:r></w:p>' for p in paragraphs)
    xml = ('<?xml version="1.0" encoding="UTF-8"?>'
           '<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">'
           f'<w:body>{body}</w:body></w:document>')
    with zipfile.ZipFile(buf, 'w') as zf:
        zf.writestr('word/document.xml', xml.encode('utf-8'))
    return buf.getvalue()


def make_sample_xlsx(rows):
    buf = io.BytesIO()
    shared = []
    sheet_rows = []
    for r_idx, row in enumerate(rows, 1):
        cells = []
        for c_idx, val in enumerate(row):
            col = chr(ord('A') + c_idx)
            shared.append(str(val))
            cells.append(f'<c r="{col}{r_idx}" t="s"><v>{len(shared) - 1}</v></c>')
        sheet_rows.append(f'<row r="{r_idx}">{"".join(cells)}</row>')
    ss_xml = '<sst xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">' + ''.join(
        f'<si><t>{s}</t></si>' for s in shared
    ) + '</sst>'
    sh_xml = ('<worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">'
              f'<sheetData>{"".join(sheet_rows)}</sheetData></worksheet>')
    with zipfile.ZipFile(buf, 'w') as zf:
        zf.writestr('xl/sharedStrings.xml', ss_xml.encode('utf-8'))
        zf.writestr('xl/worksheets/sheet1.xml', sh_xml.encode('utf-8'))
    return buf.getvalue()


def make_sample_pptx(slides):
    buf = io.BytesIO()
    with zipfile.ZipFile(buf, 'w') as zf:
        for idx, text in enumerate(slides, 1):
            xml = f'<p:sld xmlns:p="urn:p" xmlns:a="urn:a"><a:t>{text}</a:t></p:sld>'
            zf.writestr(f'ppt/slides/slide{idx}.xml', xml.encode('utf-8'))
    return buf.getvalue()


class AttachmentModuleTests(unittest.TestCase):
    def test_image_magic_and_reject_fake_png(self):
        png = make_tiny_png(12, 8)
        self.assertEqual(detect_image_meta(png), ('image/png', 12, 8))
        with tempfile.TemporaryDirectory() as tmp:
            store = AttachmentStore(Path(tmp))
            meta = store.save_upload('math.png', 'image/png', png)
            self.assertEqual(meta['kind'], 'image')
            self.assertEqual((meta['width'], meta['height']), (12, 8))
            with self.assertRaises(AttachmentError):
                store.save_upload('fake.png', 'image/png', b'not-actually-a-png-file')

    def test_office_and_gbk_text_extraction(self):
        with tempfile.TemporaryDirectory() as tmp:
            store = AttachmentStore(Path(tmp))
            docx_meta = store.save_upload('作业.docx', '', make_sample_docx(['第一题：3 + 5 = ?', '第二题：水的沸点']))
            self.assertEqual(docx_meta['kind'], 'document')
            self.assertIn('第一题', docx_meta['text_preview'])

            xlsx_meta = store.save_upload('成绩.xlsx', '', make_sample_xlsx([['姓名', '分数'], ['小明', '98']]))
            self.assertIn('小明 | 98', store.get_record(xlsx_meta['id'])['text'])

            pptx_meta = store.save_upload('演讲.pptx', '', make_sample_pptx(['欢迎来到星穹小伴', '第二页计划']))
            self.assertIn('欢迎来到星穹小伴', store.get_record(pptx_meta['id'])['text'])

            gbk_meta = store.save_upload('笔记.txt', 'text/plain', '中文GBK编码测试'.encode('gb18030'))
            self.assertIn('中文GBK编码测试', store.get_record(gbk_meta['id'])['text'])

    def test_multimodal_formatters_for_cloud_and_local(self):
        msgs = [
            {'role': 'system', 'content': '你是星穹小伴'},
            {'role': 'user', 'content': '看看这张图', '_images': [{'mime': 'image/png', 'b64': 'AAAA'}]},
        ]
        openai_msgs, has_img = connectors._format_api_messages(msgs, grok=False)
        self.assertTrue(has_img)
        self.assertEqual(openai_msgs[1]['content'][1]['type'], 'image_url')
        self.assertTrue(openai_msgs[1]['content'][1]['image_url']['url'].startswith('data:image/png;base64,'))

        grok_msgs, _ = connectors._format_api_messages(msgs, grok=True)
        self.assertEqual(grok_msgs[1]['content'][1]['type'], 'input_image')

        ollama_msgs, _ = providers._format_local_messages(msgs, ollama=True)
        self.assertEqual(ollama_msgs[1]['images'], ['AAAA'])

        lm_msgs, _ = providers._format_local_messages(msgs, ollama=False)
        self.assertEqual(lm_msgs[1]['content'][1]['type'], 'image_url')

    def test_http_upload_and_multimodal_run_end_to_end(self):
        root = Path(__file__).resolve().parent.parent
        roles = read_roles(root / 'roles.json')
        captured = []

        def fake_provider(role, phase, messages, local, runtime):
            captured.append((role.id, phase, messages))
            imgs = messages[-1].get('_images') or []
            return f'我看到了 {len(imgs)} 张图片，也读完了文档内容！'

        with tempfile.TemporaryDirectory() as tmp:
            server = web_app.create_server(roles, Path(tmp), port=0)
            server.workbench.provider = fake_provider
            thread = threading.Thread(target=server.serve_forever, daemon=True)
            thread.start()
            try:
                port = server.server_port
                headers = {'Content-Type': 'application/json', 'X-Workbench-Token': server.token}

                def req(method, path, body=None):
                    conn = http.client.HTTPConnection('127.0.0.1', port, timeout=10)
                    try:
                        conn.request(method, path, json.dumps(body).encode('utf-8') if body is not None else None, headers)
                        resp = conn.getresponse()
                        return resp.status, resp.read(), resp.getheader('Content-Type')
                    finally:
                        conn.close()

                # 1. 上传图片与 Word 文档
                png = make_tiny_png(16, 12)
                st, raw, _ = req('POST', '/api/attachments', {
                    'name': 'homework.png', 'mime': 'image/png',
                    'data_b64': base64.b64encode(png).decode('ascii'),
                })
                self.assertEqual(st, 201)
                img_meta = json.loads(raw)

                docx = make_sample_docx(['星穹小伴测试文档正文'])
                st, raw, _ = req('POST', '/api/attachments', {
                    'name': 'plan.docx', 'mime': '',
                    'data_b64': base64.b64encode(docx).decode('ascii'),
                })
                self.assertEqual(st, 201)
                doc_meta = json.loads(raw)

                # 2. 验证 GET /api/attachment 既支持 JSON 又支持 raw=1 二进制直出
                st, raw, ctype = req('GET', f'/api/attachment?id={img_meta["id"]}&raw=1')
                self.assertEqual(st, 200)
                self.assertEqual(ctype, 'image/png')
                self.assertEqual(raw, png)

                st, raw, _ = req('GET', f'/api/attachment?id={img_meta["id"]}')
                self.assertEqual(st, 200)
                self.assertEqual(base64.b64decode(json.loads(raw)['data_b64']), png)

                # 3. 留空文字直接发图片+文档，验证自动补全友好提示与模型接收
                st, raw, _ = req('POST', '/api/runs', {
                    'mode': 'chat',
                    'room': 'role:lead',
                    'role': 'lead',
                    'runtime': 'demo',
                    'local': True,
                    'prompt': '',
                    'attachments': [img_meta['id'], doc_meta['id']],
                })
                self.assertEqual(st, 202)
                run_id = json.loads(raw)['id']

                for _ in range(40):
                    st, raw, _ = req('GET', f'/api/run?id={run_id}')
                    run = json.loads(raw)
                    if run['status'] in ('done', 'failed'):
                        break
                    time.sleep(0.05)

                self.assertEqual(run['status'], 'done')
                self.assertEqual(run['prompt'], '帮我看看这些图片和文件')
                self.assertEqual(len(run['attachments']), 2)
                self.assertIn('我看到了 1 张图片', run['result'])
                self.assertTrue(captured)
                user_msg = captured[0][2][-1]
                self.assertIn('星穹小伴测试文档正文', user_msg['content'])
                self.assertEqual(len(user_msg['_images']), 1)
                self.assertEqual(user_msg['_images'][0]['mime'], 'image/png')
            finally:
                server.shutdown()
                server.server_close()


if __name__ == '__main__':
    unittest.main()
