using System.Collections.Concurrent;
using System.Threading.Channels;
using VTR.Services;

int checks = 0;
void Check(bool value, string message) { checks++; if (!value) throw new Exception(message); }
async Task Until(Func<bool> condition)
{
    using var stop = new CancellationTokenSource(3000);
    while (!condition()) await Task.Delay(1, stop.Token);
}
var empty = new VrSnapshot(false, float.NaN, float.NaN, false, false, false, false, 0, 0, "desktop");
var near = empty with { HmdValid = true, LeftDist = .1f };
var far = near with { LeftDist = 1f };
long tick = 1000;
var timedPtt = new PttController(() => tick);
timedPtt.Update(near with { LeftDist = .20f });
Check(!timedPtt.IsOn, "VR must debounce before transmitting");
tick += 79; timedPtt.Update(near);
Check(!timedPtt.IsOn, "VR must wait the full 80ms");
tick++; timedPtt.Update(near);
Check(timedPtt.IsOn, "VR should transmit at 80ms");
timedPtt.Update(near with { LeftDist = .28f });
Check(timedPtt.IsOn, "VR hysteresis must hold at .28m");
timedPtt.Update(near with { LeftDist = .281f });
Check(!timedPtt.IsOn, "VR must release beyond .28m immediately");
timedPtt.ManualPtt = true; timedPtt.Update(near with { LeftDist = .25f });
timedPtt.ManualPtt = false; timedPtt.Update(near with { LeftDist = .25f });
Check(!timedPtt.IsOn, "Manual transmit must not bypass VR entry threshold/debounce");
var idleFault = new PttController(); PttState? idleTransition = null;
idleFault.StateChanged += state => idleTransition = state;
idleFault.ForceOff("采集异常");
Check(idleTransition == PttState.SAFE_OFF, "Idle capture failure must notify SAFE_OFF");
var transports = new ConcurrentDictionary<string, FakeRoom>();
var all = new ConcurrentBag<FakeRoom>();
FakeRoom Create()
{
    var room = new FakeRoom(r => transports[r.Token] = r); all.Add(room); return room;
}
var backoff = new ManualDelay();
await using (var voice = new RoomVoice(Create, backoff.DelayAsync))
{
    var spec = new[] { ("talk", "Talk", 50, "tx", true), ("listen", "Listen", 20, "rx", false), ("binding", "Binding", 80, "bound", false) };
    await voice.ApplyRecipeAsync(spec, "self", "ws://test");
    await Until(() => voice.ConnectedRoomCount == 3);
    Check(voice.PublisherReady && all.Count == 3 && all.Count(r => r.Publish) == 1, "Talk-only independent publication");
    Check(all.All(r => !r.Talking), "New tracks must begin muted");
    var pcm = Enumerable.Repeat((short)8000, MicFrames.FrameSamples).ToArray();
    voice.PushMicFrame(pcm);
    Check(all.Sum(r => r.Frames) == 0, "Idle mic frame leaked");
    var ptt = new PttController { DebounceMs = 0 };
    var transitions = new List<PttState>();
    ptt.StateChanged += state => { transitions.Add(state); voice.SetTalking(ptt.IsOn); };
    ptt.SetSource(PttSource.KEYBOARD, true); ptt.Update(empty); voice.PushMicFrame(pcm);
    Check(ptt.IsOn && transports["tx"].Frames == 1 && transports["rx"].Frames == 0 && transports["bound"].Frames == 0, "Mic must fan out only to enabled publishers");
    ptt.SetSource(PttSource.MOUSE, true); ptt.ReleaseSource(PttSource.KEYBOARD); ptt.Update(empty);
    Check(ptt.IsOn, "Keyboard release must preserve mouse");
    ptt.ReleaseSource(PttSource.MOUSE); ptt.Update(empty);
    Check(!ptt.IsOn && !transports["tx"].Talking && transports["tx"].Clears > 0, "Release must mute and clear queue immediately");
    ptt.Update(near); ptt.ReleaseSource(PttSource.KEYBOARD); ptt.ReleaseSource(PttSource.MOUSE); ptt.Update(near);
    Check(ptt.IsOn, "Focus loss must preserve VR source");
    ptt.ForceOff("manual");
    Check(!ptt.IsOn && !transports["tx"].Talking && transitions.Last() == PttState.SAFE_OFF, "Emergency must report SAFE_OFF and close track");
    ptt.ObserveSafety(far, false); ptt.Update(near); ptt.ManualPtt = true; ptt.Update(empty);
    Check(!ptt.IsOn, "Emergency latch must survive idle and all triggers");
    ptt.ClearEmergency(); ptt.ObserveSafety(far, true); ptt.Update(empty);
    Check(!ptt.IsOn, "Clearing emergency while held cannot resume");
    ptt.ManualPtt = false; ptt.ObserveSafety(far, false); ptt.SetSource(PttSource.KEYBOARD, true); ptt.Update(empty);
    Check(ptt.IsOn, "Fresh press after emergency release must work");
    ptt.SetSafetyBlock("capture", "设备丢失"); ptt.ObserveSafety(far, false); ptt.Update(empty);
    Check(ptt.State == PttState.SAFE_OFF && ptt.Reason.Contains("设备丢失"), "Capture fault reason lost");
    ptt.SetSafetyBlock("capture", null); ptt.ObserveSafety(far, true);
    Check(!ptt.IsOn, "Recovered device cannot auto-transmit held input");
    ptt.ReleaseSource(PttSource.ALL); ptt.ObserveSafety(far, false);
    Check(ptt.State == PttState.IDLE && transitions.Last() == PttState.IDLE, "SAFE_OFF -> IDLE must notify");

    var playing = new HashSet<string>(); var heard = new List<string>();
    voice.RemoteStarted += (key, _) => playing.Add(key);
    voice.RemoteEnded += key => playing.Remove(key);
    voice.RemoteAudio += (key, _) => heard.Add(key);
    transports["rx"].Start("person"); transports["tx"].Start("person"); transports["bound"].Start("person");
    Check(playing.SetEquals(["binding|person"]), "Identity should select highest priority stream");
    foreach (var r in all) r.Audio("person", pcm);
    Check(heard.SequenceEqual(["binding|person"]), "Duplicate identity played multiple times");
    transports["bound"].End("person");
    Check(playing.SetEquals(["talk|person"]), "Unsubscribing winner must select fallback");
    transports["rx"].Start("self"); transports["rx"].Audio("self", pcm);
    Check(!playing.Any(k => k.EndsWith("|self")) && heard.Count == 1, "Local identity must not echo");
    transports["rx"].Start("other");
    Check(playing.Contains("listen|other"), "Different identities should mix");
    transports["tx"].Drop();
    Check(!voice.PublisherReady && voice.ConnectedRoomCount == 2 && playing.Contains("listen|person"), "Disconnect must clear references and select alternate immediately");
    var retry = await backoff.NextAsync();
    Check(retry.Duration.TotalSeconds == 1 && transports["rx"].Disposed == false, "Failure must back off independently");
    retry.Complete(); await Until(() => voice.PublisherReady);
    Check(all.Count == 4 && transports["tx"].Talking == false, "Retry must use fresh muted source");
    await voice.ApplyRecipeAsync(spec.Select(s => (s.Item1, s.Item2, s.Item3, s.Item4, false)), "self", "ws://test");
    await Until(() => voice.ConnectedRoomCount == 3);
    Check(!voice.PublisherReady && all.Count == 5, "Changing publication role must rebuild affected room only");
    await voice.LeaveAllAsync();
    Check(voice.RoomCount == 0 && playing.Count == 0 && all.All(r => r.Disposed), "Leaving must stop retries, streams and tracks");
    foreach (var r in all) { r.Start("stale"); r.Audio("stale", pcm); }
    Check(playing.Count == 0 && heard.Count == 1, "Late callbacks resurrected audio");
}
var fanout = new ConcurrentBag<FakeRoom>();
await using (var voice = new RoomVoice(() => { var r = new FakeRoom(_ => { }); fanout.Add(r); return r; }))
{
    await voice.ApplyRecipeAsync([("one", "One", 1, "one", true), ("two", "Two", 1, "two", true)], "self", "ws://test");
    await Until(() => voice.ConnectedRoomCount == 2);
    voice.SetTalking(true); var pcm = new short[960]; voice.PushMicFrame(pcm);
    Check(fanout.Count(r => r.Frames == 1) == 2, "One frame must reach every enabled room");
    string failure = ""; voice.CaptureFailed += reason => { failure = reason; voice.SetTalking(false); };
    foreach (var room in fanout) room.FailPush = true;
    voice.PushMicFrame(pcm);
    Check(failure.Contains("推帧失败") && fanout.All(r => !r.Talking), "Push failure must report reason and allow immediate safe mute");
    foreach (var room in fanout) { room.FailPush = false; room.FailUnmute = true; }
    failure = ""; voice.SetTalking(true);
    Check(failure.Contains("静音切换失败") && fanout.All(r => !r.Talking), "One failing unmute must close every publisher and report failure");
}
// Failure does not stop healthy rooms; capped retry continues beyond five attempts.
var retries = new ManualDelay();
var failed = new ConcurrentBag<FakeRoom>();
await using (var voice = new RoomVoice(() => { var r = new FakeRoom(_ => { }) { Fail = true }; failed.Add(r); return r; }, retries.DelayAsync))
{
    await voice.ApplyRecipeAsync([("bad", "Bad", 1, "bad", false)], "self", "ws://test");
    foreach (int seconds in new[] { 1, 2, 4, 8, 15, 15, 15 })
    {
        var step = await retries.NextAsync();
        Check(step.Duration.TotalSeconds == seconds, "Wrong per-room exponential retry sequence");
        Check(failed.All(r => r.Disposed), "Failed attempt leaked transport");
        step.Complete();
    }
    await retries.NextAsync();
    Check(failed.Count == 8, "Retry stopped after five attempts");
    await voice.LeaveAllAsync();
}
// A hung room must time out without delaying a healthy publisher.
var isolated = new ConcurrentDictionary<string, FakeRoom>();
var isolatedDelay = new ManualDelay();
await using (var voice = new RoomVoice(() => new FakeRoom(r => { r.Hang = r.Token == "hang"; isolated[r.Token] = r; }), isolatedDelay.DelayAsync, TimeSpan.FromMilliseconds(25)))
{
    await voice.ApplyRecipeAsync([("hang", "Hang", 1, "hang", false), ("good", "Good", 1, "good", true)], "self", "ws://test");
    await Until(() => voice.PublisherReady);
    await isolatedDelay.NextAsync();
    Check(voice.ConnectedRoomCount == 1 && isolated["hang"].Disposed && !isolated["good"].Disposed, "A room timeout must not stop an independent healthy room");
    await voice.LeaveAllAsync();
}
// Bound the complete connection/publish operation and ignore completion after leaving.
var hang = new FakeRoom(_ => { }) { Hang = true };
var timeoutDelay = new ManualDelay();
await using (var voice = new RoomVoice(() => hang, timeoutDelay.DelayAsync, TimeSpan.FromMilliseconds(25)))
{
    await voice.ApplyRecipeAsync([("hang", "Hang", 1, "hang", true)], "self", "ws://test");
    await timeoutDelay.NextAsync();
    Check(hang.Disposed && !voice.PublisherReady, "Connection timeout failed to dispose hung transport");
    await voice.LeaveAllAsync(); hang.Finish.TrySetResult(); hang.Start("late");
    Check(voice.RoomCount == 0 && voice.SubscriptionCount == 0, "Late connect survived recipe removal");
}
Check(MicFrames.FrameSamples == 960 && MicFrames.SampleRate == 48000 && MicFrames.FrameBytes == 1920, "Capture must use 48k mono 20ms");
Check(MicFrames.Level(new short[960]) == 0 && MicFrames.Level(Enumerable.Repeat(short.MinValue, 960).ToArray()) == 1, "RMS silence/full negative scale");
Check(Math.Abs(MicFrames.Level(Enumerable.Repeat((short)1036, 960).ToArray()) - .5f) < .001, "-30 dB RMS must map to half meter");
var framing = new MicFrames();
var sourcePcm = Enumerable.Range(0, 2880).Select(i => (short)(i - 1400)).ToArray();
var sourceBytes = new byte[sourcePcm.Length * 2]; Buffer.BlockCopy(sourcePcm, 0, sourceBytes, 0, sourceBytes.Length);
var framed = new List<short[]>();
for (int start = 0; start < sourceBytes.Length; start += 137)
    framed.AddRange(framing.Append(sourceBytes.AsSpan(start, Math.Min(137, sourceBytes.Length - start))));
Check(framed.Count == 3 && framed.All(f => f.Length == 960) && framed.SelectMany(f => f).SequenceEqual(sourcePcm), "Capture callback chunks must produce exact 20ms PCM frames");
framing.Append(sourceBytes.AsSpan(0, 71)); framing.Reset();
Check(framing.Append(sourceBytes.AsSpan(0, MicFrames.FrameBytes)).Single().SequenceEqual(sourcePcm.Take(960)), "Device change must discard old partial samples");
var now = DateTime.UtcNow;
var activity = new[] { KeyValuePair.Create("room|identity", now) };
Check(BgmDucking.ShouldDuck(activity, now.AddMilliseconds(299)), "Remote speech should duck BGM through 299ms");
Check(!BgmDucking.ShouldDuck(activity, now.AddMilliseconds(300)) && !BgmDucking.ShouldDuck([], now), "Ducking must release after 300ms silence");
Console.WriteLine($"PASS {checks} audio / PTT / retry checks (fake transport, no device claims)");

sealed class FakeRoom(Action<FakeRoom> connected) : IVoiceRoomConnection
{
    public bool Publish, Talking, Disposed, Fail, Hang, FailPush, FailUnmute;
    public string Token = "";
    public int Frames, Clears;
    public TaskCompletionSource Finish = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public event Action? Disconnected;
    public event Action<string, string>? RemoteStarted;
    public event Action<string>? RemoteEnded;
    public event Action<string, short[]>? RemoteAudio;
    public event Action<string, byte[]>? DataReceived { add { } remove { } }
    public Task ConnectAsync(string url, string token, bool publish, CancellationToken ct)
    {
        Token = token; Publish = publish; connected(this);
        if (Fail) throw new IOException("test failure");
        return Hang ? Finish.Task : Task.CompletedTask;
    }
    public void SetTalking(bool value) { if (value && FailUnmute) throw new IOException("track unavailable"); Talking = value && Publish; if (!value) Clears++; }
    public Task PushAsync(short[] frame, CancellationToken ct) { if (FailPush) throw new IOException("capture error"); if (Talking) Frames++; return Task.CompletedTask; }
    public void Start(string identity) => RemoteStarted?.Invoke(identity, identity);
    public void End(string identity) => RemoteEnded?.Invoke(identity);
    public void Audio(string identity, short[] pcm) => RemoteAudio?.Invoke(identity, pcm);
    public void Drop() => Disconnected?.Invoke();
    public void Dispose() { Disposed = true; Talking = false; }
}
sealed class ManualDelay
{
    public sealed record Step(TimeSpan Duration, TaskCompletionSource Done) { public void Complete() => Done.TrySetResult(); }
    readonly Channel<Step> steps = Channel.CreateUnbounded<Step>();
    public async Task DelayAsync(TimeSpan duration, CancellationToken ct)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        steps.Writer.TryWrite(new(duration, done)); await done.Task.WaitAsync(ct);
    }
    public async Task<Step> NextAsync() => await steps.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
}
