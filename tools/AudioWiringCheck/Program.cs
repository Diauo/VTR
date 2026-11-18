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

// ── 换台播报：档位与简称 ──────────────────────────────────────────
// 两档必须念出不同的东西，否则「简称」和「全名」是同一个设置。
Check(ChannelAnnouncement.ShortName("ch", "指挥频道", null) == "指挥", "Short name must drop the 频道 suffix");
Check(ChannelAnnouncement.ShortName("ch", "全体广播", null) == "全体", "Short name must drop the 广播 suffix");
Check(ChannelAnnouncement.ShortName("ch", "红队", null) == "红队", "Short name must not mangle names without a suffix");
Check(ChannelAnnouncement.ShortName("ch", "蓝队频道", null) == "蓝队", "Short name must keep at least two characters of meaning");
var overrides = new Dictionary<string, string> { ["ch"] = "指挥" };
Check(ChannelAnnouncement.ShortName("ch", "完全不同的名字", overrides) == "指挥", "Local override must win over the derived name");
Check(ChannelAnnouncement.ShortName("ch2", "后勤频道", overrides) == "后勤", "Override must apply per channel id only");
Check(!ChannelAnnouncement.Speaks(ChannelAnnouncement.Off) && !ChannelAnnouncement.Beeps(ChannelAnnouncement.Off), "Off must stay silent");
Check(ChannelAnnouncement.Beeps(ChannelAnnouncement.Beep) && !ChannelAnnouncement.Speaks(ChannelAnnouncement.Beep), "Beep-only must not speak");
Check(ChannelAnnouncement.Speaks(ChannelAnnouncement.Short) && ChannelAnnouncement.Speaks(ChannelAnnouncement.Full), "Both name modes must speak");
Check(ChannelAnnouncement.Beeps(ChannelAnnouncement.BeepThenShort) && ChannelAnnouncement.Speaks(ChannelAnnouncement.BeepThenShort), "Combined mode must beep then speak");
Check(Enumerable.Range(0, 5).Count(ChannelAnnouncement.Speaks) == 3, "Exactly three of the five modes speak");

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

// 使用假输出端验证真实 ChannelSounds 的决策；所有文件都是本次测试独占的。
{
    string soundName = "test-" + Guid.NewGuid();
    string root = Path.Combine(AppContext.BaseDirectory, "data", "sounds");
    Directory.CreateDirectory(root);
    string wav = Path.Combine(root, soundName + ".wav"), exact = Path.Combine(root, soundName);
    string custom = Path.Combine(Path.GetTempPath(), soundName + ".wav");
    File.WriteAllBytes(wav, [0]); File.WriteAllBytes(exact, [0]); File.WriteAllBytes(custom, [0]);
    var output = System.Media.SoundPlayer.Calls;
    var spoken = new ChannelFeedback();
    long clock = 1000;
    using var sounds = new ChannelSounds(spoken, () => clock);
    try
    {
        sounds.Enabled = false;
        output.Clear(); sounds.Play(soundName, 4, "指挥", "指挥频道");
        Check(output.Count == 0 && spoken.Calls.Count == 0, "Temporary feedback off must not play fixed or generic output");
        sounds.Enabled = true;
        sounds.Play(soundName, 0, "指挥", "指挥频道");
        Check(output.SequenceEqual(["stop", "speech-stop", "load:" + wav, "play:" + wav]) && spoken.Calls.Count == 0,
            "Fixed sound must stop previous output, prefer name.wav and work independently of generic feedback off");
        output.Clear(); sounds.Play(custom, 2, "指挥", "指挥频道");
        Check(output.Last() == "play:" + custom, "Existing absolute sound path must take precedence");
        output.Clear(); sounds.Play(soundName + ".wav", 2, "指挥", "指挥频道");
        Check(output.Last() == "play:" + wav, "Built-in names with the wav extension must resolve");
        File.Delete(wav);
        output.Clear(); sounds.Play(soundName, 2, "指挥", "指挥频道");
        Check(output.Last() == "play:" + exact, "Exact file name must be used when name.wav is absent");
        foreach (int mode in Enumerable.Range(0, 5))
        {
            sounds.Play(null, mode, "指挥", "指挥频道");
            Check(spoken.Calls.Last() == (mode, "指挥", "指挥频道"), "Generic fallback must retain all five announcement modes and names");
        }
        int before = spoken.Calls.Count;
        sounds.Play(soundName + "-missing", 3, "后勤", "后勤频道");
        Check(spoken.Calls.Count == before + 1 && spoken.Calls.Last() == (3, "后勤", "后勤频道"), "Missing fixed sound must fall back to the destination announcement");
        System.Media.SoundPlayer.FailLoad = true;
        sounds.Play(custom, 4, "后勤", "后勤频道");
        Check(spoken.Calls.Count == before + 2, "Invalid wav load must fall back to generic feedback");
        System.Media.SoundPlayer.FailLoad = false; System.Media.SoundPlayer.FailPlay = true;
        sounds.Play(custom, 4, "后勤", "后勤频道");
        Check(spoken.Calls.Count == before + 3, "Playback failure must fall back to generic feedback");
        System.Media.SoundPlayer.FailPlay = false;
        before = spoken.Calls.Count;
        sounds.PlayChannel("command", null, 2, "指挥", "指挥频道");
        clock += 299;
        sounds.PlayChannel("command", null, 2, "指挥", "指挥频道");
        Check(spoken.Calls.Count == before + 1, "Same-channel feedback within 300ms must be suppressed");
        sounds.PlayChannel("logistics", null, 2, "后勤", "后勤频道");
        Check(spoken.Calls.Count == before + 2, "Returning to a different channel must not be suppressed");
        clock++;
        sounds.PlayChannel("command", null, 2, "指挥", "指挥频道");
        Check(spoken.Calls.Count == before + 3, "Same-channel feedback may repeat at 300ms");
    }
    finally
    {
        System.Media.SoundPlayer.FailLoad = System.Media.SoundPlayer.FailPlay = false;
        File.Delete(wav); File.Delete(exact); File.Delete(custom);
    }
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
