#!/usr/bin/env python3
"""Batch 1 acceptance; only the isolated 49061 / vtr-test.db instance."""
import json
import os
import sqlite3
import subprocess
import sys
import time
import urllib.error
import urllib.request

BASE = os.environ.get('VTR_BASE', 'http://127.0.0.1:49061')
DB = os.environ.get('VTR_TEST_DB', '/var/lib/vtr/vtr-test.db')
assert BASE == 'http://127.0.0.1:49061', 'Use only the isolated test instance'


def call(path, body=None, method=None, sid=None, raw=None):
    data = raw if raw is not None else json.dumps(body).encode() if body is not None else None
    req = urllib.request.Request(BASE + path, data=data, method=method or ('POST' if data is not None else 'GET'))
    req.add_header('Content-Type', 'application/json')
    if sid:
        req.add_header('x-vtr-admin', sid)
    try:
        with urllib.request.urlopen(req, timeout=10) as r:
            return r.status, json.loads(r.read())
    except urllib.error.HTTPError as e:
        return e.code, json.loads(e.read())


def check(condition, label):
    assert condition, label
    print('PASS ' + label)


def sql(statement, args=()):
    with sqlite3.connect(DB) as c:
        return c.execute(statement, args).fetchall()


def main():
    status, info = call('/api/server/info')
    check(status == 200 and {'ok', 'name', 'authModes', 'audioCacheLimitMB', 'version'} <= info.keys(), 'T01 public server info')
    check(info['authModes'] == dict(anon=True, token=True, account=True), 'three auth modes')
    status, admin = call('/api/session/join', dict(mode='account', username=os.environ.get('VTR_ADMIN_USER', 'test-admin'), password=os.environ.get('VTR_ADMIN_PASSWORD', 'test-admin-99')))
    check(status == 200 and admin['user']['isAdmin'] and admin['authModes'] == info['authModes'] and admin['serverName'] == info['name'], 'T02 administrator normal login')
    a = admin['sid']
    name = 'batch1-' + str(time.time_ns())
    _, user = call('/api/admin/users', dict(name=name, password='batch1-password', token=name), sid=a)
    _, ordinary = call('/api/session/join', dict(mode='account', username=name, password='batch1-password'))
    _, anon = call('/api/session/join', dict(mode='anon', callsign=name, device=f'02:00:00:00:{name[-2:]}:AA', hwid='TEST-ADMIN-'+name))
    check(ordinary['user']['isAdmin'] is False and anon['user'] is not None
          and anon['user']['kind'] == 'temp' and anon['user']['isAdmin'] is False,
          'T03 ordinary and anonymous identities')
    _, channel = call('/api/admin/channels', dict(name=name, kind='broadcast'), sid=a)
    cid = channel['id']
    sql('INSERT OR REPLACE INTO sys_perms VALUES(?,?)', (user['id'], 'member.kick'))
    sql('INSERT OR REPLACE INTO channel_perms VALUES(?,?,?,?,?)', (user['id'], cid, 1, 1, 1))
    routes = [
        ('GET', '/api/admin/state', None),
        ('POST', '/api/admin/channels', dict(name='denied')),
        ('PATCH', '/api/admin/channels/' + cid, dict(name='denied')),
        ('POST', '/api/admin/channels/' + cid, dict(name='denied')),
        ('POST', '/api/admin/grant', {}),
        ('DELETE', '/api/admin/channels/' + cid, None),
        ('POST', '/api/admin/users', dict(name='denied')),
        ('PATCH', '/api/admin/users/' + user['id'], dict(is_admin=True)),
        ('POST', '/api/admin/grants?cid=' + cid, dict(user_id=user['id'], listen=True)),
        ('POST', '/api/admin/kick', dict(sid=ordinary['sid'], target=anon['identity'])),
        ('POST', '/api/admin/mute', dict(sid=ordinary['sid'], target=anon['identity'], channel_id=cid)),
        ('POST', '/api/admin/move', dict(sid=ordinary['sid'], target=anon['identity'], to_channel=cid)),
        ('POST', '/api/admin/channel-order', dict(sid='', kind='voice', ids=[])),
    ]
    from vtr_control import app
    enumerated = {(method, path.split('?')[0].replace(cid, '{cid}').replace(user['id'], '{uid}'))
                  for method, path, _ in routes}
    actual = {(method, route.path) for route in app.routes if route.path.startswith('/api/admin/')
              and route.path != '/api/admin/login' for method in route.methods}
    check(actual == enumerated, 'every management route explicitly enumerated')
    for who in (ordinary, anon):
        for method, path, body in routes:
            payload = dict(body, sid=who['sid']) if body and 'sid' in body else body
            status, _ = call(path, payload, method, who['sid'])
            check(status == 403, 'T34 ' + method + ' ' + path + ' denied')
    status, _ = call('/api/admin/login', dict(password=os.environ.get('VTR_ADMIN_PASSWORD', 'test-admin-99')))
    check(status == 410, 'T34 shared password retired')
    status, _ = call('/api/admin/login', dict(username=name, password='batch1-password'))
    check(status == 403, 'ordinary account adapter denied')
    for mode in ('anon', 'token', 'account'):
        sql('UPDATE settings SET v=? WHERE k=?', ('0', 'allow_' + mode))
        try:
            status, _ = call('/api/session/join', dict(mode=mode, token=name, username=name, password='batch1-password'))
            check(status == 403, 'T34 disabled ' + mode)
        finally:
            sql('UPDATE settings SET v=? WHERE k=?', ('1', 'allow_' + mode))
    for who in (ordinary, anon):
        status, _ = call(f'/api/channels/{cid}/audio?sid={who["sid"]}&name=test.wav', raw=b'audio')
        check(status == 403, 'T24 ordinary upload denied')
        status, _ = call(f'/api/channels/{cid}/audio/missing?sid={who["sid"]}', method='DELETE')
        check(status == 403, 'T24 ordinary delete denied')
    status, asset = call(f'/api/channels/{cid}/audio?sid={a}&name=test.wav', raw=b'audio')
    check(status == 200, 'T24 admin uploads outside broadcast')
    check(call(f'/api/channels/{cid}/audio/{asset["id"]}?sid={a}', method='DELETE')[0] == 200, 'T24 admin deletes outside broadcast')
    status, state = call('/api/admin/state', sid=a)
    check(status == 200, 'T34 admin state readable')
    check(all('is_admin' not in u for u in state.get('users', [])),
          'T34 user records expose no legacy is_admin field')
    legacy = name + '-legacy'
    sql('INSERT INTO admin_sessions(sid,expires,user_id) VALUES(?,?,?)', (legacy, time.time() + 300, admin['user']['id']))
    check(call('/api/admin/state', sid=legacy)[0] == 200, 'mapped legacy session compatibility')
    sql('UPDATE admin_sessions SET user_id=NULL WHERE sid=?', (legacy,))
    check(call('/api/admin/state', sid=legacy)[0] == 403, 'unmapped legacy session denied')
    result = subprocess.run([sys.executable, os.path.join(os.path.dirname(os.path.abspath(__file__)), 'vtr_control.py'), 'init-admin', name], env=dict(os.environ, VTR_DB=DB), capture_output=True, text=True)
    check(result.returncode != 0 and 'already exists' in result.stderr, 'T34 init-admin refuses second initialization')
    call('/api/admin/channels/' + cid, method='DELETE', sid=a)


if __name__ == '__main__':
    main()
