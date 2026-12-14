"""Проверки установки на временных файлах; реальная игра и DLL не затрагиваются."""
import contextlib
import hashlib
import importlib.util
import io
import json
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

spec = importlib.util.spec_from_file_location('install_when_closed', Path(__file__).parents[1] / 'install_when_closed.py')
installer = importlib.util.module_from_spec(spec)
spec.loader.exec_module(installer)


class InstallerTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.source, self.dest, self.state = [self.root / p for p in ('new.dll', 'installed.dll', 'job/state.json')]
        self.source.write_bytes(b'new build')
        self.dest.write_bytes(b'old build')
        self.args = ['installer', '--source', str(self.source), '--dest', str(self.dest),
                     '--expected-current', hashlib.sha256(b'old build').hexdigest(),
                     '--expected-new', hashlib.sha256(b'new build').hexdigest(), '--state', str(self.state)]
        installer.cancelled = False

    def run_job(self, pids, sleep=lambda _: None):
        with patch.object(sys, 'argv', self.args), patch.object(installer, 'game_pids', side_effect=pids), \
             patch.object(installer.time, 'sleep', side_effect=sleep), contextlib.redirect_stdout(io.StringIO()):
            code = installer.main()
        return code, json.loads(self.state.read_text())

    def test_waits_until_exit_and_preserves_backup(self):
        def waiting(_):
            self.assertEqual(self.dest.read_bytes(), b'old build')
        code, state = self.run_job([[123], [123], [], []], waiting)
        self.assertEqual(code, 0)
        self.assertEqual(state['status'], 'installed')
        self.assertEqual(self.dest.read_bytes(), b'new build')
        self.assertEqual((self.state.parent / 'AgentBridge.before.dll').read_bytes(), b'old build')

    def test_wrong_source_is_rejected(self):
        self.source.write_bytes(b'unexpected build')
        code, state = self.run_job([])
        self.assertEqual(code, 1)
        self.assertEqual(state['status'], 'error')
        self.assertEqual(self.dest.read_bytes(), b'old build')

    def test_unknown_installed_version_is_preserved(self):
        self.dest.write_bytes(b'other version')
        code, _ = self.run_job([])
        self.assertEqual(code, 1)
        self.assertEqual(self.dest.read_bytes(), b'other version')

    def test_relaunch_before_replace_aborts(self):
        code, _ = self.run_job([[], [], [456]])
        self.assertEqual(code, 1)
        self.assertEqual(self.dest.read_bytes(), b'old build')
        self.assertFalse(list(self.root.glob('.AgentBridge-install-*.tmp')))

    def test_change_during_wait_is_not_overwritten(self):
        def other_writer(_):
            self.dest.write_bytes(b'another update')
        code, _ = self.run_job([[123], [123], []], other_writer)
        self.assertEqual(code, 1)
        self.assertEqual(self.dest.read_bytes(), b'another update')

    def test_existing_unrelated_backup_is_preserved(self):
        self.state.parent.mkdir()
        backup = self.state.parent / 'AgentBridge.before.dll'
        backup.write_bytes(b'another backup')
        code, _ = self.run_job([])
        self.assertEqual(code, 1)
        self.assertEqual(backup.read_bytes(), b'another backup')
        self.assertEqual(self.dest.read_bytes(), b'old build')

    def test_timeout_does_not_replace_loaded_file(self):
        self.args.extend(['--timeout-hours', '0'])
        code, _ = self.run_job([[123], [123]])
        self.assertEqual(code, 1)
        self.assertEqual(self.dest.read_bytes(), b'old build')

    def test_cancel_does_not_replace_loaded_file(self):
        installer.cancelled = True
        code, state = self.run_job([[123], [123]])
        self.assertEqual(code, 0)
        self.assertEqual(state['status'], 'cancelled')
        self.assertEqual(self.dest.read_bytes(), b'old build')

    def test_already_installed_is_idempotent(self):
        self.dest.write_bytes(b'new build')
        code, state = self.run_job([])
        self.assertEqual(code, 0)
        self.assertEqual(state['status'], 'already-installed')


if __name__ == '__main__':
    unittest.main()
