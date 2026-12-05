using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Valve.VR;
using VTR.UI;

namespace VTR.Services;

/// <summary>
/// SteamVR 覆层应用：以 VRApplication_Overlay 初始化 OpenVR，
/// 在同一工作线程中读取 HMD / 左右手柄姿态与按键、驱动内覆层 HUD 与触觉反馈。
/// 任何一步失败都不抛出到 UI 线程，只把状态写进快照。
/// </summary>
public sealed class VrInputService : IDisposable
{
    public VrOverlayController Overlay { get; } = new();
    static VrInputService() => PreloadNative();

    /// <summary>分发布局里 openvr_api.dll 放在 data/（单文件 exe 不会把它放在同目录）；先按路径加载，DllImport 会复用同名模块。</summary>
    public static void PreloadNative()
    {
        foreach (string candidate in new[]
                 {
                     Path.Combine(AppContext.BaseDirectory, "data", "openvr_api.dll"),
                     Path.Combine(AppContext.BaseDirectory, "openvr_api.dll"),
                 })
        {
            try
            {
                if (!File.Exists(candidate)) continue;
                NativeLibrary.Load(candidate);
                return;
            }
            catch (Exception) { }
        }
    }

    private const int PollIntervalMs = 10;   // PoC: 10ms 采样，便于后续统计首字延迟
    private const int MaxDevices = 64;       // k_unMaxTrackedDeviceCount
    private static readonly uint VrEventSize = (uint)Marshal.SizeOf<VREvent_t>();
    private static readonly uint ControllerStateSize = (uint)Marshal.SizeOf<VRControllerState_t>();

    /// <summary>随包发布、位于 &lt;base&gt;\data\vr\ 下的动作清单与 SteamVR 应用清单。</summary>
    public static string ManifestDirectory => Path.Combine(AppContext.BaseDirectory, "data", "vr");
    public static string ActionManifestPath => Path.Combine(ManifestDirectory, "action_manifest.json");
    public static string ApplicationManifestPath => Path.Combine(ManifestDirectory, "vtr.vrmanifest");

    private volatile VrActionInput? _actions;

    /// <summary>按键来源：true = SteamVR 动作层（着色器景），false = legacy 位掩码（回退）。</summary>
    public bool UsingActionInput => _actions?.Ready == true;

    /// <summary>动作层若失败，这里给出原因；空串表示正常。</summary>
    public string ActionInputError => _actions?.Error ?? ActionInputErrorReported;

    private volatile string ActionInputErrorReported = "";

    /// <summary>按键来源的短标签，直接显示在 VR 调试行上。</summary>
    public string KeySourceLabel
    {
        get
        {
            if (!IsInitialized) return "—";
            var actions = _actions;
            return actions?.Ready == true ? (actions.Error.Length > 0 ? "动作层(异常)" : "动作层") : "legacy";
        }
    }

    /// <summary>注册/清单的一次性说明，供 VR 页显示（空串表示无需提示）。</summary>
    public string RegistrationNote { get; private set; } = "";

    private readonly object _gate = new();
    private Thread? _thread;
    private volatile bool _running;
    private CVRSystem? _system;
    private bool _initialized;

    /// <summary>每次采样后触发（在工作线程上）。</summary>
    public event Action<VrSnapshot>? Updated;

    public bool IsInitialized { get { lock (_gate) return _initialized; } }
    public string LastError { get; private set; } = "";

    /// <summary>SteamVR 进程在，但命名管道没了：需要完全退出并重启 SteamVR。</summary>
    public bool NeedsSteamVrRestart { get; private set; }

    /// <summary>权限不足（保留字段；实测管理员运行 VTR 也救不了卡死状态）。</summary>
    public bool NeedsElevation { get; private set; }

    /// <summary>
    /// 当前进程不在 SteamVR 所在的交互式会话里（典型：从 SSH / 计划任务 / 服务拉起）。
    /// 这种情况下即使 SteamVR 状态完好、进程已提权，也拿不到头显数据，
    /// 表现为 124 Internal 或 121 —— 必须让用户在桌面会话里双击运行。
    /// </summary>
    public bool NeedsInteractiveSession { get; private set; }

    private int _backoffMs = 1000;
    private int _failStreak;

    /// <summary>连续失败太多次后暂停自动重试，避免反复敲已经卡死的命名空间管道。</summary>
    public bool Paused { get; private set; }

    public void Start()
    {
        if (_running) return;
        _running = true;
        _thread = new Thread(PollLoop) { IsBackground = true, Name = "vtr-vr" };
        _thread.Start();
    }

    /// <summary>SteamVR 重启后由界面调用：清掉暂停与退避，重新开始尝试。</summary>
    public void RequestRetry()
    {
        Paused = false;
        _failStreak = 0;
        _backoffMs = 500;
        NeedsElevation = false;
        NeedsSteamVrRestart = false;
        NeedsInteractiveSession = false;
    }

    /// <summary>
    /// 退出前调用：给 VR 线程收尾窗口。
    ///
    /// 2026-11-03 事故的机制是 VTR 进程先死、vrserver 记 "broken from the other end"，
    /// 命名空间入口残留成 CLOSING，此后任何新客户端一律 121。
    ///
    /// 但 2026-11-17 实测发现：SteamVR 提权而 VTR 未提权时，VR_Shutdown 是**阻塞不返回**的
    /// （日志里 18:31:15 调 Shutdown，18:31:46 才超时，30 秒以上）。它是 native 调用，
    /// 没有取消手段。所以这里只能给一个有限窗口，超时就放弃等待：
    /// 卡住用户退出比残留 CLOSING 更糟，而提权不匹配本身就注定下次连不上——
    /// 该修的是权限，不是靠拖长等待掩盖。
    /// </summary>
    public bool StopAndWait(TimeSpan timeout)
    {
        _running = false;
        bool joined = false;
        try { joined = _thread?.Join(timeout) ?? true; } catch { }
        if (!joined)
        {
            // 不二次 Shutdown（并发关闭会把管道半关）；只记录，进程退出时 OS 回收。
            Log.Warn($"VR 线程 {timeout.TotalSeconds:F0}s 内未完成 Shutdown"
                     + (NeedsElevation ? "（权限不匹配时属已知现象，重启 VTR 为准）" : ""));
        }
        _thread = null;
        return joined;
    }

    private bool TryInit()
    {
        try
        {
            // 不再逐次调用 IsRuntimeInstalled / IsHmdPresent：
            // 它们内部同样要跟 SteamVR 握手，重试期间会把失败次数成倍放大。
            var err = EVRInitError.None;
            OpenVR.InitInternal2(ref err, EVRApplicationType.VRApplication_Overlay, "vtr");
            if (err != EVRInitError.None)
            {
                // 121 = Init_NoServerForBackgroundApp，两种成因：
                //   a) SteamVR 进程在，但命名管道 SteamVR_Namespace 已消失 → SteamVR 卡死/半启动；
                //   b) 管道在，但 OpenProcess(vrserver) 被拒(5) → 权限/完整性级别不匹配。
                // 124 = Init_Internal：命名空间握手已通过，但在会话内部失败，
                //   实测最常见的是「本进程与 vrserver 不在同一个交互式会话」
                //   （从 SSH / 计划任务 / 服务拉起时必然发生，与是否提权无关）。
                bool vrRunning = SteamVrRunning();
                bool pipeAlive = NamespacePipeAlive();
                bool noServer = err == EVRInitError.Init_NoServerForBackgroundApp && vrRunning;
                NeedsInteractiveSession = err == EVRInitError.Init_Internal;
                NeedsSteamVrRestart = noServer && !pipeAlive;
                // 121 + 管道可用，最可能是「SteamVR 提权了、VTR 没有」。
                // 直接去问 vrserver 能不能打开，比从错误码猜准得多。
                NeedsElevation = err == EVRInitError.Init_NoServerForBackgroundApp
                                 && pipeAlive && Elevation.VrServerOutOfReach();
                LastError = NeedsInteractiveSession
                    ? "不在 SteamVR 所在的桌面会话里（从远程/后台启动无法读取头显）"
                    : NeedsElevation
                        ? "SteamVR 以管理员身份运行，VTR 权限不足（打不开 vrserver）"
                        : NeedsSteamVrRestart
                            ? "SteamVR 进程在跑，但命名管道已消失（SteamVR 卡死/半启动）"
                            : $"OpenVR 初始化失败: {err} ({OpenVR.GetStringForHmdError(err)})";
                return false;
            }
            NeedsElevation = false;
            NeedsSteamVrRestart = false;

            var ifaceErr = EVRInitError.None;
            var ptr = OpenVR.GetGenericInterface("FnTable:" + OpenVR.IVRSystem_Version, ref ifaceErr);
            if (ptr == IntPtr.Zero || ifaceErr != EVRInitError.None)
            {
                LastError = $"取 IVRSystem 失败: {ifaceErr}";
                OpenVR.ShutdownInternal();
                return false;
            }

            lock (_gate)
            {
                _system = CVRSystem.FromInterface(ptr);
                _initialized = true;
            }
            LastError = "";

            // 初始化成功后、在同一 VR 线程上完成应用注册与动作层建立。
            // 顺序有讲究：先注册（让 SteamVR 认这个 app_key），再 SetActionManifestPath，
            // 这样动作清单归属于已注册的应用，绑定才有地方保存。
            RegistrationNote = VrApplicationRegistrar.EnsureRegistered(ApplicationManifestPath, Log.Info) ?? "";
            _actions = VrActionInput.TryCreate(ActionManifestPath, out string actionError);
            if (_actions is null)
            {
                // 动作层建不起来不是致命错误：位姿照读，按键回落 legacy。
                // 但必须把原因说出来，否则用户只会看到「按键没反应」。
                ActionInputErrorReported = actionError;
                Log.Warn("VR 动作层不可用，按键回落 legacy: " + actionError);
            }
            else
            {
                ActionInputErrorReported = "";
                Log.Info("VR 动作层已就绪（8 个动作，/actions/radio）");
            }

            Overlay.OnSessionReady();

            Log.Info($"OpenVR 已就绪（覆层模式），接口 {OpenVR.IVRSystem_Version}");
            return true;
        }
        catch (DllNotFoundException)
        {
            LastError = "找不到 openvr_api.dll（请确认它和 VTR.exe 同目录）";
            return false;
        }
        catch (Exception ex)
        {
            LastError = "OpenVR 初始化异常: " + ex.Message;
            return false;
        }
    }

    private void PollLoop()
    {
        var poses = new TrackedDevicePose_t[MaxDevices];
        bool ready = false;
        var retryAt = Stopwatch.StartNew();

        while (_running)
        {
            if (!ready)
            {
                if (Paused)
                {
                    Thread.Sleep(200);
                    continue;
                }
                if (retryAt.ElapsedMilliseconds < _backoffMs)
                {
                    Thread.Sleep(PollIntervalMs);
                    continue;
                }
                retryAt.Restart();

                // 先看 vrserver 在不在。不在就只等待、不反复调 VR_Init ——
                // 每次 Init 内部都会 WaitNamedPipe 1 秒，SteamVR 正在启动时反复敲门会把它的启动拖慢。
                if (!SteamVrRunning())
                {
                    NeedsElevation = false;
                    NeedsSteamVrRestart = false;
                    LastError = "等待 SteamVR 启动";
                    Updated?.Invoke(Empty("等待 SteamVR 启动…"));
                    _backoffMs = 1000;
                    Thread.Sleep(500);
                    continue;
                }

                ready = TryInit();
                if (!ready)
                {
                    _failStreak++;
                    if (_failStreak >= 4)
                    {
                        // 到了这一步基本可以确定不是"还没起来"，而是在反复敲一个坏掉的入口。
                        // 停下来，把决定权交给用户，别再自己制造握手。
                        Paused = true;
                        LastError += $"（连续 {_failStreak} 次失败，已暂停自动重试）";
                        Log.Warn("VR 初始化连续失败，暂停自动重试: " + LastError);
                        DumpDiagnostics();
                    }

                    Updated?.Invoke(Empty(NeedsSteamVrRestart
                        ? "SteamVR 命名空间管道不可用：需要重启 SteamVR"
                        : "SteamVR 未就绪：" + LastError));

                    if (Paused) { Thread.Sleep(200); continue; }

                    _backoffMs = Math.Min(_backoffMs * 2, 8000);
                    Thread.Sleep(300);
                    continue;
                }
                _failStreak = 0;
                _backoffMs = 2000;
            }

            try
            {
                CVRSystem? sys;
                lock (_gate) sys = _system;
                if (sys is null) { ready = false; continue; }

                // 排空 OpenVR 事件队列：收到 SteamVR 退出事件时主动应答并安全释放句柄，
                // 既防止命名空间卡在 CLOSING，也能在 SteamVR 重启后自动重连。
                var ev = default(VREvent_t);
                bool quitRequested = false;
                while (sys.PollNextEvent(ref ev, VrEventSize))
                {
                    if ((EVREventType)ev.eventType == EVREventType.VREvent_Quit)
                    {
                        try { sys.AcknowledgeQuit_Exiting(); } catch { }
                        quitRequested = true;
                        break;
                    }
                }
                if (quitRequested)
                {
                    Log.Info("收到 SteamVR VREvent_Quit，主动释放 OpenVR 会话并等待重连");
                    ready = false;
                    _actions = null;
                    try { Overlay.OnSessionShutdown(); } catch { }
                    try { OpenVR.ShutdownInternal(); } catch { }
                    lock (_gate) { _system = null; _initialized = false; }
                    Updated?.Invoke(Empty("SteamVR 已退出，等待重连"));
                    Thread.Sleep(500);
                    continue;
                }

                sys.GetDeviceToAbsoluteTrackingPose(
                    ETrackingUniverseOrigin.TrackingUniverseStanding, 0f, poses);

                // HMD = index 0
                bool hmdOk = poses[0].bPoseIsValid && poses[0].bDeviceIsConnected;
                Vec3 hmd = hmdOk ? Pos(poses[0].mDeviceToAbsoluteTracking) : Vec3.Zero;

                uint li = sys.GetTrackedDeviceIndexForControllerRole(ETrackedControllerRole.LeftHand);
                uint ri = sys.GetTrackedDeviceIndexForControllerRole(ETrackedControllerRole.RightHand);

                // 按键：动作层优先。SteamVR 现在的按键只保证映射到「动作」上，
                // legacy 位掩码在 pico_controller / oculus_touch 上不可靠（实测扳机、握持恒为 0）。
                bool lTrig = false, rTrig = false, lGrip = false, rGrip = false;
                bool lStick = false, rStick = false;
                float lAxis = 0f, rAxis = 0f;
                float lStickY = 0f, rStickY = 0f;
                bool actionOk = _actions?.Ready == true && _actions.UpdateState();
                bool hasStickAxis = actionOk && _actions!.HasStickAxis;
                if (actionOk)
                {
                    var h = _actions!.Read();
                    lTrig = h.TriggerLeft; rTrig = h.TriggerRight;
                    lGrip = h.GripLeft; rGrip = h.GripRight;
                    lStick = h.StickLeft; rStick = h.StickRight;
                    lAxis = h.TriggerLeftValue; rAxis = h.TriggerRightValue;
                    lStickY = h.StickLeftY; rStickY = h.StickRightY;
                }

                float lDist = Dist(sys, poses, li, hmdOk, hmd, actionOk, hasStickAxis, ref lTrig, ref lGrip, ref lAxis, ref lStickY);
                float rDist = Dist(sys, poses, ri, hmdOk, hmd, actionOk, hasStickAxis, ref rTrig, ref rGrip, ref rAxis, ref rStickY);

                // 同线程复用刚采样的 poses[] 驱动覆层 HUD、手背投射、短距射线与触觉脉冲（零重复采样 / 零额外 OpenVR 线程）。
                Overlay.Tick(sys, poses, hmdOk, li, ri, lDist, rDist, lTrig, rTrig, lGrip, rGrip, lStickY, rStickY);

                string status = !hmdOk
                    ? "HMD 姿态无效"
                    : (float.IsNaN(lDist) && float.IsNaN(rDist) ? "手柄姿态无效" : "追踪正常");

                Updated?.Invoke(new VrSnapshot(
                    hmdOk, lDist, rDist,
                    lTrig, rTrig, lGrip, rGrip, lAxis, rAxis, status,
                    lStick, rStick));
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                ready = false;
                _actions = null;
                // 唯一允许 Shutdown 的地方之一：本线程持有的会话出问题时
                try { Overlay.OnSessionShutdown(); } catch { }
                try { OpenVR.ShutdownInternal(); } catch { }
                lock (_gate) { _system = null; _initialized = false; }
            }

            Thread.Sleep(PollIntervalMs);
        }

        // 线程退出前的唯一一次收尾。
        // 注意：提权不匹配（SteamVR 管理员、VTR 普通）时 VR_Shutdown 可能长时间不返回，
        // 实测超过 30s。它是 native 阻塞调用，没有取消手段，所以只在「本线程确实建立过
        // 会话」时调用，且失败也只是记录——进程退出时 OS 会回收句柄，比卡住用户强。
        if (ready)
        {
            _actions = null;
            try { Overlay.OnSessionShutdown(); } catch { }
            try { OpenVR.ShutdownInternal(); } catch { }
            lock (_gate) { _system = null; _initialized = false; }
        }
    }

    private static float Dist(CVRSystem sys, TrackedDevicePose_t[] poses, uint idx,
        bool hmdOk, Vec3 hmd, bool actionOk, bool hasStickAxis, ref bool trigger, ref bool grip, ref float axis, ref float stickY)
    {
        if (idx == 0 || idx >= MaxDevices) return float.NaN;
        var p = poses[idx];
        if (!p.bDeviceIsConnected) return float.NaN;

        // 按键在"姿态暂时无效"时也要读 —— 遮挡/瞬断时扳机仍应可用
        var pos = Pos(p.mDeviceToAbsoluteTracking);
        float d = (p.bPoseIsValid && hmdOk) ? Vec3.Distance(pos, hmd) : float.NaN;

        // 动作层已提供按键且已绑定摇杆轴时，严禁以 200Hz 混调已弃用的 legacy GetControllerStateWithPose。
        if (actionOk && (hasStickAxis || MathF.Abs(stickY) > 0.01f)) return d;

        try
        {
            var state = new VRControllerState_t();
            var pose = new TrackedDevicePose_t();
            if (sys.GetControllerStateWithPose(ETrackingUniverseOrigin.TrackingUniverseStanding,
                    idx, ref state, ControllerStateSize, ref pose))
            {
                if (!actionOk)
                {
                    ulong pressed = state.ulButtonPressed;
                    // k_EButton_Grip = 2, k_EButton_SteamVR_Trigger = k_EButton_Axis1 = 33
                    grip = (pressed & (1UL << 2)) != 0;
                    trigger = (pressed & (1UL << 33)) != 0;
                    axis = state.rAxis1.x;
                }
                if (MathF.Abs(stickY) < 0.01f && MathF.Abs(state.rAxis0.y) > 0.01f)
                    stickY = state.rAxis0.y;
            }
        }
        catch { /* 按键读取失败不影响距离判定 */ }

        return d;
    }

    private static Vec3 Pos(in HmdMatrix34_t m) => new(m.m3, m.m7, m.m11);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool WaitNamedPipe(string lpNamedPipeName, int nTimeOut);

    /// <summary>
    /// SteamVR 的命名管道是否存在。vrserver 在跑但这条管道没了，
    /// 说明 SteamVR 处于半启动/卡死状态（常见于 SteamVR 被强制结束或启动被拖住）。
    /// </summary>
    public static bool NamespacePipeAlive()
    {
        try
        {
            // 0 毫秒 = 只探一次，不等待
            if (WaitNamedPipe(@"\\.\pipe\SteamVR_Namespace", 0)) return true;
            int err = Marshal.GetLastWin32Error();
            return err != 2 && err != 121; // 2=文件不存在, 121=信号灯超时(管道不存在)
        }
        catch { return false; }
    }

    private const int ErrorFileNotFound = 2;
    private const int ErrorAccessDenied = 5;
    private const int ErrorPipeBusy = 231;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(
        string lpFileName, uint dwDesiredAccess, uint dwShareMode,
        IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    /// <summary>
    /// 探测 SteamVR 命名空间入口的实际状态（仅以 dwDesiredAccess=0 查询元数据，不建立/中断真实读写管道实例）。
    /// </summary>
    public static string ProbeNamespace()
    {
        try
        {
            const uint openExisting = 3;
            const uint shareReadWrite = 0x00000003;
            IntPtr h = CreateFileW(@"\\.\pipe\SteamVR_Namespace", 0, shareReadWrite, IntPtr.Zero, openExisting, 0, IntPtr.Zero);
            if (h != IntPtr.Zero && h != new IntPtr(-1))
            {
                CloseHandle(h);
                return "可连接";
            }
            int err = Marshal.GetLastWin32Error();
            return err switch
            {
                ErrorFileNotFound => "不存在（vrserver 没在监听）",
                ErrorPipeBusy => "实例存在但不可连接（CLOSING/卡死）",
                ErrorAccessDenied => "拒绝访问（权限不足）",
                _ => $"探测错误码: {err}",
            };
        }
        catch (Exception ex)
        {
            return "探测异常: " + ex.Message;
        }
    }

    /// <summary>失败现场写进日志，下次出事不用再让指挥官手工取证。</summary>
    private static void DumpDiagnostics()
    {
        try
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("--- VR 诊断 ---");
            sb.AppendLine("SteamVR_Namespace: " + ProbeNamespace());
            foreach (var name in new[] { "vrserver", "vrmonitor", "vrcompositor", "steam" })
            {
                var ps = Process.GetProcessesByName(name);
                sb.Append(name).Append(": ");
                if (ps.Length == 0) sb.AppendLine("未运行");
                else
                {
                    sb.AppendLine(string.Join(", ", ps.Select(x => "pid=" + x.Id)));
                }
                foreach (var x in ps) x.Dispose();
            }
            var rt = RuntimeDetector.Query();
            sb.AppendLine("ActiveRuntime: " + rt.ActivePath);
            sb.AppendLine("---------------");
            Log.Info(sb.ToString());
        }
        catch (Exception ex) { Log.Warn("诊断转储失败: " + ex.Message); }
    }

    private static bool SteamVrRunning()
    {
        try
        {
            var ps = Process.GetProcessesByName("vrserver");
            if (ps.Length == 0) return false;
            foreach (var p in ps) p.Dispose();
            return true;
        }
        catch { return false; }
    }

    private static VrSnapshot Empty(string status) =>
        new(false, float.NaN, float.NaN, false, false, false, false, 0, 0, status);

    public void Dispose()
    {
        // 退出路径用更长的窗口等 Shutdown 完成：进程直接消失会把 SteamVR 命名空间入口
        // 留在 CLOSING，之后所有新客户端都拿 121（2026-11-03 事故）。
        bool joined = StopAndWait(TimeSpan.FromSeconds(8));
        // 仅在 vtr-vr 线程确实退出后才释放 D3D11/COM/Pinned 资源，避免跨线程释放引发原生 AV。
        if (joined) Overlay.Dispose();
        lock (_gate) { _system = null; _initialized = false; }
        _actions = null;
    }

    private readonly struct Vec3
    {
        public readonly float X, Y, Z;
        public Vec3(float x, float y, float z) { X = x; Y = y; Z = z; }
        public static Vec3 Zero => new(0, 0, 0);
        public static float Distance(Vec3 a, Vec3 b)
        {
            float dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
            return MathF.Sqrt(dx * dx + dy * dy + dz * dz);
        }
    }
}
