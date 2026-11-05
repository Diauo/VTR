using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Valve.VR;
using VTR.UI;

namespace VTR.Services;

/// <summary>一次 VR 采样的快照。距离单位为米，NaN 表示该设备当前无有效姿态。</summary>
public readonly record struct VrSnapshot(
    bool HmdValid,
    float LeftDist,
    float RightDist,
    bool LeftTrigger,
    bool RightTrigger,
    bool LeftGrip,
    bool RightGrip,
    float LeftTriggerAxis,
    float RightTriggerAxis,
    string Status)
{
    public bool AnyHandValid =>
        !float.IsNaN(LeftDist) || !float.IsNaN(RightDist);

    public float MinDist
    {
        get
        {
            float a = float.IsNaN(LeftDist) ? float.MaxValue : LeftDist;
            float b = float.IsNaN(RightDist) ? float.MaxValue : RightDist;
            return Math.Min(a, b);
        }
    }
}

/// <summary>
/// SteamVR 后台应用：以 VRApplication_Background 初始化 OpenVR，
/// 定时读取 HMD / 左右手柄姿态与按键，计算手柄到头显的距离。
/// 任何一步失败都不抛出到 UI 线程，只把状态写进快照。
/// </summary>
public sealed class VrInputService : IDisposable
{
    private const int PollIntervalMs = 10;   // PoC: 10ms 采样，便于后续统计首字延迟
    private const int MaxDevices = 64;       // k_unMaxTrackedDeviceCount

    private readonly object _gate = new();
    private Thread? _thread;
    private volatile bool _running;
    private CVRSystem? _system;
    private EVRInitError _initError = EVRInitError.None;
    private bool _initialized;

    /// <summary>每次采样后触发（在工作线程上）。</summary>
    public event Action<VrSnapshot>? Updated;

    public bool IsInitialized { get { lock (_gate) return _initialized; } }
    public string LastError { get; private set; } = "";

    /// <summary>SteamVR 进程在，但命名管道没了：需要完全退出并重启 SteamVR。</summary>
    public bool NeedsSteamVrRestart { get; private set; }

    /// <summary>权限不足（保留字段；实测管理员运行 VTR 也救不了卡死状态）。</summary>
    public bool NeedsElevation { get; private set; }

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
    }

    public void Stop()
    {
        _running = false;
        // 给 VR_Shutdown 留出时间。超时就放弃等待 —— 绝不在调用方线程上再补一次 Shutdown，
        // 两个线程同时进 VR_Shutdown 会把客户端管道半关，SteamVR 那边就是 CLOSING 卡死。
        bool joined = false;
        try { joined = _thread?.Join(3000) ?? true; } catch { }
        if (!joined) Log.Warn("VR 线程 3 秒内未退出，跳过二次 Shutdown（避免并发关闭）");
        _thread = null;
    }

    private bool TryInit()
    {
        try
        {
            // 不再逐次调用 IsRuntimeInstalled / IsHmdPresent：
            // 它们内部同样要跟 SteamVR 握手，重试期间会把失败次数成倍放大。
            var err = EVRInitError.None;
            OpenVR.InitInternal2(ref err, EVRApplicationType.VRApplication_Background, "vtr-poc");
            _initError = err;
            if (err != EVRInitError.None)
            {
                // 121 = Init_NoServerForBackgroundApp，两种成因：
                //   a) SteamVR 进程在，但命名管道 SteamVR_Namespace 已消失 → SteamVR 卡死/半启动；
                //   b) 管道在，但 OpenProcess(vrserver) 被拒(5) → 权限/完整性级别不匹配。
                bool vrRunning = SteamVrRunning();
                bool pipeAlive = NamespacePipeAlive();
                bool noServer = err == EVRInitError.Init_NoServerForBackgroundApp && vrRunning;
                NeedsSteamVrRestart = noServer && !pipeAlive;
                NeedsElevation = noServer && pipeAlive;
                LastError = NeedsSteamVrRestart
                    ? "SteamVR 进程在跑，但命名管道已消失（SteamVR 卡死/半启动）"
                    : NeedsElevation
                        ? "SteamVR 在跑，但 VTR 打不开 vrserver（权限不足）"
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
            Log.Info($"OpenVR 已就绪（后台模式），接口 {OpenVR.IVRSystem_Version}");
            return true;
        }
        catch (DllNotFoundException)
        {
            LastError = "找不到 openvr_api.dll（请确认它和 VTR.PoC.exe 同目录）";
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

                sys.GetDeviceToAbsoluteTrackingPose(
                    ETrackingUniverseOrigin.TrackingUniverseStanding, 0f, poses);

                // HMD = index 0
                bool hmdOk = poses[0].bPoseIsValid && poses[0].bDeviceIsConnected;
                Vec3 hmd = hmdOk ? Pos(poses[0].mDeviceToAbsoluteTracking) : Vec3.Zero;

                uint li = sys.GetTrackedDeviceIndexForControllerRole(ETrackedControllerRole.LeftHand);
                uint ri = sys.GetTrackedDeviceIndexForControllerRole(ETrackedControllerRole.RightHand);

                float lDist = Dist(sys, poses, li, hmdOk, hmd, out bool lTrig, out bool lGrip, out float lAxis);
                float rDist = Dist(sys, poses, ri, hmdOk, hmd, out bool rTrig, out bool rGrip, out float rAxis);

                string status = !hmdOk
                    ? "HMD 姿态无效"
                    : (float.IsNaN(lDist) && float.IsNaN(rDist) ? "手柄姿态无效" : "追踪正常");

                Updated?.Invoke(new VrSnapshot(
                    hmdOk, lDist, rDist,
                    lTrig, rTrig, lGrip, rGrip, lAxis, rAxis, status));
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                ready = false;
                // 唯一允许 Shutdown 的地方之一：本线程持有的会话出问题时
                try { OpenVR.ShutdownInternal(); } catch { }
                lock (_gate) { _system = null; _initialized = false; }
            }

            Thread.Sleep(PollIntervalMs);
        }

        // 线程退出前的唯一一次收尾
        if (ready)
        {
            try { OpenVR.ShutdownInternal(); } catch { }
            lock (_gate) { _system = null; _initialized = false; }
        }
    }

    private static float Dist(CVRSystem sys, TrackedDevicePose_t[] poses, uint idx,
        bool hmdOk, Vec3 hmd, out bool trigger, out bool grip, out float axis)
    {
        trigger = false; grip = false; axis = 0f;
        if (idx == 0 || idx >= MaxDevices) return float.NaN;
        var p = poses[idx];
        if (!p.bDeviceIsConnected) return float.NaN;

        // 按键在"姿态暂时无效"时也要读 —— 遮挡/瞬断时扳机仍应可用
        var pos = Pos(p.mDeviceToAbsoluteTracking);
        float d = (p.bPoseIsValid && hmdOk) ? Vec3.Distance(pos, hmd) : float.NaN;

        try
        {
            var state = new VRControllerState_t();
            var pose = new TrackedDevicePose_t();
            uint size = (uint)Marshal.SizeOf<VRControllerState_t>();
            if (sys.GetControllerStateWithPose(ETrackingUniverseOrigin.TrackingUniverseStanding,
                    idx, ref state, size, ref pose))
            {
                ulong pressed = state.ulButtonPressed;
                // k_EButton_Grip = 2, k_EButton_SteamVR_Trigger = k_EButton_Axis1 = 33
                grip = (pressed & (1UL << 2)) != 0;
                trigger = (pressed & (1UL << 33)) != 0;
                axis = state.rAxis1.x;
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

    /// <summary>
    /// 探测 SteamVR 命名空间入口的实际状态。
    /// WaitNamedPipe 分不清"没有这个管道"和"管道在但不可连接"，
    /// CreateFile 的错误码可以：231=实例存在但连不上（多半卡在 CLOSING），2=根本不存在，5=权限。
    /// </summary>
    public static string ProbeNamespace()
    {
        try
        {
            using var h = File.Open(@"\\.\pipe\SteamVR_Namespace",
                FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return "可连接";
        }
        catch (IOException notFound) when ((notFound.HResult & 0xFFFF) == ErrorFileNotFound)
        {
            return "不存在（vrserver 没在监听）";
        }
        catch (IOException busy) when ((busy.HResult & 0xFFFF) == ErrorPipeBusy)
        {
            return "实例存在但不可连接（CLOSING/卡死）";
        }
        catch (UnauthorizedAccessException)
        {
            return "拒绝访问（权限不足）";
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
        // 只停线程。VR_Shutdown 由工作线程在退出循环时唯一调用一次。
        Stop();
        lock (_gate) { _system = null; _initialized = false; }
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
