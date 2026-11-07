#!/usr/bin/env python3
"""Batch 3 acceptance: isolated SQLite and mocked LiveKit, no network."""
import json
import unittest
from unittest.mock import patch
from fastapi import HTTPException
import vtr_control as api
import test_penalty


class RelationsTests(unittest.TestCase):
    setUp = test_penalty.PenaltyTests.setUp
    login = test_penalty.PenaltyTests.login
    select = test_penalty.PenaltyTests.select

    def snapshot(self):
        with api.tx() as c:
            return api.build_recipe(c, api.reload_session(c, self.users[0]['sid']))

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

    def test_grant_invalid_and_select_without_transmit(self):
        before = self.snapshot()
        with patch.object(api, 'require_admin'):
            with self.assertRaises(HTTPException) as error:
                api.admin_grant(api.GrantIn(user_id='user', listen=False, transmit=True), self.request, 'second')
        self.assertEqual(error.exception.status_code, 400)
        self.assertIsNone(error.exception.detail['record'])
        with api.tx() as c:
            self.assertIsNone(c.execute("SELECT * FROM channel_perms WHERE channel_id='second'").fetchone())
            c.execute("INSERT INTO channel_perms VALUES('user','second',1,0,0)")
        with self.assertRaises(HTTPException) as error:
            self.select(self.users[0], 'second')
        self.assertEqual(error.exception.status_code, 403)
        self.assertEqual(before, self.snapshot())

    def test_migrate_illegal_permissions(self):
        with api.tx() as c:
            c.execute("INSERT INTO channel_perms VALUES('user','second',0,1,1)")
        with self.assertRaises(HTTPException):
            api.join_channel(api.ChannelRefIn(sid=self.users[0]['sid'], channel_id='second'))
        with api.tx() as c:
            api.migrate(c)
            row = c.execute("SELECT * FROM channel_perms WHERE channel_id='second'").fetchone()
            self.assertEqual((row['can_listen'], row['can_transmit']), (0, 0))

    def test_broadcast_to_voice_does_not_restore(self):
        with api.tx() as c:
            bid = json.loads(c.execute('SELECT bindings FROM channels WHERE id=?', (self.cid,)).fetchone()['bindings'])[0]
            c.execute('INSERT INTO channel_perms VALUES(?,?,?,?,?)', ('user', bid, 1, 1, 0))
        self.select(self.users[0], 'second')
        self.assertTrue(self.select(self.users[0], bid)['exclusive'])
        out = self.select(self.users[0])
        self.assertFalse(out['exclusive'])
        self.assertEqual(out['channels'], [self.cid])
        self.assertEqual(self.select(self.users[0])['version'], out['version'])


if __name__ == '__main__':
    unittest.main()
