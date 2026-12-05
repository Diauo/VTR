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
    VtrWristSurface? wristSurface;
    long lastWristCaptureMs;
    long overlayAutoCalDeadlineMs;
    long overlayAutoRayCalDeadlineMs;
    long lastOverlaySliderSaveMs;

    // 手背短距射线交互状态（含摇杆滚动与扳机拖拽滚动）
    bool wristRayWasTrigger;
    bool wristRayWasGrip;
    Hit? wristRayPressed;
    Hit? wristRayDragging;
    string wristRayLastClickKey = "";
    long wristRayLastClickMs;
    long wristRayLastTickMs;
    string wristRayScrollKey = "";
    float wristRayScrollMax;
    float wristRayPressStartY;
    float wristRayScrollStartPx;
    bool wristRayScrollDragging;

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
        state.Switches["ovl-hud-ambient"] = cfg.Hud.AmbientModeEnabled;
        state.Switches["ovl-hud-avatars"] = cfg.Hud.AvatarsEnabled;
        state.Switches["ovl-hud-subtitles"] = cfg.Hud.SubtitlesEnabled;

        state.Sliders["ovl-hud-width"] = cfg.Hud.WidthM;
        state.Sliders["ovl-hud-dist"] = cfg.Hud.DistanceM;
        state.Sliders["ovl-hud-curve"] = cfg.Hud.Curvature;
        state.Sliders["ovl-hud-alpha"] = MathF.Round(cfg.Hud.Alpha * 100f);
        state.Sliders["ovl-hud-ox"] = cfg.Hud.OffsetXM;
        state.Sliders["ovl-hud-oy"] = cfg.Hud.OffsetYM;

        state.Sliders["ovl-wrist-width"] = cfg.Wrist.WidthM;
        state.Sliders["ovl-wrist-alpha"] = MathF.Round(cfg.Wrist.Alpha * 100f);
        state.Sliders["ovl-ray-oz"] = cfg.Wrist.RayOffsetZM;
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
        state.OverlayActiveAvatarLayout = cfg.Hud.ActiveAvatarLayout == "vertical" ? "vertical" : "horizontal";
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
            c.Hud.AmbientModeEnabled = state.Switches.GetValueOrDefault("ovl-hud-ambient", true);
            c.Hud.AvatarsEnabled = state.Switches.GetValueOrDefault("ovl-hud-avatars", true);
            c.Hud.SubtitlesEnabled = state.Switches.GetValueOrDefault("ovl-hud-subtitles", true);
            c.Hud.ActiveAvatarLayout = state.OverlayActiveAvatarLayout == "vertical" ? "vertical" : "horizontal";

            c.Hud.WidthM = MathF.Round(state.Sliders["ovl-hud-width"], 2);
            c.Hud.DistanceM = MathF.Round(state.Sliders["ovl-hud-dist"], 2);
            c.Hud.Curvature = MathF.Round(state.Sliders["ovl-hud-curve"], 2);
            c.Hud.Alpha = MathF.Round(state.Sliders["ovl-hud-alpha"] / 100f, 2);
            c.Hud.OffsetXM = MathF.Round(state.Sliders["ovl-hud-ox"], 2);
            c.Hud.OffsetYM = MathF.Round(state.Sliders["ovl-hud-oy"], 2);

            c.Wrist.WidthM = MathF.Round(state.Sliders["ovl-wrist-width"], 2);
            c.Wrist.Alpha = MathF.Round(state.Sliders["ovl-wrist-alpha"] / 100f, 2);
            c.Wrist.RayOffsetZM = MathF.Round(state.Sliders["ovl-ray-oz"], 3);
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
        if (shuttingDown || wristSurface is null) return;
        var pointerEv = vr.Overlay.ReadWristPointerEvent();
        if (!pointerEv.Active)
        {
            if (wristRayPressed != null || wristRayDragging != null)
            {
                if (wristRayPressed?.Action == "mic-test") audio.MonitorMic = false;
                else if (wristRayPressed?.Hold == true) { buttonHeld = false; ptt.SetSource(PttSource.MOUSE, sideMouseHeld); UpdatePtt(); }
                if (wristRayDragging?.Action == "bgm-seek") state.Seeking = false;
                if (wristRayDragging?.Action is "user-vol-slider" or "mic-vol-slider"
                    || (wristRayDragging?.Action == "slider" && wristRayDragging.Value is "global-volume" or "mic-volume"))
                    SaveUserVolumes();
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
            wristRayScrollDragging = false;
            wristRayScrollKey = "";
            wristRayLastTickMs = 0;
            return;
        }

        long tickNowMs = Environment.TickCount64;
        float tickDt = wristRayLastTickMs > 0 ? Math.Clamp((tickNowMs - wristRayLastTickMs) / 1000f, 0.005f, 0.1f) : 0.04f;
        wristRayLastTickMs = tickNowMs;

        var (uiX, uiY) = pointerEv.ToPixel(wristSurface.Width, wristSurface.Height);
        var rayHits = wristSurface.LastHits;
        var hit = rayHits.LastOrDefault(h => h.Enabled && h.Bounds.Contains(uiX, uiY));
        var rayTarget = pointerEv.RayHand == "right" ? VrHandTarget.Right : VrHandTarget.Left;

        // 1) 摇杆上下滚动：只要激光指向可滚动区域（或下拉菜单），直接推摇杆即可流畅滚动
        if (MathF.Abs(pointerEv.ScrollY) > 0.18f && !app.Reconnecting)
        {
            if (state.MenuKey.Length > 0 && state.MenuItems.Count > 0)
            {
                int step = pointerEv.ScrollY > 0 ? -1 : 1;
                int visible = Math.Max(1, (int)((wristSurface.Height - VtrTheme.TopBarH - VtrTheme.DockH - 20f) / 36f));
                int nextMenu = Math.Clamp(state.MenuScroll + step, 0, Math.Max(0, state.MenuItems.Count - visible));
                if (nextMenu != state.MenuScroll)
                {
                    state.MenuScroll = nextMenu;
                    PushWristMirror(force: true);
                    Invalidate();
                }
            }
            else
            {
                var scrollRegion = wristSurface.LastScrollRegions.LastOrDefault(r => r.MaxScroll > 0f && r.Bounds.Contains(uiX, uiY));
                if (scrollRegion.Key is { Length: > 0 })
                {
                    float cur = state.GetScrollPx(scrollRegion.Key);
                    // 摇杆向上(+Y) 内容向下移(scrollPx 减小)；摇杆向下(-Y) 内容向上移(scrollPx 增大)
                    float next = Math.Clamp(cur - pointerEv.ScrollY * 560f * tickDt, 0f, scrollRegion.MaxScroll);
                    if (MathF.Abs(next - cur) > 0.25f)
                    {
                        state.SetScrollPx(scrollRegion.Key, next);
                        PushWristMirror(force: true);
                        Invalidate();
                    }
                }
            }
        }

        // 实时激光悬停反馈（VR 手背 2px 电光青描边高亮）
        string rayHover = wristRayScrollDragging ? "" : (hit?.Key ?? "");
        if (state.Hover != rayHover)
        {
            state.Hover = rayHover;
            PushWristMirror(force: true);
        }

        // 扳机上升沿：按下命中项或准备拖拽滚动
        if (pointerEv.TriggerDown && !wristRayWasTrigger)
        {
            FinishEdit();
            wristRayScrollDragging = false;
            var underScroll = wristSurface.LastScrollRegions.LastOrDefault(r => r.MaxScroll > 0f && r.Bounds.Contains(uiX, uiY));
            if (underScroll.Key is { Length: > 0 } && (hit == null || hit.Action is not ("slider" or "scroll-bar" or "bgm-seek" or "user-vol-slider" or "mic-vol-slider" or "ptt" or "mic-test")))
            {
                wristRayScrollKey = underScroll.Key;
                wristRayScrollMax = underScroll.MaxScroll;
                wristRayPressStartY = uiY;
                wristRayScrollStartPx = state.GetScrollPx(underScroll.Key);
            }
            else
            {
                wristRayScrollKey = "";
            }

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
                if (hit.Action is "slider" or "scroll-bar" or "bgm-seek" or "user-vol-slider" or "mic-vol-slider")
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
        // 扳机按住拖动中（滑块拖动 或 手势拖拽滚动）
        else if (pointerEv.TriggerDown)
        {
            if (wristRayDragging is not null)
            {
                ApplyWristRayDrag(wristRayDragging, uiX, uiY);
                PushWristMirror(force: true);
                Invalidate();
            }
            else if (wristRayScrollKey.Length > 0)
            {
                float dy = uiY - wristRayPressStartY;
                if (!wristRayScrollDragging && MathF.Abs(dy) > 10f)
                {
                    // 超过 10px 阈值切换为流畅拖拽滚动，并取消原按钮按压避免松手误触发点击
                    wristRayScrollDragging = true;
                    if (wristRayPressed != null && state.Pressed == wristRayPressed.Key) state.Pressed = "";
                    wristRayPressed = null;
                }
                if (wristRayScrollDragging)
                {
                    float next = Math.Clamp(wristRayScrollStartPx - dy, 0f, wristRayScrollMax);
                    state.SetScrollPx(wristRayScrollKey, next);
                    PushWristMirror(force: true);
                    Invalidate();
                }
            }
        }
        // 扳机下降沿：提交点击/双击或结束滑块/滚动拖动
        else if (!pointerEv.TriggerDown && wristRayWasTrigger)
        {
            if (wristRayScrollDragging)
            {
                wristRayScrollDragging = false;
                wristRayScrollKey = "";
            }
            else if (wristRayDragging is { } dragged)
            {
                wristRayDragging = null;
                if (dragged.Action == "bgm-seek")
                {
                    int duration = (int)Math.Max(1, state.BgmDurationMs);
                    int offset = (int)Math.Clamp(state.BgmProgress * duration, 0, duration - 1);
                    state.Seeking = false;
                    if (SelectedBgm is { } seeking) _ = SeekAndRefreshAsync(seeking, offset);
                }
                else if (dragged.Action is "user-vol-slider" or "mic-vol-slider"
                    || (dragged.Action == "slider" && dragged.Value is "global-volume" or "mic-volume"))
                {
                    SaveUserVolumes();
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

                    if (isDoubleClick && !string.IsNullOrEmpty(pressed.DoubleClickAction))
                    {
                        Activate(new Hit { Action = pressed.DoubleClickAction, Value = pressed.DoubleClickValue, Label = pressed.Label, Enabled = pressed.Enabled });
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
            wristRayScrollKey = "";
            PushWristMirror(force: true);
            Invalidate();
        }

        wristRayWasTrigger = pointerEv.TriggerDown;
        wristRayWasGrip = pointerEv.GripDown;
    }

    void ApplyWristRayDrag(Hit dragHit, float uiX, float uiY)
    {
        if (dragHit.Action == "scroll-bar")
        {
            float ratio = Math.Clamp((uiY - dragHit.Bounds.Top) / Math.Max(1f, dragHit.Bounds.Height), 0f, 1f);
            state.SetScrollPx(dragHit.Value, ratio * dragHit.Max);
        }
        else if (dragHit.Action == "bgm-seek") { state.Seeking = true; state.BgmProgress = Math.Clamp((uiX - dragHit.Bounds.Left) / Math.Max(1f, dragHit.Bounds.Width), 0, 1); }
        else if (dragHit.Action == "user-vol-slider")
        {
            int pct = (int)MathF.Round(Math.Clamp((uiX - dragHit.Bounds.Left) / Math.Max(1f, dragHit.Bounds.Width), 0f, 1f) * 300f);
            SetSelectedUsersVolume(pct, persist: false);
        }
        else if (dragHit.Action == "mic-vol-slider")
        {
            int pct = (int)MathF.Round(Math.Clamp((uiX - dragHit.Bounds.Left) / Math.Max(1f, dragHit.Bounds.Width), 0f, 1f) * 300f);
            state.MicVolume = pct;
            ApplyAudioGains();
        }
        else
        {
            state.Drag(dragHit, uiX);
            if (dragHit.Value is "global-volume" or "mic-volume") ApplyAudioGains();
            if (dragHit.Value.StartsWith("ovl-")) SaveOverlaySlidersAndToggles(liveDrag: true);
        }
    }

    void TickOverlayDebugUi()
    {
        if (shuttingDown) return;
        bool open = state.Modal == "vr-overlay" || state.Page == "vr";
        bool debugVisible = (state.Modal == "vr-overlay" && state.OverlayTab == "debug")
            || (state.Page == "vr" && state.VrSubTab == "debug");
        bool needDebug = debugVisible || overlayAutoCalDeadlineMs > 0 || overlayAutoRayCalDeadlineMs > 0;
        vr.Overlay.DebugCaptureEnabled = needDebug;
        if (!open && !needDebug) return;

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
        if (!state.Admin && state.VrSubTab == "debug") state.VrSubTab = "gesture";

        state.OverlayWristHandLabel = cfg.Wrist.Hand switch { "left" => "左手", "right" => "右手", _ => "auto" };
        state.OverlayWristSideLabel = cfg.Wrist.MountSide == "inner" ? "内侧" : "手背";
        state.OverlayActiveAvatarLayout = cfg.Hud.ActiveAvatarLayout == "vertical" ? "vertical" : "horizontal";
        state.OverlayWristAlwaysShow = cfg.Wrist.AlwaysShow;
        state.OverlayHudAlwaysShow = cfg.Hud.AlwaysShow;
        state.OverlayConfigPathHint = "配置：" + Path.GetFileName(vr.Overlay.ConfigPath) + "（保存即热重载）";

        // 仅管理员调试页需要高频刷新硬件位姿文本；其余页在倒计时期间刷新
        if (!debugVisible)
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
            : dbg.WristVisible ? "翻手显示中（已暂停 HUD）"
            : dbg.InCommsMode ? "HUD 显示中（手背待机）" : "待机隐藏";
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
            : $"短距射线：未命中 · 激光 P {F1(cfg.Wrist.RayPitchDeg)}° Y {F1(cfg.Wrist.RayYawDeg)}°{rayRec}";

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
            case "ovl-wrist-hand-set":
                UpdateOverlayConfig(c => c.Wrist.Hand = hit.Value is "left" or "right" ? hit.Value : "auto");
                SyncOverlayControlsFromConfig();
                ShowToast("手背绑定手已更新");
                return true;
            case "ovl-wrist-side":
                UpdateOverlayConfig(c => c.Wrist.MountSide = c.Wrist.MountSide == "inner" ? "back" : "inner");
                SyncOverlayControlsFromConfig();
                ShowToast("挂载面已切换（手背 / 手腕内侧）");
                return true;
            case "ovl-wrist-side-set":
                UpdateOverlayConfig(c => c.Wrist.MountSide = hit.Value == "inner" ? "inner" : "back");
                SyncOverlayControlsFromConfig();
                ShowToast("挂载面已更新");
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
            case "ovl-avatar-layout":
                UpdateOverlayConfig(c => c.Hud.ActiveAvatarLayout = hit.Value == "vertical" ? "vertical" : "horizontal");
                SyncOverlayControlsFromConfig();
                ShowToast(hit.Value == "vertical" ? "激活态头像已切换为竖向停靠" : "激活态头像已切换为横向停靠");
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
                    c.Wrist.RayOffsetXM = def.RayOffsetXM;
                    c.Wrist.RayOffsetYM = def.RayOffsetYM;
                    c.Wrist.RayOffsetZM = def.RayOffsetZM;
                    c.Wrist.RayPitchDeg = def.RayPitchDeg;
                    c.Wrist.RayYawDeg = def.RayYawDeg;
                    c.Wrist.LaserEnabled = def.LaserEnabled;
                });
                SyncOverlayControlsFromConfig();
                ShowToast("已恢复手背默认位姿与尺寸（0.35m）");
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
        if (shuttingDown || !vr.Overlay.WantsWristUpdates || wristSurface is null) return;
        long nowMs = Environment.TickCount64;
        int fps = Math.Clamp(vr.Overlay.CurrentConfig.Wrist.RefreshFps, 4, 24);
        long minIntervalMs = Math.Max(40, 1000 / fps);
        if (!force && lastWristCaptureMs != 0 && nowMs - lastWristCaptureMs < minIntervalMs) return;

        lastWristCaptureMs = nowMs;
        IVrWristSurface surface = wristSurface;
        if (surface.CaptureRgba(force: false, out var rgba))
        {
            vr.Overlay.UpdateWristFrame(rgba, surface.Width, surface.Height);
        }
    }

    void SyncOverlayPreferences()
    {
        var pttBinding = config.Bindings.FirstOrDefault(b => b.Valid && b.Func == "ptt");
        vr.Overlay.SetPreferredPttHand(pttBinding?.Hand ?? "");
        vr.Overlay.SetDisableRightHand(config.DisableRightHand);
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
        long nowMs = Environment.TickCount64;
        float highlightMs = Math.Max(100f, overlayCfg.Hud.HintHighlightSec * 1000f);
        float remaining = hudHintHighlightUntilMs - nowMs;
        float highlightProgress = remaining > 0f ? Math.Clamp(remaining / highlightMs, 0f, 1f) : 0f;
        string activeCode = highlightProgress > 0f ? hudHintHighlightAction : "";

        // 头显 HUD 完全由底层数据层构建，不读取任何桌面 UI（ShellState）字段。
        var hudState = VrHudStateBuilder.Build(new VrHudInput(
            App: app,
            PttState: ptt.State,
            IsTransmitting: ptt.IsOn,
            EmergencyMuted: ptt.EmergencyMuted,
            IsTempBorrowed: borrow?.Borrowed == true,
            IsTempConnecting: borrow?.IsTempConnecting == true,
            ActiveTempChannelId: borrow?.ActiveTempChannel,
            ConfiguredTempChannelId: preferences?.Mapping.TemporaryChannel,
            VoiceActivity: voiceActivity,
            Bindings: config.Bindings,
            MappingEnabled: config.MappingEnabled,
            PttMode: config.PttMode,
            FallbackCallsign: config.Callsign,
            OverlayConfig: overlayCfg,
            HighlightActionCode: activeCode,
            HighlightProgress: highlightProgress,
            DisableRightHand: config.DisableRightHand,
            OpenMic: state.OpenMic,
            AvatarSlots: avatarSlots,
            Subtitles: subtitleManager,
            ServerFeatures: app.Features), nowMs);

        if (hudState.VisualEquals(lastPushedHudState)) return;
        lastPushedHudState = hudState;
        vr.Overlay.UpdateHudState(hudState);
    }

    void PrefetchPresenceAvatars()
    {
        var hashes = new List<string>(app.Presence.Count + 1);
        if (!string.IsNullOrEmpty(app.Session?.User?.AvatarHash))
            hashes.Add(app.Session!.User!.AvatarHash);
        for (int i = 0; i < app.Presence.Count; i++)
        {
            if (!string.IsNullOrEmpty(app.Presence[i].AvatarHash))
                hashes.Add(app.Presence[i].AvatarHash);
        }
        if (hashes.Count > 0)
            avatarCache.Prefetch(hashes, (h, ct) => client.DownloadAvatarAsync(h, ct));
    }

    async Task UploadCustomAvatarAsync()
    {
        if (!app.Connected || app.Session?.User == null)
        {
            ShowToast("请先登录服务器再上传头像");
            return;
        }
        if (!app.Features.AvatarEnabled)
        {
            ShowToast("服务端已关闭头像功能");
            return;
        }
        using var dlg = new OpenFileDialog
        {
            Title = "选择自定义战术头像（将自动缩放为 128×128 PNG）",
            Filter = "图片文件 (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp",
            CheckFileExists = true,
            Multiselect = false,
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        try
        {
            byte[] png128 = await Task.Run(() => AvatarCacheService.ResizeFileTo128Png(dlg.FileName));
            string hash = await client.UploadAvatarAsync(png128);
            if (!string.IsNullOrEmpty(hash))
            {
                avatarCache.Put(hash, png128);
                if (app.Session?.User is { } u)
                    app.Session = app.Session with { User = u with { AvatarHash = hash } };
            }
            await control.RefreshNowAsync();
            lastPushedHudState = null;
            PushHudState(force: true);
            ShowToast("头像已缩放至 128×128 并上传生效");
        }
        catch (Exception ex)
        {
            ShowToast("上传头像失败：" + ex.Message);
        }
    }
}
