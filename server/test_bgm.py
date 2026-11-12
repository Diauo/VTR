#!/usr/bin/env python3
"""BGM 端到端测试：上传 → 列表 → 播放 → 下载 → 权限拒绝。"""
import io
import json
import os
import struct
import sys
import time
import urllib.error
import urllib.request

BASE = os.environ.get("VTR_BASE", "http://127.0.0.1:49061")
ADMIN_PW = os.environ.get("VTR_ADMIN_PASSWORD", "test-admin-99")
RUN = str(int(time.time()))[-6:]
fails = []


def call(path, body=None, method=None, headers=None, raw=None):
    data = raw if raw is not None else (json.dumps(body).encode() if body is not None else None)
    req = urllib.request.Request(BASE + path, data=data, method=method or ("POST" if data else "GET"))
    req.add_header("Content-Type", "application/json")
    for k, v in (headers or {}).items():
        req.add_header(k, v)
    try:
        with urllib.request.urlopen(req, timeout=15) as r:
            b = r.read()
            try:
                return r.status, json.loads(b) if b else {}
            except Exception:
                return r.status, b
    except urllib.error.HTTPError as e:
        return e.code, e.read()[:200]


def check(name, cond, detail=""):
    print(("PASS " if cond else "FAIL ") + name + ("" if cond else f"  <- {detail}"))
    if not cond:
        fails.append(name)


def wav(seconds=0.3, rate=8000):
    n = int(seconds * rate)
    buf = io.BytesIO()
    buf.write(b"RIFF")
    buf.write(struct.pack("<I", 36 + n * 2))
    buf.write(b"WAVEfmt ")
    buf.write(struct.pack("<IHHIIHH", 16, 1, 1, rate, rate * 2, 2, 16))
    buf.write(b"data")
    buf.write(struct.pack("<I", n * 2))
    for i in range(n):
        buf.write(struct.pack("<h", int(3000 * ((i % 40) / 40.0 - 0.5))))
    return buf.getvalue()


# 管理员登录
st, adm = call("/api/session/join", {"mode": "account", "username": os.environ.get("VTR_ADMIN_USER", "test-admin"), "password": ADMIN_PW})
check("管理员登录", st == 200, (st, adm))
ah = {"x-vtr-admin": adm.get("sid", "") if isinstance(adm, dict) else ""}

# 建用户 + 授权
st, u = call("/api/admin/users", {"name": f"电台兵{RUN}", "token": f"tok-bgm-{RUN}"}, headers=ah)
check("建用户", st == 200, (st, u))
uid = u.get("id") if isinstance(u, dict) else None

st, role = call("/api/roles", {"name": f"BGM角色{RUN}"}, headers=ah)
check("建角色", st == 200, (st, role))
rid = role["id"]
st, bc = call("/api/admin/channels", {"name": f"BGM测试{RUN}", "kind": "broadcast", "access": "restricted", "role_ids": [rid]}, headers=ah)
check("建广播频道", st == 200, (st, bc))
bcid = bc.get("id") if isinstance(bc, dict) else None

st, _ = call(f"/api/roles/{rid}/members", {"user_ids": [uid]}, headers=ah)
check("授予广播角色", st == 200, st)

st, j = call("/api/session/join", {"mode": "token", "token": f"tok-bgm-{RUN}", "callsign": "电台兵"})
check("电台兵登录", st == 200, (st, j))
sid = j.get("sid")

# 上传
data = wav(seconds=30)  # 时长要够长，否则 0.3s 素材在断言前就自然播完
st, up = call(f"/api/channels/{bcid}/audio?sid={sid}&name=test-tone.wav", raw=data, headers={**ah, "Content-Type": "application/octet-stream"})
check("上传音频", st == 200 and isinstance(up, dict) and up.get("id"), (st, up))
aid = up.get("id") if isinstance(up, dict) else None

# 列表
st, lst = call(f"/api/channels/{bcid}/audio?sid={sid}")
check("列表含该音频", st == 200 and any(a["id"] == aid for a in lst.get("assets", [])), (st, lst))
check("缓存上限下发", isinstance(lst, dict) and lst.get("cacheLimitMB", 0) > 0, lst.get("cacheLimitMB") if isinstance(lst, dict) else "")

# Control requires active membership, independently of eligibility.
st, _ = call("/api/session/select-channel", {"sid": sid, "channel_id": bcid})
check("主动加入广播", st == 200, st)

# 播放
st, pb = call(f"/api/channels/{bcid}/playback?sid={sid}", {"assetId": aid, "loop": True})
check("设置播放", st == 200, (st, pb))
st, lst2 = call(f"/api/channels/{bcid}/audio?sid={sid}")
check("播放状态可读", st == 200 and lst2.get("playback", {}).get("assetId") == aid, lst2.get("playback"))

# 换曲（同一时刻只有一路）
st, up2 = call(f"/api/channels/{bcid}/audio?sid={sid}&name=second.wav", raw=data, headers=ah)
aid2 = up2.get("id") if isinstance(up2, dict) else None
st, _ = call(f"/api/channels/{bcid}/playback?sid={sid}", {"assetId": aid2})
st, lst3 = call(f"/api/channels/{bcid}/audio?sid={sid}")
check("换曲后只有一路", lst3.get("playback", {}).get("assetId") == aid2, lst3.get("playback"))

# 下载
st, blob = call(f"/api/audio/{aid}?sid={sid}")
check("下载音频", st == 200 and isinstance(blob, bytes) and len(blob) == len(data), (st, len(blob) if isinstance(blob, bytes) else blob))

# 匿名用户（无权限）应被拒
st, j2 = call("/api/session/join", {"mode": "anon", "callsign": "路人", "device": f"02:00:00:00:{RUN[:2]}:BB", "hwid": f"TEST-BGM-{RUN}"})
sid2 = j2.get("sid") if isinstance(j2, dict) else None
st, _ = call(f"/api/channels/{bcid}/audio?sid={sid2}")
check("无权者拿不到列表", st == 403, st)
st, _ = call(f"/api/audio/{aid}?sid={sid2}")
check("无权者下载被拒", st == 403, st)

# 清理
call(f"/api/admin/channels/{bcid}", method="DELETE", headers=ah)
call(f"/api/roles/{rid}", method="DELETE", headers=ah)
print()
print("FAILED:", fails if fails else "none")
sys.exit(1 if fails else 0)
