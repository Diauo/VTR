#!/usr/bin/env python3
"""Batch 7/7B/7C: real ASGI routes, temporary SQLite, mocked LiveKit, no network."""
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

    def test_restricted_channel_live_grant_revoke_stays_visible(self):
        rid = self.role()
        cid = self.channel([rid])
        self.join_channel(cid, status=403)
        self.grant(rid)
        self.join_channel(cid)
        self.call('POST', '/api/session/select-channel', {'sid': self.users[0]['sid'], 'channel_id': cid})
        self.call('DELETE', f'/api/roles/{rid}/members', {'user_ids': ['user']})
        self.join_channel(cid, status=403)
        state = self.call('GET', f'/api/session/channels?sid={self.users[0]["sid"]}')
        self.assertIsNone(state['txChannelId'])
        self.assertNotIn(cid, [ch['id'] for ch in state['channels']])
        listing = self.call('GET', f'/api/channels?sid={self.users[0]["sid"]}')
        channel = next(ch for ch in listing['channels'] if ch['id'] == cid)
        self.assertFalse(channel['canEnter'])
        self.assertFalse(channel['canTransmit'])
        self.assertIn(cid, [call.args[1].get('room') for call in api.lk_call.call_args_list
                            if call.args[0] == 'RemoveParticipant'])
        self.grant(rid)
        self.join_channel(cid)  # same session can regain access

    def test_admin_enters_restricted_voice_without_channel_role(self):
        rid = self.role()
        cid = self.channel([rid])
        self.join_channel(cid, session=self.admin)
        out = self.call('POST', '/api/session/select-channel',
                        {'sid': self.admin['sid'], 'channel_id': cid})
        self.assertEqual(out['txChannelId'], cid)
        self.assertTrue(out['talk']['talkAllowed'])
        self.assertTrue(test_penalty.claims(out['talk']['token'])['canPublish'])
        self.assertNotIn(rid, [r['id'] for r in self.call('GET', f'/api/session/roles?sid={self.admin["sid"]}')])

    def test_create_admin_syncs_role_and_can_select_restricted_channel(self):
        cid = self.channel([self.role()])
        uid = self.call('POST', '/api/admin/users',
                        dict(name='Created admin', password='password', is_admin=True))['id']
        session = self.login('Created admin')
        self.assertTrue(session['user']['isAdmin'])
        self.assertEqual(len(session['user']['roles']), 1)
        self.assertTrue(session['user']['roles'][0]['is_admin'])
        with api.tx() as c:
            self.assertEqual(c.execute(
                'SELECT COUNT(*) FROM role_members rm JOIN roles r ON r.id=rm.role_id '
                'WHERE rm.user_id=? AND r.is_admin=1', (uid,)).fetchone()[0], 1)
        out = self.call('POST', '/api/session/select-channel', {'sid': session['sid'], 'channel_id': cid})
        self.assertEqual(out['txChannelId'], cid)
        self.assertTrue(test_penalty.claims(out['talk']['token'])['canPublish'])

    def test_admin_flag_updates_preserve_roles_and_revoke_live_access(self):
        ordinary = self.role()
        self.grant(ordinary)
        second_admin = self.role('Second admin', is_admin=True)
        self.call('PATCH', '/api/admin/users/user', {'is_admin': True})
        roles = self.call('GET', '/api/session/roles?sid=' + self.users[0]['sid'])
        first_admin = next(r['id'] for r in roles if r['is_admin'])
        self.assertNotEqual(first_admin, second_admin)
        self.assertIn(ordinary, [r['id'] for r in roles])
        self.grant(second_admin)
        self.call('PATCH', '/api/admin/users/user', {'is_admin': True})
        self.assertEqual(self.call('GET', '/api/session/roles?sid=' + self.users[0]['sid']),
                         self.login('user')['user']['roles'])
        # A role-only administrator already in a later role must not gain the first one.
        self.call('DELETE', f'/api/roles/{first_admin}/members', {'user_ids': ['user']})
        self.call('PATCH', '/api/admin/users/user', {'is_admin': True})
        self.assertEqual({r['id'] for r in self.login('user')['user']['roles']}, {ordinary, second_admin})
        self.grant(first_admin)
        cid = self.channel([self.role('Restricted')])
        self.call('POST', '/api/session/select-channel', {'sid': self.users[0]['sid'], 'channel_id': cid})
        api.lk_call.reset_mock()
        self.call('PATCH', '/api/admin/users/user', {'is_admin': False})
        self.assertEqual([r['id'] for r in self.login('user')['user']['roles']], [ordinary])
        self.call('GET', '/api/admin/state', session=self.users[0], status=403)
        state = self.call('GET', '/api/session/channels?sid=' + self.users[0]['sid'])
        self.assertNotIn(cid, [ch['id'] for ch in state['channels']])
        self.assertIsNone(state['txChannelId'])
        self.assertIn(cid, [call.args[1]['room'] for call in api.lk_call.call_args_list
                           if call.args[0] == 'RemoveParticipant'])
        with api.tx() as c:
            self.assertEqual(c.execute(
                "SELECT COUNT(*) FROM role_members rm JOIN roles r ON r.id=rm.role_id "
                "WHERE rm.user_id='user' AND r.is_admin=1").fetchone()[0], 0)
        self.call('PATCH', '/api/admin/users/missing', {'is_admin': True}, status=404)

    def test_admin_flag_creates_role_when_none_exists(self):
        for name in (None, 'Configured admin'):
            with self.subTest(name=name), sqlite3.connect(':memory:') as c:
                c.row_factory = sqlite3.Row
                c.executescript(api.SCHEMA)
                c.execute("INSERT INTO users(id,name,created_at) VALUES('user','User',0)")
                if name:
                    c.execute("INSERT INTO settings VALUES('admin_role_name',?)", (name,))
                api.set_user_admin(c, 'user', True)
                self.assertTrue(api.is_admin_user(c, 'user'))
                self.assertEqual(api.roles_for(c, 'user')[0]['name'], name or '管理员')
                api.set_user_admin(c, 'user', True)
                self.assertEqual(c.execute('SELECT COUNT(*) FROM role_members').fetchone()[0], 1)
                api.set_user_admin(c, 'user', False)
                self.assertFalse(api.is_admin_user(c, 'user'))

    def test_admin_restricted_broadcast_keeps_exclusivity_and_receive_only(self):
        rid = self.role()
        bid = self.channel([rid], kind='broadcast')
        other_bid = self.channel([rid], kind='broadcast')
        for endpoint in ('join-channel', 'select-channel'):
            with self.subTest(endpoint=endpoint):
                self.call('POST', '/api/session/select-channel',
                          {'sid': self.admin['sid'], 'channel_id': self.cid})
                self.join_channel('second', session=self.admin)
                with api.tx() as c:
                    old_rooms = api.media_rooms(c, self.admin['sid'])
                api.lk_call.reset_mock()
                out = self.call('POST', '/api/session/' + endpoint,
                                {'sid': self.admin['sid'], 'channel_id': bid})
                self.assertTrue(out['exclusive'])
                self.assertEqual(out['channels'], [bid])
                self.assertEqual(out['txChannelId'], bid)
                self.assertEqual(out['listen'], [])
                self.assertEqual(out['bindings'], [])
                self.assertEqual(out['talk']['channelId'], bid)
                self.assertTrue(out['talk']['talkAllowed'])
                self.assertTrue(test_penalty.claims(out['talk']['token'])['canPublish'])
                removed = {call.args[1]['room'] for call in api.lk_call.call_args_list
                           if call.args[0] == 'RemoveParticipant'}
                self.assertEqual(removed, old_rooms - {bid})
                state = self.call('GET', f'/api/session/channels?sid={self.admin["sid"]}')
                self.assertTrue(state['exclusive'])
                self.assertEqual([ch['id'] for ch in state['channels']], [bid])
                broadcast = next(ch for ch in state['channels'] if ch['id'] == bid)
                self.assertTrue(broadcast['canEnter'])
                self.assertTrue(broadcast['canTransmit'])
                for cid in (self.cid, other_bid):
                    denied = self.join_channel(cid, session=self.admin, status=403)
                    self.assertEqual(denied['detail'], '广播频道独占，请先退出')
                switched = self.call('POST', '/api/session/select-channel',
                                     {'sid': self.admin['sid'], 'channel_id': other_bid})
                self.assertEqual(switched['channels'], [other_bid])
                self.assertTrue(switched['exclusive'])
                switched = self.call('POST', '/api/session/select-channel',
                                     {'sid': self.admin['sid'], 'channel_id': self.cid})
                self.assertEqual(switched['channels'], [self.cid])
                self.assertFalse(switched['exclusive'])

    def test_channel_catalog_and_session_memberships_are_separate(self):
        rid = self.role()
        restricted = {self.channel([rid]), self.channel([rid], kind='broadcast')}
        anon = api.join(api.JoinIn(mode='anon', device='02:00:00:00:FA:01', hwid='TEST-ROLES-01'), self.request)
        with api.tx() as c:
            expected = {ch['id'] for ch in c.execute('SELECT id FROM channels')}
        for session in (self.admin, self.users[0], anon):
            is_admin = session == self.admin
            login = self.login('admin' if is_admin else 'user') if session['user'] else anon
            my_roles = {r['id'] for r in self.call('GET', f'/api/session/roles?sid={session["sid"]}')}
            state = self.call('GET', f'/api/channels?sid={session["sid"]}')
            lists = [login['channels'], state['channels']]
            for channels in lists:
                with self.subTest(sid=session['sid'], channels=channels):
                    self.assertEqual({ch['id'] for ch in channels}, expected)
                    self.assertEqual(len(channels), len(expected))
                    for ch in channels:
                        # 广播必须有准入角色；普通频道无角色限制时人人可进
                        role_ids = set(ch.get('roleIds') or [])
                        allowed = is_admin or (ch['kind'] == 'voice' and not role_ids) or bool(my_roles & role_ids)
                        self.assertIs(ch['canEnter'], allowed, (ch['name'], ch['kind'], role_ids))
                        self.assertIs(ch['canTransmit'], allowed)
            state = self.call('GET', f'/api/session/channels?sid={session["sid"]}')
            self.assertFalse(state['exclusive'])
            self.assertEqual([ch['id'] for ch in state['channels']], [self.cid] if session == self.users[0] else [])
            for ch in state['channels']:
                self.assertIsNotNone(ch['joinedAt'])
                self.assertTrue(ch['canEnter'])
                self.assertTrue(ch['canTransmit'])

    def test_denied_select_and_join_have_fixed_reason_and_preserve_membership(self):
        rid = self.role()
        channels = [self.channel([rid]), self.channel([rid], kind='broadcast')]
        anon = api.join(api.JoinIn(mode='anon', device='02:00:00:00:FA:02', hwid='TEST-ROLES-02'), self.request)
        self.select(anon)
        for session in (self.users[0], anon):
            with api.tx() as c:
                before = api.session_state(c, api.reload_session(c, session['sid']))
            for cid in channels:
                for endpoint in ('select-channel', 'join-channel'):
                    with self.subTest(sid=session['sid'], cid=cid, endpoint=endpoint):
                        denied = self.call('POST', '/api/session/' + endpoint,
                                           {'sid': session['sid'], 'channel_id': cid}, status=403)
                        self.assertEqual(denied, {'detail': '无权进入该频道'})
                        with api.tx() as c:
                            self.assertEqual(api.session_state(c, api.reload_session(c, session['sid'])), before)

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
        self.assertTrue(all(ch['canEnter'] and ch['canTransmit'] for ch in state['channels']
                            if ch['id'] in (first, second)))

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
            # users 表已无 is_admin 列：管理员身份只能来自角色，不存在旁路字段。
            self.assertNotIn('is_admin', [r['name'] for r in c.execute('PRAGMA table_info(users)')])
        self.assertFalse(self.login('user')['user']['isAdmin'])

    def test_anonymous_cannot_enter_any_broadcast(self):
        anon = api.join(api.JoinIn(mode='anon', device='02:00:00:00:FA:03', hwid='TEST-ROLES-03'), self.request)
        rid = self.role()
        self.join_channel(self.channel([rid]), session=anon, status=403)
        self.join_channel(self.channel(), session=anon)
        self.assertEqual(self.call('GET', f'/api/session/roles?sid={anon["sid"]}'), [])
        bid = self.channel(kind='broadcast')
        denied = self.join_channel(bid, session=anon, status=403)
        self.assertEqual(denied['detail'], '无权进入该频道')
        self.call('POST', f'/api/channels/{bid}/playback?sid={anon["sid"]}', {'action': 'stop'}, status=403)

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

    def test_channel_editor_updates_kind_and_preserves_live_room(self):
        cid = self.channel(description='before', soft_limit=5)
        rid = self.role('Editor')
        self.grant(rid)
        self.call('PATCH', f'/api/admin/channels/{cid}',
                  {'name': 'Edited', 'kind': 'broadcast', 'role_ids': [rid],
                   'description': 'after', 'soft_limit': 12})
        row = next(ch for ch in self.call('GET', f'/api/channels?sid={self.admin["sid"]}')['channels'] if ch['id'] == cid)
        self.assertEqual((row['name'], row['kind'], row['description'], row['softLimit']),
                         ('Edited', 'broadcast', 'after', 12))
        self.call('PATCH', f'/api/admin/channels/{cid}', {'kind': 'invalid'}, status=400)
        self.call('PATCH', f'/api/admin/channels/{cid}', {'kind': 'broadcast', 'bindings': ['main']}, status=400)
        self.join_channel(cid)
        self.call('PATCH', f'/api/admin/channels/{cid}', {'kind': 'voice'}, status=409)
        self.call('POST', '/api/session/leave-channel', {'sid': self.users[0]['sid'], 'channel_id': cid})
        self.call('PATCH', f'/api/admin/channels/{cid}', {'kind': 'voice'})

    def test_role_endpoints_require_admin(self):
        rid = self.role()
        for session in (self.users[0], api.join(api.JoinIn(mode='anon', device='02:00:00:00:FA:04', hwid='TEST-ROLES-04'), self.request)):
            for method, path, body in (
                    ('GET', '/api/roles', None), ('POST', '/api/roles', {'name': 'Denied'}),
                    ('POST', f'/api/roles/{rid}', {'name': 'Denied'}),
                    ('DELETE', f'/api/roles/{rid}', None),
                    ('POST', f'/api/roles/{rid}/members', {'user_ids': ['user']}),
                    ('DELETE', f'/api/roles/{rid}/members', {'user_ids': ['user']}),
                    ('POST', '/api/admin/users', {'name': 'Denied', 'is_admin': True}),
                    ('PATCH', '/api/admin/users/user', {'is_admin': True})):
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
            # 模拟旧库：先加回历史列，写入遗留标记，再执行迁移。
            c.execute("ALTER TABLE users ADD COLUMN is_admin INTEGER NOT NULL DEFAULT 0")
            c.execute("INSERT INTO users(id,name,created_at,is_admin) VALUES('legacy','Legacy',0,1)")
            c.execute("INSERT INTO channel_perms VALUES('legacy','channel',0,1,1)")
            api.migrate(c)
            roles = c.execute('SELECT * FROM roles').fetchall()
            self.assertEqual(len(roles), 1)
            self.assertEqual((roles[0]['name'], roles[0]['is_admin']), ('Custom admin', 1))
            self.assertTrue(api.is_admin_user(c, 'legacy'))
            self.assertNotIn('is_admin', [r['name'] for r in c.execute('PRAGMA table_info(users)')])
            c.execute('DELETE FROM role_members')
            api.migrate(c)
            self.assertFalse(api.is_admin_user(c, 'legacy'))
            self.assertEqual(c.execute('SELECT COUNT(*) FROM roles').fetchone()[0], 1)
            self.assertEqual(tuple(c.execute('SELECT * FROM channel_perms').fetchone()), ('legacy', 'channel', 0, 1, 1))

    def test_legacy_flag_never_grants_admin_once_roles_exist(self):
        """角色体系已启用时，遗留 is_admin 字段是过期数据，不得据此补发权限。"""
        with sqlite3.connect(':memory:') as c:
            c.row_factory = sqlite3.Row
            c.executescript(api.SCHEMA)
            c.execute("ALTER TABLE users ADD COLUMN is_admin INTEGER NOT NULL DEFAULT 0")
            # 真实管理员：靠角色
            c.execute("INSERT INTO users(id,name,created_at) VALUES('real','Real',0)")
            rid = 'admin-role'
            c.execute("INSERT INTO roles(id,name,is_admin,created_at) VALUES(?,?,1,0)", (rid, '系统管理员'))
            c.execute("INSERT INTO role_members VALUES(?, 'real')", (rid,))
            # 遗留标记撒谎的账号：users.is_admin=1 但没有任何管理员角色
            c.execute("INSERT INTO users(id,name,created_at,is_admin) VALUES('stale','Stale',0,1)")
            api.migrate(c)
            self.assertTrue(api.is_admin_user(c, 'real'))
            self.assertFalse(api.is_admin_user(c, 'stale'))
            self.assertNotIn('is_admin', [r['name'] for r in c.execute('PRAGMA table_info(users)')])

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
