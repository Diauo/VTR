#!/usr/bin/env python3
"""Batch 4: isolated database, mocked LiveKit; no production access."""
import base64
from concurrent.futures import ThreadPoolExecutor
import json
import os
import unittest
import wave
from unittest.mock import patch

from fastapi import HTTPException
import vtr_control as api
import test_penalty


class BgmStateTests(unittest.TestCase):
    login = test_penalty.PenaltyTests.login
    select = test_penalty.PenaltyTests.select

    def setUp(self):
        test_penalty.PenaltyTests.setUp(self)
        self.audio_patch = patch.object(api, 'AUDIO_DIR', self.tmp.name)
        self.audio_patch.start()
        self.addCleanup(self.audio_patch.stop)
        with api.tx() as c:
            self.bid = c.execute("SELECT id FROM channels WHERE kind='broadcast'").fetchone()['id']
            c.execute("INSERT OR IGNORE INTO channel_roles VALUES(?,?)", (self.bid, self.member_role))
            c.execute("INSERT OR IGNORE INTO role_members VALUES(?, 'user')", (self.member_role,))
            c.execute("INSERT INTO audio VALUES('track',?,'tone.wav','tone',16044,?)", (self.bid, api.now()))
        with wave.open(os.path.join(self.tmp.name, 'tone'), 'wb') as audio:
            audio.setnchannels(1)
            audio.setsampwidth(2)
            audio.setframerate(8000)
            audio.writeframes(b'\0\0' * 80000)
        recipe = self.select(self.users[0], self.bid)
        self.assertEqual(recipe['txChannelId'], self.bid)
        self.assertTrue(recipe['talk']['talkAllowed'])
        self.assertTrue(test_penalty.claims(recipe['talk']['token'])['canPublish'])

    def command(self, action, user=0, **kwargs):
        return api.playback_set(self.bid, dict(action=action, **kwargs), self.users[user]['sid'])

    def get(self):
        return api.playback_get(self.bid, self.users[0]['sid'])

    def test_transitions_invalid_and_stop_idempotency(self):
        p = self.command('play', assetId='track', offsetMs=1200)
        self.assertEqual((p['status'], p['revision'], p['durationMs']), ('playing', 1, 10000))
        with patch.object(api.time, 'time', return_value=p['startedAt'] + 1):
            paused = self.command('pause')
        self.assertEqual((paused['status'], paused['offsetMs'], paused['startedAt'], paused['revision']), ('paused', 2200, None, 2))
        invalid = self.command('pause')
        self.assertEqual(invalid.status_code, 409)
        frozen = json.loads(invalid.body)
        self.assertEqual(frozen['revision'], 2)
        self.assertEqual(frozen['offsetMs'], 2200)
        resumed = self.command('resume')
        self.assertEqual((resumed['status'], resumed['offsetMs'], resumed['revision']), ('playing', 2200, 3))
        stopped = self.command('stop')
        self.assertEqual((stopped['assetId'], stopped['startedAt'], stopped['offsetMs'], stopped['loop'], stopped['revision']), (None, None, 0, False, 4))
        self.assertEqual(self.command('stop')['revision'], 4)
        api.init_db()  # idempotent migration/restart preserves revision
        self.assertEqual(self.command('play', assetId='track')['revision'], 5)

    def test_seek_playing_and_paused(self):
        p = self.command('play', assetId='track', offsetMs=1000)
        moved = self.command('seek', offsetMs=5000)
        self.assertEqual((moved['status'], moved['offsetMs'], moved['revision']), ('playing', 5000, 2))
        with patch.object(api.time, 'time', return_value=moved['startedAt'] + 2):
            self.assertEqual(self.command('pause')['offsetMs'], 7000)
        with self.assertRaises(HTTPException):
            self.command('seek', offsetMs=12000)
        paused = self.command('seek', offsetMs=3000)
        self.assertEqual((paused['status'], paused['offsetMs'], paused['startedAt']), ('paused', 3000, None))
        self.command('stop')
        self.assertEqual(self.command('seek', offsetMs=1000).status_code, 409)
        self.assertEqual(p['durationMs'], 10000)

    def test_membership_including_admin(self):
        for session in (self.users[1], self.admin):
            with self.assertRaises(HTTPException) as error:
                api.playback_set(self.bid, {'action': 'stop'}, session['sid'])
            self.assertEqual(error.exception.status_code, 403)
        self.select(self.users[1], self.bid)
        first = self.command('play', assetId='track')
        second = self.command('play', user=1, assetId='track', loop=True)
        self.assertEqual(second['revision'], first['revision'] + 1)
        self.assertTrue(self.get()['loop'])

    def test_token_and_transport_failure(self):
        token = api.media_token(self.bid, 'test', 'test', True)
        claims = json.loads(base64.urlsafe_b64decode(token.split('.')[1] + '=='))
        self.assertFalse(claims['video']['canPublishData'])
        with patch.object(api, 'lk_call', side_effect=RuntimeError('SendData unavailable')):
            result = self.command('play', assetId='track')
        self.assertFalse(result['notified'])
        self.assertEqual(self.get()['revision'], result['revision'])
        self.assertEqual(self.get()['status'], 'playing')

    def test_notification_payload(self):
        p = self.command('play', assetId='track')
        method, body = api.lk_call.call_args.args
        self.assertEqual((method, body['room'], body['topic'], body['kind']), ('SendData', self.bid, 'vtr.bgm.state', 0))
        payload = json.loads(base64.b64decode(body['data']))
        self.assertEqual(payload, {k: v for k, v in p.items() if k != 'notified'})

    def test_expiry_and_loop_reanchor(self):
        p = self.command('play', assetId='track', loop=True)
        with patch.object(api.time, 'time', return_value=p['startedAt'] + 12):
            p = self.command('set-loop', loop=False)
        self.assertEqual((p['offsetMs'], p['revision']), (2000, 2))
        with patch.object(api.time, 'time', return_value=p['startedAt'] + 9):
            ended = self.get()
        self.assertEqual((ended['status'], ended['assetId'], ended['revision'], ended['by']), ('stopped', None, 3, 'system'))
        self.assertEqual(self.get()['revision'], 3)

    def test_paused_loop_and_noop(self):
        self.command('play', assetId='track')
        p = self.command('pause')
        changed = self.command('set-loop', loop=True)
        self.assertEqual((changed['offsetMs'], changed['startedAt']), (p['offsetMs'], None))
        self.assertEqual(changed['revision'], p['revision'] + 1)
        self.assertEqual(self.command('set-loop', loop=True)['revision'], changed['revision'])

    def test_concurrent_revisions(self):
        self.select(self.users[1], self.bid)
        with ThreadPoolExecutor(max_workers=4) as pool:
            results = list(pool.map(lambda i: self.command('play', user=i % 2, assetId='track'), range(12)))
        self.assertEqual(sorted(r['revision'] for r in results), list(range(1, 13)))
        self.assertEqual(self.get()['revision'], 12)

    def test_legacy_migration_is_idempotent(self):
        with api.tx() as c:
            c.execute("DROP TABLE playback")
            c.execute("CREATE TABLE playback(channel_id TEXT PRIMARY KEY, asset_id TEXT, started_at REAL, offset_ms INTEGER, loop INTEGER, by TEXT, updated_at REAL)")
            c.execute("INSERT INTO playback VALUES(?, 'track', ?, 100, 1, 'legacy', ?)", (self.bid, api.now(), api.now()))
            api.migrate(c)
            api.migrate(c)
        state = self.get()
        self.assertEqual((state['status'], state['revision'], state['assetId'], state['startedAt'], state['offsetMs'], state['loop']), ('stopped', 0, None, None, 0, False))

    def test_invalid_offset(self):
        for offset in (-1, 10000, 'bad'):
            with self.assertRaises(HTTPException) as error:
                self.command('play', assetId='track', offsetMs=offset)
            self.assertEqual(error.exception.status_code, 400)
        self.assertEqual(self.get()['revision'], 0)


if __name__ == '__main__':
    unittest.main()
