"""Regression tests for the real, versioned Markdown AI package."""
import importlib.util
import json
import re
import shutil
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[2]
SCRIPT = ROOT / 'build/create-ai-markdown.py'
VERSION = '1.5.1.123'
spec = importlib.util.spec_from_file_location('create_ai_markdown', SCRIPT)
generator = importlib.util.module_from_spec(spec)
sys.modules[spec.name] = generator
spec.loader.exec_module(generator)


def split_fences(text):
    """Yield outside lines and complete fenced blocks (honour delimiter length)."""
    outside, blocks, marker, content, lang = [], [], '', [], ''
    for line in text.splitlines():
        match = generator.FENCE.match(line)
        if marker:
            if match and match[1][0] == marker[0] and len(match[1]) >= len(marker) and not match[2].strip():
                blocks.append((lang, '\n'.join(content)))
                marker, content = '', []
            else:
                content.append(line)
        elif match:
            marker, lang = match[1], match[2].strip()
        else:
            outside.append(line)
    if marker:
        raise AssertionError('Offener Codezaun: ' + marker)
    return '\n'.join(outside), blocks


class AiMarkdownTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.temp = tempfile.TemporaryDirectory()
        cls.base = Path(cls.temp.name)
        cls.layout = cls.base / 'layout'
        shutil.copytree(ROOT / 'docs', cls.layout / 'docs')
        cls.output = cls.base / 'output'
        result = cls.run_generator(cls.layout, cls.output)
        if result.returncode:
            raise AssertionError(result.stderr)

    @classmethod
    def tearDownClass(cls):
        cls.temp.cleanup()

    @staticmethod
    def run_generator(layout, output, version=VERSION, check=False):
        return subprocess.run([sys.executable, str(SCRIPT), '--layout', str(layout), '--output', str(output),
                               '--version', version], capture_output=True, text=True, encoding='utf-8',
                              errors='replace', check=check)

    def test_complete_real_catalog_and_version(self):
        names = {p.name for p in self.output.glob('*.md')}
        start = f'Testumgebung_{VERSION}_KI-00_Start.md'
        self.assertEqual(names, {start, *(m.file_name(VERSION) for m in generator.MODULES)})
        for file in self.output.iterdir():
            data = file.read_bytes()
            self.assertFalse(data.startswith(b'\xef\xbb\xbf'))
            self.assertNotIn(b'\r', data)
            self.assertIn(f'Paketversion: **{VERSION}**', data.decode())
        content = (self.output / start).read_text(encoding='utf-8')
        catalog = json.loads((self.layout / generator.CATALOG).read_text(encoding='utf-8-sig'))
        section = content.split('## 2 Bausteinkatalog', 1)[1].split('## 3 Konvertierungsbeispiel', 1)[0]
        self.assertEqual(len(re.findall(r'^#### `', section, re.M)), len(catalog['blocks']))
        self.assertEqual(len(re.findall(r'^- `[^`]+` \(kind `', section, re.M)),
                         sum(len(b['parameters']) for b in catalog['blocks']))
        for block in catalog['blocks']:
            self.assertIn(f'#### `{block["type"]}` –', section)
        self.assertIn('bevor du eine Projektdatei ausgibst', content)

    def test_json_fences_references_and_exclusions(self):
        count = 0
        for file in self.output.iterdir():
            content = file.read_text(encoding='utf-8')
            outside, blocks = split_fences(content)
            for lang, block in blocks:
                if lang == 'json':
                    json.loads(block)
                    count += 1
            self.assertNotRegex(outside, r'!\[[^\]]*\]\(')
            for match in generator.LINK.finditer(outside):
                self.assertRegex(match[3], r'^[a-z][a-z0-9+.-]*:|^//')
            self.assertNotIn('Permission is hereby granted, free of charge', content)
            self.assertNotRegex(outside, r'^## .+`docs/licensing/',)
            self.assertNotRegex(outside, r'^## .+`docs/handbuch/bilder/README\.md`')
        self.assertGreater(count, 0)

    def test_two_runs_are_byte_identical(self):
        second = self.base / 'second'
        self.run_generator(self.layout, second, check=True)
        self.assertEqual({p.name: p.read_bytes() for p in self.output.iterdir()},
                         {p.name: p.read_bytes() for p in second.iterdir()})
        # Creating two packages in one process must not accumulate module block lists.
        first = generator.Package(self.layout, VERSION)
        again = generator.Package(self.layout, VERSION)
        self.assertEqual(first.start_file(), again.start_file())

    def assert_rejected(self, edit, message):
        with tempfile.TemporaryDirectory() as temp:
            layout = Path(temp) / 'layout'
            output = Path(temp) / 'output'
            shutil.copytree(self.layout / 'docs', layout / 'docs')
            edit(layout)
            result = self.run_generator(layout, output)
            self.assertNotEqual(result.returncode, 0)
            self.assertIn(message, result.stderr)
            self.assertFalse(output.exists())

    def test_unassigned_file(self):
        for directory in ('docs/beispiele', 'docs/handbuch', 'docs/ki'):
            with self.subTest(directory=directory):
                name = f'{directory}/nicht-zugeordnet.md'
                self.assert_rejected(lambda layout: (layout / name).write_text('# Neu', encoding='utf-8'), name)

    def test_missing_and_invalid_json(self):
        self.assert_rejected(lambda layout: (layout / generator.EXAMPLE).unlink(), generator.EXAMPLE)
        name = 'docs/beispiele/daq-demo.tproj.json'
        self.assert_rejected(lambda layout: (layout / name).write_text('{', encoding='utf-8'), name)
        self.assert_rejected(lambda layout: (layout / name).write_text('{"value": NaN}', encoding='utf-8'), name)

    def test_unknown_category_and_stale_block_mapping(self):
        def unknown(layout):
            catalog = layout / generator.CATALOG
            data = json.loads(catalog.read_text(encoding='utf-8-sig'))
            data['blocks'][0]['category'] = 'Testkategorie'
            catalog.write_text(json.dumps(data), encoding='utf-8')
        self.assert_rejected(unknown, 'Testkategorie')
        with patch.dict(generator.BLOCK_MODULE, {'unknown.example': '05'}):
            with self.assertRaisesRegex(SystemExit, 'unknown.example'):
                generator.Package(self.layout, VERSION)

    def test_duplicate_assignment(self):
        first = generator.MODULES[0]
        duplicate = generator.Module('11', 'Doppelt', 'Doppelt', 'Test', [first.files[0]])
        with patch.object(generator, 'MODULES', [*generator.MODULES, duplicate]):
            with self.assertRaisesRegex(SystemExit, 'KI-01 und KI-11'):
                generator.Package(self.layout, VERSION)

    def test_fence_length_and_link_rewriting(self):
        package = generator.Package(self.layout, VERSION)
        example = ('# Titel\n## Untertitel\n[Anleitung](ki-testprogramme.md#download)\n'
                   '[Geraete](geraete.md)\n[Bild](handbuch/bilder/abc.png)\n[Anker](#hier)\n'
                   '![Extern](https://example.test/image.png)\n[Extern](https://example.test/page)\n'
                   '````text\n```\n[unveraendert](test.json)\n````\n')
        content = package.rewrite_markdown(example, 'docs/kommandozeile.md', '07')
        outside, blocks = split_fences(content)
        self.assertIn('### Untertitel', outside)
        self.assertIn('KI-00 Start, Abschnitt 1', outside)
        self.assertIn('Modul KI-04', outside)
        self.assertIn('[Bild „Extern“ – nicht enthalten]', outside)
        self.assertIn('[Extern](https://example.test/page)', outside)
        self.assertIn('[unveraendert](test.json)', blocks[0][1])
        self.assertEqual(generator.fence_for('``` in content', 'text'), ('````text', '````'))

    def test_invalid_version(self):
        output = self.base / 'invalid'
        self.assertNotEqual(self.run_generator(self.layout, output, '1.2.3').returncode, 0)
        self.assertFalse(output.exists())


if __name__ == '__main__':
    unittest.main()
