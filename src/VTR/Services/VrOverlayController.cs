using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Valve.VR;
using VTR.Config;
using VTR.UI;

namespace VTR.Services;

/// <summary>另一只手短距射线与手背面板的实时交点状态（vtr-vr 线程写，UI 线程读）。</summary>
public readonly record struct VrWristRayState(
    bool Active,
    float U,
    float VTopOrigin,
    float DistanceM,
    bool TriggerDown,
    bool GripDown,
    string RayHand,
    float ScrollY = 0f)
{
    public static readonly VrWristRayState Inactive = new(false, 0f, 0f, float.NaN, false, false, "", 0f);
}

/// <summary>供桌面端「位姿调试」面板实时显示的只读遥测快照。</summary>
public sealed record VrOverlayDebugSnapshot(
    bool OverlayReady,
    bool HmdValid,
    float HmdX, float HmdY, float HmdZ,
    float HmdPitch, float HmdYaw, float HmdRoll,
    bool LeftValid,
    float LeftX, float LeftY, float LeftZ,
    float LeftPitch, float LeftYaw, float LeftRoll,
    float LeftDistM,
    bool RightValid,
    float RightX, float RightY, float RightZ,
    float RightPitch, float RightYaw, float RightRoll,
    float RightDistM,
    bool InCommsMode,
    string WristBoundSide,
    string WristMountSide,
    bool WristVisible,
    float WristAlpha,
    float WristPanelAngleDeg,
    float WristGazeAngleDeg,
    float WristDistanceM,
    bool HasRecommendedEuler,
    float RecPitchDeg, float RecYawDeg, float RecRollDeg,
    bool HasRecommendedRay,
    float RecRayPitchDeg, float RecRayYawDeg,
    bool RayHit,
    float RayDistM,
    float RayU,
    float RayV)
{
    public static readonly VrOverlayDebugSnapshot Empty = new(
        false, false, 0, 0, 0, 0, 0, 0,
        false, 0, 0, 0, 0, 0, 0, float.NaN,
        false, 0, 0, 0, 0, 0, 0, float.NaN,
        false, "—", "back", false, 0f, float.NaN, float.NaN, float.NaN,
        false, 0f, 0f, 0f,
        false, 0f, 0f,
        false, float.NaN, 0f, 0f);
}

/// <summary>
/// SteamVR 内覆层总控（运行于 VrInputService 的同一 vtr-vr 线程，零额外 OpenVR 线程）。
/// 维护双独立覆层句柄：
///   - handle_comms：头显战术 HUD（弧面 + 世界坐标缓动防抖 + 15 FPS D3D11 GPU 乒乓上传）
///   - handle_wrist：手背桌面 UI 投射（绑定手柄 + 翻手点积 & 头显朝向平滑淡入淡出）
/// 以及双面板严格互斥状态机（≤20cm 沟通态强制隐藏手背、淡入 HUD；>24cm 退出沟通态后允许翻手显隐）。
/// </summary>
public sealed class VrOverlayController : IDisposable
{
    private const string CommsOverlayKey = "vtr.rz99.comms.hud";
    private const string CommsOverlayName = "VTR Tactical Comms HUD";
    private const string SubtitleOverlayKey = "vtr.rz99.comms.subtitles";
    private const string SubtitleOverlayName = "VTR Tactical COD Subtitles";
    private const string WristOverlayKey = "vtr.rz99.wrist.ui";
    private const string WristOverlayName = "VTR Wrist Desktop UI";
    private const string LaserBeamOverlayKey = "vtr.rz99.laser.beam";
    private const string LaserBeamOverlayName = "VTR Wrist Laser Beam";
    private const string LaserDotOverlayKey = "vtr.rz99.laser.dot";
    private const string LaserDotOverlayName = "VTR Wrist Laser Dot";

    private const float LaserBeamWidthM = 0.0055f;
    private const int LaserBeamTexW = 16;
    private const int LaserBeamTexH = 256; // 高宽比 16:1，使 TexelAspect 稳定在 0.15..2.0 安全区间
    private const float LaserDotWidthM = 0.015f;
    private const int LaserDotTexSize = 64;
    private const float RayHitMaxDistanceM = 1.20f;
    private const float RayIdleBeamLengthM = 0.45f;

    private readonly VrOverlayConfigWatcher _configWatcher;
    private readonly VrHudRenderer _hudRenderer = new();
    private readonly VrD3D11Device _d3dDevice = new();
    private readonly VrD3D11OverlaySurface _hudD3D;
    private readonly VrD3D11OverlaySurface _subtitleD3D;
    private readonly VrD3D11OverlaySurface _wristD3D;
    private readonly HudPoseSmoother _hudSmoother = new();
    private readonly VrHapticFeedback _haptics = new();

    private CVROverlay? _overlay;
    private ulong _commsHandle;
    private ulong _subtitleHandle;
    private ulong _wristHandle;
    private ulong _laserBeamHandle;
    private ulong _laserDotHandle;
    private bool _laserBeamVisible;
    private bool _laserDotVisible;
    private long _lastLaserTickMs;

    // 共享 D3D11 提交开关
    private bool _useD3DTexture;
    private long _lastUploadErrorLogMs;

    // handle_comms 双模式状态（0=常驻头像态, 1=激活完整电台态）
    private bool _hudVisible;
    private bool _hudTextureUploaded;
    private float _hudAlpha;
    private float _lastSentHudAlpha = -1f;
    private float _hudModeBlend;
    private float _lastRenderedModeBlend = -1f;
    private float _lastSentHudWidthM = -1f;
    private bool _inCommsMode;
    private string _activeTriggerHand = "left";
    private long _lastHudRenderTickMs;
    private long _lastRenderedStateVersion = -1;

    // handle_subtitles 中下方 COD 滚动字幕状态
    private bool _subtitleVisible;
    private bool _subtitleTextureUploaded;
    private float _subtitleAlpha;
    private float _lastSentSubtitleAlpha = -1f;
    private long _lastSubtitleRenderTickMs;
    private long _lastSubtitleStateVersion = -1;
    private AvatarCacheService? _avatarCache;

    // handle_wrist 状态
    private bool _wristVisible;
    private bool _wristTextureUploaded;
    private float _wristAlpha;
    private float _lastSentWristAlpha = -1f;
    private uint _boundWristDevice = OpenVR.k_unTrackedDeviceIndexInvalid;
    private HmdMatrix34_t _wristLocalTransform;
    private long _lastWristUploadTickMs;
    private long _lastUploadedWristVersion = -1;

    // 手背帧跨线程双缓冲（UI 线程写 staging，vtr-vr 线程拷到 pinned upload 后提交 GPU）
    private readonly object _wristFrameGate = new();
    private byte[] _wristStaging = [];
    private byte[] _wristUpload = [];
    private GCHandle _wristUploadPinned;
    private int _wristStagingW, _wristStagingH;
    private int _wristUploadW, _wristUploadH;
    private long _wristFrameVersion;

    private long _appliedConfigVersion;
    private readonly Stopwatch _frameClock = Stopwatch.StartNew();
    private double _lastTickSec;

    // 跨线程共享 HUD 状态（UI 线程写，vtr-vr 线程读）
    private VrHudState _latestHudState = VrHudState.Empty;
    private long _hudStateVersion = 1;
    private volatile string _preferredPttHand = "";
    private volatile bool _disableRightHand;
    private volatile bool _overlayReady;
    private volatile bool _hudCurrentlyActive;
    private volatile bool _wristCurrentlyActive;
    private static readonly object InactiveRayBox = VrWristRayState.Inactive;
    private VrOverlayDebugSnapshot _debugSnapshot = VrOverlayDebugSnapshot.Empty;
    private object _wristRayBox = InactiveRayBox;
    private long _lastDebugSnapshotTickMs;
    /// <summary>仅当桌面调试/校准弹窗打开或自动校准倒计时进行中时置为 true，避免日常游玩 100Hz 计算欧拉角与分配快照。</summary>
    public volatile bool DebugCaptureEnabled;
    private float _lastWristPanelAngleDeg = float.NaN;
    private float _lastWristGazeAngleDeg = float.NaN;
    private float _lastWristDistanceM = float.NaN;
    private string _lastWristBoundSide = "—";
    private bool _lastHasRecEuler;
    private float _lastRecPitch, _lastRecYaw, _lastRecRoll;
    private bool _lastHasRecRay;
    private float _lastRecRayPitch, _lastRecRayYaw;

    public VrOverlayConfig CurrentConfig => _configWatcher.Current;
    public VrOverlayDebugSnapshot DebugSnapshot => Volatile.Read(ref _debugSnapshot);
    public VrWristRayState WristRay => (VrWristRayState)Volatile.Read(ref _wristRayBox);

    /// <summary>读取 UI 无关的归一化相对坐标交互事件（[0..1]×[0..1]），供任意桌面 UI 消费。</summary>
    public VrWristPointerEvent ReadWristPointerEvent()
    {
        var r = WristRay;
        return r.Active
            ? new VrWristPointerEvent(true, r.U, r.VTopOrigin, r.TriggerDown, r.GripDown, r.RayHand, r.ScrollY)
            : VrWristPointerEvent.Inactive;
    }
    public string ConfigPath => _configWatcher.FilePath;
    public bool IsOverlayReady => _overlayReady;
    public bool IsCommsActive => _inCommsMode;
    public bool IsWristVisible => _wristVisible && _wristAlpha > 0.05f;

    /// <summary>当 HUD 处于可见、淡入中、常驻校准或启用常驻模式时为 true，供 UI 线程按需刷新头像/字幕/波形。</summary>
    public bool WantsHudUpdates
    {
        get
        {
            if (!_overlayReady) return false;
            var cfg = _configWatcher.Current;
            return cfg.Enabled && cfg.Hud.Enabled
                && (_hudCurrentlyActive || _subtitleVisible || cfg.Hud.AlwaysShow || cfg.Hud.AmbientModeEnabled);
        }
    }

    /// <summary>当手背面板可见、正在翻手淡入、常驻校准或尚未首帧预热时为 true。</summary>
    public bool WantsWristUpdates
    {
        get
        {
            if (!_overlayReady || _inCommsMode) return false;
            var cfg = _configWatcher.Current;
            return cfg.Enabled && cfg.Wrist.Enabled
                && (_wristCurrentlyActive || !_wristTextureUploaded || cfg.Wrist.AlwaysShow);
        }
    }

    public VrOverlayConfig CloneConfig() => _configWatcher.CloneCurrent();
    public void ApplyConfigInMemory(VrOverlayConfig updated) => _configWatcher.ApplyInMemory(updated);
    public bool ApplyAndSaveConfig(VrOverlayConfig updated, out string? error) => _configWatcher.ApplyAndSave(updated, out error);

    public VrOverlayController(VrOverlayConfigWatcher? configWatcher = null)
    {
        _configWatcher = configWatcher ?? new VrOverlayConfigWatcher();
        _hudD3D = new VrD3D11OverlaySurface(_d3dDevice);
        _subtitleD3D = new VrD3D11OverlaySurface(_d3dDevice);
        _wristD3D = new VrD3D11OverlaySurface(_d3dDevice);
    }

    public void SetAvatarCache(AvatarCacheService? cache) => Volatile.Write(ref _avatarCache, cache);

    public void UpdateHudState(VrHudState state)
    {
        Volatile.Write(ref _latestHudState, state);
        Interlocked.Increment(ref _hudStateVersion);
    }

    /// <summary>由 UI 线程提交最新离屏渲染的桌面 UI RGBA 缓冲。</summary>
    public void UpdateWristFrame(byte[] rgba, int width, int height)
    {
        int expected = width * height * 4;
        if (expected <= 0 || rgba.Length < expected) return;

        lock (_wristFrameGate)
        {
            if (_wristStaging.Length != expected)
                _wristStaging = new byte[expected];
            Buffer.BlockCopy(rgba, 0, _wristStaging, 0, expected);
            _wristStagingW = width;
            _wristStagingH = height;
            _wristFrameVersion++;
        }
    }

    public void SetPreferredPttHand(string hand)
    {
        _preferredPttHand = hand is "left" or "right" ? hand : "";
    }

    public void SetDisableRightHand(bool disabled)
    {
        _disableRightHand = disabled;
    }

    public void EnqueueHaptic(VrHapticEvent kind, VrHandTarget target = VrHandTarget.Dominant) =>
        _haptics.Enqueue(kind, target);

    public void ApplyAndSaveConfig(VrOverlayConfig config) =>
        _configWatcher.ApplyAndSave(config);

    /// <summary>在 vtr-vr 线程 OpenVR 初始化成功后调用。</summary>
    public void OnSessionReady()
    {
        DestroyOverlaysInternal();
        ResetRuntimeState();
        _lastTickSec = _frameClock.Elapsed.TotalSeconds;

        try
        {
            var overlay = OpenVR.Overlay;
            if (overlay is null)
            {
                var err = EVRInitError.None;
                var ptr = OpenVR.GetGenericInterface("FnTable:" + OpenVR.IVROverlay_Version, ref err);
                if (ptr != IntPtr.Zero && err == EVRInitError.None)
                    overlay = new CVROverlay(ptr);
            }
            if (overlay is null)
            {
                Log.Warn("SteamVR 未提供 IVROverlay 接口（HUD 与手背覆层不可用，姿态与按键仍正常）");
                _overlayReady = false;
                return;
            }

            _overlay = overlay;
            // 排序层：手背面板（近距 ~0.3m）与激光层级高于头显 HUD（远距 ~0.75m），二者共存时手背与激光始终清晰位于前景
            if (!CreateOverlayHandle(overlay, CommsOverlayKey, CommsOverlayName, sortOrder: 110, out _commsHandle))
            {
                _overlayReady = false;
                return;
            }

            // 中下方 COD 滚动字幕独立覆层（与主 HUD 共用同一缓动防抖基准与弧面曲率）
            CreateOverlayHandle(overlay, SubtitleOverlayKey, SubtitleOverlayName, sortOrder: 111, out _subtitleHandle);

            // 手背覆层独立句柄；若失败不阻断头显 HUD 工作
            CreateOverlayHandle(overlay, WristOverlayKey, WristOverlayName, sortOrder: 120, out _wristHandle);
            // 100Hz 3D 辅助激光束与独立落点光斑（静态纹理仅初始化上传一次，零每帧重绘开销）
            InitLaserOverlays(overlay);

            var cfg = _configWatcher.Current;
            ApplyCommsConfig(overlay, cfg.Hud);
            ApplyWristConfig(overlay, cfg.Wrist);
            _appliedConfigVersion = _configWatcher.Version;

            _useD3DTexture = _d3dDevice.EnsureReady();
            _overlayReady = true;
            Log.Info($"OpenVR 覆层已就绪（{OpenVR.IVROverlay_Version}，双句柄 comms={_commsHandle != 0}/wrist={_wristHandle != 0}，提交管线：{(_useD3DTexture ? "D3D11 GPU 乒乓纹理" : "SetOverlayRaw 回退 · " + _d3dDevice.LastError)}，配置：{_configWatcher.FilePath}）");
        }
        catch (Exception ex)
        {
            Log.Warn("OpenVR 覆层初始化异常: " + ex.Message);
            _overlayReady = false;
        }
    }

    private void ResetRuntimeState()
    {
        _hudSmoother.Reset();
        _hudAlpha = 0f;
        _lastSentHudAlpha = -1f;
        _hudModeBlend = 0f;
        _lastRenderedModeBlend = -1f;
        _lastSentHudWidthM = -1f;
        _hudVisible = false;
        _hudTextureUploaded = false;
        _inCommsMode = false;
        _hudCurrentlyActive = false;
        _lastHudRenderTickMs = 0;
        _lastRenderedStateVersion = -1;

        _subtitleAlpha = 0f;
        _lastSentSubtitleAlpha = -1f;
        _subtitleVisible = false;
        _subtitleTextureUploaded = false;
        _lastSubtitleRenderTickMs = 0;
        _lastSubtitleStateVersion = -1;

        _wristAlpha = 0f;
        _lastSentWristAlpha = -1f;
        _wristVisible = false;
        _wristTextureUploaded = false;
        _wristCurrentlyActive = false;
        _boundWristDevice = OpenVR.k_unTrackedDeviceIndexInvalid;
        _lastWristUploadTickMs = 0;
        _lastUploadedWristVersion = -1;
        _laserBeamVisible = false;
        _laserDotVisible = false;
        Volatile.Write(ref _wristRayBox, InactiveRayBox);
    }

    private unsafe void InitLaserOverlays(CVROverlay overlay)
    {
        if (CreateOverlayHandle(overlay, LaserBeamOverlayKey, LaserBeamOverlayName, sortOrder: 124, out _laserBeamHandle))
        {
            var beamBytes = BuildLaserBeamRgba();
            fixed (byte* p = beamBytes)
                overlay.SetOverlayRaw(_laserBeamHandle, (IntPtr)p, LaserBeamTexW, LaserBeamTexH, 4);
            overlay.SetOverlayWidthInMeters(_laserBeamHandle, LaserBeamWidthM);
        }

        if (CreateOverlayHandle(overlay, LaserDotOverlayKey, LaserDotOverlayName, sortOrder: 125, out _laserDotHandle))
        {
            var dotBytes = BuildLaserDotRgba();
            fixed (byte* p = dotBytes)
                overlay.SetOverlayRaw(_laserDotHandle, (IntPtr)p, LaserDotTexSize, LaserDotTexSize, 4);
            overlay.SetOverlayWidthInMeters(_laserDotHandle, LaserDotWidthM);
        }
    }

    /// <summary>生成 16×256 纯白+柔和边缘发光的 3D 激光束纹理（颜色通过 SetOverlayColor 动态着色）。</summary>
    private static byte[] BuildLaserBeamRgba()
    {
        var buf = new byte[LaserBeamTexW * LaserBeamTexH * 4];
        float halfW = (LaserBeamTexW - 1) * 0.5f;
        for (int y = 0; y < LaserBeamTexH; y++)
        {
            // v=0 为激光末端（靠近目标），v=1 为手柄起端（略微柔和淡入避免硬切口）
            float v = y / (float)(LaserBeamTexH - 1);
            float endFade = v > 0.85f ? Math.Clamp((1f - v) / 0.15f, 0.12f, 1f) : 1f;
            for (int x = 0; x < LaserBeamTexW; x++)
            {
                float nx = MathF.Abs((x - halfW) / halfW); // 0=中心, 1=边缘
                float core = nx < 0.28f ? 1f : MathF.Pow(Math.Clamp(1f - (nx - 0.28f) / 0.72f, 0f, 1f), 2.2f);
                byte a = (byte)Math.Clamp(MathF.Round(core * endFade * 255f), 0f, 255f);
                int idx = (y * LaserBeamTexW + x) * 4;
                buf[idx + 0] = 255;
                buf[idx + 1] = 255;
                buf[idx + 2] = 255;
                buf[idx + 3] = a;
            }
        }
        return buf;
    }

    /// <summary>生成 64×64 纯白环形准星+实心中心光斑纹理（100Hz 独立覆层，无顿挫）。</summary>
    private static byte[] BuildLaserDotRgba()
    {
        var buf = new byte[LaserDotTexSize * LaserDotTexSize * 4];
        float half = (LaserDotTexSize - 1) * 0.5f;
        for (int y = 0; y < LaserDotTexSize; y++)
        {
            for (int x = 0; x < LaserDotTexSize; x++)
            {
                float dx = (x - half) / half;
                float dy = (y - half) / half;
                float r = MathF.Sqrt(dx * dx + dy * dy);
                float alpha;
                if (r <= 0.30f)
                    alpha = 1f; // 明亮实心中心点
                else if (r <= 0.58f)
                    alpha = 0.22f * Math.Clamp(1f - (r - 0.30f) / 0.28f, 0f, 1f);
                else if (r <= 0.84f)
                {
                    float ring = 1f - MathF.Abs(r - 0.72f) / 0.12f;
                    alpha = Math.Clamp(ring, 0f, 1f) * 0.92f; // 清晰外圈
                }
                else
                    alpha = 0f;

                int idx = (y * LaserDotTexSize + x) * 4;
                buf[idx + 0] = 255;
                buf[idx + 1] = 255;
                buf[idx + 2] = 255;
                buf[idx + 3] = (byte)Math.Clamp(MathF.Round(alpha * 255f), 0f, 255f);
            }
        }
        return buf;
    }

    private static bool CreateOverlayHandle(CVROverlay overlay, string key, string name, uint sortOrder, out ulong handle)
    {
        handle = 0;
        var err = overlay.CreateOverlay(key, name, ref handle);
        if (err == EVROverlayError.KeyInUse)
        {
            ulong existing = 0;
            if (overlay.FindOverlay(key, ref existing) == EVROverlayError.None && existing != 0)
                overlay.DestroyOverlay(existing);
            err = overlay.CreateOverlay(key, name, ref handle);
        }
        if (err != EVROverlayError.None || handle == 0)
        {
            Log.Warn($"创建覆层 {key} 失败: {err}");
            handle = 0;
            return false;
        }

        overlay.SetOverlaySortOrder(handle, sortOrder);
        overlay.SetOverlayFlag(handle, VROverlayFlags.VisibleInDashboard, true);
        overlay.SetOverlayAlpha(handle, 0f);
        overlay.HideOverlay(handle);
        return true;
    }

    private void ApplyCommsConfig(CVROverlay overlay, VrOverlayConfig.HudOverlaySettings hudCfg)
    {
        if (_commsHandle != 0)
        {
            overlay.SetOverlayWidthInMeters(_commsHandle, hudCfg.WidthM);
            _lastSentHudWidthM = hudCfg.WidthM;
            overlay.SetOverlayTexelAspect(_commsHandle, 1.0f);
            overlay.SetOverlayCurvature(_commsHandle, hudCfg.Curvature);
            var bounds = hudCfg.FlipVertical
                ? new VRTextureBounds_t { uMin = 0f, vMin = 1f, uMax = 1f, vMax = 0f }
                : new VRTextureBounds_t { uMin = 0f, vMin = 0f, uMax = 1f, vMax = 1f };
            overlay.SetOverlayTextureBounds(_commsHandle, ref bounds);
        }
        if (_subtitleHandle != 0)
        {
            overlay.SetOverlayWidthInMeters(_subtitleHandle, hudCfg.SubtitleWidthM);
            overlay.SetOverlayTexelAspect(_subtitleHandle, 1.0f);
            overlay.SetOverlayCurvature(_subtitleHandle, hudCfg.Curvature);
            var bounds = hudCfg.FlipVertical
                ? new VRTextureBounds_t { uMin = 0f, vMin = 1f, uMax = 1f, vMax = 0f }
                : new VRTextureBounds_t { uMin = 0f, vMin = 0f, uMax = 1f, vMax = 1f };
            overlay.SetOverlayTextureBounds(_subtitleHandle, ref bounds);
        }
    }

    private void ApplyWristConfig(CVROverlay overlay, VrOverlayConfig.WristOverlaySettings wristCfg)
    {
        if (_wristHandle == 0) return;
        overlay.SetOverlayWidthInMeters(_wristHandle, wristCfg.WidthM);
        overlay.SetOverlayTexelAspect(_wristHandle, 1.0f);
        var bounds = wristCfg.FlipVertical
            ? new VRTextureBounds_t { uMin = 0f, vMin = 1f, uMax = 1f, vMax = 0f }
            : new VRTextureBounds_t { uMin = 0f, vMin = 0f, uMax = 1f, vMax = 1f };
        overlay.SetOverlayTextureBounds(_wristHandle, ref bounds);
        _wristLocalTransform = VrOverlayMath.ComputeWristLocalTransform(wristCfg);
        // 配置变化时强制下一帧重新绑定局部变换矩阵
        _boundWristDevice = OpenVR.k_unTrackedDeviceIndexInvalid;
    }

    /// <summary>在 vtr-vr 线程的 PollLoop 每帧调用（~100Hz），复用已采样 poses[] 与双手按键。</summary>
    public void Tick(
        CVRSystem sys,
        TrackedDevicePose_t[] poses,
        bool hmdOk,
        uint leftIndex,
        uint rightIndex,
        float leftDist,
        float rightDist,
        bool leftTrigger = false,
        bool rightTrigger = false,
        bool leftGrip = false,
        bool rightGrip = false,
        float leftStickY = 0f,
        float rightStickY = 0f)
    {
        double nowSec = _frameClock.Elapsed.TotalSeconds;
        float dt = (float)Math.Clamp(nowSec - _lastTickSec, 0.001, 0.10);
        _lastTickSec = nowSec;

        bool configReloaded = _configWatcher.PollReload();
        var cfg = _configWatcher.Current;
        string dominantHand = ResolveDominantHand(cfg.DominantHand);

        if (_overlayReady && _overlay is not null)
        {
            if (configReloaded || _appliedConfigVersion != _configWatcher.Version)
            {
                ApplyCommsConfig(_overlay, cfg.Hud);
                ApplyWristConfig(_overlay, cfg.Wrist);
                _appliedConfigVersion = _configWatcher.Version;
                _lastRenderedStateVersion = -1;
                _lastSubtitleStateVersion = -1;
                if (configReloaded) Log.Info("已热重载 VR 覆层配置: " + _configWatcher.FilePath);
            }

            // 1. 手背 UI 优先：先更新手背面板；手背激活期间暂时禁用头显 HUD，避免操作手背时误触 HUD
            UpdateWristOverlay(_overlay, poses, hmdOk, leftIndex, rightIndex, dominantHand, cfg, dt);
        }

        bool wristPriorityActive = _wristCurrentlyActive || _wristVisible;

        // 2. 20cm / 24cm 头显 HUD 靠近判定（手背激活时暂停触发，退出手背后立即恢复）
        EvaluateCommsProximity(cfg, dominantHand, hmdOk, leftDist, rightDist, suppressByWrist: wristPriorityActive);

        // 3. 消费手柄触觉脉冲队列
        _haptics.Flush(sys, leftIndex, rightIndex, _inCommsMode ? _activeTriggerHand : dominantHand, cfg.Haptics);

        if (!_overlayReady || _overlay is null) return;

        // 4. 更新头显 HUD（手背激活时自动淡出隐藏，保留 Debug 常驻校准开关）
        UpdateCommsHud(_overlay, poses, hmdOk, cfg, dt, suppressByWrist: wristPriorityActive);

        // 5. 另一只手短距射线交互检测 + 可配刷新率（默认 60Hz）3D 辅助激光与独立光斑
        long nowMs = Environment.TickCount64;
        long laserIntervalMs = Math.Max(10, 1000 / Math.Clamp(cfg.Wrist.LaserRefreshFps, 20, 90));
        VrWristRayState ray;
        if (!_wristVisible || _wristAlpha <= 0.15f)
        {
            HideLasers(_overlay);
            ray = VrWristRayState.Inactive;
            if (!ReferenceEquals(Volatile.Read(ref _wristRayBox), InactiveRayBox))
                Volatile.Write(ref _wristRayBox, InactiveRayBox);
        }
        else if (nowMs - _lastLaserTickMs >= laserIntervalMs)
        {
            _lastLaserTickMs = nowMs;
            ray = EvaluateWristRayAndLasers(_overlay, poses, hmdOk, leftIndex, rightIndex, leftTrigger, rightTrigger, leftGrip, rightGrip, leftStickY, rightStickY, cfg);
            Volatile.Write(ref _wristRayBox, ray.Active ? ray : InactiveRayBox);
        }
        else
        {
            ray = WristRay;
        }

        // 5. 仅在校准/调试界面开启或自动校准倒计时期间按 ~15Hz 采样遥测快照，平时零欧拉角计算与零堆分配
        if (DebugCaptureEnabled && (nowMs - _lastDebugSnapshotTickMs >= 66 || _lastDebugSnapshotTickMs == 0))
        {
            _lastDebugSnapshotTickMs = nowMs;
            PublishDebugSnapshot(poses, hmdOk, leftIndex, rightIndex, leftDist, rightDist, dominantHand, cfg, ray);
        }
    }

    private VrWristRayState EvaluateWristRayAndLasers(
        CVROverlay overlay,
        TrackedDevicePose_t[] poses,
        bool hmdOk,
        uint leftIndex,
        uint rightIndex,
        bool leftTrigger,
        bool rightTrigger,
        bool leftGrip,
        bool rightGrip,
        float leftStickY,
        float rightStickY,
        VrOverlayConfig cfg)
    {
        if (_wristHandle == 0 || !_wristVisible || _wristAlpha <= 0.15f || !IsValidDevice(_boundWristDevice))
        {
            HideLasers(overlay);
            return VrWristRayState.Inactive;
        }

        bool rayIsRight = _boundWristDevice == leftIndex;
        uint rayDevice = rayIsRight ? rightIndex : leftIndex;
        if (!IsValidDevice(rayDevice) || rayDevice == _boundWristDevice)
        {
            HideLasers(overlay);
            return VrWristRayState.Inactive;
        }

        var rayPose = poses[rayDevice];
        var wristPose = poses[_boundWristDevice];
        if (!rayPose.bDeviceIsConnected || !rayPose.bPoseIsValid || !wristPose.bDeviceIsConnected || !wristPose.bPoseIsValid)
        {
            HideLasers(overlay);
            return VrWristRayState.Inactive;
        }

        var (origin, dir) = VrOverlayMath.ComputeCalibratedRay(rayPose.mDeviceToAbsoluteTracking, cfg.Wrist);

        // 使用纹理真实宽高比的精确平面求交，自动适配任意桌面窗口/离屏帧尺寸，避免上下越界与纵向偏移
        int texW = _wristUploadW > 0 ? _wristUploadW : VrWristFrameBuffer.DefaultWidth;
        int texH = _wristUploadH > 0 ? _wristUploadH : VrWristFrameBuffer.DefaultHeight;
        bool inRange = VrOverlayMath.IntersectFlatOverlayQuad(
            wristPose.mDeviceToAbsoluteTracking,
            _wristLocalTransform,
            cfg.Wrist.WidthM,
            texW,
            texH,
            cfg.Wrist.FlipVertical,
            origin,
            dir,
            RayHitMaxDistanceM,
            out Vector3 hitPoint,
            out float hitDist,
            out float hitU,
            out float hitVTop);

        bool trig = rayIsRight ? rightTrigger : leftTrigger;
        bool grip = rayIsRight ? rightGrip : leftGrip;

        // 面板打开期间即显示 3D 辅助激光，方便自然对准；命中后截断到面板表面并亮起独立落点光斑。
        // 当手柄极近贴面板或轻微穿透（hitDist < 1.5cm）时隐藏光束、仅保留面板落点光斑，避免出现反向光束。
        if (cfg.Wrist.LaserEnabled && hmdOk)
        {
            Vector3 hmdPos = VrOverlayMath.GetPosition(poses[0].mDeviceToAbsoluteTracking);
            if (inRange)
            {
                if (hitDist >= 0.015f)
                    UpdateLaserBeam(overlay, origin, hitPoint, hitDist, hmdPos, true, trig, _wristAlpha);
                else
                    HideLaserBeam(overlay);
                UpdateLaserDot(overlay, wristPose.mDeviceToAbsoluteTracking, hitPoint, trig, _wristAlpha);
            }
            else
            {
                Vector3 beamEnd = origin + dir * RayIdleBeamLengthM;
                UpdateLaserBeam(overlay, origin, beamEnd, RayIdleBeamLengthM, hmdPos, false, trig, _wristAlpha);
                HideLaserDot(overlay);
            }
        }
        else
        {
            HideLasers(overlay);
        }

        if (!inRange || _wristAlpha <= 0.25f)
            return VrWristRayState.Inactive;

        return new VrWristRayState(
            Active: true,
            U: hitU,
            VTopOrigin: hitVTop,
            DistanceM: hitDist,
            TriggerDown: trig,
            GripDown: grip,
            RayHand: rayIsRight ? "right" : "left",
            ScrollY: rayIsRight ? rightStickY : leftStickY);
    }

    private void UpdateLaserBeam(
        CVROverlay overlay,
        Vector3 start,
        Vector3 end,
        float lengthM,
        Vector3 hmdPos,
        bool hitPanel,
        bool triggerDown,
        float wristAlpha)
    {
        if (_laserBeamHandle == 0) return;

        // 纹理为 16×256（高/宽 = 16），OpenVR 物理高 = Width * 16 / TexelAspect -> TexelAspect = Width * 16 / lengthM
        float texelAspect = Math.Clamp((LaserBeamWidthM * (LaserBeamTexH / (float)LaserBeamTexW)) / MathF.Max(0.02f, lengthM), 0.05f, 20f);
        overlay.SetOverlayTexelAspect(_laserBeamHandle, texelAspect);

        var mat = VrOverlayMath.ComputeLaserBeamTransform(start, end, hmdPos);
        overlay.SetOverlayTransformAbsolute(_laserBeamHandle, ETrackingUniverseOrigin.TrackingUniverseStanding, ref mat);

        if (hitPanel && triggerDown)
        {
            overlay.SetOverlayColor(_laserBeamHandle, 1.0f, 0.30f, 0.25f);
            overlay.SetOverlayAlpha(_laserBeamHandle, 0.95f * wristAlpha);
        }
        else if (hitPanel)
        {
            overlay.SetOverlayColor(_laserBeamHandle, 0.25f, 0.96f, 0.58f);
            overlay.SetOverlayAlpha(_laserBeamHandle, 0.88f * wristAlpha);
        }
        else
        {
            // 未命中面板时显示淡青色短距引导射线，帮助玩家自然找准手背面板方向
            overlay.SetOverlayColor(_laserBeamHandle, 0.48f, 0.86f, 1.0f);
            overlay.SetOverlayAlpha(_laserBeamHandle, 0.42f * wristAlpha);
        }

        if (!_laserBeamVisible)
        {
            overlay.ShowOverlay(_laserBeamHandle);
            _laserBeamVisible = true;
        }
    }

    private void UpdateLaserDot(
        CVROverlay overlay,
        in HmdMatrix34_t wristControllerPose,
        Vector3 hitWorldPoint,
        bool triggerDown,
        float wristAlpha)
    {
        if (_laserDotHandle == 0) return;

        var mat = VrOverlayMath.ComputeLaserDotTransform(wristControllerPose, _wristLocalTransform, hitWorldPoint);
        overlay.SetOverlayTransformAbsolute(_laserDotHandle, ETrackingUniverseOrigin.TrackingUniverseStanding, ref mat);
        overlay.SetOverlayWidthInMeters(_laserDotHandle, triggerDown ? LaserDotWidthM * 0.82f : LaserDotWidthM);

        if (triggerDown)
            overlay.SetOverlayColor(_laserDotHandle, 1.0f, 0.26f, 0.22f);
        else
            overlay.SetOverlayColor(_laserDotHandle, 0.24f, 0.96f, 0.56f);

        overlay.SetOverlayAlpha(_laserDotHandle, 0.98f * wristAlpha);
        if (!_laserDotVisible)
        {
            overlay.ShowOverlay(_laserDotHandle);
            _laserDotVisible = true;
        }
    }

    private void HideLaserDot(CVROverlay overlay)
    {
        if (_laserDotVisible && _laserDotHandle != 0)
        {
            overlay.HideOverlay(_laserDotHandle);
            _laserDotVisible = false;
        }
    }

    private void HideLaserBeam(CVROverlay overlay)
    {
        if (_laserBeamVisible && _laserBeamHandle != 0)
        {
            overlay.HideOverlay(_laserBeamHandle);
            _laserBeamVisible = false;
        }
    }

    private void HideLasers(CVROverlay overlay)
    {
        HideLaserBeam(overlay);
        HideLaserDot(overlay);
    }

    private void PublishDebugSnapshot(
        TrackedDevicePose_t[] poses,
        bool hmdOk,
        uint leftIndex,
        uint rightIndex,
        float leftDist,
        float rightDist,
        string dominantHand,
        VrOverlayConfig cfg,
        VrWristRayState ray)
    {
        float hx = 0, hy = 0, hz = 0, hp = 0, hyaw = 0, hr = 0;
        if (hmdOk)
        {
            var m = poses[0].mDeviceToAbsoluteTracking;
            var p = VrOverlayMath.GetPosition(m);
            (hp, hyaw, hr) = VrOverlayMath.ExtractEulerDeg(m);
            hx = p.X; hy = p.Y; hz = p.Z;
        }

        bool lOk = IsValidDevice(leftIndex) && poses[leftIndex].bDeviceIsConnected && poses[leftIndex].bPoseIsValid;
        float lx = 0, ly = 0, lz = 0, lp = 0, lyaw = 0, lr = 0;
        if (lOk)
        {
            var m = poses[leftIndex].mDeviceToAbsoluteTracking;
            var p = VrOverlayMath.GetPosition(m);
            (lp, lyaw, lr) = VrOverlayMath.ExtractEulerDeg(m);
            lx = p.X; ly = p.Y; lz = p.Z;
        }

        bool rOk = IsValidDevice(rightIndex) && poses[rightIndex].bDeviceIsConnected && poses[rightIndex].bPoseIsValid;
        float rx = 0, ry = 0, rz = 0, rp = 0, ryaw = 0, rr = 0;
        if (rOk)
        {
            var m = poses[rightIndex].mDeviceToAbsoluteTracking;
            var p = VrOverlayMath.GetPosition(m);
            (rp, ryaw, rr) = VrOverlayMath.ExtractEulerDeg(m);
            rx = p.X; ry = p.Y; rz = p.Z;
        }

        // 即使处于沟通态或隐藏态，也始终基于当前手背绑定手计算实时夹角与推荐校准角度，方便用户在桌面查看。
        uint wristDev = ResolveWristDevice(cfg.Wrist.Hand, dominantHand, leftIndex, rightIndex);
        _lastWristBoundSide = wristDev == leftIndex && lOk ? "左手"
            : wristDev == rightIndex && rOk ? "右手"
            : "—";

        if (hmdOk && IsValidDevice(wristDev) && poses[wristDev].bDeviceIsConnected && poses[wristDev].bPoseIsValid)
        {
            var (_, panelDeg, gazeDeg, wristDist) = VrOverlayMath.EvaluateWristVisibility(
                poses[0].mDeviceToAbsoluteTracking,
                poses[wristDev].mDeviceToAbsoluteTracking,
                _wristLocalTransform,
                cfg.Wrist);
            _lastWristPanelAngleDeg = panelDeg;
            _lastWristGazeAngleDeg = gazeDeg;
            _lastWristDistanceM = wristDist;

            var (recP, recY, recR) = VrOverlayMath.ComputeRecommendedWristEuler(
                poses[0].mDeviceToAbsoluteTracking,
                poses[wristDev].mDeviceToAbsoluteTracking,
                cfg.Wrist);
            _lastHasRecEuler = true;
            _lastRecPitch = recP;
            _lastRecYaw = recY;
            _lastRecRoll = recR;

            uint rayDev = wristDev == leftIndex ? rightIndex : leftIndex;
            if (IsValidDevice(rayDev) && rayDev != wristDev && poses[rayDev].bDeviceIsConnected && poses[rayDev].bPoseIsValid)
            {
                (_lastRecRayPitch, _lastRecRayYaw) = VrOverlayMath.ComputeRecommendedRayAngles(
                    poses[rayDev].mDeviceToAbsoluteTracking,
                    poses[wristDev].mDeviceToAbsoluteTracking,
                    _wristLocalTransform,
                    cfg.Wrist);
                _lastHasRecRay = true;
            }
            else
            {
                _lastHasRecRay = false;
            }
        }
        else
        {
            _lastWristPanelAngleDeg = float.NaN;
            _lastWristGazeAngleDeg = float.NaN;
            _lastWristDistanceM = float.NaN;
            _lastHasRecEuler = false;
            _lastHasRecRay = false;
        }

        Volatile.Write(ref _debugSnapshot, new VrOverlayDebugSnapshot(
            _overlayReady,
            hmdOk, hx, hy, hz, hp, hyaw, hr,
            lOk, lx, ly, lz, lp, lyaw, lr, leftDist,
            rOk, rx, ry, rz, rp, ryaw, rr, rightDist,
            _inCommsMode,
            _lastWristBoundSide,
            cfg.Wrist.MountSide,
            _wristVisible,
            _wristAlpha,
            _lastWristPanelAngleDeg,
            _lastWristGazeAngleDeg,
            _lastWristDistanceM,
            _lastHasRecEuler,
            _lastRecPitch, _lastRecYaw, _lastRecRoll,
            _lastHasRecRay,
            _lastRecRayPitch, _lastRecRayYaw,
            ray.Active,
            ray.DistanceM,
            ray.U,
            ray.VTopOrigin));
    }

    private string ResolveDominantHand(string configured)
    {
        if (_disableRightHand) return "left";
        if (configured is "left" or "right" or "any") return configured;
        return _preferredPttHand is "left" or "right" ? _preferredPttHand : "any";
    }

    private uint ResolveWristDevice(string wristHandCfg, string dominantHand, uint leftIndex, uint rightIndex)
    {
        if (_disableRightHand)
            return IsValidDevice(leftIndex) ? leftIndex : OpenVR.k_unTrackedDeviceIndexInvalid;
        string side = wristHandCfg is "left" or "right"
            ? wristHandCfg
            : dominantHand is "left" or "right" ? dominantHand : "left";
        uint preferred = side == "right" ? rightIndex : leftIndex;
        if (IsValidDevice(preferred)) return preferred;
        uint fallback = side == "right" ? leftIndex : rightIndex;
        return IsValidDevice(fallback) ? fallback : OpenVR.k_unTrackedDeviceIndexInvalid;
    }

    private static bool IsValidDevice(uint idx) =>
        idx > 0 && idx < OpenVR.k_unMaxTrackedDeviceCount && idx != OpenVR.k_unTrackedDeviceIndexInvalid;

    private void EvaluateCommsProximity(VrOverlayConfig cfg, string dominantHand, bool hmdOk, float leftDist, float rightDist, bool suppressByWrist)
    {
        if (suppressByWrist)
        {
            _inCommsMode = false;
            return;
        }

        // 左右手均可触发头显 HUD；开启「禁用右手手柄」后仅左手可唤起与保持头显 HUD（防双手持枪误触）。
        float dist;
        string candidateHand;
        bool lOk = float.IsFinite(leftDist);
        bool rOk = !_disableRightHand && float.IsFinite(rightDist);
        if (lOk && (!rOk || leftDist <= rightDist))
        {
            dist = leftDist;
            candidateHand = "left";
        }
        else if (rOk)
        {
            dist = rightDist;
            candidateHand = "right";
        }
        else
        {
            dist = float.NaN;
            candidateHand = _activeTriggerHand;
        }

        bool valid = hmdOk && float.IsFinite(dist);
        bool wasInComms = _inCommsMode;

        if (!wasInComms)
        {
            if (valid && dist <= cfg.CommsEnterM)
            {
                _inCommsMode = true;
                _activeTriggerHand = candidateHand;
                _haptics.Enqueue(VrHapticEvent.WakeHud,
                    candidateHand == "left" ? VrHandTarget.Left : VrHandTarget.Right);
            }
        }
        else
        {
            if (!valid || dist > cfg.CommsExitM)
            {
                _inCommsMode = false;
            }
            else
            {
                _activeTriggerHand = candidateHand;
            }
        }
    }

    private void UpdateCommsHud(CVROverlay overlay, TrackedDevicePose_t[] poses, bool hmdOk, VrOverlayConfig cfg, float dt, bool suppressByWrist)
    {
        if (_commsHandle == 0) return;

        var state = Volatile.Read(ref _latestHudState);
        bool hudMasterOn = cfg.Enabled && cfg.Hud.Enabled && hmdOk && !suppressByWrist;
        bool activeTarget = hudMasterOn && (_inCommsMode || cfg.Hud.AlwaysShow);
        bool ambientAllowed = hudMasterOn && cfg.Hud.AmbientModeEnabled;

        // 双模式平滑过渡系数：0 = 常驻头像态，1 = 激活完整电台态（~180ms 过渡）
        float blendTarget = activeTarget ? 1f : 0f;
        const float modeBlendSpeed = 5.5f;
        if (_hudModeBlend < blendTarget)
            _hudModeBlend = MathF.Min(blendTarget, _hudModeBlend + modeBlendSpeed * dt);
        else if (_hudModeBlend > blendTarget)
            _hudModeBlend = MathF.Max(blendTarget, _hudModeBlend - modeBlendSpeed * dt);

        bool hasAmbientAvatars = ambientAllowed && state.AvatarsFeatureEnabled && state.AvatarList.Count > 0;
        bool wantPrimaryVisible = activeTarget || hasAmbientAvatars || (ambientAllowed && _hudModeBlend > 0.02f);
        float targetAlpha = wantPrimaryVisible ? cfg.Hud.Alpha : 0f;

        float speed = targetAlpha > _hudAlpha ? cfg.Hud.FadeInSpeed : cfg.Hud.FadeOutSpeed;
        if (_hudAlpha < targetAlpha)
            _hudAlpha = MathF.Min(targetAlpha, _hudAlpha + speed * dt);
        else if (_hudAlpha > targetAlpha)
            _hudAlpha = MathF.Max(targetAlpha, _hudAlpha - speed * dt);

        bool shouldShowPrimary = _hudAlpha > 0.005f;
        _hudCurrentlyActive = wantPrimaryVisible || shouldShowPrimary;

        // 中下方 COD 滚动字幕可见性：常驻或激活态均生效；关闭常驻模式时仅激活态生效
        bool wantSubtitles = hudMasterOn
            && (cfg.Hud.AmbientModeEnabled || activeTarget)
            && cfg.Hud.SubtitlesEnabled
            && state.SubtitlesFeatureEnabled
            && state.SubtitleList.Count > 0;
        float subTargetAlpha = wantSubtitles ? cfg.Hud.Alpha : 0f;
        float subSpeed = subTargetAlpha > _subtitleAlpha ? cfg.Hud.FadeInSpeed : cfg.Hud.FadeOutSpeed;
        if (_subtitleAlpha < subTargetAlpha)
            _subtitleAlpha = MathF.Min(subTargetAlpha, _subtitleAlpha + subSpeed * dt);
        else if (_subtitleAlpha > subTargetAlpha)
            _subtitleAlpha = MathF.Max(subTargetAlpha, _subtitleAlpha - subSpeed * dt);
        bool shouldShowSubtitles = _subtitleHandle != 0 && _subtitleAlpha > 0.005f;

        if (!shouldShowPrimary && !shouldShowSubtitles)
        {
            HideCommsAndSubtitles(overlay);
            _hudSmoother.Reset();
            return;
        }

        bool anyJustAppeared = (shouldShowPrimary && !_hudVisible) || (shouldShowSubtitles && !_subtitleVisible);
        var (commsMat, subMat) = _hudSmoother.UpdateVisor(poses[0].mDeviceToAbsoluteTracking, cfg.Hud, dt, snapNow: anyJustAppeared && !_hudVisible && !_subtitleVisible);

        long nowMs = Environment.TickCount64;
        long refreshIntervalMs = Math.Max(33, 1000 / Math.Max(1, cfg.Hud.RefreshFps));
        long stateVersion = Interlocked.Read(ref _hudStateVersion);

        // 1) 更新左上角主 HUD（常驻头像 / 激活完整电台 + 右侧停靠头像）
        if (!shouldShowPrimary)
        {
            if (_hudVisible)
            {
                overlay.SetOverlayAlpha(_commsHandle, 0f);
                overlay.HideOverlay(_commsHandle);
                _hudVisible = false;
                _lastSentHudAlpha = 0f;
            }
        }
        else
        {
            bool justAppeared = !_hudVisible;
            bool blendChanged = MathF.Abs(_hudModeBlend - _lastRenderedModeBlend) > 0.015f;
            bool dirty = !_hudTextureUploaded || stateVersion != _lastRenderedStateVersion || blendChanged;
            bool dueForRefresh = dirty && (justAppeared || _lastHudRenderTickMs == 0 || nowMs - _lastHudRenderTickMs >= refreshIntervalMs);

            if (dueForRefresh)
            {
                _hudRenderer.Render(state, cfg.Hud, _hudModeBlend, Volatile.Read(ref _avatarCache));
                if (_hudRenderer.BufferPtr != IntPtr.Zero)
                {
                    // 当激活态横向停靠头像扩展纹理宽度时，按像素密度等比调整物理宽度并微幅左移以避开中心准星
                    float dynamicWidthM = cfg.Hud.WidthM * (_hudRenderer.Width / (float)Math.Max(1, cfg.Hud.TextureWidth));
                    if (MathF.Abs(dynamicWidthM - _lastSentHudWidthM) > 0.001f)
                    {
                        overlay.SetOverlayWidthInMeters(_commsHandle, dynamicWidthM);
                        _lastSentHudWidthM = dynamicWidthM;
                    }

                    var texErr = SubmitTexture(overlay, _commsHandle, _hudD3D, _hudRenderer.BufferPtr, _hudRenderer.Width, _hudRenderer.Height);
                    _lastHudRenderTickMs = nowMs;
                    if (texErr == EVROverlayError.None)
                    {
                        _hudTextureUploaded = true;
                        _lastRenderedStateVersion = stateVersion;
                        _lastRenderedModeBlend = _hudModeBlend;
                    }
                    else
                    {
                        LogUploadErrorRateLimited("HUD", texErr, nowMs);
                    }
                }
            }

            // 锚定补偿：高度向下延伸锁定顶边；宽度扩展时小幅左移避免右侧停靠头像侵入中心准星区
            var placedComms = commsMat;
            if (_hudRenderer.Width > 0 && _hudRenderer.Height > cfg.Hud.TextureHeight)
            {
                float currentWidthM = _lastSentHudWidthM > 0f ? _lastSentHudWidthM : cfg.Hud.WidthM;
                float extraHeightM = currentWidthM * ((_hudRenderer.Height - cfg.Hud.TextureHeight) / (float)_hudRenderer.Width);
                placedComms = VrOverlayMath.OffsetAlongLocalY(placedComms, -extraHeightM * 0.5f);
            }
            if (_lastSentHudWidthM > cfg.Hud.WidthM + 0.002f)
            {
                float extraWidthM = _lastSentHudWidthM - cfg.Hud.WidthM;
                placedComms = VrOverlayMath.OffsetAlongLocalX(placedComms, -extraWidthM * 0.25f);
            }

            overlay.SetOverlayTransformAbsolute(_commsHandle, ETrackingUniverseOrigin.TrackingUniverseStanding, ref placedComms);

            if (justAppeared || MathF.Abs(_hudAlpha - _lastSentHudAlpha) > 0.002f)
            {
                overlay.SetOverlayAlpha(_commsHandle, _hudAlpha);
                _lastSentHudAlpha = _hudAlpha;
            }
            if (justAppeared)
            {
                overlay.ShowOverlay(_commsHandle);
                _hudVisible = true;
            }
        }

        // 2) 更新中下方 COD 滚动字幕覆层（共用同一缓动防抖基准与弧面曲率）
        if (_subtitleHandle != 0)
        {
            if (!shouldShowSubtitles)
            {
                if (_subtitleVisible)
                {
                    overlay.SetOverlayAlpha(_subtitleHandle, 0f);
                    overlay.HideOverlay(_subtitleHandle);
                    _subtitleVisible = false;
                    _lastSentSubtitleAlpha = 0f;
                }
            }
            else
            {
                bool subJustAppeared = !_subtitleVisible;
                bool subDirty = !_subtitleTextureUploaded || stateVersion != _lastSubtitleStateVersion;
                bool subDue = subDirty && (subJustAppeared || _lastSubtitleRenderTickMs == 0 || nowMs - _lastSubtitleRenderTickMs >= refreshIntervalMs);

                if (subDue)
                {
                    _hudRenderer.RenderSubtitles(state, cfg.Hud);
                    if (_hudRenderer.SubtitleBufferPtr != IntPtr.Zero)
                    {
                        var texErr = SubmitTexture(overlay, _subtitleHandle, _subtitleD3D, _hudRenderer.SubtitleBufferPtr,
                            _hudRenderer.SubtitleWidth, _hudRenderer.SubtitleHeight);
                        _lastSubtitleRenderTickMs = nowMs;
                        if (texErr == EVROverlayError.None)
                        {
                            _subtitleTextureUploaded = true;
                            _lastSubtitleStateVersion = stateVersion;
                        }
                        else
                        {
                            LogUploadErrorRateLimited("字幕", texErr, nowMs);
                        }
                    }
                }

                overlay.SetOverlayTransformAbsolute(_subtitleHandle, ETrackingUniverseOrigin.TrackingUniverseStanding, ref subMat);

                if (subJustAppeared || MathF.Abs(_subtitleAlpha - _lastSentSubtitleAlpha) > 0.002f)
                {
                    overlay.SetOverlayAlpha(_subtitleHandle, _subtitleAlpha);
                    _lastSentSubtitleAlpha = _subtitleAlpha;
                }
                if (subJustAppeared)
                {
                    overlay.ShowOverlay(_subtitleHandle);
                    _subtitleVisible = true;
                }
            }
        }
    }

    private void HideCommsAndSubtitles(CVROverlay overlay)
    {
        if (_hudVisible && _commsHandle != 0)
        {
            overlay.SetOverlayAlpha(_commsHandle, 0f);
            overlay.HideOverlay(_commsHandle);
            _hudVisible = false;
            _lastSentHudAlpha = 0f;
        }
        if (_subtitleVisible && _subtitleHandle != 0)
        {
            overlay.SetOverlayAlpha(_subtitleHandle, 0f);
            overlay.HideOverlay(_subtitleHandle);
            _subtitleVisible = false;
            _lastSentSubtitleAlpha = 0f;
        }
    }

    private void UpdateWristOverlay(
        CVROverlay overlay,
        TrackedDevicePose_t[] poses,
        bool hmdOk,
        uint leftIndex,
        uint rightIndex,
        string dominantHand,
        VrOverlayConfig cfg,
        float dt)
    {
        if (_wristHandle == 0) return;

        // 手背面板优先级高于头显 HUD：只要翻手触发条件满足即正常显示，并暂时抑制头显 HUD。
        if (!cfg.Enabled || !cfg.Wrist.Enabled || !hmdOk)
        {
            HideWristImmediate(overlay);
            return;
        }

        uint device = ResolveWristDevice(cfg.Wrist.Hand, dominantHand, leftIndex, rightIndex);
        if (!IsValidDevice(device))
        {
            HideWristImmediate(overlay);
            return;
        }

        var ctrlPose = poses[device];
        if (!ctrlPose.bDeviceIsConnected || !ctrlPose.bPoseIsValid)
        {
            HideWristImmediate(overlay);
            return;
        }

        // 首次、换手或配置热重载时绑定手背相对变换（SteamVR 原生跟随手柄，零抖动）
        if (_boundWristDevice != device)
        {
            var local = _wristLocalTransform;
            overlay.SetOverlayTransformTrackedDeviceRelative(_wristHandle, device, ref local);
            _boundWristDevice = device;
        }

        // 翻手点积 + 头显朝向 + 距离保险判定
        float targetAlpha;
        if (cfg.Wrist.AlwaysShow)
        {
            targetAlpha = cfg.Wrist.Alpha;
        }
        else
        {
            var (visFactor, _, _, _) = VrOverlayMath.EvaluateWristVisibility(
                poses[0].mDeviceToAbsoluteTracking,
                ctrlPose.mDeviceToAbsoluteTracking,
                _wristLocalTransform,
                cfg.Wrist);
            targetAlpha = cfg.Wrist.Alpha * visFactor;
        }

        // 平滑淡入淡出（避免 35°–50° 临界区边缘抖动）
        float step = cfg.Wrist.FadeSpeed * dt;
        if (_wristAlpha < targetAlpha)
            _wristAlpha = MathF.Min(targetAlpha, _wristAlpha + step);
        else if (_wristAlpha > targetAlpha)
            _wristAlpha = MathF.Max(targetAlpha, _wristAlpha - step);

        bool shouldBeShown = _wristAlpha > 0.005f;
        _wristCurrentlyActive = targetAlpha > 0.005f || shouldBeShown;

        // 光标已由独立 3D 激光覆层渲染，手背 UI 按配置帧率（仅内容变更时上传，失败后按帧率退避不空转）
        long nowMs = Environment.TickCount64;
        long refreshIntervalMs = Math.Max(40, 1000 / Math.Max(1, cfg.Wrist.RefreshFps));
        bool needUpload = (!_wristTextureUploaded || shouldBeShown)
            && (nowMs - _lastWristUploadTickMs >= refreshIntervalMs || _lastWristUploadTickMs == 0 || (!_wristVisible && shouldBeShown));

        if (needUpload)
        {
            TryUploadLatestWristFrame(overlay, nowMs);
        }

        if (!shouldBeShown || !_wristTextureUploaded)
        {
            if (_wristVisible)
            {
                overlay.SetOverlayAlpha(_wristHandle, 0f);
                overlay.HideOverlay(_wristHandle);
                _wristVisible = false;
                _lastSentWristAlpha = 0f;
            }
            return;
        }

        if (!_wristVisible || MathF.Abs(_wristAlpha - _lastSentWristAlpha) > 0.002f)
        {
            overlay.SetOverlayAlpha(_wristHandle, _wristAlpha);
            _lastSentWristAlpha = _wristAlpha;
        }
        if (!_wristVisible)
        {
            overlay.ShowOverlay(_wristHandle);
            _wristVisible = true;
        }
    }

    private void HideWristImmediate(CVROverlay overlay)
    {
        _wristAlpha = 0f;
        _wristCurrentlyActive = false;
        if (_wristVisible && _wristHandle != 0)
        {
            overlay.SetOverlayAlpha(_wristHandle, 0f);
            overlay.HideOverlay(_wristHandle);
            _wristVisible = false;
            _lastSentWristAlpha = 0f;
        }
    }

    private void TryUploadLatestWristFrame(CVROverlay overlay, long nowMs)
    {
        long version;
        int w, h;
        lock (_wristFrameGate)
        {
            version = _wristFrameVersion;
            if (version == 0 || version == _lastUploadedWristVersion) return;
            w = _wristStagingW;
            h = _wristStagingH;
            int bytes = w * h * 4;
            if (bytes <= 0 || _wristStaging.Length < bytes) return;

            if (_wristUpload.Length != bytes)
            {
                if (_wristUploadPinned.IsAllocated) _wristUploadPinned.Free();
                _wristUpload = new byte[bytes];
                _wristUploadPinned = GCHandle.Alloc(_wristUpload, GCHandleType.Pinned);
            }
            Buffer.BlockCopy(_wristStaging, 0, _wristUpload, 0, bytes);
            _wristUploadW = w;
            _wristUploadH = h;
        }

        if (!_wristUploadPinned.IsAllocated) return;
        IntPtr ptr = _wristUploadPinned.AddrOfPinnedObject();
        var texErr = SubmitTexture(overlay, _wristHandle, _wristD3D, ptr, _wristUploadW, _wristUploadH);
        _lastWristUploadTickMs = nowMs;
        if (texErr == EVROverlayError.None)
        {
            _wristTextureUploaded = true;
            _lastUploadedWristVersion = version;
        }
        else
        {
            LogUploadErrorRateLimited("手背", texErr, nowMs);
        }
    }

    private EVROverlayError SubmitTexture(
        CVROverlay overlay,
        ulong handle,
        VrD3D11OverlaySurface d3dSurface,
        IntPtr rgbaPtr,
        int width,
        int height)
    {
        if (_useD3DTexture && d3dSurface.UploadRgba(rgbaPtr, width, height, out var d3dTex))
        {
            var err = overlay.SetOverlayTexture(handle, ref d3dTex);
            if (err == EVROverlayError.None) return err;
            Log.Warn($"SetOverlayTexture 失败 ({err})，尝试回退 SetOverlayRaw");
            _useD3DTexture = false;
        }

        return overlay.SetOverlayRaw(handle, rgbaPtr, (uint)width, (uint)height, 4);
    }

    private void LogUploadErrorRateLimited(string label, EVROverlayError err, long nowMs)
    {
        if (nowMs - _lastUploadErrorLogMs < 3000) return;
        _lastUploadErrorLogMs = nowMs;
        Log.Warn($"OpenVR {label} 纹理提交失败: {err}（管线={(_useD3DTexture ? "D3D11" : "Raw")}）");
    }

    /// <summary>在 vtr-vr 线程 ShutdownInternal 之前调用，释放覆层句柄与 D3D11 资源。</summary>
    public void OnSessionShutdown()
    {
        DestroyOverlaysInternal();
        _haptics.Clear();
        ResetRuntimeState();
        _overlayReady = false;
    }

    private void DestroyOverlaysInternal()
    {
        try
        {
            if (_overlay != null)
            {
                if (_commsHandle != 0)
                {
                    _overlay.HideOverlay(_commsHandle);
                    _overlay.ClearOverlayTexture(_commsHandle);
                    _overlay.DestroyOverlay(_commsHandle);
                }
                if (_subtitleHandle != 0)
                {
                    _overlay.HideOverlay(_subtitleHandle);
                    _overlay.ClearOverlayTexture(_subtitleHandle);
                    _overlay.DestroyOverlay(_subtitleHandle);
                }
                if (_wristHandle != 0)
                {
                    _overlay.HideOverlay(_wristHandle);
                    _overlay.ClearOverlayTexture(_wristHandle);
                    _overlay.DestroyOverlay(_wristHandle);
                }
                if (_laserBeamHandle != 0)
                {
                    _overlay.HideOverlay(_laserBeamHandle);
                    _overlay.DestroyOverlay(_laserBeamHandle);
                }
                if (_laserDotHandle != 0)
                {
                    _overlay.HideOverlay(_laserDotHandle);
                    _overlay.DestroyOverlay(_laserDotHandle);
                }
            }
        }
        catch { }
        finally
        {
            _commsHandle = 0;
            _subtitleHandle = 0;
            _wristHandle = 0;
            _laserBeamHandle = 0;
            _laserDotHandle = 0;
            _laserBeamVisible = false;
            _laserDotVisible = false;
            _overlay = null;
            _useD3DTexture = false;
            _hudD3D.ReleaseTextures();
            _subtitleD3D.ReleaseTextures();
            _wristD3D.ReleaseTextures();
            _d3dDevice.Dispose();
        }
    }

    public void Dispose()
    {
        OnSessionShutdown();
        lock (_wristFrameGate)
        {
            if (_wristUploadPinned.IsAllocated) _wristUploadPinned.Free();
            _wristStaging = [];
            _wristUpload = [];
        }
        _hudD3D.Dispose();
        _subtitleD3D.Dispose();
        _wristD3D.Dispose();
        _d3dDevice.Dispose();
        _hudRenderer.Dispose();
    }
}
