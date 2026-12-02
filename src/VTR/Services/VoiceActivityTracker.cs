using System.Collections.Concurrent;

namespace VTR.Services;

/// <summary>
/// 线程安全的实时发声波形与静噪尾迹追踪器。
/// 采集自 voice.RemoteAudio（远端 20ms PCM16 -> RMS）与 audio.MicLevel（本机发射 RMS），
/// 为每位活跃发声用户维护 8 柱动态电平波形，并在停止发言后保留 0.4–0.6s 静噪尾迹平滑淡出。
/// </summary>
public sealed class VoiceActivityTracker
{
    public const int WaveformBars = 8;
    private const float VoiceThreshold = 0.03f;

    private sealed class SpeakerEntry
    {
        public readonly object Gate = new();
        public readonly float[] Bars = new float[WaveformBars];
        public int WriteIndex;
        public float SmoothedLevel;
        public long LastVoiceTickMs;
        public long LastSampleTickMs;
        public string ChannelId = "";
        public string Identity = "";
        public bool IsSelf;
    }

    public readonly record struct SpeakerWaveform(
        string Key,
        string ChannelId,
        string Identity,
        bool IsSelf,
        float Level,
        float TailAlpha,
        bool IsTail,
        float[] Bars);

    private readonly ConcurrentDictionary<string, SpeakerEntry> _entries = new();

    /// <summary>写入一帧远端语音（key = "channelId|identity"），由音频回调线程调用。</summary>
    public void PushRemoteRms(string key, float rmsLevel)
    {
        int sep = key.IndexOf('|');
        string channelId = sep > 0 ? key[..sep] : "";
        string identity = sep > 0 && sep + 1 < key.Length ? key[(sep + 1)..] : key;
        PushSample(key, channelId, identity, rmsLevel, isSelf: false);
    }

    /// <summary>写入本机发射麦克风 RMS（仅在 PTT 发射时标记活跃）。</summary>
    public void PushSelfRms(string channelId, string identity, float rmsLevel, bool transmitting)
    {
        string key = "__self__|" + identity;
        if (!transmitting)
        {
            // PTT 松开后不再刷新 LastVoiceTickMs，让条目自然走静噪尾迹淡出。
            if (_entries.TryGetValue(key, out var existing))
            {
                lock (existing.Gate)
                {
                    existing.SmoothedLevel *= 0.65f;
                    PushBarLocked(existing, 0f);
                }
            }
            return;
        }
        PushSample(key, channelId, identity, Math.Max(rmsLevel, 0.08f), isSelf: true);
    }

    public void Remove(string key) => _entries.TryRemove(key, out _);

    public void Clear() => _entries.Clear();

    private void PushSample(string key, string channelId, string identity, float rmsLevel, bool isSelf)
    {
        long now = Environment.TickCount64;
        float clamped = Math.Clamp(rmsLevel, 0f, 1f);
        if (clamped < VoiceThreshold && !_entries.ContainsKey(key)) return;

        var entry = _entries.GetOrAdd(key, _ => new SpeakerEntry());
        lock (entry.Gate)
        {
            entry.ChannelId = channelId;
            entry.Identity = identity;
            entry.IsSelf = isSelf;
            entry.LastSampleTickMs = now;

            // 快起慢落包络，避免单帧毛刺
            float alpha = clamped > entry.SmoothedLevel ? 0.55f : 0.25f;
            entry.SmoothedLevel = entry.SmoothedLevel + (clamped - entry.SmoothedLevel) * alpha;

            if (clamped >= VoiceThreshold)
            {
                entry.LastVoiceTickMs = now;
                PushBarLocked(entry, entry.SmoothedLevel);
            }
            else
            {
                PushBarLocked(entry, entry.SmoothedLevel * 0.35f);
            }
        }
    }

    private static void PushBarLocked(SpeakerEntry entry, float value)
    {
        entry.Bars[entry.WriteIndex] = Math.Clamp(value, 0f, 1f);
        entry.WriteIndex = (entry.WriteIndex + 1) % WaveformBars;
    }

    /// <summary>
    /// 采样当前所有发声中及处于静噪尾迹内的用户列表，并自动清理已完成淡出的条目。
    /// </summary>
    public List<SpeakerWaveform> Snapshot(float squelchTailSec, long? nowMs = null)
    {
        long now = nowMs ?? Environment.TickCount64;
        long activeHoldMs = 130;
        long tailMs = Math.Max(100, (long)MathF.Round(squelchTailSec * 1000f));
        var result = new List<SpeakerWaveform>();

        foreach (var pair in _entries)
        {
            var entry = pair.Value;
            lock (entry.Gate)
            {
                long sinceVoice = now - entry.LastVoiceTickMs;
                if (entry.LastVoiceTickMs == 0 || sinceVoice > activeHoldMs + tailMs)
                {
                    _entries.TryRemove(pair.Key, out _);
                    continue;
                }

                bool isTail = sinceVoice > activeHoldMs;
                float tailAlpha = 1f;
                if (isTail)
                {
                    float tailProgress = Math.Clamp((sinceVoice - activeHoldMs) / (float)tailMs, 0f, 1f);
                    // 静噪尾迹：波形迅速归平，前 35% 保持可见平线，后 65% 平滑渐暗淡出。
                    tailAlpha = tailProgress < 0.35f ? 1f : 1f - ((tailProgress - 0.35f) / 0.65f);
                }

                // 若 50ms 以上没有新音频帧进来，自动推入衰减采样使波形快速归平。
                long staleMs = now - entry.LastSampleTickMs;
                if (isTail || staleMs > 55)
                {
                    entry.SmoothedLevel *= isTail ? 0.55f : 0.78f;
                    if (entry.SmoothedLevel < 0.01f) entry.SmoothedLevel = 0f;
                    PushBarLocked(entry, isTail ? 0f : entry.SmoothedLevel);
                    entry.LastSampleTickMs = now;
                }

                var orderedBars = new float[WaveformBars];
                for (int i = 0; i < WaveformBars; i++)
                {
                    float raw = entry.Bars[(entry.WriteIndex + i) % WaveformBars];
                    orderedBars[i] = isTail ? raw * MathF.Max(0f, 1f - (sinceVoice - activeHoldMs) / 140f) : raw;
                }

                result.Add(new SpeakerWaveform(
                    pair.Key,
                    entry.ChannelId,
                    entry.Identity,
                    entry.IsSelf,
                    entry.SmoothedLevel,
                    Math.Clamp(tailAlpha, 0f, 1f),
                    isTail,
                    orderedBars));
            }
        }

        // 按频道聚拢排序，本机置顶于所属频道或靠前，便于按频道颜色一目了然。
        result.Sort((a, b) =>
        {
            int c = string.CompareOrdinal(a.ChannelId, b.ChannelId);
            if (c != 0) return c;
            int s = b.IsSelf.CompareTo(a.IsSelf);
            if (s != 0) return s;
            return string.CompareOrdinal(a.Identity, b.Identity);
        });
        return result;
    }
}
