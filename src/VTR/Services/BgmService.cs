using System.Net.Http.Json;
using System.Text.Json;
using NAudio.Wave;

namespace VTR.Services;

public sealed record BgmAsset(string Id, string Name, string Hash, long Size);
public sealed record BgmPlayback(string? AssetId, double StartedAt, int OffsetMs, bool Loop, string? By);

/// <summary>
/// 广播频道的播放列表：先下载缓存、再本地播放，按服务器时间同步。
/// 服务器只下发 {assetId, startedAt, offsetMs}，不传音频流。
/// </summary>
public sealed class BgmService : IDisposable
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private static readonly JsonSerializerOptions J = new(JsonSerializerDefaults.Web);

    private WaveOutEvent? _out;
    private AudioFileReader? _reader;
    private string? _playingAsset;
    private double _playingStartedAt;
    private int _playingOffsetMs;
    private bool _ducked;

    public string ApiBase { get; set; } = "";
    public string Sid { get; set; } = "";
    public string ChannelId { get; set; } = "";
    public List<BgmAsset> Assets { get; private set; } = new();
    public BgmPlayback? Playback { get; private set; }
    public int CacheLimitMb { get; private set; } = 200;
    public float Volume { get; set; } = .8f;
    public int OutputDeviceNumber { get; set; } = -1;
    public bool DuckingEnabled { get; set; } = true;
    public void ConfigureOutput(int device) { OutputDeviceNumber = device; StopInternal(); }
    public void UpdateVolume()
    {
        if (_reader != null) _reader.Volume += ((DuckingEnabled && _ducked ? .25f : 1f) * Volume - _reader.Volume) * .18f;
    }
    public bool Playing => _out is not null && _out.PlaybackState == PlaybackState.Playing;

    /// <summary>仅用于界面预览：直接设定播放状态，不发网络请求。</summary>
    public void PlaybackOverride(BgmPlayback pb) { Playback = pb; Changed?.Invoke(); }
    public string? PlayingName => Assets.FirstOrDefault(a => a.Id == _playingAsset)?.Name;

    public event Action<string>? Log;
    public event Action? Changed;

    private static string CacheDir
    {
        get
        {
            var d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VTR", "audio");
            Directory.CreateDirectory(d);
            return d;
        }
    }

    private sealed record ListDto(List<AssetDto> Assets, PbDto? Playback, int CacheLimitMB);
    private sealed record AssetDto(string Id, string Name, string Hash, long Size);
    private sealed record PbDto(string? AssetId, double StartedAt, int OffsetMs, bool Loop, string? By);

    public async Task LoadAsync(string channelId, CancellationToken ct = default)
    {
        ChannelId = channelId;
        try
        {
            using var res = await _http.GetAsync($"{ApiBase}/api/channels/{channelId}/audio?sid={Uri.EscapeDataString(Sid)}", ct);
            if (!res.IsSuccessStatusCode) { Assets = new(); Playback = null; StopInternal(); Changed?.Invoke(); throw new InvalidOperationException("获取广播列表失败：" + res.StatusCode); }
            var d = JsonSerializer.Deserialize<ListDto>(await res.Content.ReadAsStringAsync(ct), J);
            Assets = (d?.Assets ?? new()).Select(a => new BgmAsset(a.Id, a.Name, a.Hash, a.Size)).ToList();
            CacheLimitMb = d?.CacheLimitMB is > 0 ? d.CacheLimitMB : 200;
            var pb = d?.Playback;
            Playback = pb?.AssetId is null ? null : new BgmPlayback(pb.AssetId, pb.StartedAt, pb.OffsetMs, pb.Loop, pb.By);
            Changed?.Invoke();
            await SyncPlaybackAsync(ct);
        }
        catch (Exception ex) { Log?.Invoke("播放列表获取失败：" + ex.Message); }
    }

    /// <summary>按服务器播放状态对齐本地播放（换曲/停止/追帧）。</summary>
    public async Task SyncPlaybackAsync(CancellationToken ct = default)
    {
        var pb = Playback;
        if (pb?.AssetId is null)
        {
            if (_out is not null) { StopInternal(); Changed?.Invoke(); }
            return;
        }

        if (_playingAsset != pb.AssetId)
        {
            var asset = Assets.FirstOrDefault(a => a.Id == pb.AssetId);
            if (asset is null) return;
            var path = await EnsureCachedAsync(asset, ct);
            if (path is null) return;
            StopInternal();
            _reader = new AudioFileReader(path) { Volume = (DuckingEnabled && _ducked ? .25f : 1f) * Volume };
            _out = new WaveOutEvent { DesiredLatency = 200, DeviceNumber = OutputDeviceNumber };
            _out.Init(_reader);
            _out.Play();
            _playingAsset = pb.AssetId;
            _playingStartedAt = pb.StartedAt;
            _playingOffsetMs = pb.OffsetMs;
            SeekToExpected(pb);
            Log?.Invoke($"BGM 开始：{asset.Name}");
            Changed?.Invoke();
            return;
        }

        // 同一首：追帧（偏差 > 300 ms 才纠正，避免频繁抖动）
        if (_reader is not null && Math.Abs(_reader.CurrentTime.TotalSeconds - ExpectedSeconds(pb)) > 0.3)
            SeekToExpected(pb);
    }

    private double ExpectedSeconds(BgmPlayback pb)
    {
        var elapsed = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0 - pb.StartedAt;
        return Math.Max(0, elapsed) + pb.OffsetMs / 1000.0;
    }

    private void SeekToExpected(BgmPlayback pb)
    {
        try
        {
            if (_reader is null) return;
            var pos = ExpectedSeconds(pb);
            if (pos >= _reader.TotalTime.TotalSeconds) { if (pb.Loop) pos %= Math.Max(1, _reader.TotalTime.TotalSeconds); }
            _reader.CurrentTime = TimeSpan.FromSeconds(Math.Clamp(pos, 0, Math.Max(0, _reader.TotalTime.TotalSeconds - 0.1)));
        }
        catch { }
    }

    public void SetDucked(bool ducked)
    {
        _ducked = ducked;
        UpdateVolume();
    }

    public async Task<string?> EnsureCachedAsync(BgmAsset a, CancellationToken ct = default)
    {
        var path = Path.Combine(CacheDir, a.Hash);
        if (File.Exists(path) && new FileInfo(path).Length == a.Size) { File.SetLastAccessTimeUtc(path, DateTime.UtcNow); return path; }
        try
        {
            using var res = await _http.GetAsync($"{ApiBase}/api/audio/{a.Id}?sid={Uri.EscapeDataString(Sid)}", ct);
            if (!res.IsSuccessStatusCode) { Log?.Invoke($"下载失败：{a.Name}"); return null; }
            var bytes = await res.Content.ReadAsByteArrayAsync(ct);
            var tmp = path + ".part";
            await File.WriteAllBytesAsync(tmp, bytes, ct);
            File.Move(tmp, path, true);
            TrimCache();
            return path;
        }
        catch (Exception ex) { Log?.Invoke("下载异常：" + ex.Message); return null; }
    }

    /// <summary>按"最久未访问"淘汰，正在播放的与当前列表里的文件不删。</summary>
    public void TrimCache()
    {
        try
        {
            var files = new DirectoryInfo(CacheDir).GetFiles()
                .Where(f => f.Extension != ".part").OrderBy(f => f.LastAccessTimeUtc).ToList();
            long limit = (long)CacheLimitMb * 1024 * 1024;
            long total = files.Sum(f => f.Length);
            var protectedNames = new HashSet<string>(Assets.Select(a => a.Hash));
            foreach (var f in files)
            {
                if (total <= limit) break;
                if (protectedNames.Contains(f.Name)) continue;
                total -= f.Length;
                try { f.Delete(); } catch { }
            }
        }
        catch { }
    }

    public async Task PlayAsync(BgmAsset asset, bool loop, CancellationToken ct = default)
    {
        var body = new { assetId = asset.Id, loop, offsetMs = 0 };
        using var res = await _http.PostAsJsonAsync($"{ApiBase}/api/channels/{ChannelId}/playback?sid={Uri.EscapeDataString(Sid)}", body, J, ct);
        if (!res.IsSuccessStatusCode) throw new InvalidOperationException("切换 BGM 失败：" + res.StatusCode);
        else await LoadAsync(ChannelId, ct);
    }

    public async Task StopPlaybackAsync(CancellationToken ct = default)
    {
        var body = new { assetId = (string?)null };
        using var res = await _http.PostAsJsonAsync($"{ApiBase}/api/channels/{ChannelId}/playback?sid={Uri.EscapeDataString(Sid)}", body, J, ct);
        if (!res.IsSuccessStatusCode) throw new InvalidOperationException("停止 BGM 失败：" + res.StatusCode);
        await LoadAsync(ChannelId, ct);
    }

    public async Task DeleteAsync(string assetId)
    {
        using var res = await _http.DeleteAsync($"{ApiBase}/api/channels/{ChannelId}/audio/{Uri.EscapeDataString(assetId)}?sid={Uri.EscapeDataString(Sid)}");
        if (!res.IsSuccessStatusCode) throw new InvalidOperationException((int)res.StatusCode is 401 or 403 ? "需要服务器管理员" : "删除曲目失败：" + res.StatusCode);
        await LoadAsync(ChannelId);
    }

    public async Task<bool> UploadAsync(string filePath, CancellationToken ct = default)
    {
        try
        {
            var bytes = await File.ReadAllBytesAsync(filePath, ct);
            var name = Path.GetFileName(filePath);
            var url = $"{ApiBase}/api/channels/{ChannelId}/audio?sid={Uri.EscapeDataString(Sid)}&name={Uri.EscapeDataString(name)}";
            using var content = new ByteArrayContent(bytes);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
            using var res = await _http.PostAsync(url, content, ct);
            if (!res.IsSuccessStatusCode) { throw new InvalidOperationException((int)res.StatusCode is 401 or 403 ? "需要服务器管理员" : "上传失败：" + res.StatusCode); }
            await LoadAsync(ChannelId, ct);
            return true;
        }
        catch (InvalidOperationException ex) when (ex.Message == "需要服务器管理员") { throw; }
        catch (Exception ex) { Log?.Invoke("上传异常：" + ex.Message); return false; }
    }

    private void StopInternal()
    {
        try { _out?.Stop(); _out?.Dispose(); } catch { }
        try { _reader?.Dispose(); } catch { }
        _out = null; _reader = null; _playingAsset = null;
    }

    public void Dispose()
    {
        StopInternal();
        _http.Dispose();
    }
}
