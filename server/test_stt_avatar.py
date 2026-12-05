#!/usr/bin/env python3
"""Unit & ASGI integration tests for:
- STT concurrency limits (4 per channel, 8 global)
- Broadcast priority preemption over ordinary voice channels
- Ordinary voice FCFS skip without queueing when full
- Open-mic silence timeout release (1.0-1.5s) and re-acquisition
- Incremental streaming push (250-400ms) + external hotword replacement
- Graceful degradation when Sherpa-ONNX / model files are missing
- Admin two-level feature toggles & Avatar upload/download/presence API
"""
from __future__ import annotations

import json
import os
from pathlib import Path
import struct
import tempfile
import unittest

import stt_service as stt
import test_roles
import vtr_control as api


def _pcm_tone(amplitude: int, samples: int = 320) -> bytes:
    """Generate 16kHz mono PCM16 chunk with constant amplitude."""
    return struct.pack(f"<{samples}h", *([amplitude] * samples))


class FakeClock:
    def __init__(self, start: float = 100.0) -> None:
        self.now = start

    def __call__(self) -> float:
        return self.now

    def advance(self, seconds: float) -> float:
        self.now += seconds
        return self.now


class FakeStream:
    def __init__(self, script: list[str] | None = None) -> None:
        self._script = list(script or ["收到，前往目标点"])
        self._idx = 0
        self.chunks_received = 0
        self.closed = False

    def accept_pcm16(self, pcm_bytes: bytes, sample_rate: int = 16000) -> None:
        self.chunks_received += 1

    def decode_text(self) -> str:
        if not self._script:
            return ""
        text = self._script[min(self._idx, len(self._script) - 1)]
        self._idx += 1
        return text

    def is_endpoint(self) -> bool:
        return False

    def finish_text(self) -> str:
        text = self._script[-1] if self._script else ""
        self.closed = True
        return text

    def close(self) -> None:
        self.closed = True


class FakeBackend:
    def __init__(self, ready: bool = True, script: list[str] | None = None) -> None:
        self._ready = ready
        self._script = script or ["战灰小队收到", "战灰小队收到，向右翼推进"]
        self.created_streams: list[FakeStream] = []

    @property
    def ready(self) -> bool:
        return self._ready

    @property
    def status(self) -> str:
        return "ready" if self._ready else "model_missing"

    @property
    def detail(self) -> str:
        return "mock-backend"

    def create_stream(self) -> FakeStream:
        s = FakeStream(self._script)
        self.created_streams.append(s)
        return s


class SttSchedulerTests(unittest.TestCase):
    def test_channel_4_and_global_8_caps_and_broadcast_preemption(self):
        clock = FakeClock()
        emitted: list[stt.SubtitleEvent] = []
        svc = stt.SttService(
            backend=FakeBackend(),
            hotwords=stt.HotwordTable(),
            max_per_channel=4,
            max_global=8,
            push_interval_sec=0.30,
            silence_timeout_sec=1.20,
            clock=clock,
            on_subtitle=emitted.append,
        )

        # Channel A: first 4 ordinary voice speakers acquire slots; 5th is skipped immediately.
        for i in range(4):
            ok, utt = svc.begin_speech(f"sA{i}", "chA", "公共频道", "voice", f"uA{i}", f"Alpha-{i}")
            self.assertTrue(ok and utt)
            clock.advance(0.05)

        ok5, utt5 = svc.begin_speech("sA4", "chA", "公共频道", "voice", "uA4", "Alpha-4")
        self.assertFalse(ok5)
        self.assertIsNone(utt5)
        self.assertEqual(svc.total_skipped, 1)

        # Channel B: 4 more speakers fill global cap to 8/8.
        for i in range(4):
            ok, utt = svc.begin_speech(f"sB{i}", "chB", "指挥频道", "voice", f"uB{i}", f"Bravo-{i}")
            self.assertTrue(ok and utt)
            clock.advance(0.05)

        self.assertEqual(len(svc.active_slot_keys()), 8)

        # Channel C (ordinary voice): global 8/8 full -> skipped, ZERO queueing.
        okC, uttC = svc.begin_speech("sC0", "chC", "后勤频道", "voice", "uC0", "Charlie-0")
        self.assertFalse(okC)
        self.assertIsNone(uttC)
        self.assertEqual(len(svc.active_slot_keys()), 8)
        self.assertEqual(svc.total_skipped, 2)

        # Broadcast channel arrives while global 8/8 is full -> preempts oldest ordinary voice slot!
        okBc, uttBc = svc.begin_speech("sBC0", "bc1", "全体广播", "broadcast", "uBC0", "Commander")
        self.assertTrue(okBc and uttBc)
        self.assertEqual(svc.total_preempted, 1)
        self.assertEqual(len(svc.active_slot_keys()), 8)
        self.assertFalse(svc.has_slot("sA0", "chA"), "Oldest ordinary voice slot should have been preempted")
        self.assertTrue(svc.has_slot("sBC0", "bc1"))
        # Preempted utterance must emit is_final=True so client cleanly finalizes it.
        self.assertTrue(any(ev.sender_name == "Alpha-0" and ev.is_final for ev in emitted))

        # Fill remaining 7 slots with broadcast channels -> 9th broadcast cannot preempt other broadcasts.
        for idx, cid in enumerate(("bc1", "bc1", "bc1", "bc2", "bc2", "bc2", "bc2"), start=1):
            ok, _ = svc.begin_speech(f"sBC{idx}", cid, "广播", "broadcast", f"uBC{idx}", f"Cmd-{idx}")
            self.assertTrue(ok)
        self.assertEqual(len(svc.active_slot_keys()), 8)

        okBcExtra, _ = svc.begin_speech("sBC99", "bc3", "广播3", "broadcast", "uBC99", "Cmd-99")
        self.assertFalse(okBcExtra)
        self.assertEqual(len(svc.active_slot_keys()), 8)

    def test_open_mic_silence_timeout_releases_slot_and_reacquires_fresh_utterance(self):
        clock = FakeClock()
        emitted: list[stt.SubtitleEvent] = []
        svc = stt.SttService(
            backend=FakeBackend(script=["一号小队前进", "一号小队前进，注意左侧"]),
            hotwords=stt.HotwordTable(),
            push_interval_sec=0.30,
            silence_timeout_sec=1.20,
            clock=clock,
            on_subtitle=emitted.append,
        )

        # Open-mic silent frame before speaking must NOT allocate a slot.
        svc.feed_audio("s1", "ch1", _pcm_tone(0), channel_name="指挥频道", sender_id="u1", sender_name="Viper-1", open_mic=True)
        self.assertFalse(svc.has_slot("s1", "ch1"))

        # Voice starts -> acquires slot lazily.
        svc.feed_audio("s1", "ch1", _pcm_tone(6000), channel_name="指挥频道", sender_id="u1", sender_name="Viper-1", open_mic=True)
        self.assertTrue(svc.has_slot("s1", "ch1"))

        # 350ms later with voice -> incremental partial subtitle pushed.
        clock.advance(0.35)
        svc.feed_audio("s1", "ch1", _pcm_tone(6000), channel_name="指挥频道", sender_id="u1", sender_name="Viper-1", open_mic=True)
        self.assertEqual(len(emitted), 1)
        self.assertFalse(emitted[0].is_final)
        first_utt = emitted[0].utterance_id

        # Silence for 1.0s (< 1.2s): slot still held.
        clock.advance(1.0)
        svc.feed_audio("s1", "ch1", _pcm_tone(0), channel_name="指挥频道", sender_id="u1", sender_name="Viper-1", open_mic=True)
        self.assertTrue(svc.has_slot("s1", "ch1"))

        # Silence reaches 1.25s (>= 1.2s): finalized and slot released immediately!
        clock.advance(0.25)
        svc.feed_audio("s1", "ch1", _pcm_tone(0), channel_name="指挥频道", sender_id="u1", sender_name="Viper-1", open_mic=True)
        self.assertFalse(svc.has_slot("s1", "ch1"))
        self.assertEqual(svc.total_silence_released, 1)
        self.assertTrue(emitted[-1].is_final)
        self.assertEqual(emitted[-1].utterance_id, first_utt)

        # Voice resumes later -> acquires fresh slot with a brand-new utterance_id.
        clock.advance(0.5)
        svc.feed_audio("s1", "ch1", _pcm_tone(7000), channel_name="指挥频道", sender_id="u1", sender_name="Viper-1", open_mic=True)
        self.assertTrue(svc.has_slot("s1", "ch1"))
        clock.advance(0.35)
        svc.feed_audio("s1", "ch1", _pcm_tone(7000), channel_name="指挥频道", sender_id="u1", sender_name="Viper-1", open_mic=True)
        self.assertNotEqual(emitted[-1].utterance_id, first_utt)

    def test_hotwords_replacement_and_graceful_missing_model(self):
        with tempfile.TemporaryDirectory() as td:
            hw_file = Path(td) / "hotwords.txt"
            hw_file.write_text("# comment\n战灰 => 战锤\n撤离电 => 撤离点\n", encoding="utf-8")
            hw = stt.HotwordTable(str(hw_file))
            self.assertEqual(hw.apply("战灰小队前往撤离电"), "战锤小队前往撤离点")

            # Missing model directory MUST NOT raise or crash.
            missing_dir = str(Path(td) / "no_such_model")
            backend = stt.SherpaStreamingBackend(model_dir=missing_dir)
            self.assertFalse(backend.ready)
            self.assertIn(backend.status, ("model_missing", "sherpa_onnx_not_installed"))

            svc = stt.SttService(backend=backend, hotwords=hw)
            self.assertFalse(svc.active)
            ok, utt = svc.begin_speech("s1", "ch1", "公共频道", "voice", "u1", "Test")
            self.assertFalse(ok)
            self.assertIsNone(utt)


class ServerFeaturesAndAvatarApiTests(unittest.TestCase):
    setUp = test_roles.RolesTests.setUp
    login = test_roles.RolesTests.login
    select = test_roles.RolesTests.select

    def call(self, method, path, body=None, session=None, status=200, content_type="application/json"):
        headers = {"x-vtr-admin": (session or self.admin)["sid"]}
        if body is None:
            raw_body = b""
        elif isinstance(body, (bytes, bytearray)):
            raw_body = bytes(body)
            headers["content-type"] = content_type
        else:
            raw_body = json.dumps(body).encode("utf-8")
            headers["content-type"] = content_type
        code, resp_headers, raw = test_roles.asgi_request(method, path, raw_body, headers)
        self.assertEqual(code, status, raw.decode("utf-8", errors="replace"))
        return raw, resp_headers

    def test_missing_model_startup_features_toggle_and_avatar_lifecycle(self):
        # Ensure server starts cleanly without STT model and reports sttActive=False.
        with tempfile.TemporaryDirectory() as av_dir:
            prev_av_dir = api.AVATAR_DIR
            api.AVATAR_DIR = av_dir
            api.set_stt_service_for_test(stt.SttService(backend=FakeBackend(ready=False)))
            try:
                raw, _ = self.call("GET", f"/api/session/channels?sid={self.users[0]['sid']}")
                ch_state = json.loads(raw)
                self.assertIn("features", ch_state)
                self.assertTrue(ch_state["features"]["avatarEnabled"])
                self.assertFalse(ch_state["features"]["sttReady"])
                self.assertFalse(ch_state["features"]["sttActive"])
                self.assertEqual(ch_state["features"]["sttMaxChannel"], 4)
                self.assertEqual(ch_state["features"]["sttMaxGlobal"], 8)

                # Admin adjusts caps and disables avatars -> persisted and pushed in /api/session/channels.
                raw, _ = self.call("POST", "/api/admin/features", {
                    "avatar_enabled": False,
                    "stt_enabled": False,
                    "stt_max_channel": 3,
                    "stt_max_global": 6,
                })
                updated = json.loads(raw)["features"]
                self.assertFalse(updated["avatarEnabled"])
                self.assertFalse(updated["sttEnabled"])
                self.assertEqual(updated["sttMaxChannel"], 3)
                self.assertEqual(updated["sttMaxGlobal"], 6)

                # Uploading avatar while disabled by server returns 403.
                fake_png = b"\x89PNG\r\n\x1a\n" + b"\x00" * 64
                self.call("POST", f"/api/avatar?sid={self.users[0]['sid']}", body=fake_png, status=403, content_type="image/png")

                # Re-enable avatars -> upload succeeds, hash appears in /api/presence, download returns exact bytes.
                self.call("POST", "/api/admin/features", {"avatar_enabled": True})
                raw, _ = self.call("POST", f"/api/avatar?sid={self.users[0]['sid']}", body=fake_png, status=200, content_type="image/png")
                up = json.loads(raw)
                av_hash = up["avatarHash"]
                self.assertEqual(len(av_hash), 24)

                raw, _ = self.call("GET", f"/api/presence?sid={self.users[0]['sid']}")
                pres_users = json.loads(raw)["users"]
                me = next(u for u in pres_users if u["userId"] == self.users[0]["user"]["id"])
                self.assertEqual(me["avatarHash"], av_hash)

                dl_bytes, dl_headers = self.call("GET", f"/api/avatars/{av_hash}?sid={self.users[0]['sid']}")
                self.assertEqual(dl_bytes, fake_png)
                self.assertIn("image/png", dl_headers.get("content-type", ""))

                # Delete avatar clears avatarHash.
                self.call("DELETE", f"/api/avatar?sid={self.users[0]['sid']}")
                raw, _ = self.call("GET", f"/api/presence?sid={self.users[0]['sid']}")
                me2 = next(u for u in json.loads(raw)["users"] if u["userId"] == self.users[0]["user"]["id"])
                self.assertEqual(me2["avatarHash"], "")
            finally:
                api.AVATAR_DIR = prev_av_dir
                api.set_stt_service_for_test(None)


if __name__ == "__main__":
    unittest.main(verbosity=2)
