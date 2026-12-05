using System.Text.Json.Serialization;

namespace VTR.Services;

public sealed record ChannelPermissions(bool Listen, bool Transmit, bool Manage);

public sealed record ChannelRow
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Kind { get; init; } = "voice";
    public string Access { get; init; } = "public";
    public string Description { get; init; } = "";
    public int Priority { get; init; }
    public int Online { get; init; }
    public int SoftLimit { get; init; }
    public bool CanEnter { get; init; }
    public bool CanTransmit { get; init; }
    public string[] RoleIds { get; init; } = [];
    public string[] Bindings { get; init; } = [];
    public ChannelPermissions Permissions { get; init; } = new(false, false, false);
    public ChannelInfo ToInfo() => new(Id, Name, Kind, Access, Priority, Permissions.Listen, CanTransmit, Permissions.Manage)
    { CanEnter = CanEnter, RoleIds = RoleIds, Online = Online, SoftLimit = SoftLimit, Description = Description };
}

public sealed record RoleInfo
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    [JsonPropertyName("is_admin")] public bool IsAdmin { get; init; }
    public string[] Members { get; init; } = [];
    public string[] Channels { get; init; } = [];
}

public sealed record ServerFeatures
{
    public bool AvatarEnabled { get; init; } = true;
    public bool SttEnabled { get; init; } = true;
    public bool SttReady { get; init; }
    public bool SttActive { get; init; }
    public string SttStatus { get; init; } = "model_missing";
    public string SttDetail { get; init; } = "";
    public int SttMaxChannel { get; init; } = 4;
    public int SttMaxGlobal { get; init; } = 8;

    public static readonly ServerFeatures Default = new();
}

public sealed record SubtitlePacket(
    string UtteranceId,
    string ChannelId,
    string ChannelName,
    string ChannelColor,
    string SenderId,
    string SenderName,
    string Text,
    bool IsFinal);

public sealed record SessionUser(string Id, string Name, bool IsAdmin, RoleInfo[] Roles)
{
    /// <summary>temp = 指纹领取的临时账号（30 天滚动）；permanent = 已转正。</summary>
    public string Kind { get; init; } = "permanent";
    public string AvatarHash { get; init; } = "";
}

public sealed record AdminUser(string Id, string Name, string Status)
{
    public string AvatarHash { get; init; } = "";
}
public sealed record AdminSession(string Identity, string Callsign)
{
    [JsonPropertyName("user_id")] public string? UserId { get; init; }
    public string[] Channels { get; init; } = [];
    public bool Muted { get; init; }
}
public sealed record AdminSnapshot(AdminUser[] Users, AdminSession[] Online)
{
    public ServerFeatures? Features { get; init; }
}
