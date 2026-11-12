#!/usr/bin/env python3
"""临时用户 / 转正 / presence 的端到端测试（隔离数据库，mock LiveKit）。"""
import unittest
from unittest.mock import patch

import vtr_control as api
from fastapi import HTTPException
from starlette.requests import Request
from test_penalty import PenaltyTests


class IdentityTests(unittest.TestCase):
    setUp = PenaltyTests.setUp
    login = PenaltyTests.login
    select = PenaltyTests.select
    unauthorized = PenaltyTests.unauthorized

    def claim(self, mac="02:00:00:00:AA:BB", hwid="IDS-1", callsign="访客"):
        return api.device_claim(api.DeviceClaimIn(callsign=callsign, device=mac, hwid=hwid), self.request)

    def test_claim_creates_temp_user_and_rolls_token(self):
        first = self.claim()
        self.assertEqual(first["kind"], "temp")
        self.assertTrue(first["token"].startswith("vtr-"))
        self.assertGreater(first["tokenExpiresAt"], api.now())
        with api.tx() as c:
            row = c.execute("SELECT kind FROM users WHERE id=?", (first["userId"],)).fetchone()
            self.assertEqual(row["kind"], "temp")
        # 同一指纹再次接入：同一个用户、新 token、续期
        second = self.claim(callsign="改名了")
        self.assertEqual(second["userId"], first["userId"])
        self.assertNotEqual(second["token"], first["token"])
        # 旧 token 已被替换
        with self.assertRaises(HTTPException):
            api.join(api.JoinIn(mode="token", token=first["token"]), self.request)

    def test_temp_user_joins_and_promotes_keeping_roles(self):
        claim = self.claim()
        with api.tx() as c:
            rid = api.new_id()
            c.execute("INSERT INTO roles(id,name,is_admin,created_at) VALUES(?,?,0,?)",
                      (rid, "客座", api.now()))
            c.execute("INSERT INTO role_members VALUES(?,?)", (rid, claim["userId"]))
        joined = api.join(api.JoinIn(mode="token", token=claim["token"], callsign="访客"),
                          self.request)
        self.assertEqual(joined["user"]["kind"], "temp")
        self.assertEqual([r["id"] for r in joined["user"]["roles"]], [rid])
        out = api.promote_account(api.PromoteIn(token=claim["token"], username="正式甲",
                                                password="secret123"), self.request)
        self.assertEqual(out["kind"], "permanent")
        self.assertEqual(out["userId"], claim["userId"])
        with api.tx() as c:
            self.assertEqual(c.execute("SELECT kind FROM users WHERE id=?",
                                       (claim["userId"],)).fetchone()["kind"], "permanent")
            self.assertTrue(c.execute("SELECT 1 FROM role_members WHERE role_id=? AND user_id=?",
                                      (rid, claim["userId"])).fetchone())
            self.assertIsNone(c.execute("SELECT expires_at FROM credentials WHERE user_id=? "
                                        "AND kind='token'", (claim["userId"],)).fetchone()["expires_at"])
            self.assertIsNotNone(c.execute("SELECT 1 FROM credentials WHERE user_id=? "
                                           "AND kind='password'", (claim["userId"],)).fetchone())
        # 转正后可用账号密码登录，且仍是同一个 user_id
        again = api.join(api.JoinIn(mode="account", username="正式甲", password="secret123"),
                         self.request)
        self.assertEqual(again["user"]["id"], claim["userId"])

    def test_promote_by_session_and_change_password(self):
        claim = self.claim(mac="02:00:00:00:AA:EF", hwid="IDS-4", callsign="窗口用户")
        joined = api.join(api.JoinIn(mode="token", token=claim["token"], callsign="窗口用户"),
                          self.request)
        out = api.promote_account(api.PromoteIn(sid=joined["sid"], username="窗口正式",
                                                password="secret123"), self.request)
        self.assertEqual(out["userId"], claim["userId"])
        self.assertEqual(out["kind"], "permanent")
        # 临时账号不能改密码
        temp = self.claim(mac="02:00:00:00:AA:F0", hwid="IDS-5", callsign="临时改密")
        tj = api.join(api.JoinIn(mode="token", token=temp["token"], callsign="临时改密"), self.request)
        with self.assertRaises(HTTPException) as err:
            api.change_password(api.PasswordIn(sid=tj["sid"], old_password="x", new_password="secret123"),
                                self.request)
        self.assertEqual(err.exception.status_code, 409)
        # 当前密码不对 → 403
        with self.assertRaises(HTTPException) as err:
            api.change_password(api.PasswordIn(sid=joined["sid"], old_password="wrong",
                                               new_password="secret456"), self.request)
        self.assertEqual(err.exception.status_code, 403)
        # 新密码太短 → 400
        with self.assertRaises(HTTPException) as err:
            api.change_password(api.PasswordIn(sid=joined["sid"], old_password="secret123",
                                               new_password="123"), self.request)
        self.assertEqual(err.exception.status_code, 400)
        api.change_password(api.PasswordIn(sid=joined["sid"], old_password="secret123",
                                           new_password="secret456"), self.request)
        with self.assertRaises(HTTPException):
            api.join(api.JoinIn(mode="account", username="窗口正式", password="secret123"), self.request)
        again = api.join(api.JoinIn(mode="account", username="窗口正式", password="secret456"),
                         self.request)
        self.assertEqual(again["user"]["id"], claim["userId"])

    def test_promoted_device_starts_a_fresh_temp_identity(self):
        fp = dict(device="02:00:00:00:AB:01", hwid="IDS-PROMOTE-1")
        claim = api.device_claim(api.DeviceClaimIn(callsign="待转正", **fp), self.request)
        joined = api.join(api.JoinIn(mode="token", token=claim["token"], callsign="待转正", **fp),
                          self.request)
        api.promote_account(api.PromoteIn(sid=joined["sid"], username="已转正", password="secret123"),
                            self.request)
        # 转正后同一台机器再匿名：应得到一个新的临时身份，而不是继承正式账号
        again = api.join(api.JoinIn(mode="anon", callsign="路人", **fp), self.request)
        self.assertEqual(again["user"]["kind"], "temp")
        self.assertNotEqual(again["user"]["id"], claim["userId"])
        self.assertEqual(again["user"]["roles"], [])
        # 指纹关联仍可查：历史表保留「这台机器曾经是已转正」
        with api.tx() as c:
            rows = c.execute("SELECT user_id FROM device_history WHERE user_id=?", (claim["userId"],)).fetchall()
            self.assertEqual(len(rows), 1)
            self.assertFalse(c.execute("SELECT 1 FROM user_devices WHERE user_id=?",
                                       (claim["userId"],)).fetchone())
        # 令牌登录仍然指向正式账号（身份来自令牌，不来自指纹）
        back = api.join(api.JoinIn(mode="token", token=claim["token"], callsign="已转正", **fp),
                        self.request)
        self.assertEqual(back["user"]["id"], claim["userId"])
        self.assertEqual(back["user"]["kind"], "permanent")
        # 管理员仍能按账号查到这台机器的指纹（历史绑定参与查询）
        with api.tx() as c:
            self.assertEqual(len(api.user_devices_for(c, claim["userId"])), 1)
            self.assertEqual(len(api.user_devices_for(c, again["user"]["id"])), 1)

    def test_username_is_unique_but_callsign_is_not(self):
        a = self.claim(mac="02:00:00:00:C1:01", hwid="IDS-UNIQ-1", callsign="甲")
        ja = api.join(api.JoinIn(mode="token", token=a["token"], callsign="甲"), self.request)
        api.promote_account(api.PromoteIn(sid=ja["sid"], username="唯一的甲", password="secret123"),
                            self.request)
        # 另一个临时账号用同名转正 → 409，且保持临时身份
        b = self.claim(mac="02:00:00:00:C1:02", hwid="IDS-UNIQ-2", callsign="唯一的甲")
        jb = api.join(api.JoinIn(mode="token", token=b["token"], callsign="唯一的甲"), self.request)
        with self.assertRaises(HTTPException) as e:
            api.promote_account(api.PromoteIn(sid=jb["sid"], username="唯一的甲",
                                              password="secret456"), self.request)
        self.assertEqual(e.exception.status_code, 409)
        with api.tx() as c:
            self.assertEqual(c.execute("SELECT kind FROM users WHERE id=?",
                                       (b["userId"],)).fetchone()["kind"], "temp")
            self.assertTrue(api.username_taken(c, "唯一的甲"))
            self.assertFalse(api.username_taken(c, "唯一的甲", a["userId"]))
            self.assertFalse(api.username_taken(c, "随便一个临时呼号"))
        # 原账号仍能正常登录；呼号重名不影响
        back = api.join(api.JoinIn(mode="account", username="唯一的甲", password="secret123",
                                   callsign="甲"), self.request)
        self.assertEqual(back["user"]["id"], a["userId"])
        other = api.join(api.JoinIn(mode="token", token=b["token"], callsign="甲"), self.request)
        self.assertEqual(other["callsign"], "甲")
        # 管理员后台建同名正式账号 → 409
        admin = api.join(api.JoinIn(mode="account", username="admin", password="password"),
                         self.request)
        req = Request({'type': 'http', 'method': 'POST', 'path': '/api/admin/users',
                       'headers': [(b'x-vtr-admin', admin["sid"].encode())],
                       'client': ('127.0.0.1', 1234), 'scheme': 'http',
                       'server': ('127.0.0.1', 49061), 'query_string': b''})
        with self.assertRaises(HTTPException) as e2:
            api.admin_create_user(api.UserCreateIn(name="唯一的甲"), req)
        self.assertEqual(e2.exception.status_code, 409)

    def test_temp_user_cannot_be_admin(self):
        claim = self.claim()
        rid = self.role_admin = None
        with api.tx() as c:
            rid = c.execute("SELECT id FROM roles WHERE is_admin=1").fetchone()["id"]
        with api.tx() as c:
            with self.assertRaises(HTTPException):
                api.set_user_admin(c, claim["userId"], True)
        body = api.RoleMembersIn(user_ids=[claim["userId"]])
        with self.assertRaises(HTTPException):
            api.add_role_members(rid, body, self.request)

    def test_presence_is_software_layer(self):
        claim = self.claim(mac="02:00:00:00:AA:CC", hwid="IDS-2", callsign="在场者")
        joined = api.join(api.JoinIn(mode="token", token=claim["token"], callsign="在场者"),
                          self.request)
        sid = joined["sid"]
        api.select_channel(api.SelectIn(sid=sid, channel_id=self.cid))
        pres = api.presence(self.admin["sid"])["users"]
        me = next(u for u in pres if u["userId"] == claim["userId"])
        self.assertTrue(me["online"])
        self.assertEqual(me["state"], "transmitting")
        self.assertEqual(me["channels"], [self.cid])
        self.assertEqual(me["kind"], "temp")
        # 离线用户在名单里但标记 offline
        api.leave(api.LeaveIn(sid=sid))
        pres = api.presence(self.admin["sid"])["users"]
        self.assertFalse(next(u for u in pres if u["userId"] == claim["userId"])["online"])

    def test_broadcast_requires_role_and_anonymous_denied(self):
        with api.tx() as c:
            bid = c.execute("SELECT id FROM channels WHERE kind='broadcast'").fetchone()["id"]
            admin_role = c.execute("SELECT id FROM roles WHERE is_admin=1").fetchone()["id"]
        # 广播必须有准入角色：清空会被自动回填
        with api.tx() as c:
            api.set_channel_roles(c, bid, [])
            self.assertEqual(api.channel_role_ids(c, bid), [admin_role])
        # 匿名不能进广播
        anon = self.claim(mac="02:00:00:00:AA:DD", hwid="IDS-3", callsign="路人")
        anon_join = api.join(api.JoinIn(mode="token", token=anon["token"], callsign="路人"),
                             self.request)
        with self.assertRaises(HTTPException):
            api.join_channel(api.ChannelRefIn(sid=anon_join["sid"], channel_id=bid))
        # 有角色的临时用户可以进（客座场景）
        with api.tx() as c:
            rid = api.new_id()
            c.execute("INSERT INTO roles(id,name,is_admin,created_at) VALUES(?,?,0,?)",
                      (rid, "客座", api.now()))
            c.execute("INSERT INTO role_members VALUES(?,?)", (rid, anon["userId"]))
            c.execute("INSERT INTO channel_roles VALUES(?,?)", (bid, rid))
        out = api.join_channel(api.ChannelRefIn(sid=anon_join["sid"], channel_id=bid))
        self.assertTrue(out["exclusive"])
        self.assertEqual(out["txChannelId"], bid)
        self.assertTrue(out["talk"]["talkAllowed"])


if __name__ == "__main__":
    unittest.main()
