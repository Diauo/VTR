"""JSON-lines HTTP transport into real ASGI routes, isolated SQLite and mocked media."""
import json
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / 'server'))
import test_roles
import vtr_control as api

fixture = test_roles.RolesTests()
fixture.setUp()
try:
    with api.tx() as c:
        c.execute("INSERT INTO users(id,name,created_at) VALUES('user2','user2',?)", (api.now(),))
        c.execute("INSERT INTO credentials(user_id,kind,secret,created_at,expires_at) "
          "VALUES('user2','password',?,?,NULL)", (api.hash_password('password'), api.now()))
        # Media is mocked; online identities still come from the real admin snapshot.
        c.execute("UPDATE sessions SET callsign='同名成员' WHERE user_id='user'")
    api.join(api.JoinIn(mode='account', username='user2', password='password', callsign='同名成员'), fixture.request)
    for line in sys.stdin:
        request = json.loads(line)
        request['headers']['content-type'] = 'application/json'
        code, _, data = test_roles.asgi_request(request['method'], request['path'],
                                               (request.get('body') or '').encode(), request['headers'])
        print(json.dumps({'status': code, 'body': data.decode()}), flush=True)
finally:
    fixture.doCleanups()
