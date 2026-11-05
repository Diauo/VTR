// 多 Room 尖峰验证探针（P1）。
// 用法: RoomSpike <ws-url> <tokens.json> <pub|sub> [秒数]
//   pub: 每个 token 各进一个 Room，各发布一条 440Hz 音轨（验证"一人多房同时发布"）
//   sub: 每个 token 各进一个 Room，全部订阅（验证"一人多房同时接收" + 增量内存）
// 输出：每 2 秒一行采样，结束打印 SUMMARY_JSON。
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using LiveKit.Rtc;

if (args.Length < 3)
{
    Console.WriteLine("usage: RoomSpike <ws-url> <tokens.json> <pub|sub> [seconds]");
    return 2;
}

var url = args[0];
var tokens = JsonSerializer.Deserialize<string[]>(File.ReadAllText(args[1]))!;
var mode = args[2];
var seconds = args.Length > 3 ? int.Parse(args[3]) : 20;
var delayMs = args.Length > 4 ? int.Parse(args[4]) : 0;   // 逐个连接之间的间隔，用于区分"并发风暴"和"真实上限"
var n = tokens.Length;

var rooms = new Room[n];
var sources = new AudioSource[n];
var frames = new long[n];
var subscribed = new int[n];
var connectMs = new double[n];
var errors = new string?[n];

Console.WriteLine($"[spike] mode={mode} rooms={n} url={url} seconds={seconds}");
Console.WriteLine($"[spike] rss_start={RssKb()} kB cpu_start={CpuMs()} ms");

long t0 = Stopwatch.GetTimestamp();

// ---- 连接（逐个连接，记录每个 Room 的连接耗时，便于看边际成本）----
for (int i = 0; i < n; i++)
{
    var sw = Stopwatch.StartNew();
    if (i > 0 && delayMs > 0) await Task.Delay(delayMs);
    try
    {
        var room = new Room();
        int idx = i;
        bool quiet = mode == "quiet";   // 只连接、不订阅、不建音频流：用来区分"连接数上限"和"音频流上限"

        room.TrackSubscribed += (_, e) =>
        {
            Interlocked.Increment(ref subscribed[idx]);
            if (e.Track is not RemoteAudioTrack audio) return;
            var sid = e.Track.Sid;
            _ = Task.Run(async () =>
            {
                try
                {
                    using var stream = new AudioStream(audio, 48000, 1);
                    await foreach (var ev in stream)
                    {
                        var d = ev.Frame.DataArray;
                        if (d is { Length: > 0 }) Interlocked.Increment(ref frames[idx]);
                    }
                }
                catch { /* 房间销毁时的正常中断 */ }
            });
        };

        room.Disconnected += (_, _) => Console.WriteLine($"[r{i}] disconnected");

        await room.ConnectAsync(url, tokens[i], new RoomOptions { AutoSubscribe = !quiet });
        rooms[i] = room;
        connectMs[i] = sw.Elapsed.TotalMilliseconds;
        Console.WriteLine($"[r{i}] connected in {connectMs[i]:F0} ms, remotes={room.RemoteParticipants.Count}, rss={RssKb()} kB");

        if (mode == "pub")
        {
            var src = new AudioSource(48000, 1);
            var track = LocalAudioTrack.Create("mic-" + i, src);
            await room.LocalParticipant!.PublishTrackAsync(track);
            sources[i] = src;
            Console.WriteLine($"[r{i}] published track");
        }
    }
    catch (Exception ex)
    {
        errors[i] = ex.Message;
        Console.WriteLine($"[r{i}] FAILED: {ex.Message}");
    }
}

Console.WriteLine($"[spike] all connected in {(Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency:F0} ms, rss={RssKb()} kB");

// ---- 发布端：每 10ms 向所有房间各推一帧 ----
var cts = new CancellationTokenSource();
if (mode == "pub")
{
    _ = Task.Run(async () =>
    {
        var phase = 0.0;
        var sw = Stopwatch.StartNew();
        long next = 0;
        while (!cts.IsCancellationRequested)
        {
            next += 10;
            var buf = new short[480];
            for (int k = 0; k < buf.Length; k++)
            {
                buf[k] = (short)(Math.Sin(phase) * 8000);
                phase += 2 * Math.PI * 440 / 48000;
            }
            for (int i = 0; i < n; i++)
            {
                if (sources[i] is null) continue;
                try { await sources[i].CaptureFrameAsync(new AudioFrame(buf, 48000, 1, 480)); } catch { }
            }
            var wait = next - sw.ElapsedMilliseconds;
            if (wait > 0) await Task.Delay((int)wait);
        }
    });
}

// ---- 采样 ----
var deadline = DateTime.UtcNow.AddSeconds(seconds);
int tick = 0;
while (DateTime.UtcNow < deadline)
{
    await Task.Delay(2000);
    tick++;
    long total = 0;
    var sb = new StringBuilder();
    for (int i = 0; i < n; i++)
    {
        total += Interlocked.Read(ref frames[i]);
        sb.Append($" r{i}={Interlocked.Read(ref frames[i])}");
    }
    Console.WriteLine($"[t={tick * 2,3}s] rss={RssKb(),7} kB cpu={CpuMs(),6} ms subs={subscribed.Sum()} frames={total}{sb}");
}

cts.Cancel();
await Task.Delay(200);

Console.WriteLine($"[spike] rss_end={RssKb()} kB peak={PeakRssKb()} kB cpu_end={CpuMs()} ms");

// ---- 断连，看资源是否回收 ----
for (int i = 0; i < n; i++)
{
    try { if (rooms[i] is not null) await rooms[i].DisconnectAsync(); } catch { }
}
await Task.Delay(1500);
Console.WriteLine($"[spike] rss_after_disconnect={RssKb()} kB");

long grand = 0;
for (int i = 0; i < n; i++) grand += Interlocked.Read(ref frames[i]);

var summary = new
{
    mode,
    rooms = n,
    connected = rooms.Count(x => x is not null),
    connect_ms = connectMs,
    rss_start_kb = long.Parse(Environment.GetEnvironmentVariable("RSS_START") ?? "0"),
    rss_end_kb = RssKb(),
    peak_rss_kb = PeakRssKb(),
    cpu_ms = CpuMs(),
    subscriptions = subscribed.Sum(),
    frames_total = grand,
    frames_per_room = frames,
    errors = errors.Where(e => e is not null).ToArray()
};
Console.WriteLine("SUMMARY_JSON " + JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = false }));
return errors.All(e => e is null) ? 0 : 1;

// ---------------- helpers ----------------
// 跨平台：Linux 读 /proc（更准），Windows 用 Process API
static long RssKb()
{
    if (OperatingSystem.IsLinux())
        foreach (var line in File.ReadLines("/proc/self/status"))
            if (line.StartsWith("VmRSS:"))
                return long.Parse(line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1]);
    return Process.GetCurrentProcess().WorkingSet64 / 1024;
}

static long PeakRssKb()
{
    if (OperatingSystem.IsLinux())
        foreach (var line in File.ReadLines("/proc/self/status"))
            if (line.StartsWith("VmHWM:"))
                return long.Parse(line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1]);
    return Process.GetCurrentProcess().PeakWorkingSet64 / 1024;
}

static long CpuMs()
{
    if (OperatingSystem.IsLinux())
    {
        var parts = File.ReadAllText("/proc/self/stat").Split(' ');
        long u = long.Parse(parts[13]), s = long.Parse(parts[14]);
        return (u + s) * 1000 / 100;
    }
    return (long)Process.GetCurrentProcess().TotalProcessorTime.TotalMilliseconds;
}
