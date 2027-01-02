"""Offline staging checks. All files on disk are empty test fixtures."""
import contextlib
import hashlib
import importlib.util
import io
import os
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch


spec = importlib.util.spec_from_file_location('make_release', Path(__file__).resolve().parents[1]/'make_release.py')
release = importlib.util.module_from_spec(spec)
spec.loader.exec_module(release)
SAMPLE = b'fixture only'
DIGEST = hashlib.sha256(SAMPLE).hexdigest()


class ReleaseTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.base = Path(tmp.name).resolve()
        self.root = self.base/'source'
        self.target = self.base/'AgentBridge-release'
        self.dll = self.root/'Source/bin/AgentBridge.dll'
        self.args = ['--assembly', str(self.dll), '--sha256', DIGEST]
        root = patch.object(release, 'ROOT', self.root)
        root.start()
        self.addCleanup(root.stop)
        for name in (*release.FILES, release.DLL, 'Source/bin/AgentBridge.dll'):
            self.empty(self.root/name)

    @staticmethod
    def empty(path):
        path.parent.mkdir(parents=True, exist_ok=True)
        path.touch()

    def invoke(self, args, *, source=SAMPLE, staged=SAMPLE, item='3828798135'):
        # Только чтение имитирует непустой файл. Путь и копирование настоящие.
        def read_bytes(path):
            if path == self.dll:
                return source
            if path.name == 'AgentBridge.dll' and path.is_relative_to(self.base):
                return staged
            raise AssertionError(path)

        def read_text(path, **kwargs):
            if path == self.target/'About/About.xml':
                return '<packageId>akseleron.agentbridge</packageId>'
            if path.name == 'PublishedFileId.txt' and path.is_relative_to(self.base):
                return item
            raise AssertionError(path)

        with patch.object(Path, 'read_bytes', read_bytes), patch.object(Path, 'read_text', read_text), \
                contextlib.redirect_stderr(io.StringIO()), contextlib.redirect_stdout(io.StringIO()):
            release.main(args)

    def test_no_implicit_installed_or_unpinned_build(self):
        for args in ([], self.args[:2], self.args[2:], ['--assembly', str(self.root/release.DLL), *self.args[2:]]):
            with self.subTest(args=args), self.assertRaises(SystemExit) as exc:
                self.invoke(args)
            self.assertEqual(exc.exception.code, 2)
            self.assertFalse(self.target.exists())

    def test_empty_or_changed_build(self):
        for source, digest in ((b'', hashlib.sha256(b'').hexdigest()), (b'other', DIGEST), (SAMPLE, 'short')):
            with self.subTest(digest=digest), self.assertRaisesRegex(SystemExit, 'SHA-256'):
                self.invoke([*self.args[:-1], digest], source=source)
            self.assertFalse(self.target.exists())

    def test_staged_mismatch_preserves_previous_package(self):
        for name in (release.DLL, 'About/About.xml', 'marker'):
            self.empty(self.target/name)
        with self.assertRaisesRegex(SystemExit, 'SHA-256'):
            self.invoke(self.args, staged=b'changed')
        self.assertTrue((self.target/'marker').is_file())
        self.assertEqual(set(self.base.iterdir()), {self.root, self.target})

    def test_missing_input_and_wrong_item(self):
        with self.assertRaisesRegex(SystemExit, 'Workshop item'):
            self.invoke(self.args, item='123')
        (self.root/'Tools/rwb_mcp.py').unlink()
        with self.assertRaisesRegex(SystemExit, 'missing or linked'):
            self.invoke(self.args)
        self.assertFalse(self.target.exists())

    def test_preserve_workshop_id_from_previous_package(self):
        (self.root/release.ITEM).unlink()
        with self.assertRaisesRegex(SystemExit, 'missing or linked'):
            self.invoke(self.args)
        for name in (release.DLL, 'About/About.xml', release.ITEM):
            self.empty(self.target/name)
        self.invoke(self.args)
        self.assertTrue((self.target/release.ITEM).is_file())
        self.assertEqual(len(list(self.base.glob('AgentBridge-backup-*/previous'))), 1)

    @unittest.skipIf(os.name == 'nt', 'symlink creation can require elevated privileges')
    def test_installed_link_and_linked_input(self):
        self.dll.unlink()
        self.dll.symlink_to(self.root/release.DLL)
        with self.assertRaisesRegex(SystemExit, 'regular'):
            self.invoke(self.args)
        self.dll.unlink()
        os.link(self.root/release.DLL, self.dll)
        with self.assertRaisesRegex(SystemExit, 'regular'):
            self.invoke(self.args)
        self.dll.unlink()
        self.dll.touch()
        preview = self.root/'About/Preview.png'
        preview.unlink()
        preview.symlink_to(self.root/'LICENSE')
        with self.assertRaisesRegex(SystemExit, 'missing or linked'):
            self.invoke(self.args)
        self.assertFalse(self.target.exists())

    def test_only_public_paths_and_modes(self):
        for name in ('About/Preview.svg', 'About/Player.log', 'Languages/private.xml', 'Tools/descriptor.json',
                     'Languages/Extra/Keyed/AgentBridge.xml', 'Source/obj/debug.log', 'Config/Prefs.xml'):
            self.empty(self.root/name)
        dest = self.base/'output with spaces'
        self.invoke([str(dest), *self.args[:-1], DIGEST.upper()])
        files = {p.relative_to(dest).as_posix(): p for p in dest.rglob('*') if p.is_file()}
        self.assertEqual(len(files), 57)
        self.assertEqual(set(files), {*release.FILES, release.DLL})
        for name, path in files.items():
            self.assertEqual(path.stat().st_size, 0)
            if os.name == 'posix':
                mode = 0o755 if name in ('Tools/rwb.py', 'Tools/rwb_mcp.py') else 0o644
                self.assertEqual(path.stat().st_mode & 0o777, mode)

    def test_destination_guards(self):
        self.empty(self.target/'marker')
        for dest in (self.root, self.root/'folder', self.base, self.target):
            with self.subTest(dest=dest), self.assertRaisesRegex(SystemExit, 'destination'):
                self.invoke([str(dest), *self.args])
        self.assertTrue((self.target/'marker').exists())


if __name__ == '__main__':
    unittest.main()
