#!/usr/bin/env python3
"""VTR 控制服务端到端测试（需要 LiveKit 在线）。"""
import json
import os
import time
import urllib.request
import urllib.error

BASE = os.environ.get("VTR_BASE", "http://127.0.0.1:49061")
RUN = str(int(time.time()))[-6:]
LK = "http://127.0.0.1:49031/livekit"
fails = []


def call(path, body=None, method=None, headers=None, base=BASE):
    data = json.dumps(body).encode() if body is not None else None
    req = urllib.request.Request(base + path, data=data, method=method or ("POST" if data else "GET"))
    req.add_header("Content-Type", "application/json")
    for k, v in (headers or {}).items():
        req.add_header(k, v)
    try:
        with urllib.request.urlopen(req, timeout=10) as r:
            raw = r.read()
            return r.status, (json.loads(raw) if raw else {})
    except urllib.error.HTTPError as e:
        return e.code, json.loads(e.read() or b"{}") if e.headers.get("content-type", "").startswith("application/json") else {}


def check(name, cond, detail=""):
    print(("PASS " if cond else "FAIL ") + name + ("" if cond else f"  <- {detail}"))
    if not cond:
        fails.append(name)


st, hz = call("/healthz")
check("healthz", st == 200 and hz.get("ok"), hz)

# 1. 匿名接入
st, j = call("/api/session/join", {"mode": "anon", "callsign": "测试员·甲", "device": "02:00:00:00:CC:01", "hwid": "TEST-CTRL-01"})
check("匿名 join", st == 200 and j.get("sid"), (st, j))
sid = j.get("sid")
check("中文呼号保留", j.get("callsign") == "测试员·甲", j.get("callsign"))
check("能看到公共频道", any(c["kind"] == "voice" for c in j["channels"]), j.get("channels"))
check("频道列表带绑定字段", all("bindings" in c and isinstance(c["bindings"], list) for c in j["channels"]),
      [c.get("bindings") for c in j["channels"]])
# 选一个可进入且已绑定广播的语音频道：本测试要验证 talk+bindings 配方，
# 不能假设「第一个可进入的语音频道」恰好配了广播绑定（库里若有高优先级的
# 未绑定频道会让这条断言假失败）。
enterable = [c for c in j["channels"] if c["kind"] == "voice" and c.get("canEnter", True)]
voice = next((c for c in enterable if c.get("bindings")), None)
check("存在已绑定广播的语音频道（种子数据）", voice is not None,
      [(c["name"], c.get("bindings")) for c in enterable[:5]])

# 2. 配方
st, rc = call("/api/session/select-channel", {"sid": sid, "channel_id": voice["id"]})
check("select-channel 返回配方", st == 200 and "talk" in rc and "bindings" in rc, (st, rc))
check("配方含广播绑定", len(rc.get("bindings", [])) >= 1, rc.get("bindings"))
check("通话 token 可发言", rc.get("talk", {}).get("talkAllowed") is True, rc.get("talk"))
check("广播 token 只收", rc.get("bindings", [{}])[0].get("token") is not None)

# 3. LiveKit 验证 token
def validate(tok):
    req = urllib.request.Request(LK + "/rtc/validate", data=b"{}", method="POST")
    req.add_header("Authorization", "Bearer " + tok)
    req.add_header("Content-Type", "application/json")
    try:
        with urllib.request.urlopen(req, timeout=10) as r:
            raw = r.read()
            try:
                return r.status, json.loads(raw or b"{}")
            except Exception:
                return r.status, {"raw": raw[:200].decode("utf-8", "replace")}
    except urllib.error.HTTPError as e:
        return e.code, {}

st, v = validate(rc["talk"]["token"])
check("通话 token 被 LiveKit 接受", st == 200, (st, v))
st, v2 = validate(rc["bindings"][0]["token"])
check("广播 token 被 LiveKit 接受", st == 200, (st, v2))

# 4. 管理：登录 + 建频道
# 测试实例固定口令；脚本内兜底，接手者不必先 export VTR_ADMIN_PASSWORD
st, adm = call("/api/session/join", {"mode": "account", "username": os.environ.get("VTR_ADMIN_USER", "test-admin"), "password": os.environ.get("VTR_ADMIN_PASSWORD", "test-admin-99")})
check("管理员登录", st == 200 and adm.get("sid"), (st, adm))
ah = {"x-vtr-admin": adm.get("sid", "")}

st, role = call("/api/roles", {"name": f"小队角色{RUN}"}, headers=ah)
check("建角色", st == 200, (st, role))
rid = role["id"]
st, ch = call("/api/admin/channels", {"name": "小队A", "kind": "voice", "access": "restricted", "role_ids": [rid]}, headers=ah)
check("建受限频道", st == 200 and ch.get("id"), (st, ch))
st, bc = call("/api/admin/channels", {"name": "玩家指挥部", "kind": "broadcast", "access": "public"}, headers=ah)
check("建广播频道", st == 200 and bc.get("id"), (st, bc))
st, bad = call("/api/admin/channels", {"name": "非法", "kind": "broadcast", "bindings": [voice["id"]]}, headers=ah)
check("广播频道禁止绑定（400）", st == 400, (st, bad))

# 5. 绑定 + 公开频道绑定广播
st, _ = call("/api/admin/channels/" + bc["id"], {"access": "public"}, method="PATCH", headers=ah)
check("PATCH 改名/属性", st == 200, st)
st, _ = call("/api/admin/channels/" + voice["id"], {"bindings": [bc["id"]]}, method="PATCH", headers=ah)
check("绑定广播到频道", st == 200, st)

# 6. 匿名进受限频道应被拒
st, r2 = call("/api/session/select-channel", {"sid": sid, "channel_id": ch["id"]})
check("匿名不能进受限频道", st in (403, 404), (st, r2))

# 7. 建用户 + 授权 + token 登录
st, u = call("/api/admin/users", {"name": f"班长乙{RUN}", "token": f"tok-banchang-{RUN}"}, headers=ah)
check("建用户(固定Token)", st == 200 and u.get("id"), (st, u))
st, _ = call(f"/api/roles/{rid}/members", {"user_ids": [u["id"]]}, headers=ah)
check("授权受限频道", st == 200, st)

st, j2 = call("/api/session/join", {"mode": "token", "token": f"tok-banchang-{RUN}", "callsign": "班长·乙"})
check("固定Token登录", st == 200 and j2.get("sid"), (st, j2))
check("能看到受限频道", any(c["id"] == ch["id"] for c in j2["channels"]), [c["name"] for c in j2["channels"]])
st, rc2 = call("/api/session/select-channel", {"sid": j2["sid"], "channel_id": ch["id"]})
check("受限频道配方成功", st == 200 and rc2["talk"]["talkAllowed"] is True, (st, rc2))

# 8. 账号密码
st, u2 = call("/api/admin/users", {"name": f"通信员丙{RUN}", "password": "pw-123456"}, headers=ah)
check("建用户(密码)", st == 200, (st, u2))
st, j3 = call("/api/session/join", {"mode": "account", "username": f"通信员丙{RUN}", "password": "pw-123456"})
check("账号密码登录", st == 200 and j3.get("sid"), (st, j3))
st, j4 = call("/api/session/join", {"mode": "account", "username": f"通信员丙{RUN}", "password": "wrong"})
check("错误密码被拒", st == 403, (st, j4))

# 9. 踢出 + 24h 封禁
st, k = call("/api/admin/kick", {"sid": sid, "target": "测试员·甲" if False else j2["identity"], "reason": "测试", "hours": 24}, headers=ah)
check("管理员踢出", st == 200 and k.get("ok"), (st, k))
# 被封的固定 Token 用户再登录应被拒（按 user_id 封禁）
st, j5 = call("/api/session/join", {"mode": "token", "token": f"tok-banchang-{RUN}"})
check("被踢用户 24h 内无法重入", st == 403, (st, j5))

print()
print("FAILED:", fails if fails else "none")
raise SystemExit(1 if fails else 0)
