using System.Net;
using System.Text;
using System.Text.Json;
using VTR.Services;

int checks = 0;
void Check(bool ok, string message) { checks++; if (!ok) throw new Exception(message); }
// 本地偏好往返；旧版已废弃的播报/提示音字段与坏 JSON 不能破坏后续配置加载。
var configPath = Path.Combine(Path.GetTempPath(), "vtr-temp-config-" + Guid.NewGuid() + ".cfg");
try
{
    var config = new VTR.Config.AppConfig { RememberLogin = false };
    // 验证新默认按键方案：左手扳机 PTT / 左手握持下一台 / 左手摇杆上一台
    Check(config.Bindings.Length == 3
        && config.Bindings.Any(b => b.Func == "ptt" && b.Hand == "left" && b.Trigger && !b.Grip && !b.Stick)
        && config.Bindings.Any(b => b.Func == "next" && b.Hand == "left" && !b.Trigger && b.Grip && !b.Stick)
        && config.Bindings.Any(b => b.Func == "previous" && b.Hand == "left" && !b.Trigger && !b.Grip && b.Stick),
        "Default bindings must be Left Trigger (PTT), Left Grip (Next), Left Stick (Previous)");
    config.ChannelPans = new() { ["red"] = "left", ["blue"] = "left", ["command"] = "right", ["public"] = "center" };
    config.RadioEffect = "walkie";
    config.GlobalVolume = 180;
    config.MicVolume = 140;
    config.DisableRightHand = true;
    config.Save(configPath);
    var loaded = VTR.Config.AppConfig.Load(configPath);
    Check(loaded.ChannelPans.Count == 4 && config.ChannelPans.All(p => loaded.ChannelPans[p.Key] == p.Value), "Channel pans must round-trip locally");
    Check(loaded.RadioEffect == "walkie", "Radio effect must round-trip locally");
    Check(loaded.GlobalVolume == 180 && loaded.MicVolume == 140 && loaded.DisableRightHand,
        "GlobalVolume, MicVolume and DisableRightHand must round-trip locally");
    // 老版本 vtr.cfg 残留的 temp_sounds / temp_feedback / feedback 必须被安全忽略。
    File.WriteAllText(configPath, "temp_sounds={broken\ntemp_feedback=0\nfeedback=3\nradio_effect=combine\n");
    loaded = VTR.Config.AppConfig.Load(configPath);
    Check(loaded.RadioEffect == "combine", "Legacy announcement/sound keys must be ignored without discarding subsequent settings");
    foreach (var json in new[] { "{broken", "null", "[]", "42" })
    {
        File.WriteAllText(configPath, "channel_pans=" + json + "\nradio_effect=walkie\n");
        loaded = VTR.Config.AppConfig.Load(configPath);
        Check(loaded.ChannelPans.Count == 0 && loaded.RadioEffect == "walkie", "Bad channel pan JSON must fall back without losing subsequent settings");
    }
}
finally { File.Delete(configPath); }

long now = 1000;
var mapping = new InputMapping(() => now)
{
    Bindings = [new() { Func = "ptt", Hand = "left", Trigger = true },
                new() { Func = "next", Hand = "left", Grip = true },
                new() { Func = "previous", Hand = "right", Grip = true }]
};
int switches = 0; mapping.Switch += n => switches += n;
VrSnapshot S(float left = .1f, float right = float.NaN, bool lt = false, bool rt = false, bool lg = false, bool rg = false)
    => new(true, left, right, lt, rt, lg, rg, 0, 0, "test");
void Step(VrSnapshot s) { mapping.Update(s); now += 100; }
Step(S(lg: true));
Check(switches == 0, "Entering zone with grip held must debounce 80 ms before switching");
Step(S(lg: true));
Check(switches == 1, "Held grip switches exactly once");
Step(S(lg: true)); Step(S(lg: true));
Check(switches == 1, "Sustained grip cannot re-switch");
Step(S(lt: true, lg: true)); Step(S(lt: true, lg: true));
Check(switches == 1 && mapping.TransmitHeld, "Trigger+grip resolves to transmit priority without an extra switch");
Step(S()); Step(S(lg: true)); Step(S(lg: true));
Check(switches == 2, "A fresh grip press switches again");
mapping.Reset(); Step(S(left: .1f, right: 1f, rt: true));
Check(!mapping.TransmitHeld && mapping.HitFunction == "无", "Far hand trigger cannot activate near hand PTT");
mapping.Reset(); Step(S()); Step(S(lt: true));
Check(mapping.TransmitHeld, "Near trigger maps to PTT");

// 0 按键（仅抬手靠近触发 PTT）+ 同手按键切台不互相遮蔽 + 禁用右手手柄
{
    long t = 5000;
    var handOnly = new InputMapping(() => t)
    {
        Bindings =
        [
            new() { Func = "ptt", Hand = "left" }, // 无按键：抬起左手靠近头显即发射
            new() { Func = "next", Hand = "left", Grip = true },
            new() { Func = "previous", Hand = "right", Trigger = true },
        ],
    };
    int sw = 0;
    handOnly.Switch += d => sw += d;
    handOnly.Update(S(left: 0.12f, right: 0.50f));
    t += InputMapping.DebounceMs;
    handOnly.Update(S(left: 0.12f, right: 0.50f));
    Check(handOnly.TransmitHeld && sw == 0, "0-button PTT binding must transmit when hand enters zone without pressing any button");

    // 同手再按握持键时，更具体的 1 按键切台必须优先于 0 按键 PTT
    handOnly.Update(S(left: 0.12f, right: 0.50f, lg: true));
    Check(sw == 1 && !handOnly.TransmitHeld, "Buttoned switch binding must take precedence over 0-button PTT on the same hand");

    // 禁用右手手柄后，右手靠近+按扳机不得触发任何动作
    handOnly.DisableRightHand = true;
    handOnly.Update(S(left: 0.50f, right: 0.10f, rt: true));
    t += InputMapping.DebounceMs;
    handOnly.Update(S(left: 0.50f, right: 0.10f, rt: true));
    Check(sw == 1 && !handOnly.TransmitHeld && handOnly.HitFunction == "无",
        "DisableRightHand must completely block right-hand bindings");
}
var ptt = new PttController { DebounceMs = 0, ManualOnly = true };
ptt.SetSource(PttSource.VR, mapping.TransmitHeld);
ptt.Update(S(lt: true)); Check(ptt.IsOn, "Mapped VR gesture turns on PTT");
ptt.Enabled = false; ptt.ManualPtt = true; ptt.Update(S(lt: true)); Check(!ptt.IsOn, "Emergency mute overrides manual and VR PTT");
ptt.Enabled = true; ptt.ManualPtt = false; ptt.SetSource(PttSource.VR, false); ptt.Update(S() with { HmdValid = false }); Check(!ptt.IsOn, "HMD tracking loss stops PTT");
ptt.ManualOnly = false; ptt.TriggerMode = PttTrigger.TriggerOnly; ptt.Update(S(left: float.NaN, lt: true)); Check(!ptt.IsOn, "Untracked controller cannot trigger legacy PTT");

var safety = new PttController { DebounceMs = 0 };
safety.ObserveSafety(S(), false); safety.Update(S());
Check(safety.State == PttState.TRANSMITTING, "Fresh VR gesture transmits");
safety.ForceOff("switch"); safety.Update(S());
Check(safety.State == PttState.SAFE_OFF, "Held VR cannot resume after switch");
safety.ObserveSafety(S(left: 1), true);
Check(safety.State == PttState.SAFE_OFF, "Held manual source prevents release");
safety.Enabled = false; safety.ObserveSafety(S(left: 1), false);
Check(safety.State == PttState.SAFE_OFF, "Release without eligibility cannot unlock");
safety.Enabled = true; safety.ObserveSafety(S(left: 1), false); safety.Update(S(left: 1));
Check(safety.State == PttState.IDLE, "Released eligible inputs rearm");
safety.Update(S()); Check(safety.IsOn, "New gesture after release transmits");
safety.ObserveSafety(S() with { HmdValid = false }, false); safety.Update(S());
Check(safety.State == PttState.SAFE_OFF, "Tracking loss latches safe off");
safety.ObserveSafety(S(), false); Check(!safety.IsOn, "Tracking restoration while held cannot transmit");
Check(BgmTiming.Position(110, 100, 2000, true, false, 5000) == 12, "Playing position includes offset");
Check(BgmTiming.Position(110, 100, 2000, false, false, 5000) == 2, "Paused progress stays at offset");
Check(BgmTiming.Position(110, 100, 2000, true, true, 5000) == 2, "Loop progress wraps at duration");
Check(BgmTiming.Position(90, 100, 0, true, true, 0) == 0, "Future start and zero duration are safe");
var duckNow = DateTime.UtcNow;
var voiceActivity = new[] { new KeyValuePair<string, DateTime>("voice|speaker", duckNow), new KeyValuePair<string, DateTime>("b1|speaker", duckNow) };
Check(BgmDucking.ShouldDuck("b1", false, "voice", voiceActivity, duckNow), "Broadcast voice ducks its own BGM");
Check(!BgmDucking.ShouldDuck("b2", true, "voice", voiceActivity, duckNow), "Ordinary voice and other broadcasts cannot duck BGM");
Check(BgmDucking.ShouldDuck("b2", true, "b2", Array.Empty<KeyValuePair<string, DateTime>>(), duckNow), "Local broadcast PTT ducks its own BGM");
Check(!BgmDucking.ShouldDuck("b1", false, null, voiceActivity, duckNow.AddSeconds(1)), "Ducking releases after voice ends");
var desktop = new PttController(); desktop.ForceOff("switch");
desktop.ObserveSafety(S(left: float.NaN) with { HmdValid = false }, false);
Check(desktop.State == PttState.IDLE, "Desktop PTT can rearm without a VR device");
var cacheDir = Path.Combine(Path.GetTempPath(), "vtr-cache-test-" + Guid.NewGuid());
Directory.CreateDirectory(cacheDir);
try
{
    foreach (var (name, age) in new[] { ("old", -3), ("recent", -1), ("playing", -4), ("download", -5) })
    { var path = Path.Combine(cacheDir, name); File.WriteAllBytes(path, new byte[4]); File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(age)); }
    BgmCache.Protect("playing"); BgmCache.Protect("download");
    var first = BgmCache.Trim(cacheDir, 12);
    Check(!File.Exists(Path.Combine(cacheDir, "old")) && File.Exists(Path.Combine(cacheDir, "recent")), "Least recently used file is evicted first");
    var result = BgmCache.Trim(cacheDir, 8);
    Check(!File.Exists(Path.Combine(cacheDir, "old")) && !File.Exists(Path.Combine(cacheDir, "recent")) && result.Bytes == 8, "LRU evicts playlist files and protects playback/download");
    result = BgmCache.Trim(cacheDir, 4);
    Check(result.Bytes == 8 && result.Reason != null, "Protected overage reports actual usage without raising limit");
    BgmCache.Release("playing"); BgmCache.Release("download");
    File.WriteAllText(Path.Combine(cacheDir, "old"), "abc");
    Check(BgmCache.Verify(Path.Combine(cacheDir, "old"), "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", 3), "SHA-256 accepts matching bytes");
    Check(!BgmCache.Verify(Path.Combine(cacheDir, "old"), new string('0', 64), 3), "SHA-256 rejects same-size corruption");
    var order = BgmCache.EvictionOrder(new DirectoryInfo(cacheDir).GetFiles(), new HashSet<string>());
    Check(order[0].Name == "download", "LRU selection uses last use mtime");
}
finally { BgmCache.Release("playing"); BgmCache.Release("download"); Directory.Delete(cacheDir, true); }

var handler = new ScriptedHandler();
using var ctl = new ControlClient(handler) { BaseUrl = "http://test" };
handler.Response = """{"sid":"s","identity":"me","callsign":"Test","channels":[],"server":{"ws":"ws://test","audioCacheLimitMb":200}}""";
await ctl.JoinAnonAsync("Test");
handler.Response = """{"version":1,"txChannelId":null,"talk":null,"listen":[{"channelId":"a","name":"A","priority":50,"token":"rx-a"}],"bindings":[{"channelId":"b","name":"B","priority":80,"token":"rx-b"}],"channels":["a"]}""";
var join = await ctl.JoinChannelAsync("a");
Check(handler.Path == "/api/session/join-channel", "Join must use server join API");
Check(join.Talk == null && join.Rooms().Count() == 2 && join.Rooms().All(r => !r.CanPublish), "Join without TX retains all receive rooms");
handler.Response = """{"version":2,"txChannelId":"a","talk":{"channelId":"a","name":"A","talkAllowed":true,"token":"tx-a"},"listen":[{"channelId":"c","name":"C","token":"rx-c","prewarmPublish":true}],"bindings":[{"channelId":"b","name":"B","token":"rx-b"},{"channelId":"b","name":"B","token":"rx-b"},{"channelId":"a","name":"A","token":"rx-a"}],"channels":["a","c"]}""";
var selected = await ctl.SelectChannelAsync("a");
Check(handler.Path == "/api/session/select-channel", "Select must use server select API");
Check(selected.Rooms().Count() == 3 && selected.Rooms().Count(r => r.CanPublish) == 1, "Recipe deduplicates all rooms and publishes only talk");
var mediaRooms = selected.MediaRooms().ToArray();
Check(mediaRooms.Length == 3 && mediaRooms.Count(r => r.IsActiveTx) == 1
    && mediaRooms.Single(r => r.ChannelId == "c").CanPublish && !mediaRooms.Single(r => r.ChannelId == "c").IsActiveTx,
    "MediaRooms must preserve prewarmPublish on listen while keeping IsActiveTx strictly on talk");
using (var body = JsonDocument.Parse(handler.Body)) Check(!body.RootElement.TryGetProperty("replace", out _), "Select must preserve listening membership");
handler.Response = """{"version":3,"txChannelId":null,"talk":null,"listen":[],"bindings":[],"channels":[]}""";
var leave = await ctl.LeaveChannelAsync("a");
Check(handler.Path == "/api/session/leave-channel" && !leave.Rooms().Any(), "Leaving last channel produces empty recipe");
handler.Response = """{"txChannelId":null,"channels":[{"id":"c","name":"C","kind":"voice","role":"listen","muted":true,"talkAllowed":false}]}""";
var session = await ctl.SessionChannelsAsync();
Check(handler.Path == "/api/session/channels" && session.Channels[0].Muted && !session.Channels[0].TalkAllowed, "Session state preserves server mute");

// ── VR HUD 纯数据层解耦验证（无 WinForms / 无 ShellState 编译并运行）──
{
    var appState = new VTR.UI.AppState
    {
        Connected = true,
        TxChannelId = "cmd",
        TxMediaReady = true,
        Session = new JoinResult("s1", "self-1", "Kestrel-1", [], "ws://test", 200),
        Channels =
        [
            new ChannelRow { Id = "pub", Name = "公共频道", Kind = "voice", CanEnter = true, CanTransmit = true },
            new ChannelRow { Id = "cmd", Name = "指挥频道", Kind = "voice", CanEnter = true, CanTransmit = true },
            new ChannelRow { Id = "log", Name = "后勤频道", Kind = "voice", CanEnter = true, CanTransmit = true },
        ],
        Listening = ["pub", "cmd", "log"],
        Members = [new ControlClient.Member("peer-2", "Viper-2", "pub", "公共频道") { Online = true }],
    };
    var tracker = new VoiceActivityTracker();
    tracker.PushRemoteRms("pub|peer-2", 0.55f);
    tracker.PushSelfRms("cmd", "self-1", 0.45f, transmitting: true);
    var pttCtrl = new PttController();
    pttCtrl.ForceOff("manual");
    Check(pttCtrl.EmergencyMuted, "PttController exposes EmergencyMuted directly");

    var hud = VrHudStateBuilder.Build(new VrHudInput(
        App: appState,
        PttState: pttCtrl.State,
        IsTransmitting: false,
        EmergencyMuted: pttCtrl.EmergencyMuted,
        IsTempBorrowed: false,
        IsTempConnecting: false,
        ActiveTempChannelId: null,
        ConfiguredTempChannelId: "log",
        VoiceActivity: tracker,
        Bindings:
        [
            new InputBinding { Func = "ptt", Hand = "left", Trigger = true },
            new InputBinding { Func = "temporary", Hand = "right", Stick = true, ChannelId = "log" },
        ],
        MappingEnabled: true,
        PttMode: 1,
        FallbackCallsign: "Fallback",
        OverlayConfig: new VTR.Config.VrOverlayConfig(),
        HighlightActionCode: "ptt",
        HighlightProgress: 0.8f));

    Check(hud.Connected && hud.EmergencyMuted && hud.SafeOff, "HUD reflects core AppState and PttController emergency mute");
    Check(hud.CurrentChannelName == "指挥频道" && hud.PrevChannelName == "公共频道" && hud.NextChannelName == "后勤频道", "HUD wheel resolves channel names without ShellState");
    Check(hud.ListeningChannels.Count == 3 && hud.ListeningChannels.Single(c => c.IsTransmit).Id == "cmd", "HUD listening strip highlights TX channel");
    Check(hud.Speakers.Count == 2 && hud.Speakers.Any(s => s.IsSelf && s.Callsign == "Kestrel-1") && hud.Speakers.Any(s => !s.IsSelf && s.Callsign == "Viper-2"), "HUD speakers resolve callsigns from AppState without ShellState");
    Check(hud.Hints.Any(h => h.ActionLabel == "临:后勤频道"), "HUD binding hints resolve temporary channel name from AppState");

    var hudNoRight = VrHudStateBuilder.Build(new VrHudInput(
        App: appState,
        PttState: pttCtrl.State,
        IsTransmitting: false,
        EmergencyMuted: pttCtrl.EmergencyMuted,
        IsTempBorrowed: false,
        IsTempConnecting: false,
        ActiveTempChannelId: null,
        ConfiguredTempChannelId: "log",
        VoiceActivity: tracker,
        Bindings:
        [
            new InputBinding { Func = "ptt", Hand = "left" },
            new InputBinding { Func = "temporary", Hand = "right", Stick = true, ChannelId = "log" },
        ],
        MappingEnabled: true,
        PttMode: 1,
        FallbackCallsign: "Fallback",
        OverlayConfig: new VTR.Config.VrOverlayConfig(),
        HighlightActionCode: "",
        HighlightProgress: 0f,
        DisableRightHand: true));
    Check(hudNoRight.Hints.Any(h => h.KeysText == "L·靠近" && h.ActionLabel == "PTT"),
        "0-button PTT binding must render as 'L·靠近' in HUD hints");
    Check(!hudNoRight.Hints.Any(h => h.KeysText.StartsWith("R·")),
        "DisableRightHand must omit right-hand bindings from HUD hints");

    // 自由麦 HUD 状态构建与 VisualEquals 变更检测
    var hudOpenMic = VrHudStateBuilder.Build(new VrHudInput(
        App: appState,
        PttState: PttState.TRANSMITTING,
        IsTransmitting: true,
        EmergencyMuted: false,
        IsTempBorrowed: false,
        IsTempConnecting: false,
        ActiveTempChannelId: null,
        ConfiguredTempChannelId: "log",
        VoiceActivity: tracker,
        Bindings: [new InputBinding { Func = "ptt", Hand = "left", Trigger = true }],
        MappingEnabled: true,
        PttMode: 1,
        FallbackCallsign: "Fallback",
        OverlayConfig: new VTR.Config.VrOverlayConfig(),
        HighlightActionCode: "",
        HighlightProgress: 0f,
        OpenMic: true));
    var hudRegularTx = hudOpenMic with { OpenMic = false };
    Check(hudOpenMic.OpenMic && hudOpenMic.Transmitting, "HUD state must carry OpenMic flag");
    Check(!hudOpenMic.VisualEquals(hudRegularTx), "VrHudState.VisualEquals must detect OpenMic transitions");

    // ── 抢占式头像 3 槽位状态机（0.5s 滞留 + 淡出 + 180ms 向左补位）──
    var slots = new AvatarSlotManager();
    var cGreen = System.Drawing.Color.FromArgb(104, 224, 158);
    var cAmber = System.Drawing.Color.FromArgb(242, 184, 75);
    var cCyan = System.Drawing.Color.FromArgb(92, 198, 232);
    AvatarSpeakerInput MkSp(string id, string name, float rms, bool active) =>
        new(id, id, name, "cmd", "指挥频道", cAmber, "", false, rms, active);

    // 无人说话时必须完全隐藏（空列表）
    Check(slots.UpdateAndSnapshot([], 1000).Count == 0, "AvatarSlotManager must be empty when nobody speaks");

    // 4 人同时发声：先发声的前 3 人占用 0/1/2，第 4 人不挤掉正在说话的人
    var snap0 = slots.UpdateAndSnapshot([
        MkSp("u1", "Alpha", 0.7f, true),
        MkSp("u2", "Bravo", 0.5f, true),
        MkSp("u3", "Charlie", 0.6f, true),
        MkSp("u4", "Delta", 0.8f, true),
    ], 1000);
    Check(snap0.Count == 3 && snap0[0].SpeakerKey == "u1" && snap0[1].SpeakerKey == "u2" && snap0[2].SpeakerKey == "u3",
        "AvatarSlotManager must cap at 3 preemptive slots in first-come order");

    // u1 在 t=1200 停止说话；在 0.5s 滞留期内（t=1650, elapsed=450ms）必须仍以全不透明度保留在槽位 0
    var snapHold = slots.UpdateAndSnapshot([
        MkSp("u2", "Bravo", 0.5f, true),
        MkSp("u3", "Charlie", 0.6f, true),
        MkSp("u4", "Delta", 0.8f, true),
    ], 1200);
    snapHold = slots.UpdateAndSnapshot([
        MkSp("u2", "Bravo", 0.5f, true),
        MkSp("u3", "Charlie", 0.6f, true),
        MkSp("u4", "Delta", 0.8f, true),
    ], 1650);
    var u1Hold = snapHold.FirstOrDefault(c => c.SpeakerKey == "u1");
    Check(u1Hold != null && MathF.Abs(u1Hold.Alpha - 1f) < 0.01f && u1Hold.TargetSlot == 0,
        "Stopped avatar must hold full opacity for 0.5s before fading");

    // t=1800（滞留 500ms + 淡出 100ms）：u1 处于淡出过渡态（0 < Alpha < 1）
    var snapFade = slots.UpdateAndSnapshot([
        MkSp("u2", "Bravo", 0.5f, true),
        MkSp("u3", "Charlie", 0.6f, true),
        MkSp("u4", "Delta", 0.8f, true),
    ], 1800);
    var u1Fade = snapFade.FirstOrDefault(c => c.SpeakerKey == "u1");
    Check(u1Fade != null && u1Fade.Alpha > 0.1f && u1Fade.Alpha < 0.9f,
        "Stopped avatar must fade smoothly after 0.5s hold");

    // t=1900（滞留 500ms + 淡出 200ms 完成）：u1 移除，u2/u3 目标槽位左移至 0/1，u4 抢占空出的槽位 2
    var snapCompact = slots.UpdateAndSnapshot([
        MkSp("u2", "Bravo", 0.5f, true),
        MkSp("u3", "Charlie", 0.6f, true),
        MkSp("u4", "Delta", 0.8f, true),
    ], 1900);
    Check(!snapCompact.Any(c => c.SpeakerKey == "u1") && snapCompact.Count == 3,
        "Expired slot must be removed and waiting speaker u4 must claim slot 2");
    Check(snapCompact[0].SpeakerKey == "u2" && snapCompact[0].TargetSlot == 0
        && snapCompact[1].SpeakerKey == "u3" && snapCompact[1].TargetSlot == 1
        && snapCompact[2].SpeakerKey == "u4" && snapCompact[2].TargetSlot == 2,
        "Remaining avatars must compact left to slots 0..1 and new speaker fills slot 2");

    // 滑动动画中点 t=1990（90ms / 180ms）：u2/u3 处于向左平滑补位途中
    var snapMidSlide = slots.UpdateAndSnapshot([
        MkSp("u2", "Bravo", 0.5f, true),
        MkSp("u3", "Charlie", 0.6f, true),
        MkSp("u4", "Delta", 0.8f, true),
    ], 1990);
    Check(snapMidSlide[0].VisualSlotPos > 0.02f && snapMidSlide[0].VisualSlotPos < 0.98f,
        "Compacted avatar must smoothly slide left over 150-200ms");

    // 滑动结束 t=2090（>= 180ms）：u2/u3 精准落位 0 与 1
    var snapDoneSlide = slots.UpdateAndSnapshot([
        MkSp("u2", "Bravo", 0.5f, true),
        MkSp("u3", "Charlie", 0.6f, true),
        MkSp("u4", "Delta", 0.8f, true),
    ], 2090);
    Check(MathF.Abs(snapDoneSlide[0].VisualSlotPos - 0f) < 0.001f && MathF.Abs(snapDoneSlide[1].VisualSlotPos - 1f) < 0.001f,
        "Compacted avatars must settle exactly at slots 0 and 1 after slide duration");

    // ── COD 4 行滚动字幕状态机（原地刷新 + 超 4 条向上滚出淡出 + 4.5s 自然淡出）──
    var subs = new SubtitleManager();
    subs.Ingest(new SubtitlePacket("u1", "cmd", "指挥频道", "#F2B84B", "s1", "Alpha", "收到", false), 1000);
    subs.Ingest(new SubtitlePacket("u1", "cmd", "指挥频道", "#F2B84B", "s1", "Alpha", "收到，前往高地", true), 1300);
    Check(subs.ActiveCount == 1 && subs.Snapshot(1350).Single().Text == "收到，前往高地",
        "SubtitleManager must update matching utterance_id in place");

    subs.Ingest(new SubtitlePacket("u2", "pub", "公共频道", "#68E09E", "s2", "Bravo", "二排就位", true), 1500);
    subs.Ingest(new SubtitlePacket("u3", "log", "后勤频道", "#5CC6E8", "s3", "Charlie", "补给抵达", true), 1600);
    subs.Ingest(new SubtitlePacket("u4", "all", "全体广播", "#F4B242", "s4", "Cmd", "全线推进", false), 1700);
    Check(subs.ActiveCount == 4, "SubtitleManager must hold up to 4 active lines");

    // 第 5 条到达：ActiveCount 仍为 4，最旧 u1 进入向上滚出淡出态，200ms 后彻底移除
    subs.Ingest(new SubtitlePacket("u5", "cmd", "指挥频道", "#F2B84B", "s1", "Alpha", "掩护右侧", true), 1800);
    Check(subs.ActiveCount == 4, "5th subtitle must evict oldest line so active lines never exceed 4");
    var midEvict = subs.Snapshot(1880);
    var u1Exiting = midEvict.FirstOrDefault(l => l.UtteranceId == "u1");
    Check(u1Exiting != null && u1Exiting.VisualRowIndex < 0f && u1Exiting.Alpha < 1f,
        "Evicted top subtitle must scroll upward and fade out smoothly");
    var afterEvict = subs.Snapshot(2050);
    Check(afterEvict.Count == 4 && !afterEvict.Any(l => l.UtteranceId == "u1") && afterEvict.Any(l => l.UtteranceId == "u5"),
        "Evicted top subtitle must disappear after 200ms scroll animation");

    // 定稿字幕停留 4.5s 后自然淡出移除
    var stayTest = new SubtitleManager();
    stayTest.Ingest(new SubtitlePacket("f1", "pub", "公共频道", "#68E09E", "s1", "Alpha", "测试定稿", true), 5000);
    Check(stayTest.Snapshot(9000).Single().Alpha >= 0.99f, "Finalized subtitle must stay visible for 4-5 seconds");
    var fadingSub = stayTest.Snapshot(9700).Single();
    Check(fadingSub.Alpha > 0.05f && fadingSub.Alpha < 0.95f, "Finalized subtitle must fade smoothly after stay duration");
    Check(stayTest.Snapshot(10050).Count == 0, "Finalized subtitle must be removed after fade completes");

    // ── 两级开关联动：服务端关闭某功能时客户端强制停用 ──
    var serverOffHud = VrHudStateBuilder.Build(new VrHudInput(
        App: appState,
        PttState: PttState.IDLE,
        IsTransmitting: false,
        EmergencyMuted: false,
        IsTempBorrowed: false,
        IsTempConnecting: false,
        ActiveTempChannelId: null,
        ConfiguredTempChannelId: null,
        VoiceActivity: tracker,
        Bindings: [],
        MappingEnabled: true,
        PttMode: 1,
        FallbackCallsign: "Fallback",
        OverlayConfig: new VTR.Config.VrOverlayConfig(), // 本地均开启
        HighlightActionCode: "",
        HighlightProgress: 0f,
        AvatarSlots: slots,
        Subtitles: subs,
        ServerFeatures: new ServerFeatures { AvatarEnabled = false, SttEnabled = false, SttReady = false, SttActive = false }), 2100);
    Check(!serverOffHud.AvatarsFeatureEnabled && serverOffHud.AvatarList.Count == 0,
        "Server avatarEnabled=false must disable avatars even when client switch is ON");
    Check(!serverOffHud.SubtitlesFeatureEnabled && serverOffHud.SubtitleList.Count == 0,
        "Server sttActive=false must disable subtitles even when client switch is ON");

    // ── STT 48kHz -> 16kHz 降采样验证 ──
    var pcm48 = new short[960];
    Array.Fill(pcm48, (short)12000);
    byte[] pcm16 = SttClient.Downsample48kTo16kPcm16(pcm48);
    Check(pcm16.Length == 640 && BitConverter.ToInt16(pcm16, 0) == 12000,
        "48kHz 20ms (960 samples) must downsample to 16kHz 20ms (320 samples = 640 bytes)");
}

Console.WriteLine($"PASS {checks} client state / API assertions");

sealed class ScriptedHandler : HttpMessageHandler
{
    public string Response = "{}", Path = "", Body = "";
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Path = request.RequestUri!.AbsolutePath; Body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(ct);
        return new(HttpStatusCode.OK) { Content = new StringContent(Response, Encoding.UTF8, "application/json") };
    }
}
