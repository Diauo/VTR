using System.Drawing;
using VTR.Config;
using VTR.UI;

namespace VTR.Services;

/// <summary>
/// 头显战术 HUD（handle_comms）构建所需的纯数据层输入。
/// 刻意不引用任何桌面 UI 状态对象（ShellState / PrototypeScene / Hit / WinForms），
/// 确保替换整套桌面 UI 时，VR 头显 HUD 的状态组装与渲染链路完全不受影响。
/// </summary>
public readonly record struct VrHudInput(
    AppState App,
    PttState PttState,
    bool IsTransmitting,
    bool EmergencyMuted,
    bool IsTempBorrowed,
    bool IsTempConnecting,
    string? ActiveTempChannelId,
    string? ConfiguredTempChannelId,
    VoiceActivityTracker VoiceActivity,
    IReadOnlyList<InputBinding> Bindings,
    bool MappingEnabled,
    int PttMode,
    string FallbackCallsign,
    VrOverlayConfig OverlayConfig,
    string HighlightActionCode,
    float HighlightProgress,
    bool DisableRightHand = false,
    bool OpenMic = false,
    AvatarSlotManager? AvatarSlots = null,
    SubtitleManager? Subtitles = null,
    ServerFeatures? ServerFeatures = null);

/// <summary>
/// 纯数据层 HUD 快照构建器：只从核心无线电数据（AppState / PTT / 临时借用 / 音频波形 / 键位绑定 / 覆层配置）
/// 组装 <see cref="VrHudState"/>，彻底与桌面 UI 解耦。
/// </summary>
public static class VrHudStateBuilder
{
    public static VrHudState Build(in VrHudInput input, long? nowMs = null)
    {
        var app = input.App;
        var overlayCfg = input.OverlayConfig;
        var colorOverrides = overlayCfg.ChannelColors;

        var channelIndex = new Dictionary<string, int>(app.Channels.Count);
        var channelById = new Dictionary<string, ChannelRow>(app.Channels.Count);
        for (int i = 0; i < app.Channels.Count; i++)
        {
            var ch = app.Channels[i];
            channelIndex[ch.Id] = i;
            channelById[ch.Id] = ch;
        }

        Color ColorFor(string channelId, bool isBroadcast) =>
            VrHudState.ResolveChannelColor(
                channelId,
                isBroadcast,
                channelIndex.GetValueOrDefault(channelId, -1),
                colorOverrides);

        string ResolveChannelName(string id)
        {
            if (string.IsNullOrEmpty(id)) return "";
            return channelById.TryGetValue(id, out var ch) && !string.IsNullOrEmpty(ch.Name) ? ch.Name : id;
        }

        var switchable = app.Channels
            .Where(c => c.Kind != "broadcast" && c.CanEnter && c.CanTransmit && app.Listening.Contains(c.Id))
            .ToArray();

        bool isTemp = input.IsTempBorrowed && !string.IsNullOrEmpty(input.ActiveTempChannelId);
        bool txConnecting = app.Connected && (input.IsTempConnecting || app.IsSwitchingTx
            || (!string.IsNullOrEmpty(app.TxChannelId) && !app.TxMediaReady));

        // 切换中或临时切入时优先展示目标频道名 + 连接中徽章，让用户操作瞬间即见响应，同时明确未就绪前勿开口。
        string txId = isTemp ? (input.ActiveTempChannelId ?? "")
            : app.IsSwitchingTx ? (app.PendingChannelId ?? app.TxChannelId ?? "")
            : (app.TxChannelId ?? "");

        channelById.TryGetValue(txId, out var currentRow);
        bool currentIsBroadcast = currentRow?.Kind == "broadcast";

        string prevName = "";
        string nextName = "";
        if (switchable.Length > 1)
        {
            int idx = Array.FindIndex(switchable, c => c.Id == txId);
            if (idx >= 0)
            {
                prevName = switchable[(idx - 1 + switchable.Length) % switchable.Length].Name;
                nextName = switchable[(idx + 1) % switchable.Length].Name;
            }
            else
            {
                prevName = switchable[^1].Name;
                nextName = switchable[0].Name;
            }
        }

        string currentName = !app.Connected
            ? (app.Reconnecting ? "重连中…" : "未连接")
            : currentRow != null ? currentRow.Name
            : txId.Length > 0 ? txId
            : "无发射目标";

        Color currentColor = txId.Length > 0
            ? ColorFor(txId, currentIsBroadcast)
            : Color.FromArgb(104, 224, 158);

        var listeningChips = new List<VrHudChannelChip>();
        foreach (var ch in app.Channels)
        {
            if (!app.Listening.Contains(ch.Id)) continue;
            bool isBcst = ch.Kind == "broadcast";
            listeningChips.Add(new VrHudChannelChip(
                ch.Id,
                ch.Name,
                ColorFor(ch.Id, isBcst),
                IsTransmit: ch.Id == txId,
                IsBroadcast: isBcst,
                IsTemporary: isTemp && ch.Id == input.ConfiguredTempChannelId));
        }

        var activeWaves = input.VoiceActivity.Snapshot(overlayCfg.Hud.SquelchTailSec, nowMs);
        var speakerRows = new List<VrHudSpeakerRow>(activeWaves.Count);
        var avatarInputs = new List<AvatarSpeakerInput>(activeWaves.Count);
        foreach (var w in activeWaves)
        {
            channelById.TryGetValue(w.ChannelId, out var chRow);
            bool chBcst = chRow?.Kind == "broadcast";
            string chName = chRow?.Name ?? (w.ChannelId.Length > 0 ? w.ChannelId : "频道");
            Color chColor = ColorFor(w.ChannelId, chBcst);
            string callsign = w.IsSelf
                ? ResolveSelfCallsign(app, input.FallbackCallsign)
                : ResolveRemoteCallsign(app, w.Identity);

            speakerRows.Add(new VrHudSpeakerRow(
                w.ChannelId,
                chName,
                callsign,
                chColor,
                w.IsSelf,
                w.TailAlpha,
                w.IsTail,
                w.Bars));

            var (uid, avatarHash) = w.IsSelf
                ? ResolveSelfAvatar(app)
                : ResolveRemoteAvatar(app, w.Identity);
            string speakerKey = !string.IsNullOrEmpty(uid) ? uid : (w.IsSelf ? "__self__" : w.Identity);
            avatarInputs.Add(new AvatarSpeakerInput(
                SpeakerKey: speakerKey,
                UserId: uid,
                Callsign: callsign,
                ChannelId: w.ChannelId,
                ChannelName: chName,
                ChannelColor: chColor,
                AvatarHash: avatarHash,
                IsSelf: w.IsSelf,
                RmsLevel: w.Level,
                IsActivelySpeaking: !w.IsTail));
        }

        var feat = input.ServerFeatures ?? app.Features;
        bool avatarsEffective = feat.AvatarEnabled && overlayCfg.Hud.AvatarsEnabled;
        bool subtitlesEffective = feat.SttActive && overlayCfg.Hud.SubtitlesEnabled;
        long stamp = nowMs ?? Environment.TickCount64;

        IReadOnlyList<VrHudAvatarCard> avatars = avatarsEffective && input.AvatarSlots != null
            ? input.AvatarSlots.UpdateAndSnapshot(avatarInputs, stamp)
            : [];
        IReadOnlyList<VrHudSubtitleLine> subtitles = subtitlesEffective && input.Subtitles != null
            ? input.Subtitles.Snapshot(stamp)
            : [];

        var hints = VrHudState.BuildHints(
            input.Bindings,
            input.MappingEnabled,
            input.PttMode,
            ResolveChannelName,
            input.HighlightActionCode,
            input.DisableRightHand);

        return new VrHudState(
            Connected: app.Connected,
            Transmitting: input.IsTransmitting,
            EmergencyMuted: input.EmergencyMuted,
            SafeOff: input.PttState == PttState.SAFE_OFF,
            PrevChannelName: prevName,
            CurrentChannelId: txId,
            CurrentChannelName: currentName,
            CurrentChannelColor: currentColor,
            CurrentIsBroadcast: currentIsBroadcast,
            IsTemporaryBorrow: isTemp,
            NextChannelName: nextName,
            ListeningChannels: listeningChips,
            Speakers: speakerRows,
            Hints: hints,
            HintHighlightProgress: input.HighlightProgress,
            HighlightActionCode: input.HighlightActionCode,
            TxConnecting: txConnecting,
            OpenMic: input.OpenMic,
            Avatars: avatars,
            Subtitles: subtitles,
            AvatarsFeatureEnabled: avatarsEffective,
            SubtitlesFeatureEnabled: subtitlesEffective);
    }

    private static string ResolveSelfCallsign(AppState app, string fallback)
    {
        if (!string.IsNullOrWhiteSpace(app.Session?.Callsign)) return app.Session!.Callsign;
        if (!string.IsNullOrWhiteSpace(fallback)) return fallback;
        return "本机";
    }

    private static string ResolveRemoteCallsign(AppState app, string identity)
    {
        if (string.IsNullOrEmpty(identity)) return "未知";

        var online = app.Administration?.Online;
        if (online != null)
        {
            foreach (var session in online)
            {
                if (session.Identity == identity && !string.IsNullOrEmpty(session.Callsign))
                    return session.Callsign;
            }
        }

        for (int i = 0; i < app.Members.Count; i++)
        {
            if (app.Members[i].Identity == identity && !string.IsNullOrEmpty(app.Members[i].Name))
                return app.Members[i].Name;
        }

        for (int i = 0; i < app.Presence.Count; i++)
        {
            var user = app.Presence[i];
            if (user.Identities != null && user.Identities.Contains(identity) && !string.IsNullOrEmpty(user.Name))
                return user.Name;
        }

        return identity;
    }

    private static (string UserId, string AvatarHash) ResolveSelfAvatar(AppState app)
    {
        string uid = app.Session?.User?.Id ?? "";
        string hash = app.Session?.User?.AvatarHash ?? "";
        if (string.IsNullOrEmpty(hash) && !string.IsNullOrEmpty(uid))
        {
            for (int i = 0; i < app.Presence.Count; i++)
            {
                if (app.Presence[i].UserId == uid && !string.IsNullOrEmpty(app.Presence[i].AvatarHash))
                {
                    hash = app.Presence[i].AvatarHash;
                    break;
                }
            }
        }
        return (uid, hash);
    }

    private static (string UserId, string AvatarHash) ResolveRemoteAvatar(AppState app, string identity)
    {
        if (string.IsNullOrEmpty(identity)) return ("", "");
        for (int i = 0; i < app.Presence.Count; i++)
        {
            var user = app.Presence[i];
            if (user.Identities != null && user.Identities.Contains(identity))
                return (user.UserId, user.AvatarHash ?? "");
        }
        return ("", "");
    }
}
