using System.Drawing;
using System.Globalization;

namespace VTR.Services;

/// <summary>渲染层消费的单行 COD 滚动字幕快照（包含实时纵向滚动槽位与淡入淡出透明度）。</summary>
public sealed record VrHudSubtitleLine(
    string UtteranceId,
    string ChannelId,
    string ChannelName,
    Color ChannelColor,
    string SenderName,
    string Text,
    bool IsFinal,
    float VisualRowIndex,
    float Alpha);

/// <summary>
/// COD 风格滚动字幕状态机：
/// - 最多同时显示 4 条活跃字幕，按 utterance_id 原地增量刷新文本。
/// - 新字幕从底部平滑滚入（200ms）；超过 4 条时最上方旧字幕自动向上滚出并淡出消失。
/// - 未满 4 条时，已定稿字幕停留 4.5 秒（4–5s 区间）后自然淡出移除。
/// - 非定稿字幕若超 6 秒未收到新包自动兜底定稿，防止丢包造成永久滞留。
/// </summary>
public sealed class SubtitleManager
{
    public const int MaxVisibleLines = 4;
    public const long FinalStayDurationMs = 4500;
    public const long FadeOutDurationMs = 450;
    public const long ScrollAnimDurationMs = 200;
    public const long UnfinalizedStaleMs = 6000;

    private sealed class Entry
    {
        public string UtteranceId = "";
        public string ChannelId = "";
        public string ChannelName = "";
        public Color ChannelColor;
        public string SenderId = "";
        public string SenderName = "";
        public string Text = "";
        public bool IsFinal;
        public long CreatedMs;
        public long UpdatedMs;
        public long? FinalizedMs;
        public bool Exiting;
        public long ExitStartMs;
        public float AnimStartRow;
        public float TargetRow;
        public long AnimStartMs;
        public float LastVisualRow;
    }

    private readonly object _gate = new();
    private readonly List<Entry> _active = new(MaxVisibleLines + 1);
    private readonly List<Entry> _exiting = new(4);

    public int ActiveCount { get { lock (_gate) return _active.Count; } }

    public void Clear()
    {
        lock (_gate)
        {
            _active.Clear();
            _exiting.Clear();
        }
    }

    public void Ingest(SubtitlePacket packet, long? nowMs = null)
    {
        if (string.IsNullOrWhiteSpace(packet.UtteranceId)) return;
        string cleanText = (packet.Text ?? "").Trim();
        if (cleanText.Length == 0 && !packet.IsFinal) return;

        long now = nowMs ?? Environment.TickCount64;
        lock (_gate)
        {
            // 1. 按 utterance_id 原地刷新已有条目
            var existing = _active.FirstOrDefault(e => e.UtteranceId == packet.UtteranceId);
            if (existing != null)
            {
                if (cleanText.Length > 0) existing.Text = cleanText;
                if (!string.IsNullOrEmpty(packet.ChannelName)) existing.ChannelName = packet.ChannelName;
                if (!string.IsNullOrEmpty(packet.SenderName)) existing.SenderName = packet.SenderName;
                existing.UpdatedMs = now;
                if (packet.IsFinal && !existing.IsFinal)
                {
                    existing.IsFinal = true;
                    existing.FinalizedMs = now;
                }
                return;
            }

            if (cleanText.Length == 0) return;

            // 先快照当前视觉行位置，确保后续平滑向上滚动
            for (int i = 0; i < _active.Count; i++)
                _active[i].LastVisualRow = ComputeRow(_active[i], now);

            // 2. 超过 4 条上限：将最上方旧字幕挤出进入向上滚动淡出队列
            while (_active.Count >= MaxVisibleLines)
            {
                var evicted = _active[0];
                _active.RemoveAt(0);
                evicted.Exiting = true;
                evicted.ExitStartMs = now;
                evicted.AnimStartRow = evicted.LastVisualRow;
                evicted.TargetRow = evicted.LastVisualRow - 1.0f;
                evicted.AnimStartMs = now;
                _exiting.Add(evicted);
            }

            // 3. 新字幕追加到底部，从下方 +0.85 行位置平滑滚入
            var added = new Entry
            {
                UtteranceId = packet.UtteranceId,
                ChannelId = packet.ChannelId,
                ChannelName = string.IsNullOrEmpty(packet.ChannelName) ? packet.ChannelId : packet.ChannelName,
                ChannelColor = ParseHexOrDefault(packet.ChannelColor),
                SenderId = packet.SenderId,
                SenderName = string.IsNullOrEmpty(packet.SenderName) ? packet.SenderId : packet.SenderName,
                Text = cleanText,
                IsFinal = packet.IsFinal,
                CreatedMs = now,
                UpdatedMs = now,
                FinalizedMs = packet.IsFinal ? now : null,
                AnimStartRow = _active.Count + 0.85f,
                TargetRow = _active.Count,
                AnimStartMs = now,
                LastVisualRow = _active.Count + 0.85f,
            };
            _active.Add(added);

            ReindexActiveLocked(now);
        }
    }

    public List<VrHudSubtitleLine> Snapshot(long? nowMs = null)
    {
        long now = nowMs ?? Environment.TickCount64;
        lock (_gate)
        {
            // 1. 清理已滚出消失的旧行
            for (int i = _exiting.Count - 1; i >= 0; i--)
            {
                if (now - _exiting[i].ExitStartMs >= ScrollAnimDurationMs)
                    _exiting.RemoveAt(i);
            }

            // 2. 兜底定稿长期未更新的非终态行，并移除停留满 4.5s + 淡出完成的定稿行
            bool removedAny = false;
            for (int i = _active.Count - 1; i >= 0; i--)
            {
                var e = _active[i];
                e.LastVisualRow = ComputeRow(e, now);

                if (!e.IsFinal && now - e.UpdatedMs >= UnfinalizedStaleMs)
                {
                    e.IsFinal = true;
                    e.FinalizedMs = now;
                }

                if (e.IsFinal && e.FinalizedMs is long finAt
                    && now - finAt >= FinalStayDurationMs + FadeOutDurationMs)
                {
                    _active.RemoveAt(i);
                    removedAny = true;
                }
            }

            if (removedAny)
                ReindexActiveLocked(now);

            var lines = new List<VrHudSubtitleLine>(_exiting.Count + _active.Count);

            for (int i = 0; i < _exiting.Count; i++)
            {
                var e = _exiting[i];
                float row = ComputeRow(e, now);
                float t = Math.Clamp((now - e.ExitStartMs) / (float)ScrollAnimDurationMs, 0f, 1f);
                float alpha = 1f - t;
                if (alpha <= 0.01f) continue;
                lines.Add(new VrHudSubtitleLine(e.UtteranceId, e.ChannelId, e.ChannelName, e.ChannelColor, e.SenderName, e.Text, true, row, alpha));
            }

            for (int i = 0; i < _active.Count; i++)
            {
                var e = _active[i];
                float row = ComputeRow(e, now);
                e.LastVisualRow = row;
                float alpha = ComputeActiveAlpha(e, now);
                if (alpha <= 0.01f) continue;
                lines.Add(new VrHudSubtitleLine(e.UtteranceId, e.ChannelId, e.ChannelName, e.ChannelColor, e.SenderName, e.Text, e.IsFinal, row, alpha));
            }

            return lines;
        }
    }

    private void ReindexActiveLocked(long nowMs)
    {
        for (int i = 0; i < _active.Count; i++)
        {
            var e = _active[i];
            if (MathF.Abs(e.TargetRow - i) > 0.001f)
            {
                e.AnimStartRow = e.LastVisualRow;
                e.TargetRow = i;
                e.AnimStartMs = nowMs;
            }
        }
    }

    private static float ComputeRow(Entry e, long nowMs)
    {
        if (MathF.Abs(e.AnimStartRow - e.TargetRow) < 0.001f)
            return e.TargetRow;
        long elapsed = nowMs - e.AnimStartMs;
        if (elapsed <= 0) return e.AnimStartRow;
        if (elapsed >= ScrollAnimDurationMs) return e.TargetRow;
        float t = elapsed / (float)ScrollAnimDurationMs;
        float eased = 1f - MathF.Pow(1f - t, 3f);
        return e.AnimStartRow + (e.TargetRow - e.AnimStartRow) * eased;
    }

    private static float ComputeActiveAlpha(Entry e, long nowMs)
    {
        float fadeIn = Math.Clamp((nowMs - e.CreatedMs) / 140f, 0.1f, 1f);
        if (e.IsFinal && e.FinalizedMs is long finAt)
        {
            long elapsed = nowMs - finAt;
            if (elapsed > FinalStayDurationMs)
            {
                float fadeOut = 1f - Math.Clamp((elapsed - FinalStayDurationMs) / (float)FadeOutDurationMs, 0f, 1f);
                return MathF.Min(fadeIn, fadeOut);
            }
        }
        return fadeIn;
    }

    public static Color ParseHexOrDefault(string? hex)
    {
        if (!string.IsNullOrWhiteSpace(hex))
        {
            string s = hex.Trim().TrimStart('#');
            if (s.Length == 6 && int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb))
                return Color.FromArgb(255, (rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
        }
        return Color.FromArgb(255, 104, 224, 158);
    }
}
