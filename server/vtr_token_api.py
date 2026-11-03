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
