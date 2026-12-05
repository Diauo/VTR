using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VTR.Services;

public sealed record ChannelInfo(
    string Id, string Name, string Kind, string Access, int Priority,
    bool CanListen, bool CanTransmit, bool CanManage)
{
    public bool CanEnter { get; init; }
    public string[] RoleIds { get; init; } = [];
    public int Online { get; init; }
    public int SoftLimit { get; init; }
    public string Description { get; init; } = "";
}

public sealed record TalkTarget(string ChannelId, string Name, bool TalkAllowed, string Token);
public sealed record BindingTarget(string ChannelId, string Name, int Priority, string Token, bool PrewarmPublish = false);

public sealed record Recipe(long Version, TalkTarget? Talk, List<BindingTarget> Bindings,
    List<BindingTarget>? Listen = null, List<string>? Channels = null, string? TxChannelId = null)
{
    public IEnumerable<(string ChannelId, string Name, int Priority, string Token, bool CanPublish)> Rooms()
    {
        if (Talk != null) yield return (Talk.ChannelId, Talk.Name, 50, Talk.Token, Talk.TalkAllowed);
        foreach (var b in Bindings.Concat(Listen ?? new()).DistinctBy(b => b.ChannelId).Where(b => b.ChannelId != Talk?.ChannelId)) yield return (b.ChannelId, b.Name, b.Priority, b.Token, false);
    }

    /// <summary>
    /// 供 RoomVoice 使用的媒体房间规格：区分「可预发布轨道 (CanPublish)」与「当前唯一发射目标 (IsActiveTx)」。
    /// 兼容旧服务端（无 prewarmPublish 字段时默认 false，退化为仅 talk 可发布）。
    /// </summary>
    public IEnumerable<(string ChannelId, string Name, int Priority, string Token, bool CanPublish, bool IsActiveTx)> MediaRooms()
    {
        if (Talk != null) yield return (Talk.ChannelId, Talk.Name, 50, Talk.Token, Talk.TalkAllowed, Talk.TalkAllowed);
        var seen = new HashSet<string>();
        if (Talk != null) seen.Add(Talk.ChannelId);
        foreach (var l in Listen ?? [])
        {
            if (seen.Add(l.ChannelId))
                yield return (l.ChannelId, l.Name, l.Priority, l.Token, l.PrewarmPublish, false);
        }
        foreach (var b in Bindings)
        {
            if (seen.Add(b.ChannelId))
                yield return (b.ChannelId, b.Name, b.Priority, b.Token, false, false);
        }
    }
}

public sealed record JoinResult(
    string Sid, string Identity, string Callsign,
    List<ChannelInfo> Channels, string ServerWs, int CacheLimitMb)
{
    public SessionUser? User { get; init; }
    public string? DeviceToken { get; init; }        // 临时身份令牌（30 天滚动），转正后变永久
    public double? TokenExpiresAt { get; init; }
    public ServerFeatures? Features { get; init; }
}

/// <summary>VTR 控制服务客户端。所有鉴权/频道/媒体凭证都由服务端决定，本地不做权限判断。</summary>
public sealed class ControlClient : IDisposable
{
    private readonly HttpClient _http;
    public ControlClient(HttpMessageHandler? handler = null)
        => _http = handler == null ? new HttpClient { Timeout = TimeSpan.FromSeconds(12) } : new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12) };
    private static readonly JsonSerializerOptions J = new(JsonSerializerDefaults.Web);

    private string _baseUrl = "http://211.136.195.100:49060";
    private string? _adminSid;
    public string BaseUrl
    {
        get => _baseUrl;
        set { if (_baseUrl != value) { _adminSid = null; IsAdmin = false; } _baseUrl = value; }
    }

    public string? Sid { get; private set; }
    public string? Identity { get; private set; }
    public string Callsign { get; private set; } = "";
    public string? ServerWs { get; private set; }
    public int CacheLimitMb { get; private set; } = 200;
    public List<ChannelInfo> Channels { get; private set; } = new();

    public sealed class ApiException : Exception
    {
        public int? StatusCode { get; }
        public ApiException(string message) : base(message) { }
        public ApiException(string message, int statusCode) : base(message) => StatusCode = statusCode;
    }

    private void AttachAdminHeader(HttpRequestMessage req)
    {
        if (_adminSid is { Length: > 0 } adminSid)
            req.Headers.TryAddWithoutValidation("x-vtr-admin", adminSid);
    }

    private async Task<T> PostAsync<T>(string path, object body, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, BaseUrl + path) { Content = JsonContent.Create(body, options: J) };
        AttachAdminHeader(req);
        using var res = await _http.SendAsync(req, ct);
        var text = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
            throw new ApiException(path.StartsWith("/api/admin/") && (int)res.StatusCode is 401 or 403 ? "需要服务器管理员" : ExtractError(text) ?? $"HTTP {(int)res.StatusCode}", (int)res.StatusCode);
        return JsonSerializer.Deserialize<T>(text, J) ?? throw new ApiException("空响应");
    }

    private static string? ExtractError(string text)
    {
        try
        {
            using var d = JsonDocument.Parse(text);
            if (d.RootElement.TryGetProperty("detail", out var v)) return v.ToString();
        }
        catch { }
        return string.IsNullOrWhiteSpace(text) ? null : text[..Math.Min(text.Length, 120)];
    }

    private sealed record JoinDto(string Sid, string Identity, string Callsign,
        List<ChannelDto> Channels, ServerDto Server, SessionUser? User,
        string? Token, double? TokenExpiresAt, ServerFeatures? Features = null);
    public sealed record AuthModes(bool Anon, bool Token, bool Account);
    public sealed record ServerInfo(bool Ok, string Name, AuthModes AuthModes, int AudioCacheLimitMB, string Version);
    public async Task<ServerInfo> ServerInfoAsync(CancellationToken ct = default)
        => await GetAsync<ServerInfo>("/api/server/info", ct);
    private sealed record ChannelDto(string Id, string Name, string Kind, string Access, int Priority,
        Dictionary<string, bool>? Permissions, bool? CanEnter, bool? CanTransmit, string[]? RoleIds, int Online, int SoftLimit, string? Description,
        string[]? Bindings);
    private sealed record ServerDto(string Ws, int AudioCacheLimitMb);
    private sealed record RecipeDto(long Version, TalkDto? Talk, List<BindDto> Bindings, List<BindDto>? Listen, List<string>? Channels, string? TxChannelId);
    private sealed record TalkDto(string ChannelId, string Name, bool TalkAllowed, string Token);
    private sealed record BindDto(string ChannelId, string Name, int Priority, string Token, bool PrewarmPublish = false);

    private static ChannelRow Row(ChannelDto c) => new()
    {
        Id = c.Id, Name = c.Name, Kind = c.Kind, Access = c.Access, Priority = c.Priority,
        Permissions = new(c.Permissions?.GetValueOrDefault("listen") == true,
            c.Permissions?.GetValueOrDefault("transmit") == true, c.Permissions?.GetValueOrDefault("manage") == true),
        CanEnter = c.CanEnter ?? c.Permissions?.GetValueOrDefault("listen") == true,
        CanTransmit = c.CanTransmit ?? c.Permissions?.GetValueOrDefault("transmit") == true,
        RoleIds = c.RoleIds ?? [], Bindings = c.Bindings ?? [], Online = c.Online, SoftLimit = c.SoftLimit, Description = c.Description ?? ""
    };
    private static List<ChannelInfo> Map(List<ChannelDto> list) => list.Select(c => Row(c).ToInfo()).ToList();

    private async Task<T> GetAsync<T>(string path, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, BaseUrl + path);
        AttachAdminHeader(req);
        using var res = await _http.SendAsync(req, ct);
        var text = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode) throw new ApiException(ExtractError(text) ?? $"HTTP {(int)res.StatusCode}", (int)res.StatusCode);
        return JsonSerializer.Deserialize<T>(text, J) ?? throw new ApiException("空响应");
    }

    public async Task<List<ChannelRow>> ChannelsAsync(CancellationToken ct = default)
    {
        if (Sid is null) return [];
        var result = await GetAsync<ChannelsDto>("/api/channels?sid=" + Uri.EscapeDataString(Sid), ct);
        Channels = Map(result.Channels);
        return result.Channels.Select(Row).ToList();
    }

    public Task<RoleInfo[]> RolesAsync(CancellationToken ct = default) => GetAsync<RoleInfo[]>("/api/roles", ct);
    public Task<AdminSnapshot> AdminSnapshotAsync(CancellationToken ct = default)
        => GetAsync<AdminSnapshot>("/api/admin/state", ct);

    private sealed record AdminFeaturesResp(bool Ok, ServerFeatures Features);
    public async Task<ServerFeatures> SaveAdminFeaturesAsync(
        bool? avatarEnabled = null,
        bool? sttEnabled = null,
        int? sttMaxChannel = null,
        int? sttMaxGlobal = null,
        CancellationToken ct = default)
    {
        var body = new Dictionary<string, object?>();
        if (avatarEnabled.HasValue) body["avatar_enabled"] = avatarEnabled.Value;
        if (sttEnabled.HasValue) body["stt_enabled"] = sttEnabled.Value;
        if (sttMaxChannel.HasValue) body["stt_max_channel"] = Math.Clamp(sttMaxChannel.Value, 1, 16);
        if (sttMaxGlobal.HasValue) body["stt_max_global"] = Math.Clamp(sttMaxGlobal.Value, 1, 32);
        var resp = await PostAsync<AdminFeaturesResp>("/api/admin/features", body, ct);
        return resp.Features ?? ServerFeatures.Default;
    }

    private sealed record AvatarUploadResp(bool Ok, string UserId, string AvatarHash);
    public async Task<string> UploadAvatarAsync(byte[] imageBytes, CancellationToken ct = default)
    {
        if (Sid is null) throw new ApiException("尚未加入服务器");
        using var req = new HttpRequestMessage(HttpMethod.Post, BaseUrl + "/api/avatar?sid=" + Uri.EscapeDataString(Sid))
        {
            Content = new ByteArrayContent(imageBytes),
        };
        req.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
        AttachAdminHeader(req);
        using var res = await _http.SendAsync(req, ct);
        var text = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
            throw new ApiException(ExtractError(text) ?? $"HTTP {(int)res.StatusCode}", (int)res.StatusCode);
        var resp = JsonSerializer.Deserialize<AvatarUploadResp>(text, J) ?? throw new ApiException("空响应");
        return resp.AvatarHash ?? "";
    }

    public async Task DeleteAvatarAsync(CancellationToken ct = default)
    {
        if (Sid is null) throw new ApiException("尚未加入服务器");
        await SendAdminAsync(HttpMethod.Delete, "/api/avatar?sid=" + Uri.EscapeDataString(Sid), ct: ct);
    }

    public async Task<byte[]?> DownloadAvatarAsync(string hash, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(hash)) return null;
        string q = Sid is { Length: > 0 } ? "?sid=" + Uri.EscapeDataString(Sid) : "";
        using var req = new HttpRequestMessage(HttpMethod.Get, BaseUrl + "/api/avatars/" + Uri.EscapeDataString(hash) + q);
        using var res = await _http.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode) return null;
        return await res.Content.ReadAsByteArrayAsync(ct);
    }

    public async Task<bool> SaveRoleAsync(string? id, object body, CancellationToken ct = default)
    {
        var role = await PostAsync<RoleInfo>("/api/roles" + (id == null ? "" : "/" + Uri.EscapeDataString(id)), body, ct);
        // The create endpoint accepts metadata only; channel assignments use the update endpoint.
        var payload = JsonSerializer.SerializeToElement(body, J);
        if (id == null && payload.TryGetProperty("channels", out var channels) && channels.GetArrayLength() > 0)
            await PostAsync<RoleInfo>("/api/roles/" + Uri.EscapeDataString(role.Id), new { channels }, ct);
        return true;
    }
    public async Task<bool> DeleteRoleAsync(string id, CancellationToken ct = default)
    { await SendAdminAsync(HttpMethod.Delete, "/api/roles/" + Uri.EscapeDataString(id), ct: ct); return true; }
    public async Task<bool> GrantRoleAsync(string roleId, string[] userIds, CancellationToken ct = default)
    { await PostAsync<RoleInfo>("/api/roles/" + Uri.EscapeDataString(roleId) + "/members", new { user_ids = userIds }, ct); return true; }
    public async Task<bool> RevokeRoleAsync(string roleId, string[] userIds, CancellationToken ct = default)
    { await SendAdminAsync(HttpMethod.Delete, "/api/roles/" + Uri.EscapeDataString(roleId) + "/members", new { user_ids = userIds }, ct); return true; }

    async Task SendAdminAsync(HttpMethod method, string path, object? body = null, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(method, BaseUrl + path);
        AttachAdminHeader(request);
        if (body != null) request.Content = JsonContent.Create(body, options: J);
        using var response = await _http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw new ApiException(ExtractError(await response.Content.ReadAsStringAsync(ct)) ?? $"HTTP {(int)response.StatusCode}", (int)response.StatusCode);
    }
    /// <summary>临时账号转正：保留 user_id 与全部角色，可继续用本会话。</summary>
    public async Task<bool> PromoteAsync(string username, string password, CancellationToken ct = default)
    {
        if (Sid is null) throw new ApiException("尚未加入服务器");
        await PostAsync<JsonElement>("/api/account/promote", new { sid = Sid, username, password }, ct);
        return true;
    }

    /// <summary>正式账号改密码（校验当前密码）。</summary>
    public async Task<bool> ChangePasswordAsync(string oldPassword, string newPassword, CancellationToken ct = default)
    {
        if (Sid is null) throw new ApiException("尚未加入服务器");
        await PostAsync<JsonElement>("/api/account/password", new { sid = Sid, old_password = oldPassword, new_password = newPassword }, ct);
        return true;
    }

    public Task<RoleInfo[]> SessionRolesAsync(CancellationToken ct = default)
        => GetAsync<RoleInfo[]>("/api/session/roles?sid=" + Uri.EscapeDataString(Sid ?? ""), ct);

    public async Task<JoinResult> JoinAnonAsync(string callsign, CancellationToken ct = default)
    {
        var (mac, hwid) = VTR.Config.DeviceIdentity.Describe();
        return await JoinAsync(new { mode = "anon", callsign, device = mac, hwid }, ct);
    }

    public async Task<JoinResult> JoinTokenAsync(string token, string callsign, CancellationToken ct = default)
    {
        var (mac, hwid) = VTR.Config.DeviceIdentity.Describe();
        return await JoinAsync(new { mode = "token", token, callsign, device = mac, hwid }, ct);
    }

    public async Task<JoinResult> JoinAccountAsync(string username, string password, string callsign, CancellationToken ct = default)
    {
        var (mac, hwid) = VTR.Config.DeviceIdentity.Describe();
        return await JoinAsync(new { mode = "account", username, password, callsign, device = mac, hwid }, ct);
    }

    private async Task<JoinResult> JoinAsync(object payload, CancellationToken ct)
    {
        var d = await PostAsync<JoinDto>("/api/session/join", payload, ct);
        IsAdmin = d.User?.IsAdmin == true;
        _adminSid = d.Sid;
        Sid = d.Sid; Identity = d.Identity; Callsign = d.Callsign;
        Channels = Map(d.Channels);
        ServerWs = d.Server.Ws;
        CacheLimitMb = d.Server.AudioCacheLimitMb;
        return new JoinResult(d.Sid, d.Identity, d.Callsign, Channels, ServerWs, CacheLimitMb)
        { User = d.User, DeviceToken = d.Token, TokenExpiresAt = d.TokenExpiresAt, Features = d.Features };
    }

    public Task<Recipe> SelectChannelAsync(string channelId, CancellationToken ct = default)
        => ChangeChannelAsync("select-channel", channelId, ct);
    public Task<Recipe> JoinChannelAsync(string channelId, CancellationToken ct = default)
        => ChangeChannelAsync("join-channel", channelId, ct);
    public Task<Recipe> LeaveChannelAsync(string channelId, CancellationToken ct = default)
        => ChangeChannelAsync("leave-channel", channelId, ct);
    private async Task<Recipe> ChangeChannelAsync(string operation, string channelId, CancellationToken ct)
    {
        if (Sid is null) throw new ApiException("尚未加入服务器");
        var d = await PostAsync<RecipeDto>("/api/session/" + operation, new { sid = Sid, channel_id = channelId, prewarm = true }, ct);
        return MapRecipe(d);
    }
    public async Task<Recipe> RecipeAsync(CancellationToken ct = default)
    {
        if (Sid == null) throw new ApiException("尚未加入服务器");
        var d = await GetAsync<RecipeDto>($"/api/session/recipe?sid={Uri.EscapeDataString(Sid)}&prewarm=1", ct);
        return MapRecipe(d);
    }
    static Recipe MapRecipe(RecipeDto d) => new Recipe(d.Version, d.Talk == null ? null : new(d.Talk.ChannelId, d.Talk.Name, d.Talk.TalkAllowed, d.Talk.Token),
            d.Bindings.Select(b => new BindingTarget(b.ChannelId, b.Name, b.Priority, b.Token, false)).ToList(),
            d.Listen?.Select(b => new BindingTarget(b.ChannelId, b.Name, b.Priority, b.Token, b.PrewarmPublish)).ToList(), d.Channels, d.TxChannelId);
    public sealed record SessionChannel(string Id, string Name, string Kind, string Role, bool Muted, bool TalkAllowed);
    public sealed record SessionState(string? TxChannelId, List<SessionChannel> Channels, bool Muted = false, long Version = 0, ServerFeatures? Features = null);
    public async Task<SessionState> SessionChannelsAsync(CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{BaseUrl}/api/session/channels?sid={Uri.EscapeDataString(Sid ?? "")}");
        AttachAdminHeader(req);
        using var res = await _http.SendAsync(req, ct);
        var text = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
            throw new ApiException(ExtractError(text) ?? ((int)res.StatusCode == 401 ? "会话已失效，请重新连接" : $"HTTP {(int)res.StatusCode}"), (int)res.StatusCode);
        return JsonSerializer.Deserialize<SessionState>(text, J) ?? new(null, new());
    }
    public bool IsAdmin { get; private set; }
    public async Task SaveChannelAsync(string? id, object body, CancellationToken ct = default)
    {
        await SendAdminAsync(id == null ? HttpMethod.Post : HttpMethod.Patch,
            "/api/admin/channels" + (id == null ? "" : "/" + Uri.EscapeDataString(id)), body, ct);
    }
    public async Task DeleteChannelAsync(string id, CancellationToken ct = default)
    {
        await SendAdminAsync(HttpMethod.Delete, "/api/admin/channels/" + Uri.EscapeDataString(id), ct: ct);
    }

    public async Task<List<ChannelInfo>> RefreshChannelsAsync(CancellationToken ct = default)
    {
        if (Sid is null) return Channels;
        using var res = await _http.GetAsync($"{BaseUrl}/api/channels?sid={Uri.EscapeDataString(Sid)}", ct);
        var text = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode) throw new ApiException(ExtractError(text) ?? "刷新频道失败", (int)res.StatusCode);
        var d = JsonSerializer.Deserialize<ChannelsDto>(text, J);
        Channels = Map(d?.Channels ?? new());
        return Channels;
    }

    private sealed record ChannelsDto(List<ChannelDto> Channels);

    public sealed record Member(string Identity, string Name, string ChannelId, string ChannelName)
    {
        public bool Muted { get; init; }
        public bool Online { get; init; } = true;
        public string[] RoleIds { get; init; } = [];
        public string UserId { get; init; } = "";
    }

    /// <summary>软件层在线名单：一个账号一行，不读 LiveKit 参与者。</summary>
    public sealed record PresenceUser(string UserId, string Name, string Kind, bool Online, int Sessions,
        List<string> Channels, string? TxChannelId, List<string> Identities, string State, RoleInfo[] Roles, string AvatarHash = "");

    public async Task<List<PresenceUser>> PresenceAsync(CancellationToken ct = default)
    {
        if (Sid is null) return new();
        var body = await GetAsync<PresenceDto>("/api/presence?sid=" + Uri.EscapeDataString(Sid), ct);
        return body.Users.Select(u => new PresenceUser(u.UserId, u.Name, u.Kind, u.Online, u.Sessions,
            u.Channels ?? new(), u.TxChannelId, u.Identities ?? new(), u.State, u.Roles ?? [], u.AvatarHash ?? "")).ToList();
    }

    public async Task<List<Member>> MembersAsync(CancellationToken ct = default)
        => MembersFromPresence(await PresenceAsync(ct));

    /// <summary>在线名单从 presence 派生：只取在线且有媒体身份的人，一个账号一行。</summary>
    public static List<Member> MembersFromPresence(IEnumerable<PresenceUser> presence, Func<string, string>? channelName = null)
    {
        var users = presence.ToList();
        var list = new List<Member>();
        foreach (var u in users.Where(x => x.Online && x.Identities.Count > 0))
        {
            var cid = u.Channels.FirstOrDefault() ?? "";
            var name = channelName?.Invoke(cid) ?? "";
            list.Add(new Member(u.Identities[0], u.Name, cid, name)
            {
                Muted = u.State == "muted",
                Online = true,
                UserId = u.UserId,
                RoleIds = u.Roles.Select(r => r.Id).ToArray()
            });
        }
        return list;
    }

    private sealed record PresenceDto(List<PresenceDtoUser> Users);
    private sealed record PresenceDtoUser(string UserId, string Name, string Kind, bool Online, int Sessions,
        List<string>? Channels, string? TxChannelId, List<string>? Identities, string State, RoleInfo[]? Roles, string? AvatarHash = null);

    public async Task ReorderChannelsAsync(string kind, string[] ids, CancellationToken ct = default)
    {
        if (Sid is null) throw new ApiException("尚未加入服务器");
        await PostAsync<JsonElement>("/api/admin/channel-order", new { sid = Sid, kind, ids }, ct);
    }

    public async Task KickAsync(string identity, int hours = 24, string reason = "", CancellationToken ct = default)
    {
        if (Sid is null) throw new ApiException("尚未加入服务器");
        await PostAsync<JsonElement>("/api/admin/kick",
            new { sid = Sid, target = identity, reason, hours }, ct);
    }

    public async Task MuteAsync(string identity, string channelId, bool muted, CancellationToken ct = default)
    {
        if (Sid is null) throw new ApiException("尚未加入服务器");
        await PostAsync<JsonElement>("/api/admin/mute",
            new { sid = Sid, target = identity, channel_id = channelId, muted }, ct);
    }

    public async Task MoveAsync(string identity, string toChannel, CancellationToken ct = default)
    {
        if (Sid is null) throw new ApiException("尚未加入服务器");
        await PostAsync<JsonElement>("/api/admin/move",
            new { sid = Sid, target = identity, to_channel = toChannel }, ct);
    }

    public async Task LeaveAsync(CancellationToken ct = default)
    {
        if (Sid is null) return;
        try { await PostAsync<JsonElement>("/api/session/leave", new { sid = Sid }, ct); } catch { }
        IsAdmin = false; _adminSid = null;
        Sid = null; Identity = null; Channels.Clear(); Callsign = "";
    }

    public void Dispose() => _http.Dispose();
}
