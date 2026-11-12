#!/usr/bin/env python3
"""v1.2.1 操作模型端到端测试：广播独占 + 用户级禁言。

覆盖指挥官 2026-11-07 最终拍板：
- 双击普通频道 = 加入并设为主频道（收发），其它已加入频道降为只收
- 右击普通频道 = 加入收听，不改变主频道；已加入项可退出收听
- 双击广播频道 = 独占：清空其它所有频道，只在广播频道收听
- 广播独占期间加入/切换到其它频道 = 403，必须先退出广播
- 退出广播后不自动回到原频道，必须重新加入
- 禁言是用户级全局状态：被禁言者仍可自由切频道/听，但 token 一律 canPublish=false
- 匿名禁言按设备指纹；未加入任何频道时返回空配方，不报错

只打测试实例（默认 127.0.0.1:49061 / /var/lib/vtr/vtr-test.db）。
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


def can_publish(tok):
    return claims(tok)["video"]["canPublish"]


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


def state(sid):
    return call(f"/api/session/channels?sid={sid}")[1]


def by_id(st):
    return {x["id"]: x for x in st.get("channels", [])}


# ---------------------------------------------------------------- 准备
st, adm = call("/api/session/join", {"mode": "account", "username": os.environ.get("VTR_ADMIN_USER", "test-admin"), "password": ADMIN_PW})
check("管理员登录", st == 200 and adm.get("sid"), (st, adm))
ah = {"x-vtr-admin": adm.get("sid", "")}

st, u = call("/api/admin/users", {"name": f"独占测试{RUN}", "token": f"tok-exm-{RUN}"}, headers=ah)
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


v1 = new_channel(f"红队{RUN}", "voice")
v2 = new_channel(f"蓝队{RUN}", "voice")
v3 = new_channel(f"绿队{RUN}", "voice")
vpub = new_channel(f"公共甲{RUN}", "voice", "public")
vpub2 = new_channel(f"公共乙{RUN}", "voice", "public")
b1 = new_channel(f"导演广播{RUN}", "broadcast", "public")
b2 = new_channel(f"后勤广播{RUN}", "broadcast", "restricted")
check("建 5 通话 + 2 广播频道", all([v1, v2, v3, vpub, vpub2, b1, b2]),
      (v1, v2, v3, vpub, vpub2, b1, b2))

call(f"/api/admin/channels/{v1}", {"bindings": [b1]}, method="PATCH", headers=ah)
call(f"/api/admin/channels/{v2}", {"bindings": [b2]}, method="PATCH", headers=ah)

st, j = call("/api/session/join", {"mode": "token", "token": f"tok-exm-{RUN}", "callsign": "独占·甲"})
check("用户登录", st == 200 and j.get("sid"), (st, j))
sid, ident = j.get("sid"), j.get("identity")

try:
    # ------------------------------------------------------------ 普通频道操作模型
    s0 = state(sid)
    check("初始空状态：无已加入频道、无主频道、未禁言",
          s0.get("sid") == sid and s0["channels"] == [] and s0["txChannelId"] is None
          and s0["muted"] is False and s0["exclusive"] is False, s0)

    st, r1 = call("/api/session/select-channel", {"sid": sid, "channel_id": v1})
    check("双击普通频道：加入并设为主频道",
          st == 200 and r1["txChannelId"] == v1 and r1["talk"]["channelId"] == v1
          and r1["talk"]["talkAllowed"] is True and r1["exclusive"] is False, r1)

    st, r2 = call("/api/session/join-channel", {"sid": sid, "channel_id": v2})
    check("右击其它频道：只加入收听，不改主频道",
          st == 200 and r2["txChannelId"] == v1 and r2["talk"]["channelId"] == v1
          and ids(r2, "listen") == [v2], r2)

    st, r3 = call("/api/session/leave-channel", {"sid": sid, "channel_id": v2})
    check("右击退出收听：移除频道、主频道不变",
          st == 200 and r3.get("left") is True and r3["txChannelId"] == v1
          and v2 not in r3["channels"], r3)

    st, r4 = call("/api/session/leave-channel", {"sid": sid, "channel_id": v1})
    check("退出最后一个频道：返回空配方且不报错",
          st == 200 and r4["txChannelId"] is None and r4["talk"] is None
          and r4["listen"] == [] and r4["bindings"] == [] and r4["channels"] == [], r4)

    # ------------------------------------------------------------ 广播独占
    call("/api/session/select-channel", {"sid": sid, "channel_id": v1})
    call("/api/session/join-channel", {"sid": sid, "channel_id": v2})
    st, rb = call("/api/session/select-channel", {"sid": sid, "channel_id": b1})
    check("双击广播频道：独占，清空其它所有频道",
          st == 200 and rb["exclusive"] is True and rb["channels"] == [b1]
          and rb["txChannelId"] == b1 and rb["talk"]["channelId"] == b1
          and rb["talk"]["talkAllowed"] is True and rb["listen"] == [], rb)

    st, eb = call("/api/session/join-channel", {"sid": sid, "channel_id": v1})
    check("广播独占期间右键加入普通频道：403 且说明先退出广播",
          st == 403 and eb.get("detail") == "广播频道独占，请先退出", (st, eb))

    st, eb2 = call("/api/session/select-channel", {"sid": sid, "channel_id": v2})
    check("广播中双击普通频道：自动退出广播并切换成功",
          st == 200 and eb2["exclusive"] is False and eb2["channels"] == [v2]
          and eb2["txChannelId"] == v2 and eb2["talk"]["channelId"] == v2, (st, eb2))

    # 回到广播，验证右键加入另一广播仍被拒绝
    call("/api/session/select-channel", {"sid": sid, "channel_id": b1})
    st, eb3 = call("/api/session/join-channel", {"sid": sid, "channel_id": b2})
    check("广播独占期间右键加入另一广播：403", st == 403, (st, eb3))

    st, rb2 = call("/api/session/leave-channel", {"sid": sid, "channel_id": b1})
    check("退出广播：独占解除，频道清空",
          st == 200 and rb2["exclusive"] is False and rb2["channels"] == []
          and rb2["txChannelId"] is None, rb2)

    st, rn = call("/api/session/join-channel", {"sid": sid, "channel_id": v1})
    check("退出广播后不自动回原频道：右击加入仅为收听",
          st == 200 and rn["channels"] == [v1] and rn["txChannelId"] is None
          and rn["talk"] is None and ids(rn, "listen") == [v1], rn)

    call("/api/session/select-channel", {"sid": sid, "channel_id": v1})
    st, rj = call("/api/session/join-channel", {"sid": sid, "channel_id": b1})
    check("右击加入广播同样进入独占",
          st == 200 and rj["exclusive"] is True and rj["channels"] == [b1]
          and rj["txChannelId"] == b1, rj)
    call("/api/session/leave-channel", {"sid": sid, "channel_id": b1})

    # ------------------------------------------------------------ 用户级禁言
    call("/api/session/select-channel", {"sid": sid, "channel_id": v1})
    call("/api/session/join-channel", {"sid": sid, "channel_id": v2})
    st, mt = call("/api/admin/mute",
                  {"sid": sid, "target": ident, "channel_id": v1, "muted": True}, headers=ah)
    check("禁言返回用户级 scope 且不收回主频道",
          st == 200 and mt.get("muted") is True and mt.get("scope") == "user"
          and mt.get("txChannelId") == v1, mt)
    check("禁言记录按 subject 唯一，不带频道维度",
          len(db_rows("SELECT 1 FROM person_mutes WHERE subject=?", (uid,))) == 1
          and not any(r[1] == "channel_id" for r in db_rows("PRAGMA table_info(person_mutes)")),
          db_rows("PRAGMA table_info(person_mutes)"))

    s1 = state(sid)
    m1 = by_id(s1)
    check("禁言全局生效：所有频道都标记 muted",
          s1.get("sid") == sid and s1["muted"] is True and m1[v1]["muted"] is True
          and m1[v2]["muted"] is True and s1["txChannelId"] == v1, s1)
    check("禁言后主频道 talkAllowed=false",
          m1[v1]["talkAllowed"] is False and m1[v2]["talkAllowed"] is False, m1)

    st, rm = call("/api/session/select-channel", {"sid": sid, "channel_id": v2})
    check("禁言期间仍可切换主频道",
          st == 200 and rm["txChannelId"] == v2 and rm["talk"]["channelId"] == v2, rm)
    check("禁言期间切换后的 token 不可发布",
          rm["talk"]["talkAllowed"] is False and can_publish(rm["talk"]["token"]) is False,
          rm.get("talk"))
    check("禁言期间其它已加入频道 token 也不可发布",
          all(can_publish(x["token"]) is False for x in rm["listen"]), rm.get("listen"))

    st, rj2 = call("/api/session/join-channel", {"sid": sid, "channel_id": v3})
    check("禁言期间仍可加入新频道收听",
          st == 200 and v3 in rj2["channels"] and rj2["txChannelId"] == v2
          and by_id(state(sid))[v3]["talkAllowed"] is False, rj2)

    st, rl = call("/api/session/leave-channel", {"sid": sid, "channel_id": v1})
    check("禁言期间仍可退出频道",
          st == 200 and rl.get("left") is True and rl["txChannelId"] == v2, rl)

    st, ru = call("/api/admin/mute", {"sid": sid, "target": ident, "muted": False}, headers=ah)
    check("管理员可免频道参数解除禁言", st == 200 and ru.get("muted") is False, ru)
    s2 = state(sid)
    m2 = by_id(s2)
    check("解除禁言后主频道恢复可发布，其它频道仍只收",
          s2.get("sid") == sid and s2["muted"] is False and m2[v2]["talkAllowed"] is True
          and m2[v3]["role"] == "listen", s2)

    # 非管理员且不带 channel_id 不能执行用户级禁言
    st, deny = call("/api/admin/mute", {"sid": sid, "target": ident, "muted": True})
    check("非管理员无频道上下文不能禁言（403）", st == 403, (st, deny))

    # ------------------------------------------------------------ 匿名禁言（设备指纹）
    st, ja = call("/api/session/join", {"mode": "anon", "callsign": "匿名甲",
                                        "device": f"02:00:00:00:{RUN[:2]}:41",
                                        "hwid": f"MB-{RUN}-X"})
    check("匿名登录带双指纹", st == 200 and ja.get("deviceBound") is True, (st, ja))
    asid, aident = ja["sid"], ja["identity"]
    call("/api/session/select-channel", {"sid": asid, "channel_id": vpub})

    st, am = call("/api/admin/mute",
                  {"sid": sid, "target": aident, "channel_id": vpub, "muted": True}, headers=ah)
    check("匿名禁言主体是临时用户", st == 200 and am.get("scope") == "user"
          and not str(am.get("subject", "")).startswith("dev:"), am)
    st, ar = call("/api/session/select-channel", {"sid": asid, "channel_id": vpub2})
    check("匿名被禁言后仍可切频道，但不可发布",
          st == 200 and ar["txChannelId"] == vpub2 and ar["muted"] is True
          and ar["talk"]["talkAllowed"] is False
          and can_publish(ar["talk"]["token"]) is False, ar)

    st, jb = call("/api/session/join", {"mode": "anon", "callsign": "匿名乙",
                                        "device": f"02:00:00:00:{RUN[:2]}:42",
                                        "hwid": f"MB-{RUN}-Y"})
    call("/api/session/select-channel", {"sid": jb["sid"], "channel_id": vpub})
    bs = state(jb["sid"])
    check("不同设备不被匿名禁言连坐", bs.get("sid") == jb["sid"] and bs["muted"] is False, bs)

    call("/api/admin/mute", {"sid": sid, "target": aident, "muted": False}, headers=ah)
    st, ar2 = call("/api/session/select-channel", {"sid": asid, "channel_id": vpub})
    check("解除匿名禁言后可再次发射",
          st == 200 and ar2["talk"]["talkAllowed"] is True
          and can_publish(ar2["talk"]["token"]) is True, ar2.get("talk"))
    call("/api/session/leave", {"sid": asid})
    call("/api/session/leave", {"sid": jb["sid"]})

    # ------------------------------------------------------------ 禁言跨会话保留
    call("/api/admin/mute", {"sid": sid, "target": ident, "muted": True}, headers=ah)
    call("/api/session/leave", {"sid": sid})
    st, j2 = call("/api/session/join", {"mode": "token", "token": f"tok-exm-{RUN}",
                                        "callsign": "独占·乙"})
    check("禁言跨会话保留", st == 200 and j2.get("muted") is True, j2)
    st, rs = call("/api/session/select-channel", {"sid": j2["sid"], "channel_id": v1})
    check("重连后仍可进频道但发不了言",
          st == 200 and rs["talk"]["talkAllowed"] is False
          and can_publish(rs["talk"]["token"]) is False, rs.get("talk"))
    call("/api/admin/mute", {"sid": j2["sid"], "target": j2["identity"], "muted": False},
         headers=ah)
    call("/api/session/leave", {"sid": j2["sid"]})

finally:
    for cid in made:
        call(f"/api/admin/channels/{cid}", method="DELETE", headers=ah)

call(f"/api/roles/{rid}", method="DELETE", headers=ah)
print()
print("FAILED:", fails if fails else "none")
raise SystemExit(1 if fails else 0)
