using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VTR.Services;

public sealed record ChannelInfo(
    string Id, string Name, string Kind, string Access, int Priority,
    bool CanListen, bool CanTransmit, bool CanManage);

public sealed record TalkTarget(string ChannelId, string Name, bool TalkAllowed, string Token);
public sealed record BindingTarget(string ChannelId, string Name, int Priority, string Token);

public sealed record Recipe(long Version, TalkTarget Talk, List<BindingTarget> Bindings)
{
    public IEnumerable<(string ChannelId, string Name, int Priority, string Token, bool CanPublish)> Rooms()
    {
        yield return (Talk.ChannelId, Talk.Name, 50, Talk.Token, Talk.TalkAllowed);
        foreach (var b in Bindings) yield return (b.ChannelId, b.Name, b.Priority, b.Token, false);
    }
}

public sealed record JoinResult(
    string Sid, string Identity, string Callsign,
    List<ChannelInfo> Channels, string ServerWs, int CacheLimitMb);

/// <summary>VTR 控制服务客户端。所有鉴权/频道/媒体凭证都由服务端决定，本地不做权限判断。</summary>
public sealed class ControlClient : IDisposable
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(12) };
    private static readonly JsonSerializerOptions J = new(JsonSerializerDefaults.Web);

    public string BaseUrl { get; set; } = "http://211.136.195.100:49060";

    public string? Sid { get; private set; }
    public string? Identity { get; private set; }
    public string Callsign { get; private set; } = "";
    public string? ServerWs { get; private set; }
    public int CacheLimitMb { get; private set; } = 200;
    public List<ChannelInfo> Channels { get; private set; } = new();

    public sealed class ApiException(string message) : Exception(message);

    private async Task<T> PostAsync<T>(string path, object body, CancellationToken ct = default)
    {
        using var res = await _http.PostAsJsonAsync(BaseUrl + path, body, J, ct);
        var text = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
            throw new ApiException(ExtractError(text) ?? $"HTTP {(int)res.StatusCode}");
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
        List<ChannelDto> Channels, ServerDto Server);
    private sealed record ChannelDto(string Id, string Name, string Kind, string Access, int Priority,
        Dictionary<string, bool> Permissions);
    private sealed record ServerDto(string Ws, int AudioCacheLimitMb);
    private sealed record RecipeDto(long Version, TalkDto Talk, List<BindDto> Bindings);
    private sealed record TalkDto(string ChannelId, string Name, bool TalkAllowed, string Token);
    private sealed record BindDto(string ChannelId, string Name, int Priority, string Token);

    private static List<ChannelInfo> Map(List<ChannelDto> list) => list.Select(c => new ChannelInfo(
        c.Id, c.Name, c.Kind, c.Access, c.Priority,
        c.Permissions.GetValueOrDefault("listen"),
        c.Permissions.GetValueOrDefault("transmit"),
        c.Permissions.GetValueOrDefault("manage"))).ToList();

    public async Task<JoinResult> JoinAnonAsync(string callsign, CancellationToken ct = default)
        => await JoinAsync(new { mode = "anon", callsign }, ct);

    public async Task<JoinResult> JoinTokenAsync(string token, string callsign, CancellationToken ct = default)
        => await JoinAsync(new { mode = "token", token, callsign }, ct);

    public async Task<JoinResult> JoinAccountAsync(string username, string password, string callsign, CancellationToken ct = default)
        => await JoinAsync(new { mode = "account", username, password, callsign }, ct);

    private async Task<JoinResult> JoinAsync(object payload, CancellationToken ct)
    {
        var d = await PostAsync<JoinDto>("/api/session/join", payload, ct);
        Sid = d.Sid; Identity = d.Identity; Callsign = d.Callsign;
        Channels = Map(d.Channels);
        ServerWs = d.Server.Ws;
        CacheLimitMb = d.Server.AudioCacheLimitMb;
        return new JoinResult(d.Sid, d.Identity, d.Callsign, Channels, ServerWs, CacheLimitMb);
    }

    public async Task<Recipe> SelectChannelAsync(string channelId, CancellationToken ct = default)
    {
        if (Sid is null) throw new ApiException("尚未加入服务器");
        var d = await PostAsync<RecipeDto>("/api/session/select-channel", new { sid = Sid, channel_id = channelId }, ct);
        return new Recipe(d.Version, new TalkTarget(d.Talk.ChannelId, d.Talk.Name, d.Talk.TalkAllowed, d.Talk.Token),
            d.Bindings.Select(b => new BindingTarget(b.ChannelId, b.Name, b.Priority, b.Token)).ToList());
    }

    public async Task<List<ChannelInfo>> RefreshChannelsAsync(CancellationToken ct = default)
    {
        if (Sid is null) return Channels;
        using var res = await _http.GetAsync($"{BaseUrl}/api/channels?sid={Uri.EscapeDataString(Sid)}", ct);
        var text = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode) throw new ApiException(ExtractError(text) ?? "刷新频道失败");
        var d = JsonSerializer.Deserialize<ChannelsDto>(text, J);
        Channels = Map(d?.Channels ?? new());
        return Channels;
    }

    private sealed record ChannelsDto(List<ChannelDto> Channels);

    public sealed record Member(string Identity, string Name, string ChannelId, string ChannelName);

    public async Task<List<Member>> MembersAsync(CancellationToken ct = default)
    {
        if (Sid is null) return new();
        var body = await PostAsync<MembersDto>("/api/session/members", new { sid = Sid }, ct);
        var list = new List<Member>();
        foreach (var (cid, room) in body.Rooms)
            foreach (var m in room.Members)
                list.Add(new Member(m.Identity, m.Name, cid, room.Name));
        return list;
    }

    private sealed record MembersDto(Dictionary<string, RoomDto> Rooms);
    private sealed record RoomDto(string Name, List<MemberDto> Members);
    private sealed record MemberDto(string Identity, string Name);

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
        Sid = null;
    }

    public void Dispose() => _http.Dispose();
}
