using System.Collections.Concurrent;
using VTR.UI;
using VTR.Services;
using VTR.Config;
namespace VTR;

internal sealed partial class MainForm : Form
{
    readonly ShellState state = new();
    readonly AppState app = new();
    readonly ControlClient client = new();
    readonly SessionController control;
    readonly AppConfig config = AppConfig.Load();
    readonly ChannelFeedback feedback = new();
    readonly ChannelSounds channelSounds;
    readonly LocalPreferences preferences;
    readonly AdminActions adminActions;
    readonly RoomVoice voice = new();
    readonly AudioService audio = new();
    readonly ConcurrentDictionary<string, (float Peak, DateTime Until)> speakers = new();
    readonly VoiceActivityTracker voiceActivity = new();
    readonly PttController ptt = new();
    readonly VrInputService vr = new();
    readonly Dictionary<string, BgmService> bgms = new();
    readonly ConcurrentDictionary<string, DateTime> remoteActivity = new();
    long hudHintHighlightUntilMs;
    string hudHintHighlightAction = "";
    bool lastPttTransmitting;
    VrSnapshot vrSample = new(false, float.NaN, float.NaN, false, false, false, false, 0, 0, "等待 SteamVR");
    DateTime vrSampleAt;
    Recipe? currentRecipe;
    bool keyboardHeld, sideMouseHeld, buttonHeld, emergencyKeyHeld;
    // 借用期间的配方切换是预期内的发射目标转移，不强制释键。
    bool tempBorrowing;
    readonly ChannelBorrowPump borrow;
    DateTime lastVrRetry;
    float micPeak;
    bool shuttingDown, cleanedUp;
    DateTime lastLevels, lastBgmRefresh;
    bool refreshingBgms, refreshingMediaRecipe;
    readonly ToolTip statusTip = new();
    readonly System.Windows.Forms.Timer frame = new() { Interval = 40 };
    List<Hit> hits = [];
    Hit? pointer, dragging, channelPress;
    Point channelPressAt;
    TextBox? editor;
    Font? editorFont;
    bool releasing;
    float ScaleFactor => DeviceDpi / 96f;
    int S(float value) => (int)Math.Round(value * ScaleFactor);
    public MainForm()
    {
        Text = "VTR";
        channelSounds = new ChannelSounds(feedback);
        // 首次播报要现场创建 SAPI 语音对象（实测 100–300ms）。挪到后台预热，
        // 否则"第一次换台"仍然比后面慢一截。
        Task.Run(feedback.WarmUp);
        state.Live = app;
        preferences = new LocalPreferences(config, state); preferences.Load();
        SyncOverlayPreferences();
        audio.ApplyChannelPans(config.ChannelPans);
        audio.ApplyRadioEffects(config.RadioEffectChannels, config.RadioEffect);
        preferences.LoadDevices(AudioService.InputDevices(), AudioService.OutputDevices());
        state.Fields["address"] = Environment.GetEnvironmentVariable("VTR_CONTROL_URL") ?? config.ServerApi;
        audio.InputDeviceNumber = preferences.DeviceNumber("input"); audio.OutputDeviceNumber = preferences.DeviceNumber("output");
        state.ErrorText = ""; state.Playback = "—";
        state.SelectedRole = state.RoleMember = state.Member = "";
        state.Modals.Add("login");
        if (config.Callsign.Length == 0) state.Modals.Add("callsign");
        control = new SessionController(client, app, ApplyRecipeAsync);
        borrow = new ChannelBorrowPump(
            select: target => control.ChangeChannelAsync("select", target),
            actual: () => app.TxChannelId,
            connected: () => app.Connected,
            publisherReady: () => voice.PublisherReady,
            transferring: active => tempBorrowing = active,
            delay: ms => Task.Delay(ms),
            settled: () => voice.SetTalking(ptt.IsOn));
        borrow.Arrived += AnnounceTemporaryChannel;
        adminActions = new AdminActions(state, app, control, ShowToast);
        control.Changed += SyncState;
        control.Toast += ShowToast;
        ptt.StateChanged += _ =>
        {
            state.Talking = ptt.IsOn;
            voice.SetTalking(ptt.IsOn);
            state.PttStatus = ptt.State + " · " + ptt.Reason;
            state.PttSafeOff = ptt.State == PttState.SAFE_OFF;
            if (ptt.IsOn != lastPttTransmitting)
            {
                lastPttTransmitting = ptt.IsOn;
                vr.Overlay.EnqueueHaptic(ptt.IsOn ? VrHapticEvent.PttPress : VrHapticEvent.PttRelease);
                TriggerHudHintHighlight("ptt");
                PushHudState(force: true);
            }
        };
        voice.ConnectionLost += () => OnUi(() =>
        {
            if (!voice.PublisherReady) ptt.SetSafetyBlock("media", "发射房间断开，重连中");
            SyncState();
        });
        voice.Changed += () => OnUi(SyncState);
        voice.Connected += _ => OnUi(RefreshMediaRecipe);
        voice.CaptureFailed += CaptureFailed;
        voice.Log += Log.Info;
        vr.Updated += sample => OnUi(() => { vrSample = sample; vrSampleAt = DateTime.UtcNow; UpdatePtt(); });
        audio.CaptureFailed += CaptureFailed;
        audio.CaptureRecovered += () => OnUi(() => ptt.SetSafetyBlock("capture", null));
        audio.DeviceNotice += message => OnUi(() =>
        {
            state.Choices["input"] = state.DeviceOptions["input"][0]; config.Input = -1; ShowToast(message);
        });
        preferences.Mapping.Switch += SwitchFromVr;
        preferences.Mapping.TemporaryChanged += OnTemporaryChanged;
        voice.RemoteStarted += (key, _) => audio.AddRemote(key);
        voice.RemoteEnded += key => { audio.RemoveRemote(key); speakers.TryRemove(key, out _); voiceActivity.Remove(key); };
        voice.RemoteAudio += (key, pcm) =>
        {
            audio.PushRemote(key, pcm);
            float peak = pcm.Length == 0 ? 0 : pcm.Max(sample => Math.Abs((int)sample)) / 32768f;
            speakers[key] = (peak, DateTime.UtcNow.AddMilliseconds(150));
            voiceActivity.PushRemoteRms(key, AudioService.RmsLevel(pcm));
            if (peak > .005f) remoteActivity[key] = DateTime.UtcNow;
        };
        audio.FrameReady += pcm => { if (ptt.IsOn) voice.PushMicFrame(pcm); };
        audio.MicLevel += level =>
        {
            Volatile.Write(ref micPeak, level);
            if (app.Session?.Identity is string selfId)
                voiceActivity.PushSelfRms(app.TxChannelId ?? "", selfId, level, ptt.IsOn);
        };
        AutoScaleMode = AutoScaleMode.None; DoubleBuffered = true; KeyPreview = true;
        ClientSize = new Size(S(config.WindowWidth), S(config.WindowHeight));
        UpdateMinimum(); BackColor = Scene.Background; ForeColor = Scene.Text;
        frame.Tick += (_, _) =>
        {
            if (state.Toast.Length > 0 && DateTime.UtcNow >= state.ToastUntil) { state.Toast = ""; Invalidate(); }
            UpdatePtt();
            foreach (var activity in remoteActivity.Where(a => DateTime.UtcNow - a.Value > TimeSpan.FromSeconds(1))) remoteActivity.TryRemove(activity.Key, out _);
            foreach (var bgm in bgms.Values) { bgm.DuckingEnabled = state.Switches.GetValueOrDefault("duck"); bgm.Volume = state.Sliders["volume"] / 100; bgm.SetDucked(BgmDucking.ShouldDuck(bgm.ChannelId, ptt.IsOn, app.TxChannelId, remoteActivity, DateTime.UtcNow)); bgm.TickPlayback(); }
            if (DateTime.UtcNow - lastBgmRefresh >= TimeSpan.FromMilliseconds(100)) { lastBgmRefresh = DateTime.UtcNow; _ = RefreshBgmsAsync(); }
            if (DateTime.UtcNow - lastLevels >= TimeSpan.FromMilliseconds(200)) { lastLevels = DateTime.UtcNow; SyncState(); }
            if (vr.Overlay.WantsHudUpdates) PushHudState(force: false);
            TickWristRayInput();
            if (vr.Overlay.WantsWristUpdates) PushWristMirror(force: false);
            TickOverlayDebugUi();
        };
        Shown += (_, _) =>
        {
            vr.Start(); frame.Start();
            if (config.AutoLogin && (config.AuthMode == 0 || config.AuthSecret.Length > 0)) Activate(new Hit { Action = "connect" });
        };
        Resize += (_, _) => { FinishEdit(); Invalidate(); };
        FormClosing += ClosingAsync;
        DpiChanged += (_, _) => { FinishEdit(); UpdateMinimum(); Invalidate(); };
        MouseDown += PointerDown; MouseUp += PointerUp;
        MouseDoubleClick += async (_, e) =>
        {
            var hit = At(e.Location);
            if (e.Button != MouseButtons.Left) return;
            if (hit?.Action == "track") { await RunBgmAsync("play", hit.Value); return; }
            if (hit?.Action != "channel") return;
            // 双击＝进入：语音频道加入并发射；广播频道进入广播（独占）。
            var channel = app.Channels.FirstOrDefault(c => c.Id == hit.Value);
            if (channel == null || !channel.CanEnter) { ShowToast("无权进入该频道"); return; }
            // 广播之间切换走 select（服务端负责独占清场），join 在已有广播时会被 403。
            await SelectAsync(channel.Id);
        };
        MouseWheel += (_, e) =>
        {
            if (app.Reconnecting) return;
            float mx = e.X / ScaleFactor, my = e.Y / ScaleFactor, width = ClientSize.Width / ScaleFactor;
            int delta = -Math.Sign(e.Delta);
            if (state.Modal.Length == 0 && state.MenuKey.Length == 0 && state.Page == "broadcast" && mx >= 256 && mx < width - 276 && my >= 390 && my < 520)
            { state.BgmScroll = Math.Clamp(state.BgmScroll + delta, 0, Math.Max(0, state.BgmTracks.Count - 3)); Invalidate(); return; }
            if (state.MenuKey.Length > 0)
            { state.MenuScroll = Math.Clamp(state.MenuScroll + delta, 0, Math.Max(0, state.MenuItems.Count - Math.Max(1, (int)((ClientSize.Height / ScaleFactor - 76) / 32)))); Invalidate(); return; }
            if (state.MenuKey.Length == 0 && state.Modal == "edit")
            { state.EditRoleScroll = Math.Clamp(state.EditRoleScroll + delta, 0, Math.Max(0, (state.CatalogRoles.Count() + 3) / 4 - 2)); Invalidate(); return; }
            if (state.Modal.Length == 0 && state.MenuKey.Length == 0 && state.Page == "roles")
            {
                if (mx < 216) state.RoleScroll = Math.Clamp(state.RoleScroll + delta, 0, Math.Max(0, state.AvailableRoles.Count() - Math.Max(1, (int)((ClientSize.Height / ScaleFactor - 44 - 56 - 100) / 40))));
                else if (mx >= width - 276) state.RoleMemberScroll = Math.Clamp(state.RoleMemberScroll + delta, 0, Math.Max(0, state.MembersInRole.Count() - Math.Max(1, (int)((ClientSize.Height / ScaleFactor - 44 - 56 - 110) / 36))));
                else if (my >= 56 + 316 && my < 56 + 474) state.RoleChannelScroll = Math.Clamp(state.RoleChannelScroll + delta, 0, Math.Max(0, app.Channels.Count - 5));
                Invalidate(); return;
            }
            if (state.Modal.Length == 0 && state.MenuKey.Length == 0 && state.Page == "admin" && mx > 240 && mx < width - 260)
            { state.AdminChannelScroll = Math.Clamp(state.AdminChannelScroll + delta, 0, Math.Max(0, app.Channels.Count - 3)); Invalidate(); return; }
            if (!app.Reconnecting && state.Modal.Length == 0 && state.MenuKey.Length == 0 && e.X / ScaleFactor < 280)
            { state.ChannelScroll = Math.Max(0, state.ChannelScroll - Math.Sign(e.Delta) * 3); Invalidate(); }
            if (!app.Reconnecting && state.Modal.Length == 0 && state.MenuKey.Length == 0 && e.X / ScaleFactor >= ClientSize.Width / ScaleFactor - 260)
            {
                if (state.TreeMode)
                {
                    int rows = Math.Max(1, (int)((ClientSize.Height / ScaleFactor - 28 - 108) / 40));
                    state.RosterScroll = Math.Clamp(state.RosterScroll - Math.Sign(e.Delta) * 3, 0, Math.Max(0, state.Roster.Count - rows));
                }
                else state.ScrollMembers(-Math.Sign(e.Delta) * 3, ClientSize.Height / ScaleFactor);
                Invalidate();
            }
        };
        MouseMove += (_, e) =>
        {
            if (channelPress is { } press && e.Button == MouseButtons.Left)
            {
                if (!state.ChannelDragging && Math.Abs(e.X - channelPressAt.X) + Math.Abs(e.Y - channelPressAt.Y) > 8)
                {
                    string? kind = app.Channels.FirstOrDefault(c => c.Id == press.Value)?.Kind;
                    if (kind != null) { state.ChannelDragging = true; state.DragChannel = press.Value; state.DragKind = kind; }
                }
                if (state.ChannelDragging)
                {
                    state.DragIndex = DropIndex(e.Y / ScaleFactor, state.DragKind, state.DragChannel);
                    Invalidate(); return;
                }
            }
            if (dragging is not null)
            {
                if (dragging.Action == "member-scroll") state.DragMembers(dragging, e.Y / ScaleFactor);
                else if (dragging.Action == "roster-scroll") state.RosterScroll = (int)MathF.Round(Math.Clamp((e.Y / ScaleFactor - dragging.Bounds.Top) / dragging.Bounds.Height, 0, 1) * dragging.Max);
                else if (dragging.Action == "roles-channel-scroll") state.RoleChannelScroll = (int)MathF.Round(Math.Clamp((e.Y / ScaleFactor - dragging.Bounds.Top) / dragging.Bounds.Height, 0, 1) * dragging.Max);
                else if (dragging.Action == "bgm-seek") state.BgmProgress = Math.Clamp((e.X / ScaleFactor - dragging.Bounds.Left) / dragging.Bounds.Width, 0, 1);
                else state.Drag(dragging, e.X / ScaleFactor);
                if (dragging.Value == "cache") ApplyBgmCacheLimit();
                if (dragging.Value.StartsWith("ovl-")) SaveOverlaySlidersAndToggles(liveDrag: true);
                Invalidate(); return;
            }
            var hit = At(e.Location);
            string hover = PrototypeScene.MappingHover(state, e.X / ScaleFactor, e.Y / ScaleFactor, ClientSize.Width / ScaleFactor);
            if (state.Hover != hover) { state.Hover = hover; Invalidate(); }
            Cursor = hit?.Action == "channel" && app.Channels.FirstOrDefault(c => c.Id == hit.Value)?.CanEnter != true ? Cursors.No : hit?.Action == "field" ? Cursors.IBeam : hit is null ? Cursors.Default : Cursors.Hand;
        };
        MouseLeave += (_, _) => { state.Hover = ""; Invalidate(); };
        MouseCaptureChanged += (_, _) =>
        {
            if (!Capture && !releasing)
            {
                sideMouseHeld = buttonHeld = false; ptt.ReleaseSource(PttSource.MOUSE); ReleasePointer(); UpdatePtt();
                state.ChannelDragging = false; state.DragChannel = ""; state.DragKind = ""; state.DragIndex = -1; channelPress = null;
            }
        };
        Deactivate += (_, _) =>
        {
            keyboardHeld = sideMouseHeld = emergencyKeyHeld = false; ReleasePointer();
            ptt.ReleaseSource(PttSource.KEYBOARD); ptt.ReleaseSource(PttSource.MOUSE);
            UpdatePtt(); Invalidate();
        };
    }
    async void RefreshMediaRecipe()
    {
        if (refreshingMediaRecipe || !app.Connected || shuttingDown) return;
        refreshingMediaRecipe = true;
        try { await control.RefreshRecipeAsync(); }
        finally { refreshingMediaRecipe = false; }
    }
    void CaptureFailed(string reason)
    {
        // Close the track on the capture thread before waiting for the next UI tick.
        voice.SetTalking(false);
        OnUi(() => { ptt.SetSafetyBlock("capture", reason); SyncState(); });
    }
    void SwitchFromVr(int direction)
    {
        TriggerHudHintHighlight(direction > 0 ? "next" : "previous");
        Activate(new Hit { Action = "switch-channel", Value = direction > 0 ? "next" : "prev" });
    }
    void UpdatePtt()
    {
        if (shuttingDown) return;
        ptt.OnThresholdM = state.Sliders["enter"]; ptt.OffThresholdM = Math.Max(ptt.OnThresholdM, state.Sliders["exit"]);
        ptt.DebounceMs = (int)state.Sliders["debounce"];
        ptt.SetSource(PttSource.KEYBOARD, keyboardHeld);
        ptt.SetSource(PttSource.MOUSE, buttonHeld || sideMouseHeld);
        // 只是没连上不等于安全事件：重连才拦，未连接就让状态停在待机（顶栏另有离线提示）。
        ptt.SetSafetyBlock("session", app.Reconnecting ? "控制连接断开，重连中" : null);
        var talk = currentRecipe?.Talk;
        // 没有发射目标时本来就不该发射，此时缺发射房间不是安全事件；只有「想发而发不了」才拦。
        bool wantsTalk = app.Connected && talk != null;
        // 借用期间新旧发射房间正在交接，短暂没有可发布房间是预期内的，不算安全事件。
        ptt.SetSafetyBlock("media", !wantsTalk || voice.PublisherReady || tempBorrowing ? null : "无可用发射房间");
        bool denied = talk != null && (!talk.TalkAllowed || app.Channels.FirstOrDefault(c => c.Id == talk.ChannelId)?.CanTransmit != true);
        ptt.SetSafetyBlock("permission", app.SelfMuted ? "服务器已禁言" : denied ? "无发射权限" : null);
        if (!wantsTalk) ptt.SetSafetyBlock("capture", null);
        else if (!audio.Capturing && !ptt.HasSafetyBlock("capture")) ptt.SetSafetyBlock("capture", "麦克风未就绪/设备丢失");
        // 只有「连上了但突然没数据」才算追踪中断；SteamVR 没起来时保留服务自己的稳定文案，避免来回跳。
        bool stale = DateTime.UtcNow - vrSampleAt >= TimeSpan.FromMilliseconds(250);
        var raw = (!stale || !vr.IsInitialized) ? vrSample : vrSample with
        { HmdValid = false, LeftDist = float.NaN, RightDist = float.NaN, Status = "追踪数据中断" };
        if (config.MappingEnabled)
        {
            // 四功能映射接管 VR：发射/切换/临时频道都由 InputMapping 判定（固定门控）。
            ptt.ManualOnly = true;
            preferences.Mapping.Update(raw);
            ptt.SetSource(PttSource.VR, preferences.Mapping.TransmitHeld);
        }
        else
        {
            ptt.ManualOnly = false;
            ptt.SetSource(PttSource.VR, false);
            ptt.TriggerMode = (PttTrigger)Math.Clamp(config.PttMode, 0, 3);
        }
        ptt.ObserveSafety(raw, ptt.ManualPtt);
        ptt.Update(raw);
        state.Talking = ptt.IsOn; state.PttSafeOff = ptt.State == PttState.SAFE_OFF;
        state.PttStatus = ptt.State + " · " + ptt.Reason;
        state.VrStatus = raw.Status; state.VrReady = raw.HmdValid;
        state.LeftDistance = float.IsFinite(raw.LeftDist) ? raw.LeftDist : null;
        state.RightDistance = float.IsFinite(raw.RightDist) ? raw.RightDist : null;
        state.VrDebug = $"L {DistanceText(state.LeftDistance)} R {DistanceText(state.RightDistance)} · 按键：{vr.KeySourceLabel} · 命中：{preferences.Mapping.HitFunction} · PTT {(ptt.IsOn ? "发射中" : "待机")}";
        state.VrDebugTarget = preferences.Mapping.HitFunction == "无" ? "→ 无命中"
            : $"→ {preferences.Mapping.HitFunction}（{(app.TxChannelId is string tx ? state.ChannelName(tx) : "无发射目标")}）";
        state.VrUnavailable = !vr.IsInitialized;
        state.VrNeedsElevation = vr.NeedsElevation;
        state.VrHint = vr.NeedsElevation ? "点下方按钮以管理员身份重启 VTR（不会动 SteamVR）"
            : vr.NeedsSteamVrRestart ? "SteamVR 命名空间不可用，请手动重启 SteamVR 后点重试"
            : vr.LastError.Length == 0 ? (vr.ActionInputError.Length > 0
                ? "按键回落 legacy（可能读不到扳机）：" + vr.ActionInputError
                : vr.RegistrationNote.Length > 0 ? vr.RegistrationNote
                : "正在自动重试（每 5 秒）")
            : vr.LastError.Contains("121") ? vr.LastError + "（请先检查 VDXR 运行时与提权）"
            : vr.LastError;
        if (!vr.IsInitialized && DateTime.UtcNow - lastVrRetry >= TimeSpan.FromSeconds(5))
        { lastVrRetry = DateTime.UtcNow; vr.RequestRetry(); }
    }
    static string DistanceText(float? meters) => meters is float value ? value.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + "m" : "—";
    static string? CallsignError(string callsign) => callsign.Length is < 2 or > 16
        ? "呼号长度需为 2–16 个字符"
        : callsign.Any(char.IsControl) ? "呼号不能包含控制字符" : null;
    // 临时频道借用：按住时把发射目标切到该频道，松开/离开范围切回原目标。
    // 借用不改变成员关系（只 select 已加入频道），也不走强制释键路径。
    void OnTemporaryChanged(string? channel)
    {
        if (channel != null && !CanBorrowChannel(channel)) return;
        TriggerHudHintHighlight("temporary");
        vr.Overlay.EnqueueHaptic(VrHapticEvent.SwitchChannel);
        if (channel == null) borrow.Release(); else borrow.Borrow(channel, app.TxChannelId);
        _ = borrow.PumpAsync();
        PushHudState(force: true);
    }
    bool CanBorrowChannel(string channel) => app.Connected && app.Listening.Contains(channel)
        && !(currentRecipe?.Talk is { } target && app.Channels.FirstOrDefault(c => c.Id == target.ChannelId)?.Kind == "broadcast");
    void OnUi(Action action)
    {
        if (shuttingDown || IsDisposed || !IsHandleCreated) return;
        if (InvokeRequired) { try { BeginInvoke(() => OnUi(action)); } catch (InvalidOperationException) { } }
        else action();
    }
    void ShowToast(string message) { state.Toast = message; state.ToastUntil = DateTime.UtcNow.AddSeconds(3); Invalidate(); }
    void SyncState()
    {
        if (shuttingDown) return;
        if (app.SelfMuted) ptt.SetSafetyBlock("permission", "服务器已禁言");
        if (!app.Connected) { ptt.SetSafetyBlock("session", app.Reconnecting ? "控制连接断开，重连中" : "离线"); }
        if (app.Reconnecting) { FinishEdit(); ReleasePointer(); state.CloseMenu(); }
        statusTip.SetToolTip(this, ptt.State == PttState.SAFE_OFF ? state.PttStatus : "");
        state.MicLevel = audio.Capturing ? Volatile.Read(ref micPeak) : null;
        var connected = voice.ConnectedIds;
        state.RoomStatus = currentRecipe == null ? "talk 0 / listen 0 / bindings 0" :
            $"talk {(currentRecipe.Talk != null && connected.Contains(currentRecipe.Talk.ChannelId) ? 1 : 0)} / listen {(currentRecipe.Listen ?? []).DistinctBy(r => r.ChannelId).Count(r => connected.Contains(r.ChannelId))} / bindings {currentRecipe.Bindings.DistinctBy(r => r.ChannelId).Count(r => connected.Contains(r.ChannelId))}";
        state.MediaReconnecting = app.Connected && connected.Count < voice.RoomCount;
        audio.SetBroadcastChannels(app.Channels.Where(c => c.Kind == "broadcast").Select(c => c.Id));
        audio.SetVoiceChannels(app.Channels.Where(c => c.Kind != "broadcast").Select(c => c.Id));
        LiveShell.Sync(state, app, m => speakers.TryGetValue(m.ChannelId + "|" + m.Identity, out var sample) && sample.Until > DateTime.UtcNow ? sample.Peak : 0);
        // 广播页只能从广播频道进入；离开广播就回大厅（v1.5）。
        if (state.Page == "broadcast" && !(state.IsBroadcast && state.Listening)) state.Page = "lobby";
        SyncBgmView();
        PushHudState(force: true);
        if (state.Modal == "vr-overlay") TickOverlayDebugUi();
        Invalidate();
    }
    async Task ApplyRecipeAsync(Recipe recipe, JoinResult session)
    {
        // 借用期间的配方切换是预期内的发射目标转移，不强制释键；
        // 权限/媒体资格仍由安全块兜底。
        if (!tempBorrowing) ptt.ReleaseForRouteChange("频道配方更新，请释放 PTT");
        audio.SetBroadcastChannels(app.Channels.Where(c => c.Kind == "broadcast").Select(c => c.Id));
        audio.SetVoiceChannels(app.Channels.Where(c => c.Kind != "broadcast").Select(c => c.Id));
        currentRecipe = recipe;
        await voice.ApplyRecipeAsync(recipe.Rooms(), session.Identity, session.ServerWs);
        SyncBgms(recipe);
    }
    async Task SelectAsync(string id)
    {
        await control.SelectWithFeedbackAsync(id, AnnounceChannel, async () =>
        {
            // 播报已触发；先放弃借用，再让已发出的借用包跑完。
            borrow.Release(); borrow.Reset();
            ptt.ReleaseForRouteChange("切换频道，请释放 PTT");
            await WaitForBorrowIdleAsync();
        });
        SyncState();
    }

    /// <summary>
    /// 等借用的在途切换收尾。
    ///
    /// 控制层同一时刻只允许一个频道操作（Busy），借用包没落地就切台会被直接丢弃，
    /// 但也不能无限等：泵最多等 PublisherTimeoutMs 的发射房间，再留一轮重试的余量。
    /// 超时就继续切台——用户的手动选择优先于一次没落地的借用。
    /// </summary>
    async Task WaitForBorrowIdleAsync()
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(ChannelBorrowPump.PublisherTimeoutMs + ChannelBorrowPump.RetryDelayMs * 2);
        while (borrow.Pumping && DateTime.UtcNow < deadline)
            await Task.Delay(ChannelBorrowPump.PublisherPollMs);
    }

    /// <summary>
    /// 换台播报。鼠标点列表、键盘切换、VR 握持/摇杆切换都会走到这里。
    ///
    /// 模式来自设置页「切台播报」：0 关 / 1 提示音 / 2 简称 / 3 全名 / 4 提示音+简称。
    /// 只走本机扬声器（SAPI），绝不进麦克风帧——播报内容不能被队友听到。
    /// </summary>
    void AnnounceChannel(string id)
    {
        try
        {
            string full = state.ChannelName(id);
            channelSounds.Stop();
            feedback.Play(config.Feedback,
                ChannelAnnouncement.ShortName(id, full, config.ShortNames), full);
        }
        catch (Exception ex) { Log.Warn("换台播报失败：" + ex.GetType().Name); }
    }
    void AnnounceTemporaryChannel(string id)
    {
        try
        {
            string full = state.ChannelName(id);
            channelSounds.Enabled = config.TempFeedback != 0;
            channelSounds.PlayChannel(id, config.TempSounds.GetValueOrDefault(id), config.Feedback,
                ChannelAnnouncement.ShortName(id, full, config.ShortNames), full);
        }
        catch (Exception ex) { Log.Warn("临时频道播报失败：" + ex.GetType().Name); }
    }
    async void Activate(Hit hit, bool shift = false, bool controlKey = false)
    {
        if (!hit.Enabled || shuttingDown) return;
        try
        {
            if (await ActivateBgmAsync(hit)) { SyncState(); return; }
            if (ActivateOverlayDebug(hit)) { SyncState(); return; }
            if (await adminActions.ActivateAsync(hit)) { SyncState(); return; }
            switch (hit.Action)
            {
                case "connect":
                    if (CallsignError(state.Fields["callsign"].Trim()) is { } callsignProblem)
                    { state.ErrorText = callsignProblem; state.Open("callsign"); break; }
                    if (await control.ConnectAsync(state.Fields["address"], state.Choices["auth"], state.Fields["callsign"], state.Fields["token"], state.Fields["username"], state.Fields["password"]))
                    {
                        state.Modals.Clear(); state.Page = "lobby";
                        // Join carries the same audioCacheLimitMB as /api/server/info.
                        localBgmCacheLimit = null;
                        state.Sliders["cache"] = app.Session!.CacheLimitMb;
                        await RefreshBgmsAsync();
                        audio.StartPlayback(); audio.StartCapture();
                        preferences.SaveSettings();
                    }
                    state.ErrorText = app.Error; break;
                case "test":
                    if (Uri.TryCreate(state.Fields["address"], UriKind.Absolute, out var url) && url.Scheme is "http" or "https")
                    { using var probe = new ControlClient { BaseUrl = state.Fields["address"].TrimEnd('/') }; var info = await probe.ServerInfoAsync(); state.ErrorText = "已连接：" + info.Name; }
                    else state.ErrorText = "网络错误";
                    break;
                case "channel":
                    if (app.Channels.FirstOrDefault(c => c.Id == hit.Value)?.CanEnter != true) ShowToast("无权进入该频道");
                    else { state.Selected = hit.Value; }
                    break;
                case "join-tx": await SelectAsync(state.Selected); break;
                case "join-listen": ptt.ReleaseForRouteChange("频道变更，请释放 PTT"); state.CloseMenu(); await this.control.ChangeChannelAsync("join", state.Selected); break;
                case "leave": ptt.ReleaseForRouteChange("离开频道，请释放 PTT"); state.CloseMenu(); await this.control.ChangeChannelAsync("leave", state.Selected); break;
                case "channel-up":
                case "channel-down":
                    var ordered = app.Channels.FirstOrDefault(c => c.Id == hit.Value);
                    if (ordered == null || !state.Admin) break;
                    var order = app.Channels.Where(c => c.Kind == ordered.Kind).Select(c => c.Id).ToList();
                    int at = order.IndexOf(hit.Value), to = at + (hit.Action == "channel-up" ? -1 : 1);
                    if (at < 0 || to < 0 || to >= order.Count) break;
                    (order[at], order[to]) = (order[to], order[at]);
                    state.CloseMenu();
                    await ReorderAsync(ordered.Kind, order);
                    break;
                case "switch-channel":
                    var channels = app.Channels.Where(c => c.Kind != "broadcast" && c.CanEnter && c.CanTransmit && app.Listening.Contains(c.Id)).ToArray();
                    if (channels.Length > 0)
                    {
                        int i = Array.FindIndex(channels, c => c.Id == app.TxChannelId);
                        string nextId = channels[(i + (hit.Value == "next" ? 1 : channels.Length - 1) + channels.Length) % channels.Length].Id;
                        vr.Overlay.EnqueueHaptic(VrHapticEvent.SwitchChannel);
                        TriggerHudHintHighlight(hit.Value == "next" ? "next" : "previous");
                        await SelectAsync(nextId);
                    }
                    break;
                case "logout":
                    ptt.ForceOff("已退出"); keyboardHeld = sideMouseHeld = buttonHeld = false; ptt.ReleaseSource(PttSource.ALL);
                    borrow.Reset();
                    await voice.LeaveAllAsync(); audio.StopCapture(); audio.StopPlayback(); StopBgms(); currentRecipe = null;
                    await this.control.LogoutAsync(); state.Modals.Clear(); state.Open("login"); state.ErrorText = ""; speakers.Clear(); voiceActivity.Clear(); remoteActivity.Clear(); PushHudState(force: true); break;
                case "reconnect": this.control.Disconnect(); break;
                case "click" when hit.Value == "save-settings":
                    preferences.SaveSettings();
                    audio.ApplyRadioEffects(config.RadioEffectChannels, config.RadioEffect);
                    ApplyBgmCacheLimit();
                    audio.SetInputDevice(preferences.DeviceNumber("input")); audio.StopPlayback();
                    audio.OutputDeviceNumber = preferences.DeviceNumber("output");
                    foreach (var bgm in bgms.Values) bgm.ConfigureOutput(audio.OutputDeviceNumber);
                    if (app.Connected) { audio.StartPlayback(); audio.StartCapture(); }
                    ShowToast("设置已保存"); break;
                case "click" when hit.Value == "cancel-settings":
                    preferences.Load();
                    audio.ApplyChannelPans(config.ChannelPans);
                    audio.ApplyRadioEffects(config.RadioEffectChannels, config.RadioEffect);
                    preferences.LoadDevices(AudioService.InputDevices(), AudioService.OutputDevices()); ApplyBgmCacheLimit(); ShowToast("已取消更改"); break;
                case "click" when hit.Value == "tone":
                    if (!audio.PlayTestTone()) ShowToast("音频输出未就绪"); break;
                case "channel-pan": case "channel-effect": case "radio-effect": case "temporary-sound":
                case "toggle" when hit.Value == "temp-feedback":
                    state.Activate(hit);
                    preferences.SaveAudioPreferences();
                    audio.ApplyChannelPans(config.ChannelPans);
                    audio.ApplyRadioEffects(config.RadioEffectChannels, config.RadioEffect);
                    channelSounds.Enabled = config.TempFeedback != 0;
                    if (!channelSounds.Enabled) channelSounds.Stop();
                    break;
                case "temporary-menu": case "add-temporary": case "delete-temporary":
                    state.Activate(hit);
                    if (hit.Action != "temporary-menu") SaveMappingPreferences();
                    break;
                case "click" when hit.Value == "refresh": await this.control.RefreshNowAsync(); break;
                case "promote":
                    string uname = state.Fields["username"].Trim();
                    string pw1 = state.Fields["password"], pw2 = state.Fields["password2"];
                    if (uname.Length is < 2 or > 16) { state.ErrorText = "用户名长度 2–16"; break; }
                    if (pw1.Length < 6) { state.ErrorText = "密码至少 6 位"; break; }
                    if (pw1 != pw2) { state.ErrorText = "两次输入的密码不一致"; break; }
                    if (!await this.control.AccountAsync(c => c.PromoteAsync(uname, pw1)))
                    { state.ErrorText = "转正未完成，请查看提示"; break; }
                    state.ErrorText = ""; state.Fields["password"] = ""; state.Fields["password2"] = "";
                    state.CloseModal(); ShowToast("已转正：账号 ID 与角色保留，之后可用账号密码登录"); break;
                case "change-password":
                    string oldPw = state.Fields["old_password"], newPw = state.Fields["new_password"], newPw2 = state.Fields["new_password2"];
                    if (newPw.Length < 6) { state.ErrorText = "新密码至少 6 位"; break; }
                    if (newPw != newPw2) { state.ErrorText = "两次输入的新密码不一致"; break; }
                    if (!await this.control.AccountAsync(c => c.ChangePasswordAsync(oldPw, newPw)))
                    { state.ErrorText = "修改未完成，请查看提示"; break; }
                    state.ErrorText = ""; state.Fields["old_password"] = ""; state.Fields["new_password"] = ""; state.Fields["new_password2"] = "";
                    state.CloseModal(); ShowToast("密码已更新"); break;
                case "save-callsign":
                    string name = state.Fields["callsign"].Trim();
                    string? problem = CallsignError(name);
                    if (problem != null) { state.ErrorText = problem; break; }
                    config.Callsign = name; config.Save();
                    state.Fields["callsign"] = name;
                    state.ErrorText = ""; state.CloseModal();
                    break;
                case "ptt": buttonHeld = true; UpdatePtt(); break;
                case "vr-elevate":
                    // 只重启 VTR 自己（UAC 提升），不碰 SteamVR —— 指挥官的 SteamVR 提权是有原因的。
                    if (Elevation.RestartElevated(m => Log.Info(m)))
                    {
                        // 新实例已拉起，旧实例立即退出，避免两个进程抢同一个 OpenVR 会话。
                        shuttingDown = true;
                        BeginInvoke(Close);
                    }
                    else ShowToast("未获得管理员权限，VR 按键仍不可用");
                    break;
                case "emergency":
                    state.Emergency = !state.Emergency;
                    if (state.Emergency) ptt.ForceOff("manual"); else ptt.ClearEmergency();
                    UpdatePtt(); break;
                case "close" when state.Modal is "callsign" or "account": state.ErrorText = ""; state.Activate(hit); break;
                case "page": case "modal": case "close": case "radio": case "dropdown": case "choose": case "toggle": case "hand":
                case "member": case "roster": case "admin-channel": case "temporary-scroll":
                    if (hit.Action == "close" && app.Session == null && state.Modal == "login") break;
                    state.Activate(hit, shift, controlKey);
                    if (hit.Action == "modal" && hit.Value == "vr-overlay") SyncOverlayControlsFromConfig();
                    if (hit.Action == "toggle" && hit.Value.StartsWith("ovl-")) SaveOverlaySlidersAndToggles(liveDrag: false);
                    if (hit.Action == "hand" || hit.Action == "toggle" && (hit.Value.StartsWith("map:") || hit.Value.StartsWith("temp:")) || hit.Action == "radio" && hit.Value.StartsWith("announce|"))
                        SaveMappingPreferences();
                    break;
                default: ShowToast("此功能将在后续接入"); break;
            }
            SyncState();
        }
        catch (Exception ex) { state.ErrorText = ex is ControlClient.ApiException || ex is IOException || ex is UnauthorizedAccessException ? ex.Message : SessionController.ErrorMessage(ex); ShowToast(state.ErrorText); }
    }
    async void ClosingAsync(object? sender, FormClosingEventArgs e)
    {
        if (cleanedUp) return;
        e.Cancel = true;
        if (shuttingDown) return;
        shuttingDown = true; frame.Stop(); ptt.ForceOff("程序退出");
        config.WindowWidth = Math.Max(960, (int)Math.Round(ClientSize.Width / ScaleFactor));
        config.WindowHeight = Math.Max(700, (int)Math.Round(ClientSize.Height / ScaleFactor));
        try { config.Save(); } catch (Exception ex) { Log.Error("保存窗口尺寸失败：" + ex.GetType().Name); }
        // VR 收尾要等 Shutdown 走完（最长 8 s），放到后台线程等，主窗口不能冻住。
        // 这是防「退出后 SteamVR 命名空间卡 CLOSING、下次全报 121」的关键一步。
        try { await Task.Run(() => vr.Dispose()); } catch (Exception ex) { Log.Error("VR 收尾失败：" + ex.GetType().Name); }
        try { audio.Dispose(); StopBgms(); await control.DisposeAsync(); await voice.DisposeAsync(); }
        catch (Exception ex) { Log.Error("关闭失败：" + ex.GetType().Name); }
        cleanedUp = true; Close();
    }
    void UpdateMinimum() => MinimumSize = new Size(S(960) + Width - ClientSize.Width, S(700) + Height - ClientSize.Height);
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var canvas = new GdiCanvas(e.Graphics);
        using var scene = new Scene(canvas, ClientSize, ScaleFactor, state);
        PrototypeScene.Draw(scene, state); hits = scene.Hits;
    }
    Hit? At(Point p) => hits.LastOrDefault(h => h.Enabled && h.Bounds.Contains(p.X / ScaleFactor, p.Y / ScaleFactor));
    void PointerDown(object? sender, MouseEventArgs e)
    {
        if (e.Button is MouseButtons.XButton1 or MouseButtons.XButton2)
        {
            if (CanUseManualPtt() && config.MousePttButton == (e.Button == MouseButtons.XButton1 ? 1 : 2)) { sideMouseHeld = true; Capture = true; UpdatePtt(); }
            return;
        }
        FinishEdit(); Focus();
        var hit = At(e.Location);
        if (e.Button == MouseButtons.Left && hit?.Action == "channel" && state.Admin && state.TreeMode)
        { channelPress = hit; channelPressAt = e.Location; state.ChannelDragging = false; state.DragIndex = -1; }
        else if (e.Button == MouseButtons.Left) channelPress = null;
        if (e.Button == MouseButtons.Right)
        {
            if (hit is not null) state.ContextMenu(hit, new(e.X / ScaleFactor, e.Y / ScaleFactor));
            Invalidate(); return;
        }
        if (e.Button != MouseButtons.Left) return;
        if (state.MenuKey.Length > 0 && hit is null)
        {
            // A disabled menu entry consumes the click without selecting or dismissing it.
            if (hits.Any(h => !h.Enabled && h.Bounds.Contains(e.X / ScaleFactor, e.Y / ScaleFactor))) return;
            state.CloseMenu(); Invalidate(); return;
        }
        if (hit is null) { state.Focus = ""; Invalidate(); return; }
        // 频道行左侧三角：只折叠/展开，不改变选中。
        if (hit.Action == "channel" && e.X / ScaleFactor < 30) { channelPress = null; state.ToggleCollapsed(hit.Value); Invalidate(); return; }
        pointer = hit; state.Focus = hit.Key; state.Pressed = hit.Key;
        if (hit.Action == "mic-test") { audio.MonitorMic = true; state.Notify("测试麦克风"); Capture = true; Invalidate(); return; }
        if (hit.Action == "field") { state.Notify(hit.Label); Edit(hit); pointer = null; state.Pressed = ""; }
        else if (hit.Action is "slider" or "member-scroll" or "roster-scroll" or "roles-channel-scroll" or "bgm-seek")
        {
            dragging = hit; Capture = true; state.Notify(hit.Label);
            if (hit.Action == "member-scroll") state.DragMembers(hit, e.Y / ScaleFactor);
            else if (hit.Action == "roster-scroll") state.RosterScroll = (int)MathF.Round(Math.Clamp((e.Y / ScaleFactor - hit.Bounds.Top) / hit.Bounds.Height, 0, 1) * hit.Max);
            else if (hit.Action == "roles-channel-scroll") state.RoleChannelScroll = (int)MathF.Round(Math.Clamp((e.Y / ScaleFactor - hit.Bounds.Top) / hit.Bounds.Height, 0, 1) * hit.Max);
            else if (hit.Action == "bgm-seek") { state.Seeking = true; state.BgmProgress = Math.Clamp((e.X / ScaleFactor - hit.Bounds.Left) / hit.Bounds.Width, 0, 1); }
            else { state.Drag(hit, e.X / ScaleFactor); if (hit.Value == "cache") ApplyBgmCacheLimit(); }
        }
        else { Capture = true; if (hit.Hold) Activate(hit); }
        Invalidate();
    }
    void PointerUp(object? sender, MouseEventArgs e)
    {
        if (e.Button is MouseButtons.XButton1 or MouseButtons.XButton2) { sideMouseHeld = false; releasing = true; Capture = false; releasing = false; UpdatePtt(); return; }
        if (e.Button != MouseButtons.Left) return;
        if (state.ChannelDragging)
        {
            string kind = state.DragKind, moved = state.DragChannel;
            var ids = app.Channels.Where(c => c.Kind == kind).Select(c => c.Id).ToList();
            ids.Remove(moved);
            ids.Insert(Math.Clamp(state.DragIndex, 0, ids.Count), moved);
            state.ChannelDragging = false; state.DragChannel = ""; state.DragKind = ""; state.DragIndex = -1;
            channelPress = null; ReleasePointer();
            _ = ReorderAsync(kind, ids);
            Invalidate(); return;
        }
        var clicked = pointer;
        if (clicked?.Action == "mic-test") { audio.MonitorMic = false; ReleasePointer(); Invalidate(); return; }
        if (dragging?.Action == "bgm-seek")
        {
            // 松开才提交，避免拖动过程反复打服务端。
            int duration = (int)Math.Max(1, state.BgmDurationMs);
            int offset = (int)Math.Clamp(state.BgmProgress * duration, 0, duration - 1);
            state.Seeking = false;
            if (SelectedBgm is { } seeking) _ = SeekAndRefreshAsync(seeking, offset);
        }
        if (clicked is not null && !clicked.Hold && dragging is null && clicked.Bounds.Contains(e.X / ScaleFactor, e.Y / ScaleFactor)) Activate(clicked, (ModifierKeys & Keys.Shift) != 0, (ModifierKeys & Keys.Control) != 0);
        bool saveMapping = dragging?.Action == "slider" && dragging.Value is "enter" or "exit" or "debounce";
        bool saveOverlay = dragging?.Action == "slider" && dragging.Value.StartsWith("ovl-");
        ReleasePointer();
        if (saveMapping) SaveMappingPreferences();
        if (saveOverlay) SaveOverlaySlidersAndToggles(liveDrag: false);
        Invalidate();
    }
    int DropIndex(float y, string kind, string dragId)
    {
        var rows = state.ChannelRects.Where(r => r.Kind == kind && r.Id != dragId).ToArray();
        int index = 0;
        foreach (var row in rows) if (y > (row.Top + row.Bottom) / 2) index++;
        return index;
    }

    async Task ReorderAsync(string kind, List<string> ids)
    {
        if (!state.Admin || !app.Connected) return;
        if (await control.AdminAsync(c => c.ReorderChannelsAsync(kind, ids.ToArray())))
        { await control.RefreshNowAsync(); ShowToast("频道顺序已保存"); }
    }

    async Task SeekAndRefreshAsync(BgmService bgm, int offset)
    {
        try { await bgm.SeekAsync(offset); }
        catch (Exception ex) { ShowToast(SessionController.ErrorMessage(ex)); }
        finally { SyncState(); Invalidate(); }
    }
    void SaveMappingPreferences()
    {
        // Mapping 实例在保存后保持不变，Switch / TemporaryChanged 订阅依然有效。
        try { ShowToast(preferences.SaveMappings()); SyncOverlayPreferences(); }
        catch (Exception ex) { ShowToast("保存失败：" + ex.Message); }
    }
    void ReleasePointer()
    {
        releasing = true; Capture = false; releasing = false;
        if (pointer?.Hold == true) { buttonHeld = false; ptt.SetSource(PttSource.MOUSE, sideMouseHeld); UpdatePtt(); }
        pointer = dragging = null; state.Pressed = "";
    }
    void Edit(Hit hit)
    {
        keyboardHeld = sideMouseHeld = false; ptt.ReleaseSource(PttSource.KEYBOARD); ptt.ReleaseSource(PttSource.MOUSE); UpdatePtt();
        editorFont = new Font("Microsoft YaHei UI", 14 * ScaleFactor, FontStyle.Regular, GraphicsUnit.Pixel);
        editor = new TextBox
        {
            Text = state.Fields.GetValueOrDefault(hit.Value, ""), Font = editorFont, BorderStyle = BorderStyle.None,
            BackColor = Scene.Background, ForeColor = Scene.Text, AccessibleName = hit.Label,
            Bounds = new Rectangle(S(hit.Bounds.X + 8), S(hit.Bounds.Y + 7), S(hit.Bounds.Width - 16), S(22)),
            UseSystemPasswordChar = hit.Value is "password" or "token", MaxLength = 32767,
        };
        editor.TextChanged += (_, _) => { if (editor is not null) state.Fields[hit.Value] = editor.Text; };
        editor.LostFocus += (_, _) => FinishEdit();
        Controls.Add(editor); editor.Focus(); editor.Select(editor.TextLength, 0);
    }
    void FinishEdit()
    {
        if (editor is null) return;
        var previous = editor; editor = null; Controls.Remove(previous); previous.Dispose(); editorFont?.Dispose(); editorFont = null;
    }
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape)
        {
            FinishEdit(); ReleasePointer(); state.Escape(); Invalidate(); return true;
        }
        if (editor is not null && keyData == Keys.Enter) { FinishEdit(); Focus(); Invalidate(); return true; }
        if (keyData is Keys.Tab or (Keys.Shift | Keys.Tab))
        {
            FinishEdit(); var enabled = hits.Where(h => h.Enabled).ToList();
            if (enabled.Count == 0) return true;
            int index = enabled.FindIndex(h => h.Key == state.Focus), direction = keyData == Keys.Tab ? 1 : -1;
            var next = enabled[(index + direction + enabled.Count) % enabled.Count]; state.Focus = next.Key;
            if (next.Action == "field") Edit(next);
            Invalidate(); return true;
        }
        if (editor is not null) return base.ProcessCmdKey(ref msg, keyData);
        var focused = hits.FirstOrDefault(h => h.Enabled && h.Key == state.Focus);
        if (focused?.Action == "member-scroll" && keyData is Keys.Up or Keys.Down or Keys.Home or Keys.End)
        {
            state.ScrollMembers(keyData switch { Keys.Up => -1, Keys.Down => 1, Keys.Home => -state.Members.Count, _ => state.Members.Count }, ClientSize.Height / ScaleFactor);
            Invalidate(); return true;
        }
        if (focused?.Action == "slider" && keyData is Keys.Left or Keys.Right)
        {
            float step = (focused.Max - focused.Min) / 100;
            state.Sliders[focused.Value] = Math.Clamp(state.Sliders[focused.Value] + (keyData == Keys.Left ? -step : step), focused.Min, focused.Max);
            state.Notify(focused.Label); if (focused.Value == "cache") ApplyBgmCacheLimit(); if (focused.Value is "enter" or "exit" or "debounce") SaveMappingPreferences(); if (focused.Value.StartsWith("ovl-")) SaveOverlaySlidersAndToggles(liveDrag: false); Invalidate(); return true;
        }
        if (keyData == Keys.Enter && focused is not null)
        {
            if (focused.Action == "field") Edit(focused);
            else { if (focused.Action == "channel") _ = SelectAsync(focused.Value); else Activate(focused); if (focused.Hold) { buttonHeld = false; UpdatePtt(); } }
            Invalidate(); return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.F12)
        {
            if (!emergencyKeyHeld) { emergencyKeyHeld = true; Activate(new Hit { Action = "emergency", Label = "紧急静音" }); }
            e.SuppressKeyPress = true; return;
        }
        if (editor is not null || app.Reconnecting || state.Modal.Length > 0 || state.MenuKey.Length > 0) return;
        if (e.KeyCode == PttKey) { keyboardHeld = true; UpdatePtt(); state.Notify("手动 PTT（按住）"); e.SuppressKeyPress = true; }
        else if (e.KeyCode is Keys.OemOpenBrackets or Keys.OemCloseBrackets && !state.BroadcastBusy)
            Activate(new Hit { Action = "switch-channel", Value = e.KeyCode == Keys.OemOpenBrackets ? "prev" : "next", Label = e.KeyCode == Keys.OemOpenBrackets ? "上一频道" : "下一频道" });
        Invalidate();
    }
    Keys PttKey => Enum.TryParse<Keys>(config.PttKey, true, out var key) ? key : Keys.Space;
    bool CanUseManualPtt() => editor == null && state.Modal.Length == 0 && state.MenuKey.Length == 0;
    protected override void OnKeyUp(KeyEventArgs e) { base.OnKeyUp(e); if (e.KeyCode == Keys.F12) emergencyKeyHeld = false; if (e.KeyCode == PttKey) { keyboardHeld = false; UpdatePtt(); Invalidate(); } }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { frame.Stop(); frame.Dispose(); statusTip.Dispose(); FinishEdit(); channelSounds.Dispose(); feedback.Dispose(); wristMirror.Dispose(); }
        base.Dispose(disposing);
    }
}
