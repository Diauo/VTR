using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using VTR.Localization;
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
    readonly LocalPreferences preferences;
    readonly AdminActions adminActions;
    readonly RoomVoice voice = new();
    readonly AudioService audio = new();
    readonly ConcurrentDictionary<string, (float Peak, DateTime Until)> speakers = new();
    readonly VoiceActivityTracker voiceActivity = new();
    readonly AvatarCacheService avatarCache = new();
    readonly AvatarSlotManager avatarSlots = new();
    readonly SubtitleManager subtitleManager = new();
    readonly SttClient sttClient = new();
    readonly PttController ptt = new();
    readonly VrInputService vr = new();
    readonly Dictionary<string, BgmService> bgms = new();
    readonly ConcurrentDictionary<string, DateTime> remoteActivity = new();
    long hudHintHighlightUntilMs;
    string hudHintHighlightAction = "";
    bool lastPttTransmitting;
    string? lastReadyTxId;
    VrSnapshot vrSample = new(false, float.NaN, float.NaN, false, false, false, false, 0, 0, "等待 SteamVR");
    DateTime vrSampleAt;
    Recipe? currentRecipe;
    bool keyboardHeld, sideMouseHeld, buttonHeld, emergencyKeyHeld, openMicKeyHeld;
    // 借用期间的配方切换是预期内的发射目标转移，不强制释键。
    bool tempBorrowing;
    readonly ChannelBorrowPump borrow;
    DateTime lastVrRetry;
    float micPeak;
    bool shuttingDown, cleanedUp, forceExit;
    internal bool IsShuttingDown => shuttingDown;
    internal bool IsCleanedUp => cleanedUp;
    bool updatingPtt, pendingUpdatePtt;
    VtrTrayIcon? trayIcon;
    DateTime lastLevels, lastBgmRefresh;
    bool refreshingBgms, refreshingMediaRecipe;
    readonly ToolTip statusTip = new();
    readonly System.Windows.Forms.Timer frame = new() { Interval = 40 };
    readonly VtrGdiPool gdiPool = new();
    List<Hit> hits = [];
    List<VtrScrollRegion> scrollRegions = [];
    Hit? pointer, dragging;
    TextBox? editor;
    Font? editorFont;
    bool releasing;
    float ScaleFactor => DeviceDpi / 96f;
    int S(float value) => (int)Math.Round(value * ScaleFactor);
    public MainForm()
    {
        Text = "VTR";
        FormBorderStyle = FormBorderStyle.None;
        if (VtrAssets.IconApp is { } appIcon) Icon = appIcon;
        Loc.Load(config.Language);
        state.LanguageOptions = Loc.AvailableLanguages();
        state.Live = app;
        wristSurface = new VtrWristSurface(state);
        preferences = new LocalPreferences(config, state); preferences.Load();
        audio.ApplyChannelPans(config.ChannelPans);
        audio.ApplyRadioEffects(config.RadioEffectChannels, config.RadioEffect);
        ApplyAudioGains();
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
            settled: () => { UpdatePtt(); voice.SetTalking(ptt.IsOn); },
            leave: target => control.ChangeChannelAsync("leave", target),
            isJoined: id => app.Listening.Contains(id),
            channelPublisherReady: id => voice.IsChannelPublisherReady(id),
            releaseDebounceMs: 120);
        borrow.StateChanged += () => OnUi(() => { UpdatePtt(); SyncState(); });
        adminActions = new AdminActions(state, app, control, ShowToast);
        vr.Overlay.SetAvatarCache(avatarCache);
        avatarCache.AvatarLoaded += _ => OnUi(() => { lastPushedHudState = null; PushHudState(force: true); });
        sttClient.SubtitleReceived += pkt =>
        {
            subtitleManager.Ingest(pkt);
            OnUi(() => PushHudState(force: false));
        };
        sttClient.FeaturesUpdated += feat => OnUi(() =>
        {
            app.Features = feat;
            sttClient.SetServerSttActive(feat.SttActive);
            SyncState(forceHud: true);
        });
        voice.DataReceived += (_, topic, data) =>
        {
            if (topic == "vtr.stt.subtitle") sttClient.HandleIncomingJson(data, data.Length);
        };
        SyncOverlayPreferences();
        control.Changed += () => OnUi(() => { SyncAudioChannelKinds(); UpdatePtt(); SyncState(forceHud: true); });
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
                if (ptt.IsOn)
                {
                    string txCh = borrow.Borrowed && !string.IsNullOrEmpty(borrow.ActiveTempChannel)
                        ? borrow.ActiveTempChannel!
                        : (app.TxChannelId ?? "");
                    if (txCh.Length > 0) sttClient.NotifySpeechStart(txCh, state.OpenMic && !borrow.Borrowed);
                }
                else
                {
                    sttClient.NotifySpeechEnd();
                }
                vr.Overlay.EnqueueHaptic(ptt.IsOn ? VrHapticEvent.PttPress : VrHapticEvent.PttRelease);
                TriggerHudHintHighlight(borrow.Borrowed ? "temporary" : "ptt");
                PushHudState(force: true);
                UpdateTrayIcon();
            }
        };
        voice.ConnectionLost += () => OnUi(() =>
        {
            UpdatePtt();
            SyncState();
        });
        voice.Changed += () => OnUi(() => { UpdatePtt(); SyncState(); });
        voice.Connected += _ => OnUi(() => { UpdatePtt(); RefreshMediaRecipe(); });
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
            var (peak, rms) = MicFrames.PeakAndLevel(pcm);
            var now = DateTime.UtcNow;
            speakers[key] = (peak, now.AddMilliseconds(150));
            voiceActivity.PushRemoteRms(key, rms);
            if (peak > .005f) remoteActivity[key] = now;
        };
        audio.FrameReady += pcm =>
        {
            if (ptt.IsOn)
            {
                voice.PushMicFrame(pcm);
                sttClient.PushMicPcm48k(pcm);
            }
        };
        audio.MicLevel += level =>
        {
            Volatile.Write(ref micPeak, level);
            if (app.Session?.Identity is string selfId)
                voiceActivity.PushSelfRms(app.TxChannelId ?? "", selfId, level, ptt.IsOn);
        };
        AutoScaleMode = AutoScaleMode.None; DoubleBuffered = true; KeyPreview = true;
        ClientSize = new Size(S(config.WindowWidth), S(config.WindowHeight));
        UpdateMinimum(); BackColor = VtrTheme.BgBase; ForeColor = VtrTheme.TextMain;
        trayIcon = new VtrTrayIcon(
            onShowWindow: ShowFromTray,
            onToggleWindow: ToggleWindowFromTray,
            onToggleMute: () => Activate(new Hit { Action = "emergency", Label = Loc.T("dock.emergency") }),
            onExit: () => { forceExit = true; Close(); });
        UpdateTrayIcon();
        frame.Tick += (_, _) =>
        {
            if (state.Toast.Length > 0 && DateTime.UtcNow >= state.ToastUntil) { state.Toast = ""; Invalidate(); }
            UpdatePtt();
            foreach (var activity in remoteActivity.Where(a => DateTime.UtcNow - a.Value > TimeSpan.FromSeconds(1))) remoteActivity.TryRemove(activity.Key, out _);
            foreach (var bgm in bgms.Values) { bgm.DuckingEnabled = state.Switches.GetValueOrDefault("duck"); bgm.Volume = state.Sliders["volume"] / 100; bgm.SetDucked(BgmDucking.ShouldDuck(bgm.ChannelId, ptt.IsOn, app.TxChannelId, remoteActivity, DateTime.UtcNow)); bgm.TickPlayback(); }
            if (DateTime.UtcNow - lastBgmRefresh >= TimeSpan.FromMilliseconds(100)) { lastBgmRefresh = DateTime.UtcNow; _ = RefreshBgmsAsync(); }
            if (DateTime.UtcNow - lastLevels >= TimeSpan.FromMilliseconds(200)) { lastLevels = DateTime.UtcNow; SyncState(forceHud: false); }
            if (vr.Overlay.WantsHudUpdates) PushHudState(force: false);
            TickWristRayInput();
            if (vr.Overlay.WantsWristUpdates) PushWristMirror(force: false);
            TickOverlayDebugUi();
        };
        Shown += (_, _) =>
        {
            vr.Start(); frame.Start();
            bool hasCreds = config.AuthMode == 0 || config.AuthSecret.Length > 0;
            if (config.AutoLogin && config.Callsign.Trim().Length >= 2 && hasCreds)
                Activate(new Hit { Action = "connect", Enabled = true });
        };
        Resize += (_, _) =>
        {
            state.WindowMaximized = WindowState == FormWindowState.Maximized;
            FinishEdit();
            UpdateTrayIcon();
            Invalidate();
        };
        VisibleChanged += (_, _) => UpdateTrayIcon();
        FormClosing += ClosingAsync;
        DpiChanged += (_, _) => { FinishEdit(); UpdateMinimum(); Invalidate(); };
        MouseDown += PointerDown; MouseUp += PointerUp;
        MouseDoubleClick += async (_, e) =>
        {
            var hit = At(e.Location);
            if (e.Button != MouseButtons.Left || hit is null) return;
            if (!string.IsNullOrEmpty(hit.DoubleClickAction))
            {
                Activate(new Hit { Action = hit.DoubleClickAction, Value = hit.DoubleClickValue, Label = hit.Label, Enabled = hit.Enabled });
                return;
            }
            if (hit.Action == "track") { await RunBgmAsync("play", hit.Value); return; }
        };
        MouseWheel += (_, e) =>
        {
            if (app.Reconnecting) return;
            float mx = e.X / ScaleFactor, my = e.Y / ScaleFactor;
            int delta = -Math.Sign(e.Delta);
            if (state.MenuKey.Length > 0 && state.MenuItems.Count > 0)
            { state.MenuScroll = Math.Clamp(state.MenuScroll + delta, 0, Math.Max(0, state.MenuItems.Count - Math.Max(1, (int)((ClientSize.Height / ScaleFactor - 120) / 36)))); Invalidate(); return; }
            var region = scrollRegions.LastOrDefault(r => r.Bounds.Contains(mx, my));
            if (region.Key is { Length: > 0 })
            {
                state.SetScrollPx(region.Key, state.GetScrollPx(region.Key) + delta * 54f);
                Invalidate();
            }
        };
        MouseMove += (_, e) =>
        {
            if (dragging is not null)
            {
                if (dragging.Action == "scroll-bar")
                {
                    float ratio = Math.Clamp((e.Y / ScaleFactor - dragging.Bounds.Top) / Math.Max(1f, dragging.Bounds.Height), 0f, 1f);
                    state.SetScrollPx(dragging.Value, ratio * dragging.Max);
                }
                else if (dragging.Action == "bgm-seek") state.BgmProgress = Math.Clamp((e.X / ScaleFactor - dragging.Bounds.Left) / Math.Max(1f, dragging.Bounds.Width), 0, 1);
                else if (dragging.Action == "user-vol-slider")
                {
                    int pct = (int)MathF.Round(Math.Clamp((e.X / ScaleFactor - dragging.Bounds.Left) / Math.Max(1f, dragging.Bounds.Width), 0f, 1f) * 300f);
                    SetSelectedUsersVolume(pct, persist: false);
                }
                else if (dragging.Action == "mic-vol-slider")
                {
                    int pct = (int)MathF.Round(Math.Clamp((e.X / ScaleFactor - dragging.Bounds.Left) / Math.Max(1f, dragging.Bounds.Width), 0f, 1f) * 300f);
                    state.MicVolume = pct;
                    ApplyAudioGains();
                }
                else
                {
                    state.Drag(dragging, e.X / ScaleFactor);
                    if (dragging.Value is "global-volume" or "mic-volume") ApplyAudioGains();
                }
                if (dragging.Value.StartsWith("ovl-")) SaveOverlaySlidersAndToggles(liveDrag: true);
                Invalidate(); return;
            }
            var hit = At(e.Location);
            string hover = hit?.Key ?? "";
            if (state.Hover != hover) { state.Hover = hover; Invalidate(); }
            Cursor = hit is null || hit.Action == "noop" ? Cursors.Default : hit.Action == "field" ? Cursors.IBeam : Cursors.Hand;
        };
        MouseLeave += (_, _) => { state.Hover = ""; Invalidate(); };
        MouseCaptureChanged += (_, _) =>
        {
            if (!Capture && !releasing)
            {
                sideMouseHeld = buttonHeld = false; ptt.ReleaseSource(PttSource.MOUSE); ReleasePointer(); UpdatePtt();
                state.ChannelDragging = false; state.DragChannel = ""; state.DragKind = ""; state.DragIndex = -1;
            }
        };
        Deactivate += (_, _) =>
        {
            keyboardHeld = sideMouseHeld = emergencyKeyHeld = openMicKeyHeld = false; ReleasePointer();
            ptt.ReleaseSource(PttSource.KEYBOARD); ptt.ReleaseSource(PttSource.MOUSE);
            UpdatePtt(); Invalidate();
        };
    }
    async void RefreshMediaRecipe()
    {
        if (refreshingMediaRecipe || !app.Connected || shuttingDown || control.HasPendingChannelOps) return;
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
        // 防同步重入：InputMapping.Update 派发 Switch/TemporaryChanged 时可能同步触发
        // SessionController.Changed → OnUi → UpdatePtt；合并为单次尾随刷新，杜绝递归与乱序覆写。
        if (updatingPtt) { pendingUpdatePtt = true; return; }
        updatingPtt = true;
        try
        {
            int passes = 0;
            do
            {
                pendingUpdatePtt = false;
                UpdatePttCore();
            } while (pendingUpdatePtt && !shuttingDown && ++passes < 4);
        }
        finally
        {
            updatingPtt = false;
        }
    }
    void UpdatePttCore()
    {
        if (shuttingDown) return;
        ptt.OnThresholdM = state.Sliders["enter"]; ptt.OffThresholdM = Math.Max(ptt.OnThresholdM, state.Sliders["exit"]);
        ptt.DebounceMs = (int)state.Sliders["debounce"];
        // 只是没连上不等于安全事件：重连才拦，未连接就让状态停在待机（顶栏另有离线提示）。
        ptt.SetSafetyBlock("session", app.Reconnecting ? "控制连接断开，重连中" : null);
        var talk = currentRecipe?.Talk;
        bool wantsTalk = app.Connected && talk != null;
        bool switchingTx = app.IsSwitchingTx || tempBorrowing || borrow.IsTempConnecting;
        bool txReady = app.Connected && !app.IsSwitchingTx && !string.IsNullOrEmpty(app.TxChannelId)
            && voice.IsChannelPublisherReady(app.TxChannelId);
        app.TxMediaReady = txReady;

        // 只有在目标发射频道的媒体发布轨道真正就绪后才触发切台完成触觉确认，绝不提前误导用户开口。
        if (txReady && app.TxChannelId != lastReadyTxId)
        {
            if (lastReadyTxId != null && !borrow.Borrowed)
                vr.Overlay.EnqueueHaptic(VrHapticEvent.SwitchChannel);
            lastReadyTxId = app.TxChannelId;
        }
        else if (!app.Connected || string.IsNullOrEmpty(app.TxChannelId))
        {
            lastReadyTxId = null;
        }

        // 正常切换/临时交接期间允许等待就绪，不把预期中的建连当成红色安全故障；
        // 非交接期且目标房间缺失时，清晰标明「发射通道连接中」。
        ptt.SetSafetyBlock("media", !wantsTalk || txReady || switchingTx ? null : "发射通道连接中");
        bool denied = talk != null && (!talk.TalkAllowed || app.Channels.FirstOrDefault(c => c.Id == talk.ChannelId)?.CanTransmit != true);
        ptt.SetSafetyBlock("permission", app.SelfMuted ? "服务器已禁言" : denied ? "无发射权限" : null);
        if (!wantsTalk) ptt.SetSafetyBlock("capture", null);
        else if (!audio.Capturing && !ptt.HasSafetyBlock("capture")) ptt.SetSafetyBlock("capture", "麦克风未就绪/设备丢失");
        // 只有「连上了但突然没数据」才算追踪中断；SteamVR 没起来时保留服务自己的稳定文案，避免来回跳。
        bool stale = DateTime.UtcNow - vrSampleAt >= TimeSpan.FromMilliseconds(250);
        var raw = (!stale || !vr.IsInitialized) ? vrSample : vrSample with
        { HmdValid = false, LeftDist = float.NaN, RightDist = float.NaN, Status = "追踪数据中断" };
        // 开启「禁用右手手柄」后，右手距离与按键均不参与无线电手势、遗留 PTT 与追踪安全判定（防双手持枪误触）。
        var effectiveRaw = config.DisableRightHand
            ? raw with { RightDist = float.NaN, RightTrigger = false, RightGrip = false, RightStick = false, RightTriggerAxis = 0f }
            : raw;
        if (config.MappingEnabled)
        {
            // 四功能映射接管 VR：发射/切换/临时频道都由 InputMapping 判定（固定门控）。
            // 当激光正在指向手背 UI 时，屏蔽射线手的扳机/握持/摇杆，避免点击手背按钮时误触切台或 PTT。
            var mappingRaw = effectiveRaw;
            var ray = vr.Overlay.WristRay;
            if (ray.Active)
            {
                mappingRaw = ray.RayHand == "right"
                    ? effectiveRaw with { RightTrigger = false, RightGrip = false, RightStick = false, RightTriggerAxis = 0f }
                    : effectiveRaw with { LeftTrigger = false, LeftGrip = false, LeftStick = false, LeftTriggerAxis = 0f };
            }
            ptt.ManualOnly = true;
            preferences.Mapping.DisableRightHand = config.DisableRightHand;
            preferences.Mapping.Update(mappingRaw);
            ptt.SetSource(PttSource.VR, preferences.Mapping.TransmitHeld && txReady);
        }
        else
        {
            ptt.ManualOnly = false;
            ptt.SetSource(PttSource.VR, false);
            ptt.TriggerMode = (PttTrigger)Math.Clamp(config.PttMode, 0, 3);
        }
        // 临时频道按住默认自动触发 PTT：仅在目标临时频道媒体轨道就绪后接通，连接期间绝不误推到旧频道。
        if (state.OpenMic && (!wantsTalk || denied || app.SelfMuted || app.Reconnecting || state.Emergency || ptt.State == PttState.SAFE_OFF))
        {
            state.OpenMic = false;
            ptt.SetSource(PttSource.OPEN_MIC, false);
        }
        ptt.SetSource(PttSource.OPEN_MIC, state.OpenMic && txReady && !state.Emergency && !borrow.Borrowed && !borrow.IsTempConnecting);
        ptt.SetSource(PttSource.TEMP, borrow.IsTempReady);
        ptt.SetSource(PttSource.KEYBOARD, keyboardHeld && txReady);
        ptt.SetSource(PttSource.MOUSE, (buttonHeld || sideMouseHeld) && txReady);

        ptt.ObserveSafety(effectiveRaw, ptt.ManualPtt);
        ptt.Update(effectiveRaw);
        if (state.OpenMic && ptt.State == PttState.SAFE_OFF)
        {
            state.OpenMic = false;
            ptt.SetSource(PttSource.OPEN_MIC, false);
        }
        state.Talking = ptt.IsOn; state.PttSafeOff = ptt.State == PttState.SAFE_OFF;
        if (borrow.IsTempConnecting)
            state.PttStatus = "临时连接中 · " + state.ChannelName(borrow.ActiveTempChannel ?? "");
        else if (app.IsSwitchingTx)
            state.PttStatus = "切换中 · " + state.ChannelName(app.PendingChannelId ?? "");
        else if (wantsTalk && !txReady)
            state.PttStatus = "媒体连接中 · " + state.ChannelName(app.TxChannelId ?? "");
        else
            state.PttStatus = ptt.State + " · " + ptt.Reason;
        state.IsTempBorrowed = borrow.Borrowed;
        state.IsTempConnecting = borrow.IsTempConnecting;
        state.TempTargetChannel = borrow.ActiveTempChannel ?? "";
        state.VrStatus = raw.Status; state.VrReady = raw.HmdValid;
        state.LeftDistance = float.IsFinite(raw.LeftDist) ? raw.LeftDist : null;
        state.RightDistance = float.IsFinite(raw.RightDist) ? raw.RightDist : null;
        string rightDbg = config.DisableRightHand ? $"{DistanceText(state.RightDistance)}(禁)" : DistanceText(state.RightDistance);
        state.VrDebug = $"L {DistanceText(state.LeftDistance)} R {rightDbg} · 按键：{vr.KeySourceLabel} · 命中：{preferences.Mapping.HitFunction} · PTT {(ptt.IsOn ? "发射中" : "待机")}";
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
        // 仅在未进入自动暂停保护态时按 5 秒周期提示重试，尊重 VrInputService 自身的退避与防死锁保护。
        if (!vr.IsInitialized && !vr.Paused && DateTime.UtcNow - lastVrRetry >= TimeSpan.FromSeconds(5))
        { lastVrRetry = DateTime.UtcNow; vr.RequestRetry(); }
    }
    static string DistanceText(float? meters) => meters is float value ? value.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + "m" : "—";
    static string? CallsignError(string callsign) => callsign.Length is < 2 or > 16
        ? "呼号长度需为 2–16 个字符"
        : callsign.Any(char.IsControl) ? "呼号不能包含控制字符" : null;
    // 临时频道：未加入时按住会临时加入并设为发射，松开自动退出并恢复原频道；
    // 按住期间默认自动触发 PTT（就绪即推流，无需另按 PTT 键）。
    void OnTemporaryChanged(string? channel)
    {
        if (channel != null)
        {
            if (!CanBorrowChannel(channel, out string? reason))
            {
                if (!string.IsNullOrEmpty(reason)) ShowToast(reason);
                return;
            }
            TriggerHudHintHighlight("temporary");
            bool alreadyJoined = app.Listening.Contains(channel);
            borrow.Borrow(channel, app.TxChannelId, alreadyJoined);
        }
        else
        {
            ptt.SetSource(PttSource.TEMP, false);
            borrow.Release();
        }
        UpdatePtt();
        _ = borrow.PumpAsync();
        SyncState();
    }
    bool CanBorrowChannel(string channel, out string? reason)
    {
        reason = null;
        if (!app.Connected) { reason = "未连接，无法切换临时频道"; return false; }
        var row = app.Channels.FirstOrDefault(c => c.Id == channel);
        if (row == null) { reason = "临时频道不存在"; return false; }
        if (row.Kind != "voice") { reason = "广播频道不支持临时切入"; return false; }
        if (!row.CanEnter) { reason = "无权进入该临时频道"; return false; }
        if (!row.CanTransmit) { reason = "该临时频道无发射权限"; return false; }
        if (app.Channels.Any(c => c.Kind == "broadcast" && app.Listening.Contains(c.Id)))
        {
            reason = "广播进行中，无法切入临时频道";
            return false;
        }
        return true;
    }
    void OnUi(Action action)
    {
        if (shuttingDown || IsDisposed || !IsHandleCreated) return;
        if (InvokeRequired) { try { BeginInvoke(() => OnUi(action)); } catch (InvalidOperationException) { } }
        else action();
    }
    void ShowToast(string message) { state.Toast = message; state.ToastUntil = DateTime.UtcNow.AddSeconds(3); Invalidate(); }
    void SyncAudioChannelKinds()
    {
        audio.SetBroadcastChannels(app.Channels.Where(c => c.Kind == "broadcast").Select(c => c.Id));
        audio.SetVoiceChannels(app.Channels.Where(c => c.Kind != "broadcast").Select(c => c.Id));
    }
    void SyncState(bool forceHud = true)
    {
        if (shuttingDown) return;
        if (app.Reconnecting) { FinishEdit(); ReleasePointer(); state.CloseMenu(); }
        statusTip.SetToolTip(this, ptt.State == PttState.SAFE_OFF ? state.PttStatus : "");
        state.MicLevel = audio.Capturing ? Volatile.Read(ref micPeak) : null;
        var connected = voice.ConnectedIds;
        state.RoomStatus = currentRecipe == null ? "talk 0 / listen 0 / bindings 0" :
            $"talk {(currentRecipe.Talk != null && connected.Contains(currentRecipe.Talk.ChannelId) ? 1 : 0)} / listen {(currentRecipe.Listen ?? []).DistinctBy(r => r.ChannelId).Count(r => connected.Contains(r.ChannelId))} / bindings {currentRecipe.Bindings.DistinctBy(r => r.ChannelId).Count(r => connected.Contains(r.ChannelId))}";
        state.MediaReconnecting = app.Connected && connected.Count < voice.RoomCount;
        LiveShell.Sync(state, app, m => speakers.TryGetValue(m.ChannelId + "|" + m.Identity, out var sample) && sample.Until > DateTime.UtcNow ? sample.Peak : 0);
        sttClient.SetServerSttActive(app.Connected && app.Features.SttActive);
        if (app.Connected && app.Features.AvatarEnabled)
            PrefetchPresenceAvatars();
        ApplyUserVolumesToAudio();
        SyncBgmView();
        PushHudState(force: forceHud);
        UpdateTrayIcon();
        if (state.Modal == "vr-overlay" || state.Page == "vr") TickOverlayDebugUi();
        Invalidate();
    }
    internal void WakeFromAnotherInstance() => OnUi(ShowFromTray);
    void ApplyAudioGains()
    {
        audio.SetGlobalReceiveGain(state.GlobalVolume / 100f);
        audio.MicOutputGain = state.MicVolume / 100f;
    }
    void SetSelectedUsersVolume(int percent, bool persist)
    {
        state.SetSelectedUsersVolume(percent);
        ApplyUserVolumesToAudio();
        if (persist) preferences.SaveAudioPreferences();
    }
    void SaveUserVolumes()
    {
        ApplyAudioGains();
        ApplyUserVolumesToAudio();
        preferences.SaveAudioPreferences();
    }
    void ApplyUserVolumesToAudio()
    {
        ApplyAudioGains();
        if (state.UserVolumes.Count == 0)
        {
            audio.ApplyIdentityVolumes(new Dictionary<string, float>());
            return;
        }
        var gains = new Dictionary<string, float>(StringComparer.Ordinal);
        foreach (var u in app.Presence)
        {
            if (state.IsSelfUser(u.UserId)) continue;
            if (state.UserVolumes.TryGetValue(u.UserId, out int pct))
            {
                float g = Math.Clamp(pct / 100f, 0f, 3f);
                foreach (string id in u.Identities)
                    if (!string.IsNullOrEmpty(id)) gains[id] = g;
                gains[u.UserId] = g;
            }
        }
        foreach (var kv in state.UserVolumes)
        {
            if (state.IsSelfUser(kv.Key)) continue;
            gains.TryAdd(kv.Key, Math.Clamp(kv.Value / 100f, 0f, 3f));
        }
        audio.ApplyIdentityVolumes(gains);
    }
    void UpdateTrayIcon() => trayIcon?.Update(state, app, Visible && WindowState != FormWindowState.Minimized);
    void ShowFromTray()
    {
        if (!Visible) Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        base.Activate();
        BringToFront();
        UpdateTrayIcon();
    }
    void HideToTray()
    {
        FinishEdit();
        Hide();
        UpdateTrayIcon();
    }
    void ToggleWindowFromTray()
    {
        if (Visible && WindowState != FormWindowState.Minimized) HideToTray();
        else ShowFromTray();
    }
    async Task ApplyRecipeAsync(Recipe recipe, JoinResult session)
    {
        string? prevTx = currentRecipe?.Talk?.ChannelId;
        string? nextTx = recipe.Talk?.ChannelId;
        bool txChanged = prevTx != nextTx || (currentRecipe?.Talk?.TalkAllowed != recipe.Talk?.TalkAllowed);
        // 仅在非临时借用且实际发射目标变更时保护性断开普通 PTT 与自由麦，收听增减或配方刷新不打断说话。
        if (txChanged && !tempBorrowing && !borrow.Borrowed)
        {
            if (state.OpenMic) { state.OpenMic = false; ptt.SetSource(PttSource.OPEN_MIC, false); }
            ptt.ReleaseForRouteChange("频道变更，请释放 PTT");
        }
        audio.SetBroadcastChannels(app.Channels.Where(c => c.Kind == "broadcast").Select(c => c.Id));
        audio.SetVoiceChannels(app.Channels.Where(c => c.Kind != "broadcast").Select(c => c.Id));
        currentRecipe = recipe;
        await voice.ApplyRecipeAsync(recipe.MediaRooms(), session.Identity, session.ServerWs);
        SyncBgms(recipe);
        UpdatePtt();
    }
    async Task SelectAsync(string id)
    {
        borrow.Reset();
        if (state.OpenMic) { state.OpenMic = false; ptt.SetSource(PttSource.OPEN_MIC, false); }
        ptt.SetSource(PttSource.TEMP, false);
        ptt.ReleaseForRouteChange("切换频道，请释放 PTT");
        await control.ChangeChannelAsync("select", id);
        UpdatePtt();
        SyncState();
    }
    void ToggleOpenMic()
    {
        if (state.OpenMic)
        {
            state.OpenMic = false;
            ptt.SetSource(PttSource.OPEN_MIC, false);
            UpdatePtt();
            PushHudState(force: true);
            ShowToast(Loc.T("toast.open_mic_off"));
            return;
        }
        var talk = currentRecipe?.Talk;
        if (!app.Connected || talk == null || string.IsNullOrEmpty(app.TxChannelId))
        {
            state.OpenMic = false;
            ptt.SetSource(PttSource.OPEN_MIC, false);
            ShowToast(Loc.T("toast.open_mic_no_target"));
            return;
        }
        bool denied = !talk.TalkAllowed || app.Channels.FirstOrDefault(c => c.Id == talk.ChannelId)?.CanTransmit != true;
        if (app.SelfMuted || denied)
        {
            state.OpenMic = false;
            ptt.SetSource(PttSource.OPEN_MIC, false);
            ShowToast(app.SelfMuted ? "服务器已禁言，无法开启自由麦" : "当前频道无发射权限");
            return;
        }
        bool wasEmergency = state.Emergency || ptt.EmergencyMuted;
        if (wasEmergency)
        {
            state.Emergency = false;
            ptt.ClearEmergency();
        }
        // 先解除静音并同步安全态：若无其他安全锁或物理键阻挡则立刻回到 IDLE，绝不产生「界面开启但实际静音」的矛盾状态。
        ptt.SetSource(PttSource.OPEN_MIC, false);
        UpdatePtt();
        if (ptt.State == PttState.SAFE_OFF)
        {
            state.OpenMic = false;
            ShowToast("无法开启自由麦：" + ptt.Reason);
            return;
        }
        state.OpenMic = true;
        UpdatePtt();
        PushHudState(force: true);
        ShowToast(Loc.T(wasEmergency ? "toast.open_mic_unmuted_on" : "toast.open_mic_on"));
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
                        sttClient.SetServerSttActive(app.Features.SttActive);
                        sttClient.Start(client.BaseUrl, app.Session.Sid);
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
                case "activate-channel":
                {
                    var ch = app.Channels.FirstOrDefault(c => c.Id == hit.Value);
                    if (ch == null || !ch.CanEnter) { ShowToast("无权进入该频道"); break; }
                    if (ch.Kind == "broadcast")
                    {
                        if (app.Listening.Contains(ch.Id)) { ShowToast("已在独占广播「" + ch.Name + "」中"); break; }
                        state.Selected = ch.Id;
                        state.Collapsed.Remove(ch.Id);
                        await SelectAsync(ch.Id);
                    }
                    else
                    {
                        // 双击当前已处于 TX 的语音频道绝不退出（防误触）
                        if (app.TxChannelId == ch.Id && app.Listening.Contains(ch.Id)) break;
                        if (!ch.CanTransmit) { ShowToast("该频道无发射权限"); break; }
                        state.Selected = ch.Id;
                        state.Collapsed.Remove(ch.Id);
                        await SelectAsync(ch.Id);
                    }
                    break;
                }
                case "join-listen-channel":
                {
                    var ch = app.Channels.FirstOrDefault(c => c.Id == hit.Value);
                    if (ch == null || !ch.CanEnter) { ShowToast("无权进入该频道"); break; }
                    state.Selected = ch.Id;
                    state.Collapsed.Remove(ch.Id);
                    await this.control.ChangeChannelAsync("join", ch.Id);
                    break;
                }
                case "leave-channel":
                {
                    string cid = hit.Value.Length > 0 ? hit.Value : state.Selected;
                    if (app.TxChannelId == cid)
                    {
                        if (state.OpenMic) { state.OpenMic = false; ptt.SetSource(PttSource.OPEN_MIC, false); }
                        ptt.ReleaseForRouteChange("离开频道，请释放 PTT");
                    }
                    await this.control.ChangeChannelAsync("leave", cid);
                    break;
                }
                case "inline-mute-user":
                case "inline-unmute-user":
                case "inline-kick-user":
                    state.SelectUser(hit.Value);
                    await adminActions.ActivateAsync(new Hit
                    {
                        Action = hit.Action["inline-".Length..],
                        Value = hit.Value,
                        Enabled = true,
                    });
                    break;
                case "join-tx": await SelectAsync(state.Selected); break;
                case "join-listen": state.CloseMenu(); await this.control.ChangeChannelAsync("join", state.Selected); break;
                case "leave":
                    if (app.TxChannelId == state.Selected)
                    {
                        if (state.OpenMic) { state.OpenMic = false; ptt.SetSource(PttSource.OPEN_MIC, false); }
                        ptt.ReleaseForRouteChange("离开频道，请释放 PTT");
                    }
                    state.CloseMenu(); await this.control.ChangeChannelAsync("leave", state.Selected); break;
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
                        // 以当前目标（优先 PendingChannelId）为起点递增，快速连切不原地踏步。
                        string? pivot = app.IsSwitchingTx ? app.PendingChannelId : app.TxChannelId;
                        int i = Array.FindIndex(channels, c => c.Id == pivot);
                        string nextId = channels[(i + (hit.Value == "next" ? 1 : channels.Length - 1) + channels.Length) % channels.Length].Id;
                        TriggerHudHintHighlight(hit.Value == "next" ? "next" : "previous");
                        await SelectAsync(nextId);
                    }
                    break;
                case "logout":
                    state.OpenMic = false;
                    ptt.ForceOff("已退出"); keyboardHeld = sideMouseHeld = buttonHeld = false; ptt.ReleaseSource(PttSource.ALL);
                    borrow.Reset();
                    sttClient.Stop();
                    avatarSlots.Clear();
                    subtitleManager.Clear();
                    await voice.LeaveAllAsync(); audio.StopCapture(); audio.StopPlayback(); StopBgms(); currentRecipe = null;
                    await this.control.LogoutAsync(); state.Modals.Clear(); state.Open("login"); state.ErrorText = ""; speakers.Clear(); voiceActivity.Clear(); remoteActivity.Clear(); PushHudState(force: true); break;
                case "reconnect": this.control.Disconnect(); break;
                case "click" when hit.Value == "save-settings":
                    preferences.SaveSettings();
                    ApplyAudioGains();
                    audio.ApplyRadioEffects(config.RadioEffectChannels, config.RadioEffect);
                    ApplyBgmCacheLimit();
                    audio.SetInputDevice(preferences.DeviceNumber("input")); audio.StopPlayback();
                    audio.OutputDeviceNumber = preferences.DeviceNumber("output");
                    foreach (var bgm in bgms.Values) bgm.ConfigureOutput(audio.OutputDeviceNumber);
                    if (app.Connected) { audio.StartPlayback(); audio.StartCapture(); }
                    ShowToast("设置已保存"); break;
                case "click" when hit.Value == "cancel-settings":
                    preferences.Load();
                    ApplyAudioGains();
                    audio.ApplyChannelPans(config.ChannelPans);
                    audio.ApplyRadioEffects(config.RadioEffectChannels, config.RadioEffect);
                    preferences.LoadDevices(AudioService.InputDevices(), AudioService.OutputDevices()); ApplyBgmCacheLimit(); ShowToast("已取消更改"); break;
                case "click" when hit.Value == "tone":
                    if (!audio.PlayTestTone()) ShowToast("音频输出未就绪"); break;
                case "channel-pan": case "channel-effect": case "radio-effect":
                    state.Activate(hit);
                    preferences.SaveAudioPreferences();
                    audio.ApplyChannelPans(config.ChannelPans);
                    audio.ApplyRadioEffects(config.RadioEffectChannels, config.RadioEffect);
                    break;
                case "set-radio-effect":
                    state.RadioEffect = hit.Value is "walkie" or "combine" ? hit.Value : "off";
                    state.RadioEffectChannels.Clear();
                    preferences.SaveAudioPreferences();
                    audio.ApplyRadioEffects(config.RadioEffectChannels, config.RadioEffect);
                    ShowToast("全局无线电音效：" + ShellState.EffectLabel(state.RadioEffect));
                    break;
                case "gesture-btn":
                {
                    // 允许取消全部按键（0 按键 = 仅手柄抬手靠近头显即触发，适配手势追踪与特殊手柄）
                    bool cur = state.Switches.GetValueOrDefault(hit.Value);
                    state.Switches[hit.Value] = !cur;
                    SaveMappingPreferences();
                    break;
                }
                case "add-temp-selected":
                {
                    string chId = hit.Value.Length > 0 ? hit.Value : VtrVrCenterPage.ResolveTempAddCandidate(state);
                    if (string.IsNullOrEmpty(chId)) { ShowToast("没有可添加的语音频道"); break; }
                    if (state.TemporaryChannels.Contains(chId)) { ShowToast("该频道已在临时频道列表中"); break; }
                    state.TemporaryChannels.Add(chId);
                    state.Switches["temp:" + chId + ":left"] = true;
                    state.Switches["temp:" + chId + ":right"] = false;
                    state.Switches["temp:" + chId + ":grip"] = true;
                    state.TempAddChannelId = "";
                    SaveMappingPreferences();
                    ShowToast("已添加临时频道：" + state.ChannelName(chId));
                    break;
                }
                case "check-update":
                    state.AboutUpdateStatus = Loc.F("about.update_latest", VtrAboutPage.AppVersion, DateTime.Now.ToString("HH:mm:ss"));
                    ShowToast(state.AboutUpdateStatus);
                    break;
                case "copy-repo-url":
                    Clipboard.SetText(hit.Value.Length > 0 ? hit.Value : VtrAboutPage.RepoUrl);
                    ShowToast(Loc.T("toast.copied"));
                    break;
                case "win-min":
                    WindowState = FormWindowState.Minimized;
                    break;
                case "win-max":
                    WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
                    state.WindowMaximized = WindowState == FormWindowState.Maximized;
                    break;
                case "win-close":
                    if (config.CloseToTray) HideToTray();
                    else Close();
                    break;
                case "temporary-menu": case "add-temporary": case "delete-temporary":
                    state.Activate(hit);
                    if (hit.Action != "temporary-menu") SaveMappingPreferences();
                    break;
                case "click" when hit.Value == "refresh": await this.control.RefreshNowAsync(); break;
                case "click" when hit.Value == "copy":
                    if (state.ErrorText.Length > 0) { Clipboard.SetText(state.ErrorText); ShowToast("已复制错误信息"); }
                    break;
                case "promote":
                    string uname = state.Fields.GetValueOrDefault("username", "").Trim();
                    string pw1 = state.Fields.GetValueOrDefault("password", ""), pw2 = state.Fields.GetValueOrDefault("password2", "");
                    if (uname.Length is < 2 or > 16) { state.ErrorText = "用户名长度 2–16"; break; }
                    if (pw1.Length < 6) { state.ErrorText = "密码至少 6 位"; break; }
                    if (pw1 != pw2) { state.ErrorText = "两次输入的密码不一致"; break; }
                    if (!await this.control.AccountAsync(c => c.PromoteAsync(uname, pw1)))
                    { state.ErrorText = "转正未完成，请查看提示"; break; }
                    state.ErrorText = ""; state.Fields["password"] = ""; state.Fields["password2"] = "";
                    state.CloseModal(); ShowToast("已转正：账号 ID 与角色保留，之后可用账号密码登录"); break;
                case "change-password":
                    string oldPw = state.Fields.GetValueOrDefault("old_password", ""), newPw = state.Fields.GetValueOrDefault("new_password", ""), newPw2 = state.Fields.GetValueOrDefault("new_password2", "");
                    if (newPw.Length < 6) { state.ErrorText = "新密码至少 6 位"; break; }
                    if (newPw != newPw2) { state.ErrorText = "两次输入的新密码不一致"; break; }
                    if (!await this.control.AccountAsync(c => c.ChangePasswordAsync(oldPw, newPw)))
                    { state.ErrorText = "修改未完成，请查看提示"; break; }
                    state.ErrorText = ""; state.Fields["old_password"] = ""; state.Fields["new_password"] = ""; state.Fields["new_password2"] = "";
                    state.CloseModal(); ShowToast("密码已更新"); break;
                case "save-callsign":
                    string name = state.Fields.GetValueOrDefault("callsign", "").Trim();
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
                        // 新实例已拉起，强制退出旧窗口以释放单实例锁，不受「关闭隐藏到托盘」影响。
                        forceExit = true;
                        BeginInvoke(Close);
                    }
                    else ShowToast("未获得管理员权限，VR 按键仍不可用");
                    break;
                case "open-mic":
                    ToggleOpenMic();
                    break;
                case "upload-avatar":
                    await UploadCustomAvatarAsync();
                    break;
                case "clear-avatar":
                    if (app.Connected)
                    {
                        await client.DeleteAvatarAsync();
                        if (app.Session?.User is { } u)
                            app.Session = app.Session with { User = u with { AvatarHash = "" } };
                        await this.control.RefreshNowAsync();
                        ShowToast("已恢复默认战术占位头像");
                    }
                    break;
                case "emergency":
                    state.Emergency = !state.Emergency;
                    if (state.Emergency)
                    {
                        state.OpenMic = false;
                        ptt.SetSource(PttSource.OPEN_MIC, false);
                        ptt.ForceOff("manual");
                    }
                    else ptt.ClearEmergency();
                    UpdatePtt();
                    PushHudState(force: true);
                    break;
                case "close" when state.Modal is "callsign" or "account": state.ErrorText = ""; state.Activate(hit); break;
                case "page": case "modal": case "close": case "radio": case "dropdown": case "choose": case "toggle": case "hand":
                case "member": case "roster": case "admin-channel": case "temporary-scroll":
                case "toggle-roster": case "toggle-vr-roster": case "roster-filter": case "toggle-user-admin": case "toggle-channel-admin":
                case "clear-user-selection": case "user-item": case "vr-user-item": case "open-user-menu": case "set-user-vol": case "set-mic-vol": case "set-global-vol":
                case "toggle-audio-drawer": case "toggle-channel-expand": case "expand-all-channels": case "collapse-all-channels":
                case "select-channel": case "close-menu": case "vr-subtab": case "inline-grant-user": case "noop":
                    if (hit.Action == "noop") break;
                    if (hit.Action == "close" && app.Session == null && state.Modal == "login") break;
                    if (hit.Action == "select-channel") state.SelectedUsers.Clear();
                    if (hit.Action == "edit-channel" && hit.Value.Length > 0) state.AdminChannel = hit.Value;
                    state.Activate(hit, shift, controlKey);
                    if (hit.Action is "set-user-vol" or "set-mic-vol" or "set-global-vol") SaveUserVolumes();
                    if (hit.Action == "choose" && (hit.Value.StartsWith("input|") || hit.Value.StartsWith("output|")))
                    {
                        // 大厅或设置页切换音频设备时立即生效并落盘，避免点测试音仍走旧设备。
                        int nextIn = preferences.DeviceNumber("input"), nextOut = preferences.DeviceNumber("output");
                        audio.SetInputDevice(nextIn);
                        if (audio.OutputDeviceNumber != nextOut)
                        {
                            audio.StopPlayback();
                            audio.OutputDeviceNumber = nextOut;
                            foreach (var bgm in bgms.Values) bgm.ConfigureOutput(audio.OutputDeviceNumber);
                            if (app.Connected) audio.StartPlayback();
                        }
                        preferences.SaveSettings();
                    }
                    if (hit.Action == "choose" && hit.Value.StartsWith("language|"))
                    {
                        string code = hit.Value["language|".Length..];
                        Loc.Load(code);
                        config.Language = Loc.CurrentCode;
                        config.Save();
                        UpdateTrayIcon();
                        ShowToast(Loc.F("toast.lang_changed", Loc.CurrentDisplayName));
                    }
                    if (hit.Action == "toggle" && hit.Value is "remember" or "auto" or "close-to-tray")
                    {
                        if (hit.Value == "auto" && state.Switches.GetValueOrDefault("auto"))
                            state.Switches["remember"] = true;
                        if (hit.Value == "remember" && !state.Switches.GetValueOrDefault("remember"))
                            state.Switches["auto"] = false;
                        preferences.SaveSettings();
                    }
                    if (hit.Action == "modal" && hit.Value == "vr-overlay") SyncOverlayControlsFromConfig();
                    if (hit.Action == "toggle" && hit.Value.StartsWith("ovl-")) SaveOverlaySlidersAndToggles(liveDrag: false);
                    if (hit.Action == "hand" || hit.Action == "toggle" && (hit.Value == "disable-right-hand" || hit.Value.StartsWith("map:") || hit.Value.StartsWith("temp:")))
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
        if (!forceExit && config.CloseToTray && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }
        e.Cancel = true;
        if (shuttingDown) return;
        shuttingDown = true; frame.Stop(); ptt.ForceOff("程序退出");
        Log.Info($"主窗口开始退出 reason={e.CloseReason} forceExit={forceExit} closeToTray={config.CloseToTray}");
        if (WindowState == FormWindowState.Normal)
        {
            config.WindowWidth = Math.Max(960, (int)Math.Round(ClientSize.Width / ScaleFactor));
            config.WindowHeight = Math.Max(700, (int)Math.Round(ClientSize.Height / ScaleFactor));
        }
        try { config.Save(); } catch (Exception ex) { Log.Error("保存窗口尺寸失败：" + ex); }
        // VR 收尾要等 Shutdown 走完（最长 8 s），放到后台线程等，主窗口不能冻住。
        // 这是防「退出后 SteamVR 命名空间卡 CLOSING、下次全报 121」的关键一步。
        try { await Task.Run(() => vr.Dispose()); } catch (Exception ex) { Log.Error("VR 收尾失败：" + ex); }
        // 各资源清理彼此独立，任一失败都不得跳过服务端 /leave 或 LiveKit 断连。
        try { await sttClient.DisposeAsync(); } catch (Exception ex) { Log.Error("STT 通道关闭失败：" + ex); }
        try { avatarCache.Dispose(); } catch (Exception ex) { Log.Error("头像缓存关闭失败：" + ex); }
        try { audio.Dispose(); } catch (Exception ex) { Log.Error("音频关闭失败：" + ex); }
        try { StopBgms(); } catch (Exception ex) { Log.Error("BGM 关闭失败：" + ex); }
        try { await control.DisposeAsync(); } catch (Exception ex) { Log.Error("控制会话关闭失败：" + ex); }
        try { await voice.DisposeAsync(); } catch (Exception ex) { Log.Error("媒体房间关闭失败：" + ex); }
        cleanedUp = true; Close();
    }
    void UpdateMinimum() => MinimumSize = new Size(S(960), S(700));

    // ── 无边框窗口 Win32 拖动 / 八向缩放 / 多屏工作区最大化 ──────────────────
    const int WM_GETMINMAXINFO = 0x0024;
    const int WM_NCHITTEST = 0x0084;
    const int HTCLIENT = 1, HTCAPTION = 2, HTLEFT = 10, HTRIGHT = 11, HTTOP = 12,
              HTTOPLEFT = 13, HTTOPRIGHT = 14, HTBOTTOM = 15, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;

    [StructLayout(LayoutKind.Sequential)]
    struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    struct MINMAXINFO { public POINT ptReserved, ptMaxSize, ptMaxPosition, ptMinTrackSize, ptMaxTrackSize; }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_GETMINMAXINFO)
        {
            base.WndProc(ref m);
            if (m.LParam == IntPtr.Zero || IsDisposed || !IsHandleCreated) return;
            var scr = Screen.FromHandle(Handle);
            var wa = scr.WorkingArea;
            var sb = scr.Bounds;
            var info = Marshal.PtrToStructure<MINMAXINFO>(m.LParam);
            info.ptMaxPosition = new POINT { X = wa.Left - sb.Left, Y = wa.Top - sb.Top };
            info.ptMaxSize = new POINT { X = wa.Width, Y = wa.Height };
            info.ptMinTrackSize = new POINT { X = MinimumSize.Width, Y = MinimumSize.Height };
            Marshal.StructureToPtr(info, m.LParam, false);
            return;
        }
        if (m.Msg == WM_NCHITTEST)
        {
            base.WndProc(ref m);
            if ((int)m.Result != HTCLIENT) return;

            var screenPt = new Point(unchecked((short)(long)m.LParam), unchecked((short)((long)m.LParam >> 16)));
            var pt = PointToClient(screenPt);

            // 非最大化时支持 6px 八向无边框缩放
            if (WindowState == FormWindowState.Normal)
            {
                int grip = Math.Max(6, S(6));
                bool left = pt.X < grip, right = pt.X >= ClientSize.Width - grip;
                bool top = pt.Y < grip, bottom = pt.Y >= ClientSize.Height - grip;
                // 避开右上角关闭按钮点击热区
                bool onWinBtns = top && pt.X >= ClientSize.Width - S(VtrShellRenderer.WinControlsTotalW + 14);
                if (!onWinBtns)
                {
                    if (top && left) { m.Result = (IntPtr)HTTOPLEFT; return; }
                    if (top && right) { m.Result = (IntPtr)HTTOPRIGHT; return; }
                    if (bottom && left) { m.Result = (IntPtr)HTBOTTOMLEFT; return; }
                    if (bottom && right) { m.Result = (IntPtr)HTBOTTOMRIGHT; return; }
                    if (left) { m.Result = (IntPtr)HTLEFT; return; }
                    if (right) { m.Result = (IntPtr)HTRIGHT; return; }
                    if (top) { m.Result = (IntPtr)HTTOP; return; }
                    if (bottom) { m.Result = (IntPtr)HTBOTTOM; return; }
                }
            }

            // 顶栏空白区域映射为 HTCAPTION（原生拖动、双击最大化/还原、贴边分屏）
            if (pt.Y >= 0 && pt.Y < S(VtrTheme.TopBarH) && state.MenuKey.Length == 0 && At(pt) is null)
            {
                m.Result = (IntPtr)HTCAPTION;
                return;
            }
            return;
        }
        base.WndProc(ref m);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var draw = new VtrDraw(e.Graphics, gdiPool, ClientSize, ScaleFactor, state, vrMode: false);
        VtrShellRenderer.Draw(draw);
        hits = draw.Hits;
        scrollRegions = draw.ScrollRegions;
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
        if (e.Button == MouseButtons.Right)
        {
            var rHit = At(e.Location);
            if (rHit?.Action == "user-item")
            {
                if (!state.SelectedUsers.Contains(rHit.Value))
                    state.SelectUser(rHit.Value, shift: false, control: false);
                state.OpenUserMenu(new PointF(e.X / ScaleFactor, e.Y / ScaleFactor));
                Invalidate();
            }
            return;
        }
        if (e.Button != MouseButtons.Left) return;
        var hit = At(e.Location);
        if (state.MenuKey.Length > 0 && hit is null)
        {
            if (hits.Any(h => !h.Enabled && h.Bounds.Contains(e.X / ScaleFactor, e.Y / ScaleFactor))) return;
            state.CloseMenu(); state.SelectedUsers.Clear(); Invalidate(); return;
        }
        if (hit is null) { state.Focus = ""; state.SelectedUsers.Clear(); Invalidate(); return; }
        pointer = hit; state.Focus = hit.Key; state.Pressed = hit.Key;
        if (hit.Action == "mic-test") { audio.MonitorMic = true; state.Notify("测试麦克风"); Capture = true; Invalidate(); return; }
        if (hit.Action == "field") { state.Notify(hit.Label); Edit(hit); pointer = null; state.Pressed = ""; }
        else if (hit.Action is "slider" or "scroll-bar" or "bgm-seek" or "user-vol-slider" or "mic-vol-slider")
        {
            dragging = hit; Capture = true; state.Notify(hit.Label);
            if (hit.Action == "scroll-bar")
            {
                float ratio = Math.Clamp((e.Y / ScaleFactor - hit.Bounds.Top) / Math.Max(1f, hit.Bounds.Height), 0f, 1f);
                state.SetScrollPx(hit.Value, ratio * hit.Max);
            }
            else if (hit.Action == "bgm-seek") { state.Seeking = true; state.BgmProgress = Math.Clamp((e.X / ScaleFactor - hit.Bounds.Left) / Math.Max(1f, hit.Bounds.Width), 0, 1); }
            else if (hit.Action == "user-vol-slider")
            {
                int pct = (int)MathF.Round(Math.Clamp((e.X / ScaleFactor - hit.Bounds.Left) / Math.Max(1f, hit.Bounds.Width), 0f, 1f) * 300f);
                SetSelectedUsersVolume(pct, persist: false);
            }
            else if (hit.Action == "mic-vol-slider")
            {
                int pct = (int)MathF.Round(Math.Clamp((e.X / ScaleFactor - hit.Bounds.Left) / Math.Max(1f, hit.Bounds.Width), 0f, 1f) * 300f);
                state.MicVolume = pct;
                ApplyAudioGains();
            }
            else
            {
                state.Drag(hit, e.X / ScaleFactor);
                if (hit.Value is "global-volume" or "mic-volume") ApplyAudioGains();
            }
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
            state.ChannelDragging = false; state.DragChannel = ""; state.DragKind = ""; state.DragIndex = -1;
            ReleasePointer(); Invalidate(); return;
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
        bool saveCache = dragging?.Action == "slider" && dragging.Value == "cache";
        bool saveOverlay = dragging?.Action == "slider" && dragging.Value.StartsWith("ovl-");
        bool saveUserVol = dragging?.Action is "user-vol-slider" or "mic-vol-slider"
            || (dragging?.Action == "slider" && dragging.Value is "global-volume" or "mic-volume");
        ReleasePointer();
        if (saveMapping) SaveMappingPreferences();
        if (saveCache) ApplyBgmCacheLimit();
        if (saveOverlay) SaveOverlaySlidersAndToggles(liveDrag: false);
        if (saveUserVol) SaveUserVolumes();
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
            ShowToast("频道顺序已保存");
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
        if (audio.MonitorMic) audio.MonitorMic = false;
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
            BackColor = VtrTheme.BgInput, ForeColor = VtrTheme.TextMain, AccessibleName = hit.Label,
            Bounds = new Rectangle(S(hit.Bounds.X + 8), S(hit.Bounds.Y + 8), S(hit.Bounds.Width - 16), S(Math.Max(20, hit.Bounds.Height - 14))),
            UseSystemPasswordChar = hit.Value is "password" or "password2" or "old_password" or "new_password" or "new_password2" or "token", MaxLength = 32767,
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
            state.Notify(focused.Label); if (focused.Value == "cache") ApplyBgmCacheLimit(); if (focused.Value is "enter" or "exit" or "debounce") SaveMappingPreferences(); if (focused.Value is "global-volume" or "mic-volume") SaveUserVolumes(); if (focused.Value.StartsWith("ovl-")) SaveOverlaySlidersAndToggles(liveDrag: false); Invalidate(); return true;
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
            if (!emergencyKeyHeld) { emergencyKeyHeld = true; Activate(new Hit { Action = "emergency", Label = Loc.T("dock.emergency") }); }
            e.SuppressKeyPress = true; return;
        }
        if (e.KeyCode == Keys.F11)
        {
            if (!openMicKeyHeld && (state.OpenMic || CanUseManualPtt()))
            {
                openMicKeyHeld = true;
                Activate(new Hit { Action = "open-mic", Label = Loc.T("dock.open_mic") });
            }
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
    protected override void OnKeyUp(KeyEventArgs e) { base.OnKeyUp(e); if (e.KeyCode == Keys.F12) emergencyKeyHeld = false; if (e.KeyCode == Keys.F11) openMicKeyHeld = false; if (e.KeyCode == PttKey) { keyboardHeld = false; UpdatePtt(); Invalidate(); } }
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            frame.Stop(); frame.Dispose(); statusTip.Dispose(); FinishEdit();
            trayIcon?.Dispose(); trayIcon = null;
            wristSurface?.Dispose(); gdiPool.Dispose();
            VtrAssets.DisposeAll();
        }
        base.Dispose(disposing);
    }
}
