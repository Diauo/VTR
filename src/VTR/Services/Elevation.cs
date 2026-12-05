using System.Diagnostics;
using System.Security.Principal;
using VTR.UI;

namespace VTR.Services;

/// <summary>
/// 提权状态检测与自我提升。
///
/// 为什么需要：SteamVR/vrserver 若以管理员身份启动，它的完整性级别是 High，
/// 而普通双击的 VTR 是 Medium。Medium 进程 OpenProcess(High) 会被拒绝（Windows 5），
/// vrclient 把这条拒绝报成 OpenVR 121，界面看起来像「SteamVR 没启动」，用户会去重启 SteamVR——
/// 方向完全错。实测判定方法见 OpenVR 官方客户端日志：
///   `Unable to open process id=... 拒绝访问 (5)` → 提权不匹配
///   `WaitNamedPipe ... failed`                  → 管道不存在（真卡死）
/// 两者外部表现都是 121，必须分开报告。
/// </summary>
internal static class Elevation
{
    const int ProcessQueryLimitedInformation = 0x1000;
    const int ErrorAccessDenied = 5;

    /// <summary>当前进程是否已提权（High/System 完整性）。</summary>
    public static bool IsElevated
    {
        get
        {
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                var principal = new WindowsPrincipal(identity);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }
    }

    /// <summary>
    /// SteamVR 服务端（vrserver）是否以更高完整性运行。
    /// 返回 true 表示「VTR 打得开它」不成立——即存在提权不匹配。
    /// 无法判定时返回 false：宁可漏报，也不要把正常环境说成故障。
    /// </summary>
    public static bool VrServerOutOfReach()
    {
        try
        {
            var procs = Process.GetProcessesByName("vrserver");
            if (procs.Length == 0) return false;   // 没在跑，属于另一类问题
            foreach (var p in procs)
            {
                try
                {
                    // 用受限信息权限探一次：够判定「能不能打开」，不改任何状态。
                    if (!TryOpen(p.Id)) return true;
                }
                finally { p.Dispose(); }
            }
            return false;
        }
        catch { return false; }
    }

    static bool TryOpen(int pid)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (handle == IntPtr.Zero)
        {
            int err = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            // 只有「拒绝访问」才算提权不匹配；进程刚好退出的 87/1168 不算。
            return err != ErrorAccessDenied;
        }
        CloseHandle(handle);
        return true;
    }

    /// <summary>
    /// 以管理员身份重启自己（标准 UAC 提升，不经 PowerShell）。
    /// 返回 false 表示用户取消了 UAC 或启动失败——调用方必须如实告知，不能静默。
    /// </summary>
    public static bool RestartElevated(Action<string> log)
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) { log("取自身路径失败，无法自我提升"); return false; }

            var startInfo = new ProcessStartInfo(exe)
            {
                UseShellExecute = true,
                Verb = "runas",              // 触发 UAC
                Arguments = "--elevated-restart",
                WorkingDirectory = AppContext.BaseDirectory,
            };
            using var _ = Process.Start(startInfo);
            log("已请求提权启动新实例");
            return true;
        }
        catch (Exception ex)
        {
            // 用户点「否」时是 Win32Exception 1223，属于正常选择，不是故障。
            log("提权重启未执行: " + ex.Message);
            return false;
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr OpenProcess(int access, bool inherit, int pid);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr handle);
}
