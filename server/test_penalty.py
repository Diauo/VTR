#!/usr/bin/env python3
"""Batch 2 server acceptance with isolated SQLite and mocked LiveKit transport.

No running instance or production database is accessed. Real media delivery and
client PTT/track rebuilding require separate integration validation on 49061.
"""
import base64
import json
import os
import tempfile
import unittest
from unittest.mock import patch

from fastapi import HTTPException
from starlette.requests import Request
import vtr_control as api


def claims(token):
    return json.loads(base64.urlsafe_b64decode(token.split('.')[1] + '=='))['video']


class PenaltyTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.patches = [patch.object(api, 'DB_PATH', os.path.join(self.tmp.name, 'test.db')),
                        patch.object(api, 'lk_call', return_value={})]
        for p in self.patches:
            p.start()
        self.addCleanup(self.tmp.cleanup)
        for p in self.patches:
            self.addCleanup(p.stop)
        api.init_db()
        self.request = Request({'type': 'http', 'method': 'POST', 'path': '/',
                                'headers': [], 'client': ('127.0.0.1', 1234),
                                'scheme': 'http', 'server': ('127.0.0.1', 49061), 'query_string': b''})
        with api.tx() as c:
            for uid in ('admin', 'user'):
                c.execute('INSERT INTO users(id,name,created_at,is_admin) VALUES(?,?,?,?)',
                          (uid, uid, api.now(), int(uid == 'admin')))
                c.execute('INSERT INTO credentials(user_id,kind,secret,created_at,expires_at) VALUES(?,?,?,?,NULL)',
                          (uid, 'password', api.hash_password('password'), api.now()))
            rid = c.execute("SELECT id FROM roles WHERE is_admin=1").fetchone()['id']
            c.execute("INSERT INTO role_members VALUES(?, 'admin')", (rid,))
            self.member_role = api.new_id()
            c.execute("INSERT INTO roles(id,name,is_admin,created_at) VALUES(?,?,0,?)",
                      (self.member_role, 'member', api.now()))
            self.cid = c.execute("SELECT id FROM channels WHERE kind='voice'").fetchone()['id']
            c.execute('INSERT INTO channels SELECT ?,name,description,tags,kind,access,priority,soft_limit,max_transmitters,bindings,created_at,updated_at FROM channels WHERE id=?', ('second', self.cid))
        self.admin = self.login('admin')
        self.users = [self.login('user'), self.login('user')]
        for s in self.users:
            self.select(s)

    def login(self, name):
        return api.join(api.JoinIn(mode='account', username=name, password='password'), self.request)

    def select(self, s, cid=None):
        return api.select_channel(api.SelectIn(sid=s['sid'], channel_id=cid or self.cid))

    def unauthorized(self, s):
        with self.assertRaises(HTTPException) as e:
            self.select(s)
        self.assertEqual(e.exception.status_code, 401)

    def test_mute_all_sessions_switch_and_unmute(self):
        for muted in (True, False):
            api.lk_call.reset_mock()
            api.admin_mute(api.MuteIn(sid=self.admin['sid'], target=self.users[0]['sid'], muted=muted), self.request)
            updates = [x.args[1] for x in api.lk_call.call_args_list if x.args[0] == 'UpdateParticipant']
            self.assertEqual({x['identity'] for x in updates}, {s['identity'] for s in self.users})
            self.assertTrue(all(x['permission']['canPublish'] == (not muted and x['room'] == ('second' if not muted else self.cid)) for x in updates))
            for s in self.users:
                recipe = self.select(s, 'second')
                self.assertEqual(claims(recipe['talk']['token'])['canPublish'], not muted)
                self.assertTrue(all(not claims(x['token'])['canPublish'] for x in recipe['listen']))

    def test_kick_all_sessions_and_reconnect(self):
        api.admin_kick(api.KickIn(sid=self.admin['sid'], target=self.users[0]['sid']), self.request)
        for s in self.users:
            self.unauthorized(s)
        with self.assertRaises(HTTPException) as e:
            self.login('user')
        self.assertEqual(e.exception.status_code, 403)
        removed = [x.args[1]['identity'] for x in api.lk_call.call_args_list if x.args[0] == 'RemoveParticipant']
        self.assertTrue({s['identity'] for s in self.users} <= set(removed))

    def test_anonymous_complete_and_partial_fingerprint(self):
        for hwid in ('BOARD-123456', None):
            body = api.JoinIn(mode='anon', callsign='anon', device='02:12:34:56:78:90', hwid=hwid)
            s = api.join(body, self.request)
            self.assertEqual(s['deviceBound'], bool(hwid))
            self.assertEqual(s['banScope'], 'user')
            if not hwid:
                self.assertTrue(s['deviceBindingWarning'])
            other = api.join(body, self.request)
            api.admin_kick(api.KickIn(sid=self.admin['sid'], target=s['sid']), self.request)
            self.unauthorized(s)
            if hwid:
                self.unauthorized(other)
                with self.assertRaises(HTTPException):
                    api.join(body, self.request)
            else:
                # 只有 MAC 的弱指纹仍归到同一个临时用户，踢出同样作用到它
                with self.assertRaises(HTTPException):
                    self.select(other)
                with self.assertRaises(HTTPException):
                    api.join(body, self.request)

    def test_disabled_user_invalidates_all_permanently(self):
        with api.tx() as c:
            c.execute("UPDATE users SET status='disabled' WHERE id='user'")
        self.unauthorized(self.users[0])
        with api.tx() as c:
            c.execute("UPDATE users SET status='active' WHERE id='user'")
        for s in self.users:
            self.unauthorized(s)

    def test_disabled_account_invalidates_all_permanently(self):
        with api.tx() as c:
            c.execute("UPDATE settings SET v='0' WHERE k='allow_account'")
        self.unauthorized(self.users[0])
        with api.tx() as c:
            c.execute("UPDATE settings SET v='1' WHERE k='allow_account'")
        for s in self.users:
            self.unauthorized(s)

    def test_revoked_credentials(self):
        with api.tx() as c:
            c.execute("DELETE FROM credentials WHERE user_id='user'")
        for s in self.users:
            self.unauthorized(s)

    def test_expiry_boundary(self):
        with api.tx() as c:
            c.execute('UPDATE sessions SET last_seen=? WHERE sid=?', (100, self.users[0]['sid']))
        with patch.object(api, 'now', return_value=100 + api.SESSION_TTL):
            self.unauthorized(self.users[0])

    def test_stale_membership_permissions_and_binding(self):
        s = self.users[0]
        with api.tx() as c:
            stale = api.reload_session(c, s['sid'])
            bid = json.loads(c.execute('SELECT bindings FROM channels WHERE id=?', (self.cid,)).fetchone()['bindings'])[0]
            c.execute('UPDATE channels SET bindings=\'[]\' WHERE id=?', (self.cid,))
            with self.assertRaises(HTTPException):
                api.checked_media_token(c, s['sid'], bid, source=self.cid)
            c.execute("INSERT INTO channel_roles SELECT ?,id FROM roles LIMIT 1", (self.cid,))
            with self.assertRaises(HTTPException):
                api.build_recipe(c, stale)
            c.execute('DELETE FROM session_channels WHERE sid=?', (s['sid'],))
            with self.assertRaises(HTTPException):
                api.checked_media_token(c, s['sid'], self.cid, True)


if __name__ == '__main__':
    unittest.main()
