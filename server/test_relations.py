#!/usr/bin/env python3
"""Batch 3 acceptance: isolated SQLite and mocked LiveKit, no network."""
import json
import unittest
from unittest.mock import patch
from fastapi import HTTPException
import vtr_control as api
import test_penalty
import test_roles


class RelationsTests(unittest.TestCase):
    setUp = test_penalty.PenaltyTests.setUp

    def _grant_member_on_broadcasts(self):
        with api.tx() as c:
            c.execute("INSERT OR IGNORE INTO role_members VALUES(?, 'user')", (self.member_role,))
            for row in c.execute("SELECT id FROM channels WHERE kind='broadcast'").fetchall():
                c.execute("INSERT OR IGNORE INTO channel_roles VALUES(?,?)", (row['id'], self.member_role))
    login = test_penalty.PenaltyTests.login
    select = test_penalty.PenaltyTests.select

    def snapshot(self):
        with api.tx() as c:
            return api.build_recipe(c, api.reload_session(c, self.users[0]['sid']))

    def test_recipe_refresh_route_preserves_relationships(self):
        sid = self.users[0]['sid']
        before = api.my_channels(sid)
        code, _, data = test_roles.asgi_request('GET', '/api/session/recipe?sid=' + sid)
        recipe = json.loads(data)
        self.assertEqual(code, 200)
        self.assertEqual(recipe['version'], before['version'])
        self.assertEqual(recipe['txChannelId'], before['txChannelId'])
        self.assertEqual(recipe['channels'], [ch['id'] for ch in before['channels']])
        self.assertTrue(test_penalty.claims(recipe['talk']['token'])['canPublish'])
        self.assertTrue(all(not test_penalty.claims(ch['token'])['canPublish']
                            for ch in recipe['listen'] + recipe['bindings']))
        self.assertEqual(api.my_channels(sid), before)

    def test_recipe_refresh_rechecks_mute_and_session(self):
        sid = self.users[0]['sid']
        before = api.my_recipe(sid)
        api.admin_mute(api.MuteIn(sid=self.admin['sid'], target=sid, muted=True), self.request)
        after = api.my_recipe(sid)
        self.assertGreater(after['version'], before['version'])
        self.assertFalse(after['talk']['talkAllowed'])
        self.assertFalse(test_penalty.claims(after['talk']['token'])['canPublish'])
        code, _, _ = test_roles.asgi_request('GET', '/api/session/recipe?sid=invalid')
        self.assertEqual(code, 401)

    def test_recipe_refresh_empty_session(self):
        guest = api.join(api.JoinIn(mode='anon', callsign='listener', device='02:00:00:00:EE:01', hwid='TEST-REL-01'), self.request)
        recipe = api.my_recipe(guest['sid'])
        self.assertIsNone(recipe['talk'])
        self.assertEqual(recipe['listen'] + recipe['bindings'] + recipe['channels'], [])

    def test_stable_version(self):
        before = self.snapshot()
        self.assertEqual(before['version'], self.snapshot()['version'])
        after = api.join_channel(api.ChannelRefIn(sid=self.users[0]['sid'], channel_id='second'))
        self.assertEqual(after['version'], before['version'] + 1)
        self.assertEqual(after['version'], self.snapshot()['version'])
        self.assertEqual(after['version'], api.join_channel(api.ChannelRefIn(sid=self.users[0]['sid'], channel_id='second'))['version'])

    def test_remove_failure_rolls_back(self):
        before = self.snapshot()
        with patch.object(api, 'lk_remove', return_value=False) as remove:
            with self.assertRaises(HTTPException) as error:
                api.select_channel(api.SelectIn(sid=self.users[0]['sid'], channel_id='second', replace=True))
        self.assertEqual(error.exception.status_code, 409)
        self.assertEqual(remove.call_count, 2)
        self.assertEqual(error.exception.detail['snapshot'], before)
        self.assertEqual(self.snapshot(), before)

    def test_recipe_failure_rolls_back(self):
        before = self.snapshot()
        real = api.build_recipe
        def fail(c, s):
            if s['tx_channel_id'] == 'second':
                raise RuntimeError('signing failed')
            return real(c, s)
        with patch.object(api, 'build_recipe', side_effect=fail):
            with self.assertRaises(HTTPException) as error:
                self.select(self.users[0], 'second')
        self.assertEqual(error.exception.status_code, 409)
        self.assertEqual(self.snapshot(), before)

    def test_shared_broadcast_reference_count(self):
        with api.tx() as c:
            bindings = c.execute('SELECT bindings FROM channels WHERE id=?', (self.cid,)).fetchone()['bindings']
            bid = json.loads(bindings)[0]
            c.execute('UPDATE channels SET bindings=? WHERE id=?', (bindings, 'second'))
        sid = self.users[0]['sid']
        both = api.join_channel(api.ChannelRefIn(sid=sid, channel_id='second'))
        self.assertEqual(len(both['bindings']), 1)
        with patch.object(api, 'lk_remove', return_value=True) as remove:
            one = api.leave_channel(api.ChannelRefIn(sid=sid, channel_id=self.cid))
            self.assertEqual([x['channelId'] for x in one['bindings']], [bid])
            self.assertNotIn(bid, [x.args[0] for x in remove.call_args_list])
            empty = api.leave_channel(api.ChannelRefIn(sid=sid, channel_id='second'))
            self.assertEqual(empty['bindings'], [])
            self.assertEqual([x.args[0] for x in remove.call_args_list].count(bid), 1)
        self.assertEqual(one['version'], both['version'] + 1)
        self.assertEqual(empty['version'], one['version'] + 1)

    def test_binding_edit_cleanup_and_versions(self):
        before = self.snapshot()
        with patch.object(api, 'require_admin'), patch.object(api, 'lk_remove', return_value=True) as remove:
            api.admin_patch_channel(self.cid, {'bindings': []}, self.request)
            self.assertEqual(remove.call_count, 2)  # both user sessions receive it
        after = self.snapshot()
        self.assertEqual(after['bindings'], [])
        self.assertEqual(after['version'], before['version'] + 1)
        with patch.object(api, 'require_admin'):
            api.admin_patch_channel(self.cid, {'bindings': []}, self.request)
        self.assertEqual(self.snapshot()['version'], after['version'])

    def test_partial_removal_exposes_reconnect(self):
        with api.tx() as c:
            c.execute("UPDATE channels SET bindings='[]' WHERE id='second'")
        before = self.snapshot()
        calls = []
        def remove(room, identity):
            calls.append(room)
            return len(calls) == 1
        with patch.object(api, 'lk_remove', side_effect=remove):
            with self.assertRaises(HTTPException) as error:
                api.select_channel(api.SelectIn(sid=self.users[0]['sid'], channel_id='second', replace=True))
        self.assertEqual(error.exception.status_code, 409)
        self.assertEqual(error.exception.detail['reconnectRooms'], calls[:1])
        self.assertFalse(error.exception.detail['mediaRestored'])
        self.assertEqual(self.snapshot(), before)

    def test_grant_deprecated_and_role_restricted_select(self):
        before = self.snapshot()
        with patch.object(api, 'require_admin'):
            with self.assertRaises(HTTPException) as error:
                api.admin_grant(self.request)
        self.assertEqual(error.exception.status_code, 410)
        with api.tx() as c:
            norole = c.execute("INSERT INTO roles(id,name,is_admin,created_at) VALUES(?,?,0,?)",
                               (api.new_id(), 'NoAccess', api.now())).lastrowid
            rid = c.execute("SELECT id FROM roles WHERE name='NoAccess'").fetchone()['id']
            c.execute("INSERT INTO channel_roles VALUES('second',?)", (rid,))
        with self.assertRaises(HTTPException) as error:
            self.select(self.users[0], 'second')
        self.assertEqual(error.exception.status_code, 403)
        self.assertEqual(before, self.snapshot())

    def test_migrate_preserves_legacy_permissions_without_authority(self):
        with api.tx() as c:
            c.execute("INSERT INTO channel_perms VALUES('user','second',0,1,1)")
            api.migrate(c)
            row = c.execute("SELECT * FROM channel_perms WHERE channel_id='second'").fetchone()
            self.assertEqual((row['can_listen'], row['can_transmit']), (0, 1))
        self.assertTrue(self.select(self.users[0], 'second')['talk']['talkAllowed'])

    def test_broadcast_to_voice_does_not_restore(self):
        self._grant_member_on_broadcasts()
        with api.tx() as c:
            bid = json.loads(c.execute('SELECT bindings FROM channels WHERE id=?', (self.cid,)).fetchone()['bindings'])[0]
        self.select(self.users[0], 'second')
        self.assertTrue(self.select(self.users[0], bid)['exclusive'])
        out = self.select(self.users[0])
        self.assertFalse(out['exclusive'])
        self.assertEqual(out['channels'], [self.cid])
        self.assertEqual(self.select(self.users[0])['version'], out['version'])

    def test_prewarm_listen_tokens_and_mute_revocation(self):
        sid = self.users[0]['sid']
        joined = api.join_channel(api.ChannelRefIn(sid=sid, channel_id='second', prewarm=True))
        listen = {ch['channelId']: ch for ch in joined['listen']}
        self.assertIn('second', listen)
        self.assertTrue(listen['second'].get('prewarmPublish'))
        self.assertFalse(listen['second']['talkAllowed'])
        self.assertTrue(test_penalty.claims(listen['second']['token'])['canPublish'])
        self.assertTrue(all(not test_penalty.claims(ch['token'])['canPublish'] for ch in joined['bindings']))
        # Legacy callers (default prewarm=False) keep read-only listen tokens.
        legacy = api.my_recipe(sid)
        self.assertTrue(all(not test_penalty.claims(ch['token'])['canPublish'] for ch in legacy['listen']))
        # Prewarmed recipe via GET ?prewarm=1 preserves prewarmPublish, and mute revokes it.
        code, _, data = test_roles.asgi_request('GET', '/api/session/recipe?sid=' + sid + '&prewarm=1')
        self.assertEqual(code, 200)
        prewarmed = json.loads(data)
        self.assertTrue(prewarmed['listen'][0].get('prewarmPublish'))
        api.admin_mute(api.MuteIn(sid=self.admin['sid'], target=sid, muted=True), self.request)
        muted_recipe = api.my_recipe(sid, prewarm=True)
        self.assertFalse(muted_recipe['listen'][0].get('prewarmPublish', False))
        self.assertFalse(test_penalty.claims(muted_recipe['listen'][0]['token'])['canPublish'])


if __name__ == '__main__':
    unittest.main()
