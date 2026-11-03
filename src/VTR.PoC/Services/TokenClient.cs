using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace VTR.Services;

/// <summary>
/// 向 VTR 鉴权服务换一张短期 LiveKit Token。
/// 客户端不再保存 token —— 每次连接现取，过期问题从根上消失。
/// </summary>
public static class TokenClient
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };

    public sealed record Result(string? Token, string? Error, string? Url);

    /// <summary>查房间里已经在线的人：连接前用来发现"呼号撞了"。</summary>
    public static async Task<(List<string>? Members, string? Error)> ListMembersAsync(
        string apiBase, string room, string key)
    {
        try
        {
            string body = JsonSerializer.Serialize(new { room, key });
            using var content = new StringContent(body, Encoding.UTF8, "application/json");
            using var resp = await Http.PostAsync(apiBase.TrimEnd('/') + "/api/room", content);
            string text = await resp.Content.ReadAsStringAsync();
            if (!resp.IsSuccessStatusCode) return (null, text);

            using var doc = JsonDocument.Parse(text);
            var list = new List<string>();
            if (doc.RootElement.TryGetProperty("participants", out var arr))
            {
                foreach (var p in arr.EnumerateArray())
                {
                    if (p.TryGetProperty("identity", out var id) && id.GetString() is { Length: > 0 } s)
                        list.Add(s);
                }
            }
            return (list, null);
        }
        catch (Exception ex)
        {
            return (null, ex.Message);
        }
    }

    public static async Task<Result> FetchAsync(string apiBase, string room, string identity, string key)
    {
        try
        {
            string body = JsonSerializer.Serialize(new { room, identity, key });
            using var content = new StringContent(body, Encoding.UTF8, "application/json");
            using var resp = await Http.PostAsync(apiBase.TrimEnd('/') + "/api/token", content);
            string text = await resp.Content.ReadAsStringAsync();

            if (!resp.IsSuccessStatusCode)
            {
                string err = text;
                try
                {
                    using var doc = JsonDocument.Parse(text);
                    if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? text;
                }
                catch { }
                return new Result(null, $"鉴权失败（{(int)resp.StatusCode}）：{err}", null);
            }

            using var ok = JsonDocument.Parse(text);
            var token = ok.RootElement.TryGetProperty("token", out var t) ? t.GetString() : null;
            if (string.IsNullOrEmpty(token)) return new Result(null, "鉴权服务没有返回 token", null);

            var url = ok.RootElement.TryGetProperty("url", out var u) ? u.GetString() : null;
            return new Result(token, null, url);
        }
        catch (Exception ex)
        {
            return new Result(null, "鉴权服务连不上：" + ex.Message, null);
        }
    }
}
