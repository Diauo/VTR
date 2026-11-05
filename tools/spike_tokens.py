#!/usr/bin/env python3
"""生成多 Room 尖峰验证用的 token 集合。

用法: python3 spike_tokens.py <N> <pub|sub> <out.json>
"""
import json
import sys
import os

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from gen_token import make_token  # noqa: E402


def main() -> int:
    n = int(sys.argv[1])
    role = sys.argv[2]
    out = sys.argv[3]
    key = os.environ["VTR_API_KEY"]
    secret = os.environ["VTR_API_SECRET"]
    toks = []
    for i in range(n):
        room = f"spike-{i + 1}"
        ident = f"{role}-r{i}"
        toks.append(make_token(key, secret, ident, room, 3600,
                               can_publish=(role == "pub"), can_subscribe=True))
    with open(out, "w", encoding="utf-8") as f:
        json.dump(toks, f)
    print(f"wrote {n} tokens -> {out}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
