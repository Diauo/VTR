#!/usr/bin/env python3
"""频道排序：管理员按 kind 提交完整顺序，服务端按 priority 落库并影响列表顺序。"""
import os
import sys
import time
import unittest

sys.path.insert(0, os.path.dirname(__file__))
import test_broadcast_cleanup as T

RUN = str(int(time.time()))[-6:]


class ChannelOrder(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        st, adm = T.call("/api/session/join", {"mode": "account", "username": os.environ.get("VTR_ADMIN_USER", "test-admin"),
                                               "password": os.environ.get("VTR_ADMIN_PASSWORD", "test-admin-99"), "callsign": "排序测试"})
        assert st == 200, (st, adm)
        cls.sid = adm["sid"]
        cls.h = {"x-vtr-admin": cls.sid}
        cls.made = []
        for index, tag in enumerate(("甲", "乙", "丙")):
            st, ch = T.call("/api/admin/channels",
                            {"name": f"order-{tag}-{RUN}", "kind": "voice", "soft_limit": 10, "priority": 90 - index * 10},
                            headers=cls.h)
            assert st == 200, ch
            cls.made.append(ch["id"])

    @classmethod
    def tearDownClass(cls):
        for cid in cls.made:
            T.call(f"/api/admin/channels/{cid}", method="DELETE", headers=cls.h)
        T.call("/api/session/leave", {"sid": cls.sid})

    def order(self):
        st, data = T.call(f"/api/channels?sid={self.sid}")
        self.assertEqual(st, 200, data)
        return [c["id"] for c in data["channels"] if c["kind"] == "voice"]

    def test_reorder_voice(self):
        original = self.order()
        self.assertTrue(all(cid in original for cid in self.made), "test channels missing from the channel list")
        reversed_ids = list(reversed(original))
        st, body = T.call("/api/admin/channel-order", {"sid": self.sid, "kind": "voice", "ids": reversed_ids}, headers=self.h)
        self.assertEqual(st, 200, body)
        self.assertEqual(self.order(), reversed_ids)
        # 再换一个顺序：把最后一个挪到最前
        rotated = [reversed_ids[-1]] + reversed_ids[:-1]
        st, body = T.call("/api/admin/channel-order", {"sid": self.sid, "kind": "voice", "ids": rotated}, headers=self.h)
        self.assertEqual(st, 200, body)
        self.assertEqual(self.order(), rotated)

    def test_rejects_incomplete_list(self):
        st, body = T.call("/api/admin/channel-order", {"sid": self.sid, "kind": "voice", "ids": self.order()[:1]}, headers=self.h)
        self.assertEqual(st, 400, body)

    def test_rejects_other_kind(self):
        st, body = T.call("/api/admin/channel-order", {"sid": self.sid, "kind": "broadcast", "ids": self.made}, headers=self.h)
        self.assertEqual(st, 400, body)


if __name__ == "__main__":
    unittest.main(verbosity=2)
