using System.Drawing;
using System.Globalization;

namespace VTR.Services;

/// <summary>
/// 传递给 VrHudRenderer 的只读快照，由 UI 线程定时构建并原子交换给 VR 线程渲染。
/// </summary>
public sealed record VrHudChannelChip(
    string Id,
    string Name,
    Color AccentColor,
    bool IsTransmit,
    bool IsBroadcast,
    bool IsTemporary);

public sealed record VrHudSpeakerRow(
    string ChannelId,
    string ChannelName,
    string Callsign,
    Color ChannelColor,
    bool IsSelf,
    float TailAlpha,
    bool IsTail,
    float[] WaveformBars);

public sealed record VrHudHintItem(
    string KeysText,
    string ActionLabel,
    bool Highlighted);

public sealed record VrHudState(
    bool Connected,
    bool Transmitting,
    bool EmergencyMuted,
    bool SafeOff,
    string PrevChannelName,
    string CurrentChannelId,
    string CurrentChannelName,
    Color CurrentChannelColor,
    bool CurrentIsBroadcast,
    bool IsTemporaryBorrow,
    string NextChannelName,
    IReadOnlyList<VrHudChannelChip> ListeningChannels,
    IReadOnlyList<VrHudSpeakerRow> Speakers,
    IReadOnlyList<VrHudHintItem> Hints,
    float HintHighlightProgress,
    string HighlightActionCode,
    bool TxConnecting = false,
    bool OpenMic = false,
    IReadOnlyList<VrHudAvatarCard>? Avatars = null,
    IReadOnlyList<VrHudSubtitleLine>? Subtitles = null,
    bool AvatarsFeatureEnabled = true,
    bool SubtitlesFeatureEnabled = true)
{
    public IReadOnlyList<VrHudAvatarCard> AvatarList => Avatars ?? [];
    public IReadOnlyList<VrHudSubtitleLine> SubtitleList => Subtitles ?? [];

    /// <summary>按视觉内容做值比对，避免无变化帧触发多余重绘与 GPU 上传。</summary>
    public bool VisualEquals(VrHudState? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;

        if (Connected != other.Connected
            || Transmitting != other.Transmitting
            || EmergencyMuted != other.EmergencyMuted
            || SafeOff != other.SafeOff
            || CurrentIsBroadcast != other.CurrentIsBroadcast
            || IsTemporaryBorrow != other.IsTemporaryBorrow
            || TxConnecting != other.TxConnecting
            || OpenMic != other.OpenMic
            || AvatarsFeatureEnabled != other.AvatarsFeatureEnabled
            || SubtitlesFeatureEnabled != other.SubtitlesFeatureEnabled
            || CurrentChannelColor.ToArgb() != other.CurrentChannelColor.ToArgb()
            || PrevChannelName != other.PrevChannelName
            || CurrentChannelId != other.CurrentChannelId
            || CurrentChannelName != other.CurrentChannelName
            || NextChannelName != other.NextChannelName
            || HighlightActionCode != other.HighlightActionCode
            || (int)MathF.Round(HintHighlightProgress * 20f) != (int)MathF.Round(other.HintHighlightProgress * 20f))
            return false;

        if (ListeningChannels.Count != other.ListeningChannels.Count) return false;
        for (int i = 0; i < ListeningChannels.Count; i++)
        {
            if (ListeningChannels[i] != other.ListeningChannels[i]) return false;
        }

        if (Hints.Count != other.Hints.Count) return false;
        for (int i = 0; i < Hints.Count; i++)
        {
            if (Hints[i] != other.Hints[i]) return false;
        }

        if (Speakers.Count != other.Speakers.Count) return false;
        for (int i = 0; i < Speakers.Count; i++)
        {
            var a = Speakers[i];
            var b = other.Speakers[i];
            if (a.ChannelId != b.ChannelId
                || a.ChannelName != b.ChannelName
                || a.Callsign != b.Callsign
                || a.IsSelf != b.IsSelf
                || a.IsTail != b.IsTail
                || a.ChannelColor.ToArgb() != b.ChannelColor.ToArgb()
                || (int)MathF.Round(a.TailAlpha * 25f) != (int)MathF.Round(b.TailAlpha * 25f)
                || a.WaveformBars.Length != b.WaveformBars.Length)
                return false;

            for (int j = 0; j < a.WaveformBars.Length; j++)
            {
                if ((int)MathF.Round(a.WaveformBars[j] * 24f) != (int)MathF.Round(b.WaveformBars[j] * 24f))
                    return false;
            }
        }

        var avA = AvatarList;
        var avB = other.AvatarList;
        if (avA.Count != avB.Count) return false;
        for (int i = 0; i < avA.Count; i++)
        {
            var a = avA[i];
            var b = avB[i];
            if (a.SpeakerKey != b.SpeakerKey
                || a.Callsign != b.Callsign
                || a.ChannelId != b.ChannelId
                || a.AvatarHash != b.AvatarHash
                || a.IsSelf != b.IsSelf
                || a.IsSpeaking != b.IsSpeaking
                || a.TargetSlot != b.TargetSlot
                || a.ChannelColor.ToArgb() != b.ChannelColor.ToArgb()
                || (int)MathF.Round(a.VisualSlotPos * 40f) != (int)MathF.Round(b.VisualSlotPos * 40f)
                || (int)MathF.Round(a.Alpha * 30f) != (int)MathF.Round(b.Alpha * 30f)
                || (int)MathF.Round(a.RmsLevel * 24f) != (int)MathF.Round(b.RmsLevel * 24f))
                return false;
        }

        var subA = SubtitleList;
        var subB = other.SubtitleList;
        if (subA.Count != subB.Count) return false;
        for (int i = 0; i < subA.Count; i++)
        {
            var a = subA[i];
            var b = subB[i];
            if (a.UtteranceId != b.UtteranceId
                || a.ChannelName != b.ChannelName
                || a.SenderName != b.SenderName
                || a.Text != b.Text
                || a.IsFinal != b.IsFinal
                || a.ChannelColor.ToArgb() != b.ChannelColor.ToArgb()
                || (int)MathF.Round(a.VisualRowIndex * 40f) != (int)MathF.Round(b.VisualRowIndex * 40f)
                || (int)MathF.Round(a.Alpha * 30f) != (int)MathF.Round(b.Alpha * 30f))
                return false;
        }

        return true;
    }

    public static readonly VrHudState Empty = new(
        Connected: false,
        Transmitting: false,
        EmergencyMuted: false,
        SafeOff: false,
        PrevChannelName: "",
        CurrentChannelId: "",
        CurrentChannelName: "未连接",
        CurrentChannelColor: Color.FromArgb(110, 231, 168),
        CurrentIsBroadcast: false,
        IsTemporaryBorrow: false,
        NextChannelName: "",
        ListeningChannels: [],
        Speakers: [],
        Hints: [],
        HintHighlightProgress: 0f,
        HighlightActionCode: "");

    /// <summary>夜战友好的低刺眼战术频道色板。</summary>
    private static readonly Color[] TacticalPalette =
    [
        Color.FromArgb(104, 224, 158), // 战术绿
        Color.FromArgb(242, 184, 75),  // 琥珀黄
        Color.FromArgb(92, 198, 232),  // 战术青蓝
        Color.FromArgb(236, 134, 92),  // 信号橙
        Color.FromArgb(178, 152, 238), // 淡战术紫
        Color.FromArgb(196, 222, 102), // 橄榄亮绿
    ];

    private static readonly Color BroadcastAccent = Color.FromArgb(244, 178, 66);

    public static Color ResolveChannelColor(
        string channelId,
        bool isBroadcast,
        int orderIndex,
        IReadOnlyDictionary<string, string>? overrides)
    {
        if (overrides != null && overrides.TryGetValue(channelId, out string? hex) && TryParseHexColor(hex, out var custom))
            return custom;
        if (isBroadcast) return BroadcastAccent;
        if (orderIndex >= 0) return TacticalPalette[orderIndex % TacticalPalette.Length];

        uint hash = 2166136261u;
        foreach (char ch in channelId)
        {
            hash ^= ch;
            hash *= 16777619u;
        }
        return TacticalPalette[hash % (uint)TacticalPalette.Length];
    }

    private static bool TryParseHexColor(string? text, out Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string s = text.Trim().TrimStart('#');
        if (s.Length != 6 || !int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb))
            return false;
        color = Color.FromArgb(255, (rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
        return true;
    }

    /// <summary>将 InputBinding[] 格式化为游戏式动态操作提示条目。</summary>
    public static List<VrHudHintItem> BuildHints(
        IEnumerable<InputBinding>? bindings,
        bool mappingEnabled,
        int pttMode,
        Func<string, string> channelNameResolver,
        string highlightAction,
        bool disableRightHand = false)
    {
        var items = new List<VrHudHintItem>();
        if (!mappingEnabled)
        {
            string modeKey = pttMode switch
            {
                0 => "靠近头显",
                1 => "靠近+扳机",
                2 => "扳机",
                3 => "握持",
                _ => "靠近+扳机",
            };
            items.Add(new(modeKey, "发射", highlightAction == "ptt"));
            return items;
        }

        var valid = (bindings ?? []).Where(b => b.Valid && (!disableRightHand || b.Hand != "right")).ToArray();
        void AddFunc(string func, string label)
        {
            var b = valid.FirstOrDefault(x => x.Func == func);
            if (b is null) return;
            items.Add(new(FormatBindingKey(b), label, highlightAction == func));
        }

        AddFunc("ptt", "PTT");
        AddFunc("next", "下一台");
        AddFunc("previous", "上一台");

        foreach (var temp in valid.Where(x => x.Func == "temporary").Take(3))
        {
            string ch = string.IsNullOrEmpty(temp.ChannelId) ? "临时" : channelNameResolver(temp.ChannelId);
            if (ch.Length > 5) ch = ch[..5];
            items.Add(new(FormatBindingKey(temp), "临:" + ch, highlightAction == "temporary"));
        }

        if (items.Count == 0)
            items.Add(new("未绑定", "请在VR页配置按键", false));

        return items;
    }

    public static string FormatBindingKey(InputBinding b)
    {
        string hand = b.Hand == "left" ? "L" : "R";
        var parts = new List<string>(3);
        if (b.Trigger) parts.Add("扳机");
        if (b.Grip) parts.Add("握持");
        if (b.Stick) parts.Add("摇杆");
        return parts.Count == 0 ? $"{hand}·靠近" : $"{hand}·{string.Join('+', parts)}";
    }

    /// <summary>供 --render-hud 无头显预览使用的战术示例数据（支持指定模拟发声人数以验收动态下延）。</summary>
    public static VrHudState DemoFixture(int speakerCount = 3)
    {
        var green = TacticalPalette[0];
        var amber = TacticalPalette[1];
        var cyan = TacticalPalette[2];
        var orange = TacticalPalette[3];
        var speakers = new List<VrHudSpeakerRow>
        {
            new("cmd", "指挥频道", "Kestrel-1 (本机)", amber, true, 1.0f, false, [0.35f, 0.58f, 0.82f, 0.74f, 0.90f, 0.68f, 0.52f, 0.76f]),
            new("pub", "公共频道", "Viper-2", green, false, 1.0f, false, [0.22f, 0.45f, 0.64f, 0.40f, 0.72f, 0.55f, 0.30f, 0.48f]),
            new("log", "后勤辎重", "Mule-6", cyan, false, 0.52f, true, [0.06f, 0.04f, 0.02f, 0.02f, 0.02f, 0.02f, 0.02f, 0.02f]),
        };
        string[] extraNames = ["Hawkeye-3", "Ghost-4", "Hammer-5", "Nomad-7", "Rook-8", "Bishop-9", "Warden-10", "Falcon-11", "Sable-12"];
        (string Id, string Name, Color C)[] extraCh =
        [
            ("cmd", "指挥频道", amber),
            ("pub", "公共频道", green),
            ("log", "后勤辎重", cyan),
            ("air", "空中支援", orange),
        ];
        while (speakers.Count < Math.Max(0, speakerCount))
        {
            int idx = speakers.Count - 3;
            var ch = extraCh[idx % extraCh.Length];
            string call = idx < extraNames.Length ? extraNames[idx] : $"Unit-{speakers.Count + 1}";
            float phase = (idx % 5) * 0.14f;
            speakers.Add(new(ch.Id, ch.Name, call, ch.C, false, 1.0f, false,
                [0.25f + phase, 0.50f, 0.75f - phase * 0.5f, 0.60f, 0.85f - phase, 0.45f + phase, 0.35f, 0.65f]));
        }
        if (speakerCount < speakers.Count)
            speakers.RemoveRange(Math.Max(0, speakerCount), speakers.Count - Math.Max(0, speakerCount));

        var demoAvatars = new List<VrHudAvatarCard>();
        for (int i = 0; i < Math.Min(3, speakers.Count); i++)
        {
            var sp = speakers[i];
            float rms = sp.IsTail ? 0.08f : sp.WaveformBars.Length > 0 ? sp.WaveformBars.Max() : 0.6f;
            demoAvatars.Add(new VrHudAvatarCard(
                SpeakerKey: "demo-" + i,
                UserId: "demo-u-" + i,
                Callsign: sp.Callsign.Replace(" (本机)", ""),
                ChannelId: sp.ChannelId,
                ChannelName: sp.ChannelName,
                ChannelColor: sp.ChannelColor,
                AvatarHash: "",
                IsSelf: sp.IsSelf,
                RmsLevel: rms,
                IsSpeaking: !sp.IsTail,
                TargetSlot: i,
                VisualSlotPos: i,
                Alpha: sp.IsTail ? 0.82f : 1.0f));
        }

        var demoSubtitles = new List<VrHudSubtitleLine>
        {
            new("demo-utt-1", "all", "全体广播", BroadcastAccent, "战区指挥", "全体注意，B2 防线东侧发现敌方装甲排正在机动。", true, 0f, 0.88f),
            new("demo-utt-2", "cmd", "指挥频道", amber, "Kestrel-1", "收到，一排向右翼高地迂回建立交叉火力。", true, 1f, 0.96f),
            new("demo-utt-3", "pub", "公共频道", green, "Viper-2", "二排已就位，反坦克小组锁定目标，请求开火许可。", true, 2f, 1.0f),
            new("demo-utt-4", "log", "后勤辎重", cyan, "Mule-6", "补给车两分钟内抵达集结点，注意清空降落区…", false, 3f, 1.0f),
        };

        return new VrHudState(
            Connected: true,
            Transmitting: true,
            EmergencyMuted: false,
            SafeOff: false,
            PrevChannelName: "公共频道",
            CurrentChannelId: "cmd",
            CurrentChannelName: "指挥频道 · ALPHA",
            CurrentChannelColor: amber,
            CurrentIsBroadcast: false,
            IsTemporaryBorrow: false,
            NextChannelName: "后勤辎重",
            ListeningChannels:
            [
                new("pub", "公共频道", green, false, false, false),
                new("cmd", "指挥频道", amber, true, false, false),
                new("log", "后勤辎重", cyan, false, false, false),
                new("all", "全体广播", BroadcastAccent, false, true, false),
            ],
            Speakers: speakers,
            Hints:
            [
                new("L·扳机", "PTT", true),
                new("L·握持", "下一台", false),
                new("L·摇杆", "上一台", false),
                new("L·扳机+握持", "临:应急", false),
                new("R·摇杆", "临:后勤", false),
            ],
            HintHighlightProgress: 0.85f,
            HighlightActionCode: "ptt",
            Avatars: demoAvatars,
            Subtitles: demoSubtitles,
            AvatarsFeatureEnabled: true,
            SubtitlesFeatureEnabled: true);
    }
}
