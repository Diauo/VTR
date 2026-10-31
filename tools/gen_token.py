#!/usr/bin/env python3
"""签发 LiveKit 测试 Token（PoC 用）。

用法:
  LIVEKIT_API_KEY=... LIVEKIT_API_SECRET=... python3 gen_token.py --room vtr-poc --identity alice
  python3 gen_token.py --key devkey --secret <secret> --room vtr-poc --identity bob --ttl 7200

服务端 key/secret 在 /srv/voicelobby/.env（容器环境变量同名），
也可用: docker inspect voicelobby-backend-1 --format '{{json .Config.Env}}'
"""
from __future__ import annotations

import argparse
import base64
import hashlib
import hmac
import json
import os
import time


def b64(data: bytes) -> str:
    return base64.urlsafe_b64encode(data).rstrip(b"=").decode()


def make_token(key: str, secret: str, identity: str, room: str, ttl: int,
               can_publish: bool = True, can_subscribe: bool = True) -> str:
    now = int(time.time())
    header = {"alg": "HS256", "typ": "JWT"}
    grants = {
        "roomJoin": True,
        "room": room,
        "canPublish": can_publish,
        "canSubscribe": can_subscribe,
    }
    payload = {
        "iss": key,
        "sub": identity,
        "name": identity,
        "iat": now,
        "nbf": now - 10,
        "exp": now + ttl,
        "video": grants,
    }
    signing = (b64(json.dumps(header, separators=(",", ":")).encode()) + "."
               + b64(json.dumps(payload, separators=(",", ":")).encode()))
    sig = b64(hmac.new(secret.encode(), signing.encode(), hashlib.sha256).digest())
    return signing + "." + sig


def main() -> int:
    p = argparse.ArgumentParser()
    p.add_argument("--key", default=os.environ.get("LIVEKIT_API_KEY", ""))
    p.add_argument("--secret", default=os.environ.get("LIVEKIT_API_SECRET", ""))
    p.add_argument("--room", default="vtr-poc")
    p.add_argument("--identity", default="pilot-1")
    p.add_argument("--ttl", type=int, default=3600, help="有效期（秒）")
    p.add_argument("--no-publish", action="store_true")
    args = p.parse_args()

    if not args.key or not args.secret:
        p.error("缺少 --key/--secret（或设置 LIVEKIT_API_KEY / LIVEKIT_API_SECRET）")

    print(make_token(args.key, args.secret, args.identity, args.room, args.ttl,
                     can_publish=not args.no_publish))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
