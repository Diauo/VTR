#!/usr/bin/env python3
"""VTR 自动鉴权服务。

客户端只带「服务器地址 + 房间 + 呼号 + 房间口令」，向这里换一张短期 LiveKit Token。
不建账号、不存用户、不记 token —— 只做一次 HMAC 签名。

    POST /api/token   {"room":"vtr-poc","identity":"wolf-1","key":"<房间口令>"}
    GET  /healthz

配置走环境变量（见 /etc/vtr-token.env）：
    VTR_API_KEY / VTR_API_SECRET   LiveKit 的 key/secret
    VTR_ROOMS                      房间口令表：room=key,room2=key2
    VTR_TTL                        token 有效期（秒）
    VTR_BIND / VTR_PORT            监听地址
    VTR_WS_URL                     下发给客户端的信令地址
"""
from __future__ import annotations

import base64
import hashlib
import hmac
import json
import os
import re
import threading
import time
import urllib.request
from collections import defaultdict, deque
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

API_KEY = os.environ.get("VTR_API_KEY", "")
API_SECRET = os.environ.get("VTR_API_SECRET", "")
TTL = int(os.environ.get("VTR_TTL", "43200"))
BIND = os.environ.get("VTR_BIND", "127.0.0.1")
PORT = int(os.environ.get("VTR_PORT", "49033"))
WS_URL = os.environ.get("VTR_WS_URL", "ws://211.136.195.100:49031/livekit")

ROOMS: dict[str, str] = {}
for item in os.environ.get("VTR_ROOMS", "").split(","):
    item = item.strip()
    if not item or "=" not in item:
        continue
    room, key = item.split("=", 1)
    if room and key:
        ROOMS[room.strip()] = key.strip()

IDENTITY_RE = re.compile(r"^[A-Za-z0-9_.\-]{1,32}$")

_rate_lock = threading.Lock()
_rate: dict[str, deque] = defaultdict(deque)
RATE_LIMIT = 30          # 每 IP 每分钟
RATE_WINDOW = 60.0


def b64(data: bytes) -> str:
    return base64.urlsafe_b64encode(data).rstrip(b"=").decode()


def make_token(identity: str, room: str, ttl: int) -> str:
    now = int(time.time())
    header = {"alg": "HS256", "typ": "JWT"}
    payload = {
        "iss": API_KEY,
        "sub": identity,
        "name": identity,
        "iat": now,
        "nbf": now - 10,
        "exp": now + ttl,
        "jti": f"{identity}-{now}",
        "video": {"roomJoin": True, "room": room, "canPublish": True, "canSubscribe": True},
    }
    signing = (b64(json.dumps(header, separators=(",", ":")).encode()) + "."
               + b64(json.dumps(payload, separators=(",", ":")).encode()))
    sig = b64(hmac.new(API_SECRET.encode(), signing.encode(), hashlib.sha256).digest())
    return signing + "." + sig


def admin_token(room: str) -> str:
    """roomAdmin 权限的短期 JWT，只用来查房间成员。"""
    now = int(time.time())
    header = {"alg": "HS256", "typ": "JWT"}
    payload = {
        "iss": API_KEY,
        "sub": "vtr-token",
        "iat": now,
        "nbf": now - 10,
        "exp": now + 60,
        "video": {"roomAdmin": True, "room": room},
    }
    signing = (b64(json.dumps(header, separators=(",", ":")).encode()) + "."
               + b64(json.dumps(payload, separators=(",", ":")).encode()))
    sig = b64(hmac.new(API_SECRET.encode(), signing.encode(), hashlib.sha256).digest())
    return signing + "." + sig


def list_participants(room: str) -> list[dict]:
    """经 nginx 的 /livekit/ 反代调 LiveKit RoomService。"""
    req = urllib.request.Request(
        "http://127.0.0.1:49031/livekit/twirp/livekit.RoomService/ListParticipants",
        data=json.dumps({"room": room}).encode(),
        headers={"Content-Type": "application/json",
                 "Authorization": "Bearer " + admin_token(room)},
    )
    with urllib.request.urlopen(req, timeout=5) as resp:
        data = json.loads(resp.read().decode())
    out = []
    for p in data.get("participants", []):
        out.append({
            "identity": p.get("identity", ""),
            "name": p.get("name", ""),
            "joined_at": int(p.get("joinedAt", 0)),
        })
    return out


def rate_ok(ip: str) -> bool:
    now = time.time()
    with _rate_lock:
        q = _rate[ip]
        while q and now - q[0] > RATE_WINDOW:
            q.popleft()
        if len(q) >= RATE_LIMIT:
            return False
        q.append(now)
        if len(_rate) > 4096:          # 防止字典无限增长
            for k in list(_rate)[:1024]:
                if not _rate[k]:
                    del _rate[k]
        return True


class Handler(BaseHTTPRequestHandler):
    server_version = "vtr-token/1.0"

    def _json(self, code: int, obj: dict) -> None:
        body = json.dumps(obj, ensure_ascii=False).encode()
        self.send_response(code)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def do_GET(self) -> None:
        if self.path.startswith("/healthz"):
            self._json(200, {"ok": True, "rooms": len(ROOMS), "ttl": TTL})
        else:
            self._json(404, {"error": "not found"})

    def do_POST(self) -> None:
        if self.path.startswith("/api/room"):
            self._handle_room()
            return

        if not self.path.startswith("/api/token"):
            self._json(404, {"error": "not found"})
            return

        ip = self.client_address[0]
        if not rate_ok(ip):
            self._json(429, {"error": "请求太频繁，稍后再试"})
            return

        try:
            length = int(self.headers.get("Content-Length", "0"))
            if length <= 0 or length > 4096:
                raise ValueError("bad length")
            data = json.loads(self.rfile.read(length).decode("utf-8"))
        except Exception:
            self._json(400, {"error": "请求格式错误"})
            return

        room = str(data.get("room", "")).strip()
        identity = str(data.get("identity", "")).strip()
        key = str(data.get("key", ""))

        if not api_ready():
            self._json(500, {"error": "服务端未配置 key/secret"})
            return
        if room not in ROOMS:
            self._json(403, {"error": f"房间不存在：{room}"})
            return
        if not hmac.compare_digest(key, ROOMS[room]):
            self._json(403, {"error": "房间口令错误"})
            return
        if not IDENTITY_RE.match(identity):
            self._json(400, {"error": "呼号只能是字母数字或 _ . -（1-32 字符）"})
            return

        token = make_token(identity, room, TTL)
        print(f"[token] room={room} identity={identity} ip={ip}", flush=True)
        self._json(200, {
            "token": token,
            "room": room,
            "url": WS_URL,
            "expires_at": int(time.time()) + TTL,
        })

    def _handle_room(self) -> None:
        """房间成员查询：客户端在连接前用来发现自己撞号。"""
        ip = self.client_address[0]
        if not rate_ok(ip):
            self._json(429, {"error": "请求太频繁，稍后再试"})
            return
        try:
            length = int(self.headers.get("Content-Length", "0"))
            data = json.loads(self.rfile.read(length).decode("utf-8")) if length else {}
        except Exception:
            self._json(400, {"error": "请求格式错误"})
            return

        room = str(data.get("room", "")).strip()
        key = str(data.get("key", ""))
        if room not in ROOMS or not hmac.compare_digest(key, ROOMS[room]):
            self._json(403, {"error": "房间口令错误"})
            return
        try:
            self._json(200, {"room": room, "participants": list_participants(room)})
        except Exception as ex:
            self._json(502, {"error": "查询房间失败：" + str(ex)})

    def log_message(self, format: str, *args: object) -> None:  # noqa: A002
        return  # 静默默认访问日志，避免把口令写进 journal


def api_ready() -> bool:
    return bool(API_KEY and API_SECRET and ROOMS)


def main() -> None:
    if not api_ready():
        raise SystemExit("缺少 VTR_API_KEY / VTR_API_SECRET / VTR_ROOMS")
    srv = ThreadingHTTPServer((BIND, PORT), Handler)
    print(f"vtr-token listening on {BIND}:{PORT}, rooms={list(ROOMS)}, ttl={TTL}s", flush=True)
    srv.serve_forever()


if __name__ == "__main__":
    main()
