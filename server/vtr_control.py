"""VTR Control Service —— 控制面（身份 / 频道 / 绑定 / 短期媒体凭证 / 在线管理）。

设计依据：docs/design/VTR-Design-v1.1.md
- 三种认证：匿名 / 固定 Token / 账号密码
- 频道：voice / broadcast，绑定只能 voice → broadcast
- LiveKit：一个频道一个 Room，签发短期 token；权限变更用 Server API 即时生效
"""
from __future__ import annotations

import base64
import hashlib
import hmac
import json
import os
import secrets
import sqlite3
import time
import urllib.error
import urllib.request
import uuid
from contextlib import contextmanager

from fastapi import FastAPI, HTTPException, Request
from fastapi.responses import HTMLResponse, JSONResponse
from pydantic import BaseModel, Field

# ---------------------------------------------------------------- 配置
LIVEKIT_URL = os.environ.get("VTR_LK_HTTP", "http://127.0.0.1:7880")      # 内部 HTTP
LIVEKIT_WS = os.environ.get("VTR_LK_WS", "ws://211.136.195.100:49031/livekit")
API_KEY = os.environ["VTR_API_KEY"]
API_SECRET = os.environ["VTR_API_SECRET"]
DB_PATH = os.environ.get("VTR_DB", "/var/lib/vtr/vtr.db")
TOKEN_TTL = int(os.environ.get("VTR_MEDIA_TTL", "1800"))          # 媒体凭证 30 分钟
SESSION_TTL = int(os.environ.get("VTR_SESSION_TTL", "43200"))     # 会话 12 小时
ADMIN_PASSWORD = os.environ.get("VTR_ADMIN_PASSWORD", "")
CALLSIGN_MAX = 16

app = FastAPI(title="VTR Control Service", docs_url=None, redoc_url=None)


# ---------------------------------------------------------------- JWT
def _b64(d: bytes) -> str:
    return base64.urlsafe_b64encode(d).rstrip(b"=").decode()


def jwt_sign(payload: dict, ttl: int) -> str:
    now = int(time.time())
    h = _b64(json.dumps({"alg": "HS256", "typ": "JWT"}, separators=(",", ":")).encode())
    body = dict(payload, iat=now, nbf=now, exp=now + ttl)
    p = _b64(json.dumps(body, separators=(",", ":")).encode())
    sig = _b64(hmac.new(API_SECRET.encode(), f"{h}.{p}".encode(), hashlib.sha256).digest())
    return f"{h}.{p}.{sig}"


def media_token(room: str, identity: str, name: str, can_publish: bool) -> str:
    """签发给客户端的短期 LiveKit 凭证。"""
    return jwt_sign({
        "iss": API_KEY, "sub": identity, "name": name,
        "video": {"roomJoin": True, "room": room,
                  "canPublish": can_publish, "canSubscribe": True},
    }, TOKEN_TTL)


def admin_token() -> str:
    return jwt_sign({"iss": API_KEY, "sub": "vtr-control",
                     "video": {"roomAdmin": True, "roomCreate": True, "roomList": True}}, 300)


# ---------------------------------------------------------------- LiveKit Server API
def lk_call(method: str, body: dict, timeout: float = 5) -> dict:
    req = urllib.request.Request(
        f"{LIVEKIT_URL}/twirp/livekit.RoomService/{method}",
        data=json.dumps(body).encode(),
        headers={"Authorization": "Bearer " + admin_token(),
                 "Content-Type": "application/json"},
        method="POST")
    with urllib.request.urlopen(req, timeout=timeout) as r:
        raw = r.read()
        return json.loads(raw) if raw else {}


def lk_list(room: str) -> list[dict]:
    try:
        return lk_call("ListParticipants", {"room": room}).get("participants", []) or []
    except Exception:
        return []


def lk_set_can_publish(room: str, identity: str, allowed: bool) -> bool:
    try:
        lk_call("UpdateParticipant", {"room": room, "identity": identity,
                                      "permission": {"canPublish": allowed, "canSubscribe": True}})
        return True
    except Exception:
        return False


def lk_remove(room: str, identity: str) -> bool:
    try:
        lk_call("RemoveParticipant", {"room": room, "identity": identity})
        return True
    except Exception:
        return False


def lk_delete_room(room: str) -> bool:
    try:
        lk_call("DeleteRoom", {"room": room})
        return True
    except Exception:
        return False


# ---------------------------------------------------------------- DB
def db() -> sqlite3.Connection:
    os.makedirs(os.path.dirname(DB_PATH), exist_ok=True)
    c = sqlite3.connect(DB_PATH, timeout=10)
    c.row_factory = sqlite3.Row
    c.execute("PRAGMA journal_mode=WAL")
    return c


@contextmanager
def tx():
    c = db()
    try:
        yield c
        c.commit()
    finally:
        c.close()


SCHEMA = """
CREATE TABLE IF NOT EXISTS users(
  id TEXT PRIMARY KEY, name TEXT NOT NULL, status TEXT NOT NULL DEFAULT 'active',
  created_at REAL NOT NULL);
CREATE TABLE IF NOT EXISTS credentials(
  user_id TEXT NOT NULL, kind TEXT NOT NULL, secret TEXT NOT NULL,
  created_at REAL NOT NULL, PRIMARY KEY(user_id, kind));
CREATE TABLE IF NOT EXISTS channels(
  id TEXT PRIMARY KEY, name TEXT NOT NULL, description TEXT DEFAULT '',
  tags TEXT DEFAULT '[]', kind TEXT DEFAULT 'voice', access TEXT DEFAULT 'public',
  priority INTEGER DEFAULT 50, soft_limit INTEGER DEFAULT 40,
  max_transmitters INTEGER DEFAULT 8, bindings TEXT DEFAULT '[]',
  created_at REAL NOT NULL, updated_at REAL NOT NULL);
CREATE TABLE IF NOT EXISTS channel_perms(
  user_id TEXT NOT NULL, channel_id TEXT NOT NULL,
  can_listen INTEGER DEFAULT 0, can_transmit INTEGER DEFAULT 0, can_manage INTEGER DEFAULT 0,
  PRIMARY KEY(user_id, channel_id));
CREATE TABLE IF NOT EXISTS sys_perms(
  user_id TEXT NOT NULL, perm TEXT NOT NULL, PRIMARY KEY(user_id, perm));
CREATE TABLE IF NOT EXISTS bans(
  subject TEXT PRIMARY KEY, until REAL NOT NULL, reason TEXT DEFAULT '', by TEXT DEFAULT '', at REAL NOT NULL);
CREATE TABLE IF NOT EXISTS settings(k TEXT PRIMARY KEY, v TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS sessions(
  sid TEXT PRIMARY KEY, user_id TEXT, callsign TEXT NOT NULL, identity TEXT NOT NULL UNIQUE,
  created REAL NOT NULL, last_seen REAL NOT NULL, channel_id TEXT, tx_scopes TEXT DEFAULT '[]');
CREATE TABLE IF NOT EXISTS admin_sessions(sid TEXT PRIMARY KEY, expires REAL NOT NULL);
CREATE TABLE IF NOT EXISTS audio(
  id TEXT PRIMARY KEY, channel_id TEXT NOT NULL, name TEXT NOT NULL,
  hash TEXT NOT NULL, size INTEGER NOT NULL, created_at REAL NOT NULL);
CREATE TABLE IF NOT EXISTS playback(
  channel_id TEXT PRIMARY KEY, asset_id TEXT, started_at REAL, offset_ms INTEGER DEFAULT 0,
  loop INTEGER DEFAULT 0, by TEXT, updated_at REAL);
"""


def init_db() -> None:
    with tx() as c:
        c.executescript(SCHEMA)
        if not c.execute("SELECT 1 FROM settings WHERE k='defaults_ready'").fetchone():
            now = time.time()
            c.execute("INSERT INTO settings(k,v) VALUES('defaults_ready','1')")
            c.execute("INSERT INTO settings(k,v) VALUES('audioCacheLimitMB','200')")
            # 默认频道：一个公共通话频道 + 一个全体广播频道，广播绑定到通话频道
            voice_id, bc_id = str(uuid.uuid4()), str(uuid.uuid4())
            c.execute("INSERT INTO channels(id,name,description,tags,kind,access,priority,"
                      "soft_limit,max_transmitters,bindings,created_at,updated_at) "
                      "VALUES(?,?,?,?,?,?,?,?,?,?,?,?)",
                      (voice_id, "公共频道", "默认通话频道", "[]", "voice", "public", 50, 40, 8,
                       json.dumps([bc_id]), now, now))
            c.execute("INSERT INTO channels(id,name,description,tags,kind,access,priority,"
                      "soft_limit,max_transmitters,bindings,created_at,updated_at) "
                      "VALUES(?,?,?,?,?,?,?,?,?,?,?,?)",
                      (bc_id, "全体广播", "所有人可听", "[]", "broadcast", "public", 80, 999, 4,
                       "[]", now, now))
            c.execute("INSERT INTO settings(k,v) VALUES('seed_channel',?)", (voice_id,))


# ---------------------------------------------------------------- helpers
def now() -> float:
    return time.time()


def new_id() -> str:
    return str(uuid.uuid4())


def norm_callsign(raw: str | None) -> str:
    s = (raw or "").strip()
    s = "".join(ch for ch in s if ch.isprintable() and ch not in "\r\n\t")
    return (s or "无名")[:CALLSIGN_MAX]


def hash_password(pw: str) -> str:
    salt = secrets.token_bytes(16)
    dk = hashlib.scrypt(pw.encode(), salt=salt, n=16384, r=8, p=1, dklen=32)
    return "scrypt$" + _b64(salt) + "$" + _b64(dk)


def check_password(pw: str, stored: str) -> bool:
    try:
        _, salt_b64, dk_b64 = stored.split("$")
        dk = hashlib.scrypt(pw.encode(), salt=base64.urlsafe_b64decode(salt_b64 + "=="),
                            n=16384, r=8, p=1, dklen=32)
        return hmac.compare_digest(dk, base64.urlsafe_b64decode(dk_b64 + "=="))
    except Exception:
        return False


def permissions_for(c: sqlite3.Connection, user_id: str | None, channel: sqlite3.Row) -> dict:
    """某用户在某频道的权限。匿名的公共频道默认可听可说。"""
    if user_id is None:
        if channel["access"] == "public":
            return {"listen": True, "transmit": True, "manage": False}
        return {"listen": False, "transmit": False, "manage": False}
    row = c.execute("SELECT * FROM channel_perms WHERE user_id=? AND channel_id=?",
                    (user_id, channel["id"])).fetchone()
    if row:
        return {"listen": bool(row["can_listen"]), "transmit": bool(row["can_transmit"]),
                "manage": bool(row["can_manage"])}
    if channel["access"] == "public":
        return {"listen": True, "transmit": True, "manage": False}
    return {"listen": False, "transmit": False, "manage": False}


def has_sys(c: sqlite3.Connection, user_id: str | None, perm: str) -> bool:
    if user_id is None:
        return False
    return c.execute("SELECT 1 FROM sys_perms WHERE user_id=? AND perm=?",
                     (user_id, perm)).fetchone() is not None


def visible_channels(c: sqlite3.Connection, user_id: str | None) -> list[dict]:
    out = []
    for ch in c.execute("SELECT * FROM channels ORDER BY kind DESC, priority DESC, name").fetchall():
        p = permissions_for(c, user_id, ch)
        if not (p["listen"] or p["manage"]):
            continue
        out.append({"id": ch["id"], "name": ch["name"], "kind": ch["kind"],
                    "access": ch["access"], "priority": ch["priority"],
                    "tags": json.loads(ch["tags"] or "[]"), "description": ch["description"],
                    "permissions": p})
    return out


def get_session(c: sqlite3.Connection, sid: str) -> sqlite3.Row:
    s = c.execute("SELECT * FROM sessions WHERE sid=?", (sid,)).fetchone()
    if not s:
        raise HTTPException(401, "会话不存在或已失效")
    if now() - s["last_seen"] > SESSION_TTL:
        c.execute("DELETE FROM sessions WHERE sid=?", (sid,))
        raise HTTPException(401, "会话已过期")
    c.execute("UPDATE sessions SET last_seen=? WHERE sid=?", (now(), sid))
    return s


# ---------------------------------------------------------------- models
class JoinIn(BaseModel):
    mode: str = Field(pattern="^(anon|token|account)$")
    callsign: str | None = None
    token: str | None = None
    username: str | None = None
    password: str | None = None


class SelectIn(BaseModel):
    sid: str
    channel_id: str


class ChannelIn(BaseModel):
    name: str
    kind: str = "voice"
    description: str = ""
    tags: list[str] = []
    access: str = "public"
    priority: int = 50
    soft_limit: int = 40
    max_transmitters: int = 8
    bindings: list[str] = []


class GrantIn(BaseModel):
    user_id: str
    listen: bool = False
    transmit: bool = False
    manage: bool = False


class KickIn(BaseModel):
    sid: str
    target: str            # 目标 identity 或 sid
    reason: str = ""
    hours: int = 24


class MuteIn(BaseModel):
    sid: str
    target: str
    channel_id: str
    muted: bool = True


class MoveIn(BaseModel):
    sid: str
    target: str
    to_channel: str


# ---------------------------------------------------------------- 会话与认证
@app.get("/healthz")
def healthz():
    with tx() as c:
        n = c.execute("SELECT COUNT(*) c FROM channels").fetchone()["c"]
    return {"ok": True, "channels": n, "ttl": TOKEN_TTL}


@app.post("/api/session/join")
def join(body: JoinIn):
    with tx() as c:
        user_id, name = None, None
        if body.mode == "anon":
            anon_on = c.execute("SELECT v FROM settings WHERE k='allow_anon'").fetchone()
            if anon_on and anon_on["v"] == "0":
                raise HTTPException(403, "本服务器未开放匿名接入")
            callsign = norm_callsign(body.callsign)
        elif body.mode == "token":
            if not body.token:
                raise HTTPException(400, "缺少 Token")
            row = c.execute("SELECT * FROM credentials WHERE kind='token'").fetchall()
            hit = None
            for r in row:
                if hmac.compare_digest(r["secret"], hashlib.sha256(body.token.encode()).hexdigest()):
                    hit = r
                    break
            if not hit:
                raise HTTPException(403, "Token 无效")
            user = c.execute("SELECT * FROM users WHERE id=? AND status='active'",
                             (hit["user_id"],)).fetchone()
            if not user:
                raise HTTPException(403, "用户已禁用")
            user_id, name = user["id"], user["name"]
            callsign = norm_callsign(body.callsign or name)
        else:
            if not body.username or not body.password:
                raise HTTPException(400, "缺少用户名或密码")
            user = c.execute("SELECT * FROM users WHERE name=? AND status='active'",
                             (body.username,)).fetchone()
            cred = c.execute("SELECT * FROM credentials WHERE user_id=? AND kind='password'",
                             (user["id"],)).fetchone() if user else None
            if not user or not cred or not check_password(body.password, cred["secret"]):
                raise HTTPException(403, "用户名或密码错误")
            user_id, name = user["id"], user["name"]
            callsign = norm_callsign(body.callsign or name)

        if user_id:
            ban = c.execute("SELECT * FROM bans WHERE subject=? AND until>?",
                            (user_id, now())).fetchone()
            if ban:
                raise HTTPException(403, f"你已被移出本次行动，{int((ban['until']-now())/3600+1)} 小时后可再次加入")

        sid = secrets.token_urlsafe(18)
        identity = f"u-{sid[:10]}"
        c.execute("INSERT INTO sessions(sid,user_id,callsign,identity,created,last_seen) "
                  "VALUES(?,?,?,?,?,?)", (sid, user_id, callsign, identity, now(), now()))
        chans = visible_channels(c, user_id)
        return {"sid": sid, "identity": identity, "callsign": callsign,
                "user": None if not user_id else {"id": user_id, "name": name},
                "channels": chans,
                "server": {"ws": LIVEKIT_WS,
                           "audioCacheLimitMB": int((c.execute("SELECT v FROM settings WHERE k='audioCacheLimitMB'").fetchone() or {"v": 200})["v"])}}


@app.post("/api/session/leave")
def leave(body: SelectIn | None = None, sid: str | None = None):
    s = body.sid if body else sid
    with tx() as c:
        row = c.execute("SELECT * FROM sessions WHERE sid=?", (s,)).fetchone()
        if row:
            for ch in c.execute("SELECT id FROM channels").fetchall():
                lk_remove(ch["id"], row["identity"])
            c.execute("DELETE FROM sessions WHERE sid=?", (s,))
    return {"ok": True}


# ---------------------------------------------------------------- 配方
@app.post("/api/session/select-channel")
def select_channel(body: SelectIn):
    with tx() as c:
        s = get_session(c, body.sid)
        ch = c.execute("SELECT * FROM channels WHERE id=?", (body.channel_id,)).fetchone()
        if not ch:
            raise HTTPException(404, "频道不存在")
        p = permissions_for(c, s["user_id"], ch)
        if not (p["listen"] or p["manage"]):
            raise HTTPException(403, "无权进入该频道")

        sources, seen = [], set()
        for bid in json.loads(ch["bindings"] or "[]"):
            bc = c.execute("SELECT * FROM channels WHERE id=? AND kind='broadcast'", (bid,)).fetchone()
            if not bc:
                continue
            bp = permissions_for(c, s["user_id"], bc)
            if not bp["listen"]:
                continue
            sources.append({"channelId": bc["id"], "name": bc["name"],
                            "priority": bc["priority"],
                            "token": media_token(bc["id"], s["identity"], s["callsign"], False)})
            seen.add(bid)

        recipe = {
            "version": int(now() * 1000),
            "talk": {"channelId": ch["id"], "name": ch["name"],
                     "talkAllowed": p["transmit"],
                     "token": media_token(ch["id"], s["identity"], s["callsign"], p["transmit"])},
            "bindings": sources,
        }
        c.execute("UPDATE sessions SET channel_id=?, tx_scopes=? WHERE sid=?",
                  (ch["id"], json.dumps([ch["id"]]), body.sid))
        return recipe


# ---------------------------------------------------------------- BGM（广播频道的播放列表）
AUDIO_DIR = os.environ.get("VTR_AUDIO_DIR", "/var/lib/vtr/audio")


def _audio_dir() -> str:
    os.makedirs(AUDIO_DIR, exist_ok=True)
    return AUDIO_DIR


@app.get("/api/channels/{cid}/audio")
def audio_list(cid: str, sid: str):
    with tx() as c:
        s = get_session(c, sid)
        ch = c.execute("SELECT * FROM channels WHERE id=?", (cid,)).fetchone()
        if not ch:
            raise HTTPException(404, "频道不存在")
        if not permissions_for(c, s["user_id"], ch)["listen"]:
            raise HTTPException(403, "无权收听该频道")
        rows = c.execute("SELECT id,name,hash,size,created_at FROM audio WHERE channel_id=? ORDER BY created_at",
                         (cid,)).fetchall()
        st = c.execute("SELECT * FROM playback WHERE channel_id=?", (cid,)).fetchone()
        pb = None
        if st and st["asset_id"]:
            pb = {"assetId": st["asset_id"], "startedAt": st["started_at"],
                  "offsetMs": st["offset_ms"], "loop": bool(st["loop"]), "by": st["by"]}
        return {"assets": [dict(r) for r in rows], "playback": pb,
                "cacheLimitMB": int((c.execute("SELECT v FROM settings WHERE k='audioCacheLimitMB'").fetchone() or {"v": 200})["v"])}


@app.post("/api/channels/{cid}/audio")
async def audio_upload(cid: str, request: Request, sid: str, name: str):
    """客户端上传：请求体就是文件字节，文件名走 query。"""
    body = await request.body()
    if not body or len(body) > 40 * 1024 * 1024:
        raise HTTPException(400, "文件为空或超过 40 MB")
    with tx() as c:
        s = get_session(c, sid)
        ch = c.execute("SELECT * FROM channels WHERE id=?", (cid,)).fetchone()
        if not ch or ch["kind"] != "broadcast":
            raise HTTPException(400, "只有广播频道可以放音频")
        if not permissions_for(c, s["user_id"], ch)["manage"]:
            raise HTTPException(403, "需要该频道的 manage 权限")
        h = hashlib.sha256(body).hexdigest()
        path = os.path.join(_audio_dir(), h)
        if not os.path.exists(path):
            with open(path, "wb") as f:
                f.write(body)
        aid = str(uuid.uuid4())
        c.execute("INSERT INTO audio(id,channel_id,name,hash,size,created_at) VALUES(?,?,?,?,?,?)",
                  (aid, cid, name[:80], h, len(body), now()))
        return {"id": aid, "hash": h, "size": len(body)}


@app.get("/api/audio/{aid}")
def audio_download(aid: str, sid: str):
    with tx() as c:
        s = get_session(c, sid)
        row = c.execute("SELECT * FROM audio WHERE id=?", (aid,)).fetchone()
        if not row:
            raise HTTPException(404, "音频不存在")
        ch = c.execute("SELECT * FROM channels WHERE id=?", (row["channel_id"],)).fetchone()
        if not ch or not permissions_for(c, s["user_id"], ch)["listen"]:
            raise HTTPException(403, "无权下载")
        path = os.path.join(_audio_dir(), row["hash"])
    if not os.path.exists(path):
        raise HTTPException(410, "文件已丢失")
    from fastapi.responses import FileResponse
    return FileResponse(path, media_type="application/octet-stream", filename=row["name"])


@app.delete("/api/channels/{cid}/audio/{aid}")
def audio_delete(cid: str, aid: str, sid: str):
    with tx() as c:
        s = get_session(c, sid)
        ch = c.execute("SELECT * FROM channels WHERE id=?", (cid,)).fetchone()
        if not ch or not permissions_for(c, s["user_id"], ch)["manage"]:
            raise HTTPException(403, "需要 manage 权限")
        c.execute("DELETE FROM audio WHERE id=? AND channel_id=?", (aid, cid))
        return {"ok": True}


@app.post("/api/channels/{cid}/playback")
def playback_set(cid: str, body: dict, sid: str):
    with tx() as c:
        s = get_session(c, sid)
        ch = c.execute("SELECT * FROM channels WHERE id=?", (cid,)).fetchone()
        if not ch or ch["kind"] != "broadcast":
            raise HTTPException(400, "只有广播频道能播放")
        if not permissions_for(c, s["user_id"], ch)["listen"]:
            raise HTTPException(403, "无权收听该频道")
        aid = body.get("assetId")
        if aid:
            row = c.execute("SELECT * FROM audio WHERE id=? AND channel_id=?", (aid, cid)).fetchone()
            if not row:
                raise HTTPException(404, "该音频不在这个频道里")
        c.execute("INSERT OR REPLACE INTO playback(channel_id,asset_id,started_at,offset_ms,loop,by,updated_at) "
                  "VALUES(?,?,?,?,?,?,?)",
                  (cid, aid, now(), int(body.get("offsetMs") or 0), int(bool(body.get("loop"))),
                   s["callsign"], now()))
        return {"ok": True, "assetId": aid, "startedAt": now()}


@app.get("/api/channels")
def list_channels(sid: str):
    with tx() as c:
        s = get_session(c, sid)
        return {"channels": visible_channels(c, s["user_id"])}


@app.post("/api/session/members")
def members(body: dict):
    """在线成员（按频道聚合）。供客户端成员列表使用。"""
    sid = body.get("sid")
    with tx() as c:
        get_session(c, sid)
        out = {}
        for ch in c.execute("SELECT id,name,kind FROM channels").fetchall():
            ps = lk_list(ch["id"])
            if ps:
                out[ch["id"]] = {"name": ch["name"], "members":
                                 [{"identity": p.get("identity"), "name": p.get("name"),
                                   "joinedAt": p.get("joinedAt")} for p in ps]}
        return {"rooms": out}


# ---------------------------------------------------------------- 管理操作
def is_admin(request: Request) -> bool:
    sid = request.headers.get("x-vtr-admin") or request.cookies.get("vtr_admin")
    if not sid:
        return False
    with tx() as c:
        row = c.execute("SELECT * FROM admin_sessions WHERE sid=?", (sid,)).fetchone()
        return bool(row) and row["expires"] > now()


def require_admin(request: Request) -> None:
    if not is_admin(request):
        raise HTTPException(401, "需要管理员登录")


@app.post("/api/admin/kick")
def admin_kick(body: KickIn, request: Request):
    """踢出：管理员会话，或持有 member.kick 系统权限的普通会话。"""
    with tx() as c:
        admin = get_session(c, body.sid)
        if not is_admin(request) and not has_sys(c, admin["user_id"], "member.kick"):
            raise HTTPException(403, "缺少 member.kick 权限")
        target = c.execute("SELECT * FROM sessions WHERE identity=? OR sid=?",
                           (body.target, body.target)).fetchone()
        if not target:
            raise HTTPException(404, "目标不在线")
        for ch in c.execute("SELECT id FROM channels").fetchall():
            lk_remove(ch["id"], target["identity"])
        subject = target["user_id"] or target["identity"]
        c.execute("INSERT OR REPLACE INTO bans(subject,until,reason,by,at) VALUES(?,?,?,?,?)",
                  (subject, now() + body.hours * 3600, body.reason, admin["callsign"], now()))
        c.execute("DELETE FROM sessions WHERE sid=?", (target["sid"],))
        return {"ok": True, "identity": target["identity"], "ban_hours": body.hours}


@app.post("/api/admin/mute")
def admin_mute(body: MuteIn, request: Request):
    with tx() as c:
        admin = get_session(c, body.sid)
        target = c.execute("SELECT * FROM sessions WHERE identity=? OR sid=?",
                           (body.target, body.target)).fetchone()
        if not target:
            raise HTTPException(404, "目标不在线")
        ch = c.execute("SELECT * FROM channels WHERE id=?", (body.channel_id,)).fetchone()
        if not ch:
            raise HTTPException(404, "频道不存在")
        if not is_admin(request) and not permissions_for(c, admin["user_id"], ch)["manage"]:
            raise HTTPException(403, "无权管理该频道")
        ok = lk_set_can_publish(ch["id"], target["identity"], not body.muted)
        return {"ok": ok, "muted": body.muted}


@app.post("/api/admin/move")
def admin_move(body: MoveIn, request: Request):
    with tx() as c:
        admin = get_session(c, body.sid)
        target = c.execute("SELECT * FROM sessions WHERE identity=? OR sid=?",
                           (body.target, body.target)).fetchone()
        dest = c.execute("SELECT * FROM channels WHERE id=?", (body.to_channel,)).fetchone()
        if not target or not dest:
            raise HTTPException(404, "目标或频道不存在")
        p = permissions_for(c, admin["user_id"], dest)
        if not is_admin(request) and not p["manage"]:
            raise HTTPException(403, "无权管理目标频道")
        # LiveKit 不能直接搬人：先从所有房间移除，客户端收到 disconnected 后重新选频道
        for ch in c.execute("SELECT id FROM channels").fetchall():
            lk_remove(ch["id"], target["identity"])
        c.execute("UPDATE sessions SET channel_id=? WHERE sid=?", (dest["id"], target["sid"]))
        return {"ok": True, "to": dest["id"], "note": "客户端需重新 select-channel 以加入目标频道"}


@app.post("/api/admin/channels")
def admin_create_channel(body: ChannelIn, request: Request):
    require_admin(request)
    if body.kind not in ("voice", "broadcast"):
        raise HTTPException(400, "kind 只能是 voice 或 broadcast")
    if body.kind == "broadcast" and body.bindings:
        raise HTTPException(400, "广播频道不允许绑定任何频道")
    with tx() as c:
        cid = new_id()
        c.execute("INSERT INTO channels(id,name,description,tags,kind,access,priority,soft_limit,"
                  "max_transmitters,bindings,created_at,updated_at) VALUES(?,?,?,?,?,?,?,?,?,?,?,?)",
                  (cid, body.name, body.description, json.dumps(body.tags), body.kind, body.access,
                   body.priority, body.soft_limit, body.max_transmitters,
                   json.dumps(body.bindings), now(), now()))
        return {"id": cid}


@app.patch("/api/admin/channels/{cid}")
def admin_patch_channel(cid: str, body: dict, request: Request):
    require_admin(request)
    allowed = {"name", "description", "tags", "access", "priority", "soft_limit",
               "max_transmitters", "bindings"}
    patch = {k: v for k, v in body.items() if k in allowed}
    if not patch:
        return {"ok": True, "changed": 0}
    with tx() as c:
        ch = c.execute("SELECT * FROM channels WHERE id=?", (cid,)).fetchone()
        if not ch:
            raise HTTPException(404, "频道不存在")
        if ch["kind"] == "broadcast" and "bindings" in patch:
            raise HTTPException(400, "广播频道不允许绑定")
        sets = ", ".join(f"{k}=?" for k in patch) + ", updated_at=?"
        vals = [json.dumps(v) if isinstance(v, (list, dict)) else v for v in patch.values()]
        c.execute(f"UPDATE channels SET {sets} WHERE id=?", (*vals, now(), cid))
        return {"ok": True, "changed": len(patch)}


@app.delete("/api/admin/channels/{cid}")
def admin_delete_channel(cid: str, request: Request):
    require_admin(request)
    with tx() as c:
        ch = c.execute("SELECT * FROM channels WHERE id=?", (cid,)).fetchone()
        if not ch:
            raise HTTPException(404, "频道不存在")
        for row in c.execute("SELECT id FROM channels WHERE bindings LIKE ?", (f"%{cid}%",)).fetchall():
            c.execute("UPDATE channels SET bindings=? WHERE id=?",
                      (json.dumps([b for b in json.loads(
                          c.execute("SELECT bindings FROM channels WHERE id=?", (row["id"],)).fetchone()["bindings"])
                          if b != cid]), row["id"]))
        c.execute("DELETE FROM channels WHERE id=?", (cid,))
        c.execute("DELETE FROM channel_perms WHERE channel_id=?", (cid,))
    lk_delete_room(cid)
    return {"ok": True}


@app.post("/api/admin/grants")
def admin_grant(body: GrantIn, request: Request, cid: str):
    require_admin(request)
    with tx() as c:
        c.execute("INSERT OR REPLACE INTO channel_perms(user_id,channel_id,can_listen,can_transmit,can_manage) "
                  "VALUES(?,?,?,?,?)", (body.user_id, cid, int(body.listen), int(body.transmit), int(body.manage)))
        return {"ok": True}


@app.post("/api/admin/users")
def admin_create_user(body: dict, request: Request):
    require_admin(request)
    name = (body.get("name") or "").strip()
    if not name:
        raise HTTPException(400, "缺少用户名")
    with tx() as c:
        uid = new_id()
        c.execute("INSERT INTO users(id,name,status,created_at) VALUES(?,?, 'active', ?)",
                  (uid, name[:32], now()))
        if body.get("password"):
            c.execute("INSERT INTO credentials(user_id,kind,secret,created_at) VALUES(?, 'password', ?, ?)",
                      (uid, hash_password(body["password"]), now()))
        if body.get("token"):
            c.execute("INSERT INTO credentials(user_id,kind,secret,created_at) VALUES(?, 'token', ?, ?)",
                      (uid, hashlib.sha256(body["token"].encode()).hexdigest(), now()))
        return {"id": uid}


@app.post("/api/admin/login")
def admin_login(body: dict):
    pw = body.get("password") or ""
    if not ADMIN_PASSWORD or not hmac.compare_digest(pw, ADMIN_PASSWORD):
        raise HTTPException(403, "口令错误")
    sid = secrets.token_urlsafe(24)
    with tx() as c:
        c.execute("INSERT INTO admin_sessions(sid,expires) VALUES(?,?)", (sid, now() + 8 * 3600))
    return {"admin": sid}


@app.get("/api/admin/state")
def admin_state(request: Request):
    require_admin(request)
    with tx() as c:
        users = [dict(r) for r in c.execute("SELECT id,name,status FROM users").fetchall()]
        chans = [dict(r) for r in c.execute("SELECT * FROM channels").fetchall()]
        online = [dict(r) for r in c.execute("SELECT sid,user_id,callsign,identity,channel_id FROM sessions").fetchall()]
        bans = [dict(r) for r in c.execute("SELECT * FROM bans").fetchall()]
    return {"users": users, "channels": chans, "online": online, "bans": bans}


@app.get("/admin", response_class=HTMLResponse)
def admin_page():
    return ADMIN_HTML


ADMIN_HTML = """<!doctype html><html lang="zh"><head><meta charset="utf-8">
<title>VTR 管理</title><style>
body{background:#111;color:#ddd;font:14px/1.5 system-ui;margin:0;padding:24px;max-width:1000px}
h1,h2{font-weight:500;margin:24px 0 8px}
table{border-collapse:collapse;width:100%;margin-top:8px}
td,th{border-bottom:1px solid #262626;padding:6px 8px;text-align:left;font-weight:400}
button{background:#222;color:#eee;border:1px solid #3a3a3a;border-radius:6px;padding:6px 12px;cursor:pointer}
button.danger{border-color:#5a2626;color:#ff9b9b}
input,select{background:#1a1a1a;border:1px solid #3a3a3a;color:#eee;border-radius:6px;padding:6px 10px}
.row{display:flex;gap:8px;flex-wrap:wrap;align-items:center;margin:8px 0}
.muted{color:#888}</style></head><body>
<h1>VTR 管理后台</h1>
<div id="login"><input id="pw" type="password" placeholder="管理员口令"><button onclick="login()">登录</button></div>
<div id="panel" style="display:none">
  <h2>新建频道</h2>
  <div class="row">
    <input id="cname" placeholder="频道名">
    <select id="ckind"><option value="voice">通话频道</option><option value="broadcast">广播频道</option></select>
    <select id="caccess"><option value="public">公开</option><option value="restricted">受限</option></select>
    <input id="cprio" type="number" value="50" style="width:80px" title="优先级">
    <button onclick="createChannel()">创建</button>
  </div>
  <div class="row muted">通话频道可绑定多个广播频道；广播频道不绑定任何东西。</div>
  <h2>频道</h2><div id="channels"></div>
  <h2>用户</h2><div id="users"></div>
  <h2>在线</h2><div id="online"></div>
</div>
<script>
let A=localStorage.getItem('vtr_admin')||'';
const H=()=>({'content-type':'application/json','x-vtr-admin':A});
async function login(){const r=await fetch('/api/admin/login',{method:'POST',headers:{'content-type':'application/json'},body:JSON.stringify({password:pw.value})});
 if(!r.ok){alert('口令错误');return} A=(await r.json()).admin; localStorage.setItem('vtr_admin',A); load()}
async function createChannel(){
 const name=cname.value.trim(); if(!name){alert('填频道名');return}
 const body={name,kind:ckind.value,access:caccess.value,priority:parseInt(cprio.value||'50')};
 const r=await fetch('/api/admin/channels',{method:'POST',headers:H(),body:JSON.stringify(body)});
 if(!r.ok){alert('创建失败: '+await r.text());return} cname.value=''; load()}
async function delChannel(id,name){ if(!confirm('删除频道 '+name+'？')) return;
 const r=await fetch('/api/admin/channels/'+id,{method:'DELETE',headers:H()}); if(!r.ok) alert(await r.text()); load()}
async function bind(voiceId){
 const sel=[...document.querySelectorAll('.bind-'+voiceId+':checked')].map(x=>x.value);
 const r=await fetch('/api/admin/channels/'+voiceId,{method:'PATCH',headers:H(),body:JSON.stringify({bindings:sel})});
 if(!r.ok) alert(await r.text()); load()}
async function load(){const r=await fetch('/api/admin/state',{headers:H()});
 if(!r.ok){document.getElementById('login').style.display='block';return}
 document.getElementById('login').style.display='none';document.getElementById('panel').style.display='block';
 const s=await r.json(); const bcs=s.channels.filter(c=>c.kind==='broadcast');
 let h='<table><tr><th>名称</th><th>类型</th><th>访问</th><th>绑定</th><th></th></tr>';
 for(const c of s.channels){
   const bound=JSON.parse(c.bindings||'[]');
   let bindHtml='—';
   if(c.kind==='voice'){ bindHtml=bcs.map(b=>`<label style="margin-right:8px"><input type="checkbox" class="bind-${c.id}" value="${b.id}" ${bound.includes(b.id)?'checked':''}>${b.name}</label>`).join('')+` <button onclick="bind('${c.id}')">保存绑定</button>` }
   h+=`<tr><td>${c.name}</td><td>${c.kind}</td><td>${c.access}</td><td>${bindHtml}</td>
       <td><button class="danger" onclick="delChannel('${c.id}','${c.name}')">删除</button></td></tr>`}
 h+='</table>'; document.getElementById('channels').innerHTML=h;
 let u='<table><tr><th>名称</th><th>状态</th></tr>';
 for(const x of s.users) u+=`<tr><td>${x.name}</td><td>${x.status}</td></tr>`;
 document.getElementById('users').innerHTML=u+'</table>';
 let o='<table><tr><th>呼号</th><th>身份</th><th>频道</th></tr>';
 for(const x of s.online) o+=`<tr><td>${x.callsign}</td><td>${x.identity}</td><td>${x.channel_id||'-'}</td></tr>`;
 document.getElementById('online').innerHTML=o+'</table>'}
if(A)load();
</script></body></html>"""


@app.on_event("startup")
def _startup():
    init_db()

if __name__ == "__main__":
    import uvicorn
    uvicorn.run(app, host="0.0.0.0", port=int(os.environ.get("VTR_PORT", "49060")))
