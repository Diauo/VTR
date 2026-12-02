using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace VTR.Services;

public sealed record BgmAsset(string Id, string Name, string Hash, long Size, int? DurationMs = null);
public sealed record BgmPlayback(string? AssetId, double? StartedAt, int OffsetMs, bool Loop, string? By, string ChannelId = "", long Revision = 0, string Status = "playing", double ServerTime = 0, int? DurationMs = null, string? ByCallsign = null);

/// <summary>One broadcast's authoritative state, content-addressed cache and local output.</summary>
public sealed class BgmService : IDisposable
{
    readonly HttpClient http;
    readonly bool ownsHttp;
    readonly string cacheDir;
    readonly Func<string, int, IBgmPlayer> createPlayer;
    readonly Func<double> clock;
    static readonly JsonSerializerOptions J = new(JsonSerializerDefaults.Web);
    readonly SemaphoreSlim sync = new(1, 1), loading = new(1, 1);
    readonly HashSet<string> listedHashes = new(StringComparer.OrdinalIgnoreCase);
    IBgmPlayer? player;
    string? playingAsset, playingHash;
    string? failedAssetKey;
    int failAttempts;
    long retryNotBeforeTick;
    bool disposed, ducked, localPlaybackEnabled = true;
    int generation;
    double serverOffset;
    RoomVoice? voice;
    SynchronizationContext? context = SynchronizationContext.Current;
    int? localCacheLimit;
    string channelId = "";

    public BgmService(HttpClient? http = null, string? cacheDirectory = null,
        Func<string, int, IBgmPlayer>? playerFactory = null, Func<double>? clock = null)
    {
        ownsHttp = http == null;
        this.http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
        cacheDir = cacheDirectory ?? DefaultCacheDirectory;
        Directory.CreateDirectory(cacheDir);
        createPlayer = playerFactory ?? ((path, device) => new BgmPlayer(path, device));
        this.clock = clock ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0);
    }
    static string DefaultCacheDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VTR", "audio");
    public string ApiBase { get; set; } = "";
    public string Sid { get; set; } = "";
    public string ChannelId
    {
        get => channelId;
        set
        {
            if (channelId == value) return;
            channelId = value; generation++; Playback = null; ReplaceAssets([]); StopInternal();
        }
    }
    public List<BgmAsset> Assets { get; private set; } = [];
    public BgmPlayback? Playback { get; private set; }
    public int ServerCacheLimitMb { get; private set; } = 200;
    public int CacheLimitMb => localCacheLimit ?? ServerCacheLimitMb;
    public long CacheBytes { get; private set; }
    public string? CacheLimitReason { get; private set; }
    public bool Offline { get; private set; }
    public float Volume { get; set; } = .8f;
    public float DuckGain { get; set; } = .25118864f;
    public int OutputDeviceNumber { get; set; } = -1;
    public bool DuckingEnabled { get; set; } = true;
    public bool Playing => player?.Playing == true;
    public string? PlayingName => Assets.FirstOrDefault(a => a.Id == playingAsset)?.Name;
    public double PositionSeconds => Playback is { } pb ? ExpectedSeconds(pb) : 0;
    public double DurationSeconds => Playback?.DurationMs / 1000.0 ?? player?.Duration ?? 0;
    public event Action<string>? Log;
    public event Action? Changed;

    public void ConfigureOutput(int device) { if (OutputDeviceNumber == device) return; OutputDeviceNumber = device; ClearRetryBackoff(); StopInternal(); }
    void ClearRetryBackoff() { failedAssetKey = null; failAttempts = 0; retryNotBeforeTick = 0; }
    public void ConfigureCacheLimit(int serverLimitMb, int? localLimitMb = null)
    {
        ServerCacheLimitMb = Math.Max(1, serverLimitMb);
        localCacheLimit = localLimitMb.HasValue ? Math.Max(1, localLimitMb.Value) : null;
        TrimCache();
    }
    public void UpdateVolume()
    {
        if (player != null) player.Volume += ((DuckingEnabled && ducked ? DuckGain : 1f) * Volume - player.Volume) * .18f;
    }
    public void SetDucked(bool value) { ducked = value; UpdateVolume(); }
    public void SetLocalPlaybackEnabled(bool enabled)
    {
        localPlaybackEnabled = enabled;
        if (!enabled) StopInternal();
    }
    public void PlaybackOverride(BgmPlayback pb) { Playback = pb; Changed?.Invoke(); }
    public bool IsCached(BgmAsset asset)
    {
        if (!BgmCache.ValidHash(asset.Hash)) return false;
        try { var file = new FileInfo(Path.Combine(cacheDir, asset.Hash)); return file.Exists && file.Length == asset.Size; }
        catch (IOException) { return false; }
    }
    public void Subscribe(RoomVoice roomVoice)
    {
        if (voice != null) voice.DataReceived -= OnData;
        context = SynchronizationContext.Current ?? context;
        voice = roomVoice; voice.DataReceived += OnData;
    }
    void OnData(string id, string topic, byte[] data)
    {
        if (disposed || topic != "vtr.bgm.state" || id != ChannelId) return;
        async void Apply(object? _)
        {
            try
            {
                var pb = JsonSerializer.Deserialize<BgmPlayback>(data, J);
                if (pb == null || !ApplySnapshot(pb)) return;
                if (pb.AssetId != null && !Assets.Any(a => a.Id == pb.AssetId)) await LoadAsync(id);
                else await SyncPlaybackAsync();
            }
            catch (Exception ex) { Log?.Invoke("BGM 数据消息：" + ex.Message); }
        }
        // 无同步上下文时也异步派发，绝不在 RoomVoice.gate 锁内直接执行网络/播放停止逻辑。
        if (context != null) context.Post(Apply, null); else _ = Task.Run(() => Apply(null));
    }
    bool ApplySnapshot(BgmPlayback pb, double? requestStarted = null)
    {
        if (disposed || pb.ChannelId != ChannelId || Playback != null && pb.Revision < Playback.Revision) return false;
        // HTTP samples refresh the clock on equal revisions; delayed data messages never rewind it.
        if (pb.ServerTime > 0 && (requestStarted.HasValue || Playback == null || pb.Revision > Playback.Revision))
            serverOffset = pb.ServerTime - (requestStarted.HasValue ? (requestStarted.Value + clock()) / 2 : clock());
        if (Playback != null && pb.Revision == Playback.Revision) return false;
        ClearRetryBackoff();
        Playback = pb; Changed?.Invoke(); return true;
    }
    void ReplaceAssets(List<BgmAsset> assets)
    {
        var hashes = assets.Select(a => a.Hash).Where(BgmCache.ValidHash).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var hash in hashes.Except(listedHashes)) BgmCache.Protect(hash);
        foreach (var hash in listedHashes.Except(hashes)) BgmCache.Release(hash);
        listedHashes.Clear(); listedHashes.UnionWith(hashes); Assets = assets;
    }
    sealed record ListDto(List<BgmAsset> Assets, BgmPlayback? Playback, int CacheLimitMB);
    public async Task LoadAsync(string id, CancellationToken ct = default)
    {
        if (disposed) return;
        ChannelId = id;
        var version = generation;
        await loading.WaitAsync(ct);
        try
        {
            if (disposed || version != generation) return;
            double sent = clock();
            using var res = await http.GetAsync($"{ApiBase}/api/channels/{id}/audio?sid={Uri.EscapeDataString(Sid)}", ct);
            res.EnsureSuccessStatusCode();
            var list = await res.Content.ReadFromJsonAsync<ListDto>(J, ct) ?? throw new InvalidDataException("曲库响应为空");
            if (disposed || version != generation) return;
            ReplaceAssets(list.Assets);
            ServerCacheLimitMb = list.CacheLimitMB > 0 ? list.CacheLimitMB : ServerCacheLimitMb;
            if (list.Playback != null) ApplySnapshot(list.Playback, sent);
            sent = clock();
            using var state = await http.GetAsync($"{ApiBase}/api/channels/{id}/playback?sid={Uri.EscapeDataString(Sid)}", ct);
            state.EnsureSuccessStatusCode();
            var pb = await state.Content.ReadFromJsonAsync<BgmPlayback>(J, ct);
            if (disposed || version != generation) return;
            if (pb != null) ApplySnapshot(pb, sent);
            Offline = false; TrimCache(); Changed?.Invoke();
            await SyncPlaybackAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            if (disposed || version != generation) return;
            // Loss of the control connection preserves output and the last clock sample.
            Offline = true;
            if (ex is HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound })
            { Playback = null; ReplaceAssets([]); StopInternal(); }
            Log?.Invoke("播放列表获取失败：" + ex.Message); Changed?.Invoke();
        }
        finally { loading.Release(); }
    }
    public async Task SyncPlaybackAsync(CancellationToken ct = default)
    {
        if (disposed) return;
        await sync.WaitAsync(ct);
        try
        {
            while (!disposed && localPlaybackEnabled)
            {
                var pb = Playback;
                if (pb?.AssetId == null || pb.Status == "stopped") { StopInternal(); return; }
                if (playingAsset != pb.AssetId)
                {
                    // Stop the old track before downloading its replacement: never two outputs, never an obsolete song.
                    StopInternal();
                    var asset = Assets.FirstOrDefault(a => a.Id == pb.AssetId);
                    if (asset == null) return;
                    // 失败退避：避免 404/解码失败/校验失败时被 100ms 定时器打成 10Hz 无限重试风暴。
                    string failKey = $"{asset.Id}|{OutputDeviceNumber}|{pb.Revision}";
                    long nowTick = Environment.TickCount64;
                    if (failedAssetKey == failKey && nowTick < retryNotBeforeTick) return;

                    // 先于 EnsureCachedAsync 加引用保护，封堵下载完成到打开文件之间的缓存淘汰窗口。
                    bool pinned = BgmCache.ValidHash(asset.Hash);
                    if (pinned) BgmCache.Protect(asset.Hash);
                    string? path;
                    try { path = await EnsureCachedAsync(asset, ct); }
                    catch { if (pinned) BgmCache.Release(asset.Hash); throw; }

                    if (disposed || !localPlaybackEnabled) { if (pinned) BgmCache.Release(asset.Hash); return; }
                    if (!ReferenceEquals(pb, Playback)) { if (pinned) BgmCache.Release(asset.Hash); continue; }
                    if (path == null)
                    {
                        if (pinned) BgmCache.Release(asset.Hash);
                        RecordRetryFailure(failKey);
                        return;
                    }
                    playingHash = pinned ? asset.Hash : null;
                    try
                    {
                        player = createPlayer(path, OutputDeviceNumber); playingAsset = asset.Id;
                        player.Volume = (DuckingEnabled && ducked ? DuckGain : 1f) * Volume;
                        ClearRetryBackoff();
                    }
                    catch
                    {
                        StopInternal();
                        RecordRetryFailure(failKey);
                        throw;
                    }
                }
                AlignPlayback(pb);
                return;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { Log?.Invoke("BGM 播放失败：" + ex.Message); }
        finally { sync.Release(); }
    }
    void RecordRetryFailure(string key)
    {
        if (failedAssetKey != key) { failedAssetKey = key; failAttempts = 0; }
        int[] backoffMs = [1000, 2000, 4000, 8000, 15000];
        retryNotBeforeTick = Environment.TickCount64 + backoffMs[Math.Min(failAttempts++, backoffMs.Length - 1)];
    }
    // Runs independently of HTTP refresh/downloads, including while a request waits for its timeout.
    public void TickPlayback()
    {
        if (disposed || !localPlaybackEnabled) return;
        try
        {
            if (Playback?.AssetId == null || Playback.Status == "stopped") StopInternal();
            else if (playingAsset == Playback.AssetId) AlignPlayback(Playback);
        }
        catch (Exception ex) { StopInternal(); Log?.Invoke("BGM 播放失败：" + ex.Message); }
    }
    void AlignPlayback(BgmPlayback pb)
    {
        if (player == null) return;
        double expected = ExpectedSeconds(pb);
        if (!pb.Loop && expected >= player.Duration)
        {
            if (player.Playing) player.Pause();
            return;
        }
        if (pb.Loop && player.Duration > 0 && expected >= player.Duration)
            expected %= player.Duration;
        if (Math.Abs(player.Position - expected) > .3) player.Position = Math.Clamp(expected, 0, player.Duration);
        if (pb.Status == "paused") { if (player.Playing) player.Pause(); }
        else if (!player.Playing) player.Play();
    }
    double ExpectedSeconds(BgmPlayback pb) => BgmTiming.Position(clock() + serverOffset, pb.StartedAt, pb.OffsetMs,
        pb.Status == "playing", pb.Loop, pb.DurationMs ?? (player != null && playingAsset == pb.AssetId ? (int)(player.Duration * 1000) : null));

    public async Task<string?> EnsureCachedAsync(BgmAsset asset, CancellationToken ct = default)
    {
        if (!BgmCache.ValidHash(asset.Hash)) { Log?.Invoke("下载失败：无效 SHA-256"); return null; }
        string path = Path.Combine(cacheDir, asset.Hash), tmp = path + "." + Guid.NewGuid().ToString("N") + ".part";
        BgmCache.Protect(asset.Hash);
        try
        {
            if (File.Exists(path))
            {
                if (await Task.Run(() => BgmCache.Verify(path, asset.Hash, asset.Size), ct))
                { File.SetLastWriteTimeUtc(path, DateTime.UtcNow); return path; }
                File.Delete(path);
            }
            using var res = await http.GetAsync($"{ApiBase}/api/audio/{Uri.EscapeDataString(asset.Id)}?sid={Uri.EscapeDataString(Sid)}", HttpCompletionOption.ResponseHeadersRead, ct);
            res.EnsureSuccessStatusCode();
            await using (var file = File.Create(tmp)) await res.Content.CopyToAsync(file, ct);
            if (!await Task.Run(() => BgmCache.Verify(tmp, asset.Hash, asset.Size), ct))
                throw new InvalidDataException("SHA-256 / 大小校验失败：" + asset.Name);
            File.Move(tmp, path, true); File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
            Changed?.Invoke(); return path;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { Log?.Invoke("BGM 下载失败：" + ex.Message); return null; }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { }
            BgmCache.Release(asset.Hash); TrimCache();
        }
    }
    public static void ClearUnusedCache()
    {
        Directory.CreateDirectory(DefaultCacheDirectory); BgmCache.Trim(DefaultCacheDirectory, 0);
    }
    public void TrimCache()
    {
        try { (CacheBytes, CacheLimitReason) = BgmCache.Trim(cacheDir, (long)CacheLimitMb * 1024 * 1024); }
        catch (Exception ex) { Log?.Invoke("缓存清理失败：" + ex.Message); }
    }
    public Task PlayAsync(BgmAsset asset, bool loop, CancellationToken ct = default) =>
        CommandAsync(new { assetId = asset.Id, loop, offsetMs = 0 }, ct);
    public Task StopPlaybackAsync(CancellationToken ct = default) => CommandAsync(new { action = "stop" }, ct);
    public Task PauseAsync(CancellationToken ct = default) => CommandAsync(new { action = "pause" }, ct);
    public Task ResumeAsync(CancellationToken ct = default) => CommandAsync(new { action = "resume" }, ct);
    public Task SetLoopAsync(bool loop, CancellationToken ct = default) => CommandAsync(new { action = "set-loop", loop }, ct);

    /// <summary>拖动进度条：offsetMs 是绝对位置，播放中会重置计时基准，暂停中只移动光标。</summary>
    public Task SeekAsync(int offsetMs, CancellationToken ct = default) => CommandAsync(new { action = "seek", offsetMs }, ct);
    async Task CommandAsync(object body, CancellationToken ct)
    {
        string id = ChannelId; int version = generation;
        using var res = await http.PostAsJsonAsync($"{ApiBase}/api/channels/{id}/playback?sid={Uri.EscapeDataString(Sid)}", body, J, ct);
        if (disposed || generation != version) return;
        if (res.IsSuccessStatusCode || res.StatusCode == HttpStatusCode.Conflict)
        {
            var pb = await res.Content.ReadFromJsonAsync<BgmPlayback>(J, ct);
            if (disposed || generation != version) return;
            if (pb != null) ApplySnapshot(pb);
            await SyncPlaybackAsync(ct);
            if (!disposed && generation == version) await LoadAsync(id, ct);
        }
        if (!res.IsSuccessStatusCode) throw await FailureAsync(res, "BGM 控制失败", ct);
    }
    public async Task DeleteAsync(string assetId, CancellationToken ct = default)
    {
        string id = ChannelId; int version = generation;
        using var res = await http.DeleteAsync($"{ApiBase}/api/channels/{id}/audio/{Uri.EscapeDataString(assetId)}?sid={Uri.EscapeDataString(Sid)}", ct);
        if (!res.IsSuccessStatusCode) throw await FailureAsync(res, "删除失败", ct);
        if (!disposed && generation == version) await LoadAsync(id, ct);
    }
    public async Task<BgmAsset?> UploadAsync(Stream stream, string fileName, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        string id = ChannelId; int version = generation;
        using var content = new UploadContent(stream, progress);
        using var res = await http.PostAsync($"{ApiBase}/api/channels/{id}/audio?sid={Uri.EscapeDataString(Sid)}&name={Uri.EscapeDataString(Path.GetFileName(fileName))}", content, ct);
        if (!res.IsSuccessStatusCode) throw await FailureAsync(res, "上传失败", ct);
        var result = await res.Content.ReadFromJsonAsync<UploadDto>(J, ct);
        if (disposed || generation != version) return null;
        await LoadAsync(id, ct); progress?.Report(100);
        return Assets.FirstOrDefault(a => a.Id == result?.Id);
    }
    sealed record UploadDto(string Id);
    public async Task<bool> UploadAsync(string filePath, CancellationToken ct = default)
    {
        await using var stream = File.OpenRead(filePath);
        await UploadAsync(stream, Path.GetFileName(filePath), ct: ct); return true;
    }
    static async Task<Exception> FailureAsync(HttpResponseMessage response, string operation, CancellationToken ct)
    {
        string reason = (int)response.StatusCode switch
        {
            400 => "格式不支持或文件无效", 413 => "文件过大", 401 or 403 => "无权限，需要 BGM 管理员", 409 => "播放状态已变化，请重试", _ => response.ReasonPhrase ?? "网络错误"
        };
        try
        {
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            if (json.RootElement.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.String)
                reason += "：" + detail.GetString();
        }
        catch (JsonException) { }
        return new InvalidOperationException($"{operation}（{(int)response.StatusCode}）：{reason}");
    }
    sealed class UploadContent : HttpContent
    {
        readonly Stream source;
        readonly IProgress<int>? progress;
        readonly long? length;
        public UploadContent(Stream stream, IProgress<int>? progress)
        {
            source = stream; this.progress = progress;
            length = stream.CanSeek ? stream.Length - stream.Position : null;
            Headers.ContentType = new("application/octet-stream");
        }
        protected override bool TryComputeLength(out long value) { value = length ?? 0; return length.HasValue; }
        protected override Task SerializeToStreamAsync(Stream target, TransportContext? context) => CopyAsync(target, CancellationToken.None);
        protected override Task SerializeToStreamAsync(Stream target, TransportContext? context, CancellationToken ct) => CopyAsync(target, ct);
        async Task CopyAsync(Stream target, CancellationToken ct)
        {
            byte[] buffer = new byte[81920]; long sent = 0; int last = -1;
            progress?.Report(0);
            int count;
            while ((count = await source.ReadAsync(buffer, ct)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, count), ct); sent += count;
                int percent = length is > 0 ? (int)Math.Min(99, sent * 100 / length.Value) : 0;
                if (percent != last) { last = percent; progress?.Report(percent); }
            }
        }
    }
    void StopInternal()
    {
        try { player?.Dispose(); } catch { }
        player = null; playingAsset = null;
        if (playingHash != null) { BgmCache.Release(playingHash); playingHash = null; }
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true; generation++;
        if (voice != null) voice.DataReceived -= OnData;
        StopInternal(); ReplaceAssets([]); TrimCache();
        if (ownsHttp) http.Dispose();
    }
}
