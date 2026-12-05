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
// ── 摇杆按下：新增的可选输入来源 ──────────────────────────────────
// 摇杆按下是纯 boolean（pico 的 /input/joystick 只有 click 没有 value），
// 所以必须能单独触发，也要能和扳机/握把组合成「同时按下才成立」。
var stickMap = new InputMapping(() => tick);
stickMap.Bindings =
[
    new InputBinding { Func = "next", Hand = "right", Stick = true },
    new InputBinding { Func = "ptt", Hand = "left", Trigger = true, Stick = true },
];
int forward = 0;
stickMap.Switch += d => forward += d;

// 只有摇杆、没有扳机：切换行必须命中（这正是新加的能力）
// 首次进区要等满去抖窗口，所以推进两次：第一次开始计时，第二次越过 80ms。
tick += 1000;
stickMap.Update(near with { RightDist = .1f, RightStick = true });
tick += InputMapping.DebounceMs;
stickMap.Update(near with { RightDist = .1f, RightStick = true });
Check(forward == 1, "Joystick press alone must trigger a mapped function");

// 扳机+摇杆组合：只按扳机不该发射（此处已在区内且去抖已过）
tick += 1000;
stickMap.Update(near with { LeftTrigger = true, LeftStick = false });
Check(!stickMap.TransmitHeld, "Combo binding must not fire with trigger alone");
stickMap.Update(near with { LeftTrigger = true, LeftStick = true });
Check(stickMap.TransmitHeld, "Combo binding must fire when trigger and stick are both held");
stickMap.Update(near with { LeftTrigger = false, LeftStick = false });
Check(!stickMap.TransmitHeld, "Releasing must drop the combo");

// 摇杆值默认 false：老快照（不含摇杆字段）不能被误判成按下
var legacy = empty with { HmdValid = true, LeftDist = .1f };
Check(!legacy.LeftStick && !legacy.RightStick, "Legacy snapshots must default the stick to released");

// ── InputMapping 迟滞区间回归（修复 _near[hand] 漏写 bug） ─────────
{
    long t = 5000;
    var hyst = new InputMapping(() => t)
    {
        Bindings = [new InputBinding { Func = "temporary", Hand = "left", Trigger = true, ChannelId = "temp1" }]
    };
    int tempChanges = 0;
    hyst.TemporaryChanged += _ => tempChanges++;
    hyst.Update(empty with { HmdValid = true, LeftDist = .18f, LeftTrigger = true });
    t += InputMapping.DebounceMs;
    hyst.Update(empty with { HmdValid = true, LeftDist = .18f, LeftTrigger = true });
    Check(hyst.TemporaryChannel == "temp1" && tempChanges == 1, "Temp channel must activate after debounce inside 0.20m");
    // 漂移到 [0.20m, 0.28m] 迟滞带内时必须保持稳定，不反复触发或退出。
    for (int i = 0; i < 5; i++)
    {
        t += 20;
        hyst.Update(empty with { HmdValid = true, LeftDist = .25f, LeftTrigger = true });
        Check(hyst.TemporaryChannel == "temp1" && tempChanges == 1, "Hysteresis band (0.20m..0.28m) must keep hand near without flicker");
    }
    t += 20;
    hyst.Update(empty with { HmdValid = true, LeftDist = .29f, LeftTrigger = true });
    Check(hyst.TemporaryChannel == null && tempChanges == 2, "Exceeding 0.28m exit threshold must release temp channel");
}

// ── RoomVoice 预热房间零重连切发射目标 ───────────────────────────────
{
    var prewarmRooms = new ConcurrentDictionary<string, FakeRoom>();
    int createdCount = 0;
    await using var voice = new RoomVoice(() =>
    {
        Interlocked.Increment(ref createdCount);
        return new FakeRoom(r => prewarmRooms[r.Token] = r);
    });
    var pcm = Enumerable.Repeat((short)6000, MicFrames.FrameSamples).ToArray();
    await voice.ApplyRecipeAsync([
        ("cmd", "指挥", 50, "tok-cmd", true, true),
        ("red", "红队", 50, "tok-red", true, false),
    ], "self", "ws://test");
    await Until(() => voice.ConnectedRoomCount == 2);
    Check(createdCount == 2 && voice.IsChannelPublisherReady("cmd") && !voice.IsChannelPublisherReady("red"),
        "Only active TX channel should report publisher ready even when listen room is prewarmed");
    voice.SetTalking(true);
    voice.PushMicFrame(pcm);
    Check(prewarmRooms["tok-cmd"].Frames == 1 && prewarmRooms["tok-red"].Frames == 0,
        "Prewarmed listen room must never receive mic frames while inactive");

    // 切发射目标 cmd -> red：两个房间都保持连接，0 重建、0 断连，瞬间就绪！
    await voice.ApplyRecipeAsync([
        ("cmd", "指挥", 50, "tok-cmd", true, false),
        ("red", "红队", 50, "tok-red", true, true),
    ], "self", "ws://test");
    Check(createdCount == 2 && !prewarmRooms["tok-cmd"].Disposed && !prewarmRooms["tok-red"].Disposed,
        "Prewarmed TX switch must not disconnect or rebuild either WebRTC room");
    Check(voice.IsChannelPublisherReady("red") && !voice.IsChannelPublisherReady("cmd") && !prewarmRooms["tok-cmd"].Talking,
        "Prewarmed TX switch must immediately hand off active publisher readiness and mute old TX");
    voice.SetTalking(true);
    voice.PushMicFrame(pcm);
    Check(prewarmRooms["tok-cmd"].Frames == 1 && prewarmRooms["tok-red"].Frames == 1,
        "After zero-reconnect switch, mic frames must route exclusively to new TX room");
    await voice.LeaveAllAsync();
}

// ── 临时频道借用：松手必须切回原频道 ──────────────────────────────
// 真实故障：松开按键后偶尔切不回原频道。原因是归还请求在泵的 await 期间
// 被「泵已在跑」挡掉，泵随后直接 break，再没人推一次。
// 这里用可控延迟的假 select 精确复现那个窗口。
{
    string? actual = "指挥";
    int selects = 0;
    bool connected = true, publisher = true;
    var holds = new List<TaskCompletionSource>();
    var pump = new ChannelBorrowPump(
        select: target =>
        {
            selects++;
            // 只有「借用」那一次真的挂起，用来制造「请求在途时松手」的窗口；
            // 后续 select 立刻完成，否则测试自己会永远等不到归还包。
            if (selects == 1)
            {
                var tcs = new TaskCompletionSource();
                holds.Add(tcs);
                return tcs.Task.ContinueWith(_ => { actual = target; }, TaskScheduler.Default);
            }
            actual = target;
            return Task.CompletedTask;
        },
        actual: () => actual,
        connected: () => connected,
        publisherReady: () => publisher,
        transferring: _ => { },
        delay: _ => Task.CompletedTask,
        settled: () => { });

    // 借用：按住 → 切到临时频道
    pump.Borrow("后勤", actual);
    var borrowRun = pump.PumpAsync();
    Check(selects == 1, "Borrow must issue exactly one select");

    // 关键时序：借用请求还没完成时松开按键。
    // 归还必须被登记，而不是因为「泵在跑」被永久丢弃。
    pump.Release();
    Check(pump.Desired == "指挥", "Release must retarget to the channel we came from");
    var releaseRun = pump.PumpAsync();

    holds[0].SetResult();
    await borrowRun;
    await releaseRun;

    Check(actual == "指挥", "Releasing must return to the original channel (the field bug)");
    Check(selects >= 2, "Release must issue its own select instead of being swallowed");

    // 重复松开不能把归还目标记成临时频道，也不能重复发包
    actual = "指挥"; selects = 0;
    pump.Reset();
    pump.Borrow("后勤", actual);
    pump.Borrow("后勤", actual);
    Check(pump.RevertTarget == "指挥", "Repeated borrow must keep the first revert target");

    // 连续切换：借用 A → 借用 B → 归还，必须回到借用前的频道
    pump.Reset(); actual = "指挥";
    pump.Borrow("后勤", actual);
    pump.Borrow("医疗", actual);
    Check(pump.RevertTarget == "指挥", "Switching between temporary channels must not adopt a temporary one as home");
    pump.Release();
    Check(pump.Desired == "指挥", "Release after switching targets must still go home");

    // 断开连接时泵必须停手，不能空转
    connected = false;
    pump.Reset(); actual = "指挥"; pump.Borrow("后勤", actual); selects = 0;
    await pump.PumpAsync();
    Check(selects == 0, "Disconnected pump must not issue selects");
}

// 归还尚未落地时，实际频道仍是临时频道，不能再拿它覆盖 Home。
{
    string? actual = "指挥";
    var returning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var selected = new List<string>();
    var arrived = new List<string>();
    var pump = new ChannelBorrowPump(async target =>
    {
        selected.Add(target);
        if (target == "指挥") await returning.Task;
        actual = target;
    }, () => actual, () => true, () => true, _ => { }, _ => Task.CompletedTask, () => { });
    pump.Arrived += arrived.Add;
    pump.Borrow("后勤", actual);
    await pump.PumpAsync();
    pump.Release();
    var run = pump.PumpAsync();
    Check(selected.SequenceEqual(["后勤", "指挥"]) && actual == "后勤" && !run.IsCompleted,
        "Double press fixture must suspend the return after the first borrow lands");
    pump.Borrow("后勤", actual);
    await pump.PumpAsync();
    Check(pump.Home == "指挥", "A second press during return must not contaminate Home with stale actual");
    pump.Release();
    await pump.PumpAsync();
    returning.SetResult();
    await run.WaitAsync(TimeSpan.FromSeconds(3));
    Check(actual == "指挥" && pump.IsSettled && pump.Home == null,
        "Rapid double press must finally return to the original command channel");
    Check(arrived.SequenceEqual(["后勤", "指挥"]), "Confirmed entry and exit must announce their own destination exactly once");
}

// Home 的生命周期由归还确认决定，松手和配方请求开始都不能提前释放它。
{
    string? actual = "指挥";
    var returning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var pump = new ChannelBorrowPump(async target =>
    {
        if (target == "指挥") await returning.Task;
        actual = target;
    }, () => actual, () => true, () => true, _ => { }, _ => Task.CompletedTask, () => { });
    pump.Borrow("后勤", actual);
    await pump.PumpAsync();
    pump.Release();
    Check(pump.Home == "指挥" && !pump.IsSettled && !pump.Borrowed, "Release must retain Home until actual return");
    var run = pump.PumpAsync();
    Check(pump.Home == "指挥" && !pump.IsSettled, "A pending return must retain Home");
    returning.SetResult();
    await run.WaitAsync(TimeSpan.FromSeconds(3));
    Check(pump.Home == null && pump.IsSettled, "Only a landed return may clear Home and become settled");
}

// 两个临时频道都真正落地后，归还仍以最初的频道为准。
{
    string? actual = "指挥";
    var selected = new List<string>();
    var pump = new ChannelBorrowPump(target => { selected.Add(target); actual = target; return Task.CompletedTask; },
        () => actual, () => true, () => true, _ => { }, _ => Task.CompletedTask, () => { });
    pump.Borrow("后勤", actual); await pump.PumpAsync();
    pump.Borrow("医疗", actual); await pump.PumpAsync();
    Check(pump.Home == "指挥" && actual == "医疗", "Borrow A then B must retain the original Home after both land");
    pump.Release(); await pump.PumpAsync();
    Check(actual == "指挥" && selected.SequenceEqual(["后勤", "医疗", "指挥"]), "Release after two temporary targets must select the original channel");
}

// 手动切台会丢弃借用意图；旧请求完成及随后松手都不能再发归还包。
{
    string? actual = "指挥";
    var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var selected = new List<string>();
    var arrived = new List<string>();
    var pump = new ChannelBorrowPump(async target => { selected.Add(target); await pending.Task; actual = target; },
        () => actual, () => true, () => true, _ => { }, _ => Task.CompletedTask, () => { });
    pump.Arrived += arrived.Add;
    pump.Borrow("后勤", actual);
    var run = pump.PumpAsync();
    pump.Release(); pump.Reset();
    Check(pump.IsSettled && pump.Home == null && pump.Desired == null, "Manual selection must discard all borrow state");
    pending.SetResult(); await run.WaitAsync(TimeSpan.FromSeconds(3));
    actual = "医疗";
    pump.Release(); await pump.PumpAsync();
    Check(actual == "医疗" && selected.SequenceEqual(["后勤"]) && arrived.Count == 0,
        "Release after Reset must neither send a return nor announce a stale arrival");
}

// 完整归还之后的新一轮可以记录新家；按住当前频道不能被误认为已经归还。
{
    string? actual = "指挥";
    var pump = new ChannelBorrowPump(target => { actual = target; return Task.CompletedTask; },
        () => actual, () => true, () => true, _ => { }, _ => Task.CompletedTask, () => { });
    pump.Borrow("指挥", actual); await pump.PumpAsync();
    Check(pump.Home == "指挥" && !pump.IsSettled, "Borrowing the current channel must keep Home while held");
    pump.Release(); await pump.PumpAsync();
    actual = "医疗";
    pump.Borrow("后勤", actual); await pump.PumpAsync();
    Check(pump.Home == "医疗", "A new settled lifecycle must capture the new original channel");
    pump.Release(); await pump.PumpAsync();
    Check(actual == "医疗" && pump.IsSettled, "The next lifecycle must return to its own Home");
}

// ── 临时频道：未加入时按住临时加入、松开先回原频道再退出 + 自动 PTT 就绪门控 + 防抖 ──
{
    string? actual = "指挥";
    var joined = new HashSet<string> { "指挥" };
    var readyRooms = new HashSet<string> { "指挥" };
    var ops = new List<string>();
    var pump = new ChannelBorrowPump(
        select: target =>
        {
            ops.Add("select:" + target);
            joined.Add(target);
            actual = target;
            return Task.CompletedTask;
        },
        actual: () => actual,
        connected: () => true,
        publisherReady: () => actual != null && readyRooms.Contains(actual),
        transferring: _ => { },
        delay: _ => { if (actual != null) readyRooms.Add(actual); return Task.CompletedTask; },
        settled: () => { },
        leave: target =>
        {
            ops.Add("leave:" + target);
            joined.Remove(target);
            readyRooms.Remove(target);
            if (actual == target) actual = null;
            return Task.CompletedTask;
        },
        isJoined: id => joined.Contains(id),
        channelPublisherReady: id => readyRooms.Contains(id));

    // 1. 未加入的后勤频道：按住临时加入，未就绪前 IsTempReady=false，就绪后自动 PTT 就绪。
    pump.Borrow("后勤", actual, alreadyJoined: false);
    Check(pump.IsTempConnecting && !pump.IsTempReady, "Auto-PTT must wait until temp room publisher is ready");
    await pump.PumpAsync();
    Check(actual == "后勤" && joined.Contains("后勤") && pump.IsTempReady, "Temp channel must join and become auto-PTT ready");
    var tempPtt = new PttController { ManualOnly = true, DebounceMs = 0 };
    tempPtt.SetSource(PttSource.TEMP, pump.IsTempReady);
    tempPtt.Update(empty);
    Check(tempPtt.IsOn && tempPtt.Reason == "临时频道自动 PTT", "Holding ready temp channel must auto-activate PTT");

    // 2. 松开后先切回指挥再退出后勤，且 Home 清零、IsSettled=true。
    pump.Release();
    tempPtt.SetSource(PttSource.TEMP, pump.IsTempReady);
    tempPtt.Update(empty);
    Check(!tempPtt.IsOn && tempPtt.State == PttState.IDLE, "Releasing temp key must immediately stop auto-PTT cleanly");
    await pump.PumpAsync();
    Check(actual == "指挥" && joined.SetEquals(["指挥"]) && pump.IsSettled,
        "Releasing temporarily-joined channel must restore Home and leave temp channel");
    Check(ops.SequenceEqual(["select:后勤", "select:指挥", "leave:后勤"]),
        "Return must select Home before leaving temp channel to prevent TX flicker");

    // 3. 原本无发射目标（Home == null）时按住未加入临时频道，松开后直接退出并归位。
    actual = null; joined.Clear(); readyRooms.Clear(); ops.Clear();
    pump.Borrow("后勤", actual, alreadyJoined: false);
    await pump.PumpAsync();
    Check(actual == "后勤" && joined.Contains("后勤"), "Temp join from idle must enter temp channel");
    pump.Release();
    await pump.PumpAsync();
    Check(actual == null && joined.Count == 0 && pump.IsSettled && ops.SequenceEqual(["select:后勤", "leave:后勤"]),
        "Releasing temp join from idle must leave temp channel and settle cleanly");

    // 4. 原本已加入的频道：松开后只切回 Home，不得退出该频道。
    actual = "指挥"; joined.UnionWith(["指挥", "红队"]); readyRooms.UnionWith(["指挥", "红队"]); ops.Clear();
    pump.Borrow("红队", actual, alreadyJoined: true);
    await pump.PumpAsync();
    pump.Release();
    await pump.PumpAsync();
    Check(actual == "指挥" && joined.SetEquals(["指挥", "红队"]) && ops.SequenceEqual(["select:红队", "select:指挥"]),
        "Releasing an already-joined temp channel must NOT leave it");
}

// ── 临时频道防误触：松手防抖窗口内双击复用原连接，不退房不重进 ────
{
    string? actual = "指挥";
    var joined = new HashSet<string> { "指挥" };
    var ops = new List<string>();
    var pump = new ChannelBorrowPump(
        select: target => { ops.Add("select:" + target); joined.Add(target); actual = target; return Task.CompletedTask; },
        actual: () => actual,
        connected: () => true,
        publisherReady: () => true,
        transferring: _ => { },
        delay: _ => Task.CompletedTask,
        settled: () => { },
        leave: target => { ops.Add("leave:" + target); joined.Remove(target); if (actual == target) actual = null; return Task.CompletedTask; },
        isJoined: id => joined.Contains(id),
        channelPublisherReady: _ => true,
        releaseDebounceMs: 120);

    pump.Borrow("后勤", actual, alreadyJoined: false);
    await pump.PumpAsync();
    pump.Release();
    var graceRun = pump.PumpAsync();
    await Task.Delay(25);
    // 25ms 内再次按下：取消松手防抖，直接延续后勤连接，零额外网络请求！
    pump.Borrow("后勤", actual, alreadyJoined: false);
    await pump.PumpAsync();
    await graceRun;
    Check(actual == "后勤" && pump.IsTempReady && pump.Home == "指挥" && ops.SequenceEqual(["select:后勤"]),
        "Double-tapping within release debounce must reuse temp channel without leaving or polluting Home");
    pump.Release();
    await pump.PumpAsync();
    Check(actual == "指挥" && joined.SetEquals(["指挥"]) && pump.IsSettled
        && ops.SequenceEqual(["select:后勤", "select:指挥", "leave:后勤"]),
        "Final release after debounce must cleanly return Home and leave temp channel");
}

// Inject mono PCM into the production playback graph; no sound card is opened.
using (var audio = new AudioService())
{
    audio.SetVoiceChannels(["red", "blue"]);
    audio.ApplyChannelPans(new Dictionary<string, string> { ["red"] = "left", ["blue"] = "left", ["broadcast"] = "right" });
    var mixer = audio.CreatePlaybackMixer();
    Check(mixer.WaveFormat.Channels == 2, "Playback mixer must be stereo");
    var samples = Enumerable.Repeat((short)12000, 64).ToArray();
    (float Left, float Right) Read(string key)
    {
        audio.AddRemote(key); audio.PushRemote(key, samples);
        var output = new float[samples.Length * 2];
        Check(mixer.Read(output, 0, output.Length) == output.Length, "Mono PCM must read successfully through stereo mixer");
        return (output.Where((_, i) => i % 2 == 0).Max(Math.Abs), output.Where((_, i) => i % 2 == 1).Max(Math.Abs));
    }
    bool Left((float Left, float Right) v) => v.Left > .1f && v.Right < .00001f;
    bool Right((float Left, float Right) v) => v.Right > .1f && v.Left < .00001f;
    bool Center((float Left, float Right) v) => v.Left > .1f && v.Right > .1f && Math.Abs(v.Left - v.Right) < .00001f;
    Check(Left(Read("red|alice")), "New remote must use left pan");
    Check(Left(Read("blue|bob")), "Multiple channels may independently use left pan");
    audio.SetChannelPan("red", "right");
    Check(Right(Read("red|alice")), "SetChannelPan must update existing remote immediately");
    Check(Left(Read("blue|bob")), "Changing red must not change blue");
    audio.ApplyChannelPans(new Dictionary<string, string> { ["red"] = "center", ["blue"] = "right", ["broadcast"] = "left", ["unknown"] = "left" });
    Check(Center(Read("red|alice")), "Center must produce equal nonzero channels");
    Check(Right(Read("blue|bob")), "ApplyChannelPans must update existing streams immediately");
    Check(Right(Read("blue|new-person")), "New stream must inherit applied pan");
    Check(Center(Read("broadcast|speaker")), "Broadcast must stay centered despite stored pan");
    audio.SetChannelPan("broadcast", "right");
    Check(Center(Read("broadcast|speaker")), "Direct broadcast pan must have no effect");
    audio.SetChannelPan("unknown", "left"); audio.SetChannelPan("", "right");
    Check(Center(Read("unknown|speaker")), "Unknown channel must stay centered");
    Check(Center(Read("|speaker")) && Center(Read("legacy-identity")), "Empty/missing channel prefix must stay centered");
    audio.SetChannelPan("red", "invalid");
    Check(Center(Read("red|alice")), "Invalid pan must fall back to center");
    audio.SetChannelPan("red", "left");
    audio.ApplyChannelPans(new Dictionary<string, string>());
    Check(Center(Read("red|alice")), "Removing a preference must center existing streams");
    audio.SetChannelPan("red", "left"); audio.SetVoiceChannels(["blue"]);
    Check(Center(Read("red|alice")), "Removed/retyped voice channel must immediately center");
    audio.SetVoiceChannels(["red", "blue"]);
    mixer = audio.CreatePlaybackMixer();
    Check(Left(Read("red|alice")), "Rebuilt mixer must restore known streams and preferences");
    audio.MonitorMic = true;
    var monitor = (NAudio.Wave.BufferedWaveProvider)typeof(AudioService).GetField("_monitorBuf", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(audio)!;
    var pcmBytes = new byte[samples.Length * 2]; Buffer.BlockCopy(samples, 0, pcmBytes, 0, pcmBytes.Length);
    monitor.AddSamples(pcmBytes, 0, pcmBytes.Length);
    var monitored = new float[samples.Length * 2]; mixer.Read(monitored, 0, monitored.Length);
    Check(monitored[0] > .1f && Math.Abs(monitored[0] - monitored[1]) < .00001f, "Mono microphone monitor must enter stereo mixer centered");
    Check(audio.PlayTestTone(20), "Test tone must attach to stereo mixer without format errors");
    var tone = new float[128]; mixer.Read(tone, 0, tone.Length);
    Check(tone.Max(Math.Abs) > .01f && Enumerable.Range(0, 64).All(i => tone[2 * i] == tone[2 * i + 1]), "Test tone must produce equal nonzero stereo samples");
}
var panShell = new VTR.UI.ShellState { Live = new VTR.UI.AppState() };
panShell.Live.Channels.AddRange([new() { Id = "voice", Kind = "voice" }, new() { Id = "broadcast", Kind = "broadcast" }]);
panShell.Live.Listening.UnionWith(["voice", "broadcast"]);
panShell.ContextMenu(new VTR.UI.Hit { Action = "channel", Value = "broadcast" }, new());
Check(panShell.MenuItems.All(i => i.Action != "channel-pan"), "Listening broadcast must not offer pan menu");
panShell.ContextMenu(new VTR.UI.Hit { Action = "channel", Value = "voice" }, new());
Check(panShell.MenuItems.Count(i => i.Action == "channel-pan") == 3, "Listening voice must offer three pan options");
panShell.Live.Listening.Clear();
panShell.ContextMenu(new VTR.UI.Hit { Action = "channel", Value = "voice" }, new());
Check(panShell.MenuItems.All(i => i.Action != "channel-pan"), "Unlistened voice must not offer pan menu");

// Exercise the complete receive graph with PCM, including the stereo panner.
short[] RadioPcm(int hz, int start, int count = AudioService.FrameSamples) => Enumerable.Range(start, count)
    .Select(i => (short)(Math.Sin(2 * Math.PI * hz * i / AudioService.SampleRate) * 16000)).ToArray();
float RadioRms(float[] samples) => (float)Math.Sqrt(samples.Average(v => (double)v * v));
float[] ReadRadio(AudioService audio, NAudio.Wave.ISampleProvider mixer, string key, int hz)
{
    var output = new float[AudioService.FrameSamples * 2 * 25];
    for (int frame = 0; frame < 25; frame++)
    {
        audio.PushRemote(key, RadioPcm(hz, frame * AudioService.FrameSamples));
        int offset = frame * AudioService.FrameSamples * 2;
        Check(mixer.Read(output, offset, AudioService.FrameSamples * 2) == AudioService.FrameSamples * 2,
            "Radio receive graph must retain every PCM frame");
    }
    Check(output.All(float.IsFinite), "Radio receive graph must stay finite");
    return output;
}
float[] RenderRadio(string fallback, int hz, string channel = "red", string? preset = null, string pan = "center")
{
    using var audio = new AudioService();
    audio.SetVoiceChannels(["red", "blue"]);
    audio.SetBroadcastChannels(["broadcast"]);
    audio.ApplyRadioEffects(preset == null ? new Dictionary<string, string>() : new() { [channel] = preset }, fallback);
    audio.SetChannelPan(channel, pan);
    var mixer = audio.CreatePlaybackMixer();
    audio.AddRemote(channel + "|person");
    return ReadRadio(audio, mixer, channel + "|person", hz);
}
var radioOff = RenderRadio("off", 1200, pan: "left");
Check(Enumerable.Range(0, radioOff.Length / 2).All(i => radioOff[i * 2] == RadioPcm(1200, i, 1)[0] / 32768f && Math.Abs(radioOff[i * 2 + 1]) < 1e-7f),
    "Off must preserve every PCM sample exactly with no filtering or noise");
Check(RenderRadio("off", 0).All(v => v == 0), "Off silence must have no noise");
var walkieMid = RenderRadio("walkie", 1200);
var walkieLow = RenderRadio("walkie", 80);
var walkieHigh = RenderRadio("walkie", 12000);
Check(RadioRms(walkieMid) > .2f, "Walkie must retain 1.2kHz speech band");
Check(RadioRms(walkieLow) < RadioRms(walkieMid) * .15f && RadioRms(walkieLow) < RadioRms(RenderRadio("off", 80)) * .2f,
    "Walkie must attenuate 80Hz");
Check(RadioRms(walkieHigh) < RadioRms(walkieMid) * .15f && RadioRms(walkieHigh) < RadioRms(RenderRadio("off", 12000)) * .2f,
    "Walkie must attenuate 12kHz");
var combineMid = RenderRadio("combine", 1200);
Check(Math.Abs(RadioRms(combineMid) - RadioRms(walkieMid)) > .03f, "Combine must sound measurably different from walkie");
Check(RenderRadio("combine", 1200, preset: "off", pan: "left").SequenceEqual(radioOff), "Channel off must override global combine");
Check(RenderRadio("off", 1200, preset: "walkie").SequenceEqual(walkieMid), "Channel walkie must override global off");
Check(RenderRadio("walkie", 1200, preset: "combine").SequenceEqual(combineMid), "Channel combine must override global walkie");
Check(RenderRadio("walkie", 1200, "blue").SequenceEqual(walkieMid), "Channel without override must inherit global default");
Check(RenderRadio("walkie", 1200, "unknown").SequenceEqual(walkieMid), "Unknown channel must use global default");
Check(RenderRadio("walkie", 1200, "").SequenceEqual(walkieMid), "Empty channel prefix must use global default");
var centeredOff = RenderRadio("off", 1200);
Check(RenderRadio("combine", 1200, "broadcast", "walkie").SequenceEqual(centeredOff), "Broadcast must bypass both global and channel effects");
var pannedRadio = RenderRadio("walkie", 80, pan: "left");
Check(Enumerable.Range(0, pannedRadio.Length / 2).All(i => Math.Abs(pannedRadio[2 * i + 1]) < 1e-7f) && RadioRms(pannedRadio) > .001f,
    "Walkie and its noise must remain entirely in left channel");
Check(RadioRms(pannedRadio) < RadioRms(RenderRadio("off", 80, pan: "left")) * .2f,
    "Left pan and walkie frequency response must both apply");
using (var audio = new AudioService())
{
    audio.SetVoiceChannels(["red", "blue"]);
    audio.ApplyChannelPans(new Dictionary<string, string> { ["red"] = "left", ["blue"] = "right" });
    audio.ApplyRadioEffects(new Dictionary<string, string> { ["red"] = "off" }, "walkie");
    var mixer = audio.CreatePlaybackMixer();
    audio.AddRemote("red|alice"); audio.AddRemote("blue|bob");
    var output = new float[AudioService.FrameSamples * 2];
    for (int frame = 0; frame < 10; frame++)
    {
        var pcm = RadioPcm(80, frame * AudioService.FrameSamples);
        audio.PushRemote("red|alice", pcm); audio.PushRemote("blue|bob", pcm);
        mixer.Read(output, 0, output.Length);
        var left = output.Where((_, i) => i % 2 == 0).ToArray();
        var right = output.Where((_, i) => i % 2 == 1).ToArray();
        Check(left.Zip(pcm).All(pair => Math.Abs(pair.First - pair.Second / 32768f) < 1e-7f),
            "Simultaneous channel override must remain transparent independently of global effect");
        Check(RadioRms(right) < RadioRms(left) * .2f, "Uncovered simultaneous channel must still use global walkie");
    }
}
using (var audio = new AudioService())
{
    audio.SetVoiceChannels(["red"]);
    var mixer = audio.CreatePlaybackMixer();
    audio.AddRemote("red|person");
    var inputs = mixer.MixerInputs.ToArray();
    Check(ReadRadio(audio, mixer, "red|person", 1200).SequenceEqual(centeredOff), "Existing stream starts transparent");
    audio.SetRadioEffect("red", "walkie");
    Check(ReadRadio(audio, mixer, "red|person", 1200).SequenceEqual(walkieMid), "SetRadioEffect must affect the existing stream on its next read");
    audio.SetRadioEffect("red", "combine");
    Check(ReadRadio(audio, mixer, "red|person", 1200).SequenceEqual(combineMid), "Existing stream must immediately switch to combine");
    audio.SetRadioEffect("red", "off");
    Check(ReadRadio(audio, mixer, "red|person", 1200).SequenceEqual(centeredOff), "Switching off must immediately discard filter tails and noise");
    audio.ApplyRadioEffects(new Dictionary<string, string>(), "walkie");
    Check(RadioRms(ReadRadio(audio, mixer, "red|person", 80)) < .04f, "Changing global default must update existing stream and remove old override");
    Check(inputs.SequenceEqual(mixer.MixerInputs), "Preset changes must preserve mixer inputs and remote PCM buffer");
    audio.SetBroadcastChannels(["red"]);
    Check(ReadRadio(audio, mixer, "red|person", 1200).SequenceEqual(centeredOff), "Retyping existing channel as broadcast must immediately bypass effects");
    audio.SetRadioEffect("red", "combine");
    Check(ReadRadio(audio, mixer, "red|person", 1200).SequenceEqual(centeredOff), "Direct preset setter must not affect broadcast");
    audio.SetBroadcastChannels([]);
    Check(RadioRms(ReadRadio(audio, mixer, "red|person", 1200)) > RadioRms(walkieMid) + .03f, "Retyping broadcast as voice must restore its preference");
    mixer = audio.CreatePlaybackMixer();
    Check(ReadRadio(audio, mixer, "red|person", 1200).SequenceEqual(combineMid), "Playback restart must restore presets and known streams");
    audio.SetRadioEffect("red", "invalid");
    Check(ReadRadio(audio, mixer, "red|person", 1200).SequenceEqual(centeredOff), "Invalid preset must safely bypass effects");
    audio.RemoveRemote("red|person");
    Check(mixer.MixerInputs.Count() == 1, "Removing radio stream must remove its mixer input");
}
using (var audio = new AudioService())
{
    audio.ApplyRadioEffects(new Dictionary<string, string>(), "combine");
    var mixer = audio.CreatePlaybackMixer();
    audio.MonitorMic = true;
    var monitor = (NAudio.Wave.BufferedWaveProvider)typeof(AudioService).GetField("_monitorBuf", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(audio)!;
    var pcm = RadioPcm(80, 0); var bytes = new byte[pcm.Length * 2]; Buffer.BlockCopy(pcm, 0, bytes, 0, bytes.Length);
    monitor.AddSamples(bytes, 0, bytes.Length);
    var output = new float[pcm.Length * 2]; mixer.Read(output, 0, output.Length);
    Check(RadioRms(output) < RadioRms(pcm.Select(v => v / 32768f).ToArray()) * .2f && output.Any(v => v != 0)
        && Enumerable.Range(0, pcm.Length).All(i => output[2 * i + 1] == output[2 * i]),
        "Global fallback must filter 80Hz microphone monitoring and duplicate it to stereo");
    audio.ApplyRadioEffects(new Dictionary<string, string>(), "off");
    monitor.AddSamples(bytes, 0, bytes.Length);
    mixer.Read(output, 0, output.Length);
    Check(Enumerable.Range(0, pcm.Length).All(i => output[2 * i] == pcm[i] / 32768f && output[2 * i + 1] == output[2 * i]),
        "Monitor off preset must restore sample-identical stereo passthrough on the next read");
}
panShell.Live.Listening.UnionWith(["voice", "broadcast"]);
panShell.RadioEffect = "combine";
panShell.ContextMenu(new VTR.UI.Hit { Action = "channel", Value = "voice" }, new());
Check(panShell.MenuItems.Count(i => i.Action == "channel-effect") == 3, "Listening voice must offer three effect presets");
Check(panShell.MenuItems.FindIndex(i => i.Action == "channel-effect") > panShell.MenuItems.FindLastIndex(i => i.Action == "channel-pan"), "Effects must appear below pan choices");
Check(panShell.MenuItems.Single(i => i.Action == "channel-effect" && i.Text.StartsWith("✓ ")).Value == "voice|combine", "Menu must check inherited global effect");
foreach (var id in new[] { "broadcast", "voice", "missing" })
{
    if (id == "voice") panShell.Live.Listening.Remove(id);
    panShell.ContextMenu(new VTR.UI.Hit { Action = "channel", Value = id }, new());
    Check(panShell.MenuItems.All(i => i.Action != "channel-effect"), "Broadcast, unlistened and unknown channels must not offer effects");
    panShell.Activate(new VTR.UI.Hit { Action = "channel-effect", Value = id + "|walkie" });
    Check(!panShell.RadioEffectChannels.ContainsKey(id), "Stale effect actions must be rejected for ineligible channels");
}

// ── 单用户本地音量 0%（静音）～ 300%（增益防削波）─────────────────────────
{
    using var volAudio = new AudioService();
    var volMixer = volAudio.CreatePlaybackMixer();
    volAudio.SetVoiceChannels(["ch1"]);
    volAudio.AddRemote("ch1|alice");
    var tone = Enumerable.Range(0, 480).Select(i => (short)(Math.Sin(2 * Math.PI * 1000 * i / 48000.0) * 8000)).ToArray();
    var outBuf = new float[tone.Length * 2];

    volAudio.ApplyIdentityVolumes(new Dictionary<string, float> { ["alice"] = 0f });
    volAudio.PushRemote("ch1|alice", tone);
    volMixer.Read(outBuf, 0, outBuf.Length);
    Check(outBuf.All(v => v == 0f), "User volume 0% must produce complete local silence");

    volAudio.ApplyIdentityVolumes(new Dictionary<string, float> { ["alice"] = 1f });
    volAudio.PushRemote("ch1|alice", tone);
    volMixer.Read(outBuf, 0, outBuf.Length);
    float rms100 = RadioRms(outBuf);
    Check(rms100 > 0.05f, "User volume 100% must pass audio normally");

    volAudio.ApplyIdentityVolumes(new Dictionary<string, float> { ["alice"] = 3f });
    volAudio.PushRemote("ch1|alice", tone);
    volMixer.Read(outBuf, 0, outBuf.Length);
    float rms300 = RadioRms(outBuf);
    Check(rms300 > rms100 * 2.5f && outBuf.All(v => v >= -1f && v <= 1f),
        "User volume 300% must amplify ~3x while clamping safely to [-1, 1]");

    // 全局接收音量（0%-300%）与单用户本地音量叠加
    var quietTone = Enumerable.Range(0, 480).Select(i => (short)(Math.Sin(2 * Math.PI * 1000 * i / 48000.0) * 2000)).ToArray();
    volAudio.SetGlobalReceiveGain(1f);
    volAudio.ApplyIdentityVolumes(new Dictionary<string, float>());
    volAudio.PushRemote("ch1|alice", quietTone);
    volMixer.Read(outBuf, 0, outBuf.Length);
    float baseRms = RadioRms(outBuf);

    volAudio.SetGlobalReceiveGain(2f); // 全局 200%，个人默认 100% → 200%
    volAudio.PushRemote("ch1|alice", quietTone);
    volMixer.Read(outBuf, 0, outBuf.Length);
    float global200Rms = RadioRms(outBuf);
    Check(MathF.Abs(global200Rms - baseRms * 2f) < baseRms * 0.08f,
        "Global receive gain 200% must double default user volume");

    volAudio.ApplyIdentityVolumes(new Dictionary<string, float> { ["alice"] = 0.5f }); // 200% × 50% = 100%
    volAudio.PushRemote("ch1|alice", quietTone);
    volMixer.Read(outBuf, 0, outBuf.Length);
    Check(MathF.Abs(RadioRms(outBuf) - baseRms) < baseRms * 0.08f,
        "Global 200% x per-user 50% must cancel out to 100%");

    volAudio.ApplyIdentityVolumes(new Dictionary<string, float> { ["alice"] = 2f }); // 200% × 200% = 400%
    volAudio.PushRemote("ch1|alice", quietTone);
    volMixer.Read(outBuf, 0, outBuf.Length);
    Check(MathF.Abs(RadioRms(outBuf) - baseRms * 4f) < baseRms * 0.12f,
        "Global 200% x per-user 200% must stack to ~400% without premature 300% cap");

    volAudio.SetGlobalReceiveGain(0f); // 全局 0% 静音覆盖任意单用户设置
    volAudio.PushRemote("ch1|alice", quietTone);
    volMixer.Read(outBuf, 0, outBuf.Length);
    Check(outBuf.All(v => v == 0f), "Global receive gain 0% must mute all remote streams");

    // 麦克风输出增益（0%-300%，带饱和限幅）
    short[] mic0 = [1000, -2000, 20000];
    AudioService.ApplyPcmGain(mic0, 0f);
    Check(mic0.All(s => s == 0), "Mic output gain 0% must zero all PCM samples");

    short[] mic100 = [1000, -2000, 20000];
    AudioService.ApplyPcmGain(mic100, 1f);
    Check(mic100.SequenceEqual(new short[] { 1000, -2000, 20000 }), "Mic output gain 100% must preserve exact PCM");

    short[] mic200 = [1000, -2000, 20000, -20000];
    AudioService.ApplyPcmGain(mic200, 2f);
    Check(mic200[0] == 2000 && mic200[1] == -4000 && mic200[2] == short.MaxValue && mic200[3] == short.MinValue,
        "Mic output gain 200% must scale linearly and saturate safely without wraparound");
}

// ── 自由麦（Open Mic）开关、与 PTT 共存、与紧急静音互斥、安全态恢复 ────────
{
    var omPtt = new PttController { DebounceMs = 0, ManualOnly = true };
    var omIdle = empty;

    // 1. 开启自由麦持续发射，无需按住键盘/鼠标/VR PTT
    omPtt.SetSource(PttSource.OPEN_MIC, true);
    omPtt.Update(omIdle);
    Check(omPtt.IsOn && omPtt.IsOpenMicActive && omPtt.Reason == "自由麦常开",
        "Open mic must transmit continuously without holding any PTT key");

    // 2. 与键盘/鼠标/VR PTT 共存：按下并松开 Space / VR PTT 不得打断自由麦发射
    omPtt.SetSource(PttSource.KEYBOARD, true);
    omPtt.SetSource(PttSource.VR, true);
    omPtt.Update(omIdle);
    omPtt.ReleaseSource(PttSource.KEYBOARD);
    omPtt.ReleaseSource(PttSource.MOUSE);
    omPtt.SetSource(PttSource.VR, false);
    omPtt.Update(omIdle);
    Check(omPtt.IsOn && omPtt.IsOpenMicActive,
        "Releasing keyboard/mouse/VR PTT must keep Open Mic transmitting");

    // 3. 按下紧急静音必须立即关闭自由麦并进入 SAFE_OFF，且不残留 OPEN_MIC 源
    omPtt.ForceOff("manual");
    Check(!omPtt.IsOn && omPtt.State == PttState.SAFE_OFF && omPtt.EmergencyMuted && !omPtt.IsOpenMicActive,
        "Emergency mute must immediately stop transmission and clear OPEN_MIC source");

    // 4. 紧急静音状态下解除静音后无卡键应可立即回到 IDLE 并重新开启自由麦
    omPtt.ClearEmergency();
    omPtt.ObserveSafety(far, omPtt.ManualPtt);
    Check(omPtt.State == PttState.IDLE && !omPtt.EmergencyMuted,
        "Clearing emergency mute after ForceOff cleared OPEN_MIC must cleanly rearm to IDLE");
    omPtt.SetSource(PttSource.OPEN_MIC, true);
    omPtt.Update(omIdle);
    Check(omPtt.IsOn && omPtt.IsOpenMicActive,
        "Re-enabling Open Mic after auto-clearing emergency mute must transmit immediately");

    // 5. 存在安全锁（如无发射权限/服务器禁言）时，即便解除紧急静音也不可产生矛盾发射态
    omPtt.SetSafetyBlock("permission", "服务器已禁言");
    Check(!omPtt.IsOn && omPtt.State == PttState.SAFE_OFF && !omPtt.IsOpenMicActive,
        "Safety block must force off and clear OPEN_MIC");
    omPtt.SetSafetyBlock("permission", null);
    omPtt.ObserveSafety(far, omPtt.ManualPtt);
    Check(omPtt.State == PttState.IDLE, "Clearing safety block must return cleanly to IDLE");

    // 6. 关闭自由麦后立即停止发射
    omPtt.SetSource(PttSource.OPEN_MIC, true);
    omPtt.Update(omIdle);
    Check(omPtt.IsOn, "Open mic should re-enter TRANSMITTING");
    omPtt.SetSource(PttSource.OPEN_MIC, false);
    omPtt.Update(omIdle);
    Check(!omPtt.IsOn && !omPtt.IsOpenMicActive && omPtt.State == PttState.IDLE,
        "Turning off Open Mic must stop transmitting immediately");
}

await SelectionChecks.Run(Check);
MonitorChecks.Run(Check);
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
