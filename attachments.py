"""星穹小伴多模态附件存储与纯标准库文档解析模块。

支持图片（PNG/JPEG/WebP/GIF）、办公文档（DOCX/XLSX/PPTX/PDF）及常见文本代码文件，
零第三方重型依赖，保证桌面单文件体积轻巧且云接力端开箱即用。
"""

import base64
import io
import json
from pathlib import Path
import re
import struct
from uuid import uuid4
import xml.etree.ElementTree as ET
import zipfile
import zlib


MAX_FILE_BYTES = 7_500_000
MAX_VIDEO_BYTES = 45_000_000
MAX_ATTACHMENTS_PER_RUN = 4
MAX_DOC_CHARS = 12_000
MAX_ZIP_MEMBER_BYTES = 8_000_000
MAX_ZIP_TOTAL_BYTES = 16_000_000
ATT_ID_RE = re.compile(r'^att_[0-9a-f]{24}$')

IMAGE_MIME_MAP = {
    '.png': 'image/png',
    '.jpg': 'image/jpeg',
    '.jpeg': 'image/jpeg',
    '.webp': 'image/webp',
    '.gif': 'image/gif',
}
MIME_TO_EXT = {
    'image/png': '.png',
    'image/jpeg': '.jpg',
    'image/jpg': '.jpg',
    'image/webp': '.webp',
    'image/gif': '.gif',
}
VIDEO_MIME_MAP = {
    '.mp4': 'video/mp4',
    '.webm': 'video/webm',
    '.mov': 'video/quicktime',
    '.mkv': 'video/x-matroska',
    '.avi': 'video/x-msvideo',
    '.wmv': 'video/x-ms-wmv',
    '.m4v': 'video/x-m4v',
}

OFFICE_SUFFIXES = {'.docx', '.xlsx', '.pptx', '.pdf'}
TEXT_SUFFIXES = {
    '.txt', '.md', '.markdown', '.json', '.jsonl', '.csv', '.tsv', '.log',
    '.py', '.js', '.mjs', '.cjs', '.ts', '.tsx', '.jsx', '.cs', '.java',
    '.kt', '.swift', '.dart', '.c', '.h', '.cpp', '.hpp', '.cc', '.go',
    '.rs', '.rb', '.php', '.lua', '.r', '.sql', '.sh', '.bash', '.zsh',
    '.ps1', '.bat', '.cmd', '.html', '.htm', '.css', '.scss', '.less',
    '.xml', '.svg', '.yaml', '.yml', '.toml', '.ini', '.cfg', '.conf',
    '.properties', '.env', '.vue', '.svelte', '.tex', '.gradle',
}


class AttachmentError(ValueError):
    """附件格式、大小或读取异常。"""


def sanitize_filename(name: str, fallback_ext: str = '') -> str:
    raw = Path(str(name or '')).name.strip()
    raw = re.sub(r'[<>:"/\\|?*\x00-\x1f]+', '_', raw).strip(' .')
    if not raw:
        raw = f'file{fallback_ext}'
    if len(raw) > 96:
        stem, ext = Path(raw).stem[:80], Path(raw).suffix[:16]
        raw = f'{stem}{ext}'
    return raw


def detect_image_meta(data: bytes) -> tuple[str, int, int] | None:
    """用纯标准库识别图片魔数与宽高，防止伪造后缀。"""
    if len(data) < 12:
        return None
    # PNG
    if data[:8] == b'\x89PNG\r\n\x1a\n' and len(data) >= 24:
        w, h = struct.unpack('>II', data[16:24])
        return ('image/png', int(w), int(h))
    # GIF
    if data[:6] in (b'GIF87a', b'GIF89a') and len(data) >= 10:
        w, h = struct.unpack('<HH', data[6:10])
        return ('image/gif', int(w), int(h))
    # WebP
    if data[:4] == b'RIFF' and data[8:12] == b'WEBP':
        w, h = 0, 0
        if len(data) >= 30 and data[12:16] == b'VP8X':
            w = 1 + int.from_bytes(data[24:27], 'little')
            h = 1 + int.from_bytes(data[27:30], 'little')
        elif len(data) >= 30 and data[12:16] == b'VP8 ' and data[23:26] == b'\x9d\x01\x2a':
            w = struct.unpack('<H', data[26:28])[0] & 0x3FFF
            h = struct.unpack('<H', data[28:30])[0] & 0x3FFF
        elif len(data) >= 25 and data[12:16] == b'VP8L' and data[20] == 0x2F:
            bits = struct.unpack('<I', data[21:25])[0]
            w = (bits & 0x3FFF) + 1
            h = ((bits >> 14) & 0x3FFF) + 1
        return ('image/webp', int(w), int(h))
    # JPEG
    if data[:2] == b'\xff\xd8':
        pos = 2
        n = len(data)
        w, h = 0, 0
        while pos + 4 < n:
            if data[pos] != 0xFF:
                pos += 1
                continue
            while pos < n and data[pos] == 0xFF:
                pos += 1
            if pos >= n:
                break
            marker = data[pos]
            pos += 1
            if marker in (0xD8, 0xD9, 0x01) or 0xD0 <= marker <= 0xD7:
                continue
            if pos + 2 > n:
                break
            seg_len = struct.unpack('>H', data[pos:pos + 2])[0]
            if seg_len < 2 or pos + seg_len > n:
                break
            if marker in (0xC0, 0xC1, 0xC2, 0xC3, 0xC5, 0xC6, 0xC7, 0xC9, 0xCA, 0xCB, 0xCD, 0xCE, 0xCF):
                if pos + 7 <= n:
                    h, w = struct.unpack('>HH', data[pos + 3:pos + 7])
                break
            pos += seg_len
        return ('image/jpeg', int(w), int(h))
    return None


def _decode_text_bytes(data: bytes) -> str:
    for enc in ('utf-8-sig', 'utf-8', 'gb18030', 'utf-16'):
        try:
            return data.decode(enc)
        except UnicodeDecodeError:
            continue
    return data.decode('utf-8', errors='replace')


def _read_zip_member_limited(zf: zipfile.ZipFile, name: str, budget: list[int], max_member: int = MAX_ZIP_MEMBER_BYTES) -> bytes:
    """流式限额读取 Office ZIP 条目，防止高压缩比 Zip Bomb 耗尽内存。"""
    info = zf.getinfo(name)
    if info.file_size > max_member or info.file_size > budget[0]:
        raise AttachmentError('文档压缩率异常或解压后体积过大，已出于安全原因拦截解析。')
    out = bytearray()
    with zf.open(info, 'r') as stream:
        while True:
            chunk = stream.read(65536)
            if not chunk:
                break
            out.extend(chunk)
            budget[0] -= len(chunk)
            if len(out) > max_member or budget[0] < 0:
                raise AttachmentError('文档压缩率异常或解压后体积过大，已出于安全原因拦截解析。')
    return bytes(out)


def _extract_docx(data: bytes) -> str:
    budget = [MAX_ZIP_TOTAL_BYTES]
    with zipfile.ZipFile(io.BytesIO(data)) as zf:
        if 'word/document.xml' not in zf.namelist():
            return ''
        root = ET.fromstring(_read_zip_member_limited(zf, 'word/document.xml', budget))
    ns = '{http://schemas.openxmlformats.org/wordprocessingml/2006/main}'
    lines = []
    for para in root.iter(f'{ns}p'):
        parts = [node.text for node in para.iter(f'{ns}t') if node.text]
        text = ''.join(parts).strip()
        if text:
            lines.append(text)
    return '\n'.join(lines)


def _extract_xlsx(data: bytes) -> str:
    budget = [MAX_ZIP_TOTAL_BYTES]
    with zipfile.ZipFile(io.BytesIO(data)) as zf:
        names = zf.namelist()
        shared = []
        if 'xl/sharedStrings.xml' in names:
            sroot = ET.fromstring(_read_zip_member_limited(zf, 'xl/sharedStrings.xml', budget))
            for si in sroot.iter():
                if si.tag.endswith('}si') or si.tag == 'si':
                    txt = ''.join(t.text or '' for t in si.iter() if t.tag.endswith('}t') or t.tag == 't')
                    shared.append(txt)
        sheets = sorted(n for n in names if re.fullmatch(r'xl/worksheets/sheet\d+\.xml', n))
        out = []
        for idx, sheet in enumerate(sheets[:6], 1):
            root = ET.fromstring(_read_zip_member_limited(zf, sheet, budget))
            rows_out = []
            for row in root.iter():
                if not (row.tag.endswith('}row') or row.tag == 'row'):
                    continue
                vals = []
                for cell in row:
                    if not (cell.tag.endswith('}c') or cell.tag == 'c'):
                        continue
                    ctype = cell.attrib.get('t', '')
                    val = ''
                    if ctype == 'inlineStr':
                        val = ''.join(t.text or '' for t in cell.iter() if t.tag.endswith('}t') or t.tag == 't')
                    else:
                        vnode = next((c for c in cell if c.tag.endswith('}v') or c.tag == 'v'), None)
                        if vnode is not None and vnode.text is not None:
                            if ctype == 's' and vnode.text.isdigit():
                                s_idx = int(vnode.text)
                                val = shared[s_idx] if 0 <= s_idx < len(shared) else vnode.text
                            else:
                                val = vnode.text
                    vals.append(val.strip())
                if any(vals):
                    rows_out.append(' | '.join(vals))
                if len(rows_out) >= 180:
                    rows_out.append('…（后续行已省略）')
                    break
            if rows_out:
                out.append(f'[工作表 {idx}]\n' + '\n'.join(rows_out))
        return '\n\n'.join(out)


def _extract_pptx(data: bytes) -> str:
    budget = [MAX_ZIP_TOTAL_BYTES]
    with zipfile.ZipFile(io.BytesIO(data)) as zf:
        slides = sorted(
            (n for n in zf.namelist() if re.fullmatch(r'ppt/slides/slide\d+\.xml', n)),
            key=lambda s: int(re.search(r'(\d+)', s).group(1)),
        )
        out = []
        for idx, slide in enumerate(slides[:40], 1):
            root = ET.fromstring(_read_zip_member_limited(zf, slide, budget))
            texts = [node.text.strip() for node in root.iter() if (node.tag.endswith('}t') or node.tag == 't') and node.text and node.text.strip()]
            if texts:
                out.append(f'[第 {idx} 页]\n' + '\n'.join(texts))
        return '\n\n'.join(out)


def _unescape_pdf_literal(raw: bytes) -> str:
    out = bytearray()
    i = 0
    n = len(raw)
    while i < n:
        ch = raw[i]
        if ch == 0x5C and i + 1 < n:  # backslash
            nxt = raw[i + 1]
            mapping = {ord('n'): 10, ord('r'): 13, ord('t'): 9, ord('b'): 8, ord('f'): 12,
                       ord('('): ord('('), ord(')'): ord(')'), ord('\\'): ord('\\')}
            if nxt in mapping:
                out.append(mapping[nxt])
                i += 2
                continue
            if 48 <= nxt <= 55:  # octal
                oct_digits = raw[i + 1:i + 4]
                m = re.match(rb'[0-7]{1,3}', oct_digits)
                if m:
                    out.append(int(m.group(0), 8) & 0xFF)
                    i += 1 + len(m.group(0))
                    continue
            i += 2
            continue
        out.append(ch)
        i += 1
    if out.startswith(b'\xfe\xff'):
        return out[2:].decode('utf-16-be', errors='ignore')
    return out.decode('utf-8', errors='ignore')


def _extract_pdf_text_stdlib(data: bytes) -> str:
    """纯标准库轻量提取 PDF 文本流（支持常见未加密 FlateDecode 与明文文本）。"""
    chunks = []
    stream_re = re.compile(rb'stream\r?\n(.*?)\r?\nendstream', re.DOTALL)
    for match in stream_re.finditer(data):
        raw_stream = match.group(1)
        payload = raw_stream
        if len(raw_stream) <= 2_500_000:
            try:
                decomp = zlib.decompressobj()
                payload = decomp.decompress(raw_stream, MAX_ZIP_MEMBER_BYTES)
            except zlib.error:
                payload = raw_stream
        if b'Tj' not in payload and b'TJ' not in payload:
            continue
        for lit in re.findall(rb'\(([^()\\]*(?:\\.[^()\\]*)*)\)\s*Tj', payload):
            s = _unescape_pdf_literal(lit).strip()
            if s:
                chunks.append(s)
        for arr in re.findall(rb'\[(.*?)\]\s*TJ', payload, re.DOTALL):
            parts = [_unescape_pdf_literal(p) for p in re.findall(rb'\(([^()\\]*(?:\\.[^()\\]*)*)\)', arr)]
            joined = ''.join(parts).strip()
            if joined:
                chunks.append(joined)
        if sum(len(c) for c in chunks) >= MAX_DOC_CHARS:
            break
    text = '\n'.join(chunks)
    # 过滤掉纯乱码控制字符
    text = re.sub(r'[\x00-\x08\x0b\x0c\x0e-\x1f]+', '', text).strip()
    return text


def extract_document_text(name: str, data: bytes) -> tuple[str, str]:
    """提取文档可读文本，返回 (text, friendly_note)。"""
    ext = Path(name).suffix.lower()
    try:
        if ext == '.docx':
            text = _extract_docx(data)
            return text[:MAX_DOC_CHARS], '' if text else '未从该 Word 文档中读取到文字内容。'
        if ext == '.xlsx':
            text = _extract_xlsx(data)
            return text[:MAX_DOC_CHARS], '' if text else '未从该 Excel 表格中读取到单元格内容。'
        if ext == '.pptx':
            text = _extract_pptx(data)
            return text[:MAX_DOC_CHARS], '' if text else '未从该 PPT 中读取到文字内容。'
        if ext == '.pdf':
            text = _extract_pdf_text_stdlib(data)
            if len(text) < 20:
                return text[:MAX_DOC_CHARS], '这份 PDF 可能是扫描图片或加密排版，建议直接截图按 Ctrl+V 贴给小伴，看得更清楚！'
            return text[:MAX_DOC_CHARS], ''
    except AttachmentError:
        raise
    except (zipfile.BadZipFile, ET.ParseError, OSError, ValueError):
        return '', f'暂时无法解析 {name} 的内部结构，请确认文件未加密或损坏。'
    text = _decode_text_bytes(data)
    return text[:MAX_DOC_CHARS], ''


def format_size(num: int) -> str:
    if num < 1024:
        return f'{num} B'
    if num < 1024 * 1024:
        return f'{num / 1024:.1f} KB'
    return f'{num / (1024 * 1024):.1f} MB'


class AttachmentStore:
    """管理本地上传的聊天图片与文件，与 SQLite 运行记录解耦。"""

    def __init__(self, root: Path):
        self.root = Path(root)
        self.root.mkdir(parents=True, exist_ok=True)

    def _meta_path(self, att_id: str) -> Path:
        return self.root / f'{att_id}.json'

    def save_upload(self, name: str, mime: str, raw: bytes) -> dict:
        if not isinstance(raw, (bytes, bytearray)) or not raw:
            raise AttachmentError('上传的文件为空。')
        raw = bytes(raw)
        clean_name = sanitize_filename(name)
        ext = Path(clean_name).suffix.lower()
        is_video = ext in VIDEO_MIME_MAP or str(mime or '').lower().startswith('video/')
        limit = MAX_VIDEO_BYTES if is_video else MAX_FILE_BYTES
        if len(raw) > limit:
            raise AttachmentError(f'单个{"视频" if is_video else "文件"}不能超过 {limit // 1_000_000} MB，请压缩或裁剪后再发送。')
        img_info = detect_image_meta(raw)
        if img_info is not None:
            detected_mime, width, height = img_info
            file_ext = MIME_TO_EXT.get(detected_mime, '.png')
            if ext not in IMAGE_MIME_MAP:
                clean_name = sanitize_filename(f'{Path(clean_name).stem or "screenshot"}{file_ext}')
            kind = 'image'
            final_mime = detected_mime
            extracted_text = ''
            note = ''
        elif is_video and ext in VIDEO_MIME_MAP:
            width, height = 0, 0
            kind = 'video'
            final_mime = VIDEO_MIME_MAP[ext]
            file_ext = ext
            extracted_text = f'用户附带了一段本地视频文件：{clean_name}（大小 {format_size(len(raw))}）。'
            note = '视频附件（支持在星穹小伴内直接缩放播放与拖动进度条）'
        else:
            width, height = 0, 0
            if ext in IMAGE_MIME_MAP or str(mime or '').lower().startswith('image/'):
                raise AttachmentError('图片数据格式不受支持或已损坏，请发送 PNG、JPG、WebP 或 GIF 图片。')
            if ext not in OFFICE_SUFFIXES and ext not in TEXT_SUFFIXES:
                # 若无已知后缀，仅当内容无 NUL 字节且像纯文本时放行
                if b'\x00' in raw[:4096]:
                    raise AttachmentError(f'暂不支持直接读取 {ext or "该二进制"} 文件；支持图片、视频（MP4/MOV/WebM 等）、Word、Excel、PPT、PDF 和常见文本/代码文件。')
            kind = 'document' if ext in OFFICE_SUFFIXES else 'text'
            final_mime = str(mime or '').strip() or 'application/octet-stream'
            file_ext = ext or '.txt'
            extracted_text, note = extract_document_text(clean_name, raw)

        att_id = 'att_' + uuid4().hex[:24]
        blob_name = f'{att_id}{file_ext}'
        blob_path = self.root / blob_name
        blob_path.write_bytes(raw)
        record = {
            'id': att_id,
            'name': clean_name,
            'kind': kind,
            'mime': final_mime,
            'size': len(raw),
            'size_label': format_size(len(raw)),
            'width': width,
            'height': height,
            'blob': blob_name,
            'local_path': str(blob_path.resolve()),
            'text': extracted_text,
            'text_preview': extracted_text[:180].replace('\r', ' ').replace('\n', ' ').strip(),
            'note': note,
        }
        self._meta_path(att_id).write_text(json.dumps(record, ensure_ascii=False), encoding='utf-8')
        return self.public_meta(record)

    @staticmethod
    def public_meta(record: dict) -> dict:
        return {
            'id': record['id'],
            'name': record['name'],
            'kind': record['kind'],
            'mime': record['mime'],
            'size': record['size'],
            'size_label': record.get('size_label') or format_size(int(record.get('size') or 0)),
            'width': record.get('width', 0),
            'height': record.get('height', 0),
            'local_path': record.get('local_path', ''),
            'text_preview': record.get('text_preview', ''),
            'note': record.get('note', ''),
        }

    def get_record(self, att_id: str) -> dict | None:
        if not isinstance(att_id, str) or not ATT_ID_RE.fullmatch(att_id):
            return None
        path = self._meta_path(att_id)
        if not path.is_file():
            return None
        try:
            return json.loads(path.read_text(encoding='utf-8'))
        except (OSError, ValueError):
            return None

    def delete_attachment(self, att_id: str) -> bool:
        """物理删除指定附件的上传原件与元数据文件（用于删除会话后回收无引用附件）。"""
        if not isinstance(att_id, str) or not ATT_ID_RE.fullmatch(att_id):
            return False
        removed = False
        meta_path = self._meta_path(att_id)
        rec = self.get_record(att_id)
        blob_name = str((rec or {}).get('blob') or '').strip()
        if blob_name:
            blob_path = (self.root / blob_name).resolve()
            if blob_path.is_relative_to(self.root.resolve()) and blob_path.is_file():
                try:
                    blob_path.unlink(missing_ok=True)
                    removed = True
                except OSError:
                    pass
        else:
            for cand in self.root.glob(f'{att_id}.*'):
                if cand != meta_path and cand.is_file():
                    try:
                        cand.unlink(missing_ok=True)
                        removed = True
                    except OSError:
                        pass
        if meta_path.is_file():
            try:
                meta_path.unlink(missing_ok=True)
                removed = True
            except OSError:
                pass
        return removed

    def resolve_ids(self, ids) -> list[dict]:
        if not ids:
            return []
        if not isinstance(ids, list):
            raise AttachmentError('附件列表格式无效。')
        if len(ids) > MAX_ATTACHMENTS_PER_RUN:
            raise AttachmentError(f'每次最多附带 {MAX_ATTACHMENTS_PER_RUN} 张图片或文件。')
        out = []
        seen = set()
        for item in ids:
            att_id = item.get('id') if isinstance(item, dict) else item
            if not isinstance(att_id, str) or not ATT_ID_RE.fullmatch(att_id):
                raise AttachmentError('附件编号无效。')
            if att_id in seen:
                continue
            rec = self.get_record(att_id)
            if not rec:
                raise AttachmentError('部分附件已失效或不存在，请重新添加。')
            seen.add(att_id)
            out.append(self.public_meta(rec))
        return out

    def load_raw(self, att_id: str) -> tuple[dict, bytes]:
        rec = self.get_record(att_id)
        if not rec:
            raise AttachmentError('找不到该附件。')
        blob = self.root / rec['blob']
        if not blob.is_file():
            raise AttachmentError('附件文件已被移除。')
        return self.public_meta(rec), blob.read_bytes()

    def build_model_inputs(self, metas: list[dict]) -> tuple[str, list[dict]]:
        """把本轮附件整理为：(文档文本注入段, 图片载荷列表)。"""
        if not metas:
            return '', []
        doc_blocks = []
        images = []
        for meta in metas[:MAX_ATTACHMENTS_PER_RUN]:
            rec = self.get_record(meta.get('id', ''))
            if not rec:
                continue
            if rec['kind'] == 'image':
                blob = self.root / rec['blob']
                if blob.is_file():
                    raw = blob.read_bytes()
                    images.append({
                        'id': rec['id'],
                        'name': rec['name'],
                        'mime': rec['mime'],
                        'b64': base64.b64encode(raw).decode('ascii'),
                        'path': str(blob.resolve()),
                    })
            else:
                text = (rec.get('text') or '').strip()
                note = (rec.get('note') or '').strip()
                header = f'【附带文件：{rec["name"]}（{rec.get("size_label") or format_size(rec["size"])}）】'
                if text:
                    doc_blocks.append(f'{header}\n{text}')
                elif note:
                    doc_blocks.append(f'{header}\n（提示：{note}）')
                else:
                    doc_blocks.append(f'{header}\n（该文件内容为空）')
        if images:
            names = '、'.join(img['name'] for img in images)
            doc_blocks.insert(0, f'【用户随消息附带了 {len(images)} 张图片：{names}，请结合图片画面内容直接回答】')
        return '\n\n'.join(doc_blocks), images
