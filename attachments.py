"""星穹小伴多模态附件存储与纯标准库文档解析模块。

支持图片（PNG/JPEG/WebP/GIF）、办公文档（DOCX/XLSX/PPTX/PDF）及常见文本代码文件，
零第三方重型依赖，保证桌面单文件体积轻巧且云接力端开箱即用。
"""

import base64
import codecs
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
    # Decode only the prefix needed for the model. A boundary may fall in a
    # multibyte character, so only finalize the decoder for a complete file.
    sample = data[:4 * (MAX_DOC_CHARS + 2) + 4]
    final = len(sample) == len(data)
    for enc in ('utf-8-sig', 'gb18030', 'utf-16'):
        try:
            return codecs.getincrementaldecoder(enc)().decode(sample, final=final)
        except UnicodeError:
            continue
    return sample.decode('utf-8', errors='replace')


def _join_preview(parts, separator=''):
    """Keep a single extra character so callers can report truncation."""
    out = io.StringIO()
    remaining = MAX_DOC_CHARS + 1
    for index, part in enumerate(parts):
        if index:
            out.write(separator[:remaining])
            remaining -= len(separator)
            if remaining <= 0:
                break
        out.write(part[:remaining])
        remaining -= len(part)
        if remaining <= 0:
            break
    return out.getvalue()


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
    lines = (_join_preview(node.text for node in para.iter(f'{ns}t') if node.text).strip()
             for para in root.iter(f'{ns}p'))
    return _join_preview(filter(None, lines), '\n')


def _sheet_cells(row, shared):
    for cell in row:
        if not (cell.tag.endswith('}c') or cell.tag == 'c'):
            continue
        ctype = cell.attrib.get('t', '')
        if ctype == 'inlineStr':
            yield _join_preview(t.text or '' for t in cell.iter()
                                if t.tag.endswith('}t') or t.tag == 't').strip()
            continue
        value = next((c.text for c in cell if c.tag.endswith('}v') or c.tag == 'v'), '') or ''
        if ctype == 's' and value.isdecimal():
            idx = int(value)
            if idx < len(shared):
                value = shared[idx]
        yield value.strip()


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
                    shared.append(txt.strip())
        sheets = sorted((n for n in names if re.fullmatch(r'xl/worksheets/sheet\d+\.xml', n)),
                        key=lambda n: int(re.search(r'\d+', n)[0]))
        out = io.StringIO()
        for idx, sheet in enumerate(sheets[:6], 1):
            root = ET.fromstring(_read_zip_member_limited(zf, sheet, budget))
            count = 0
            for row in root.iter():
                if not (row.tag.endswith('}row') or row.tag == 'row'):
                    continue
                # The same shared string can occur thousands of times on one row.
                line = _join_preview(_sheet_cells(row, shared), ' | ')
                if not line.replace(' | ', ''):
                    continue
                if count >= 180:
                    out.write('\n…（后续行已省略）')
                    break
                if count == 0:
                    if out.tell():
                        out.write('\n\n')
                    out.write(f'[工作表 {idx}]')
                out.write('\n' + line)
                count += 1
                if out.tell() > MAX_DOC_CHARS:
                    return out.getvalue()[:MAX_DOC_CHARS + 1]
        return out.getvalue()[:MAX_DOC_CHARS + 1]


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
            texts = _join_preview((node.text.strip() for node in root.iter()
                                   if (node.tag.endswith('}t') or node.tag == 't') and node.text and node.text.strip()), '\n')
            if texts:
                out.append(f'[第 {idx} 页]\n' + texts)
                if sum(map(len, out)) > MAX_DOC_CHARS:
                    break
        return _join_preview(out, '\n\n')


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
    out = io.StringIO()
    stream_re = re.compile(rb'stream\r?\n(.*?)\r?\nendstream', re.DOTALL)
    # Keep Tj/TJ in source order. Brackets inside a literal belong to the text,
    # and unrelated graphics arrays (e.g. dash patterns) end at their own ']'.
    token = re.compile(
        rb'\((?P<text>[^()\\]*(?:\\.[^()\\]*)*)\)(?P<tj>\s*Tj)?'
        rb'|(?P<open>\[)|\](?P<array_tj>\s*TJ)?', re.DOTALL)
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
        parts = None
        for op in token.finditer(payload):
            if op['open']:
                parts = io.StringIO()
                continue
            if op['tj']:
                text = _unescape_pdf_literal(op['text'])
            elif op.start('text') != -1:
                if parts is not None and parts.tell() <= MAX_DOC_CHARS:
                    parts.write(_unescape_pdf_literal(op['text'])[:MAX_DOC_CHARS + 1 - parts.tell()])
                continue
            else:
                text = parts.getvalue() if op['array_tj'] and parts is not None else ''
                parts = None
            text = re.sub(r'[\x00-\x08\x0b\x0c\x0e-\x1f]+', '', text).strip()
            if text:
                if out.tell():
                    out.write('\n')
                out.write(text[:MAX_DOC_CHARS + 1])
                if out.tell() > MAX_DOC_CHARS:
                    break
        if out.tell() > MAX_DOC_CHARS:
            break
    return out.getvalue()[:MAX_DOC_CHARS + 1]


def extract_document_text(name: str, data: bytes) -> tuple[str, str]:
    """提取文档可读文本，返回 (text, friendly_note)。"""
    ext = Path(name).suffix.lower()
    note = ''
    try:
        if ext == '.docx':
            text = _extract_docx(data)
            note = '' if text else '未从该 Word 文档中读取到文字内容。'
        elif ext == '.xlsx':
            text = _extract_xlsx(data)
            note = '' if text else '未从该 Excel 表格中读取到单元格内容。'
        elif ext == '.pptx':
            text = _extract_pptx(data)
            note = '' if text else '未从该 PPT 中读取到文字内容。'
        elif ext == '.pdf':
            text = _extract_pdf_text_stdlib(data)
            if len(text) < 20:
                note = 'PDF 可能包含扫描件或加密内容，可尝试发送截图。'
        else:
            text = _decode_text_bytes(data)
    except AttachmentError:
        raise
    except (zipfile.BadZipFile, ET.ParseError, OSError, ValueError, RuntimeError, LookupError, zlib.error):
        return '', f'暂时无法解析 {name} 的内部结构，请确认文件未加密或损坏。'
    if len(text) > MAX_DOC_CHARS:
        note = f'只提取了前 {MAX_DOC_CHARS} 个字符。'
    return text[:MAX_DOC_CHARS], note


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
        is_video = ext in VIDEO_MIME_MAP
        limit = MAX_VIDEO_BYTES if is_video else MAX_FILE_BYTES
        if len(raw) > limit:
            raise AttachmentError(f'单个{"视频" if is_video else "文件"}不能超过 {limit // 1_000_000} MB，请压缩或裁剪后再发送。')
        img_info = detect_image_meta(raw)
        if img_info is not None:
            detected_mime, width, height = img_info
            if len(raw) > MAX_FILE_BYTES or width <= 0 or height <= 0:
                raise AttachmentError('图片过大或尺寸无效，请压缩或重新导出图片。')
            file_ext = MIME_TO_EXT.get(detected_mime, '.png')
            if ext not in IMAGE_MIME_MAP:
                clean_name = sanitize_filename(f'{Path(clean_name).stem or "screenshot"}{file_ext}')
            kind = 'image'
            final_mime = detected_mime
            extracted_text = ''
            note = ''
        elif is_video:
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
        # A JSON original must never share its path with the metadata sidecar.
        blob_name = f'{att_id}.original.json' if file_ext == '.json' else f'{att_id}{file_ext}'
        blob_path = self.root / blob_name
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
        meta = self._meta_path(att_id)
        staged = self.root / f'{att_id}.meta.tmp'
        created = []
        try:
            # Publish the metadata last, so readers only see completed uploads.
            with blob_path.open('xb') as out:
                created.append(blob_path)
                out.write(raw)
            with staged.open('x', encoding='utf-8') as out:
                created.append(staged)
                json.dump(record, out, ensure_ascii=False)
            staged.replace(meta)
        except (OSError, UnicodeError) as exc:
            for path in created:
                try:
                    path.unlink(missing_ok=True)
                except OSError:
                    pass
            raise AttachmentError('附件保存失败，请检查剩余磁盘空间和文件权限。') from exc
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
        if not path.is_file() or path.is_symlink():
            return None
        try:
            record = json.loads(path.read_text(encoding='utf-8'))
        except (OSError, ValueError):
            return None
        if not isinstance(record, dict) or record.get('id') != att_id:
            return None
        blob = record.get('blob')
        if (not isinstance(blob, str) or not blob.startswith(att_id + '.') or
                Path(blob).name != blob or blob.lower() == path.name.lower()):
            return None
        if (record.get('kind') not in ('image', 'document', 'text', 'video') or
                not all(isinstance(record.get(key), str) for key in ('name', 'mime')) or
                not all(isinstance(record.get(key, ''), str) for key in ('text', 'text_preview', 'note'))):
            return None
        size = record.get('size')
        limit = MAX_VIDEO_BYTES if record['kind'] == 'video' else MAX_FILE_BYTES
        if type(size) is not int or not 0 < size <= limit:
            return None
        return record

    def _require_record(self, att_id: str) -> tuple[dict, Path]:
        record = self.get_record(att_id)
        if not record:
            raise AttachmentError('附件记录已失效，请重新添加。')
        blob = self.root / record['blob']
        try:
            if blob.is_symlink() or not blob.is_file() or blob.stat().st_size != record['size']:
                raise AttachmentError('附件原件缺失或不完整，请重新添加。')
            record['local_path'] = str(blob.resolve())
        except OSError as exc:
            raise AttachmentError('无法读取附件，请重新添加。') from exc
        return record, blob

    def delete_attachment(self, att_id: str) -> bool:
        """物理删除指定附件的上传原件与元数据文件（用于删除会话后回收无引用附件）。"""
        if not isinstance(att_id, str) or not ATT_ID_RE.fullmatch(att_id):
            return False
        removed = False
        # A damaged sidecar must not select another upload for deletion.
        rec = self.get_record(att_id)
        paths = ((self.root / rec['blob'], self._meta_path(att_id))
                 if rec else self.root.glob(f'{att_id}.*'))
        for path in paths:
            try:
                if path.is_file() or path.is_symlink():
                    path.unlink(missing_ok=True)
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
            rec, _ = self._require_record(att_id)
            seen.add(att_id)
            out.append(self.public_meta(rec))
        return out

    def load_raw(self, att_id: str) -> tuple[dict, bytes]:
        rec, blob = self._require_record(att_id)
        return self.public_meta(rec), self._read_original(rec, blob)

    @staticmethod
    def _read_original(rec, blob):
        try:
            with blob.open('rb') as f:
                raw = f.read(rec['size'] + 1)
        except OSError as exc:
            raise AttachmentError('无法读取附件，请重新添加。') from exc
        if len(raw) != rec['size']:
            raise AttachmentError('附件原件不完整，请重新添加。')
        return raw

    def build_model_inputs(self, metas: list[dict]) -> tuple[str, list[dict]]:
        """把本轮附件整理为：(文档文本注入段, 图片载荷列表)。"""
        if not metas:
            return '', []
        doc_blocks = []
        images = []
        for meta in metas[:MAX_ATTACHMENTS_PER_RUN]:
            rec, blob = self._require_record(meta.get('id') if isinstance(meta, dict) else None)
            if rec['kind'] == 'image':
                images.append({
                    'id': rec['id'],
                    'name': rec['name'],
                    'mime': rec['mime'],
                    'b64': base64.b64encode(self._read_original(rec, blob)).decode('ascii'),
                    'path': rec['local_path'],
                })
            else:
                text = (rec.get('text') or '').strip()
                note = (rec.get('note') or '').strip()
                header = f'【附带文件：{rec["name"]}（{rec.get("size_label") or format_size(rec["size"])}）】'
                if text:
                    if note and rec['kind'] != 'video':
                        header += f'（提示：{note}）'
                    doc_blocks.append(f'{header}\n{text}')
                elif note:
                    doc_blocks.append(f'{header}\n（提示：{note}）')
                else:
                    doc_blocks.append(f'{header}\n（该文件内容为空）')
        if images:
            names = '、'.join(img['name'] for img in images)
            doc_blocks.insert(0, f'【用户随消息附带了 {len(images)} 张图片：{names}，请结合图片画面内容直接回答】')
        return '\n\n'.join(doc_blocks), images
