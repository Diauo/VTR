using System.Drawing;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using VTR.Services;
using VTR.UI;

int checks = 0;
void Check(bool condition, string message) { checks++; if (!condition) throw new Exception(message); }
var directory = Path.Combine(Path.GetTempPath(), "vtr-bgm-check-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(directory);
try
{
    double now = 100;
    var api = new Api();
    var players = new List<Player>();
    using var bgm = new BgmService(new HttpClient(api), directory, (path, _) =>
    {
        var output = new Player(path); players.Add(output); return output;
    }, () => now) { ApiBase = "http://test", Sid = "test", ChannelId = "b" };
    var voice = new RoomVoice(); bgm.Subscribe(voice);
    api.State = api.Snapshot(1, "playing", "a", started: 995);
    await bgm.LoadAsync("b");
    Check(bgm.Playing && Math.Abs(players.Single().Position - 5) < .01, "Late join must align to server time despite local clock skew");
    Check(bgm.ServerCacheLimitMb == 7 && bgm.CacheLimitMb == 7 && bgm.IsCached(api.Assets[0]), "Server limit and verified content cache");
    Check(bgm.Assets[0].DurationMs == 120000, "Asset duration roundtrip");
    Check(bgm.Playback?.ByCallsign == "导演", "Playback author callsign");
    var first = players[0]; first.Position = 5.2;
    await bgm.SyncPlaybackAsync(); Check(first.Position == 5.2, "Sub-300 ms jitter must not seek");
    first.Position = 3; await bgm.SyncPlaybackAsync(); Check(first.Position == 5, "Drift above 300 ms must seek");
    bgm.SetLocalPlaybackEnabled(false); Check(first.Disposed && !bgm.Playing, "Local mute releases output");
    api.State = api.Snapshot(2, "paused", "a", offset: 2200);
    await bgm.LoadAsync("b"); Check(players.Count == 1 && bgm.Playback?.Revision == 2, "Local mute must keep synchronizing without output");
    bgm.SetLocalPlaybackEnabled(true); await bgm.SyncPlaybackAsync();
    Check(players.Count == 2 && !bgm.Playing && players[1].Position == 2.2, "Unmute while paused preserves offset");
    // A late HTTP revision must not rewind either playback or the server clock.
    api.State = api.Snapshot(1, "playing", "a", started: -100000) with { ServerTime = 50000 };
    await bgm.LoadAsync("b");
    Check(bgm.Playback?.Revision == 2 && bgm.PositionSeconds == 2.2 && !bgm.Playing, "Reject stale HTTP revision");
    api.State = api.Snapshot(3, "playing", "a", started: 1000, offset: 2200);
    await bgm.LoadAsync("b"); now += 10;
    api.Unavailable = true; await bgm.LoadAsync("b"); await bgm.SyncPlaybackAsync();
    Check(bgm.Offline && bgm.Playing && players.Count == 2 && Math.Abs(players[1].Position - 12.2) < .01, "10 s outage continues current output on remembered server clock");
    api.Unavailable = false; api.ServerTime = 1010;
    api.State = api.Snapshot(4, "playing", "a", started: 1000, offset: 5000);
    await bgm.LoadAsync("b"); Check(!bgm.Offline && players[1].Position == 15, "Reconnect corrects position");
    // Command responses may race a newer data snapshot. Every command also refreshes HTTP state.
    int loads = api.ListRequests;
    await bgm.PauseAsync(); Check(bgm.Playback?.Status == "paused" && !bgm.Playing, "Pause command");
    await bgm.ResumeAsync(); Check(bgm.Playback?.Status == "playing" && bgm.Playing, "Resume command");
    await bgm.StopPlaybackAsync(); Check(bgm.Playback?.Status == "stopped" && !bgm.Playing && players[1].Disposed, "Stop command disposes output");
    await bgm.PlayAsync(api.Assets[0], true); Check(bgm.Playing && bgm.Playback?.Loop == true && api.ListRequests == loads + 4, "All four commands refresh state");
    now += 125; api.Unavailable = true;
    await bgm.SyncPlaybackAsync(); Check(players[^1].Position == 5, "Loop wraps while offline");
    api.Unavailable = false; api.ServerTime = 1135;
    // An old download cannot start after two users have selected newer tracks.
    api.DownloadGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
    api.State = api.Snapshot(20, "playing", "b", started: 1130);
    var loading = bgm.LoadAsync("b");
    await api.DownloadStarted.Task;
    voice.Emit("b", JsonSerializer.SerializeToUtf8Bytes(api.Snapshot(21, "playing", "c", started: 1130), Api.Json));
    api.State = api.Snapshot(21, "playing", "c", started: 1130);
    api.DownloadGate.SetResult(); await loading;
    await bgm.SyncPlaybackAsync();
    Check(bgm.Playback?.Revision == 21 && players[^1].Path == Path.Combine(directory, api.Assets[2].Hash), "New revision wins during old download");
    Check(players.Count(p => !p.Disposed) == 1 && !players.Any(p => p.Path.EndsWith(api.Assets[1].Hash)), "No obsolete track or double output");
    voice.Emit("other", JsonSerializer.SerializeToUtf8Bytes(api.Snapshot(99, "stopped", null), Api.Json));
    voice.Emit("b", JsonSerializer.SerializeToUtf8Bytes(api.Snapshot(19, "stopped", null), Api.Json));
    Check(bgm.Playback?.Revision == 21 && bgm.Playing, "Ignore other-channel and old data snapshots");
    var progress = new ProgressLog(); var bytes = new byte[250000]; new Random(42).NextBytes(bytes);
    using (var stream = new MemoryStream(bytes))
    {
        var uploaded = await bgm.UploadAsync(stream, "现场 音乐.wav", progress);
        Check(uploaded?.Id == "uploaded" && api.Uploaded!.SequenceEqual(bytes), "Upload streams exact raw bytes and selects returned id");
        Check(progress.Values[0] == 0 && progress.Values[^1] == 100 && progress.Values.Any(v => v > 0 && v < 100), "Real byte progress including final success");
    }
    foreach (var status in new[] { 400, 413, 403 })
    {
        api.UploadStatus = status;
        try { using var stream = new MemoryStream(bytes); await bgm.UploadAsync(stream, "tone.wav"); throw new Exception("Expected upload rejection"); }
        catch (InvalidOperationException ex) { Check(ex.Message.Contains(status.ToString()), "Upload exposes HTTP reason " + status); }
    }
    api.UploadStatus = 200;
    // LRU evicts old unlisted files while preserving the full current library and playing file.
    var old = Path.Combine(directory, new string('1', 64)); var newer = Path.Combine(directory, new string('2', 64));
    File.WriteAllBytes(old, new byte[800000]); File.WriteAllBytes(newer, new byte[800000]);
    File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-2)); File.SetLastWriteTimeUtc(newer, DateTime.UtcNow.AddDays(-1));
    bgm.ConfigureCacheLimit(7, 1);
    Check(!File.Exists(old) && File.Exists(newer) && File.Exists(players[^1].Path) && bgm.CacheBytes <= 1024 * 1024, "LRU eviction and immediate local limit");
    BgmCache.Trim(directory, 0);
    Check(bgm.Assets.Where(bgm.IsCached).Any() && File.Exists(players[^1].Path), "Explicit cleanup protects current list and active playback");
    await bgm.DeleteAsync("uploaded"); Check(!bgm.Assets.Any(a => a.Id == "uploaded"), "Delete refreshes library");
    bgm.Dispose(); BgmCache.Trim(directory, 0); Check(Directory.GetFiles(directory).Length == 0, "Disposal releases every protection");

    // Actual production scene: passive receivers see status, members get controls, only admins get asset management.
    var app = new AppState { Connected = true, Channels = [new() { Id = "b", Name = "广播", Kind = "broadcast", CanEnter = true }] };
    app.Session = new("s", "me", "指挥", [], "", 7) { User = new("u", "user", false, []) };
    var ui = new ShellState { Live = app, Page = "broadcast", Selected = "b" };
    List<Hit> Draw(int width = 960, int height = 700, float scale = 1)
    {
        using var scene = new Scene(new Canvas(), new Size(width, height), scale, ui);
        PrototypeScene.Draw(scene, ui);
        foreach (var hit in scene.Hits) Check(hit.Bounds.Right <= scene.Width && hit.Bounds.Bottom <= scene.Height && hit.Bounds.Left >= 0, "Live control bounds");
        for (int i = 0; i < scene.Hits.Count; i++) for (int j = i + 1; j < scene.Hits.Count; j++)
            Check(!scene.Hits[i].Bounds.IntersectsWith(scene.Hits[j].Bounds), "Live overlapping controls");
        return scene.Hits;
    }
    var hits = Draw();
    Check(hits.All(h => h.Action != "bgm" && h.Value is not ("upload" or "delete-track" or "loop")), "Passive listeners have no playback or admin controls");
    app.Listening.Add("b"); hits = Draw();
    Check(hits.Count(h => h.Action == "bgm" && h.Enabled) == 4 && hits.All(h => h.Value is not ("upload" or "delete-track")), "Direct members get four controls without admin rights");
    app.Session = app.Session with { User = new("u", "user", true, []) }; hits = Draw();
    Check(hits.Single(h => h.Value == "upload").Enabled && !hits.Single(h => h.Value == "delete-track").Enabled, "Admin upload and selected-only deletion");
    ui.BgmBusy = true; Check(Draw().Where(h => h.Action == "bgm").All(h => !h.Enabled), "Busy operations gate duplicate clicks"); ui.BgmBusy = false;
    app.Connected = false; Check(Draw().Where(h => h.Action == "bgm").All(h => !h.Enabled), "Offline operations disabled"); app.Connected = true;
    ui.BgmTracks = Enumerable.Range(0, 8).Select(i => new BgmTrackRow(i.ToString(), "音乐 " + i, "00:30", "0.5MB", i % 2 == 0)).ToList();
    ui.BgmScroll = 5; ui.SelectedTrack = "7";
    foreach (var (w, h, scale) in new[] { (960, 700, 1f), (1120, 760, 1f), (1680, 1140, 1.5f) })
        Check(Draw(w, h, scale).Count(h => h.Action == "track") == 3, "Scrollable library retains original row geometry");
    Console.WriteLine($"BGM_CHECK assertions={checks} failures=0");
}
finally { Directory.Delete(directory, true); }

sealed class Player(string path) : IBgmPlayer
{
    public string Path = path;
    public bool Disposed;
    public double Position { get; set; }
    public double Duration => 120;
    public float Volume { get; set; }
    public bool Playing { get; private set; }
    public void Play() => Playing = true;
    public void Pause() => Playing = false;
    public void Dispose() { Disposed = true; Playing = false; }
}
sealed class ProgressLog : IProgress<int>
{
    public readonly List<int> Values = [];
    public void Report(int value) => Values.Add(value);
}
sealed class Api : HttpMessageHandler
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public readonly Dictionary<string, byte[]> Data = new() { ["a"] = [1, 2, 3], ["b"] = [4, 5, 6], ["c"] = [7, 8, 9] };
    public List<BgmAsset> Assets;
    public BgmPlayback State = null!;
    public double ServerTime = 1000;
    public bool Unavailable;
    public int ListRequests, UploadStatus = 200;
    public byte[]? Uploaded;
    public TaskCompletionSource? DownloadGate;
    public TaskCompletionSource DownloadStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Api() => Assets = Data.Select(p => new BgmAsset(p.Key, p.Key + ".wav", Convert.ToHexString(SHA256.HashData(p.Value)).ToLowerInvariant(), p.Value.Length, 120000)).ToList();
    public BgmPlayback Snapshot(long rev, string status, string? id, double? started = null, int offset = 0) =>
        new(id, started, offset, false, "user", "b", rev, status, ServerTime, 120000, "导演");
    HttpResponseMessage Reply(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value, options: Json) };
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        string path = request.RequestUri!.AbsolutePath;
        if (Unavailable) return new(HttpStatusCode.ServiceUnavailable);
        if (path.StartsWith("/api/audio/"))
        {
            string asset = path.Split('/')[3];
            if (asset == "b" && DownloadGate != null) { DownloadStarted.TrySetResult(); await DownloadGate.Task; }
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(Data[asset]) };
        }
        if (path.EndsWith("/playback"))
        {
            if (request.Method == HttpMethod.Post)
            {
                using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct)); var body = json.RootElement;
                var action = body.TryGetProperty("action", out var value) ? value.GetString() : "play";
                State = action switch
                {
                    "pause" => State with { Status = "paused", StartedAt = null },
                    "resume" => State with { Status = "playing", StartedAt = ServerTime },
                    "stop" => State with { Status = "stopped", StartedAt = null, AssetId = null, OffsetMs = 0 },
                    _ => State with { Status = "playing", StartedAt = ServerTime, AssetId = body.GetProperty("assetId").GetString(), Loop = body.GetProperty("loop").GetBoolean(), OffsetMs = 0 }
                };
                State = State with { Revision = State.Revision + 1 };
            }
            return Reply(State with { ServerTime = ServerTime });
        }
        if (request.Method == HttpMethod.Post)
        {
            // Force HttpContent serialization to exercise streaming progress.
            using var buffer = new MemoryStream(); await request.Content!.CopyToAsync(buffer, ct); Uploaded = buffer.ToArray();
            if (UploadStatus != 200) return new((HttpStatusCode)UploadStatus) { Content = JsonContent.Create(new { detail = "拒绝" }) };
            Assets.Add(new("uploaded", "现场 音乐.wav", new string('a', 64), Uploaded.Length, 30000));
            return Reply(new { id = "uploaded" });
        }
        if (request.Method == HttpMethod.Delete) { Assets.RemoveAll(a => a.Id == path.Split('/')[5]); return Reply(new { ok = true }); }
        ListRequests++; return Reply(new { assets = Assets, playback = State with { ServerTime = ServerTime }, cacheLimitMB = 7 });
    }
}
sealed class Canvas : ICanvas
{
    public void Begin(Size size, float scale, Color background) { }
    public void Rectangle(RectangleF bounds, Color? fill, Color? stroke) { }
    public void Ellipse(RectangleF bounds, Color? fill, Color? stroke) { }
    public void Line(PointF a, PointF b, Color color) { }
    public void Text(string text, RectangleF bounds, float size, Color color) { }
}
