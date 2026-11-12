using System.Net.Http.Json;
using System.Text.Json;
using NAudio.Wave;

namespace VTR.Services;

public sealed record BgmAsset(string Id, string Name, string Hash, long Size);
public sealed record BgmPlayback(string? AssetId, double? StartedAt, int OffsetMs, bool Loop, string? By, string ChannelId = "", long Revision = 0, string Status = "playing", double ServerTime = 0, int? DurationMs = null);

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
    private string? _playingHash;
    public float DuckGain { get; set; } = 0.25118864f; // -12 dB
    public long CacheBytes { get; private set; }
    public string? CacheLimitReason { get; private set; }
    private bool _disposed;
    private int _generation;
    private double _serverOffset;
    private readonly SemaphoreSlim _sync = new(1, 1);
    private RoomVoice? _voice;
    private SynchronizationContext? _context = SynchronizationContext.Current;
    public void Subscribe(RoomVoice voice)
    {
        if (_voice != null) _voice.DataReceived -= OnData;
        _context = SynchronizationContext.Current ?? _context;
        _voice = voice;
        voice.DataReceived += OnData;
    }
    private void OnData(string channelId, string topic, byte[] data)
    {
        if (_disposed || topic != "vtr.bgm.state" || channelId != ChannelId) return;
        async void Apply(object? _)
        {
            try
            {
                var pb = JsonSerializer.Deserialize<BgmPlayback>(data, J);
                if (_disposed || ChannelId != channelId || pb == null || pb.ChannelId != channelId) return;
                ApplySnapshot(pb);
                if (pb.AssetId != null && !Assets.Any(a => a.Id == pb.AssetId)) await LoadAsync(channelId);
                else await SyncPlaybackAsync();
            }
            catch (Exception ex) { Log?.Invoke("BGM 数据消息：" + ex.Message); }
        }
        if (_context != null) _context.Post(Apply, null); else Apply(null);
    }
    private void ApplySnapshot(BgmPlayback pb)
    {
        if (_disposed || pb.ChannelId != ChannelId || Playback != null && pb.Revision <= Playback.Revision) return;
        _serverOffset = pb.ServerTime - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
        Playback = pb;
        Changed?.Invoke();
    }
    private bool _ducked;

    public string ApiBase { get; set; } = "";
    public string Sid { get; set; } = "";
    private string _channelId = "";
    public string ChannelId
    {
        get => _channelId;
        set { if (_channelId == value) return; _channelId = value; _generation++; Playback = null; StopInternal(); }
    }
    public List<BgmAsset> Assets { get; private set; } = new();
    public BgmPlayback? Playback { get; private set; }
    public int CacheLimitMb { get; private set; } = 200;
    public float Volume { get; set; } = .8f;
    public int OutputDeviceNumber { get; set; } = -1;
    public bool DuckingEnabled { get; set; } = true;
    public void ConfigureOutput(int device) { OutputDeviceNumber = device; StopInternal(); }
    public void UpdateVolume()
    {
        if (_reader != null) _reader.Volume += ((DuckingEnabled && _ducked ? DuckGain : 1f) * Volume - _reader.Volume) * .18f;
    }
    private bool _localPlaybackEnabled = true;
    // Asset browsing outside a received broadcast must not start local playback.
    public void SetLocalPlaybackEnabled(bool enabled)
    {
        _localPlaybackEnabled = enabled;
        if (!enabled) StopInternal();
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

    private sealed record ListDto(List<AssetDto> Assets, BgmPlayback? Playback, int CacheLimitMB);
    private sealed record AssetDto(string Id, string Name, string Hash, long Size);

    public async Task LoadAsync(string channelId, CancellationToken ct = default)
    {
        if (_disposed) return;
        ChannelId = channelId;
        var generation = _generation;
        try
        {
            using var res = await _http.GetAsync($"{ApiBase}/api/channels/{channelId}/audio?sid={Uri.EscapeDataString(Sid)}", ct);
            if (_disposed || generation != _generation) return;
            if (!res.IsSuccessStatusCode) { Assets = new(); Playback = null; StopInternal(); Changed?.Invoke(); throw new InvalidOperationException("获取广播列表失败：" + res.StatusCode); }
            var d = JsonSerializer.Deserialize<ListDto>(await res.Content.ReadAsStringAsync(ct), J);
            if (_disposed || generation != _generation) return;
            Assets = (d?.Assets ?? new()).Select(a => new BgmAsset(a.Id, a.Name, a.Hash, a.Size)).ToList();
            CacheLimitMb = d?.CacheLimitMB is > 0 ? d.CacheLimitMB : 200;
            using var state = await _http.GetAsync($"{ApiBase}/api/channels/{channelId}/playback?sid={Uri.EscapeDataString(Sid)}", ct);
            state.EnsureSuccessStatusCode();
            var pb = await state.Content.ReadFromJsonAsync<BgmPlayback>(J, ct);
            if (_disposed || generation != _generation) return;
            if (pb != null)
            {
                // HTTP refreshes the clock even when the revision has not changed.
                _serverOffset = pb.ServerTime - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
                ApplySnapshot(pb);
            }
            Changed?.Invoke();
            await SyncPlaybackAsync(ct);
        }
        catch (Exception ex) { Log?.Invoke("播放列表获取失败：" + ex.Message); }
    }

    /// <summary>按服务器播放状态对齐本地播放（换曲/停止/追帧）。</summary>
    public async Task SyncPlaybackAsync(CancellationToken ct = default)
    {
        if (_disposed || !_localPlaybackEnabled) return;
        if (!await _sync.WaitAsync(0, ct)) return;
        try
        {
            var pb = Playback;
            if (pb?.AssetId is null || pb.Status == "stopped")
            {
                if (_out is not null) { StopInternal(); Changed?.Invoke(); }
                return;
            }

            if (_playingAsset != pb.AssetId)
            {
                var asset = Assets.FirstOrDefault(a => a.Id == pb.AssetId);
                if (asset is null) return;
                BgmCache.Protect(asset.Hash);
                try
                {
                    var path = await EnsureCachedAsync(asset, ct);
                    if (path is null) return;
                    if (_disposed || !_localPlaybackEnabled || !ReferenceEquals(pb, Playback)) return;
                    StopInternal();
                    _reader = new AudioFileReader(path) { Volume = (DuckingEnabled && _ducked ? DuckGain : 1f) * Volume };
                    _out = new WaveOutEvent { DesiredLatency = 200, DeviceNumber = OutputDeviceNumber };
                    _out.Init(_reader);
                    _playingAsset = pb.AssetId;
                    _playingHash = asset.Hash;
                    BgmCache.Protect(asset.Hash);
                    SeekToExpected(pb);
                    if (pb.Status == "playing") _out.Play();
                    Log?.Invoke($"BGM 开始：{asset.Name}");
                    Changed?.Invoke();
                    return;
                }
                finally { BgmCache.Release(asset.Hash); TrimCache(); }
            }

            if (!pb.Loop && pb.DurationMs.HasValue && ExpectedSeconds(pb) * 1000 >= pb.DurationMs.Value)
            { _out?.Stop(); return; }
            if (pb.Status == "paused") _out?.Pause();
            else if (_out?.PlaybackState != PlaybackState.Playing) _out?.Play();
            // 同一首：追帧（偏差 > 300 ms 才纠正，避免频繁抖动）
            if (_reader is not null && Math.Abs(_reader.CurrentTime.TotalSeconds - ExpectedSeconds(pb)) > 0.3)
                SeekToExpected(pb);
        }
        finally { _sync.Release(); }
    }

    private double ExpectedSeconds(BgmPlayback pb)
    {
        return BgmTiming.Position(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0 + _serverOffset,
            pb.StartedAt, pb.OffsetMs, pb.Status == "playing", pb.Loop, pb.DurationMs);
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
        if (!BgmCache.ValidHash(a.Hash)) { Log?.Invoke("下载失败：无效 SHA-256"); return null; }
        var path = Path.Combine(CacheDir, a.Hash);
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".part";
        BgmCache.Protect(a.Hash);
        try
        {
            if (File.Exists(path))
            {
                if (BgmCache.Verify(path, a.Hash, a.Size)) { File.SetLastWriteTimeUtc(path, DateTime.UtcNow); return path; }
                File.Delete(path);
            }
            using var res = await _http.GetAsync($"{ApiBase}/api/audio/{a.Id}?sid={Uri.EscapeDataString(Sid)}", ct);
            res.EnsureSuccessStatusCode();
            var bytes = await res.Content.ReadAsByteArrayAsync(ct);
            await File.WriteAllBytesAsync(tmp, bytes, ct);
            if (!BgmCache.Verify(tmp, a.Hash, a.Size))
                throw new InvalidDataException("SHA-256 / 大小校验失败：" + a.Name);
            File.Move(tmp, path, true);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
            return path;
        }
        catch (Exception ex) { Log?.Invoke("下载异常：" + ex.Message); return null; }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            TrimCache();
            BgmCache.Release(a.Hash);
        }
    }

    /// <summary>Only active playback and new-playback downloads are protected.</summary>
    // Explicit UI cleanup preserves the shared cache's active playback/download protections.
    public static void ClearUnusedCache() => BgmCache.Trim(CacheDir, 0);

    public void TrimCache()
    {
        try
        {
            (CacheBytes, CacheLimitReason) = BgmCache.Trim(CacheDir, (long)CacheLimitMb * 1024 * 1024);
            if (CacheLimitReason != null)
                Log?.Invoke($"缓存占用 {CacheBytes} bytes / 上限 {CacheLimitMb} MiB：{CacheLimitReason}");
        }
        catch (Exception ex) { Log?.Invoke("缓存清理失败：" + ex.Message); }
    }

    public async Task PlayAsync(BgmAsset asset, bool loop, CancellationToken ct = default)
    {
        var body = new { assetId = asset.Id, loop, offsetMs = 0 };
        using var res = await _http.PostAsJsonAsync($"{ApiBase}/api/channels/{ChannelId}/playback?sid={Uri.EscapeDataString(Sid)}", body, J, ct);
        if (!res.IsSuccessStatusCode) throw new InvalidOperationException("切换 BGM 失败：" + res.StatusCode);
        else await LoadAsync(ChannelId, ct);
    }

    public Task StopPlaybackAsync(CancellationToken ct = default) => CommandAsync("stop", ct: ct);
    public Task PauseAsync(CancellationToken ct = default) => CommandAsync("pause", ct: ct);
    public Task ResumeAsync(CancellationToken ct = default) => CommandAsync("resume", ct: ct);
    public Task SetLoopAsync(bool loop, CancellationToken ct = default) => CommandAsync("set-loop", loop, ct);
    private async Task CommandAsync(string action, bool loop = false, CancellationToken ct = default)
    {
        using var res = await _http.PostAsJsonAsync($"{ApiBase}/api/channels/{ChannelId}/playback?sid={Uri.EscapeDataString(Sid)}", new { action, loop }, J, ct);
        if (res.IsSuccessStatusCode || res.StatusCode == System.Net.HttpStatusCode.Conflict)
        {
            var pb = await res.Content.ReadFromJsonAsync<BgmPlayback>(J, ct);
            if (pb != null) ApplySnapshot(pb);
            await SyncPlaybackAsync(ct);
        }
        if (!res.IsSuccessStatusCode) throw new InvalidOperationException("BGM 控制失败：" + res.StatusCode);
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
        if (_playingHash != null) { BgmCache.Release(_playingHash); _playingHash = null; TrimCache(); }
    }

    public void Dispose()
    {
        _disposed = true;
        if (_voice != null) _voice.DataReceived -= OnData;
        StopInternal();
        _http.Dispose();
    }
}
