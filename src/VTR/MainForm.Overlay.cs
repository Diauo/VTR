using System.Drawing;
using System.Globalization;
using System.Text;
using VTR.Config;
using VTR.Services;
using VTR.UI;

namespace VTR;

internal sealed partial class MainForm
{
    VrHudState? lastPushedHudState;
    readonly VrWristMirror wristMirror = new();
    long lastWristCaptureMs;
    long overlayAutoCalDeadlineMs;
    long overlayAutoRayCalDeadlineMs;
    long lastOverlaySliderSaveMs;

    // 手背短距射线交互状态
    bool wristRayWasTrigger;
    bool wristRayWasGrip;
    Hit? wristRayPressed;
    Hit? wristRayDragging;
    string wristRayLastClickKey = "";
    long wristRayLastClickMs;

    void SyncOverlayControlsFromConfig()
    {
        var cfg = vr.Overlay.CurrentConfig;
        state.Switches["ovl-enabled"] = cfg.Enabled;
        state.Switches["ovl-hud-enabled"] = cfg.Hud.Enabled;
        state.Switches["ovl-wrist-enabled"] = cfg.Wrist.Enabled;
        state.Switches["ovl-haptics-enabled"] = cfg.Haptics.Enabled;
        state.Switches["ovl-laser-enabled"] = cfg.Wrist.LaserEnabled;
        state.Switches["ovl-hud-flip"] = cfg.Hud.FlipVertical;
        state.Switches["ovl-wrist-flip"] = cfg.Wrist.FlipVertical;

        state.Sliders["ovl-hud-width"] = cfg.Hud.WidthM;
        state.Sliders["ovl-hud-dist"] = cfg.Hud.DistanceM;
        state.Sliders["ovl-hud-curve"] = cfg.Hud.Curvature;
        state.Sliders["ovl-hud-alpha"] = MathF.Round(cfg.Hud.Alpha * 100f);
        state.Sliders["ovl-hud-ox"] = cfg.Hud.OffsetXM;
        state.Sliders["ovl-hud-oy"] = cfg.Hud.OffsetYM;

        state.Sliders["ovl-wrist-width"] = cfg.Wrist.WidthM;
        state.Sliders["ovl-wrist-alpha"] = MathF.Round(cfg.Wrist.Alpha * 100f);
        state.Sliders["ovl-wrist-ray"] = cfg.Wrist.RayMaxDistanceM;
        state.Sliders["ovl-wrist-maxdist"] = cfg.Wrist.MaxDistanceM;
        state.Sliders["ovl-ray-pitch"] = cfg.Wrist.RayPitchDeg;
        state.Sliders["ovl-ray-yaw"] = cfg.Wrist.RayYawDeg;
        state.Sliders["ovl-wrist-ox"] = cfg.Wrist.OffsetXM;
        state.Sliders["ovl-wrist-oy"] = cfg.Wrist.OffsetYM;
        state.Sliders["ovl-wrist-oz"] = cfg.Wrist.OffsetZM;
        state.Sliders["ovl-wrist-show"] = cfg.Wrist.ShowAngleDeg;
        state.Sliders["ovl-wrist-hide"] = cfg.Wrist.HideAngleDeg;

        state.OverlayWristHandLabel = cfg.Wrist.Hand switch { "left" => "左手", "right" => "右手", _ => "auto" };
        state.OverlayWristSideLabel = cfg.Wrist.MountSide == "inner" ? "内侧" : "手背";
        state.OverlayWristAlwaysShow = cfg.Wrist.AlwaysShow;
        state.OverlayHudAlwaysShow = cfg.Hud.AlwaysShow;
        if (!state.Admin && state.OverlayTab == "debug") state.OverlayTab = "basic";
    }

    void SaveOverlaySlidersAndToggles(bool liveDrag)
    {
        long nowMs = Environment.TickCount64;
        if (liveDrag && nowMs - lastOverlaySliderSaveMs < 50) return;
        lastOverlaySliderSaveMs = nowMs;

        UpdateOverlayConfig(c =>
        {
            c.Enabled = state.Switches.GetValueOrDefault("ovl-enabled", true);
            c.Hud.Enabled = state.Switches.GetValueOrDefault("ovl-hud-enabled", true);
            c.Wrist.Enabled = state.Switches.GetValueOrDefault("ovl-wrist-enabled", true);
            c.Haptics.Enabled = state.Switches.GetValueOrDefault("ovl-haptics-enabled", true);
            c.Wrist.LaserEnabled = state.Switches.GetValueOrDefault("ovl-laser-enabled", true);
            c.Hud.FlipVertical = state.Switches.GetValueOrDefault("ovl-hud-flip", false);
            c.Wrist.FlipVertical = state.Switches.GetValueOrDefault("ovl-wrist-flip", false);

            c.Hud.WidthM = MathF.Round(state.Sliders["ovl-hud-width"], 2);
            c.Hud.DistanceM = MathF.Round(state.Sliders["ovl-hud-dist"], 2);
            c.Hud.Curvature = MathF.Round(state.Sliders["ovl-hud-curve"], 2);
            c.Hud.Alpha = MathF.Round(state.Sliders["ovl-hud-alpha"] / 100f, 2);
            c.Hud.OffsetXM = MathF.Round(state.Sliders["ovl-hud-ox"], 2);
            c.Hud.OffsetYM = MathF.Round(state.Sliders["ovl-hud-oy"], 2);

            c.Wrist.WidthM = MathF.Round(state.Sliders["ovl-wrist-width"], 2);
            c.Wrist.Alpha = MathF.Round(state.Sliders["ovl-wrist-alpha"] / 100f, 2);
            c.Wrist.RayMaxDistanceM = MathF.Round(state.Sliders["ovl-wrist-ray"], 2);
            c.Wrist.MaxDistanceM = MathF.Round(state.Sliders["ovl-wrist-maxdist"], 2);
            c.Wrist.RayPitchDeg = MathF.Round(state.Sliders["ovl-ray-pitch"], 1);
            c.Wrist.RayYawDeg = MathF.Round(state.Sliders["ovl-ray-yaw"], 1);
            c.Wrist.OffsetXM = MathF.Round(state.Sliders["ovl-wrist-ox"], 3);
            c.Wrist.OffsetYM = MathF.Round(state.Sliders["ovl-wrist-oy"], 3);
            c.Wrist.OffsetZM = MathF.Round(state.Sliders["ovl-wrist-oz"], 3);
            c.Wrist.ShowAngleDeg = MathF.Round(state.Sliders["ovl-wrist-show"]);
            c.Wrist.HideAngleDeg = MathF.Max(c.Wrist.ShowAngleDeg + 15f, MathF.Round(state.Sliders["ovl-wrist-hide"]));
        }, persist: !liveDrag);
    }

    void TickWristRayInput()
    {
        if (shuttingDown) return;
        var ray = vr.Overlay.WristRay;
        if (!ray.Active)
        {
            if (wristRayPressed != null || wristRayDragging != null)
            {
                if (wristRayPressed?.Action == "mic-test") audio.MonitorMic = false;
                else if (wristRayPressed?.Hold == true) { buttonHeld = false; ptt.SetSource(PttSource.MOUSE, sideMouseHeld); UpdatePtt(); }
                if (wristRayDragging?.Action == "bgm-seek") state.Seeking = false;
                if (wristRayDragging?.Action == "slider" && wristRayDragging.Value is "enter" or "exit" or "debounce")
                    SaveMappingPreferences();
                if (wristRayDragging?.Action == "slider" && wristRayDragging.Value == "cache")
                    ApplyBgmCacheLimit();
                if (wristRayDragging?.Action == "slider" && wristRayDragging.Value.StartsWith("ovl-"))
                    SaveOverlaySlidersAndToggles(liveDrag: false);
                if (wristRayPressed != null && state.Pressed == wristRayPressed.Key) state.Pressed = "";
                wristRayPressed = null;
                wristRayDragging = null;
                Invalidate();
            }
            wristRayWasTrigger = false;
            wristRayWasGrip = false;
            return;
        }

        float uiX = Math.Clamp(ray.U, 0f, 1f) * VrWristMirror.RenderWidth;
        float uiY = Math.Clamp(ray.VTopOrigin, 0f, 1f) * VrWristMirror.RenderHeight;
        var rayHits = wristMirror.LastHits;
        var hit = rayHits.LastOrDefault(h => h.Enabled && h.Bounds.Contains(uiX, uiY));
        var rayTarget = ray.RayHand == "right" ? VrHandTarget.Right : VrHandTarget.Left;

        // 另一只手握持键上升沿：在手背 UI 上模拟右键打开上下文菜单
        if (ray.GripDown && !wristRayWasGrip)
        {
            if (hit is not null && hit.Action is "channel" or "member" or "roster")
            {
                state.ContextMenu(hit, new PointF(uiX, uiY));
                vr.Overlay.EnqueueHaptic(VrHapticEvent.WakeHud, rayTarget);
                PushWristMirror(force: true);
                Invalidate();
            }
        }

        // 扳机上升沿：按下命中项或开始拖动滑块
        if (ray.TriggerDown && !wristRayWasTrigger)
        {
            FinishEdit();
            if (state.MenuKey.Length > 0 && hit is null)
            {
                if (!rayHits.Any(h => !h.Enabled && h.Bounds.Contains(uiX, uiY)))
                {
                    state.CloseMenu();
                    PushWristMirror(force: true);
                    Invalidate();
                }
            }
            else if (hit is not null)
            {
                if (hit.Action == "channel" && uiX < 30f)
                {
                    state.ToggleCollapsed(hit.Value);
                    vr.Overlay.EnqueueHaptic(VrHapticEvent.WakeHud, rayTarget);
                }
                else if (hit.Action is "slider" or "member-scroll" or "roster-scroll" or "roles-channel-scroll" or "bgm-seek")
                {
                    wristRayDragging = hit;
                    state.Focus = hit.Key;
                    ApplyWristRayDrag(hit, uiX, uiY);
                    vr.Overlay.EnqueueHaptic(VrHapticEvent.WakeHud, rayTarget);
                }
                else if (hit.Action == "field")
                {
                    ShowToast("文本输入请在桌面键盘完成");
                }
                else
                {
                    wristRayPressed = hit;
                    state.Focus = hit.Key;
                    state.Pressed = hit.Key;
                    vr.Overlay.EnqueueHaptic(VrHapticEvent.WakeHud, rayTarget);
                    if (hit.Action == "mic-test") audio.MonitorMic = true;
                    else if (hit.Hold) Activate(hit);
                }
                PushWristMirror(force: true);
                Invalidate();
            }
        }
        // 扳机按住拖动中
        else if (ray.TriggerDown && wristRayDragging is not null)
        {
            ApplyWristRayDrag(wristRayDragging, uiX, uiY);
            Invalidate();
        }
        // 扳机下降沿：提交点击或结束滑块拖动
        else if (!ray.TriggerDown && wristRayWasTrigger)
        {
            if (wristRayDragging is { } dragged)
            {
                wristRayDragging = null;
                if (dragged.Action == "bgm-seek")
                {
                    int duration = (int)Math.Max(1, state.BgmDurationMs);
                    int offset = (int)Math.Clamp(state.BgmProgress * duration, 0, duration - 1);
                    state.Seeking = false;
                    if (SelectedBgm is { } seeking) _ = SeekAndRefreshAsync(seeking, offset);
                }
                else if (dragged.Action == "slider" && dragged.Value is "enter" or "exit" or "debounce")
                    SaveMappingPreferences();
                else if (dragged.Action == "slider" && dragged.Value == "cache")
                    ApplyBgmCacheLimit();
                else if (dragged.Action == "slider" && dragged.Value.StartsWith("ovl-"))
                    SaveOverlaySlidersAndToggles(liveDrag: false);
            }
            else if (wristRayPressed is { } pressed)
            {
                wristRayPressed = null;
                if (state.Pressed == pressed.Key) state.Pressed = "";
                if (pressed.Action == "mic-test")
                {
                    audio.MonitorMic = false;
                }
                else if (pressed.Hold)
                {
                    buttonHeld = false;
                    ptt.SetSource(PttSource.MOUSE, sideMouseHeld);
                    UpdatePtt();
                }
                else if (pressed.Bounds.Contains(uiX, uiY))
                {
                    long nowMs = Environment.TickCount64;
                    bool isDoubleClick = pressed.Key == wristRayLastClickKey && nowMs - wristRayLastClickMs <= 500;
                    wristRayLastClickKey = pressed.Key;
                    wristRayLastClickMs = nowMs;

                    if (isDoubleClick && pressed.Action == "channel")
                    {
                        var ch = app.Channels.FirstOrDefault(c => c.Id == pressed.Value);
                        if (ch == null || !ch.CanEnter) ShowToast("无权进入该频道");
                        else _ = SelectAsync(ch.Id);
                    }
                    else if (isDoubleClick && pressed.Action == "track")
                    {
                        _ = RunBgmAsync("play", pressed.Value);
                    }
                    else
                    {
                        Activate(pressed);
                    }
                }
            }
            PushWristMirror(force: true);
            Invalidate();
        }

        wristRayWasTrigger = ray.TriggerDown;
        wristRayWasGrip = ray.GripDown;
    }

    void ApplyWristRayDrag(Hit dragHit, float uiX, float uiY)
    {
        if (dragHit.Action == "member-scroll") state.DragMembers(dragHit, uiY);
        else if (dragHit.Action == "roster-scroll") state.RosterScroll = (int)MathF.Round(Math.Clamp((uiY - dragHit.Bounds.Top) / dragHit.Bounds.Height, 0, 1) * dragHit.Max);
        else if (dragHit.Action == "roles-channel-scroll") state.RoleChannelScroll = (int)MathF.Round(Math.Clamp((uiY - dragHit.Bounds.Top) / dragHit.Bounds.Height, 0, 1) * dragHit.Max);
        else if (dragHit.Action == "bgm-seek") { state.Seeking = true; state.BgmProgress = Math.Clamp((uiX - dragHit.Bounds.Left) / dragHit.Bounds.Width, 0, 1); }
        else
        {
            state.Drag(dragHit, uiX);
            if (dragHit.Value.StartsWith("ovl-")) SaveOverlaySlidersAndToggles(liveDrag: true);
        }
    }

    void TickOverlayDebugUi()
    {
        if (shuttingDown) return;
        bool open = state.Modal == "vr-overlay";
        bool needDebug = open || overlayAutoCalDeadlineMs > 0 || overlayAutoRayCalDeadlineMs > 0;
        vr.Overlay.DebugCaptureEnabled = needDebug;
        if (!needDebug) return;

        var dbg = vr.Overlay.DebugSnapshot;
        var cfg = vr.Overlay.CurrentConfig;

        if (overlayAutoCalDeadlineMs > 0)
        {
            long remMs = overlayAutoCalDeadlineMs - Environment.TickCount64;
            if (remMs > 0)
            {
                state.OverlayAutoCalSeconds = Math.Max(1, (int)Math.Ceiling(remMs / 1000.0));
            }
            else
            {
                overlayAutoCalDeadlineMs = 0;
                state.OverlayAutoCalSeconds = 0;
                ApplyRecommendedWristAngle(dbg);
            }
        }

        if (overlayAutoRayCalDeadlineMs > 0)
        {
            long remMs = overlayAutoRayCalDeadlineMs - Environment.TickCount64;
            if (remMs > 0)
            {
                state.OverlayAutoRayCalSeconds = Math.Max(1, (int)Math.Ceiling(remMs / 1000.0));
            }
            else
            {
                overlayAutoRayCalDeadlineMs = 0;
                state.OverlayAutoRayCalSeconds = 0;
                ApplyRecommendedRayAngles(dbg);
            }
        }

        if (!open) return;

        if (!state.Admin && state.OverlayTab == "debug") state.OverlayTab = "basic";

        state.OverlayWristHandLabel = cfg.Wrist.Hand switch { "left" => "左手", "right" => "右手", _ => "auto" };
        state.OverlayWristSideLabel = cfg.Wrist.MountSide == "inner" ? "内侧" : "手背";
        state.OverlayWristAlwaysShow = cfg.Wrist.AlwaysShow;
        state.OverlayHudAlwaysShow = cfg.Hud.AlwaysShow;
        state.OverlayConfigPathHint = "配置：" + Path.GetFileName(vr.Overlay.ConfigPath) + "（保存即热重载）";

        // 仅管理员调试页需要高频刷新硬件位姿文本；其余页在倒计时期间刷新
        if (state.OverlayTab != "debug")
        {
            if (overlayAutoCalDeadlineMs > 0 || overlayAutoRayCalDeadlineMs > 0) Invalidate();
            return;
        }

        static string F3(float v) => v.ToString("0.000", CultureInfo.InvariantCulture);
        static string F2(float v) => v.ToString("0.00", CultureInfo.InvariantCulture);
        static string F1(float v) => v.ToString("0.0", CultureInfo.InvariantCulture);

        state.OverlayDebugHmd = dbg.HmdValid
            ? $"HMD   pos ({F2(dbg.HmdX)}, {F2(dbg.HmdY)}, {F2(dbg.HmdZ)})   rot (P {F1(dbg.HmdPitch)}°, Y {F1(dbg.HmdYaw)}°, R {F1(dbg.HmdRoll)}°)"
            : "HMD   未追踪（等待 SteamVR）";

        state.OverlayDebugLeft = dbg.LeftValid
            ? $"左手  pos ({F2(dbg.LeftX)}, {F2(dbg.LeftY)}, {F2(dbg.LeftZ)})   rot (P {F1(dbg.LeftPitch)}°, Y {F1(dbg.LeftYaw)}°, R {F1(dbg.LeftRoll)}°) · 距头显 {DistanceText(float.IsFinite(dbg.LeftDistM) ? dbg.LeftDistM : null)}"
            : "左手  未追踪";

        state.OverlayDebugRight = dbg.RightValid
            ? $"右手  pos ({F2(dbg.RightX)}, {F2(dbg.RightY)}, {F2(dbg.RightZ)})   rot (P {F1(dbg.RightPitch)}°, Y {F1(dbg.RightYaw)}°, R {F1(dbg.RightRoll)}°) · 距头显 {DistanceText(float.IsFinite(dbg.RightDistM) ? dbg.RightDistM : null)}"
            : "右手  未追踪";

        string modeText = !dbg.OverlayReady ? "覆层未就绪"
            : dbg.InCommsMode ? "沟通态（手背强制隐藏）"
            : dbg.WristVisible ? "翻手显示中" : "待机隐藏";
        string sideLabel = cfg.Wrist.MountSide == "inner" ? "手腕内侧(inner)" : "手背(back)";
        string wDist = float.IsFinite(dbg.WristDistanceM) ? F2(dbg.WristDistanceM) + "m" : "—";
        state.OverlayDebugWristStatus = $"状态：{modeText} · 绑定：{dbg.WristBoundSide}({sideLabel}) · 距头显 {wDist}(≤{F2(cfg.Wrist.MaxDistanceM)}m) · Alpha {F2(dbg.WristAlpha)}";

        string panelDeg = float.IsFinite(dbg.WristPanelAngleDeg) ? F1(dbg.WristPanelAngleDeg) + "°" : "—";
        string gazeDeg = float.IsFinite(dbg.WristGazeAngleDeg) ? F1(dbg.WristGazeAngleDeg) + "°" : "—";
        state.OverlayDebugWristAngles = $"面板法线夹角：{panelDeg}（<{F1(cfg.Wrist.ShowAngleDeg)}°显示 / >{F1(cfg.Wrist.HideAngleDeg)}°隐藏） · 头显注视角：{gazeDeg}（≤{F1(cfg.Wrist.HmdGazeMaxDeg)}°）";

        state.OverlayDebugWristConfig = $"偏移 ({F3(cfg.Wrist.OffsetXM)}, {F3(cfg.Wrist.OffsetYM)}, {F3(cfg.Wrist.OffsetZM)})m · 旋转 P {F1(cfg.Wrist.RotPitchDeg)}° Y {F1(cfg.Wrist.RotYawDeg)}° R {F1(cfg.Wrist.RotRollDeg)}° · 宽 {F2(cfg.Wrist.WidthM)}m";

        string rayRec = dbg.HasRecommendedRay ? $" · 推荐激光 P {F1(dbg.RecRayPitchDeg)}° Y {F1(dbg.RecRayYawDeg)}°" : "";
        state.OverlayDebugRay = dbg.RayHit
            ? $"短距射线：命中 {F2(dbg.RayDistM)}m UV({F2(dbg.RayU)},{F2(dbg.RayV)}) · 激光 P {F1(cfg.Wrist.RayPitchDeg)}° Y {F1(cfg.Wrist.RayYawDeg)}°{rayRec}"
            : $"短距射线：未命中（上限 {F2(cfg.Wrist.RayMaxDistanceM)}m） · 激光 P {F1(cfg.Wrist.RayPitchDeg)}° Y {F1(cfg.Wrist.RayYawDeg)}°{rayRec}";

        state.OverlayDebugRecommended = dbg.HasRecommendedEuler
            ? $"推荐手背旋转：rot_pitch_deg = {F1(dbg.RecPitchDeg)}  |  rot_yaw_deg = {F1(dbg.RecYawDeg)}  |  rot_roll_deg = {F1(dbg.RecRollDeg)}"
            : "推荐手背旋转：请戴头显并保持绑定的手柄处于追踪状态…";

        Invalidate();
    }

    bool ActivateOverlayDebug(Hit hit)
    {
        switch (hit.Action)
        {
            case "ovl-tab":
                state.Activate(hit);
                SyncOverlayControlsFromConfig();
                TickOverlayDebugUi();
                return true;
            case "ovl-wrist-hand":
                UpdateOverlayConfig(c => c.Wrist.Hand = c.Wrist.Hand switch { "auto" => "left", "left" => "right", _ => "auto" });
                SyncOverlayControlsFromConfig();
                ShowToast("手背绑定手已切换");
                return true;
            case "ovl-wrist-side":
                UpdateOverlayConfig(c => c.Wrist.MountSide = c.Wrist.MountSide == "inner" ? "back" : "inner");
                SyncOverlayControlsFromConfig();
                ShowToast("挂载面已切换（手背 / 手腕内侧）");
                return true;
            case "ovl-wrist-always":
                UpdateOverlayConfig(c => c.Wrist.AlwaysShow = !c.Wrist.AlwaysShow);
                SyncOverlayControlsFromConfig();
                ShowToast("手背常驻预览已切换");
                return true;
            case "ovl-hud-always":
                UpdateOverlayConfig(c => c.Hud.AlwaysShow = !c.Hud.AlwaysShow);
                SyncOverlayControlsFromConfig();
                ShowToast("HUD 常驻校准已切换");
                return true;
            case "ovl-auto-cal":
                overlayAutoRayCalDeadlineMs = 0;
                state.OverlayAutoRayCalSeconds = 0;
                if (overlayAutoCalDeadlineMs > 0)
                {
                    overlayAutoCalDeadlineMs = 0;
                    state.OverlayAutoCalSeconds = 0;
                    ShowToast("已取消手背自动校准");
                }
                else
                {
                    overlayAutoCalDeadlineMs = Environment.TickCount64 + 5000;
                    state.OverlayAutoCalSeconds = 5;
                    ShowToast("请在 5 秒内戴头显自然抬手看表，到点将自动对齐手背并保存");
                }
                return true;
            case "ovl-auto-ray-cal":
                overlayAutoCalDeadlineMs = 0;
                state.OverlayAutoCalSeconds = 0;
                if (overlayAutoRayCalDeadlineMs > 0)
                {
                    overlayAutoRayCalDeadlineMs = 0;
                    state.OverlayAutoRayCalSeconds = 0;
                    ShowToast("已取消激光自动校准");
                }
                else
                {
                    overlayAutoRayCalDeadlineMs = Environment.TickCount64 + 5000;
                    state.OverlayAutoRayCalSeconds = 5;
                    ShowToast("请在 5 秒内翻手看面板并用另一只手自然指向面板中央，到点自动对齐激光");
                }
                return true;
            case "ovl-apply-rec":
                ApplyRecommendedWristAngle(vr.Overlay.DebugSnapshot);
                return true;
            case "ovl-copy-debug":
                CopyOverlayDebugToClipboard();
                return true;
            case "ovl-wrist-reset":
                UpdateOverlayConfig(c =>
                {
                    var def = new VrOverlayConfig.WristOverlaySettings();
                    c.Wrist.MountSide = def.MountSide;
                    c.Wrist.OffsetXM = def.OffsetXM;
                    c.Wrist.OffsetYM = def.OffsetYM;
                    c.Wrist.OffsetZM = def.OffsetZM;
                    c.Wrist.RotPitchDeg = def.RotPitchDeg;
                    c.Wrist.RotYawDeg = def.RotYawDeg;
                    c.Wrist.RotRollDeg = def.RotRollDeg;
                    c.Wrist.WidthM = def.WidthM;
                    c.Wrist.ShowAngleDeg = def.ShowAngleDeg;
                    c.Wrist.HideAngleDeg = def.HideAngleDeg;
                    c.Wrist.HmdGazeMaxDeg = def.HmdGazeMaxDeg;
                    c.Wrist.MaxDistanceM = def.MaxDistanceM;
                    c.Wrist.RayMaxDistanceM = def.RayMaxDistanceM;
                    c.Wrist.RayOffsetXM = def.RayOffsetXM;
                    c.Wrist.RayOffsetYM = def.RayOffsetYM;
                    c.Wrist.RayOffsetZM = def.RayOffsetZM;
                    c.Wrist.RayPitchDeg = def.RayPitchDeg;
                    c.Wrist.RayYawDeg = def.RayYawDeg;
                    c.Wrist.LaserEnabled = def.LaserEnabled;
                });
                SyncOverlayControlsFromConfig();
                ShowToast("已恢复手背默认位姿与尺寸（0.48m）");
                return true;
            case "ovl-reset-all":
                vr.Overlay.ApplyAndSaveConfig(new VrOverlayConfig());
                SyncOverlayControlsFromConfig();
                TickOverlayDebugUi();
                ShowToast("已恢复全部 VR 覆层默认配置");
                return true;
            default:
                return false;
        }
    }

    void UpdateOverlayConfig(Action<VrOverlayConfig> mutate, bool persist = true)
    {
        var copy = vr.Overlay.CloneConfig();
        mutate(copy);
        if (!persist)
        {
            vr.Overlay.ApplyConfigInMemory(copy);
        }
        else if (!vr.Overlay.ApplyAndSaveConfig(copy, out string? error))
        {
            Log.Warn("保存 vr_overlay.json 失败：" + error);
            ShowToast("覆层配置保存失败：" + error);
        }
        TickOverlayDebugUi();
    }

    void ApplyRecommendedWristAngle(VrOverlayDebugSnapshot dbg)
    {
        if (!dbg.HasRecommendedEuler)
        {
            ShowToast("未检测到有效头显/手柄姿态，无法校准");
            return;
        }
        float p = MathF.Round(dbg.RecPitchDeg, 1);
        float y = MathF.Round(dbg.RecYawDeg, 1);
        float r = MathF.Round(dbg.RecRollDeg, 1);
        UpdateOverlayConfig(c =>
        {
            c.Wrist.RotPitchDeg = p;
            c.Wrist.RotYawDeg = y;
            c.Wrist.RotRollDeg = r;
        });
        vr.Overlay.EnqueueHaptic(VrHapticEvent.SwitchChannel);
        ShowToast($"手背角度已自动校准并保存 (P={p:0.0}°, Y={y:0.0}°, R={r:0.0}°)");
    }

    void ApplyRecommendedRayAngles(VrOverlayDebugSnapshot dbg)
    {
        if (!dbg.HasRecommendedRay)
        {
            ShowToast("未检测到双手有效姿态，无法校准激光指向");
            return;
        }
        float p = MathF.Round(dbg.RecRayPitchDeg, 1);
        float y = MathF.Round(dbg.RecRayYawDeg, 1);
        UpdateOverlayConfig(c =>
        {
            c.Wrist.RayPitchDeg = p;
            c.Wrist.RayYawDeg = y;
        });
        SyncOverlayControlsFromConfig();
        vr.Overlay.EnqueueHaptic(VrHapticEvent.SwitchChannel, VrHandTarget.Both);
        ShowToast($"激光指向已自动校准并保存 (俯仰={p:0.0}°, 偏航={y:0.0}°)");
    }

    void CopyOverlayDebugToClipboard()
    {
        try
        {
            var prevTab = state.OverlayTab;
            state.OverlayTab = "debug";
            TickOverlayDebugUi();
            state.OverlayTab = prevTab;

            var dbg = vr.Overlay.DebugSnapshot;
            var cfg = vr.Overlay.CurrentConfig;
            static string F1(float v) => v.ToString("0.0", CultureInfo.InvariantCulture);
            var sb = new StringBuilder();
            sb.AppendLine("=== VTR VR Overlay Debug ===");
            sb.AppendLine(state.OverlayDebugHmd);
            sb.AppendLine(state.OverlayDebugLeft);
            sb.AppendLine(state.OverlayDebugRight);
            sb.AppendLine(state.OverlayDebugWristStatus);
            sb.AppendLine(state.OverlayDebugWristAngles);
            sb.AppendLine(state.OverlayDebugWristConfig);
            sb.AppendLine(state.OverlayDebugRay);
            sb.AppendLine(state.OverlayDebugRecommended);
            if (dbg.HasRecommendedEuler)
            {
                sb.AppendLine();
                sb.AppendLine("// 可直接覆盖 data/vr_overlay.json 的 wrist 旋转字段:");
                sb.AppendLine($"\"mount_side\": \"{cfg.Wrist.MountSide}\",");
                sb.AppendLine($"\"rot_pitch_deg\": {F1(dbg.RecPitchDeg)},");
                sb.AppendLine($"\"rot_yaw_deg\": {F1(dbg.RecYawDeg)},");
                sb.AppendLine($"\"rot_roll_deg\": {F1(dbg.RecRollDeg)},");
            }
            if (dbg.HasRecommendedRay)
            {
                sb.AppendLine($"\"ray_pitch_deg\": {F1(dbg.RecRayPitchDeg)},");
                sb.AppendLine($"\"ray_yaw_deg\": {F1(dbg.RecRayYawDeg)},");
            }
            Clipboard.SetText(sb.ToString());
            ShowToast("已复制实时位姿与推荐角度到剪贴板");
        }
        catch (Exception ex)
        {
            ShowToast("复制失败：" + ex.Message);
        }
    }

    void PushWristMirror(bool force)
    {
        if (shuttingDown || !vr.Overlay.WantsWristUpdates) return;
        long nowMs = Environment.TickCount64;
        int fps = Math.Clamp(vr.Overlay.CurrentConfig.Wrist.RefreshFps, 4, 24);
        long minIntervalMs = Math.Max(40, 1000 / fps);
        if (!force && lastWristCaptureMs != 0 && nowMs - lastWristCaptureMs < minIntervalMs) return;

        lastWristCaptureMs = nowMs;
        if (wristMirror.Capture(state, force: false, out var rgba))
        {
            vr.Overlay.UpdateWristFrame(rgba, wristMirror.Width, wristMirror.Height);
        }
    }

    void SyncOverlayPreferences()
    {
        var pttBinding = config.Bindings.FirstOrDefault(b => b.Valid && b.Func == "ptt");
        vr.Overlay.SetPreferredPttHand(pttBinding?.Hand ?? "");
        SyncOverlayControlsFromConfig();
        PushHudState(force: true);
    }

    void TriggerHudHintHighlight(string actionCode)
    {
        float sec = vr.Overlay.CurrentConfig.Hud.HintHighlightSec;
        hudHintHighlightAction = actionCode;
        hudHintHighlightUntilMs = Environment.TickCount64 + (long)MathF.Round(sec * 1000f);
    }

    void PushHudState(bool force)
    {
        if (shuttingDown) return;
        if (!force && !vr.Overlay.WantsHudUpdates) return;

        var overlayCfg = vr.Overlay.CurrentConfig;
        var colorOverrides = overlayCfg.ChannelColors;

        var channelIndex = new Dictionary<string, int>(app.Channels.Count);
        for (int i = 0; i < app.Channels.Count; i++)
            channelIndex[app.Channels[i].Id] = i;

        Color ColorFor(string channelId, bool isBroadcast) =>
            VrHudState.ResolveChannelColor(
                channelId,
                isBroadcast,
                channelIndex.GetValueOrDefault(channelId, -1),
                colorOverrides);

        var switchable = app.Channels
            .Where(c => c.Kind != "broadcast" && c.CanEnter && c.CanTransmit && app.Listening.Contains(c.Id))
            .ToArray();

        bool isTemp = borrow?.Borrowed == true && !string.IsNullOrEmpty(borrow.ActiveTempChannel);
        bool txConnecting = app.Connected && (borrow?.IsTempConnecting == true || app.IsSwitchingTx
            || (!string.IsNullOrEmpty(app.TxChannelId) && !app.TxMediaReady));
        // 切换中或临时切入时优先展示目标频道名 + 连接中徽章，让用户操作瞬间即见响应，同时明确未就绪前勿开口。
        string txId = isTemp ? (borrow?.ActiveTempChannel ?? "")
            : app.IsSwitchingTx ? (app.PendingChannelId ?? app.TxChannelId ?? "")
            : (app.TxChannelId ?? "");
        var currentRow = app.Channels.FirstOrDefault(c => c.Id == txId);
        bool currentIsBroadcast = currentRow?.Kind == "broadcast";

        string prevName = "";
        string nextName = "";
        if (switchable.Length > 1)
        {
            int idx = Array.FindIndex(switchable, c => c.Id == txId);
            if (idx >= 0)
            {
                prevName = switchable[(idx - 1 + switchable.Length) % switchable.Length].Name;
                nextName = switchable[(idx + 1) % switchable.Length].Name;
            }
            else
            {
                prevName = switchable[^1].Name;
                nextName = switchable[0].Name;
            }
        }

        string currentName = !app.Connected
            ? (app.Reconnecting ? "重连中…" : "未连接")
            : currentRow != null ? currentRow.Name
            : txId.Length > 0 ? state.ChannelName(txId)
            : "无发射目标";

        Color currentColor = txId.Length > 0
            ? ColorFor(txId, currentIsBroadcast)
            : Color.FromArgb(104, 224, 158);

        var listeningChips = new List<VrHudChannelChip>();
        foreach (var ch in app.Channels)
        {
            if (!app.Listening.Contains(ch.Id)) continue;
            bool isBcst = ch.Kind == "broadcast";
            listeningChips.Add(new VrHudChannelChip(
                ch.Id,
                ch.Name,
                ColorFor(ch.Id, isBcst),
                IsTransmit: ch.Id == txId,
                IsBroadcast: isBcst,
                IsTemporary: isTemp && ch.Id == preferences.Mapping.TemporaryChannel));
        }

        var activeWaves = voiceActivity.Snapshot(overlayCfg.Hud.SquelchTailSec);
        var speakerRows = new List<VrHudSpeakerRow>(activeWaves.Count);
        foreach (var w in activeWaves)
        {
            var chRow = app.Channels.FirstOrDefault(c => c.Id == w.ChannelId);
            bool chBcst = chRow?.Kind == "broadcast";
            string chName = chRow?.Name ?? (w.ChannelId.Length > 0 ? state.ChannelName(w.ChannelId) : "频道");
            string callsign = w.IsSelf
                ? (app.Session?.Callsign ?? state.Fields.GetValueOrDefault("callsign", "本机"))
                : state.MemberLabel(w.Identity);
            speakerRows.Add(new VrHudSpeakerRow(
                w.ChannelId,
                chName,
                callsign,
                ColorFor(w.ChannelId, chBcst),
                w.IsSelf,
                w.TailAlpha,
                w.IsTail,
                w.Bars));
        }

        long nowMs = Environment.TickCount64;
        float highlightMs = Math.Max(100f, overlayCfg.Hud.HintHighlightSec * 1000f);
        float remaining = hudHintHighlightUntilMs - nowMs;
        float highlightProgress = remaining > 0f ? Math.Clamp(remaining / highlightMs, 0f, 1f) : 0f;
        string activeCode = highlightProgress > 0f ? hudHintHighlightAction : "";

        var hints = VrHudState.BuildHints(
            config.Bindings,
            config.MappingEnabled,
            config.PttMode,
            id => state.ChannelName(id),
            activeCode);

        var hudState = new VrHudState(
            Connected: app.Connected,
            Transmitting: ptt.IsOn,
            EmergencyMuted: state.Emergency,
            SafeOff: ptt.State == PttState.SAFE_OFF,
            PrevChannelName: prevName,
            CurrentChannelId: txId,
            CurrentChannelName: currentName,
            CurrentChannelColor: currentColor,
            CurrentIsBroadcast: currentIsBroadcast,
            IsTemporaryBorrow: isTemp,
            NextChannelName: nextName,
            ListeningChannels: listeningChips,
            Speakers: speakerRows,
            Hints: hints,
            HintHighlightProgress: highlightProgress,
            HighlightActionCode: activeCode,
            TxConnecting: txConnecting);

        if (hudState.VisualEquals(lastPushedHudState)) return;
        lastPushedHudState = hudState;
        vr.Overlay.UpdateHudState(hudState);
    }
}
