#!/usr/bin/env python3
"""删除广播频道：曲库行与无人引用的音频文件必须一并清掉。"""
import io
import json
import os
import struct
import time
import unittest
import urllib.error
import urllib.request

BASE = os.environ.get("VTR_BASE", "http://127.0.0.1:49061")
ADMIN_PW = os.environ.get("VTR_ADMIN_PASSWORD", "test-admin-99")
RUN = str(int(time.time()))[-6:]


def call(path, body=None, method=None, headers=None, raw=None):
    data = raw if raw is not None else (json.dumps(body).encode() if body is not None else None)
    req = urllib.request.Request(BASE + path, data=data, method=method or ("POST" if data else "GET"),
                                 headers={"Content-Type": "application/json"})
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
        return e.code, e.read()[:300]


def wav(seconds=0.3, rate=8000, seed=0):
    n = int(seconds * rate)
    buf = io.BytesIO()
    buf.write(b"RIFF"); buf.write(struct.pack("<I", 36 + n * 2)); buf.write(b"WAVEfmt ")
    buf.write(struct.pack("<IHHIIHH", 16, 1, 1, rate, rate * 2, 2, 16)); buf.write(b"data")
    buf.write(struct.pack("<I", n * 2))
    for i in range(n):
        buf.write(struct.pack("<h", int(3000 * ((i % 40) / 40.0 - 0.5)) + (seed % 7) * (i % 3)))
    return buf.getvalue()


class BroadcastCleanup(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        st, adm = call("/api/session/join", {"mode": "account", "username": os.environ.get("VTR_ADMIN_USER", "test-admin"),
                                             "password": ADMIN_PW, "callsign": "清理测试"})
        assert st == 200, (st, adm)
        cls.sid = adm["sid"]
        cls.h = {"x-vtr-admin": cls.sid}

    def test_delete_broadcast_purges_library(self):
        name = "清理广播-" + RUN
        st, ch = call("/api/admin/channels", {"name": name, "kind": "broadcast", "soft_limit": 10}, headers=self.h)
        self.assertEqual(st, 200, ch)
        cid = ch["id"]
        body = wav(seed=int(RUN))
        req = urllib.request.Request(BASE + f"/api/channels/{cid}/audio?sid={self.sid}&name=clip-{RUN}.wav",
                                     data=body, method="POST")
        req.add_header("Content-Type", "application/octet-stream")
        with urllib.request.urlopen(req, timeout=15) as r:
            self.assertEqual(r.status, 200)
        st, listing = call(f"/api/channels/{cid}/audio?sid={self.sid}")
        self.assertEqual(st, 200, listing)
        self.assertEqual(len(listing["assets"]), 1)
        st, done = call(f"/api/admin/channels/{cid}", method="DELETE", headers=self.h)
        self.assertEqual(st, 200, done)
        self.assertGreaterEqual(done.get("purgedAudio", 0), 1)
        st, _ = call(f"/api/channels/{cid}/audio?sid={self.sid}")
        self.assertEqual(st, 404)


if __name__ == "__main__":
    unittest.main(verbosity=2)
