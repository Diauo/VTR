// LiveKit .NET SDK 运行时探针：验证 VTR 用到的那几个 API 在真实服务器上能跑通。
// 用法: LkProbe <ws-url> <tokens.json>   （tokens.json = ["publisher-token","subscriber-token"]）
using System.Diagnostics;
using System.Text.Json;
using LiveKit.Rtc;

if (args.Length < 2)
{
    Console.WriteLine("usage: LkProbe <ws-url> <tokens.json>");
    return 2;
}
var url = args[0];
var tokens = JsonSerializer.Deserialize<string[]>(File.ReadAllText(args[1]))!;
var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));

int framesReceived = 0;
long samplesReceived = 0;
var firstFrameAt = new TaskCompletionSource<long>();

// ---- 订阅端 ----
var sub = new Room();
sub.TrackSubscribed += (_, e) =>
{
    Console.WriteLine($"[sub] TrackSubscribed {e.Participant.Identity} kind={e.Track.Kind}");
    if (e.Track is not RemoteAudioTrack audio) return;
    _ = Task.Run(async () =>
    {
        try
        {
            using var stream = new AudioStream(audio, 48000, 1);
            await foreach (var ev in stream.WithCancellation(cts.Token))
            {
                var data = ev.Frame.DataArray;
                if (data is { Length: > 0 })
                {
                    if (Interlocked.Increment(ref framesReceived) == 1)
                        firstFrameAt.TrySetResult(Stopwatch.GetTimestamp());
                    Interlocked.Add(ref samplesReceived, data.Length);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Console.WriteLine("[sub] stream error: " + ex.Message); }
    });
};
sub.ParticipantConnected += (_, p) => Console.WriteLine($"[sub] participant connected: {p.Identity}");
sub.Disconnected += (_, _) => Console.WriteLine("[sub] disconnected");

Console.WriteLine($"[sub] connecting {url}");
await sub.ConnectAsync(url, tokens[1], new RoomOptions { AutoSubscribe = true });
Console.WriteLine($"[sub] connected, remotes={sub.RemoteParticipants.Count}");

// ---- 发布端 ----
var pub = new Room();
Console.WriteLine($"[pub] connecting {url}");
await pub.ConnectAsync(url, tokens[0], new RoomOptions { AutoSubscribe = false });

var source = new AudioSource(48000, 1);
var track = LocalAudioTrack.Create("mic", source);
var publication = await pub.LocalParticipant!.PublishTrackAsync(track);
Console.WriteLine($"[pub] published track sid={publication?.Sid}");

// 200 帧 × 10ms 正弦，模拟麦克风推流
var sw = Stopwatch.StartNew();
var phase = 0.0;
for (int i = 0; i < 200; i++)
{
    var buf = new short[480];
    for (int k = 0; k < buf.Length; k++)
    {
        buf[k] = (short)(Math.Sin(phase) * 8000);
        phase += 2 * Math.PI * 440 / 48000;
    }
    await source.CaptureFrameAsync(new AudioFrame(buf, 48000, 1, 480));
    await Task.Delay(10);
}
Console.WriteLine($"[pub] pushed 200 frames in {sw.ElapsedMilliseconds} ms");

await Task.Delay(1500);
Console.WriteLine($"[sub] remotes={sub.RemoteParticipants.Count} frames={framesReceived} samples={samplesReceived}");
Console.WriteLine(framesReceived > 0 ? "RESULT=PASS" : "RESULT=FAIL_NO_AUDIO");

try { await pub.DisconnectAsync(); } catch { }
try { await sub.DisconnectAsync(); } catch { }
return framesReceived > 0 ? 0 : 1;
