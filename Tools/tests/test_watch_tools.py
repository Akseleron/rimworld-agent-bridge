import os
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import rwb_client
import rwb_dashboard


class WatchTests(unittest.TestCase):
    def test_no_secret_in_result(self):
        info = dict(id='key', profile='observer', expires='later', token='private', port=1234)
        with tempfile.TemporaryDirectory() as tmp, patch.object(rwb_client, 'admin', return_value=info) as api:
            path = Path(tmp)/'client.json'
            result = rwb_client.issue(path, 'observer', 60)
            self.assertNotIn('token', result)
            if os.name != 'nt':
                self.assertEqual(path.stat().st_mode & 0o777, 0o600)
            with self.assertRaises(FileExistsError):
                rwb_client.issue(path, 'observer', 60)
            api.assert_called_with('revoke', id='key')

    def test_dashboard_escapes_errors(self):
        page = rwb_dashboard.render({'error': '<script>test()</script>'}, 5)
        self.assertNotIn(b'<script>', page)
        self.assertIn(b'&lt;script&gt;', page)

    def test_dashboard_does_not_send_commands(self):
        def call(data, **kwargs):
            self.assertTrue(data['requireCore'] and data['requireFairPlay'])
            return {'ok': True, 'result': {'state': dict(map=1, save='private'), 'perf': {}, 'care': {}}[data['cmd']]}
        with patch.object(rwb_dashboard.rwb, 'call', side_effect=call):
            page = rwb_dashboard.render(rwb_dashboard.sample(), 5)
            self.assertNotIn(b'private', page)
