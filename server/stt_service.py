"""VTR Server-side Streaming Speech-to-Text (Sherpa-ONNX) service.

Design goals (4-core 8G CPU server):
- Exactly ONE shared Sherpa-ONNX OnlineRecognizer weight loaded in process memory.
- Hard concurrency caps: default 4 concurrent streams per channel, 8 globally
  (runtime-adjustable by server admin).
- Scheduling without adding channel priority fields:
  * Broadcast channels (kind == 'broadcast') have priority and can preempt an
    ordinary voice channel slot when the global cap is full.
  * Ordinary voice channels (kind == 'voice') use strict first-come-first-served.
  * When full and no preemption is allowed, new speech skips STT immediately
    (zero queueing / zero backlog; LiveKit audio forwarding is unaffected).
- Open-mic silence release: lightweight RMS energy VAD automatically finalizes
  the utterance and frees the STT slot after 1.0-1.5s (default 1.2s) of silence.
- Incremental subtitle push every 250-400ms (default 300ms) with stable
  utterance_id so clients update lines in place.
- External hotword file loaded at startup (Transducer hotword boosting +
  post-decode normalization rules).
- Graceful degradation when sherpa_onnx or model files are absent: never crash,
  log clear instructions, and mark STT as not ready / disabled.
"""
from __future__ import annotations

from dataclasses import dataclass, field
import logging
import math
import os
from pathlib import Path
import struct
import threading
import time
from typing import Callable, Protocol
import uuid

logger = logging.getLogger("vtr.stt")

SAMPLE_RATE = 16000
DEFAULT_MAX_PER_CHANNEL = 4
DEFAULT_MAX_GLOBAL = 8
DEFAULT_PUSH_INTERVAL_SEC = 0.30
DEFAULT_SILENCE_TIMEOUT_SEC = 1.20
DEFAULT_VAD_RMS_THRESHOLD = 0.015
DEFAULT_STALE_TIMEOUT_SEC = 2.50

# Night-vision-friendly tactical channel color palette (mirrors client VrHudState)
_TACTICAL_COLORS = (
    "#68E09E",  # tactical green
    "#F2B84B",  # amber
    "#5CC6E8",  # cyan
    "#EC865C",  # signal orange
    "#B298EE",  # soft violet
    "#C4DE66",  # olive bright
)
_BROADCAST_COLOR = "#F4B242"


def resolve_channel_color(channel_id: str, channel_kind: str) -> str:
    if channel_kind == "broadcast":
        return _BROADCAST_COLOR
    h = 2166136261
    for ch in channel_id:
        h ^= ord(ch)
        h = (h * 16777619) & 0xFFFFFFFF
    return _TACTICAL_COLORS[h % len(_TACTICAL_COLORS)]


def pcm16_rms(pcm_bytes: bytes) -> float:
    """Compute normalized RMS amplitude [0..1] of 16-bit little-endian mono PCM."""
    n = len(pcm_bytes) // 2
    if n <= 0:
        return 0.0
    samples = struct.unpack(f"<{n}h", pcm_bytes[: n * 2])
    acc = 0.0
    for s in samples:
        acc += s * s
    return math.sqrt(acc / n) / 32768.0


def pcm16_to_float32(pcm_bytes: bytes) -> list[float]:
    n = len(pcm_bytes) // 2
    if n <= 0:
        return []
    samples = struct.unpack(f"<{n}h", pcm_bytes[: n * 2])
    inv = 1.0 / 32768.0
    return [s * inv for s in samples]


class HotwordTable:
    """Loads external hotwords for both Sherpa-ONNX boosting and post-decode cleanup.

    Supported lines in the hotwords text file:
      - `# comment` / blank lines: ignored
      - `错误词 => 正确词` or `错误词=正确词`: post-decode exact string replacement
      - `术语` or `术语 :2.0`: Sherpa-ONNX boosting hotword (for transducer models)
    """

    def __init__(self, path: str | None = None) -> None:
        self.path = path
        self.boost_terms: list[str] = []
        self.replacements: list[tuple[str, str]] = []
        self.sherpa_hotwords_file: str | None = None
        if path:
            self.load(path)

    def load(self, path: str) -> None:
        self.path = path
        self.boost_terms.clear()
        self.replacements.clear()
        self.sherpa_hotwords_file = None
        if not path or not os.path.isfile(path):
            return
        try:
            with open(path, "r", encoding="utf-8") as f:
                for raw in f:
                    line = raw.strip()
                    if not line or line.startswith("#"):
                        continue
                    if "=>" in line:
                        src, dst = line.split("=>", 1)
                        src, dst = src.strip(), dst.strip()
                        if src and dst:
                            self.replacements.append((src, dst))
                    elif "=" in line:
                        src, dst = line.split("=", 1)
                        src, dst = src.strip(), dst.strip()
                        if src and dst:
                            self.replacements.append((src, dst))
                    else:
                        self.boost_terms.append(line)
            # Longer source patterns first so multi-char terms win over substrings.
            self.replacements.sort(key=lambda pair: len(pair[0]), reverse=True)
            if self.boost_terms and not self.replacements:
                self.sherpa_hotwords_file = path
            logger.info(
                "STT hotwords loaded from %s (%d boost terms, %d replacements)",
                path,
                len(self.boost_terms),
                len(self.replacements),
            )
        except OSError as exc:
            logger.warning("Failed to read STT hotwords file %s: %s", path, exc)

    def apply(self, text: str) -> str:
        if not text or not self.replacements:
            return text
        out = text
        for src, dst in self.replacements:
            if src in out:
                out = out.replace(src, dst)
        return out


class StreamingStream(Protocol):
    """Minimal per-utterance streaming recognizer handle."""

    def accept_pcm16(self, pcm_bytes: bytes, sample_rate: int = SAMPLE_RATE) -> None: ...
    def decode_text(self) -> str: ...
    def is_endpoint(self) -> bool: ...
    def finish_text(self) -> str: ...
    def close(self) -> None: ...


class StreamingBackend(Protocol):
    @property
    def ready(self) -> bool: ...
    @property
    def status(self) -> str: ...
    @property
    def detail(self) -> str: ...
    def create_stream(self) -> StreamingStream: ...


class _SherpaStreamAdapter:
    def __init__(self, recognizer, stream) -> None:
        self._recognizer = recognizer
        self._stream = stream
        self._closed = False

    def accept_pcm16(self, pcm_bytes: bytes, sample_rate: int = SAMPLE_RATE) -> None:
        if self._closed or not pcm_bytes:
            return
        samples = pcm16_to_float32(pcm_bytes)
        if samples:
            self._stream.accept_waveform(sample_rate, samples)

    def decode_text(self) -> str:
        if self._closed:
            return ""
        while self._recognizer.is_ready(self._stream):
            self._recognizer.decode_stream(self._stream)
        return (self._recognizer.get_result(self._stream) or "").strip()

    def is_endpoint(self) -> bool:
        if self._closed:
            return False
        try:
            return bool(self._recognizer.is_endpoint(self._stream))
        except Exception:
            return False

    def finish_text(self) -> str:
        if self._closed:
            return ""
        # Append 0.3s trailing silence so final syllables flush cleanly.
        self._stream.accept_waveform(SAMPLE_RATE, [0.0] * int(SAMPLE_RATE * 0.3))
        try:
            self._stream.input_finished()
        except Exception:
            pass
        text = self.decode_text()
        self.close()
        return text

    def close(self) -> None:
        self._closed = True


def _find_first(model_dir: Path, candidates: tuple[str, ...]) -> Path | None:
    for name in candidates:
        p = model_dir / name
        if p.is_file():
            return p
    return None


def _find_matching(model_dir: Path, prefix: str, prefer_int8: bool = True) -> Path | None:
    if not model_dir.is_dir():
        return None
    matches = sorted(p for p in model_dir.iterdir() if p.is_file() and p.name.startswith(prefix) and p.suffix == ".onnx")
    if not matches:
        return None
    if prefer_int8:
        for p in matches:
            if ".int8." in p.name:
                return p
    return matches[0]


def default_model_dir() -> str:
    env = os.environ.get("VTR_STT_MODEL_DIR", "").strip()
    if env:
        return env
    repo_candidate = Path(__file__).resolve().parents[1] / "models" / "stt"
    if repo_candidate.is_dir():
        return str(repo_candidate)
    cwd_candidate = Path.cwd() / "models" / "stt"
    if cwd_candidate.is_dir():
        return str(cwd_candidate)
    var_candidate = Path("/var/lib/vtr/models/stt")
    if var_candidate.is_dir():
        return str(var_candidate)
    return str(repo_candidate)


def default_hotwords_path(model_dir: str) -> str | None:
    env = os.environ.get("VTR_STT_HOTWORDS", "").strip()
    if env:
        return env
    server_file = Path(__file__).resolve().parent / "stt_hotwords.txt"
    if server_file.is_file():
        return str(server_file)
    model_file = Path(model_dir) / "hotwords.txt"
    if model_file.is_file():
        return str(model_file)
    return None


class SherpaStreamingBackend:
    """Loads ONE shared Sherpa-ONNX OnlineRecognizer in global memory.

    Never raises if sherpa_onnx is missing or model files are absent.
    """

    def __init__(
        self,
        model_dir: str | None = None,
        hotwords_file: str | None = None,
        num_threads: int | None = None,
    ) -> None:
        self.model_dir = model_dir or default_model_dir()
        self.num_threads = max(1, min(4, num_threads or int(os.environ.get("VTR_STT_THREADS", "2"))))
        self._recognizer = None
        self._ready = False
        self._status = "uninitialized"
        self._detail = ""
        self._model_kind = ""
        self._load(hotwords_file)

    @property
    def ready(self) -> bool:
        return self._ready

    @property
    def status(self) -> str:
        return self._status

    @property
    def detail(self) -> str:
        return self._detail

    def _load(self, hotwords_file: str | None) -> None:
        try:
            import sherpa_onnx  # type: ignore
        except ImportError:
            self._ready = False
            self._status = "sherpa_onnx_not_installed"
            self._detail = "未安装 sherpa-onnx，字幕功能自动关闭（语音与头像正常可用）。详见 STT_SETUP.md"
            logger.warning(
                "[VTR STT] sherpa-onnx 未安装，实时字幕已自动置为关闭状态；语音与头像功能不受影响。参考 STT_SETUP.md"
            )
            return

        mdir = Path(self.model_dir)
        tokens = _find_first(mdir, ("tokens.txt",))
        encoder = _find_matching(mdir, "encoder", prefer_int8=True)
        decoder = _find_matching(mdir, "decoder", prefer_int8=True)
        joiner = _find_matching(mdir, "joiner", prefer_int8=True)

        if not mdir.is_dir() or not tokens or not encoder or not decoder:
            self._ready = False
            self._status = "model_missing"
            self._detail = f"未检测到流式模型文件（目录：{mdir}），字幕功能已自动关闭。详见 STT_SETUP.md"
            logger.warning(
                "[VTR STT] 未在 %s 检测到 Sherpa-ONNX 流式模型（需要 tokens.txt + encoder*.onnx + decoder*.onnx），"
                "字幕系统已自动降级为关闭状态，语音和头像功能 100%% 正常可用。请参见仓库根目录 STT_SETUP.md 放置模型。",
                mdir,
            )
            return

        try:
            if joiner is not None:
                kwargs: dict[str, object] = dict(
                    tokens=str(tokens),
                    encoder=str(encoder),
                    decoder=str(decoder),
                    joiner=str(joiner),
                    num_threads=self.num_threads,
                    sample_rate=SAMPLE_RATE,
                    feature_dim=80,
                    enable_endpoint_detection=True,
                    rule1_min_trailing_silence=2.4,
                    rule2_min_trailing_silence=1.2,
                    rule3_min_utterance_length=20,
                    provider="cpu",
                )
                if hotwords_file and os.path.isfile(hotwords_file):
                    kwargs["decoding_method"] = "modified_beam_search"
                    kwargs["hotwords_file"] = hotwords_file
                    kwargs["hotwords_score"] = 1.5
                else:
                    kwargs["decoding_method"] = "greedy_search"
                self._recognizer = sherpa_onnx.OnlineRecognizer.from_transducer(**kwargs)
                self._model_kind = "transducer"
            else:
                self._recognizer = sherpa_onnx.OnlineRecognizer.from_paraformer(
                    tokens=str(tokens),
                    encoder=str(encoder),
                    decoder=str(decoder),
                    num_threads=self.num_threads,
                    sample_rate=SAMPLE_RATE,
                    feature_dim=80,
                    enable_endpoint_detection=True,
                    rule1_min_trailing_silence=2.4,
                    rule2_min_trailing_silence=1.2,
                    rule3_min_utterance_length=20,
                    decoding_method="greedy_search",
                    provider="cpu",
                )
                self._model_kind = "paraformer"

            self._ready = True
            self._status = "ready"
            self._detail = f"Sherpa-ONNX ({self._model_kind}, {self.num_threads} threads) @ {mdir.name}"
            logger.info("[VTR STT] 共享流式模型加载完成：%s", self._detail)
        except Exception as exc:
            self._recognizer = None
            self._ready = False
            self._status = "init_error"
            self._detail = f"模型加载失败：{exc}"
            logger.exception("[VTR STT] 加载 Sherpa-ONNX 模型失败，字幕系统自动降级关闭：%s", exc)

    def create_stream(self) -> StreamingStream:
        if not self._ready or self._recognizer is None:
            raise RuntimeError("STT backend is not ready")
        return _SherpaStreamAdapter(self._recognizer, self._recognizer.create_stream())


@dataclass
class SubtitleEvent:
    utterance_id: str
    channel_id: str
    channel_name: str
    channel_color: str
    sender_id: str
    sender_name: str
    text: str
    is_final: bool

    def to_payload(self) -> dict:
        return {
            "type": "subtitle",
            "utterance_id": self.utterance_id,
            "channel_id": self.channel_id,
            "channel_name": self.channel_name,
            "channel_color": self.channel_color,
            "sender_id": self.sender_id,
            "sender_name": self.sender_name,
            "text": self.text,
            "is_final": self.is_final,
        }


@dataclass
class _ActiveSlot:
    key: str  # f"{session_id}|{channel_id}"
    session_id: str
    channel_id: str
    channel_name: str
    channel_kind: str  # "broadcast" | "voice"
    channel_color: str
    sender_id: str
    sender_name: str
    open_mic: bool
    utterance_id: str
    stream: StreamingStream
    started_at: float
    last_audio_at: float
    last_voice_at: float
    last_push_at: float
    last_pushed_text: str = ""
    had_voice: bool = False
    pushed_any: bool = False


class SttService:
    """Thread-safe streaming STT concurrency scheduler & utterance manager."""

    def __init__(
        self,
        backend: StreamingBackend | None = None,
        hotwords: HotwordTable | None = None,
        max_per_channel: int = DEFAULT_MAX_PER_CHANNEL,
        max_global: int = DEFAULT_MAX_GLOBAL,
        push_interval_sec: float = DEFAULT_PUSH_INTERVAL_SEC,
        silence_timeout_sec: float = DEFAULT_SILENCE_TIMEOUT_SEC,
        vad_rms_threshold: float = DEFAULT_VAD_RMS_THRESHOLD,
        stale_timeout_sec: float = DEFAULT_STALE_TIMEOUT_SEC,
        clock: Callable[[], float] = time.monotonic,
        on_subtitle: Callable[[SubtitleEvent], None] | None = None,
    ) -> None:
        self._clock = clock
        self._hotwords = hotwords if hotwords is not None else HotwordTable(default_hotwords_path(default_model_dir()))
        self._backend = backend if backend is not None else SherpaStreamingBackend(
            hotwords_file=self._hotwords.sherpa_hotwords_file
        )
        self._lock = threading.RLock()
        self._slots: dict[str, _ActiveSlot] = {}
        self._enabled = True
        self._max_per_channel = max(1, min(16, int(max_per_channel)))
        self._max_global = max(1, min(32, int(max_global)))
        self._push_interval_sec = max(0.20, min(0.50, float(push_interval_sec)))
        self._silence_timeout_sec = max(0.80, min(2.00, float(silence_timeout_sec)))
        self._vad_rms_threshold = max(0.001, float(vad_rms_threshold))
        self._stale_timeout_sec = max(1.0, float(stale_timeout_sec))
        self._on_subtitle = on_subtitle
        # Telemetry counters (useful for diagnostics & tests)
        self.total_skipped = 0
        self.total_preempted = 0
        self.total_silence_released = 0

    @property
    def ready(self) -> bool:
        return self._backend.ready

    @property
    def status(self) -> str:
        if not self._backend.ready:
            return self._backend.status
        return "active" if self._enabled else "disabled_by_admin"

    @property
    def detail(self) -> str:
        return self._backend.detail

    @property
    def active(self) -> bool:
        return self._enabled and self._backend.ready

    @property
    def enabled(self) -> bool:
        return self._enabled

    @property
    def max_per_channel(self) -> int:
        return self._max_per_channel

    @property
    def max_global(self) -> int:
        return self._max_global

    def set_subtitle_callback(self, callback: Callable[[SubtitleEvent], None] | None) -> None:
        self._on_subtitle = callback

    def configure(
        self,
        *,
        enabled: bool | None = None,
        max_per_channel: int | None = None,
        max_global: int | None = None,
    ) -> list[SubtitleEvent]:
        """Update admin runtime settings; if disabled, finalize and release all active slots."""
        events: list[SubtitleEvent] = []
        with self._lock:
            if max_per_channel is not None:
                self._max_per_channel = max(1, min(16, int(max_per_channel)))
            if max_global is not None:
                self._max_global = max(1, min(32, int(max_global)))
            if enabled is not None:
                self._enabled = bool(enabled)
                if not self._enabled:
                    for key in list(self._slots.keys()):
                        ev = self._release_slot_locked(key, emit_final=True)
                        if ev is not None:
                            events.append(ev)
        self._dispatch(events)
        return events

    def snapshot_stats(self) -> dict:
        with self._lock:
            per_ch: dict[str, int] = {}
            for slot in self._slots.values():
                per_ch[slot.channel_id] = per_ch.get(slot.channel_id, 0) + 1
            return {
                "ready": self._backend.ready,
                "enabled": self._enabled,
                "active": self.active,
                "status": self.status,
                "detail": self._backend.detail,
                "maxPerChannel": self._max_per_channel,
                "maxGlobal": self._max_global,
                "activeGlobal": len(self._slots),
                "activePerChannel": per_ch,
                "skipped": self.total_skipped,
                "preempted": self.total_preempted,
                "silenceReleased": self.total_silence_released,
            }

    def active_slot_keys(self) -> list[str]:
        with self._lock:
            return list(self._slots.keys())

    def has_slot(self, session_id: str, channel_id: str) -> bool:
        with self._lock:
            return f"{session_id}|{channel_id}" in self._slots

    def begin_speech(
        self,
        session_id: str,
        channel_id: str,
        channel_name: str,
        channel_kind: str,
        sender_id: str,
        sender_name: str,
        *,
        open_mic: bool = False,
        channel_color: str | None = None,
    ) -> tuple[bool, str | None]:
        """Try to allocate or reuse an STT concurrency slot.

        Returns (acquired, utterance_id). If concurrency limits are full and no
        preemption applies, returns (False, None) with zero queueing.
        """
        events: list[SubtitleEvent] = []
        with self._lock:
            if not self.active:
                self.total_skipped += 1
                return False, None

            key = f"{session_id}|{channel_id}"
            now = self._clock()
            existing = self._slots.get(key)
            if existing is not None:
                existing.open_mic = open_mic
                existing.channel_name = channel_name
                existing.sender_name = sender_name
                existing.last_audio_at = now
                return True, existing.utterance_id

            # Release any expired slots before checking capacity.
            events.extend(self._sweep_locked(now))

            ch_count = sum(1 for s in self._slots.values() if s.channel_id == channel_id)
            if ch_count >= self._max_per_channel:
                self.total_skipped += 1
                self._dispatch(events)
                return False, None

            if len(self._slots) >= self._max_global:
                if channel_kind == "broadcast":
                    # Broadcast channel priority: preempt an ordinary voice slot.
                    victim = self._pick_voice_victim_locked()
                    if victim is None:
                        self.total_skipped += 1
                        self._dispatch(events)
                        return False, None
                    ev = self._release_slot_locked(victim.key, emit_final=True)
                    if ev is not None:
                        events.append(ev)
                    self.total_preempted += 1
                else:
                    # Ordinary voice channels: strict FCFS, skip STT immediately without queueing.
                    self.total_skipped += 1
                    self._dispatch(events)
                    return False, None

            stream = self._backend.create_stream()
            utt_id = "utt-" + uuid.uuid4().hex[:12]
            color = channel_color or resolve_channel_color(channel_id, channel_kind)
            self._slots[key] = _ActiveSlot(
                key=key,
                session_id=session_id,
                channel_id=channel_id,
                channel_name=channel_name,
                channel_kind=channel_kind,
                channel_color=color,
                sender_id=sender_id,
                sender_name=sender_name,
                open_mic=open_mic,
                utterance_id=utt_id,
                stream=stream,
                started_at=now,
                last_audio_at=now,
                last_voice_at=now,
                last_push_at=now,
            )

        self._dispatch(events)
        return True, utt_id

    def feed_audio(
        self,
        session_id: str,
        channel_id: str,
        pcm16_16k: bytes,
        *,
        channel_name: str = "",
        channel_kind: str = "voice",
        sender_id: str = "",
        sender_name: str = "",
        open_mic: bool = False,
        channel_color: str | None = None,
    ) -> list[SubtitleEvent]:
        """Feed 16kHz mono PCM16 bytes for a speaking session.

        Handles:
        - Open-mic lazy re-acquisition on voice onset (after prior silence release).
        - Open-mic continuous silence >= 1.0-1.5s -> auto-finalize & release slot.
        - Incremental 250-400ms subtitle push when text changes.
        - Sherpa endpoint auto-finalize (starts fresh utterance on next speech).
        """
        if not pcm16_16k or not self.active:
            return []

        rms = pcm16_rms(pcm16_16k)
        is_voice = rms >= self._vad_rms_threshold
        key = f"{session_id}|{channel_id}"
        events: list[SubtitleEvent] = []

        with self._lock:
            now = self._clock()
            slot = self._slots.get(key)

            if slot is None:
                # For open-mic: do not hold a slot while silent; only acquire once voice returns.
                if open_mic and not is_voice:
                    return []
                if not open_mic:
                    # Slot was skipped on begin_speech (full) or already ended: never queue!
                    return []
                # Open-mic voice resumed: attempt slot acquisition now.
                acquired, _ = self.begin_speech(
                    session_id=session_id,
                    channel_id=channel_id,
                    channel_name=channel_name or channel_id,
                    channel_kind=channel_kind,
                    sender_id=sender_id or session_id,
                    sender_name=sender_name or sender_id,
                    open_mic=True,
                    channel_color=channel_color,
                )
                if not acquired:
                    return []
                slot = self._slots.get(key)
                if slot is None:
                    return []

            slot.last_audio_at = now
            slot.open_mic = open_mic or slot.open_mic
            if is_voice:
                slot.last_voice_at = now
                slot.had_voice = True

            # Open-mic silence release: continuous silence >= silence_timeout_sec frees the slot immediately.
            if slot.open_mic and (now - slot.last_voice_at) >= self._silence_timeout_sec:
                ev = self._release_slot_locked(key, emit_final=True)
                if ev is not None:
                    events.append(ev)
                self.total_silence_released += 1
                self._dispatch(events)
                return events

            slot.stream.accept_pcm16(pcm16_16k, SAMPLE_RATE)

            # Check endpoint or incremental push interval (250-400ms).
            due = (now - slot.last_push_at) >= self._push_interval_sec
            if due:
                raw_text = slot.stream.decode_text()
                text = self._hotwords.apply(raw_text)
                endpoint = slot.stream.is_endpoint()
                if endpoint and (text or slot.pushed_any):
                    ev = self._release_slot_locked(key, emit_final=True, override_text=text)
                    if ev is not None:
                        events.append(ev)
                elif text and text != slot.last_pushed_text:
                    slot.last_pushed_text = text
                    slot.last_push_at = now
                    slot.pushed_any = True
                    events.append(
                        SubtitleEvent(
                            utterance_id=slot.utterance_id,
                            channel_id=slot.channel_id,
                            channel_name=slot.channel_name,
                            channel_color=slot.channel_color,
                            sender_id=slot.sender_id,
                            sender_name=slot.sender_name,
                            text=text,
                            is_final=False,
                        )
                    )
                else:
                    slot.last_push_at = now

        self._dispatch(events)
        return events

    def end_speech(self, session_id: str, channel_id: str | None = None) -> list[SubtitleEvent]:
        """Finalize and release STT slot(s) for a session."""
        events: list[SubtitleEvent] = []
        with self._lock:
            if channel_id is not None:
                ev = self._release_slot_locked(f"{session_id}|{channel_id}", emit_final=True)
                if ev is not None:
                    events.append(ev)
            else:
                prefix = f"{session_id}|"
                for key in [k for k in self._slots if k.startswith(prefix)]:
                    ev = self._release_slot_locked(key, emit_final=True)
                    if ev is not None:
                        events.append(ev)
        self._dispatch(events)
        return events

    def tick_maintenance(self) -> list[SubtitleEvent]:
        """Periodic maintenance sweep: release silence-timed-out open-mic & stale slots."""
        with self._lock:
            events = self._sweep_locked(self._clock())
        self._dispatch(events)
        return events

    def _sweep_locked(self, now: float) -> list[SubtitleEvent]:
        events: list[SubtitleEvent] = []
        for key, slot in list(self._slots.items()):
            if slot.open_mic and (now - slot.last_voice_at) >= self._silence_timeout_sec:
                ev = self._release_slot_locked(key, emit_final=True)
                if ev is not None:
                    events.append(ev)
                self.total_silence_released += 1
            elif (now - slot.last_audio_at) >= self._stale_timeout_sec:
                ev = self._release_slot_locked(key, emit_final=True)
                if ev is not None:
                    events.append(ev)
        return events

    def _pick_voice_victim_locked(self) -> _ActiveSlot | None:
        voice_slots = [s for s in self._slots.values() if s.channel_kind != "broadcast"]
        if not voice_slots:
            return None
        # Prefer the slot that has been silent longest (or started earliest).
        voice_slots.sort(key=lambda s: (s.last_voice_at, s.started_at))
        return voice_slots[0]

    def _release_slot_locked(
        self,
        key: str,
        *,
        emit_final: bool,
        override_text: str | None = None,
    ) -> SubtitleEvent | None:
        slot = self._slots.pop(key, None)
        if slot is None:
            return None
        final_text = ""
        try:
            if override_text is not None:
                final_text = override_text
                slot.stream.close()
            else:
                final_text = self._hotwords.apply(slot.stream.finish_text())
        except Exception as exc:
            logger.debug("STT stream finish failed for %s: %s", key, exc)
            slot.stream.close()

        text = final_text or slot.last_pushed_text
        if emit_final and (text or slot.pushed_any):
            return SubtitleEvent(
                utterance_id=slot.utterance_id,
                channel_id=slot.channel_id,
                channel_name=slot.channel_name,
                channel_color=slot.channel_color,
                sender_id=slot.sender_id,
                sender_name=slot.sender_name,
                text=text,
                is_final=True,
            )
        return None

    def _dispatch(self, events: list[SubtitleEvent]) -> None:
        cb = self._on_subtitle
        if not cb or not events:
            return
        for ev in events:
            try:
                cb(ev)
            except Exception as exc:
                logger.warning("STT subtitle callback error: %s", exc)
