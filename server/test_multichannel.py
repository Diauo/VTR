#!/usr/bin/env python3
"""多频道收听端到端测试。

模型：一个会话可同时加入多个频道收听，但只有一个发射频道。
覆盖 /api/session/join-channel、/leave-channel、/channels、旧 select-channel 兼容、
绑定广播聚合、静音与发射权、管理端 move/kick/删除频道。
"""
import base64
import json
import os
import sqlite3
import time
import urllib.error
import urllib.request

BASE = os.environ.get("VTR_BASE", "http://127.0.0.1:49061")
ADMIN_PW = os.environ.get("VTR_ADMIN_PASSWORD", "test-admin-99")
DB = os.environ.get("VTR_TEST_DB", "/var/lib/vtr/vtr-test.db")
LK = "http://127.0.0.1:49031/livekit"
RUN = str(int(time.time()))[-6:]
fails = []


def call(path, body=None, method=None, headers=None):
    data = json.dumps(body).encode() if body is not None else None
    req = urllib.request.Request(BASE + path, data=data,
                                 method=method or ("POST" if data else "GET"))
    req.add_header("Content-Type", "application/json")
    for k, v in (headers or {}).items():
        req.add_header(k, v)
    try:
        with urllib.request.urlopen(req, timeout=10) as r:
            raw = r.read()
            return r.status, (json.loads(raw) if raw else {})
    except urllib.error.HTTPError as e:
        raw = e.read()
        try:
            return e.code, json.loads(raw or b"{}")
        except Exception:
            return e.code, {}


def check(name, cond, detail: object = ""):
    print(("PASS " if cond else "FAIL ") + name + ("" if cond else f"  <- {detail}"))
    if not cond:
        fails.append(name)


def claims(tok):
    p = tok.split(".")[1]
    p += "=" * (-len(p) % 4)
    return json.loads(base64.urlsafe_b64decode(p))


def lk_validate(tok):
    req = urllib.request.Request(LK + "/rtc/validate", data=b"{}", method="POST")
    req.add_header("Authorization", "Bearer " + tok)
    req.add_header("Content-Type", "application/json")
    try:
        with urllib.request.urlopen(req, timeout=10) as r:
            return r.status
    except urllib.error.HTTPError as e:
        return e.code


def db_rows(sql, args=()):
    con = sqlite3.connect(f"file:{DB}?mode=ro", uri=True, timeout=5)
    try:
        return con.execute(sql, args).fetchall()
    finally:
        con.close()


def ids(recipe, key):
    return [x["channelId"] for x in recipe.get(key) or []]


# ---------------------------------------------------------------- 准备
st, adm = call("/api/session/join", {"mode": "account", "username": os.environ.get("VTR_ADMIN_USER", "test-admin"), "password": ADMIN_PW})
check("管理员登录", st == 200 and adm.get("sid"), (st, adm))
ah = {"x-vtr-admin": adm.get("sid", "")}

st, u = call("/api/admin/users", {"name": f"多频测试{RUN}", "token": f"tok-mc-{RUN}"}, headers=ah)
check("建用户", st == 200 and u.get("id"), (st, u))
uid = u.get("id")

st, role = call("/api/roles", {"name": f"频道角色{RUN}"}, headers=ah)
check("建角色", st == 200, (st, role))
rid = role["id"]
st, _ = call(f"/api/roles/{rid}/members", {"user_ids": [uid]}, headers=ah)
check("授予角色", st == 200, st)
made = []


def new_channel(name, kind, access="restricted", bindings=None):
    st, r = call("/api/admin/channels",
                 {"name": name, "kind": kind, "access": access, "bindings": bindings or [],
                  "role_ids": [rid] if (access == "restricted" or kind == "broadcast") else []},
                 headers=ah)
    if st == 200:
        made.append(r["id"])
    return r.get("id") if st == 200 else None


v1 = new_channel(f"绿队{RUN}", "voice")
v2 = new_channel(f"指挥{RUN}", "voice")
b1 = new_channel(f"全体广播{RUN}", "broadcast", "public")
b2 = new_channel(f"后勤广播{RUN}", "broadcast", "restricted")
check("建 2 通话 + 2 广播频道", all([v1, v2, b1, b2]), (v1, v2, b1, b2))

# 绿队绑 b1，指挥绑 b2
st, _ = call("/api/admin/channels/" + v1, {"bindings": [b1]}, method="PATCH", headers=ah)
st2, _ = call("/api/admin/channels/" + v2, {"bindings": [b2]}, method="PATCH", headers=ah)
check("绑定两个广播", st == 200 and st2 == 200, (st, st2))

st, j = call("/api/session/join", {"mode": "token", "token": f"tok-mc-{RUN}", "callsign": "多频·甲"})
check("用户登录", st == 200 and j.get("sid"), (st, j))
sid = j.get("sid")
ident = j.get("identity")

try:
    # ------------------------------------------------------------ 基础模型
    st, s0 = call(f"/api/session/channels?sid={sid}")
    check("初始无已加入频道、无发射",
          st == 200 and s0["channels"] == []
          and s0["txChannelId"] is None,
          (st, s0))

    st, r1 = call("/api/session/join-channel", {"sid": sid, "channel_id": v1})
    check("join-channel 成功", st == 200 and r1.get("ok"), (st, r1))
    check("join-channel 不设发射频道", r1.get("talk") is None and r1.get("txChannelId") is None,
          r1.get("talk"))
    check("join-channel 返回只收凭证",
          ids(r1, "listen") == [v1]
          and claims(r1["listen"][0]["token"])["video"]["canPublish"] is False,
          r1.get("listen"))
    st, r1b = call("/api/session/join-channel", {"sid": sid, "channel_id": v1})
    check("join-channel 幂等",
          st == 200 and r1b.get("already") is True and len(r1b.get("channels") or []) == 1, r1b)

    st, r2 = call("/api/session/select-channel", {"sid": sid, "channel_id": v2})
    check("select-channel 设为发射频道",
          st == 200 and r2["talk"]["channelId"] == v2 and r2["talk"]["talkAllowed"] is True,
          (st, r2.get("talk")))
    check("select-channel 不丢已有成员", set(r2["channels"]) == {v1, v2}, r2.get("channels"))
    check("旧配方字段仍在", "talk" in r2 and "bindings" in r2
          and set(r2["talk"]) >= {"channelId", "name", "talkAllowed", "token"}, list(r2))
    check("另一频道以只收身份出现",
          ids(r2, "listen") == [v1] and claims(r2["listen"][0]["token"])["video"]["canPublish"] is False,
          r2.get("listen"))
    talk_claims = claims(r2["talk"]["token"])
    check("发射 token 指向发射频道且可发布",
          talk_claims["video"]["room"] == v2 and talk_claims["video"]["canPublish"] is True,
          talk_claims.get("video"))
    check("LiveKit 接受发射 token", lk_validate(r2["talk"]["token"]) == 200, "")
    check("LiveKit 接受收听 token", lk_validate(r2["listen"][0]["token"]) == 200, "")

    # ------------------------------------------------------------ 广播独占
    st, r3 = call("/api/session/join-channel", {"sid": sid, "channel_id": b1})
    check("加入广播频道即独占：只剩该广播",
          st == 200 and r3["channels"] == [b1] and r3["txChannelId"] == b1
          and r3["exclusive"] is True, r3)
    check("广播独占配方没有其它频道与绑定",
          r3["listen"] == [] and r3["bindings"] == []
          and r3["talk"]["channelId"] == b1, r3)
    st, ex1 = call("/api/session/join-channel", {"sid": sid, "channel_id": v1})
    check("广播独占期间右键加入普通频道 403", st == 403, (st, ex1))
    st, ex2 = call("/api/session/select-channel", {"sid": sid, "channel_id": v2})
    check("广播中双击普通频道：自动退出广播并切主频道",
          st == 200 and ex2["channels"] == [v2] and ex2["txChannelId"] == v2
          and ex2["exclusive"] is False, (st, ex2))
    check("广播成员可发射（能进即可发）",
          r3["talk"]["talkAllowed"] is True
          and claims(r3["talk"]["token"])["video"]["canPublish"] is True, r3.get("talk"))

    # ------------------------------------------------------------ 退出频道
    st, rj = call("/api/session/join-channel", {"sid": sid, "channel_id": v1})
    check("切回普通频道后右击加入收听",
          st == 200 and set(rj["channels"]) == {v1, v2} and rj["txChannelId"] == v2
          and ids(rj, "listen") == [v1], rj)
    st, r4 = call("/api/session/leave-channel", {"sid": sid, "channel_id": v1})
    check("退出非发射频道", st == 200 and r4.get("left") is True, (st, r4.get("left")))
    check("退出后发射频道不变", r4["txChannelId"] == v2, r4.get("txChannelId"))
    check("退出后成员减少", set(r4["channels"]) == {v2}, r4.get("channels"))

    st, r5b = call("/api/session/leave-channel", {"sid": sid, "channel_id": v2})
    check("退出发射频道后清空发射",
          st == 200 and r5b["txChannelId"] is None and r5b["talk"] is None, (st, r5b.get("talk")))
    check("退出后不再有该频道的绑定广播", b2 not in ids(r5b, "bindings"), ids(r5b, "bindings"))

    st, r6 = call("/api/session/leave-channel", {"sid": sid, "channel_id": v2})
    st404, _ = call("/api/session/leave-channel", {"sid": sid, "channel_id": "no-such-channel"})
    check("重复退出幂等且不存在频道 404",
          st == 200 and r6.get("left") is False and st404 == 404, (st, r6.get("left"), st404))

    st, ja = call("/api/session/join", {"mode": "anon", "callsign": "路人甲", "device": f"02:00:00:00:{RUN[:2]}:01", "hwid": f"TEST-MC-{RUN}-01"})
    st, _ = call("/api/session/join-channel", {"sid": ja["sid"], "channel_id": v1})
    check("匿名不能加入受限频道", st == 403, st)
    st, _ = call("/api/session/join-channel", {"sid": "bad-sid", "channel_id": v1})
    check("无效会话 401", st == 401, st)

    # ------------------------------------------------------------ 用户级禁言与发射权
    call("/api/session/join-channel", {"sid": sid, "channel_id": v1})
    st, _ = call("/api/session/select-channel", {"sid": sid, "channel_id": v2})
    st, _ = call("/api/admin/mute", {"sid": sid, "target": ident, "channel_id": v1, "muted": True},
                 headers=ah)
    st, s1 = call(f"/api/session/channels?sid={sid}")
    m1 = {x["id"]: x for x in s1["channels"]}
    check("禁言为用户级：任一频道禁言对全部频道生效",
          st == 200 and m1[v1]["muted"] is True and m1[v2]["muted"] is True
          and s1["txChannelId"] == v2, s1)

    st, _ = call("/api/admin/mute", {"sid": sid, "target": ident, "channel_id": v2, "muted": True},
                 headers=ah)
    st, s2 = call(f"/api/session/channels?sid={sid}")
    m2 = {x["id"]: x for x in s2["channels"]}
    check("禁言不收回主频道，只禁止发布",
          st == 200 and s2["txChannelId"] == v2 and m2[v2]["talkAllowed"] is False, s2)

    st, r7 = call("/api/session/select-channel", {"sid": sid, "channel_id": v2})
    check("禁言期间仍可切频道但拿不到可发布凭证",
          st == 200 and r7["talk"]["channelId"] == v2 and r7["talk"]["talkAllowed"] is False
          and claims(r7["talk"]["token"])["video"]["canPublish"] is False, r7.get("talk"))

    call("/api/admin/mute", {"sid": sid, "target": ident, "channel_id": v2, "muted": False},
         headers=ah)
    st, r8 = call("/api/session/select-channel", {"sid": sid, "channel_id": v2})
    check("解除禁言后可再次发射", st == 200 and r8["talk"]["talkAllowed"] is True, r8.get("talk"))
    call("/api/admin/mute", {"sid": sid, "target": ident, "channel_id": v1, "muted": False},
         headers=ah)

    # ------------------------------------------------------------ 管理操作
    st, mv = call("/api/admin/move", {"sid": sid, "target": ident, "to_channel": v1}, headers=ah)
    st, s3 = call(f"/api/session/channels?sid={sid}")
    check("move 为独占移动",
          mv.get("ok") and [x["id"] for x in s3["channels"]] == [v1]
          and s3["txChannelId"] == v1,
          (mv, s3))

    # replace=True 保留旧客户端的「切换」语义
    call("/api/session/join-channel", {"sid": sid, "channel_id": v2})
    st, rp = call("/api/session/select-channel",
                  {"sid": sid, "channel_id": v1, "replace": True})
    check("select-channel replace 清掉其它频道",
          st == 200 and rp["channels"] == [v1] and rp["txChannelId"] == v1,
          rp.get("channels"))

    st, stt = call("/api/admin/state", headers=ah)
    row = next((x for x in stt.get("online", []) if x["sid"] == sid), None)
    check("admin state 暴露多频道",
          st == 200 and row is not None and row["channels"] == [v1]
          and row["tx_channel_id"] == v1, row)

    # 广播独占接收，不能同时出现在 bindings 里
    st, rb = call("/api/session/select-channel", {"sid": sid, "channel_id": b1})
    check("广播只收听且不重复下发",
          st == 200 and rb["talk"]["channelId"] == b1 and rb["talk"]["talkAllowed"]
          and b1 not in ids(rb, "bindings"),
          (rb.get("talk"), ids(rb, "bindings")))
    call("/api/session/leave-channel", {"sid": sid, "channel_id": b1})
    call("/api/session/select-channel", {"sid": sid, "channel_id": v1, "replace": True})

    # leave 接受 {"sid":...} 并清掉成员关系
    st, jl = call("/api/session/join", {"mode": "anon", "callsign": "临时会话", "device": f"02:00:00:00:{RUN[:2]}:02", "hwid": f"TEST-MC-{RUN}-02"})
    lsid = jl["sid"]
    pub_voice = next(c["id"] for c in jl["channels"]
                     if c["kind"] == "voice" and c.get("canEnter", True))
    call("/api/session/join-channel", {"sid": lsid, "channel_id": pub_voice})
    st, lv = call("/api/session/leave", {"sid": lsid})
    rows = db_rows("SELECT COUNT(*) FROM session_channels WHERE sid=?", (lsid,))[0][0]
    check("leave 清空成员关系", st == 200 and lv.get("ok") and rows == 0, (st, rows))

    # 踢出：成员关系必须全部清掉
    st, jk = call("/api/session/join", {"mode": "anon", "callsign": "待踢", "device": f"02:00:00:00:{RUN[:2]}:03", "hwid": f"TEST-MC-{RUN}-03"})
    ksid, kident = jk["sid"], jk["identity"]
    kpub = next(c["id"] for c in jk["channels"]
                if c["kind"] == "voice" and c.get("canEnter", True))
    st, _ = call("/api/session/join-channel", {"sid": ksid, "channel_id": kpub})
    check("待踢会话加入 1 个频道", st == 200, st)
    st, kk = call("/api/admin/kick", {"sid": sid, "target": kident, "reason": "测试", "hours": 1},
                  headers=ah)
    left = db_rows("SELECT COUNT(*) FROM session_channels WHERE sid=?", (ksid,))[0][0]
    check("踢出清空所有频道成员关系", st == 200 and kk.get("ok") and left == 0, (st, left))
    st, _ = call(f"/api/session/channels?sid={ksid}")
    check("被踢会话已失效", st == 401, st)

    # 删除频道：成员关系与发射频道都要清
    tmp = new_channel(f"临时{RUN}", "voice")
    call("/api/session/join-channel", {"sid": sid, "channel_id": tmp})
    call("/api/session/select-channel", {"sid": sid, "channel_id": tmp})
    st, _ = call(f"/api/admin/channels/{tmp}", method="DELETE", headers=ah)
    left = db_rows("SELECT COUNT(*) FROM session_channels WHERE channel_id=?", (tmp,))[0][0]
    tx = db_rows("SELECT tx_channel_id FROM sessions WHERE sid=?", (sid,))[0][0]
    check("删除频道清空成员与发射", st == 200 and left == 0 and tx is None, (st, left, tx))
    if tmp in made:
        made.remove(tmp)

finally:
    for cid in made:
        call(f"/api/admin/channels/{cid}", method="DELETE", headers=ah)
    call("/api/session/leave", {"sid": sid})

call(f"/api/roles/{rid}", method="DELETE", headers=ah)
print()
print("FAILED:", fails if fails else "none")
raise SystemExit(1 if fails else 0)
