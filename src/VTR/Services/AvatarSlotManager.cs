using System.Drawing;

namespace VTR.Services;

/// <summary>输入到 AvatarSlotManager 的实时发声者快照。</summary>
public readonly record struct AvatarSpeakerInput(
    string SpeakerKey,
    string UserId,
    string Callsign,
    string ChannelId,
    string ChannelName,
    Color ChannelColor,
    string AvatarHash,
    bool IsSelf,
    float RmsLevel,
    bool IsActivelySpeaking);

/// <summary>渲染层消费的单张头像卡片快照（包含实时滑动位置与透明度）。</summary>
public sealed record VrHudAvatarCard(
    string SpeakerKey,
    string UserId,
    string Callsign,
    string ChannelId,
    string ChannelName,
    Color ChannelColor,
    string AvatarHash,
    bool IsSelf,
    float RmsLevel,
    bool IsSpeaking,
    int TargetSlot,
    float VisualSlotPos,
    float Alpha);

/// <summary>
/// 抢占式 3 槽位战术头像状态机：
/// - 最多同时显示 3 个头像（槽位 0/1/2，从左往右排列），无人说话时完全隐藏（空列表）。
/// - 先发声者占用空位；排在前面的玩家停止说话后保持 0.5s 滞留再平滑淡出。
/// - 前位淡出移除后，右侧头像以 180ms（150–200ms 区间）平滑向左补位。
/// </summary>
public sealed class AvatarSlotManager
{
    public const int MaxSlots = 3;
    public const long HoldDurationMs = 500;
    public const long FadeOutDurationMs = 200;
    public const long FadeInDurationMs = 90;
    public const long SlideDurationMs = 180;

    private sealed class SlotState
    {
        public string SpeakerKey = "";
        public string UserId = "";
        public string Callsign = "";
        public string ChannelId = "";
        public string ChannelName = "";
        public Color ChannelColor;
        public string AvatarHash = "";
        public bool IsSelf;
        public float RmsLevel;
        public bool IsSpeaking;
        public long CreatedAtMs;
        public long? StoppedAtMs;
        public int TargetSlot;
        public float SlideStartPos;
        public long SlideStartMs;
        public float LastVisualPos;
    }

    private readonly object _gate = new();
    private readonly List<SlotState> _slots = new(MaxSlots);

    public int ActiveCount { get { lock (_gate) return _slots.Count; } }

    public void Clear()
    {
        lock (_gate) _slots.Clear();
    }

    /// <summary>
    /// 使用当前活跃说话人更新 3 槽位状态机，并输出当前帧每张卡片的精确视觉坐标与透明度。
    /// </summary>
    public List<VrHudAvatarCard> UpdateAndSnapshot(IReadOnlyList<AvatarSpeakerInput> speakers, long nowMs)
    {
        lock (_gate)
        {
            // 按 SpeakerKey 去重（优先保留正在发声且音量更高者）
            var activeMap = new Dictionary<string, AvatarSpeakerInput>(StringComparer.Ordinal);
            var activeOrdered = new List<AvatarSpeakerInput>(speakers.Count);
            for (int i = 0; i < speakers.Count; i++)
            {
                var sp = speakers[i];
                if (string.IsNullOrEmpty(sp.SpeakerKey)) continue;
                if (activeMap.TryGetValue(sp.SpeakerKey, out var prev))
                {
                    if ((sp.IsActivelySpeaking && !prev.IsActivelySpeaking) || sp.RmsLevel > prev.RmsLevel)
                        activeMap[sp.SpeakerKey] = sp;
                }
                else
                {
                    activeMap[sp.SpeakerKey] = sp;
                    activeOrdered.Add(sp);
                }
            }

            // 1. 更新已有槽位：仍在发声的刷新 RMS 与通道信息；停声的开始 0.5s 滞留计时。
            for (int i = 0; i < _slots.Count; i++)
            {
                var slot = _slots[i];
                slot.LastVisualPos = ComputeVisualPos(slot, nowMs);

                if (activeMap.TryGetValue(slot.SpeakerKey, out var live) && live.IsActivelySpeaking)
                {
                    slot.UserId = live.UserId;
                    slot.Callsign = live.Callsign;
                    slot.ChannelId = live.ChannelId;
                    slot.ChannelName = live.ChannelName;
                    slot.ChannelColor = live.ChannelColor;
                    slot.AvatarHash = live.AvatarHash;
                    slot.IsSelf = live.IsSelf;
                    slot.RmsLevel = Math.Clamp(live.RmsLevel, 0f, 1f);
                    slot.IsSpeaking = true;
                    slot.StoppedAtMs = null;
                }
                else
                {
                    if (activeMap.TryGetValue(slot.SpeakerKey, out var tail))
                    {
                        slot.RmsLevel = Math.Clamp(tail.RmsLevel * 0.45f, 0f, 1f);
                        if (!string.IsNullOrEmpty(tail.AvatarHash)) slot.AvatarHash = tail.AvatarHash;
                    }
                    else
                    {
                        slot.RmsLevel *= 0.5f;
                        if (slot.RmsLevel < 0.01f) slot.RmsLevel = 0f;
                    }

                    if (slot.IsSpeaking || slot.StoppedAtMs is null)
                    {
                        slot.IsSpeaking = false;
                        slot.StoppedAtMs ??= nowMs;
                    }
                }
            }

            // 2. 移除已完成「0.5s 滞留 + 淡出」的槽位，并让右侧剩余槽位平滑向左补位（180ms）。
            bool compacted = false;
            for (int i = _slots.Count - 1; i >= 0; i--)
            {
                var slot = _slots[i];
                if (!slot.IsSpeaking && slot.StoppedAtMs is long stoppedAt
                    && nowMs - stoppedAt >= HoldDurationMs + FadeOutDurationMs)
                {
                    _slots.RemoveAt(i);
                    compacted = true;
                }
            }

            if (compacted)
            {
                for (int i = 0; i < _slots.Count; i++)
                {
                    var slot = _slots[i];
                    if (slot.TargetSlot != i)
                    {
                        slot.SlideStartPos = slot.LastVisualPos;
                        slot.SlideStartMs = nowMs;
                        slot.TargetSlot = i;
                    }
                }
            }

            // 3. 按先发声顺序填充空闲槽位（最多 3 个）。
            for (int i = 0; i < activeOrdered.Count && _slots.Count < MaxSlots; i++)
            {
                var raw = activeOrdered[i];
                var sp = activeMap[raw.SpeakerKey];
                if (!sp.IsActivelySpeaking) continue;
                if (_slots.Any(s => s.SpeakerKey == sp.SpeakerKey)) continue;

                int idx = _slots.Count;
                _slots.Add(new SlotState
                {
                    SpeakerKey = sp.SpeakerKey,
                    UserId = sp.UserId,
                    Callsign = sp.Callsign,
                    ChannelId = sp.ChannelId,
                    ChannelName = sp.ChannelName,
                    ChannelColor = sp.ChannelColor,
                    AvatarHash = sp.AvatarHash,
                    IsSelf = sp.IsSelf,
                    RmsLevel = Math.Clamp(sp.RmsLevel, 0f, 1f),
                    IsSpeaking = true,
                    CreatedAtMs = nowMs,
                    StoppedAtMs = null,
                    TargetSlot = idx,
                    SlideStartPos = idx,
                    SlideStartMs = nowMs,
                    LastVisualPos = idx,
                });
            }

            // 4. 构建当前帧只读视觉快照
            var result = new List<VrHudAvatarCard>(_slots.Count);
            for (int i = 0; i < _slots.Count; i++)
            {
                var s = _slots[i];
                float vpos = ComputeVisualPos(s, nowMs);
                s.LastVisualPos = vpos;
                float alpha = ComputeAlpha(s, nowMs);
                if (alpha <= 0.005f) continue;

                result.Add(new VrHudAvatarCard(
                    SpeakerKey: s.SpeakerKey,
                    UserId: s.UserId,
                    Callsign: s.Callsign,
                    ChannelId: s.ChannelId,
                    ChannelName: s.ChannelName,
                    ChannelColor: s.ChannelColor,
                    AvatarHash: s.AvatarHash,
                    IsSelf: s.IsSelf,
                    RmsLevel: s.RmsLevel,
                    IsSpeaking: s.IsSpeaking,
                    TargetSlot: s.TargetSlot,
                    VisualSlotPos: vpos,
                    Alpha: alpha));
            }
            return result;
        }
    }

    private static float ComputeVisualPos(SlotState s, long nowMs)
    {
        if (MathF.Abs(s.SlideStartPos - s.TargetSlot) < 0.001f)
            return s.TargetSlot;
        long elapsed = nowMs - s.SlideStartMs;
        if (elapsed <= 0) return s.SlideStartPos;
        if (elapsed >= SlideDurationMs) return s.TargetSlot;
        float t = elapsed / (float)SlideDurationMs;
        // Ease-out cubic：快速起步，轻柔落位
        float eased = 1f - MathF.Pow(1f - t, 3f);
        return s.SlideStartPos + (s.TargetSlot - s.SlideStartPos) * eased;
    }

    private static float ComputeAlpha(SlotState s, long nowMs)
    {
        if (!s.IsSpeaking && s.StoppedAtMs is long stoppedAt)
        {
            long elapsed = nowMs - stoppedAt;
            if (elapsed <= HoldDurationMs) return 1f;
            float fadeT = Math.Clamp((elapsed - HoldDurationMs) / (float)FadeOutDurationMs, 0f, 1f);
            return 1f - fadeT;
        }

        long alive = nowMs - s.CreatedAtMs;
        if (alive < FadeInDurationMs)
            return Math.Clamp(alive / (float)FadeInDurationMs, 0.05f, 1f);
        return 1f;
    }
}
