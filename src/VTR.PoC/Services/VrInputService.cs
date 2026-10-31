using System.Diagnostics;
using System.Runtime.InteropServices;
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

    public void Start()
    {
        if (_running) return;
        _running = true;
        _thread = new Thread(PollLoop) { IsBackground = true, Name = "vtr-vr" };
        _thread.Start();
    }

    public void Stop()
    {
        _running = false;
        try { _thread?.Join(500); } catch { }
        _thread = null;
    }

    private bool TryInit()
    {
        try
        {
            if (!OpenVR.IsRuntimeInstalled())
            {
                LastError = "SteamVR 运行时未安装";
                return false;
            }
            if (!OpenVR.IsHmdPresent())
            {
                LastError = "未检测到头显（SteamVR 可能没启动）";
                return false;
            }

            var err = EVRInitError.None;
            OpenVR.InitInternal2(ref err, EVRApplicationType.VRApplication_Background, "vtr-poc");
            _initError = err;
            if (err != EVRInitError.None)
            {
                LastError = $"OpenVR 初始化失败: {err} ({OpenVR.GetStringForHmdError(err)})";
                return false;
            }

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
                if (retryAt.ElapsedMilliseconds < 2000)
                {
                    Thread.Sleep(PollIntervalMs);
                    continue;
                }
                retryAt.Restart();
                ready = TryInit();
                if (!ready)
                {
                    Updated?.Invoke(Empty("SteamVR 未就绪：" + LastError));
                    Thread.Sleep(1000);
                    continue;
                }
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
                try { OpenVR.ShutdownInternal(); } catch { }
                lock (_gate) { _system = null; _initialized = false; }
            }

            Thread.Sleep(PollIntervalMs);
        }
    }

    private static float Dist(CVRSystem sys, TrackedDevicePose_t[] poses, uint idx,
        bool hmdOk, Vec3 hmd, out bool trigger, out bool grip, out float axis)
    {
        trigger = false; grip = false; axis = 0f;
        if (idx == 0 || idx >= MaxDevices) return float.NaN;
        var p = poses[idx];
        if (!p.bDeviceIsConnected || !p.bPoseIsValid) return float.NaN;

        var pos = Pos(p.mDeviceToAbsoluteTracking);
        float d = hmdOk ? Vec3.Distance(pos, hmd) : float.NaN;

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

    private static VrSnapshot Empty(string status) =>
        new(false, float.NaN, float.NaN, false, false, false, false, 0, 0, status);

    public void Dispose()
    {
        Stop();
        try { if (_initialized) OpenVR.ShutdownInternal(); } catch { }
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
