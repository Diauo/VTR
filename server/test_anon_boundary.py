#!/usr/bin/env python3
"""v1.2 匿名边界 / 绑定广播接收 / 双指纹封禁 / BGM 控制权 / 软上限 端到端测试。

覆盖指挥官 2026-11-07 拍板（含同日修正）：
- 匿名可进入无限制频道（含只收广播），不能进有角色限制的频道
- 全部频道始终可见，准入由 canEnter/canTransmit 标记；管理员可进所有频道
- 绑定广播的接收不再校验广播频道的 listen（D02 回归：受限广播 + 公共频道）
- 匿名封禁按 MAC + 主板/系统盘序列号组合指纹，两者都匹配才拒绝
- BGM 播放控制要求主动加入广播频道
- 禁言按 (user_id 或匿名设备指纹, channel_id) 跟人，不跟会话
- 频道列表下发 softLimit 与在线人数

只打测试实例（默认 127.0.0.1:49061 / /var/lib/vtr/vtr-test.db）。
"""
import base64
import json
import os
import time
import urllib.error
import urllib.request

BASE = os.environ.get("VTR_BASE", "http://127.0.0.1:49061")
assert BASE == "http://127.0.0.1:49061", "Use only the isolated test instance"
ADMIN_PW = os.environ.get("VTR_ADMIN_PASSWORD", "test-admin-99")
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


def join_anon(callsign, mac, hwid):
    body = {"mode": "anon", "callsign": callsign}
    if mac is not None:
        body["device"] = mac
    if hwid is not None:
        body["hwid"] = hwid
    return call("/api/session/join", body)


def join_token(name, token, callsign):
    return call("/api/session/join", {"mode": "token", "token": token, "callsign": callsign})


def ids(recipe, key):
    return [x["channelId"] for x in recipe.get(key) or []]


# ---------------------------------------------------------------- 准备
st, adm = call("/api/session/join", {"mode": "account", "username": os.environ.get("VTR_ADMIN_USER", "test-admin"), "password": ADMIN_PW})
check("管理员登录", st == 200 and adm.get("sid"), (st, adm))
ah = {"x-vtr-admin": adm.get("sid", "")}

st, role = call("/api/roles", {"name": f"广播角色{RUN}"}, headers=ah)
check("建角色", st == 200, (st, role))
rid = role["id"]
made = []


def new_channel(name, kind, access="public", bindings=None, soft_limit=40):
    st, r = call("/api/admin/channels",
                 {"name": name, "kind": kind, "access": access,
                  "bindings": bindings or [], "soft_limit": soft_limit,
                  "role_ids": [rid] if access == "restricted" else []},
                 headers=ah)
    if st == 200:
        made.append(r["id"])
    return r.get("id") if st == 200 else None


def new_user(name, token):
    st, r = call("/api/admin/users", {"name": name, "token": token}, headers=ah)
    return r.get("id") if st == 200 else None


vpub = new_channel(f"公共通话{RUN}", "voice", "public")
vpub2 = new_channel(f"计数通话{RUN}", "voice", "public", soft_limit=3)
v_restricted = new_channel(f"受限通话{RUN}", "voice", "restricted")
b_restricted = new_channel(f"受限广播{RUN}", "broadcast", "restricted")
b_public = new_channel(f"公共广播{RUN}", "broadcast", "public")
check("建频道", all([vpub, vpub2, v_restricted, b_restricted, b_public]),
      (vpub, vpub2, v_restricted, b_restricted, b_public))
st, _ = call(f"/api/admin/channels/{vpub}", {"bindings": [b_restricted]},
             method="PATCH", headers=ah)
check("公共通话频道绑定受限广播", st == 200, st)

try:
    # ------------------------------------------------------------ 匿名边界 + D02
    st, ja = join_anon("匿名甲", f"02:00:00:00:{RUN[:2]}:01", f"MB-{RUN}-A")
    check("匿名 join", st == 200 and ja.get("sid"), (st, ja))
    check("匿名带双指纹", ja.get("deviceBound") is True, ja.get("deviceBound"))
    anon_sid = ja["sid"]
    anon_ident = ja["identity"]
    channels = {c["id"]: c for c in ja["channels"]}
    check("匿名频道列表显示角色准入",
          channels[vpub]["canEnter"] and channels[b_public]["canEnter"]
          and channels[vpub]["canTransmit"] and not channels[b_public]["canTransmit"]
          and not channels[v_restricted]["canEnter"] and not channels[v_restricted]["canTransmit"]
          and not channels[b_restricted]["canEnter"] and not channels[b_restricted]["canTransmit"],
          [c["name"] for c in ja["channels"]])

    st, admin_state = call(f"/api/channels?sid={adm['sid']}")
    admin_channels = {c["id"]: c for c in admin_state.get("channels", [])}
    check("管理员列表包含所有频道且可进入",
          st == 200 and set(admin_channels) == set(channels)
          and all(c["canEnter"] for c in admin_channels.values())
          and admin_channels[v_restricted]["canTransmit"]
          and admin_channels[b_restricted]["canTransmit"], admin_state)
    st, listing = call(f"/api/channels?sid={anon_sid}")
    listed = {c["id"]: c for c in listing.get("channels", [])}
    check("匿名 /api/channels 与管理员显示同样多的频道",
          st == 200 and set(listed) == set(admin_channels)
          and len(listing.get("channels", [])) == len(admin_state["channels"]), listing)
    check("匿名 /api/channels 保留受限频道并标记不可进入/发射",
          all(cid in listed and listed[cid].get("canEnter") is False
              and listed[cid].get("canTransmit") is False
              for cid in (v_restricted, b_restricted)), listing)

    st, memberships = call(f"/api/session/channels?sid={anon_sid}")
    check("匿名 session/channels 初始只有空成员关系",
          st == 200 and memberships.get("channels") == []
          and memberships.get("txChannelId") is None and memberships.get("muted") is False,
          memberships)

    st, admin_voice = call("/api/session/select-channel", {"sid": adm["sid"], "channel_id": v_restricted})
    check("管理员无需频道角色可进入受限通话频道",
          st == 200 and admin_voice.get("txChannelId") == v_restricted
          and claims(admin_voice["talk"]["token"])["video"]["canPublish"] is True,
          (st, admin_voice))
    call("/api/session/join-channel", {"sid": adm["sid"], "channel_id": vpub})
    st, admin_bc = call("/api/session/select-channel", {"sid": adm["sid"], "channel_id": b_restricted})
    check("管理员可进受限广播且保持独占只收",
          st == 200 and admin_bc.get("exclusive") is True
          and admin_bc.get("channels") == [b_restricted] and admin_bc.get("txChannelId") == b_restricted
          and admin_bc.get("listen") == [] and admin_bc.get("bindings") == []
          and admin_bc["talk"]["talkAllowed"] is True
          and claims(admin_bc["talk"]["token"])["video"]["canPublish"] is True,
          (st, admin_bc))
    st, denied = call("/api/session/join-channel", {"sid": adm["sid"], "channel_id": v_restricted})
    check("管理员仍受广播独占互斥限制",
          st == 403 and denied.get("detail") == "广播频道独占，请先退出", (st, denied))
    call("/api/session/leave-channel", {"sid": adm["sid"], "channel_id": b_restricted})

    st, rc = call("/api/session/select-channel", {"sid": anon_sid, "channel_id": vpub})
    check("匿名可进公共通话频道", st == 200 and rc["talk"]["channelId"] == vpub, (st, rc))
    check("匿名在公共通话频道可发言",
          rc["talk"]["talkAllowed"] is True
          and claims(rc["talk"]["token"])["video"]["canPublish"] is True,
          rc.get("talk"))
    check("D02：绑定成立即接收受限广播", b_restricted in ids(rc, "bindings"),
          ids(rc, "bindings"))
    check("绑定广播 token 只收",
          all(claims(x["token"])["video"]["canPublish"] is False for x in rc["bindings"]), "")
    check("绑定广播 token 被 LiveKit 接受",
          lk_validate(rc["bindings"][0]["token"]) == 200, "")

    st, _ = call("/api/session/join-channel", {"sid": anon_sid, "channel_id": b_public})
    check("匿名可加入无限制广播频道", st == 200, st)
    call("/api/session/leave-channel", {"sid": anon_sid, "channel_id": b_public})
    for cid in (v_restricted, b_restricted):
        for endpoint in ("join-channel", "select-channel"):
            st, denied = call(f"/api/session/{endpoint}", {"sid": anon_sid, "channel_id": cid})
            check(f"匿名 {endpoint} 受限频道 {cid} 返回固定 403 原因",
                  st == 403 and denied.get("detail") == "无权进入该频道", (st, denied))
    st, rc_bc = call("/api/session/select-channel", {"sid": anon_sid, "channel_id": b_public})
    check("匿名广播只收听", st == 200 and not rc_bc["talk"]["talkAllowed"], rc_bc)
    st, _ = call(f"/api/channels/{b_public}/playback?sid={anon_sid}", {"assetId": None})
    check("无限制广播的匿名成员可控制 BGM", st == 200, st)
    call("/api/session/leave-channel", {"sid": anon_sid, "channel_id": b_public})

    # ------------------------------------------------------------ 软上限与在线人数
    st, j1 = join_anon("计数甲", f"02:00:00:00:{RUN[:2]}:11", f"MB-{RUN}-C1")
    st, j2 = join_anon("计数乙", f"02:00:00:00:{RUN[:2]}:12", f"MB-{RUN}-C2")
    call("/api/session/join-channel", {"sid": j1["sid"], "channel_id": vpub2})
    call("/api/session/join-channel", {"sid": j2["sid"], "channel_id": vpub2})
    st, chans = call(f"/api/channels?sid={j1['sid']}")
    row = next((c for c in chans.get("channels", []) if c["id"] == vpub2), None)
    check("频道列表下发 softLimit", st == 200 and row and row.get("softLimit") == 3, row)
    check("频道列表下发在线人数", row is not None and row.get("online") == 2, row)

    # ------------------------------------------------------------ BGM 控制权
    u_listen = new_user(f"只听{RUN}", f"tok-listen-{RUN}")
    u_manage = new_user(f"只控{RUN}", f"tok-manage-{RUN}")
    u_none = new_user(f"无关{RUN}", f"tok-none-{RUN}")
    check("建三个 BGM 测试用户", all([u_listen, u_manage, u_none]),
          (u_listen, u_manage, u_none))
    call(f"/api/roles/{rid}/members", {"user_ids": [u_listen, u_manage]}, headers=ah)
    st, ju = join_token("只听", f"tok-listen-{RUN}", "只听")
    st2, jm = join_token("只控", f"tok-manage-{RUN}", "只控")
    st3, jn = join_token("无关", f"tok-none-{RUN}", "无关")
    check("BGM 测试用户登录", st == 200 and st2 == 200 and st3 == 200, (st, st2, st3))

    st, _ = call(f"/api/channels/{b_restricted}/playback?sid={ju['sid']}", {"assetId": None})
    check("有 listen 但未加入不能控制播放", st == 403, st)
    st, _ = call("/api/session/select-channel", {"sid": ju['sid'], "channel_id": b_restricted})
    check("listen 用户主动加入广播", st == 200, st)
    st, _ = call(f"/api/channels/{b_restricted}/playback?sid={ju['sid']}", {"assetId": None})
    check("主动广播成员可以控制播放", st == 200, st)
    st, _ = call(f"/api/channels/{b_restricted}/playback?sid={jm['sid']}", {"assetId": None})
    check("有 manage 但未加入也不能控制", st == 403, st)
    st, _ = call(f"/api/channels/{b_restricted}/playback?sid={jn['sid']}", {"assetId": None})
    check("D04：无频道权限不能控制", st == 403, st)
    st, lst = call(f"/api/channels/{b_restricted}/audio?sid={ju['sid']}")
    check("有 listen 可读播放列表", st == 200, st)

    # 绑定收听者：能读列表/下载，但不能控制
    call("/api/session/join-channel", {"sid": jn["sid"], "channel_id": vpub})
    st, lst2 = call(f"/api/channels/{b_restricted}/audio?sid={jn['sid']}")
    check("D02：绑定收听者可读播放列表", st == 200, st)
    st, _ = call(f"/api/channels/{b_restricted}/playback?sid={jn['sid']}", {"assetId": None})
    check("绑定收听者无 listen/manage 仍不能控制", st == 403, st)

    # ------------------------------------------------------------ 双指纹封禁
    mac_b = f"02:00:00:00:{RUN[:2]}:21"
    hw_b = f"MB-{RUN}-B"
    st, jb = join_anon("待封", mac_b, hw_b)
    check("待封匿名 join", st == 200 and jb.get("sid"), (st, jb))
    st, kk = call("/api/admin/kick",
                  {"sid": anon_sid, "target": jb["identity"], "reason": "测试", "hours": 2},
                  headers=ah)
    check("踢出匿名用户", st == 200 and kk.get("ok"), (st, kk))
    check("匿名封禁主体是设备指纹", str(kk.get("subject", "")).startswith("dev:"), kk.get("subject"))

    st, _ = join_anon("换个号", mac_b, hw_b)
    check("同 MAC + 同序列号：拒绝", st == 403, st)
    st, _ = join_anon("换主板", mac_b, f"MB-{RUN}-B2")
    check("同 MAC + 不同序列号：放行", st == 200, st)
    st, _ = join_anon("换网卡", f"02:00:00:00:{RUN[:2]}:22", hw_b)
    check("不同 MAC + 同序列号：放行", st == 200, st)
    st, _ = join_anon("不报序列号", mac_b, None)
    check("缺序列号无法匹配：放行", st == 200, st)

    # ------------------------------------------------------------ 禁言跟人
    mac_c = f"02:00:00:00:{RUN[:2]}:31"
    st, jc = join_anon("待禁", mac_c, f"MB-{RUN}-D")
    call("/api/session/join-channel", {"sid": jc["sid"], "channel_id": vpub2})
    st, mt = call("/api/admin/mute",
                  {"sid": j1["sid"], "target": jc["identity"], "channel_id": vpub2, "muted": True},
                  headers=ah)
    check("禁言匿名用户", st == 200 and mt.get("muted") is True, (st, mt))
    check("匿名禁言主体是设备指纹", str(mt.get("subject", "")).startswith("dev:"), mt.get("subject"))
    call("/api/session/leave", {"sid": jc["sid"]})
    st, jc2 = join_anon("重连", mac_c, f"MB-{RUN}-D")
    call("/api/session/join-channel", {"sid": jc2["sid"], "channel_id": vpub2})
    st, s1 = call(f"/api/session/channels?sid={jc2['sid']}")
    m = {x["id"]: x for x in s1.get("channels", [])}
    check("匿名禁言跨会话保留（同设备）", st == 200 and m.get(vpub2, {}).get("muted") is True, s1)
    st, jc3 = join_anon("另一台", f"02:00:00:00:{RUN[:2]}:32", f"MB-{RUN}-E")
    call("/api/session/join-channel", {"sid": jc3["sid"], "channel_id": vpub2})
    st, s2 = call(f"/api/session/channels?sid={jc3['sid']}")
    m2 = {x["id"]: x for x in s2.get("channels", [])}
    check("不同设备不被连坐", st == 200 and m2.get(vpub2, {}).get("muted") is False, s2)

    st, _ = call("/api/admin/mute",
                 {"sid": j1["sid"], "target": ju["identity"], "channel_id": vpub, "muted": True},
                 headers=ah)
    st, ju2 = join_token("只听", f"tok-listen-{RUN}", "只听二号")
    call("/api/session/join-channel", {"sid": ju2["sid"], "channel_id": vpub})
    st, s3 = call(f"/api/session/channels?sid={ju2['sid']}")
    m3 = {x["id"]: x for x in s3.get("channels", [])}
    check("认证用户禁言按 user_id 跨会话保留",
          st == 200 and m3.get(vpub, {}).get("muted") is True, s3)
finally:
    for cid in made:
        call(f"/api/admin/channels/{cid}", method="DELETE", headers=ah)

call(f"/api/roles/{rid}", method="DELETE", headers=ah)
print()
print("FAILED:", fails if fails else "none")
raise SystemExit(1 if fails else 0)
