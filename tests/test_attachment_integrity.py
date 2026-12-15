"""Round-trip and extraction limits for real, isolated upload storage."""
import io
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
import zipfile
import zlib

import attachments as files


class UploadTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.store = files.AttachmentStore(Path(tmp.name))

    def test_json_original_survives_reopen_and_delete(self):
        data = b'\xef\xbb\xbf{\r\n    "label": "StarBot", "spacing": [1, 2]\r\n}\r\n'
        for name in ('settings.json', 'settings.JSON'):
            with self.subTest(name=name):
                meta = self.store.save_upload(name, 'application/json', data)
                disk = files.AttachmentStore(self.store.root)
                key = meta['id']
                self.assertEqual(disk.load_raw(key)[1], data)
                self.assertEqual(Path(meta['local_path']).read_bytes(), data)
                self.assertIn('"label": "StarBot"', disk.build_model_inputs(disk.resolve_ids([key]))[0])
                self.assertTrue(disk.delete_attachment(key))
                self.assertEqual(list(disk.root.iterdir()), [])

    def test_old_json_metadata_must_not_be_returned_as_original(self):
        meta = self.store.save_upload('settings.json', '', b'{"old": true}')
        key = meta['id']
        blob = Path(meta['local_path'])
        record = self.store.get_record(key)
        record['blob'] = key + '.json'
        record['local_path'] = str(self.store._meta_path(key))
        if blob != self.store._meta_path(key):
            blob.unlink()
        self.store._meta_path(key).write_text(json.dumps(record), encoding='utf8')
        with self.assertRaisesRegex(files.AttachmentError, '重新添加'):
            self.store.load_raw(key)
        self.assertTrue(self.store._meta_path(key).exists())

    def test_write_failure_cleans_up_only_the_incomplete_upload(self):
        good = self.store.save_upload('notes.md', '', b'keep')
        before = set(self.store.root.iterdir())
        publish = Path.replace

        def disk_error(path, target):
            if target.suffix == '.json':
                raise OSError('disk full')
            return publish(path, target)

        with patch.object(Path, 'replace', disk_error):
            with self.assertRaises(files.AttachmentError):
                self.store.save_upload('summary.txt', '', b'upload')
        self.assertEqual(set(self.store.root.iterdir()), before)
        self.assertEqual(self.store.load_raw(good['id'])[1], b'keep')

    def test_missing_original_or_metadata_cannot_silently_drop_a_file(self):
        a = self.store.save_upload('a.txt', '', b'one')
        b = self.store.save_upload('b.txt', '', b'two')
        Path(b['local_path']).unlink()
        with self.assertRaises(files.AttachmentError):
            self.store.resolve_ids([a['id'], b['id']])
        self.store._meta_path(b['id']).unlink()
        with self.assertRaises(files.AttachmentError):
            self.store.build_model_inputs([a, b])

    def test_partial_and_invalid_metadata_report_attachment_errors(self):
        meta = self.store.save_upload('notes.md', '', b'initial')
        key = meta['id']
        Path(meta['local_path']).write_bytes(b'part')
        with self.assertRaises(files.AttachmentError):
            self.store.load_raw(key)
        for raw in ('[]', '"bad"', '{"id":"wrong"}'):
            with self.subTest(raw=raw):
                self.store._meta_path(key).write_text(raw, encoding='utf8')
                with self.assertRaises(files.AttachmentError):
                    self.store.resolve_ids([key])
                with self.assertRaises(files.AttachmentError):
                    self.store.load_raw(key)

    def test_mismatched_record_cannot_remove_another_upload(self):
        one = self.store.save_upload('one.txt', '', b'one')
        two = self.store.save_upload('two.txt', '', b'two')
        record = self.store.get_record(one['id'])
        record['blob'] = Path(two['local_path']).name
        self.store._meta_path(one['id']).write_text(json.dumps(record), encoding='utf8')
        self.store.delete_attachment(one['id'])
        self.assertEqual(self.store.load_raw(two['id'])[1], b'two')

    def test_mislabeled_document_uses_document_size_limit(self):
        with patch.object(files, 'MAX_FILE_BYTES', 10):
            with self.assertRaises(files.AttachmentError):
                self.store.save_upload('notes.md', 'video/mp4', b'everything else')
            self.assertEqual(self.store.save_upload('clip.mp4', '', b'video placeholder')['kind'], 'video')

    def test_truncated_image_with_only_container_magic_is_not_accepted(self):
        with self.assertRaises(files.AttachmentError):
            self.store.save_upload('truncated.webp', 'image/webp', b'RIFF0000WEBP')

    def test_incomplete_text_preview_does_not_truncate_uploaded_file(self):
        data = b'line\n' * 8000 + b'conclusion'
        meta = self.store.save_upload('notes.md', 'text/markdown', data)
        self.assertEqual(self.store.load_raw(meta['id'])[1], data)
        prompt, images = self.store.build_model_inputs([meta])
        self.assertFalse(images)
        self.assertIn(str(files.MAX_DOC_CHARS), prompt)
        self.assertNotIn('conclusion', prompt)


def workbook(sheets, value=''):
    buf = io.BytesIO()
    with zipfile.ZipFile(buf, 'w') as archive:
        if value:
            archive.writestr('xl/sharedStrings.xml', f'<sst><si><t>{value}</t></si></sst>')
        for n, content in sheets.items():
            archive.writestr(f'xl/worksheets/sheet{n}.xml', f'<worksheet>{content}</worksheet>')
    return buf.getvalue()


class ExtractionTests(unittest.TestCase):
    def test_sheet_order_does_not_drop_second_tab_from_first_six(self):
        data = workbook({n: f'<row><c><v>value-{n}!</v></c></row>' for n in (1,2,3,4,5,6,10)})
        text, _ = files.extract_document_text('book.xlsx', data)
        self.assertIn('value-6!', text)
        self.assertNotIn('value-10!', text)
        self.assertIn('[工作表 2]\nvalue-2!', text)

    def test_repeated_shared_strings_stop_at_preview_budget_even_in_one_row(self):
        cell = '<c t="s"><v>0</v></c>'
        data = workbook({1: '<row>' + cell * 200 + '</row>'}, 'a' * 6000)
        self.assertLessEqual(len(files._extract_xlsx(data)), files.MAX_DOC_CHARS + 1)
        text, note = files.extract_document_text('book.xlsx', data)
        self.assertTrue(text.startswith('[工作表 1]\na'))
        self.assertEqual(len(text), files.MAX_DOC_CHARS)
        self.assertIn(str(files.MAX_DOC_CHARS), note)

    def test_office_read_errors_become_a_helpful_note(self):
        data = workbook({1: '<row><c><v>original</v></c></row>'})
        with patch.object(zipfile.ZipFile, 'open', side_effect=RuntimeError('password needed')):
            text, note = files.extract_document_text('budget.xlsx', data)
        self.assertFalse(text)
        self.assertIn('加密', note)

    def test_document_limit_is_visible_without_corrupting_multibyte_text(self):
        value = '报告📚' * (files.MAX_DOC_CHARS // 2)
        for enc in ('utf-8-sig', 'utf-16', 'gb18030'):
            with self.subTest(enc=enc):
                text, note = files.extract_document_text('data.md', value.encode(enc))
                self.assertEqual(text, value[:files.MAX_DOC_CHARS])
                self.assertIn(str(files.MAX_DOC_CHARS), note)
        self.assertEqual(files.extract_document_text('short.txt', b'hello'), ('hello', ''))

    def test_pdf_text_operators_remain_in_document_order(self):
        pdf = b'%PDF-1.5\nstream\nBT (first) Tj [(second) 80 (-part)] TJ (third) Tj ET\nendstream\n%%EOF'
        text, _ = files.extract_document_text('notes.pdf', pdf)
        self.assertEqual(text, 'first\nsecond-part\nthird')

    def test_pdf_graphics_and_brackets_do_not_merge_unrelated_text_runs(self):
        body = br'[3 3] 0 d BT (first) Tj [(\(second\) ) -50 ([part])] TJ (third) Tj ET'
        pdf = b'%PDF-1.5\nstream\n' + zlib.compress(body) + b'\nendstream\n%%EOF'
        self.assertEqual(files.extract_document_text('notes.pdf', pdf)[0], 'first\n(second) [part]\nthird')


if __name__ == '__main__':
    unittest.main()
