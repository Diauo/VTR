#!/usr/bin/env python3
"""Batch 10: real ASGI library routes, isolated SQLite and mocked LiveKit."""
import io
import json
import os
import unittest
import wave
from unittest.mock import patch

import vtr_control as api
import test_penalty
import test_bgm_state
from test_roles import asgi_request


class BgmLibraryTests(unittest.TestCase):
    login = test_penalty.PenaltyTests.login
    select = test_penalty.PenaltyTests.select
    setUp = test_bgm_state.BgmStateTests.setUp
    command = test_bgm_state.BgmStateTests.command
    get = test_bgm_state.BgmStateTests.get

    def call(self, method, suffix='', body=b'', sid=None):
        path_suffix = '' if suffix.startswith('&') else suffix
        query_suffix = suffix if suffix.startswith('&') else ''
        status, _, result = asgi_request(method, f'/api/channels/{self.bid}/audio{path_suffix}?sid={sid or self.admin["sid"]}{query_suffix}', body)
        return status, json.loads(result)

    def test_upload_duration_and_cache_limit(self):
        buffer = io.BytesIO()
        with wave.open(buffer, 'wb') as audio:
            audio.setnchannels(1)
            audio.setsampwidth(2)
            audio.setframerate(8000)
            audio.writeframes(b'\0\0' * 240000)
        data = buffer.getvalue()
        status, uploaded = self.call('POST', '&name=tone.wav', data)
        self.assertEqual(status, 200)
        status, library = self.call('GET')
        asset = next(a for a in library['assets'] if a['id'] == uploaded['id'])
        self.assertEqual((status, asset['durationMs'], asset['size']), (200, 30000, len(data)))
        self.assertGreater(library['cacheLimitMB'], 0)
        with open(os.path.join(self.tmp.name, uploaded['hash']), 'rb') as saved:
            self.assertEqual(saved.read(), data)
        # Repeated polling must reuse the content's parsed duration.
        with patch.object(api.subprocess, 'run', side_effect=AssertionError('unexpected repeated probe')):
            self.assertEqual(self.call('GET')[0], 200)

    def test_upload_http_errors_and_admin_boundary(self):
        self.assertEqual(self.call('POST', '&name=tone.wav', b'wave', self.users[0]['sid'])[0], 403)
        self.assertEqual(self.call('POST', '&name=bad.txt', b'invalid')[0], 400)
        self.assertEqual(self.call('POST', '&name=tone.wav', b'')[0], 400)
        self.assertEqual(self.call('POST', '&name=tone.wav', b'0' * (40 * 1024 * 1024 + 1))[0], 413)
        self.assertEqual(self.call('DELETE', '/track', sid=self.users[0]['sid'])[0], 403)

    def test_delete_active_track_publishes_new_stopped_revision(self):
        playing = self.command('play', assetId='track', loop=True)
        self.assertEqual(playing['byCallsign'], self.users[0]['callsign'])
        # Another session of the same account must not replace the actual submitter's callsign.
        with api.tx() as c:
            c.execute("UPDATE sessions SET callsign='other session',last_seen=last_seen+100 WHERE sid=?", (self.users[1]['sid'],))
        self.assertEqual(self.get()['byCallsign'], self.users[0]['callsign'])
        api.lk_call.reset_mock()
        self.assertEqual(self.call('DELETE', '/track')[0], 200)
        stopped = self.get()
        self.assertEqual((stopped['assetId'], stopped['status'], stopped['revision']),
                         (None, 'stopped', playing['revision'] + 1))
        self.assertTrue(any(call.args[0] == 'SendData' for call in api.lk_call.call_args_list))
        self.assertEqual(self.call('GET')[1]['assets'], [])


if __name__ == '__main__':
    unittest.main()
