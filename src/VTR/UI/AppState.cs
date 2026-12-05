using VTR.Services;

namespace VTR.UI;

public sealed class AppState
{
    public JoinResult? Session;
    public List<ChannelRow> Channels = new();
    // Reuse the existing MembersAsync return type to preserve its public signature.
    public List<ControlClient.Member> Members = new();
    /// <summary>全体用户（含离线），来自 /api/presence，右栏名单与频道树都用它。</summary>
    public List<ControlClient.PresenceUser> Presence = new();
    public List<RoleInfo> Roles = new();
    public AdminSnapshot? Administration;
    public ServerFeatures Features = ServerFeatures.Default;
    public string? TxChannelId;
    public HashSet<string> Listening = new();
    /// <summary>当前在途/排队中的频道意图（select/join/leave）及目标频道，用于在 HTTP/媒体完成前立即展示「连接中/切换中」。</summary>
    public string? PendingOperation;
    public string? PendingChannelId;
    /// <summary>当前发射频道的媒体发布轨道是否已就绪；仅就绪后才视为真正可发射。</summary>
    public bool TxMediaReady;
    public string Status = "未连接";
    public bool Connected, Reconnecting, Busy, SelfMuted;
    public string Error = "";
    public bool HasPendingChannel => !string.IsNullOrEmpty(PendingChannelId);
    public bool IsSwitchingTx => PendingOperation == "select" && !string.IsNullOrEmpty(PendingChannelId);
    public string OwnRole => Session?.User?.Roles is { Length: > 0 } roles ? string.Join(" / ", roles.Select(r => r.Name)) : "无身份";
}
