"""VTR Control Service —— 控制面（身份 / 频道 / 绑定 / 短期媒体凭证 / 在线管理）。

设计依据：docs/design/VTR-Design-v1.3.1.md
- 三种认证：匿名 / 固定 Token / 账号密码
- 频道：voice / broadcast，绑定只能 voice → broadcast
- LiveKit：一个频道一个 Room，签发短期 token；权限变更用 Server API 即时生效

多频道模型（2026-11）：
- 一个会话可以同时加入多个频道「收听」，成员关系存在 session_channels；
- 主频道（发射频道）全局唯一，存在 sessions.tx_channel_id（可为空）；
- sessions.channel_id 仅作为旧字段镜像发射频道，新代码不要读它做判断；
- 旧接口 /api/session/select-channel 语义 = 加入并设为主频道（收发）。

v1.2.1 边界（指挥官 2026-11-07 最终拍板）：
- 频道准入由角色决定，管理员可进入所有频道，无角色限制的频道允许所有用户（含匿名）；广播频道只收听；
- 绑定广播的接收由「所在频道绑定了它」推导，不再校验广播频道的 listen（D02）；
- 匿名封禁按组合设备指纹（MAC + 主板/系统盘序列号）判定，两者都匹配才算同一设备（D24）；
- 播放控制见设计 §6：必须是当前主动广播成员。
- **禁言按用户全局记**（subject = user_id 或 dev:<设备指纹>，不再带 channel_id）：
  被禁言者仍可加入/退出/切换频道，但签发的 token 一律 canPublish=false；
- **广播频道是独占频道**：进入任一广播频道时清空该会话其它所有频道，只在该广播频道收听；
  独占期间 `join-channel`（右击加入收听）其它频道返回 403；`select-channel`（双击）则自动退出广播并切换。
"""
from __future__ import annotations

import asyncio
import base64
import hashlib
import hmac
import json
import logging
import os
import re
import secrets
import sqlite3
import threading
import subprocess
import time
import urllib.error
import urllib.request
import uuid
from contextlib import contextmanager
from functools import lru_cache

from fastapi import FastAPI, HTTPException, Request, WebSocket, WebSocketDisconnect
from fastapi.responses import FileResponse, HTMLResponse, JSONResponse
from pydantic import BaseModel, Field

try:
    from server import stt_service as stt_mod
except ImportError:
    import stt_service as stt_mod

# ---------------------------------------------------------------- 配置
LIVEKIT_URL = os.environ.get("VTR_LK_HTTP", "http://127.0.0.1:7880")      # 内部 HTTP
LIVEKIT_WS = os.environ.get("VTR_LK_WS", "ws://211.136.195.100:49031/livekit")
API_KEY = os.environ.get("VTR_API_KEY", "")
API_SECRET = os.environ.get("VTR_API_SECRET", "")
DB_PATH = os.environ.get("VTR_DB", "/var/lib/vtr/vtr.db")
TOKEN_TTL = int(os.environ.get("VTR_MEDIA_TTL", "1800"))          # 媒体凭证 30 分钟
SESSION_TTL = int(os.environ.get("VTR_SESSION_TTL", "300"))     # 会话存活 = 心跳容错窗口（5 分钟），不是登录有效期
# 统一身份与权限表（旧独立管理员口令入口已移除）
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
                  "canPublish": can_publish, "canSubscribe": True, "canPublishData": False},
    }, TOKEN_TTL)


def admin_token(room: str | None = None) -> str:
    video: dict[str, object] = {"roomAdmin": True, "roomCreate": True, "roomList": True}
    if room:
        # LiveKit scopes admin grants to the room named in the token.
        video["room"] = room
    return jwt_sign({"iss": API_KEY, "sub": "vtr-control", "video": video}, 300)


# ---------------------------------------------------------------- LiveKit Server API
def lk_call(method: str, body: dict, timeout: float = 5, room: str | None = None) -> dict:
    req = urllib.request.Request(
        f"{LIVEKIT_URL}/twirp/livekit.RoomService/{method}",
        data=json.dumps(body).encode(),
        headers={"Authorization": "Bearer " + admin_token(room or body.get("room")),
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
                                      "permission": {"canPublish": allowed, "canSubscribe": True, "canPublishData": False}})
        return True
    except Exception:
        return False


def _lk_absent(exc: Exception) -> bool:
    """Removal is idempotent: absent room/participant is success, not failure."""
    text = str(exc).lower()
    if "404" in text or "not found" in text or "does not exist" in text or "not_found" in text:
        return True
    return isinstance(exc, urllib.error.HTTPError) and exc.code == 404


def lk_remove(room: str, identity: str) -> bool:
    try:
        lk_call("RemoveParticipant", {"room": room, "identity": identity})
        return True
    except Exception as exc:
        if _lk_absent(exc):
            return True
        logging.warning("RemoveParticipant failed for %s/%s: %s", room, identity, exc)
        return False


def lk_delete_room(room: str) -> bool:
    try:
        lk_call("DeleteRoom", {"room": room})
        return True
    except Exception as exc:
        if _lk_absent(exc):
            return True  # deleting an absent room is a no-op
        logging.warning("DeleteRoom failed for %s: %s", room, exc)
        return False


# ---------------------------------------------------------------- DB
_db_dir_ready = False


def db() -> sqlite3.Connection:
    global _db_dir_ready
    if not _db_dir_ready:
        os.makedirs(os.path.dirname(DB_PATH) or ".", exist_ok=True)
        _db_dir_ready = True
    c = sqlite3.connect(DB_PATH, timeout=10)
    c.row_factory = sqlite3.Row
    c.execute("PRAGMA busy_timeout=10000")
    c.execute("PRAGMA synchronous=NORMAL")
    return c


@contextmanager
def read_db():
    """只读或轻量心跳读取：不遍历全表重算 recipe_versions；仅在确实触发写入（如 15s 心跳）时提交。"""
    c = db()
    try:
        yield c
        if c.in_transaction:
            c.commit()
    finally:
        c.close()


@contextmanager
def tx():
    c = db()
    try:
        yield c
        c.commit()
    finally:
        c.close()


def sync_all_recipe_versions(c: sqlite3.Connection) -> None:
    """仅在管理员变更频道绑定/角色权限/禁言等全局配置后调用，持久化受影响会话的配方版本。"""
    for session in c.execute("SELECT * FROM sessions").fetchall():
        recipe_version(c, session)


SCHEMA = """
CREATE TABLE IF NOT EXISTS users(
  id TEXT PRIMARY KEY, name TEXT NOT NULL, status TEXT NOT NULL DEFAULT 'active',
  created_at REAL NOT NULL,
  kind TEXT NOT NULL DEFAULT 'permanent');      -- temp = 指纹临时用户，permanent = 已转正
CREATE TABLE IF NOT EXISTS credentials(
  user_id TEXT NOT NULL, kind TEXT NOT NULL, secret TEXT NOT NULL,
  created_at REAL NOT NULL, expires_at REAL, PRIMARY KEY(user_id, kind));
CREATE TABLE IF NOT EXISTS user_devices(        -- 当前生效的临时身份绑定（一机一行）
  user_id TEXT NOT NULL, fp_hash TEXT NOT NULL, first_seen REAL NOT NULL, last_seen REAL NOT NULL,
  PRIMARY KEY(fp_hash));
CREATE TABLE IF NOT EXISTS device_history(      -- 退役绑定：转正/换机后仍可查「这台机器曾经是谁」
  user_id TEXT NOT NULL, fp_hash TEXT NOT NULL, first_seen REAL NOT NULL, last_seen REAL NOT NULL,
  retired_at REAL NOT NULL, PRIMARY KEY(fp_hash, user_id));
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
-- Legacy per-user grants are retained solely for rollback; RBAC never reads them.
CREATE TABLE IF NOT EXISTS roles(
  id TEXT PRIMARY KEY, name TEXT NOT NULL UNIQUE, description TEXT DEFAULT '',
  is_admin INTEGER NOT NULL DEFAULT 0, created_at REAL NOT NULL);
CREATE TABLE IF NOT EXISTS role_members(
  role_id TEXT NOT NULL, user_id TEXT NOT NULL, PRIMARY KEY(role_id,user_id));
CREATE TABLE IF NOT EXISTS channel_roles(
  channel_id TEXT NOT NULL, role_id TEXT NOT NULL, PRIMARY KEY(channel_id,role_id));
CREATE TABLE IF NOT EXISTS sys_perms(
  user_id TEXT NOT NULL, perm TEXT NOT NULL, PRIMARY KEY(user_id, perm));
CREATE TABLE IF NOT EXISTS bans(
  subject TEXT PRIMARY KEY, until REAL NOT NULL, reason TEXT DEFAULT '', by TEXT DEFAULT '', at REAL NOT NULL);
CREATE TABLE IF NOT EXISTS settings(k TEXT PRIMARY KEY, v TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS sessions(
  sid TEXT PRIMARY KEY, user_id TEXT, callsign TEXT NOT NULL, identity TEXT NOT NULL UNIQUE,
  created REAL NOT NULL, last_seen REAL NOT NULL,
  channel_id TEXT, tx_scopes TEXT DEFAULT '[]',
  tx_channel_id TEXT,                        -- 唯一发射频道；channel_id 为兼容镜像
  device_fp TEXT);                           -- 设备指纹（SHA-256(规范化 MAC) 截断），匿名封禁用
CREATE TABLE IF NOT EXISTS session_channels(
  sid TEXT NOT NULL, channel_id TEXT NOT NULL, joined_at REAL NOT NULL,
  PRIMARY KEY(sid, channel_id));
CREATE TABLE IF NOT EXISTS recipe_versions(
  sid TEXT PRIMARY KEY, fingerprint TEXT NOT NULL, version INTEGER NOT NULL);
CREATE TABLE IF NOT EXISTS session_mutes(
  sid TEXT NOT NULL, channel_id TEXT NOT NULL, at REAL NOT NULL, by TEXT DEFAULT '',
  PRIMARY KEY(sid, channel_id));              -- 旧表，仅用于迁移，新代码不读写
CREATE TABLE IF NOT EXISTS person_mutes(
  subject TEXT PRIMARY KEY, at REAL NOT NULL, by TEXT DEFAULT '');
                                               -- 用户级禁言：user_id 或 dev:<指纹>，全局生效
CREATE INDEX IF NOT EXISTS idx_session_channels_channel ON session_channels(channel_id);
CREATE INDEX IF NOT EXISTS idx_role_members_user ON role_members(user_id);
CREATE INDEX IF NOT EXISTS idx_sessions_user ON sessions(user_id);
CREATE INDEX IF NOT EXISTS idx_sessions_last_seen ON sessions(last_seen);
CREATE INDEX IF NOT EXISTS idx_sessions_device_fp ON sessions(device_fp);
CREATE INDEX IF NOT EXISTS idx_channel_roles_role ON channel_roles(role_id);
CREATE INDEX IF NOT EXISTS idx_user_devices_user ON user_devices(user_id);
CREATE INDEX IF NOT EXISTS idx_credentials_kind_secret ON credentials(kind, secret);
CREATE TABLE IF NOT EXISTS admin_sessions(sid TEXT PRIMARY KEY, expires REAL NOT NULL);
CREATE TABLE IF NOT EXISTS audio(
  id TEXT PRIMARY KEY, channel_id TEXT NOT NULL, name TEXT NOT NULL,
  hash TEXT NOT NULL, size INTEGER NOT NULL, created_at REAL NOT NULL);
-- 索引必须建在表之后：空库初始化时 SCHEMA 按字面顺序执行，
-- 提前建索引会报 "no such table: main.audio"，新库/临时库直接起不来。
CREATE INDEX IF NOT EXISTS idx_audio_channel ON audio(channel_id);
CREATE INDEX IF NOT EXISTS idx_audio_hash ON audio(hash);
CREATE TABLE IF NOT EXISTS playback(
  channel_id TEXT PRIMARY KEY, asset_id TEXT, started_at REAL, offset_ms INTEGER DEFAULT 0,
  loop INTEGER DEFAULT 0, by TEXT, updated_at REAL);
"""


def migrate(c: sqlite3.Connection, bootstrap_roles: bool = True) -> None:
    """把单频道时代的库升级到多频道模型（幂等）。"""
    playback_cols = {r["name"] for r in c.execute("PRAGMA table_info(playback)")}
    for col, definition in (("status", "TEXT NOT NULL DEFAULT 'stopped'"),
                            ("revision", "INTEGER NOT NULL DEFAULT 0"), ("duration_ms", "INTEGER"), ("by_callsign", "TEXT")):
        if col not in playback_cols:
            c.execute(f"ALTER TABLE playback ADD COLUMN {col} {definition}")
            if col == "status":
                c.execute("UPDATE playback SET asset_id=NULL,started_at=NULL,offset_ms=0,loop=0")
    session_cols = {r["name"] for r in c.execute("PRAGMA table_info(sessions)")}
    for col in ("auth_mode", "credential_secret"):
        if col not in session_cols:
            c.execute(f"ALTER TABLE sessions ADD COLUMN {col} TEXT")
    user_cols = {r["name"] for r in c.execute("PRAGMA table_info(users)")}
    if "kind" not in user_cols:
        c.execute("ALTER TABLE users ADD COLUMN kind TEXT NOT NULL DEFAULT 'permanent'")
    if "avatar_hash" not in user_cols:
        c.execute("ALTER TABLE users ADD COLUMN avatar_hash TEXT NOT NULL DEFAULT ''")
    # users.is_admin 是 RBAC 之前的历史遗留，角色成员关系才是唯一的权限来源。
    # 只有真正的「RBAC 之前」老库（roles 表为空）才用遗留标记播种一次；
    # 一旦角色体系已经启用，角色成员关系就是唯一事实——此时遗留字段是过期数据，
    # 拿它播种等于凭过期标记补发权限，因此只删不播。
    legacy_admin_col = bool(user_cols & {"is_admin"})
    if legacy_admin_col:
        if not c.execute("SELECT 1 FROM roles").fetchone() and \
                c.execute("SELECT 1 FROM users WHERE is_admin=1").fetchone():
            setting = c.execute("SELECT v FROM settings WHERE k='admin_role_name'").fetchone()
            rid = str(uuid.uuid4())
            c.execute("INSERT INTO roles(id,name,is_admin,created_at) VALUES(?,?,1,?)",
                      (rid, setting["v"] if setting else "管理员", time.time()))
            c.execute("INSERT OR IGNORE INTO role_members(role_id,user_id) "
                      "SELECT ?,id FROM users WHERE is_admin=1", (rid,))
        c.execute("ALTER TABLE users DROP COLUMN is_admin")
    cred_cols = {r["name"] for r in c.execute("PRAGMA table_info(credentials)")}
    if "expires_at" not in cred_cols:
        c.execute("ALTER TABLE credentials ADD COLUMN expires_at REAL")
    c.execute("CREATE TABLE IF NOT EXISTS user_devices("
              "user_id TEXT NOT NULL, fp_hash TEXT NOT NULL, first_seen REAL NOT NULL,"
              " last_seen REAL NOT NULL, PRIMARY KEY(fp_hash))")
    c.execute("CREATE TABLE IF NOT EXISTS device_history("
              "user_id TEXT NOT NULL, fp_hash TEXT NOT NULL, first_seen REAL NOT NULL,"
              " last_seen REAL NOT NULL, retired_at REAL NOT NULL, PRIMARY KEY(fp_hash, user_id))")
    # 指纹只负责临时身份：历史遗留的「指纹指向正式账号」一律退役到历史表
    for row in c.execute("SELECT d.* FROM user_devices d JOIN users u ON u.id=d.user_id "
                         "WHERE u.kind='permanent'").fetchall():
        c.execute("INSERT OR REPLACE INTO device_history VALUES(?,?,?,?,?)",
                  (row["user_id"], row["fp_hash"], row["first_seen"], row["last_seen"], now()))
        c.execute("DELETE FROM user_devices WHERE fp_hash=?", (row["fp_hash"],))
    # 广播频道必须有角色；历史遗留的空广播自动挂到管理角色上。
    admin_role = c.execute("SELECT id FROM roles WHERE is_admin=1 ORDER BY created_at LIMIT 1").fetchone()
    if admin_role:
        for bc in c.execute("SELECT id FROM channels WHERE kind='broadcast'").fetchall():
            if not c.execute("SELECT 1 FROM channel_roles WHERE channel_id=?", (bc["id"],)).fetchone():
                c.execute("INSERT OR IGNORE INTO channel_roles(channel_id,role_id) VALUES(?,?)",
                          (bc["id"], admin_role["id"]))
    if "user_id" not in {r["name"] for r in c.execute("PRAGMA table_info(admin_sessions)")}:
        c.execute("ALTER TABLE admin_sessions ADD COLUMN user_id TEXT")
    # 空库时播种一个管理员角色。init-admin 传 bootstrap_roles=False，
    # 以便自己创建指定名字的角色。
    if bootstrap_roles and not c.execute("SELECT 1 FROM roles").fetchone():
        setting = c.execute("SELECT v FROM settings WHERE k='admin_role_name'").fetchone()
        rid = str(uuid.uuid4())
        c.execute("INSERT INTO roles(id,name,is_admin,created_at) VALUES(?,?,1,?)",
                  (rid, setting["v"] if setting else "管理员", time.time()))
    for key in ("allow_anon", "allow_token", "allow_account"):
        c.execute("INSERT OR IGNORE INTO settings VALUES(?, '1')", (key,))
    for key, default_val in (
        ("feature_avatar_enabled", os.environ.get("VTR_AVATAR_ENABLED", "1")),
        ("feature_stt_enabled", os.environ.get("VTR_STT_ENABLED", "1")),
        ("feature_stt_max_channel", os.environ.get("VTR_STT_MAX_CHANNEL", "4")),
        ("feature_stt_max_global", os.environ.get("VTR_STT_MAX_GLOBAL", "8")),
    ):
        c.execute("INSERT OR IGNORE INTO settings VALUES(?, ?)", (key, str(default_val)))
    c.execute("INSERT OR IGNORE INTO settings VALUES('admin_transition_started', ?)", (str(time.time()),))
    cols = {r["name"] for r in c.execute("PRAGMA table_info(sessions)").fetchall()}
    if "tx_channel_id" not in cols:
        c.execute("ALTER TABLE sessions ADD COLUMN tx_channel_id TEXT")
    if "device_fp" not in cols:
        c.execute("ALTER TABLE sessions ADD COLUMN device_fp TEXT")
    if not c.execute("SELECT 1 FROM settings WHERE k='schema_multiroom'").fetchone():
        # 旧会话的 channel_id 就是它的发射频道，同时补一条成员关系
        c.execute("INSERT OR IGNORE INTO session_channels(sid,channel_id,joined_at) "
                  "SELECT sid, channel_id, created FROM sessions "
                  "WHERE channel_id IS NOT NULL AND channel_id<>''")
        c.execute("UPDATE sessions SET tx_channel_id=channel_id "
                  "WHERE tx_channel_id IS NULL AND channel_id IS NOT NULL")
        c.execute("INSERT INTO settings(k,v) VALUES('schema_multiroom','1')")
    # v1.2.1：person_mutes 从 (subject, channel_id) 改为 subject 全局唯一
    pm_cols = {r["name"] for r in c.execute("PRAGMA table_info(person_mutes)").fetchall()}
    if "channel_id" in pm_cols:
        if not c.execute("SELECT 1 FROM settings WHERE k='schema_person_mutes'").fetchone():
            # 旧禁言是按会话记的，先迁移成按人+频道（匿名无指纹时退化为 identity）
            c.execute("INSERT OR IGNORE INTO person_mutes(subject,channel_id,at,by) "
                      "SELECT COALESCE(s.user_id, s.identity), sm.channel_id, sm.at, sm.by "
                      "FROM session_mutes sm LEFT JOIN sessions s ON s.sid = sm.sid")
            c.execute("INSERT INTO settings(k,v) VALUES('schema_person_mutes','1')")
        c.execute("DROP TABLE IF EXISTS person_mutes_legacy")
        c.execute("ALTER TABLE person_mutes RENAME TO person_mutes_legacy")
        c.execute("CREATE TABLE person_mutes("
                  "subject TEXT PRIMARY KEY, at REAL NOT NULL, by TEXT DEFAULT '')")
        # 同一主体在多个频道的旧禁言合并为一条，保留最近一次
        c.execute("INSERT OR REPLACE INTO person_mutes(subject,at,by) "
                  "SELECT subject, MAX(at), "
                  "(SELECT by FROM person_mutes_legacy p2 WHERE p2.subject=p.subject "
                  " ORDER BY at DESC LIMIT 1) "
                  "FROM person_mutes_legacy p GROUP BY subject")
        c.execute("DROP TABLE person_mutes_legacy")
    elif not c.execute("SELECT 1 FROM settings WHERE k='schema_person_mutes'").fetchone():
        # 已经是全局表（全新库或已升级库）：把遗留的会话级禁言去重成用户级
        c.execute("INSERT OR IGNORE INTO person_mutes(subject,at,by) "
                  "SELECT COALESCE(s.user_id, "
                  "  CASE WHEN s.device_fp IS NOT NULL AND s.device_fp<>'' "
                  "       THEN 'dev:'||s.device_fp ELSE 'id:'||s.identity END), "
                  "  MAX(sm.at), '' "
                  "FROM session_mutes sm LEFT JOIN sessions s ON s.sid = sm.sid GROUP BY 1")
        c.execute("INSERT INTO settings(k,v) VALUES('schema_person_mutes','1')")
    if not c.execute("SELECT 1 FROM settings WHERE k='schema_person_mutes_global'").fetchone():
        c.execute("INSERT INTO settings(k,v) VALUES('schema_person_mutes_global','1')")


def backup_db(keep: int = 5) -> None:
    if not os.path.isfile(DB_PATH):
        return
    with sqlite3.connect(DB_PATH) as source, sqlite3.connect(DB_PATH + ".bak-" + str(time.time_ns())) as dest:
        source.backup(dest)
    db_dir = os.path.dirname(DB_PATH) or "."
    prefix = os.path.basename(DB_PATH) + ".bak-"
    try:
        backups = sorted(
            (os.path.join(db_dir, f) for f in os.listdir(db_dir) if f.startswith(prefix)),
            reverse=True,
        )
        for stale in backups[keep:]:
            try:
                os.remove(stale)
            except OSError:
                pass
    except OSError:
        pass


def init_db(bootstrap_roles: bool = True) -> None:
    global _db_dir_ready
    os.makedirs(os.path.dirname(DB_PATH) or ".", exist_ok=True)
    _db_dir_ready = True
    backup_db()
    with tx() as c:
        c.execute("PRAGMA journal_mode=WAL")
        c.executescript(SCHEMA)
        migrate(c, bootstrap_roles=bootstrap_roles)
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


TEMP_TOKEN_TTL = int(os.environ.get("VTR_TEMP_TOKEN_TTL", str(30 * 24 * 3600)))   # 临时 token 30 天滚动
TEMP_USER_IDLE = int(os.environ.get("VTR_TEMP_USER_IDLE", str(30 * 24 * 3600)))   # 30 天不见即注销


def hash_token(token: str) -> str:
    return hashlib.sha256(token.encode()).hexdigest()


def issue_user_token(c: sqlite3.Connection, uid: str, expires_at: float | None) -> str:
    token = "vtr-" + secrets.token_urlsafe(24)
    c.execute("INSERT OR REPLACE INTO credentials(user_id,kind,secret,created_at,expires_at) "
              "VALUES(?,'token',?,?,?)", (uid, hash_token(token), now(), expires_at))
    return token


def username_taken(c: sqlite3.Connection, name: str, exclude_user_id: str = "") -> bool:
    """正式账号的用户名唯一（呼号不唯一）。临时用户的 name 只是建号标签，不参与占用。"""
    return c.execute("SELECT 1 FROM users WHERE name=? AND kind='permanent' AND id<>?",
                     (name, exclude_user_id)).fetchone() is not None


def user_devices_for(c: sqlite3.Connection, user_id: str) -> list[str]:
    """账号关联过的全部指纹：生效中的 + 已退役的（管理员找回用）。"""
    return [r["fp_hash"] for r in c.execute(
        "SELECT fp_hash FROM user_devices WHERE user_id=? "
        "UNION SELECT fp_hash FROM device_history WHERE user_id=? ORDER BY 1",
        (user_id, user_id)).fetchall()]


def retire_device(c: sqlite3.Connection, fp: str, user_id: str) -> None:
    """把一条生效中的指纹绑定退役到历史表：指纹只负责临时身份，不负责找回正式账号。"""
    dev = c.execute("SELECT * FROM user_devices WHERE fp_hash=? AND user_id=?", (fp, user_id)).fetchone()
    if dev:
        c.execute("INSERT OR REPLACE INTO device_history VALUES(?,?,?,?,?)",
                  (user_id, fp, dev["first_seen"], dev["last_seen"], now()))
        c.execute("DELETE FROM user_devices WHERE fp_hash=?", (fp,))


def claim_device_user(c: sqlite3.Connection, fp: str, callsign: str):
    """同一指纹只延续同一个临时用户；已禁用的临时用户直接拒绝（防绕过），已转正的绑定退役后再建新临时身份。"""
    dev = c.execute("SELECT * FROM user_devices WHERE fp_hash=?", (fp,)).fetchone()
    if dev:
        user = c.execute("SELECT * FROM users WHERE id=?", (dev["user_id"],)).fetchone()
        if user and user["status"] != "active":
            raise HTTPException(403, "账号已禁用")
        if user and user["kind"] == "temp":
            ban = c.execute("SELECT * FROM bans WHERE subject=? AND until>?", (user["id"], now())).fetchone()
            if ban:
                raise HTTPException(403, f"你已被移出本次行动，{int((ban['until']-now())/3600+1)} 小时后可再次加入")
            c.execute("UPDATE user_devices SET last_seen=? WHERE fp_hash=?", (now(), fp))
            c.execute("UPDATE device_history SET last_seen=? WHERE fp_hash=? AND user_id=?",
                      (now(), fp, user["id"]))
            token = issue_user_token(c, user["id"], now() + TEMP_TOKEN_TTL)
            return user, token, now() + TEMP_TOKEN_TTL
        retire_device(c, fp, dev["user_id"])
    uid = new_id()
    c.execute("INSERT INTO users(id,name,status,created_at,kind) "
              "VALUES(?,?,'active',?,'temp')", (uid, norm_callsign(callsign), now()))
    c.execute("INSERT INTO user_devices(user_id,fp_hash,first_seen,last_seen) VALUES(?,?,?,?)",
              (uid, fp, now(), now()))
    token = issue_user_token(c, uid, now() + TEMP_TOKEN_TTL)
    return c.execute("SELECT * FROM users WHERE id=?", (uid,)).fetchone(), token, now() + TEMP_TOKEN_TTL


def norm_callsign(raw: str | None) -> str:
    s = (raw or "").strip()
    s = "".join(ch for ch in s if ch.isprintable() and ch not in "\r\n\t")
    return (s or "无名")[:CALLSIGN_MAX]


# ---------------------------------------------------------------- 设备指纹
def norm_mac(raw: str | None) -> str | None:
    """把任意常见 MAC 写法规范成 aa:bb:cc:dd:ee:ff；非法/占位地址返回 None。"""
    if not raw:
        return None
    hexs = re.sub(r"[^0-9a-fA-F]", "", str(raw))
    if len(hexs) != 12:
        return None
    mac = ":".join(hexs[i:i + 2] for i in range(0, 12, 2)).lower()
    if mac in ("00:00:00:00:00:00", "ff:ff:ff:ff:ff:ff"):
        return None
    return mac


_HWID_PLACEHOLDERS = {
    "", "NONE", "NULL", "0", "N/A", "NA", "UNKNOWN", "DEFAULT STRING",
    "TO BE FILLED BY O.E.M.", "TO BE FILLED BY OEM", "SYSTEM SERIAL NUMBER",
    "NOT SPECIFIED", "NOT APPLICABLE", "INVALID",
}


def norm_hwid(raw: str | None) -> str | None:
    """规范化主板/系统盘序列号；空白、占位值（OEM 默认串）视为缺失。"""
    if not raw:
        return None
    s = re.sub(r"[\s\x00-\x1f]+", "", str(raw)).upper()
    s = re.sub(r"[^0-9A-Z._:-]", "", s)
    if s in _HWID_PLACEHOLDERS or len(s) < 4 or len(s) > 64:
        return None
    if len(set(s)) <= 2:          # 00000000 / AAAAAAAA 之类的假序列号
        return None
    return s


def device_fingerprint(raw_mac: str | None, raw_hwid: str | None,
                       ip: str | None = None) -> str | None:
    """组合设备指纹 = SHA-256(MAC + 主板/系统盘序列号) 前 40 位；不落明文。

    v1.2/D24 修正：MAC 单独不可靠（Wi-Fi 随机 MAC、换网卡即变），必须 MAC 与
    硬件序列号**两者都匹配**才视为同一设备；任一不同 → 指纹不同 → 按新设备放行。
    客户端上报的两个分量缺一则返回 None，退化为会话级封禁。
    """
    mac = norm_mac(raw_mac)
    hwid = norm_hwid(raw_hwid)
    if mac and hwid:
        return hashlib.sha256(f"vtr-device:{mac}|{hwid}".encode()).hexdigest()[:40]
    # 缺一项时退化为弱指纹：仍能建立临时身份，但 deviceBound=false 表示封禁强度较低
    if mac:
        return hashlib.sha256(f"vtr-device-mac:{mac}".encode()).hexdigest()[:40]
    if hwid:
        return hashlib.sha256(f"vtr-device-hwid:{hwid}".encode()).hexdigest()[:40]
    return None


def mute_subject(s: sqlite3.Row) -> str:
    """禁言主体：认证用户按 user_id，匿名按设备指纹，兜底按会话 identity。"""
    if s["user_id"]:
        return s["user_id"]
    fp = s["device_fp"] if "device_fp" in s.keys() else None
    if fp:
        return "dev:" + fp
    return "id:" + s["identity"]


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


def user_roles(c: sqlite3.Connection, uid: str | None) -> set[str]:
    return {r["id"] for r in c.execute(
        "SELECT r.id FROM roles r JOIN role_members m ON m.role_id=r.id "
        "JOIN users u ON u.id=m.user_id WHERE u.id=?", (uid,))}


def roles_for(c: sqlite3.Connection, uid: str | None) -> list[dict]:
    return [{"id": r["id"], "name": r["name"], "is_admin": bool(r["is_admin"])}
            for r in c.execute("SELECT r.* FROM roles r JOIN role_members m ON m.role_id=r.id "
                               "JOIN users u ON u.id=m.user_id WHERE u.id=? ORDER BY r.name,r.id", (uid,))]


def root_user_id(c: sqlite3.Connection) -> str | None:
    """固定管理员：写进 settings，任何接口都不能取消它的管理员身份。"""
    row = c.execute("SELECT v FROM settings WHERE k='root_user_id'").fetchone()
    return row["v"] if row else None


def is_admin_user(c: sqlite3.Connection, uid: str | None) -> bool:
    if not uid:
        return False
    if root_user_id(c) == uid:
        return True
    return c.execute("SELECT 1 FROM roles r JOIN role_members m ON m.role_id=r.id "
                     "JOIN users u ON u.id=m.user_id WHERE u.id=? AND r.is_admin=1", (uid,)).fetchone() is not None


def set_user_admin(c: sqlite3.Connection, uid: str, enabled: bool) -> None:
    """Keep legacy flag writes and authoritative admin role membership in sync."""
    if not enabled and root_user_id(c) == uid:
        raise HTTPException(409, "固定管理员不能被取消管理员身份")
    if enabled:
        row = c.execute("SELECT kind FROM users WHERE id=?", (uid,)).fetchone()
        if row and row["kind"] == "temp":
            raise HTTPException(400, "临时用户不能成为管理员，请先转正")
    if not enabled:
        c.execute("DELETE FROM role_members WHERE user_id=? AND role_id IN "
                  "(SELECT id FROM roles WHERE is_admin=1)", (uid,))
    elif not is_admin_user(c, uid):
        role = c.execute("SELECT id FROM roles WHERE is_admin=1 ORDER BY created_at,rowid LIMIT 1").fetchone()
        if role:
            rid = role["id"]
        else:
            setting = c.execute("SELECT v FROM settings WHERE k='admin_role_name'").fetchone()
            rid = new_id()
            c.execute("INSERT INTO roles(id,name,is_admin,created_at) VALUES(?,?,1,?)",
                      (rid, setting["v"] if setting else "管理员", now()))
        c.execute("INSERT OR IGNORE INTO role_members(role_id,user_id) VALUES(?,?)", (rid, uid))


def channel_role_ids(c: sqlite3.Connection, cid: str) -> list[str]:
    return [r["role_id"] for r in c.execute(
        "SELECT role_id FROM channel_roles WHERE channel_id=? ORDER BY role_id", (cid,))]


def can_enter_channel(c: sqlite3.Connection, s: sqlite3.Row, ch: sqlite3.Row) -> bool:
    if is_admin_user(c, s["user_id"]):
        return True          # 管理员直通，含广播
    roles = user_roles(c, s["user_id"]) if s["user_id"] else set()
    allowed = set(channel_role_ids(c, ch["id"]))
    if ch["kind"] == "broadcast":
        # 广播必须配准入角色，且进入者自己也得有身份：进广播 = 能操作它的播放列表。
        return bool(roles) and bool(roles & allowed)
    return not allowed or bool(roles & allowed)


def can_transmit(c: sqlite3.Connection, s: sqlite3.Row, ch: sqlite3.Row) -> bool:
    # 广播与普通频道同模型：能进就能发；是否真发得出去由禁言在发布时另判。
    return can_enter_channel(c, s, ch)


def permissions_for(c: sqlite3.Connection, user_id: str | None, channel: sqlite3.Row) -> dict:
    s = {"user_id": user_id}
    return {"listen": can_enter_channel(c, s, channel),
            "transmit": can_transmit(c, s, channel), "manage": is_admin_user(c, user_id)}


def channel_online(c: sqlite3.Connection) -> dict[str, int]:
    """各频道在线会话数（只算未过期的会话）。"""
    rows = c.execute(
        "SELECT sc.channel_id, COUNT(DISTINCT sc.sid) AS n FROM session_channels sc "
        "JOIN sessions s ON s.sid = sc.sid WHERE s.last_seen > ? GROUP BY sc.channel_id",
        (now() - SESSION_TTL,)).fetchall()
    return {r["channel_id"]: r["n"] for r in rows}


def visible_channels(c: sqlite3.Connection, user_id: str | None) -> list[dict]:
    counts = channel_online(c)
    is_adm = is_admin_user(c, user_id)
    u_roles = user_roles(c, user_id)
    role_map: dict[str, list[str]] = {}
    for row in c.execute("SELECT channel_id, role_id FROM channel_roles ORDER BY role_id").fetchall():
        role_map.setdefault(row["channel_id"], []).append(row["role_id"])
    out = []
    for ch in c.execute("SELECT * FROM channels ORDER BY kind DESC, priority DESC, name").fetchall():
        c_roles = role_map.get(ch["id"], [])
        if is_adm:
            allowed = True
        elif ch["kind"] == "broadcast":
            allowed = bool(u_roles) and bool(u_roles & set(c_roles))
        else:
            allowed = not c_roles or bool(u_roles & set(c_roles))
        p = {"listen": allowed, "transmit": allowed, "manage": is_adm}
        out.append({"id": ch["id"], "name": ch["name"], "kind": ch["kind"],
                    "access": ch["access"], "priority": ch["priority"],
                    "tags": json.loads(ch["tags"] or "[]"), "description": ch["description"],
                    "softLimit": ch["soft_limit"], "online": counts.get(ch["id"], 0),
                    "permissions": p, "roleIds": c_roles,
                    "bindings": json.loads(ch["bindings"] or "[]"),
                    "canEnter": allowed, "canTransmit": allowed})
    return out


def subject_sessions(c: sqlite3.Connection, target: sqlite3.Row) -> list[sqlite3.Row]:
    if target["user_id"]:
        return c.execute("SELECT * FROM sessions WHERE user_id=?", (target["user_id"],)).fetchall()
    if target["device_fp"]:
        return c.execute("SELECT * FROM sessions WHERE user_id IS NULL AND device_fp=?",
                         (target["device_fp"],)).fetchall()
    return [target]


def invalidate_sessions(c: sqlite3.Connection, rows) -> None:
    to_remove: list[tuple[str, str]] = []
    for row in rows:
        for cid in media_rooms(c, row["sid"]):
            to_remove.append((cid, row["identity"]))
        for table in ("session_channels", "session_mutes", "recipe_versions", "sessions"):
            c.execute(f"DELETE FROM {table} WHERE sid=?", (row["sid"],))
    # Invalidations must survive the HTTP 401 raised by the caller; commit before external LiveKit calls.
    c.commit()
    for cid, ident in to_remove:
        lk_remove(cid, ident)


def get_session(c: sqlite3.Connection, sid: str) -> sqlite3.Row:
    s = c.execute("SELECT * FROM sessions WHERE sid=?", (sid,)).fetchone()
    if not s:
        raise HTTPException(401, "会话不存在或已失效")
    t = now()
    if s["last_seen"] + SESSION_TTL <= t:
        invalidate_sessions(c, [s])
        raise HTTPException(401, "会话已过期")
    mode = s["auth_mode"]
    if mode not in ("anon", "token", "account") or not server_info_data(c)["authModes"].get(mode, False):
        rows = c.execute("SELECT * FROM sessions WHERE auth_mode IS ?", (mode,)).fetchall()
        invalidate_sessions(c, rows)
        raise HTTPException(401, "认证方式已关闭")
    if s["user_id"] and mode != "anon":
        # 匿名会话的凭据就是会话本身；其余模式必须与当前凭据一致（改密/撤销即失效）
        user = c.execute("SELECT * FROM users WHERE id=? AND status='active'", (s["user_id"],)).fetchone()
        cred = c.execute("SELECT secret FROM credentials WHERE user_id=? AND kind=?",
                         (s["user_id"], "token" if mode == "token" else "password")).fetchone()
        if not user:
            invalidate_sessions(c, subject_sessions(c, s))
            raise HTTPException(401, "用户已禁用")
        if not cred or cred["secret"] != s["credential_secret"]:
            rows = c.execute("SELECT * FROM sessions WHERE user_id=? AND auth_mode=?",
                             (s["user_id"], mode)).fetchall()
            invalidate_sessions(c, rows)
            raise HTTPException(401, "凭据已撤销")
    if c.execute("SELECT 1 FROM bans WHERE subject IN (?,?) AND until>?",
                 (mute_subject(s), s["identity"], t)).fetchone():
        invalidate_sessions(c, subject_sessions(c, s))
        raise HTTPException(401, "主体已封禁")
    # 节流心跳落盘：SESSION_TTL=300s，每 15s 才写一次 last_seen，使 95%+ 读轮询完全免写锁。
    if t - s["last_seen"] >= 15:
        c.execute("UPDATE sessions SET last_seen=? WHERE sid=?", (t, sid))
        return reload_session(c, sid)
    return s


def checked_media_token(c, sid, cid, publish=False, source=None, prewarm=False, session=None):
    """Recheck current authority immediately before every client token signature."""
    s = session if session is not None else get_session(c, sid)
    member_id = source or cid
    if not is_member(c, sid, member_id):
        raise HTTPException(403, "频道成员关系已解除")
    ch = require_listenable(c, s, member_id)
    if not permissions_for(c, s["user_id"], ch)["listen"]:
        raise HTTPException(403, "收听权限已撤销")
    if source:
        bound = c.execute("SELECT * FROM channels WHERE id=? AND kind='broadcast'", (cid,)).fetchone()
        if ch["kind"] != "voice" or cid not in json.loads(ch["bindings"] or "[]") or not bound:
            raise HTTPException(403, "广播绑定已解除")
        publish = False
    else:
        can_pub_room = (s["tx_channel_id"] == cid) or (prewarm and ch["kind"] == "voice")
        publish = bool(publish and can_pub_room
                       and permissions_for(c, s["user_id"], ch)["transmit"] and not is_muted(c, s))
    return media_token(cid, s["identity"], s["callsign"], publish)


# ---------------------------------------------------------------- 多频道成员关系
def session_channels(c: sqlite3.Connection, sid: str) -> list[sqlite3.Row]:
    """该会话已加入的全部频道（含发射频道）。"""
    return c.execute(
        "SELECT ch.id, ch.name, ch.kind, ch.access, ch.priority, ch.bindings, sc.joined_at "
        "FROM session_channels sc JOIN channels ch ON ch.id = sc.channel_id "
        "WHERE sc.sid=? ORDER BY ch.kind DESC, ch.priority DESC, ch.name", (sid,)).fetchall()


def is_member(c: sqlite3.Connection, sid: str, cid: str) -> bool:
    return c.execute("SELECT 1 FROM session_channels WHERE sid=? AND channel_id=?",
                     (sid, cid)).fetchone() is not None


def add_member(c: sqlite3.Connection, sid: str, cid: str) -> None:
    c.execute("INSERT OR IGNORE INTO session_channels(sid,channel_id,joined_at) VALUES(?,?,?)",
              (sid, cid, now()))


def set_tx(c: sqlite3.Connection, sid: str, cid: str | None) -> None:
    """设置唯一发射频道；channel_id / tx_scopes 同步成兼容镜像。"""
    c.execute("UPDATE sessions SET tx_channel_id=?, channel_id=?, tx_scopes=? WHERE sid=?",
              (cid, cid, json.dumps([cid] if cid else []), sid))


def is_muted(c: sqlite3.Connection, s: sqlite3.Row) -> bool:
    """用户级禁言：认证用户跟 user_id，匿名跟设备指纹（兜底会话 identity）。"""
    return c.execute("SELECT 1 FROM person_mutes WHERE subject=?",
                     (mute_subject(s),)).fetchone() is not None


def current_broadcast(c: sqlite3.Connection, sid: str) -> sqlite3.Row | None:
    """该会话当前所在的广播频道（广播独占时最多一个）。"""
    return c.execute(
        "SELECT ch.* FROM session_channels sc JOIN channels ch ON ch.id = sc.channel_id "
        "WHERE sc.sid=? AND ch.kind='broadcast' ORDER BY sc.joined_at LIMIT 1", (sid,)).fetchone()


def block_if_broadcast_exclusive(c: sqlite3.Connection, s: sqlite3.Row, target_id: str) -> None:
    """广播独占期间只允许留在该广播频道；join-channel 进入其它频道一律 403。

    select-channel（双击主频道）不走这里：它会自动退出广播并切换。
    """
    bc = current_broadcast(c, s["sid"])
    if bc and bc["id"] != target_id:
        raise HTTPException(403, "广播频道独占，请先退出")


def media_rooms(c, sid):
    """Direct memberships plus reference-counted broadcast receivers."""
    rooms = {ch["id"] for ch in session_channels(c, sid)}
    for ch in session_channels(c, sid):
        if ch["kind"] == "voice":
            for bid in json.loads(ch["bindings"] or "[]"):
                if c.execute("SELECT 1 FROM channels WHERE id=? AND kind='broadcast'", (bid,)).fetchone():
                    rooms.add(bid)
    return rooms


def remove_rooms(rooms, identity, removed):
    for room in sorted(rooms):
        for attempt in range(2):
            try:
                if lk_remove(room, identity):
                    removed.append(room)
                    break
            except Exception:
                logging.exception("Room removal raised: %s", room)
            logging.warning("Room removal failed: %s (attempt %s)", room, attempt + 1)
        else:
            raise RuntimeError("Room removal failed: " + room)


def clear_other_channels(c: sqlite3.Connection, s: sqlite3.Row, keep_id: str) -> None:
    # Media cleanup is deferred until the new relationship and recipe validate.
    c.execute("DELETE FROM session_channels WHERE sid=? AND channel_id<>?", (s["sid"], keep_id))


@contextmanager
def relationship_change(c, s):
    before = media_rooms(c, s["sid"])
    removed = []
    # Initialize the old revision before opening the rollback boundary.
    build_recipe(c, s)
    c.execute("SAVEPOINT relationship")
    try:
        yield
        remove_rooms(before - media_rooms(c, s["sid"]), s["identity"], removed)
        c.execute("RELEASE relationship")
    except Exception as exc:
        c.execute("ROLLBACK TO relationship")
        c.execute("RELEASE relationship")
        snapshot = build_recipe(c, reload_session(c, s["sid"]))
        # RemoveParticipant cannot be undone by RoomService. These tokens are
        # compensation credentials; the client must reconnect removed Rooms.
        raise HTTPException(409, {"error": str(exc), "snapshot": snapshot,
                                  "reconnectRooms": removed,
                                  "mediaRestored": not removed}) from exc


def recipe_version(c, s):
    rows = session_channels(c, s["sid"])
    ids = media_rooms(c, s["sid"])
    config = [dict(r) for r in c.execute("SELECT * FROM channels ORDER BY id") if r["id"] in ids]
    for ch in config:
        ch.pop("created_at", None)
        ch.pop("updated_at", None)
    state = {"channels": config, "members": [r["id"] for r in rows],
             "tx": s["tx_channel_id"], "muted": is_muted(c, s),
             "permissions": [permissions_for(c, s["user_id"], r) for r in rows]}
    fingerprint = json.dumps(state, sort_keys=True)
    old = c.execute("SELECT * FROM recipe_versions WHERE sid=?", (s["sid"],)).fetchone()
    if old is not None and old["fingerprint"] == fingerprint:
        return old["version"]
    version = 1 if old is None else old["version"] + 1
    c.execute("INSERT OR REPLACE INTO recipe_versions VALUES(?,?,?)", (s["sid"], fingerprint, version))
    return version


def enter_broadcast_exclusive(c: sqlite3.Connection, s: sqlite3.Row, ch: sqlite3.Row) -> None:
    """进入广播频道 = 独占收听：清空其它所有频道和发射目标。"""
    clear_other_channels(c, s, ch["id"])
    add_member(c, s["sid"], ch["id"])
    # 广播内只有这一份成员关系：所在即所发，内部记账的发射目标恒等于该广播。
    set_tx(c, s["sid"], ch["id"])


def require_listenable(c: sqlite3.Connection, s: sqlite3.Row, cid: str) -> sqlite3.Row:
    ch = c.execute("SELECT * FROM channels WHERE id=?", (cid,)).fetchone()
    if not ch:
        raise HTTPException(404, "频道不存在")
    p = permissions_for(c, s["user_id"], ch)
    if not p["listen"]:
        raise HTTPException(403, "无权进入该频道")
    return ch


def reload_session(c: sqlite3.Connection, sid: str) -> sqlite3.Row:
    return c.execute("SELECT * FROM sessions WHERE sid=?", (sid,)).fetchone()


def build_recipe(c: sqlite3.Connection, s: sqlite3.Row, prewarm: bool = False) -> dict:
    """按当前多频道成员关系生成客户端配方。

    talk     —— 唯一主频道（可能为 null）
    listen   —— 其余直接加入的频道，只收
    bindings —— 所有已加入通话频道绑定的广播源，只收（旧客户端只认这个字段）
    exclusive—— 当前是否处于广播独占（此时 talk 只能是广播频道，listen/bindings 为空）
    muted    —— 用户级禁言；为 true 时任何频道都只收，talk 的 token canPublish=false

    v1.2/D02：绑定成立即可接收，不再校验用户对广播频道的 listen。
    广播频道自己的 listen 只用于「以成员身份主动进入」（require_listenable）。
    未加入任何频道时返回空配方，不报错。
    """
    s = get_session(c, s["sid"])
    rows = session_channels(c, s["sid"])
    tx_id = s["tx_channel_id"]
    muted = is_muted(c, s)

    # 广播独占：只保留广播频道，配方里不再有其它频道或绑定广播
    bc = next((ch for ch in rows if ch["kind"] == "broadcast"), None)
    if bc:
        allowed = bool(permissions_for(c, s["user_id"], bc)["transmit"]) and not muted
        talk = {"channelId": bc["id"], "name": bc["name"], "kind": bc["kind"],
                "talkAllowed": allowed, "muted": muted,
                "token": checked_media_token(c, s["sid"], bc["id"], allowed, session=s)}
        return {"version": recipe_version(c, s), "txChannelId": bc["id"],
                "talk": talk, "listen": [], "bindings": [], "channels": [bc["id"]],
                "exclusive": True, "muted": muted}

    bindings, bound_ids = [], set()
    for ch in rows:
        if ch["kind"] != "voice":
            continue
        for bid in json.loads(ch["bindings"] or "[]"):
            if bid in bound_ids or bid == tx_id:
                continue          # 已作为主频道处理，避免同房间双连接
            bc = c.execute("SELECT * FROM channels WHERE id=? AND kind='broadcast'",
                           (bid,)).fetchone()
            if not bc:
                continue          # 绑定关系成立就签只收 token（D02）
            bound_ids.add(bid)
            bindings.append({"channelId": bc["id"], "name": bc["name"],
                             "priority": bc["priority"],
                             "token": checked_media_token(c, s["sid"], bc["id"], source=ch["id"], session=s)})

    talk, listen = None, []
    for ch in rows:
        if ch["id"] == tx_id:
            allowed = bool(permissions_for(c, s["user_id"], ch)["transmit"]) and not muted
            talk = {"channelId": ch["id"], "name": ch["name"], "kind": ch["kind"],
                    "talkAllowed": allowed, "muted": muted,
                    "token": checked_media_token(c, s["sid"], ch["id"], allowed, session=s)}
        elif ch["id"] in bound_ids:
            continue          # 已作为绑定广播下发，避免重复订阅
        else:
            # 启用 prewarm 时，已加入且有发射权、未禁言的语音频道提前签发可发布凭证，
            # 客户端保持静音预发布轨道；后续在这些频道间切发射目标无需重连 WebRTC。
            prewarm_pub = (prewarm and ch["kind"] == "voice"
                           and bool(permissions_for(c, s["user_id"], ch)["transmit"]) and not muted)
            item = {"channelId": ch["id"], "name": ch["name"], "kind": ch["kind"],
                    "priority": ch["priority"], "talkAllowed": False, "muted": muted,
                    "token": checked_media_token(c, s["sid"], ch["id"], prewarm_pub, prewarm=prewarm_pub, session=s)}
            if prewarm_pub:
                item["prewarmPublish"] = True
            listen.append(item)

    return {"version": recipe_version(c, s), "txChannelId": tx_id,
            "talk": talk, "listen": listen, "bindings": bindings,
            "channels": [r["id"] for r in rows], "exclusive": False, "muted": muted}


def session_state(c: sqlite3.Connection, s: sqlite3.Row) -> dict:
    """当前会话的成员关系视图，不带媒体凭证。"""
    version = recipe_version(c, s)
    tx_id = s["tx_channel_id"]
    muted = is_muted(c, s)
    rows = session_channels(c, s["sid"])
    exclusive = any(ch["kind"] == "broadcast" for ch in rows)
    out = []
    for ch in rows:
        p = permissions_for(c, s["user_id"], ch)
        out.append({"id": ch["id"], "name": ch["name"], "kind": ch["kind"],
                    "priority": ch["priority"], "joinedAt": ch["joined_at"],
                    "role": "tx" if ch["id"] == tx_id else "listen",
                    "muted": muted,
                    "talkAllowed": bool(p["transmit"]) and not muted,
                    "canEnter": p["listen"], "canTransmit": p["transmit"]})
    return {"version": version, "sid": s["sid"], "txChannelId": tx_id, "muted": muted,
            "exclusive": exclusive, "channels": out, "features": features_data(c)}


# ---------------------------------------------------------------- models
class JoinIn(BaseModel):
    mode: str = Field(pattern="^(anon|token|account)$")
    callsign: str | None = None
    token: str | None = None
    username: str | None = None
    password: str | None = None
    device: str | None = None      # 客户端上报的 MAC（可选）；缺省时不能绑定设备
    hwid: str | None = None        # 主板或系统盘序列号（可选）；与 MAC 组成双指纹


class UserAdminIn(BaseModel):
    is_admin: bool


class UserCreateIn(BaseModel):
    name: str = ""
    password: str | None = None
    token: str | None = None
    is_admin: bool = False


class ChannelRefIn(BaseModel):
    sid: str
    channel_id: str
    prewarm: bool = False


class SelectIn(ChannelRefIn):
    """双击频道 / VR 切台：加入并设为主频道。

    replace=True 时先退出其它频道（旧客户端的「切换」语义），默认保留其它收听；
    当前在广播频道时，无论 replace 与否都会先退出广播（自动切换，不报错）。
    """
    replace: bool = False


class LeaveIn(BaseModel):
    sid: str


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
    role_ids: list[str] = []


class RoleIn(BaseModel):
    name: str
    description: str = ""
    is_admin: bool = False


class RoleUpdateIn(BaseModel):
    name: str | None = None
    description: str | None = None
    is_admin: bool | None = None
    channels: list[str] | None = None


class RoleMembersIn(BaseModel):
    user_ids: list[str]


class KickIn(BaseModel):
    sid: str
    target: str            # 目标 identity 或 sid
    reason: str = ""
    hours: int = 24


class MuteIn(BaseModel):
    """v1.2.1：禁言是用户级（全局），channel_id 仅为兼容老客户端保留。

    老客户端仍会带 channel_id，行为不变；管理员会话可不带。
    """
    sid: str
    target: str
    channel_id: str | None = None
    muted: bool = True


class MoveIn(BaseModel):
    sid: str
    target: str
    to_channel: str


# ---------------------------------------------------------------- 会话与认证
@app.get("/healthz")
def healthz():
    with read_db() as c:
        n = c.execute("SELECT COUNT(*) c FROM channels").fetchone()["c"]
    return {"ok": True, "channels": n, "ttl": TOKEN_TTL}


def _setting_bool(settings: dict[str, str], key: str, default: bool = True) -> bool:
    raw = settings.get(key)
    if raw is None:
        return default
    return str(raw).strip().lower() not in ("0", "false", "no", "off", "")


def _setting_int(settings: dict[str, str], key: str, default: int, lo: int, hi: int) -> int:
    try:
        return max(lo, min(hi, int(settings.get(key, str(default)))))
    except (TypeError, ValueError):
        return default


def features_data(c: sqlite3.Connection) -> dict:
    """服务端增强功能两级管控的权威状态快照（持久化配置 + STT 运行态）。"""
    settings = dict(c.execute("SELECT k,v FROM settings").fetchall())
    avatar_enabled = _setting_bool(settings, "feature_avatar_enabled", True)
    stt_enabled = _setting_bool(settings, "feature_stt_enabled", True)
    stt_max_ch = _setting_int(settings, "feature_stt_max_channel", 4, 1, 16)
    stt_max_global = _setting_int(settings, "feature_stt_max_global", 8, 1, 32)
    svc = get_stt_service()
    stt_ready = svc.ready
    stt_active = bool(stt_enabled and stt_ready)
    stt_status = "active" if stt_active else ("disabled_by_admin" if stt_ready and not stt_enabled else svc.status)
    return {
        "avatarEnabled": avatar_enabled,
        "sttEnabled": stt_enabled,
        "sttReady": stt_ready,
        "sttActive": stt_active,
        "sttStatus": stt_status,
        "sttDetail": svc.detail,
        "sttMaxChannel": stt_max_ch,
        "sttMaxGlobal": stt_max_global,
    }


def sync_stt_settings_from_db(c: sqlite3.Connection) -> dict:
    feat = features_data(c)
    get_stt_service().configure(
        enabled=feat["sttEnabled"],
        max_per_channel=feat["sttMaxChannel"],
        max_global=feat["sttMaxGlobal"],
    )
    return feat


def server_info_data(c):
    settings = dict(c.execute("SELECT k,v FROM settings").fetchall())
    return {"ok": True, "name": settings.get("serverName", "VTR"),
            "authModes": {mode: settings.get("allow_" + mode, "1").lower() not in ("0", "false")
                          for mode in ("anon", "token", "account")},
            "audioCacheLimitMB": int(settings.get("audioCacheLimitMB", "200")), "version": "1.3.1"}


@app.get("/api/server/info")
def server_info():
    with read_db() as c:
        return server_info_data(c)


@app.post("/api/session/join")
def join(body: JoinIn, request: Request):
    with tx() as c:
        user_id, name = None, None
        info = server_info_data(c)
        if not info["authModes"][body.mode]:
            raise HTTPException(403, f"本服务器未开放 {body.mode} 登录")
        client_ip = request.client.host if request.client else None
        device_fp = device_fingerprint(body.device, body.hwid, client_ip)
        issued_token, token_expires = None, None
        if body.mode == "anon":
            anon_on = c.execute("SELECT v FROM settings WHERE k='allow_anon'").fetchone()
            if anon_on and anon_on["v"] == "0":
                raise HTTPException(403, "本服务器未开放匿名接入")
            if not device_fp:
                raise HTTPException(400, "缺少设备指纹，无法建立临时身份")
            callsign = norm_callsign(body.callsign)
            temp, issued_token, token_expires = claim_device_user(c, device_fp, callsign)
            user_id, name = temp["id"], temp["name"]
        elif body.mode == "token":
            if not body.token:
                raise HTTPException(400, "缺少 Token")
            digest = hashlib.sha256(body.token.encode()).hexdigest()
            hit = c.execute("SELECT * FROM credentials WHERE kind='token' AND secret=?", (digest,)).fetchone()
            if not hit:
                raise HTTPException(403, "Token 无效")
            if hit["expires_at"] is not None and hit["expires_at"] <= now():
                raise HTTPException(403, "Token 已过期，请用设备指纹重新接入")
            user = c.execute("SELECT * FROM users WHERE id=? AND status='active'",
                             (hit["user_id"],)).fetchone()
            if not user:
                raise HTTPException(403, "用户已禁用")
            if user["kind"] == "temp":
                c.execute("UPDATE credentials SET expires_at=? WHERE user_id=? AND kind='token'",
                          (now() + TEMP_TOKEN_TTL, user["id"]))
            if device_fp:
                c.execute("UPDATE user_devices SET last_seen=? WHERE fp_hash=?", (now(), device_fp))
            user_id, name = user["id"], user["name"]
            callsign = norm_callsign(body.callsign or name)
        else:
            if not body.username or not body.password:
                raise HTTPException(400, "缺少用户名或密码")
            # 用户名唯一（建号/转正时保证）；这里仍逐个验密，兼容历史同名数据：
            # 只有密码匹配的那一个账号会被选中，绝不会因为“第一条同名”而登错人。
            user, cred = None, None
            for row in c.execute("SELECT * FROM users WHERE name=? AND status='active' "
                                 "AND kind='permanent'", (body.username,)).fetchall():
                pw = c.execute("SELECT * FROM credentials WHERE user_id=? AND kind='password'",
                               (row["id"],)).fetchone()
                if pw and check_password(body.password, pw["secret"]):
                    user, cred = row, pw
                    break
            if not user or not cred:
                raise HTTPException(403, "用户名或密码错误")
            user_id, name = user["id"], user["name"]
            callsign = norm_callsign(body.callsign or name)

        # 封禁：同时检查 user_id 与 dev:<fp>（避免匿名先建临时号导致 dev:<fp> 封禁分支不可达）。
        ban = None
        if user_id:
            ban = c.execute("SELECT * FROM bans WHERE subject=? AND until>?",
                            (user_id, now())).fetchone()
        if not ban and device_fp:
            ban = c.execute("SELECT * FROM bans WHERE subject=? AND until>?",
                            ("dev:" + device_fp, now())).fetchone()
        if ban:
            raise HTTPException(403, f"你已被移出本次行动，{int((ban['until']-now())/3600+1)} 小时后可再次加入")

        sid = secrets.token_urlsafe(18)
        identity = f"u-{sid[:10]}"
        c.execute("INSERT INTO sessions(sid,user_id,callsign,identity,created,last_seen,device_fp) "
                  "VALUES(?,?,?,?,?,?,?)", (sid, user_id, callsign, identity, now(), now(), device_fp))
        credential = None
        if user_id and body.mode in ("token", "account"):
            rowc = c.execute("SELECT secret FROM credentials WHERE user_id=? AND kind=?",
                             (user_id, "token" if body.mode == "token" else "password")).fetchone()
            credential = rowc["secret"] if rowc else None
        c.execute("UPDATE sessions SET auth_mode=?, credential_secret=? WHERE sid=?", (body.mode, credential, sid))
        chans = visible_channels(c, user_id)
        row = c.execute("SELECT * FROM sessions WHERE sid=?", (sid,)).fetchone()
        user_row = c.execute("SELECT kind, avatar_hash FROM users WHERE id=?", (user_id,)).fetchone() if user_id else None
        result = {"sid": sid, "identity": identity, "callsign": callsign,
                "user": None if not user_id else {"id": user_id, "name": name,
                                                  "isAdmin": is_admin_user(c, user_id),
                                                  "kind": user_row["kind"],
                                                  "avatarHash": user_row["avatar_hash"] or "",
                                                  "roles": roles_for(c, user_id)},
                "token": issued_token,
                "tokenExpiresAt": token_expires,
                "authModes": info["authModes"], "serverName": info["name"],
                "features": features_data(c),
                "deviceBound": bool(norm_mac(body.device) and norm_hwid(body.hwid)),
                "banScope": "user" if user_id else "device" if device_fp else "session",
                "deviceBindingWarning": None if bool(norm_mac(body.device) and norm_hwid(body.hwid))
                else "设备指纹不完整，封禁强度有限",
                "muted": is_muted(c, row),
                "channels": chans,
                "server": {"ws": LIVEKIT_WS,
                           "audioCacheLimitMB": int((c.execute("SELECT v FROM settings WHERE k='audioCacheLimitMB'").fetchone() or {"v": 200})["v"])}}

        if request.headers.get("origin"):
            response = JSONResponse(result)
            response.set_cookie("vtr_admin", sid, httponly=True, secure=request.url.scheme == "https",
                                samesite="strict", max_age=SESSION_TTL)
            return response
        return result


class DeviceClaimIn(BaseModel):
    callsign: str | None = None
    device: str | None = None
    hwid: str | None = None


class PromoteIn(BaseModel):
    token: str | None = None      # 指纹领取的临时 token
    sid: str | None = None        # 或已连接会话（客户端注册窗口用这条）
    username: str
    password: str


class PasswordIn(BaseModel):
    sid: str
    old_password: str = ""
    new_password: str


@app.post("/api/device/claim")
def device_claim(body: DeviceClaimIn, request: Request):
    """设备指纹换取临时身份；同一指纹重复调用只续期，不新建用户。"""
    with tx() as c:
        fp = device_fingerprint(body.device, body.hwid, request.client.host if request.client else None)
        if not fp:
            raise HTTPException(400, "缺少设备指纹")
        ban = c.execute("SELECT * FROM bans WHERE subject=? AND until>?", ("dev:" + fp, now())).fetchone()
        if ban:
            raise HTTPException(403, f"你已被移出本次行动，{int((ban['until']-now())/3600+1)} 小时后可再次加入")
        user, token, expires = claim_device_user(c, fp, body.callsign or "")
        return {"userId": user["id"], "name": user["name"], "kind": "temp",
                "token": token, "tokenExpiresAt": expires}


@app.post("/api/account/promote")
def promote_account(body: PromoteIn, request: Request):
    """临时用户转正：保留 user_id 与全部角色，token 变永久。"""
    with tx() as c:
        user_id = None
        if body.token:
            hit = c.execute("SELECT * FROM credentials WHERE kind='token' AND secret=?",
                            (hash_token(body.token),)).fetchone()
            if not hit:
                raise HTTPException(403, "Token 无效")
            if hit["expires_at"] is not None and hit["expires_at"] <= now():
                raise HTTPException(403, "Token 已过期，请用设备指纹重新接入")
            user_id = hit["user_id"]
        elif body.sid:
            session = get_session(c, body.sid)
            user_id = session["user_id"]
            if not user_id:
                raise HTTPException(403, "当前会话没有账号身份")
        else:
            raise HTTPException(400, "缺少 token 或 sid")
        user = c.execute("SELECT * FROM users WHERE id=? AND status='active'", (user_id,)).fetchone()
        if not user:
            raise HTTPException(403, "用户不存在或已禁用")
        if user["kind"] == "permanent":
            raise HTTPException(409, "该用户已是正式账号")
        username = (body.username or "").strip()[:CALLSIGN_MAX]
        if not username or len(body.password or "") < 6:
            raise HTTPException(400, "用户名不能为空，密码至少 6 位")
        if username_taken(c, username, user["id"]):
            raise HTTPException(409, "该用户名已被占用，换一个再试")
        c.execute("UPDATE users SET kind='permanent', name=? WHERE id=?", (username, user["id"]))
        c.execute("INSERT OR REPLACE INTO credentials(user_id,kind,secret,created_at,expires_at) "
                  "VALUES(?,'password',?,?,NULL)", (user["id"], hash_password(body.password), now()))
        c.execute("UPDATE credentials SET expires_at=NULL WHERE user_id=? AND kind='token'", (user["id"],))
        # 指纹只用于临时身份：转正后解除本机绑定，历史保留供管理员查找。
        for dev in c.execute("SELECT fp_hash FROM user_devices WHERE user_id=?", (user["id"],)).fetchall():
            retire_device(c, dev["fp_hash"], user["id"])
        return {"userId": user["id"], "name": username, "kind": "permanent"}


@app.post("/api/account/password")
def change_password(body: PasswordIn, request: Request):
    """正式账号改密码：校验当前密码，成功后旧密码立即失效（在线会话保留）。"""
    with tx() as c:
        session = get_session(c, body.sid)
        user_id = session["user_id"]
        if not user_id:
            raise HTTPException(403, "当前会话没有账号身份")
        user = c.execute("SELECT * FROM users WHERE id=? AND status='active'", (user_id,)).fetchone()
        if not user:
            raise HTTPException(403, "用户不存在或已禁用")
        if user["kind"] != "permanent":
            raise HTTPException(409, "临时账号没有密码，请先转正")
        row = c.execute("SELECT secret FROM credentials WHERE user_id=? AND kind='password'",
                        (user_id,)).fetchone()
        if not row or not check_password(body.old_password or "", row["secret"]):
            raise HTTPException(403, "当前密码不正确")
        if len(body.new_password or "") < 6:
            raise HTTPException(400, "新密码至少 6 位")
        new_hash = hash_password(body.new_password)
        c.execute("UPDATE credentials SET secret=?, created_at=? WHERE user_id=? AND kind='password'",
                  (new_hash, now(), user_id))
        # 保留当前在线会话：同步更新当前会话记录的凭据摘要，防止下一次心跳被 get_session 误判为「凭据已撤销」。
        c.execute("UPDATE sessions SET credential_secret=? WHERE sid=? AND auth_mode='account'",
                  (new_hash, session["sid"]))
        return {"ok": True}


@app.get("/api/presence")
def presence(sid: str):
    """软件层在线名单：身份、角色、所在频道、状态。批量查询消除 N+1，LiveKit 不参与。"""
    with read_db() as c:
        get_session(c, sid)
        cutoff = now() - SESSION_TTL
        # 5 条常量级批量查询替代原先的 O(U + S) 次逐行查询。
        user_roles_map: dict[str, list[dict]] = {}
        for r in c.execute(
            "SELECT rm.user_id, r.id, r.name, r.is_admin FROM role_members rm "
            "JOIN roles r ON r.id = rm.role_id ORDER BY r.is_admin DESC, r.name, r.id"
        ).fetchall():
            user_roles_map.setdefault(r["user_id"], []).append(
                {"id": r["id"], "name": r["name"], "is_admin": bool(r["is_admin"])}
            )
        muted_subjects = {r["subject"] for r in c.execute("SELECT subject FROM person_mutes").fetchall()}
        ch_kinds = {r["id"]: r["kind"] for r in c.execute("SELECT id, kind FROM channels").fetchall()}
        sc_map: dict[str, list[str]] = {}
        for r in c.execute("SELECT sid, channel_id FROM session_channels ORDER BY joined_at").fetchall():
            sc_map.setdefault(r["sid"], []).append(r["channel_id"])

        out: dict[str, dict] = {}
        for u in c.execute("SELECT id,name,kind,status,avatar_hash FROM users").fetchall():
            out[u["id"]] = {"userId": u["id"], "name": u["name"], "kind": u["kind"],
                            "avatarHash": u["avatar_hash"] or "",
                            "online": False, "sessions": 0, "channels": [], "txChannelId": None,
                            "identities": [], "state": "offline", "roles": user_roles_map.get(u["id"], [])}
        rows = c.execute("SELECT * FROM sessions WHERE last_seen > ? ORDER BY last_seen DESC",
                         (cutoff,)).fetchall()
        for s in rows:
            uid = s["user_id"]
            if uid not in out:
                continue
            entry = out[uid]
            if not entry["online"]:
                entry["online"] = True
                entry["name"] = s["callsign"] or entry["name"]
            entry["sessions"] += 1
            if s["identity"] not in entry["identities"]:
                entry["identities"].append(s["identity"])
            chans = sc_map.get(s["sid"], [])
            if chans:
                entry["channels"] = sorted(set(entry["channels"]) | set(chans))
            if s["tx_channel_id"]:
                entry["txChannelId"] = s["tx_channel_id"]
            if mute_subject(s) in muted_subjects:
                entry["state"] = "muted"
            elif entry["state"] in ("offline", "idle", "listening"):
                entry["state"] = "transmitting" if s["tx_channel_id"] else ("listening" if chans else "idle")
        for entry in out.values():
            if entry["txChannelId"] and entry["state"] == "transmitting":
                if ch_kinds.get(entry["txChannelId"]) == "broadcast":
                    entry["state"] = "broadcasting"
        return {"users": list(out.values())}


@app.post("/api/session/leave")
def leave(body: LeaveIn | None = None, sid: str | None = None):
    s = body.sid if body else sid
    if not s:
        raise HTTPException(400, "缺少 sid")
    to_remove: list[tuple[str, str]] = []
    with tx() as c:
        row = c.execute("SELECT * FROM sessions WHERE sid=?", (s,)).fetchone()
        if row:
            to_remove = [(cid, row["identity"]) for cid in media_rooms(c, s)]
            c.execute("DELETE FROM session_channels WHERE sid=?", (s,))
            c.execute("DELETE FROM session_mutes WHERE sid=?", (s,))
            c.execute("DELETE FROM recipe_versions WHERE sid=?", (s,))
            c.execute("DELETE FROM sessions WHERE sid=?", (s,))
    # 在 SQLite 事务提交之后再调用外部 LiveKit RemoveParticipant，避免网络耗时卡死写锁。
    for cid, ident in to_remove:
        lk_remove(cid, ident)
    return {"ok": True}


# ---------------------------------------------------------------- 配方
@app.post("/api/session/select-channel")
def select_channel(body: SelectIn):
    """双击频道 / VR 切台：加入该频道并设为主频道（收发）。

    普通频道之间：其它已加入频道保留，降为只收；replace=True 时先退出其它频道。
    广播频道：独占 —— 清空其它所有频道，只在该广播频道收听。
    当前在广播频道时：双击任何频道都自动退出广播并切换，不返回 403；
    退出广播后不自动恢复之前的普通频道。
    """
    with tx() as c:
        s = get_session(c, body.sid)
        ch = require_listenable(c, s, body.channel_id)
        can_tx = permissions_for(c, s["user_id"], ch)["transmit"]
        # 双击 voice 频道 = 加入并设为发射频道，无发射权限就没有可执行的语义；
        # 广播频道可以被仅收听的成员独占进入（用于协同控制 BGM），此时不设发射目标。
        if ch["kind"] == "voice" and not can_tx:
            raise HTTPException(403, "无发射权限")
        with relationship_change(c, s):
            replace = body.replace or ch["kind"] == "broadcast" or current_broadcast(c, s["sid"]) is not None
            add_member(c, s["sid"], ch["id"])
            set_tx(c, s["sid"], ch["id"] if can_tx else None)
            if replace:
                clear_other_channels(c, s, ch["id"])
            out = build_recipe(c, reload_session(c, s["sid"]), prewarm=body.prewarm)
        return out


@app.post("/api/session/join-channel")
def join_channel(body: ChannelRefIn):
    """右击频道 → 加入收听，不改变主频道。

    广播频道例外：进入广播即独占，会清空其它频道，发射频道为空。
    广播独占期间加入其它频道返回 403。
    """
    with tx() as c:
        s = get_session(c, body.sid)
        ch = require_listenable(c, s, body.channel_id)
        block_if_broadcast_exclusive(c, s, ch["id"])
        already = is_member(c, s["sid"], ch["id"])
        with relationship_change(c, s):
            if ch["kind"] == "broadcast":
                enter_broadcast_exclusive(c, s, ch)
            else:
                add_member(c, s["sid"], ch["id"])
            out = build_recipe(c, reload_session(c, s["sid"]), prewarm=body.prewarm)
        out.update({"ok": True, "already": already})
        return out


@app.post("/api/session/leave-channel")
def leave_channel(body: ChannelRefIn):
    """右击已加入频道 → 退出收听。

    若它正是主频道则清空主频道；退出广播频道后独占解除，
    不会自动回到原普通频道，必须重新 join/select。
    """
    with tx() as c:
        s = get_session(c, body.sid)
        ch = c.execute("SELECT * FROM channels WHERE id=?", (body.channel_id,)).fetchone()
        if not ch:
            raise HTTPException(404, "频道不存在")
        with relationship_change(c, s):
            removed = c.execute("DELETE FROM session_channels WHERE sid=? AND channel_id=?",
                                (s["sid"], ch["id"])).rowcount > 0
            if s["tx_channel_id"] == ch["id"]:
                set_tx(c, s["sid"], None)
            out = build_recipe(c, reload_session(c, s["sid"]), prewarm=body.prewarm)
        out.update({"ok": True, "left": removed})
        return out


@app.get("/api/session/recipe")
def my_recipe(sid: str, prewarm: bool = False):
    """Refresh checked media credentials without changing channel relationships."""
    with read_db() as c:
        return build_recipe(c, get_session(c, sid), prewarm=prewarm)


@app.get("/api/session/channels")
def my_channels(sid: str):
    """只返回当前会话已加入的频道，以及发射频道和禁言状态。"""
    with read_db() as c:
        return session_state(c, get_session(c, sid))


@app.get("/api/session/roles")
def my_roles(sid: str):
    with read_db() as c:
        return roles_for(c, get_session(c, sid)["user_id"])


# ---------------------------------------------------------------- BGM（广播频道的播放列表）
AUDIO_DIR = os.environ.get("VTR_AUDIO_DIR", "/var/lib/vtr/audio")


def _audio_dir() -> str:
    os.makedirs(AUDIO_DIR, exist_ok=True)
    return AUDIO_DIR


def receives_binding(c: sqlite3.Connection, s: sqlite3.Row, cid: str) -> bool:
    """当前会话是否通过「所在 voice 频道绑定」接收该广播（D02 派生接收）。"""
    for ch in session_channels(c, s["sid"]):
        if ch["kind"] == "voice" and cid in json.loads(ch["bindings"] or "[]"):
            return True
    return False


def can_receive_broadcast(c: sqlite3.Connection, s: sqlite3.Row, ch: sqlite3.Row) -> bool:
    """能听该广播：有成员资格，或所在频道绑定了它。"""
    if ch["kind"] != "broadcast":
        return can_enter_channel(c, s, ch)
    return can_enter_channel(c, s, ch) or receives_binding(c, s, ch["id"])


@app.get("/api/channels/{cid}/audio")
def audio_list(cid: str, sid: str):
    with bgm_lock(cid), tx() as c:
        c.execute("BEGIN IMMEDIATE")
        s = get_session(c, sid)
        ch = c.execute("SELECT * FROM channels WHERE id=?", (cid,)).fetchone()
        if not ch:
            raise HTTPException(404, "频道不存在")
        if not can_receive_broadcast(c, s, ch):
            raise HTTPException(403, "无权收听该频道")
        rows = c.execute("SELECT id,name,hash,size,created_at FROM audio WHERE channel_id=? ORDER BY created_at",
                         (cid,)).fetchall()
        previous = c.execute("SELECT revision FROM playback WHERE channel_id=?", (cid,)).fetchone()
        pb = playback_snapshot(c, cid, time.time())
        result = {"assets": [dict(r, durationMs=audio_duration(r)) for r in rows], "playback": pb,
                "cacheLimitMB": int((c.execute("SELECT v FROM settings WHERE k='audioCacheLimitMB'").fetchone() or {"v": 200})["v"])}

    if previous and pb["revision"] != previous["revision"]:
        notify_playback(cid, pb)
    return result


@app.post("/api/channels/{cid}/audio")
async def audio_upload(cid: str, request: Request, sid: str, name: str):
    """客户端上传：请求体就是文件字节，文件名走 query。"""
    require_admin(request, sid)
    body = await request.body()
    if len(body) > 40 * 1024 * 1024:
        raise HTTPException(413, "文件超过 40 MB")
    if not body or os.path.splitext(name)[1].lower() not in {".mp3", ".wav", ".ogg", ".flac", ".m4a"}:
        raise HTTPException(400, "文件为空或格式不支持")
    with tx() as c:
        s = get_session(c, sid)
        ch = c.execute("SELECT * FROM channels WHERE id=?", (cid,)).fetchone()
        if not ch or ch["kind"] != "broadcast":
            raise HTTPException(400, "只有广播频道可以放音频")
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
        if not ch or not can_receive_broadcast(c, s, ch):
            raise HTTPException(403, "无权下载")
        path = os.path.join(_audio_dir(), row["hash"])
    if not os.path.exists(path):
        raise HTTPException(410, "文件已丢失")
    from fastapi.responses import FileResponse
    return FileResponse(path, media_type="application/octet-stream", filename=row["name"])


@app.delete("/api/channels/{cid}/audio/{aid}")
def audio_delete(cid: str, aid: str, sid: str, request: Request):
    require_admin(request, sid)
    with bgm_lock(cid), tx() as c:
        c.execute("BEGIN IMMEDIATE")
        s = get_session(c, sid)
        pb = playback_snapshot(c, cid, time.time())
        c.execute("DELETE FROM audio WHERE id=? AND channel_id=?", (aid, cid))
        stopped = pb["assetId"] == aid
        if stopped:
            c.execute("UPDATE playback SET status='stopped',asset_id=NULL,started_at=NULL,offset_ms=0,"
                      "loop=0,duration_ms=NULL,by=?,by_callsign=?,revision=revision+1,updated_at=? WHERE channel_id=?",
                      (s["user_id"] or s["identity"], s["callsign"], time.time(), cid))
            pb = playback_snapshot(c, cid, time.time())
    if stopped:
        notify_playback(cid, pb)
    return {"ok": True}


# Channel locks also cover notification order. SQLite serializes persistent revisions.
_bgm_locks: dict[str, threading.RLock] = {}
_bgm_gate = threading.Lock()


def bgm_lock(cid):
    with _bgm_gate:
        return _bgm_locks.setdefault(cid, threading.RLock())


def playback_snapshot(c, cid, stamp):
    row = c.execute("SELECT * FROM playback WHERE channel_id=?", (cid,)).fetchone()
    if row is None:
        return dict(channelId=cid, revision=0, status="stopped", assetId=None,
                    startedAt=None, offsetMs=0, loop=False, by=None, serverTime=stamp, durationMs=None)
    r = dict(row)
    if (r["status"] == "playing" and not r["loop"] and r["duration_ms"] is not None
            and playback_position(r, stamp) >= r["duration_ms"]):
        c.execute("UPDATE playback SET status='stopped',asset_id=NULL,started_at=NULL,offset_ms=0,"
                  "loop=0,duration_ms=NULL,by='system',by_callsign='system',revision=revision+1,updated_at=? WHERE channel_id=?", (stamp, cid))
        return playback_snapshot(c, cid, stamp)
    author = c.execute("SELECT callsign FROM sessions WHERE user_id=? OR identity=? ORDER BY last_seen DESC LIMIT 1",
                       (r["by"], r["by"])).fetchone()
    return dict(channelId=cid, revision=r["revision"], status=r["status"], assetId=r["asset_id"],
                startedAt=r["started_at"], offsetMs=r["offset_ms"], loop=bool(r["loop"]),
                by=r["by"], byCallsign=r["by_callsign"] or (author["callsign"] if author else r["by"]), serverTime=stamp, durationMs=r["duration_ms"])


def playback_position(r, stamp):
    pos = r["offset_ms"] + max(0, stamp - (r["started_at"] or stamp)) * 1000
    if r["loop"] and r["duration_ms"]:
        pos %= r["duration_ms"]
    return int(pos)


def audio_duration(row):
    """Returns duration in ms, or None when the file has no readable audio header.
    Unknown duration must not block playback: the server simply never auto-ends it."""
    path = os.path.join(_audio_dir(), row["hash"])
    try:
        stat = os.stat(path)
        return _audio_duration_cached(path, stat.st_mtime_ns, stat.st_size)
    except OSError:
        return None


@lru_cache(maxsize=2048)
def _audio_duration_cached(path, modified, size):
    try:
        result = subprocess.run(["ffprobe", "-v", "error", "-show_entries", "format=duration",
                                 "-of", "default=noprint_wrappers=1:nokey=1",
                                 path], capture_output=True, text=True, timeout=10, check=True)
        duration = round(float(result.stdout.strip()) * 1000)
        if duration > 0:
            return duration
    except (OSError, ValueError, subprocess.SubprocessError):
        pass
    return None


def playback_channel(c, cid, sid, control=False):
    s = get_session(c, sid)
    ch = c.execute("SELECT * FROM channels WHERE id=?", (cid,)).fetchone()
    if not ch or ch["kind"] != "broadcast":
        raise HTTPException(400, "只有广播频道能播放")
    if control:
        if not is_member(c, sid, cid) or not can_enter_channel(c, s, ch):
            raise HTTPException(403, "必须主动加入广播频道才能控制播放")
    elif not can_receive_broadcast(c, s, ch):
        raise HTTPException(403, "无权收听该频道")
    return s


@app.get("/api/channels/{cid}/playback")
def playback_get(cid: str, sid: str):
    with bgm_lock(cid):
        with tx() as c:
            c.execute("BEGIN IMMEDIATE")
            playback_channel(c, cid, sid)
            previous = c.execute("SELECT revision FROM playback WHERE channel_id=?", (cid,)).fetchone()
            pb = playback_snapshot(c, cid, time.time())
        if previous and pb["revision"] != previous["revision"]:
            notify_playback(cid, pb)
        return pb


def notify_playback(cid, pb):
    try:
        lk_call("SendData", {"room": cid, "topic": "vtr.bgm.state", "kind": 0,
                             "data": base64.b64encode(json.dumps(pb).encode()).decode()})
        return True
    except Exception:
        logging.warning("BGM SendData failed for %s", cid, exc_info=True)
        return False


@app.post("/api/channels/{cid}/playback")
def playback_set(cid: str, body: dict, sid: str):
    with bgm_lock(cid):
        with tx() as c:
            c.execute("BEGIN IMMEDIATE")
            s = playback_channel(c, cid, sid, True)
            stamp = time.time()
            pb = playback_snapshot(c, cid, stamp)
            action = body.get("action") or ("play" if body.get("assetId") else "stop")
            if (action not in ("play", "pause", "resume", "stop", "set-loop", "seek")
                    or action == "pause" and pb["status"] != "playing"
                    or action == "resume" and pb["status"] != "paused"
                    or action == "set-loop" and pb["status"] == "stopped"):
                return JSONResponse(pb, status_code=409)
            changed = not (action == "stop" and pb["status"] == "stopped")
            if action == "play":
                row = c.execute("SELECT * FROM audio WHERE id=? AND channel_id=?", (body.get("assetId"), cid)).fetchone()
                if not row:
                    raise HTTPException(404, "该音频不在这个频道里")
                duration = audio_duration(row)
                stamp = time.time()
                pb["serverTime"] = stamp
                offset = body.get("offsetMs", 0)
                if not isinstance(offset, int) or isinstance(offset, bool) or offset < 0:
                    raise HTTPException(400, "播放偏移越界")
                if duration is not None and offset >= duration:
                    raise HTTPException(400, "播放偏移越界")
                pb.update(status="playing", assetId=row["id"], startedAt=stamp, offsetMs=offset,
                          loop=bool(body.get("loop", False)), durationMs=duration)
            elif action == "seek":
                if pb["status"] == "stopped" or not pb["assetId"]:
                    return JSONResponse(pb, status_code=409)
                offset = body.get("offsetMs")
                if not isinstance(offset, int) or isinstance(offset, bool) or offset < 0:
                    raise HTTPException(400, "播放偏移越界")
                if pb["durationMs"] is not None and offset >= pb["durationMs"]:
                    raise HTTPException(400, "播放偏移越界")
                pb.update(offsetMs=offset, startedAt=stamp if pb["status"] == "playing" else None)
            elif action == "stop":
                pb.update(status="stopped", assetId=None, startedAt=None, offsetMs=0, loop=False, durationMs=None)
            elif action == "resume":
                pb.update(status="playing", startedAt=stamp)
            else:
                if pb["status"] == "playing":
                    r = dict(offset_ms=pb["offsetMs"], started_at=pb["startedAt"], loop=pb["loop"], duration_ms=pb["durationMs"])
                    pb.update(offsetMs=playback_position(r, stamp), startedAt=stamp)
                if action == "pause":
                    pb.update(status="paused", startedAt=None)
                else:
                    changed = pb["loop"] != bool(body.get("loop"))
                    pb["loop"] = bool(body.get("loop"))
            if changed:
                pb.update(revision=pb["revision"] + 1, by=s["user_id"] or s["identity"], byCallsign=s["callsign"])
                c.execute("INSERT OR REPLACE INTO playback(channel_id,asset_id,started_at,offset_ms,loop,by,updated_at,status,revision,duration_ms,by_callsign) VALUES(?,?,?,?,?,?,?,?,?,?,?)",
                          (cid, pb["assetId"], pb["startedAt"], pb["offsetMs"], int(pb["loop"]), pb["by"], stamp, pb["status"], pb["revision"], pb["durationMs"], pb["byCallsign"]))
            else:
                pb = playback_snapshot(c, cid, stamp)
        # Never allow a transport failure to roll back committed state.
        return dict(pb, notified=notify_playback(cid, pb))


@app.post("/api/channels/{cid}/playback/{action}")
def playback_action(cid: str, action: str, sid: str):
    return playback_set(cid, {"action": action}, sid)


@app.get("/api/channels")
def list_channels(sid: str):
    with read_db() as c:
        s = get_session(c, sid)
        return {"channels": visible_channels(c, s["user_id"])}


@app.post("/api/session/members")
def members(body: dict):
    """在线成员（按频道聚合）。供客户端成员列表使用。"""
    sid = body.get("sid")
    with tx() as c:
        get_session(c, sid)
        # 只有「控制服务还认得的会话」才算在线；LiveKit 里残留的幽灵不进成员列表。
        alive = {r["identity"]: r for r in c.execute(
            "SELECT identity,callsign,user_id FROM sessions WHERE last_seen > ?", (now() - SESSION_TTL,))}
        seen_users: set[str] = set()   # 同一账号多开只显示一次，避免出现好几个「指挥官」
        out = {}
        for ch in c.execute("SELECT id,name,kind FROM channels").fetchall():
            seen, keep = set(), []
            for p in lk_list(ch["id"]):
                ident = p.get("identity")
                if not ident or ident not in alive or ident in seen:
                    continue
                account = alive[ident]["user_id"] or ident
                if account in seen_users:
                    continue
                seen.add(ident); seen_users.add(account)
                keep.append({"identity": ident, "name": alive[ident]["callsign"] or p.get("name"),
                             "joinedAt": p.get("joinedAt")})
            if keep:
                out[ch["id"]] = {"name": ch["name"], "members": keep}
        return {"rooms": out}


# ---------------------------------------------------------------- 管理操作
def is_admin(request: Request, sid: str | None = None) -> bool:
    handle = request.headers.get("x-vtr-admin") or request.cookies.get("vtr_admin") or request.query_params.get("sid") or sid
    if not handle:
        return False
    with read_db() as c:
        legacy = c.execute("SELECT * FROM admin_sessions WHERE sid=? AND expires>?", (handle, now())).fetchone()
        if legacy:
            started = float(c.execute("SELECT v FROM settings WHERE k='admin_transition_started'").fetchone()["v"])
            if now() > started + 30 * 86400:
                return False
            # Unmapped historical shared-password sessions never grant user privileges.
            if legacy["user_id"]:
                handle = (c.execute("SELECT sid FROM sessions WHERE user_id=? ORDER BY created DESC", (legacy["user_id"],)).fetchone() or {"sid": ""})["sid"]
        try:
            session = get_session(c, handle)
        except HTTPException:
            return False
        user = c.execute("SELECT * FROM users WHERE id=? AND status='active'", (session["user_id"],)).fetchone()
        mode = session["auth_mode"]
        if mode not in ("account", "token") or not server_info_data(c)["authModes"][mode]:
            return False
        cred = c.execute("SELECT secret FROM credentials WHERE user_id=? AND kind=?",
                         (session["user_id"], "token" if mode == "token" else "password")).fetchone()
        return bool(user and is_admin_user(c, user["id"]) and cred and cred["secret"] == session["credential_secret"])


def require_admin(request: Request, sid: str | None = None) -> None:
    if not is_admin(request, sid):
        raise HTTPException(403, "需要服务器管理员")
    if request.cookies.get("vtr_admin") and request.method not in ("GET", "HEAD"):
        origin = request.headers.get("origin")
        if not origin or origin.rstrip("/") != str(request.base_url).rstrip("/"):
            raise HTTPException(403, "无效的管理请求 Origin")


def checked_ids(c, table: str, ids) -> list[str]:
    if not isinstance(ids, list) or any(not isinstance(i, str) for i in ids):
        raise HTTPException(400, "ID 必须是字符串数组")
    ids = sorted(set(ids))
    for item in ids:
        if not c.execute(f"SELECT 1 FROM {table} WHERE id=?", (item,)).fetchone():
            raise HTTPException(404, f"{table} ID 不存在: {item}")
    return ids


def admin_role_id(c) -> str | None:
    row = c.execute("SELECT id FROM roles WHERE is_admin=1 ORDER BY created_at LIMIT 1").fetchone()
    return row["id"] if row else None


def set_channel_roles(c, cid: str, ids) -> None:
    ids = checked_ids(c, "roles", ids)
    # 广播频道的进入权等于播放列表操作权：必须至少有一个准入角色，缺省挂管理角色。
    if c.execute("SELECT 1 FROM channels WHERE id=? AND kind='broadcast'", (cid,)).fetchone() and not ids:
        fallback = admin_role_id(c)
        if not fallback:
            raise HTTPException(400, "广播频道必须指定准入角色，且当前没有管理角色可用")
        ids = [fallback]
    c.execute("DELETE FROM channel_roles WHERE channel_id=?", (cid,))
    c.executemany("INSERT INTO channel_roles VALUES(?,?)", [(cid, rid) for rid in ids])


def prune_channel_members(c) -> None:
    """Revocation removes direct membership and its derived media subscriptions."""
    for s in c.execute("SELECT * FROM sessions").fetchall():
        for ch in session_channels(c, s["sid"]):
            if not can_enter_channel(c, s, ch):
                c.execute("DELETE FROM session_channels WHERE sid=? AND channel_id=?", (s["sid"], ch["id"]))
                if s["tx_channel_id"] == ch["id"]:
                    set_tx(c, s["sid"], None)


@contextmanager
def role_access_change(c):
    sessions = c.execute("SELECT * FROM sessions").fetchall()
    before = {s["sid"]: media_rooms(c, s["sid"]) for s in sessions}
    yield
    prune_channel_members(c)
    sync_all_recipe_versions(c)
    removed = {}
    try:
        for s in sessions:
            remove_rooms(before[s["sid"]] - media_rooms(c, s["sid"]), s["identity"],
                         removed.setdefault(s["sid"], []))
    except Exception as exc:
        c.rollback()
        raise HTTPException(409, {"error": str(exc), "reconnectRooms": removed,
                                  "mediaRestored": not any(removed.values())}) from exc


def role_data(c, rid: str) -> dict:
    row = c.execute("SELECT * FROM roles WHERE id=?", (rid,)).fetchone()
    if not row:
        raise HTTPException(404, "角色不存在")
    return {"id": rid, "name": row["name"], "description": row["description"],
            "is_admin": bool(row["is_admin"]),
            "members": [r["user_id"] for r in c.execute(
                "SELECT user_id FROM role_members WHERE role_id=? ORDER BY user_id", (rid,))],
            "channels": [r["channel_id"] for r in c.execute(
                "SELECT channel_id FROM channel_roles WHERE role_id=? ORDER BY channel_id", (rid,))]}


def role_name(raw: str) -> str:
    name = raw.strip()
    if not name:
        raise HTTPException(400, "角色名不能为空")
    return name


def protect_last_admin_role(c, role: dict) -> None:
    if role["is_admin"] and not c.execute(
            "SELECT 1 FROM roles WHERE is_admin=1 AND id<>?", (role["id"],)).fetchone():
        raise HTTPException(409, "这是最后一个管理角色，删除或取消管理权限后将无人能管理系统")


@app.get("/api/roles")
def list_roles(request: Request):
    require_admin(request)
    with read_db() as c:
        return [role_data(c, r["id"]) for r in c.execute("SELECT id FROM roles ORDER BY name,id").fetchall()]


@app.post("/api/roles")
def create_role(body: RoleIn, request: Request):
    require_admin(request)
    with tx() as c:
        rid = new_id()
        try:
            c.execute("INSERT INTO roles VALUES(?,?,?,?,?)",
                      (rid, role_name(body.name), body.description, int(body.is_admin), now()))
        except sqlite3.IntegrityError as exc:
            raise HTTPException(409, "角色名已存在") from exc
        return role_data(c, rid)


@app.post("/api/roles/{rid}")
def update_role(rid: str, body: RoleUpdateIn, request: Request):
    require_admin(request)
    with tx() as c:
        c.execute("BEGIN IMMEDIATE")
        role = role_data(c, rid)
        if body.is_admin is False:
            protect_last_admin_role(c, role)
        with role_access_change(c):
            fields = body.model_dump(exclude_unset=True)
            if any(value is None for value in fields.values()):
                raise HTTPException(400, "角色字段不能为 null")
            if "channels" in fields:
                channels = checked_ids(c, "channels", fields.pop("channels"))
                c.execute("DELETE FROM channel_roles WHERE role_id=?", (rid,))
                c.executemany("INSERT INTO channel_roles VALUES(?,?)", [(cid, rid) for cid in channels])
            if "name" in fields:
                fields["name"] = role_name(fields["name"])
            if fields:
                try:
                    c.execute("UPDATE roles SET " + ", ".join(f"{key}=?" for key in fields) + " WHERE id=?",
                              (*fields.values(), rid))
                except sqlite3.IntegrityError as exc:
                    raise HTTPException(409, "角色名已存在") from exc
        return role_data(c, rid)


@app.delete("/api/roles/{rid}")
def delete_role(rid: str, request: Request):
    require_admin(request)
    with tx() as c:
        c.execute("BEGIN IMMEDIATE")
        protect_last_admin_role(c, role_data(c, rid))
        with role_access_change(c):
            c.execute("DELETE FROM role_members WHERE role_id=?", (rid,))
            c.execute("DELETE FROM channel_roles WHERE role_id=?", (rid,))
            c.execute("DELETE FROM roles WHERE id=?", (rid,))
        return {"ok": True}


@app.post("/api/roles/{rid}/members")
def add_role_members(rid: str, body: RoleMembersIn, request: Request):
    require_admin(request)
    with tx() as c:
        c.execute("BEGIN IMMEDIATE")
        role = role_data(c, rid)
        users = checked_ids(c, "users", body.user_ids)
        if role["is_admin"]:
            for uid in users:
                kind = c.execute("SELECT kind FROM users WHERE id=?", (uid,)).fetchone()
                if kind and kind["kind"] == "temp":
                    raise HTTPException(400, "临时用户不能被授予管理角色，请先转正")
        c.executemany("INSERT OR IGNORE INTO role_members VALUES(?,?)", [(rid, uid) for uid in users])
        return role_data(c, rid)


@app.delete("/api/roles/{rid}/members")
def remove_role_members(rid: str, body: RoleMembersIn, request: Request):
    require_admin(request)
    with tx() as c:
        c.execute("BEGIN IMMEDIATE")
        role = role_data(c, rid)
        users = checked_ids(c, "users", body.user_ids)
        if role["is_admin"] and root_user_id(c) in users:
            raise HTTPException(409, "固定管理员不可移出管理角色")
        if role["is_admin"]:
            placeholders = ",".join("?" for _ in users) or "''"
            left = c.execute("SELECT COUNT(*) FROM role_members m JOIN roles r ON r.id=m.role_id "
                             "WHERE r.is_admin=1 AND m.user_id NOT IN (" + placeholders + ")",
                             users).fetchone()[0]
            if left == 0 and not root_user_id(c):
                raise HTTPException(409, "至少保留一名管理员，否则将无人能管理系统")
        with role_access_change(c):
            c.executemany("DELETE FROM role_members WHERE role_id=? AND user_id=?", [(rid, uid) for uid in users])
        return role_data(c, rid)


@app.post("/api/admin/kick")
def admin_kick(body: KickIn, request: Request):
    """仅服务器管理员可踢出。"""
    require_admin(request, body.sid)
    with tx() as c:
        admin = get_session(c, body.sid)
        target = c.execute("SELECT * FROM sessions WHERE identity=? OR sid=?",
                           (body.target, body.target)).fetchone()
        if not target:
            raise HTTPException(404, "目标不在线")
        subject = mute_subject(target)
        c.execute("INSERT OR REPLACE INTO bans(subject,until,reason,by,at) VALUES(?,?,?,?,?)",
                  (subject, now() + body.hours * 3600, body.reason, admin["callsign"], now()))
        invalidate_sessions(c, subject_sessions(c, target))
        return {"ok": True, "identity": target["identity"], "subject": subject,
                "ban_hours": body.hours}


@app.post("/api/admin/mute")
def admin_mute(body: MuteIn, request: Request):
    """用户级禁言：一次生效于该用户所在/将进入的所有频道。

    channel_id 仅为兼容老客户端保留，
    不再作为禁言记录的维度。被禁言者仍可加入/退出/切换频道，只是 token 不可发布。
    """
    require_admin(request, body.sid)
    with tx() as c:
        admin = get_session(c, body.sid)
        target = c.execute("SELECT * FROM sessions WHERE identity=? OR sid=?",
                           (body.target, body.target)).fetchone()
        if not target:
            raise HTTPException(404, "目标不在线")
        ch = None
        if body.channel_id:
            ch = c.execute("SELECT * FROM channels WHERE id=?", (body.channel_id,)).fetchone()
            if not ch:
                raise HTTPException(404, "频道不存在")

        subject = mute_subject(target)          # v1.2.1：禁言跟人（全局），不跟频道/会话
        if body.muted:
            c.execute("INSERT OR REPLACE INTO person_mutes(subject,at,by) VALUES(?,?,?)",
                      (subject, now(), admin["callsign"]))
        else:
            c.execute("DELETE FROM person_mutes WHERE subject=?", (subject,))
        sync_all_recipe_versions(c)

        tx_id = target["tx_channel_id"]
        rooms = session_channels(c, target["sid"])
        ok = True
        for affected in subject_sessions(c, target):
            for m in session_channels(c, affected["sid"]):
                # Unmute grants authority only; never request track publication or PTT.
                allow = (not body.muted and m["id"] == affected["tx_channel_id"]
                         and bool(permissions_for(c, affected["user_id"], m)["transmit"]))
                ok = lk_set_can_publish(m["id"], affected["identity"], allow) and ok
        return {"ok": ok, "muted": body.muted, "subject": subject, "scope": "user",
                "txChannelId": tx_id, "channels": [m["id"] for m in rooms]}


@app.post("/api/admin/move")
def admin_move(body: MoveIn, request: Request):
    require_admin(request, body.sid)
    with tx() as c:
        admin = get_session(c, body.sid)
        target = c.execute("SELECT * FROM sessions WHERE identity=? OR sid=?",
                           (body.target, body.target)).fetchone()
        dest = c.execute("SELECT * FROM channels WHERE id=?", (body.to_channel,)).fetchone()
        if not target or not dest:
            raise HTTPException(404, "目标或频道不存在")
        require_listenable(c, target, dest["id"])
        # LiveKit 不能直接搬人：先从所有房间移除，客户端收到 disconnected 后重新选频道
        for ch in c.execute("SELECT id FROM channels").fetchall():
            lk_remove(ch["id"], target["identity"])
        # 移动 = 独占：清空旧成员关系，只保留目标频道并设为发射频道
        c.execute("DELETE FROM session_channels WHERE sid=?", (target["sid"],))
        add_member(c, target["sid"], dest["id"])
        set_tx(c, target["sid"], dest["id"] if can_transmit(c, target, dest) else None)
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
        set_channel_roles(c, cid, body.role_ids)
        return {"id": cid, "roleIds": channel_role_ids(c, cid)}


@app.post("/api/admin/channels/{cid}")
@app.patch("/api/admin/channels/{cid}")
def admin_patch_channel(cid: str, body: dict, request: Request):
    require_admin(request)
    allowed = {"name", "description", "tags", "access", "priority", "soft_limit",
               "max_transmitters", "bindings", "role_ids", "kind"}
    patch = {k: v for k, v in body.items() if k in allowed}
    with tx() as c:
        ch = c.execute("SELECT * FROM channels WHERE id=?", (cid,)).fetchone()
        if not ch:
            raise HTTPException(404, "频道不存在")
        kind = patch.get("kind", ch["kind"])
        if kind not in ("voice", "broadcast"):
            raise HTTPException(400, "kind 只能是 voice 或 broadcast")
        if kind != ch["kind"]:
            # Changing a live room's semantics would invalidate its issued media recipe.
            if c.execute("SELECT 1 FROM session_channels WHERE channel_id=?", (cid,)).fetchone():
                raise HTTPException(409, "请先让所有成员退出频道，再修改频道类型")
            if kind == "broadcast" and json.loads(ch["bindings"]) and "bindings" not in patch:
                raise HTTPException(400, "请先清空频道绑定，再改为广播频道")
        if kind == "broadcast" and patch.get("bindings"):
            raise HTTPException(400, "广播频道不允许绑定")
        sessions = c.execute("SELECT * FROM sessions").fetchall()
        before = {s["sid"]: media_rooms(c, s["sid"]) for s in sessions}
        if "role_ids" in patch:
            set_channel_roles(c, cid, patch["role_ids"])
        fields = {k: v for k, v in patch.items() if k != "role_ids"}
        if fields:
            sets = ", ".join(f"{k}=?" for k in fields) + ", updated_at=?"
            vals = [json.dumps(v) if isinstance(v, (list, dict)) else v for v in fields.values()]
            c.execute(f"UPDATE channels SET {sets} WHERE id=?", (*vals, now(), cid))
        if kind == "broadcast" and not channel_role_ids(c, cid):
            # 广播不允许“无角色=所有人”：改成广播却没配角色时挂到管理角色
            fallback = admin_role_id(c)
            if not fallback:
                raise HTTPException(400, "广播频道必须指定准入角色，且当前没有管理角色可用")
            c.execute("INSERT OR IGNORE INTO channel_roles VALUES(?,?)", (cid, fallback))
        prune_channel_members(c)
        sync_all_recipe_versions(c)
        removed = {}
        try:
            for session in sessions:
                done = removed.setdefault(session["sid"], [])
                remove_rooms(before[session["sid"]] - media_rooms(c, session["sid"]), session["identity"], done)
        except Exception as exc:
            c.rollback()
            snapshots = {session["sid"]: session_state(c, reload_session(c, session["sid"]))
                         for session in sessions}
            raise HTTPException(409, {"error": str(exc), "snapshots": snapshots,
                                      "reconnectRooms": removed, "mediaRestored": not any(removed.values())}) from exc
        return {"ok": True, "changed": len(patch), "roleIds": channel_role_ids(c, cid)}


@app.delete("/api/admin/channels/{cid}")
def admin_delete_channel(cid: str, request: Request):
    require_admin(request)
    with tx() as c:
        ch = c.execute("SELECT * FROM channels WHERE id=?", (cid,)).fetchone()
        if not ch:
            raise HTTPException(404, "频道不存在")
        for row in c.execute("SELECT id, bindings FROM channels WHERE bindings LIKE ?", (f"%{cid}%",)).fetchall():
            updated_bindings = [b for b in json.loads(row["bindings"] or "[]") if b != cid]
            c.execute("UPDATE channels SET bindings=? WHERE id=?",
                      (json.dumps(updated_bindings), row["id"]))
        c.execute("DELETE FROM channels WHERE id=?", (cid,))
        c.execute("DELETE FROM channel_roles WHERE channel_id=?", (cid,))
        c.execute("DELETE FROM session_channels WHERE channel_id=?", (cid,))
        c.execute("DELETE FROM session_mutes WHERE channel_id=?", (cid,))
        # 用户级禁言不随频道删除；person_mutes 没有 channel_id 维度
        c.execute("UPDATE sessions SET tx_channel_id=NULL, channel_id=NULL, tx_scopes='[]' "
                  "WHERE tx_channel_id=?", (cid,))
        sync_all_recipe_versions(c)
        # 删广播频道连带清曲库：playback 与 audio 行、以及不再被任何频道引用的音频文件。
        purged: list[str] = []
        if ch["kind"] == "broadcast":
            hashes = [r["hash"] for r in c.execute("SELECT hash FROM audio WHERE channel_id=?", (cid,))]
            c.execute("DELETE FROM playback WHERE channel_id=?", (cid,))
            c.execute("DELETE FROM audio WHERE channel_id=?", (cid,))
            for h in set(hashes):
                if not c.execute("SELECT 1 FROM audio WHERE hash=? LIMIT 1", (h,)).fetchone():
                    purged.append(h)
    for h in purged:
        try:
            os.remove(os.path.join(_audio_dir(), h))
        except OSError:
            pass
    lk_delete_room(cid)
    return {"ok": True, "purgedAudio": len(purged)}


class ChannelOrderIn(BaseModel):
    sid: str
    kind: str
    ids: list[str]


@app.post("/api/admin/channel-order")
def reorder_channels(body: ChannelOrderIn, request: Request):
    """按 kind 重排频道：ids 必须覆盖该类型全部频道，顺序即优先级（降序）。"""
    require_admin(request, body.sid)
    if body.kind not in ("voice", "broadcast"):
        raise HTTPException(400, "未知频道类型")
    with tx() as c:
        known = [r["id"] for r in c.execute("SELECT id FROM channels WHERE kind=?", (body.kind,))]
        if len(body.ids) != len(set(body.ids)) or set(body.ids) != set(known):
            raise HTTPException(400, "频道列表不完整或包含其它类型的频道")
        for index, cid in enumerate(body.ids):
            c.execute("UPDATE channels SET priority=? WHERE id=?", (1000 - index * 10, cid))
    return {"ok": True}


@app.post("/api/admin/grant")
@app.post("/api/admin/grants")
def admin_grant(request: Request):
    require_admin(request)
    raise HTTPException(410, "逐用户频道授权已停用，请使用 /api/roles 和频道 role_ids")


@app.post("/api/admin/users")
def admin_create_user(body: UserCreateIn, request: Request):
    require_admin(request)
    name = body.name.strip()
    if not name:
        raise HTTPException(400, "缺少用户名")
    with tx() as c:
        c.execute("BEGIN IMMEDIATE")
        if username_taken(c, name[:32]):
            raise HTTPException(409, "该用户名已被占用，换一个再试")
        uid = new_id()
        c.execute("INSERT INTO users(id,name,status,created_at) VALUES(?,?, 'active', ?)",
                  (uid, name[:32], now()))
        set_user_admin(c, uid, body.is_admin)
        if body.password:
            c.execute("INSERT INTO credentials(user_id,kind,secret,created_at,expires_at) VALUES(?, 'password', ?, ?, NULL)",
                      (uid, hash_password(body.password), now()))
        if body.token:
            c.execute("INSERT INTO credentials(user_id,kind,secret,created_at,expires_at) VALUES(?, 'token', ?, ?, NULL)",
                      (uid, hashlib.sha256(body.token.encode()).hexdigest(), now()))
        return {"id": uid}


@app.patch("/api/admin/users/{uid}")
def admin_update_user(uid: str, body: UserAdminIn, request: Request):
    require_admin(request)
    with tx() as c:
        c.execute("BEGIN IMMEDIATE")
        if not c.execute("SELECT 1 FROM users WHERE id=?", (uid,)).fetchone():
            raise HTTPException(404, "用户不存在")
        with role_access_change(c):
            set_user_admin(c, uid, body.is_admin)
        return {"ok": True, "id": uid}


@app.post("/api/admin/login")
def admin_login(body: dict, request: Request):
    if not body.get("username") and not body.get("token"):
        raise HTTPException(410, "旧管理员口令已停用，请使用正常账号登录")
    result = join(JoinIn(**dict(body, mode="token" if body.get("token") else "account")), request)
    if isinstance(result, JSONResponse):
        result = json.loads(result.body)
    if not result["user"] or not result["user"]["isAdmin"]:
        raise HTTPException(403, "需要服务器管理员")
    return {"admin": result["sid"]}


@app.get("/api/admin/state")
def admin_state(request: Request):
    require_admin(request)
    with read_db() as c:
        cutoff = now() - SESSION_TTL
        # 批量加载替代原先的 O(U + C + S) 逐行子查询，同时过滤过期在线会话。
        dev_map: dict[str, list[str]] = {}
        for r in c.execute("SELECT user_id, fp_hash FROM user_devices").fetchall():
            dev_map.setdefault(r["user_id"], []).append(r["fp_hash"])
        for r in c.execute("SELECT user_id, fp_hash FROM device_history").fetchall():
            lst = dev_map.setdefault(r["user_id"], [])
            if r["fp_hash"] not in lst:
                lst.append(r["fp_hash"])
        last_seen_map = {
            r["user_id"]: r["ls"]
            for r in c.execute("SELECT user_id, MAX(last_seen) AS ls FROM sessions WHERE user_id IS NOT NULL GROUP BY user_id").fetchall()
        }
        user_roles_map: dict[str, list[dict]] = {}
        for r in c.execute(
            "SELECT rm.user_id, r.id, r.name, r.is_admin FROM role_members rm "
            "JOIN roles r ON r.id = rm.role_id ORDER BY r.is_admin DESC, r.name, r.id"
        ).fetchall():
            user_roles_map.setdefault(r["user_id"], []).append(
                {"id": r["id"], "name": r["name"], "is_admin": bool(r["is_admin"])}
            )
        ch_role_map: dict[str, list[str]] = {}
        for r in c.execute("SELECT channel_id, role_id FROM channel_roles ORDER BY role_id").fetchall():
            ch_role_map.setdefault(r["channel_id"], []).append(r["role_id"])
        sc_map: dict[str, list[str]] = {}
        for r in c.execute("SELECT sid, channel_id FROM session_channels ORDER BY joined_at").fetchall():
            sc_map.setdefault(r["sid"], []).append(r["channel_id"])
        muted_subjects = {r["subject"] for r in c.execute("SELECT subject FROM person_mutes").fetchall()}

        users = []
        for r in c.execute("SELECT id,name,status,kind,avatar_hash FROM users").fetchall():
            d = dict(r)
            d["avatarHash"] = d.pop("avatar_hash", "") or ""
            d["devices"] = dev_map.get(r["id"], [])
            d["lastSeen"] = last_seen_map.get(r["id"])
            d["roles"] = user_roles_map.get(r["id"], [])
            users.append(d)
        chans = [dict(r, roleIds=ch_role_map.get(r["id"], []))
                 for r in c.execute("SELECT * FROM channels").fetchall()]
        online = []
        for r in c.execute("SELECT sid,user_id,callsign,identity,channel_id,tx_channel_id,"
                           "device_fp,created,last_seen FROM sessions WHERE last_seen > ?", (cutoff,)).fetchall():
            d = dict(r)
            d["channels"] = sc_map.get(r["sid"], [])
            d["muted"] = mute_subject(r) in muted_subjects
            online.append(d)
        bans = [dict(r) for r in c.execute("SELECT * FROM bans").fetchall()]
        mutes = [dict(r) for r in c.execute(
            "SELECT subject,at,by FROM person_mutes ORDER BY at DESC").fetchall()]
        roles = [dict(id=r["id"], name=r["name"], is_admin=r["is_admin"])
                 for r in c.execute("SELECT id,name,is_admin FROM roles ORDER BY name").fetchall()]
        feat = features_data(c)
    return {"users": users, "channels": chans, "online": online, "bans": bans, "mutes": mutes,
            "roles": roles, "features": feat}


# ---------------------------------------------------------------- 增强功能：头像系统 + 实时字幕（STT）
AVATAR_DIR = os.environ.get("VTR_AVATAR_DIR", "")
AVATAR_MAX_BYTES = 512 * 1024
_AVATAR_HASH_RE = re.compile(r"^[0-9a-f]{16,64}$")

_stt_lock = threading.Lock()
_stt_service: stt_mod.SttService | None = None
_ws_lock = threading.Lock()
_ws_clients: dict[str, WebSocket] = {}
_ws_loop: asyncio.AbstractEventLoop | None = None


def _avatar_dir() -> str:
    d = AVATAR_DIR or os.path.join(os.path.dirname(DB_PATH) or ".", "avatars")
    os.makedirs(d, exist_ok=True)
    return d


def _detect_image_media_type(data: bytes) -> str | None:
    if len(data) < 12:
        return None
    if data[:8] == b"\x89PNG\r\n\x1a\n":
        return "image/png"
    if data[:4] == b"RIFF" and data[8:12] == b"WEBP":
        return "image/webp"
    if data[:3] == b"\xff\xd8\xff":
        return "image/jpeg"
    return None


def get_stt_service() -> stt_mod.SttService:
    global _stt_service
    with _stt_lock:
        if _stt_service is None:
            _stt_service = stt_mod.SttService(on_subtitle=_on_stt_subtitle)
        return _stt_service


def set_stt_service_for_test(svc: stt_mod.SttService | None) -> None:
    """测试辅助：允许单元测试注入 Mock Backend 的 SttService。"""
    global _stt_service
    with _stt_lock:
        _stt_service = svc
        if _stt_service is not None:
            _stt_service.set_subtitle_callback(_on_stt_subtitle)


def _listeners_for_channel(channel_id: str) -> list[str]:
    try:
        with read_db() as c:
            sids = [r["sid"] for r in c.execute("SELECT sid FROM sessions WHERE last_seen > ?", (now() - SESSION_TTL,)).fetchall()]
            return [sid for sid in sids if channel_id in media_rooms(c, sid)]
    except Exception:
        return []


async def _ws_send_to_sids(sids: list[str], payload_text: str) -> None:
    targets: list[tuple[str, WebSocket]] = []
    with _ws_lock:
        for sid in sids:
            ws = _ws_clients.get(sid)
            if ws is not None:
                targets.append((sid, ws))
    dead: list[str] = []
    for sid, ws in targets:
        try:
            await ws.send_text(payload_text)
        except Exception:
            dead.append(sid)
    if dead:
        with _ws_lock:
            for sid in dead:
                _ws_clients.pop(sid, None)


def _broadcast_ws_payload(sids: list[str] | None, payload: dict) -> None:
    loop = _ws_loop
    if loop is None or loop.is_closed():
        return
    with _ws_lock:
        target_sids = list(_ws_clients.keys()) if sids is None else [s for s in sids if s in _ws_clients]
    if not target_sids:
        return
    text = json.dumps(payload, ensure_ascii=False, separators=(",", ":"))
    try:
        asyncio.run_coroutine_threadsafe(_ws_send_to_sids(target_sids, text), loop)
    except RuntimeError:
        pass


def _on_stt_subtitle(ev: stt_mod.SubtitleEvent) -> None:
    payload = ev.to_payload()
    sids = _listeners_for_channel(ev.channel_id)
    _broadcast_ws_payload(sids, payload)
    # 同步尝试通过 LiveKit DataChannel 转发（仅当配置了 LiveKit 密钥时，失败不阻塞 WS）。
    if API_KEY and API_SECRET:
        try:
            lk_call("SendData", {
                "room": ev.channel_id,
                "topic": "vtr.stt.subtitle",
                "kind": 1,
                "data": base64.b64encode(json.dumps(payload, ensure_ascii=False).encode("utf-8")).decode(),
            }, timeout=1.5)
        except Exception:
            pass


class AdminFeaturesIn(BaseModel):
    avatar_enabled: bool | None = None
    stt_enabled: bool | None = None
    stt_max_channel: int | None = None
    stt_max_global: int | None = None


@app.get("/api/admin/features")
def admin_get_features(request: Request):
    require_admin(request)
    with read_db() as c:
        feat = features_data(c)
    return {"ok": True, "features": feat, "sttStats": get_stt_service().snapshot_stats()}


@app.post("/api/admin/features")
def admin_set_features(body: AdminFeaturesIn, request: Request):
    require_admin(request)
    with tx() as c:
        if body.avatar_enabled is not None:
            c.execute("INSERT OR REPLACE INTO settings(k,v) VALUES('feature_avatar_enabled', ?)",
                      ("1" if body.avatar_enabled else "0",))
        if body.stt_enabled is not None:
            c.execute("INSERT OR REPLACE INTO settings(k,v) VALUES('feature_stt_enabled', ?)",
                      ("1" if body.stt_enabled else "0",))
        if body.stt_max_channel is not None:
            c.execute("INSERT OR REPLACE INTO settings(k,v) VALUES('feature_stt_max_channel', ?)",
                      (str(max(1, min(16, int(body.stt_max_channel)))),))
        if body.stt_max_global is not None:
            c.execute("INSERT OR REPLACE INTO settings(k,v) VALUES('feature_stt_max_global', ?)",
                      (str(max(1, min(32, int(body.stt_max_global)))),))
        feat = sync_stt_settings_from_db(c)
    _broadcast_ws_payload(None, {"type": "features", "features": feat})
    return {"ok": True, "features": feat, "sttStats": get_stt_service().snapshot_stats()}


@app.post("/api/avatar")
async def avatar_upload(request: Request, sid: str):
    """玩家上传自定义头像（客户端已缩放到 128×128 PNG/WebP），服务端按内容 Hash 去重存储。"""
    body = await request.body()
    if not body:
        raise HTTPException(400, "头像内容为空")
    if len(body) > AVATAR_MAX_BYTES:
        raise HTTPException(413, "头像文件超过 512 KB 上限")
    media_type = _detect_image_media_type(body)
    if media_type is None:
        raise HTTPException(400, "仅支持 PNG / WebP / JPEG 图像格式")
    with tx() as c:
        if not features_data(c)["avatarEnabled"]:
            raise HTTPException(403, "服务端已关闭头像功能")
        s = get_session(c, sid)
        uid = s["user_id"]
        if not uid:
            raise HTTPException(403, "当前会话没有用户身份，无法上传头像")
        h = hashlib.sha256(body).hexdigest()[:24]
        path = os.path.join(_avatar_dir(), h)
        if not os.path.exists(path):
            tmp = path + ".tmp"
            with open(tmp, "wb") as f:
                f.write(body)
            os.replace(tmp, path)
        c.execute("UPDATE users SET avatar_hash=? WHERE id=?", (h, uid))
        return {"ok": True, "userId": uid, "avatarHash": h, "size": len(body), "mediaType": media_type}


@app.delete("/api/avatar")
def avatar_delete(sid: str):
    with tx() as c:
        s = get_session(c, sid)
        uid = s["user_id"]
        if not uid:
            raise HTTPException(403, "当前会话没有用户身份")
        c.execute("UPDATE users SET avatar_hash='' WHERE id=?", (uid,))
        return {"ok": True, "userId": uid, "avatarHash": ""}


@app.get("/api/avatars/{avatar_hash}")
def avatar_download(avatar_hash: str, sid: str | None = None):
    if not _AVATAR_HASH_RE.match(avatar_hash):
        raise HTTPException(400, "无效头像标识")
    if sid:
        with read_db() as c:
            get_session(c, sid)
    path = os.path.join(_avatar_dir(), avatar_hash)
    if not os.path.isfile(path):
        raise HTTPException(404, "头像不存在")
    with open(path, "rb") as f:
        head = f.read(16)
    media_type = _detect_image_media_type(head) or "application/octet-stream"
    return FileResponse(
        path,
        media_type=media_type,
        headers={"Cache-Control": "public, max-age=31536000, immutable"},
    )


@app.websocket("/ws/stt")
async def stt_websocket(websocket: WebSocket, sid: str):
    """客户端双向实时字幕 WebSocket：
    - 上行：控制 JSON（speech_start / speech_end / ping）+ 16kHz mono PCM16 二进制音频帧
    - 下行：流式增量字幕 JSON + 服务端功能开关同步 JSON
    """
    global _ws_loop
    try:
        with read_db() as c:
            session = get_session(c, sid)
            feat = features_data(c)
            sender_id = session["identity"]
            sender_name = session["callsign"]
    except HTTPException:
        await websocket.close(code=4401)
        return

    await websocket.accept()
    _ws_loop = asyncio.get_running_loop()
    with _ws_lock:
        _ws_clients[sid] = websocket

    svc = get_stt_service()
    active_channel_id = ""
    active_channel_name = ""
    active_channel_kind = "voice"
    active_channel_color = "#68E09E"
    active_open_mic = False

    try:
        await websocket.send_text(json.dumps({"type": "features", "features": feat}, ensure_ascii=False))
        while True:
            msg = await websocket.receive()
            if msg.get("type") == "websocket.disconnect":
                break
            text_frame = msg.get("text")
            if text_frame is not None:
                try:
                    data = json.loads(text_frame)
                except ValueError:
                    continue
                mtype = data.get("type")
                if mtype == "ping":
                    await websocket.send_text('{"type":"pong"}')
                elif mtype == "speech_start":
                    cid = str(data.get("channel_id") or "")
                    open_mic = bool(data.get("open_mic", False))
                    if not cid:
                        continue
                    with read_db() as c:
                        try:
                            s = get_session(c, sid)
                        except HTTPException:
                            break
                        ch = c.execute("SELECT * FROM channels WHERE id=?", (cid,)).fetchone()
                        if not ch or not can_transmit(c, s, ch) or is_muted(c, s):
                            continue
                        sender_id = s["identity"]
                        sender_name = s["callsign"]
                        active_channel_id = ch["id"]
                        active_channel_name = ch["name"]
                        active_channel_kind = ch["kind"]
                        active_channel_color = stt_mod.resolve_channel_color(ch["id"], ch["kind"])
                        active_open_mic = open_mic
                    if not open_mic:
                        await asyncio.to_thread(
                            svc.begin_speech,
                            sid,
                            active_channel_id,
                            active_channel_name,
                            active_channel_kind,
                            sender_id,
                            sender_name,
                            open_mic=False,
                            channel_color=active_channel_color,
                        )
                elif mtype == "speech_end":
                    cid = str(data.get("channel_id") or active_channel_id or "")
                    if cid:
                        await asyncio.to_thread(svc.end_speech, sid, cid)
                    if not cid or cid == active_channel_id:
                        active_channel_id = ""
                        active_open_mic = False
            elif msg.get("bytes"):
                pcm = msg["bytes"]
                if active_channel_id and svc.active:
                    await asyncio.to_thread(
                        svc.feed_audio,
                        sid,
                        active_channel_id,
                        pcm,
                        channel_name=active_channel_name,
                        channel_kind=active_channel_kind,
                        sender_id=sender_id,
                        sender_name=sender_name,
                        open_mic=active_open_mic,
                        channel_color=active_channel_color,
                    )
    except WebSocketDisconnect:
        pass
    except Exception as exc:
        logging.debug("WS /ws/stt closed for %s: %s", sid, exc)
    finally:
        with _ws_lock:
            if _ws_clients.get(sid) is websocket:
                _ws_clients.pop(sid, None)
        try:
            await asyncio.to_thread(svc.end_speech, sid, None)
        except Exception:
            pass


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
<div id="login"><input id="username" placeholder="账号"><input id="pw" type="password" placeholder="密码"><button onclick="login()">登录</button></div>
<div id="panel" style="display:none">
  <h2>增强功能开关</h2>
  <div class="row">
    <label><input type="checkbox" id="f_avatar"> 头像系统</label>
    <label><input type="checkbox" id="f_stt"> 实时语音字幕（STT）</label>
    <label>单频道上限 <input id="f_stt_ch" type="number" min="1" max="16" value="4" style="width:64px"></label>
    <label>全服上限 <input id="f_stt_gl" type="number" min="1" max="32" value="8" style="width:64px"></label>
    <button onclick="saveFeatures()">保存功能配置</button>
    <span id="f_stt_status" class="muted"></span>
  </div>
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
  <h2>用户</h2>
  <div class="row muted">按呼号或指纹前缀搜索，用来找回换了机器的临时用户。</div>
  <div class="row"><input id="uq" placeholder="呼号 / 指纹前缀" oninput="renderUsers()" style="width:280px"></div>
  <div id="users"></div>
  <h2>在线</h2><div id="online"></div>
</div>
<script>
localStorage.removeItem('vtr_admin');
const H=()=>({'content-type':'application/json'});
async function login(){const r=await fetch('/api/session/join',{method:'POST',headers:H(),body:JSON.stringify({mode:'account',username:username.value,password:pw.value})});
 if(!r.ok){alert(await r.text());return} const u=await r.json(); pw.value=''; if(!u.user?.isAdmin){alert('需要服务器管理员');return} load()}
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
async function saveFeatures(){
 const body={avatar_enabled:f_avatar.checked,stt_enabled:f_stt.checked,
   stt_max_channel:parseInt(f_stt_ch.value||'4'),stt_max_global:parseInt(f_stt_gl.value||'8')};
 const r=await fetch('/api/admin/features',{method:'POST',headers:H(),body:JSON.stringify(body)});
 if(!r.ok){alert(await r.text());return} load()}
const esc=v=>String(v??'').replace(/[&<>"']/g,m=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[m]));
let snapUsers=[], snapRoles=[];
function renderUsers(){
 const q=(document.getElementById('uq').value||'').trim().toLowerCase();
 const roleName=Object.fromEntries(snapRoles.map(r=>[r.id,r.name]));
 let h='<table><tr><th>呼号</th><th>类型</th><th>角色</th><th>设备指纹</th><th>最后心跳</th></tr>';
 for(const x of snapUsers){
  const fps=x.devices||[];
  if(q && !String(x.name||'').toLowerCase().includes(q) && !fps.some(f=>f.startsWith(q))) continue;
  const roles=(x.roles||[]).map(r=>typeof r==='string'?(roleName[r]||r):(r&&r.name)||'').filter(Boolean).join(' / ')||'—';
  const fp=fps.length?fps.map(f=>`<span title="${esc(f)}" style="font-family:ui-monospace,monospace">${esc(f.slice(0,12))}…</span>`).join('<br>'):'—';
  const seen=x.lastSeen?new Date(x.lastSeen*1000).toLocaleString():'—';
  h+=`<tr><td>${esc(x.name)}</td><td>${x.kind==='temp'?'临时':'正式'}</td><td>${esc(roles)}</td><td>${fp}</td><td>${esc(seen)}</td></tr>`;
 }
 document.getElementById('users').innerHTML=h+'</table>';
}
async function load(){const r=await fetch('/api/admin/state',{headers:H()});
 if(!r.ok){document.getElementById('login').style.display='block';return}
 document.getElementById('login').style.display='none';document.getElementById('panel').style.display='block';
 const s=await r.json(); const bcs=s.channels.filter(c=>c.kind==='broadcast');
 if(s.features){
   f_avatar.checked=!!s.features.avatarEnabled;
   f_stt.checked=!!s.features.sttEnabled;
   f_stt_ch.value=s.features.sttMaxChannel??4;
   f_stt_gl.value=s.features.sttMaxGlobal??8;
   f_stt_status.textContent=s.features.sttReady?(s.features.sttActive?'[STT 运行中]':'[STT 已关闭]'):'[STT 未就绪: '+(s.features.sttStatus||'缺模型')+']';
 }
 let h='<table><tr><th>名称</th><th>类型</th><th>访问</th><th>绑定</th><th></th></tr>';
 for(const c of s.channels){
   const bound=JSON.parse(c.bindings||'[]');
   let bindHtml='—';
   if(c.kind==='voice'){ bindHtml=bcs.map(b=>`<label style="margin-right:8px"><input type="checkbox" class="bind-${esc(c.id)}" value="${esc(b.id)}" ${bound.includes(b.id)?'checked':''}>${esc(b.name)}</label>`).join('')+` <button data-bind="${esc(c.id)}">保存绑定</button>` }
   h+=`<tr><td>${esc(c.name)}</td><td>${esc(c.kind)}</td><td>${esc(c.access)}</td><td>${bindHtml}</td>
       <td><button class="danger" data-del-id="${esc(c.id)}" data-del-name="${esc(c.name)}">删除</button></td></tr>`}
 h+='</table>'; const chEl=document.getElementById('channels'); chEl.innerHTML=h;
 chEl.querySelectorAll('[data-bind]').forEach(el=>el.addEventListener('click',()=>bind(el.dataset.bind)));
 chEl.querySelectorAll('[data-del-id]').forEach(el=>el.addEventListener('click',()=>delChannel(el.dataset.delId,el.dataset.delName)));
 snapUsers=s.users; snapRoles=s.roles||[]; renderUsers();
 let o='<table><tr><th>呼号</th><th>身份</th><th>发射频道</th><th>收听</th></tr>';
 const cname=Object.fromEntries(s.channels.map(c=>[c.id,c.name]));
 for(const x of s.online){
   const extra=(x.channels||[]).filter(id=>id!==x.tx_channel_id).map(id=>cname[id]||id).join(', ')||'-';
   o+=`<tr><td>${esc(x.callsign)}</td><td>${esc(x.identity)}</td><td>${esc(cname[x.tx_channel_id]||'-')}</td><td>${esc(extra)}</td></tr>`}
 document.getElementById('online').innerHTML=o+'</table>'}
load();
</script></body></html>"""


def reap_temp_users(c: sqlite3.Connection) -> int:
    """临时用户 30 天没有心跳就注销：连同 token、设备绑定、角色关系一起清掉。"""
    cutoff = now() - TEMP_USER_IDLE
    removed = 0
    for u in c.execute("SELECT id FROM users WHERE kind='temp'").fetchall():
        last = c.execute("SELECT MAX(last_seen) FROM sessions WHERE user_id=?", (u["id"],)).fetchone()[0]
        dev = c.execute("SELECT MAX(last_seen) FROM user_devices WHERE user_id=?", (u["id"],)).fetchone()[0]
        seen = max([x for x in (last, dev) if x is not None], default=None)
        if seen is not None and seen > cutoff:
            continue
        c.execute("DELETE FROM credentials WHERE user_id=?", (u["id"],))
        c.execute("DELETE FROM user_devices WHERE user_id=?", (u["id"],))
        c.execute("DELETE FROM device_history WHERE user_id=?", (u["id"],))
        c.execute("DELETE FROM role_members WHERE user_id=?", (u["id"],))
        c.execute("DELETE FROM sessions WHERE user_id=?", (u["id"],))
        c.execute("DELETE FROM users WHERE id=?", (u["id"],))
        removed += 1
    return removed


def reap_once() -> int:
    """清掉过期会话与临时残留，在 DB 事务提交后再执行外部 LiveKit 清理，避免阻塞写锁。"""
    t = now()
    cutoff = t - SESSION_TTL
    removed = 0
    touched: set[tuple[str, str]] = set()
    with tx() as c:
        alive = {r["identity"] for r in c.execute("SELECT identity FROM sessions WHERE last_seen > ?", (cutoff,))}
        stale = c.execute("SELECT sid,identity FROM sessions WHERE last_seen <= ?", (cutoff,)).fetchall()
        for s in stale:
            for cid in media_rooms(c, s["sid"]):
                touched.add((cid, s["identity"]))
            c.execute("DELETE FROM session_channels WHERE sid=?", (s["sid"],))
            c.execute("DELETE FROM recipe_versions WHERE sid=?", (s["sid"],))
            c.execute("DELETE FROM sessions WHERE sid=?", (s["sid"],))
            removed += 1
        c.execute("DELETE FROM bans WHERE until <= ?", (t,))
        c.execute("DELETE FROM admin_sessions WHERE expires <= ?", (t,))
        channel_ids = [ch["id"] for ch in c.execute("SELECT id FROM channels").fetchall()]
        removed += reap_temp_users(c)

    # 外部 LiveKit 幽灵巡检与踢除全部在 SQLite 事务外执行。
    for cid in channel_ids:
        try:
            for p in lk_list(cid):
                ident = p.get("identity")
                if ident and ident not in alive:
                    touched.add((cid, ident))
        except Exception:
            pass
    for cid, ident in touched:
        try:
            lk_remove(cid, ident)
        except Exception:
            pass
    return removed


async def reaper_loop() -> None:
    while True:
        try:
            removed = await asyncio.to_thread(reap_once)
            if removed:
                print(f"reaper: closed {removed} stale sessions")
        except Exception as exc:
            print("reaper failed:", exc)
        await asyncio.sleep(30)


async def stt_maintenance_loop() -> None:
    while True:
        try:
            await asyncio.to_thread(get_stt_service().tick_maintenance)
        except Exception as exc:
            logging.debug("stt maintenance failed: %s", exc)
        await asyncio.sleep(0.25)


@app.on_event("startup")
async def _start_reaper() -> None:
    global _ws_loop
    _ws_loop = asyncio.get_running_loop()
    # 默认开启后台清理，测试环境可设 VTR_REAPER=0 关闭。
    if os.environ.get("VTR_REAPER", "1") != "0":
        asyncio.create_task(reaper_loop())
        asyncio.create_task(stt_maintenance_loop())


@app.on_event("startup")
def _startup():
    init_db()
    with read_db() as c:
        sync_stt_settings_from_db(c)

def _serve():
    import uvicorn
    uvicorn.run(app, host="0.0.0.0", port=int(os.environ.get("VTR_PORT", "49060")))


def main():
    import argparse
    import getpass
    parser = argparse.ArgumentParser()
    sub = parser.add_subparsers(dest="command", required=True)
    init = sub.add_parser("init-admin")
    init.add_argument("username")
    init.add_argument("--token", action="store_true")
    init.add_argument("--role-name", default="管理员")
    init.add_argument("--password-env")
    ensure = sub.add_parser("ensure-admin")
    ensure.add_argument("username")
    ensure.add_argument("--role-name")
    args = parser.parse_args()
    init_db(bootstrap_roles=False)
    if args.command == "ensure-admin":
        with tx() as c:
            c.execute("BEGIN IMMEDIATE")
            user = c.execute("SELECT * FROM users WHERE name=?", (args.username,)).fetchone()
            if not user:
                parser.exit(1, "No such user: " + args.username + "\n")
            role = c.execute("SELECT * FROM roles WHERE is_admin=1 ORDER BY created_at LIMIT 1").fetchone()
            if role is None:
                name = (args.role_name or "管理员").strip() or "管理员"
                rid = new_id()
                c.execute("INSERT INTO roles(id,name,is_admin,created_at) VALUES(?,?,1,?)", (rid, name, now()))
            else:
                rid = role["id"]
                if args.role_name:
                    c.execute("UPDATE roles SET name=? WHERE id=?", (args.role_name.strip(), rid))
            c.execute("INSERT OR IGNORE INTO role_members VALUES(?,?)", (rid, user["id"]))
            c.execute("INSERT OR REPLACE INTO settings VALUES('root_user_id',?)", (user["id"],))
            print("Fixed administrator: " + args.username + " -> role " + rid)
        return
    with tx() as c:
        c.execute("BEGIN IMMEDIATE")
        if c.execute("SELECT 1 FROM roles").fetchone():
            parser.exit(1, "A role already exists; administrator initialization is unavailable.\n")
        role_name = args.role_name.strip()
        if not role_name:
            parser.exit(1, "A non-empty role name is required.\n")
        user = c.execute("SELECT * FROM users WHERE name=?", (args.username,)).fetchone()
        uid = user["id"] if user else new_id()
        password = ""
        if not user:
            if not args.token:
                password = os.environ.get(args.password_env, "") if args.password_env else getpass.getpass("Password: ")
                if not password:
                    parser.exit(1, "A non-empty password is required.\n")
            c.execute("INSERT INTO users(id,name,created_at) VALUES(?,?,?)", (uid, args.username, now()))
            if not args.token:
                c.execute("INSERT INTO credentials(user_id,kind,secret,created_at,expires_at) "
                          "VALUES(?,?,?,?,NULL)", (uid, "password", hash_password(password), now()))
        if args.token:
            token = secrets.token_urlsafe(32)
            c.execute("INSERT OR REPLACE INTO credentials(user_id,kind,secret,created_at,expires_at) "
                      "VALUES(?,?,?,?,NULL)", (uid, "token", hash_token(token), now()))
            print("Token: " + token)
        rid = new_id()
        c.execute("INSERT INTO roles(id,name,is_admin,created_at) VALUES(?,?,1,?)", (rid, role_name, now()))
        set_user_admin(c, uid, True)
        c.execute("INSERT OR REPLACE INTO settings VALUES('root_user_id',?)", (uid,))
        c.execute("INSERT OR REPLACE INTO settings VALUES('admin_initialized','1')")
    print("Administrator initialized; sign in with the normal account.")


if __name__ == "__main__":
    main()
