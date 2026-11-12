#!/usr/bin/env python3
"""Batch 7: real ASGI routes, temporary SQLite, mocked LiveKit, no network."""
import asyncio
import json
import os
from pathlib import Path
import sqlite3
import subprocess
import sys
import unittest
from urllib.parse import urlsplit
from unittest.mock import patch

import vtr_control as api
import test_penalty


def asgi_request(method, path, body=b'', headers=None):
    """Exercise routing and validation without opening the isolated 49061 socket."""
    url = urlsplit(path)
    messages = []
    scope = dict(type='http', asgi={'version': '3.0', 'spec_version': '2.4'},
                 http_version='1.1', method=method, scheme='http',
                 path=url.path, raw_path=url.path.encode(), query_string=url.query.encode(),
                 root_path='', server=('127.0.0.1', 49061), client=('127.0.0.1', 1234),
                 headers=[(k.lower().encode(), v.encode()) for k, v in (headers or {}).items()])

    async def run():
        delivered = False

        async def receive():
            nonlocal delivered
            if not delivered:
                delivered = True
                return dict(type='http.request', body=body, more_body=False)
            await asyncio.Event().wait()

        async def send(message):
            messages.append(message)

        # Keep the loop awake for worker-thread completions in socket-restricted CI.
        async with asyncio.timeout(15):
            task = asyncio.create_task(api.app(scope, receive, send))
            while not task.done():
                await asyncio.sleep(0.001)
            await task

    asyncio.run(run())
    start = next(m for m in messages if m['type'] == 'http.response.start')
    data = b''.join(m.get('body', b'') for m in messages if m['type'] == 'http.response.body')
    return start['status'], dict((k.decode(), v.decode()) for k, v in start['headers']), data


class RolesTests(unittest.TestCase):
    setUp = test_penalty.PenaltyTests.setUp
    login = test_penalty.PenaltyTests.login
    select = test_penalty.PenaltyTests.select

    def call(self, method, path, body=None, session=None, status=200):
        headers = {'content-type': 'application/json', 'x-vtr-admin': (session or self.admin)['sid']}
        code, _, raw = asgi_request(method, path, json.dumps(body).encode() if body is not None else b'', headers)
        data = json.loads(raw)
        self.assertEqual(code, status, data)
        return data

    def role(self, name='Squad', **kwargs):
        return self.call('POST', '/api/roles', dict(name=name, **kwargs))['id']

    def channel(self, roles=(), **kwargs):
        return self.call('POST', '/api/admin/channels', dict(name='Channel', role_ids=list(roles), **kwargs))['id']

    def grant(self, rid, users=('user',)):
        return self.call('POST', f'/api/roles/{rid}/members', {'user_ids': list(users)})

    def join_channel(self, cid, session=None, status=200):
        return self.call('POST', '/api/session/join-channel',
                         {'sid': (session or self.users[0])['sid'], 'channel_id': cid}, status=status)

    def test_unrestricted_ignores_legacy_access_and_per_user_denials(self):
        cid = self.channel(access='restricted')
        with api.tx() as c:
            c.execute('INSERT INTO channel_perms VALUES(?,?,?,?,?)', ('user', cid, 0, 0, 1))
        self.join_channel(cid)
        out = self.call('POST', '/api/session/select-channel', {'sid': self.users[0]['sid'], 'channel_id': cid})
        self.assertTrue(test_penalty.claims(out['talk']['token'])['canPublish'])
        self.assertEqual(self.users[0]['user']['roles'], [])

    def test_restricted_channel_no_admin_bypass_and_live_grant_revoke(self):
        rid = self.role()
        cid = self.channel([rid])
        self.join_channel(cid, status=403)
        self.join_channel(cid, session=self.admin, status=403)
        self.grant(rid)
        self.join_channel(cid)
        self.call('POST', '/api/session/select-channel', {'sid': self.users[0]['sid'], 'channel_id': cid})
        self.call('DELETE', f'/api/roles/{rid}/members', {'user_ids': ['user']})
        self.join_channel(cid, status=403)
        state = self.call('GET', f'/api/session/channels?sid={self.users[0]["sid"]}')
        self.assertIsNone(state['txChannelId'])
        self.assertNotIn(cid, [ch['id'] for ch in state['channels']])
        self.assertIn(cid, [call.args[1].get('room') for call in api.lk_call.call_args_list
                            if call.args[0] == 'RemoveParticipant'])
        self.grant(rid)
        self.join_channel(cid)  # same session can regain access

    def test_multiple_roles_union(self):
        a, b = self.role('A'), self.role('B')
        first, second = self.channel([a]), self.channel([b])
        self.grant(a)
        self.join_channel(first)
        self.join_channel(second, status=403)
        self.grant(b)
        self.join_channel(second)
        state = self.call('GET', f'/api/session/channels?sid={self.users[0]["sid"]}')
        self.assertTrue({first, second} <= {ch['id'] for ch in state['channels']})
        self.assertTrue(all(ch['canEnter'] and ch['canTransmit'] for ch in state['channels']))

    def test_last_admin_role_delete_and_demotion_protected(self):
        roles = self.call('GET', '/api/roles')
        rid = next(r['id'] for r in roles if r['is_admin'])
        self.call('DELETE', f'/api/roles/{rid}', status=409)
        self.call('POST', f'/api/roles/{rid}', {'is_admin': False}, status=409)
        other = self.role('Another admin', is_admin=True)
        self.call('DELETE', f'/api/roles/{other}')

    def test_role_crud_channels_members_and_cleanup(self):
        rid = self.role(description='old')
        cid = self.channel()
        role = self.call('POST', f'/api/roles/{rid}', {'name': 'Renamed', 'description': 'new', 'channels': [cid, cid]})
        self.assertEqual((role['name'], role['description'], role['channels']), ('Renamed', 'new', [cid]))
        self.grant(rid, ('user', 'admin', 'user'))
        self.assertEqual(self.grant(rid)['members'], ['admin', 'user'])
        self.join_channel(cid)
        roles = self.call('GET', '/api/roles')
        self.assertEqual(next(r for r in roles if r['id'] == rid)['members'], ['admin', 'user'])
        self.call('DELETE', f'/api/roles/{rid}')
        with api.tx() as c:
            self.assertFalse(c.execute('SELECT 1 FROM role_members WHERE role_id=?', (rid,)).fetchone())
            self.assertFalse(c.execute('SELECT 1 FROM channel_roles WHERE role_id=?', (rid,)).fetchone())
        self.join_channel(cid)  # no restrictions remain

    def test_session_roles_are_current_and_is_admin_is_role_based(self):
        rid = self.role('Named admin', is_admin=True)
        self.assertFalse(self.users[0]['user']['isAdmin'])
        self.grant(rid)
        roles = self.call('GET', f'/api/session/roles?sid={self.users[0]["sid"]}')
        self.assertEqual(roles, [{'id': rid, 'name': 'Named admin', 'is_admin': True}])
        result = self.login('user')
        self.assertTrue(result['user']['isAdmin'])
        self.assertEqual(result['user']['roles'], roles)
        self.call('GET', '/api/admin/state', session=self.users[0])
        self.call('POST', '/api/roles/' + rid, {'is_admin': False})
        self.call('GET', '/api/admin/state', session=self.users[0], status=403)
        self.call('POST', '/api/admin/login', {'username': 'user', 'password': 'password'}, status=403)
        with api.tx() as c:
            c.execute("UPDATE users SET is_admin=1 WHERE id='user'")
        self.assertFalse(self.login('user')['user']['isAdmin'])

    def test_anonymous_only_unrestricted_including_broadcast(self):
        anon = api.join(api.JoinIn(mode='anon'), self.request)
        rid = self.role()
        self.join_channel(self.channel([rid]), session=anon, status=403)
        self.join_channel(self.channel(), session=anon)
        self.assertEqual(self.call('GET', f'/api/session/roles?sid={anon["sid"]}'), [])
        bid = self.channel(kind='broadcast')
        out = self.join_channel(bid, session=anon)
        self.assertTrue(out['exclusive'])
        self.assertIsNone(out['txChannelId'])
        self.assertFalse(out['talk']['talkAllowed'])
        self.assertFalse(test_penalty.claims(out['talk']['token'])['canPublish'])
        self.call('POST', f'/api/channels/{bid}/playback?sid={anon["sid"]}', {'action': 'stop'})

    def test_bindings_receive_audio_without_broadcast_role(self):
        rid = self.role()
        bid = self.channel([rid], kind='broadcast')
        cid = self.channel(bindings=[bid])
        out = self.join_channel(cid)
        binding = next(b for b in out['bindings'] if b['channelId'] == bid)
        self.assertFalse(test_penalty.claims(binding['token'])['canPublish'])
        self.call('GET', f'/api/channels/{bid}/audio?sid={self.users[0]["sid"]}')
        self.join_channel(bid, status=403)
        self.call('POST', f'/api/channels/{bid}/playback?sid={self.users[0]["sid"]}', {'action': 'stop'}, status=403)
        # Binding recipients still receive after losing a direct broadcast role.
        self.grant(rid)
        self.call('DELETE', f'/api/roles/{rid}/members', {'user_ids': ['user']})
        out = self.join_channel(cid)
        self.assertIn(bid, [b['channelId'] for b in out['bindings']])

    def test_channel_save_roles_echo_and_ignored_perms(self):
        rid = self.role()
        cid = self.channel([rid])
        saved = self.call('POST', f'/api/admin/channels/{cid}', {'perms': {'user': True}})
        self.assertEqual(saved['roleIds'], [rid])
        self.assertEqual(saved['changed'], 0)
        self.join_channel(cid, status=403)
        self.call('PATCH', f'/api/admin/channels/{cid}', {'role_ids': []})
        self.join_channel(cid)
        self.call('POST', f'/api/admin/channels/{cid}', {'role_ids': [rid, rid]})
        self.join_channel(cid, status=403)
        listing = self.call('GET', f'/api/channels?sid={self.users[0]["sid"]}')['channels']
        ch = next(ch for ch in listing if ch['id'] == cid)
        self.assertEqual(ch['roleIds'], [rid])
        self.assertFalse(ch['canEnter'])
        self.assertFalse(ch['canTransmit'])
        self.call('DELETE', f'/api/admin/channels/{cid}')
        self.assertEqual(next(r for r in self.call('GET', '/api/roles') if r['id'] == rid)['channels'], [])

    def test_role_endpoints_require_admin(self):
        rid = self.role()
        for session in (self.users[0], api.join(api.JoinIn(mode='anon'), self.request)):
            for method, path, body in (
                    ('GET', '/api/roles', None), ('POST', '/api/roles', {'name': 'Denied'}),
                    ('POST', f'/api/roles/{rid}', {'name': 'Denied'}),
                    ('DELETE', f'/api/roles/{rid}', None),
                    ('POST', f'/api/roles/{rid}/members', {'user_ids': ['user']}),
                    ('DELETE', f'/api/roles/{rid}/members', {'user_ids': ['user']})):
                self.call(method, path, body, session=session, status=403)

    def test_validation_is_atomic(self):
        rid = self.role()
        self.call('POST', '/api/roles', {'name': 'Squad'}, status=409)
        self.call('POST', '/api/roles', {'name': '  '}, status=400)
        self.call('POST', f'/api/roles/{rid}/members', {'user_ids': ['user', 'missing']}, status=404)
        self.assertEqual(next(r for r in self.call('GET', '/api/roles') if r['id'] == rid)['members'], [])
        self.call('POST', f'/api/roles/{rid}', {'channels': [self.cid, 'missing']}, status=404)
        self.call('POST', f'/api/roles/{rid}', {'name': None}, status=400)
        cid = self.channel([rid])
        self.call('POST', f'/api/admin/channels/{cid}', {'role_ids': ['missing']}, status=404)
        self.assertEqual(next(r for r in self.call('GET', '/api/roles') if r['id'] == rid)['channels'], [cid])
        self.call('POST', f'/api/admin/channels/{cid}', {'role_ids': 'bad'}, status=400)
        self.call('DELETE', '/api/roles/missing', status=404)

    def test_media_failure_rolls_back_revocation(self):
        rid = self.role()
        self.grant(rid)
        cid = self.channel([rid])
        self.join_channel(cid)
        with patch.object(api, 'lk_remove', return_value=False):
            self.call('DELETE', f'/api/roles/{rid}/members', {'user_ids': ['user']}, status=409)
        self.join_channel(cid)
        self.assertEqual(self.call('GET', f'/api/session/roles?sid={self.users[0]["sid"]}')[0]['id'], rid)

    def test_grant_retired_server_info_unchanged(self):
        for path in ('/api/admin/grant', '/api/admin/grants'):
            self.call('POST', path, {}, status=410)
        self.assertEqual(self.call('GET', '/api/server/info'),
                         dict(ok=True, name='VTR', authModes=dict(anon=True, token=True, account=True),
                              audioCacheLimitMB=200, version='1.3.1'))

    def test_migration_once_preserves_rollback_data(self):
        with sqlite3.connect(':memory:') as c:
            c.row_factory = sqlite3.Row
            c.executescript(api.SCHEMA)
            c.execute("INSERT INTO settings VALUES('admin_role_name','Custom admin')")
            c.execute("INSERT INTO users(id,name,created_at,is_admin) VALUES('legacy','Legacy',0,1)")
            c.execute("INSERT INTO channel_perms VALUES('legacy','channel',0,1,1)")
            api.migrate(c)
            roles = c.execute('SELECT * FROM roles').fetchall()
            self.assertEqual(len(roles), 1)
            self.assertEqual((roles[0]['name'], roles[0]['is_admin']), ('Custom admin', 1))
            self.assertTrue(api.is_admin_user(c, 'legacy'))
            c.execute('DELETE FROM role_members')
            api.migrate(c)
            self.assertFalse(api.is_admin_user(c, 'legacy'))
            self.assertEqual(c.execute('SELECT COUNT(*) FROM roles').fetchone()[0], 1)
            self.assertEqual(tuple(c.execute('SELECT * FROM channel_perms').fetchone()), ('legacy', 'channel', 0, 1, 1))

    def test_init_admin_token_and_password_modes_and_refusal(self):
        script = str(Path(api.__file__).resolve())
        for mode in ('token', 'password'):
            path = os.path.join(self.tmp.name, mode + '.db')
            env = dict(os.environ, VTR_DB=path, TEST_ADMIN_PASSWORD='test-password')
            args = [sys.executable, script, 'init-admin', 'first', '--role-name', 'Named ' + mode]
            args += ['--token'] if mode == 'token' else ['--password-env', 'TEST_ADMIN_PASSWORD']
            result = subprocess.run(args, env=env, input='', capture_output=True, text=True, timeout=15)
            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertNotIn('Password:', result.stderr)
            with sqlite3.connect(path) as c:
                self.assertEqual(c.execute('SELECT name,is_admin FROM roles').fetchone(), ('Named ' + mode, 1))
                self.assertEqual(c.execute('SELECT COUNT(*) FROM role_members').fetchone()[0], 1)
            again = subprocess.run(args, env=env, input='', capture_output=True, text=True, timeout=15)
            self.assertEqual(again.returncode, 1)
            self.assertIn('already exists', again.stderr)
        # Startup seeded a role even without legacy admin users: initialization must refuse.
        result = subprocess.run([sys.executable, script, 'init-admin', 'second', '--token'],
                                env=dict(os.environ, VTR_DB=api.DB_PATH), capture_output=True, text=True, timeout=15)
        self.assertEqual(result.returncode, 1)


if __name__ == '__main__':
    unittest.main()
