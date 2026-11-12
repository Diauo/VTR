using VTR.Services;

namespace VTR.UI;

public sealed class AppState
{
    public JoinResult? Session;
    public List<ChannelRow> Channels = new();
    // Reuse the existing MembersAsync return type to preserve its public signature.
    public List<ControlClient.Member> Members = new();
    public List<RoleInfo> Roles = new();
    public AdminSnapshot? Administration;
    public string? TxChannelId;
    public HashSet<string> Listening = new();
    public string Status = "未连接";
    public bool Connected, Reconnecting, Busy, SelfMuted;
    public string Error = "";
    public string OwnRole => Session?.User?.Roles is { Length: > 0 } roles ? string.Join(" / ", roles.Select(r => r.Name)) : "无身份";
}
