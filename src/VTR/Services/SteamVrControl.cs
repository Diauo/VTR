using System.Diagnostics;

namespace VTR.Services;

/// <summary>
/// 重启 SteamVR。<b>当前没有任何调用方，且不应恢复调用。</b>
///
/// 2026-11-16 指挥官明确要求：SteamVR 以管理员启动是他自己的选择（有原因），
/// VTR 不得重启用户的 SteamVR。遇到提权不匹配时，正确做法是让 VTR 自己提权
/// （见 <see cref="Elevation.RestartElevated"/>），而不是去动 SteamVR。
///
/// 保留此类仅作为诊断/人工排障的参考实现；若将来确有必要，必须先获得指挥官批准。
/// </summary>
public static class SteamVrControl
{
    private static readonly string[] VrProcs = { "vrmonitor", "vrserver", "vrcompositor", "vrdashboard" };

    public static bool VrServerRunning()
    {
        try
        {
            var ps = Process.GetProcessesByName("vrserver");
            bool any = ps.Length > 0;
            foreach (var p in ps) p.Dispose();
            return any;
        }
        catch { return false; }
    }

    /// <summary>
    /// 温和关闭 → 等 vrserver 退 → 不行再强杀 → 用 steam:// 拉起（让 Steam 按自己的提权设置启动）。
    /// 返回 true 表示 SteamVR 重新起来了（不保证命名空间一定是好的，调用方还要自己再试）。
    /// </summary>
    public static bool Restart(Action<string> log, int readyTimeoutSeconds = 45)
    {
        try
        {
            log("关闭 SteamVR…");
            foreach (var name in VrProcs)
            {
                foreach (var p in Process.GetProcessesByName(name))
                {
                    try { p.CloseMainWindow(); } catch { }
                    p.Dispose();
                }
            }

            if (!WaitAllExit(8000))
            {
                log("温和关闭未生效，强制结束…");
                foreach (var name in VrProcs)
                {
                    foreach (var p in Process.GetProcessesByName(name))
                    {
                        try { p.Kill(true); } catch (Exception ex) { log($"结束 {name} 失败: {ex.Message}"); }
                        p.Dispose();
                    }
                }
                WaitAllExit(5000);
            }

            log("重新启动 SteamVR（steam://rungameid/250820）…");
            Process.Start(new ProcessStartInfo("steam://rungameid/250820") { UseShellExecute = true });

            var sw = Stopwatch.StartNew();
            while (sw.Elapsed.TotalSeconds < readyTimeoutSeconds)
            {
                if (VrServerRunning() && VrInputService.ProbeNamespace() == "可连接")
                {
                    log($"SteamVR 已就绪（{sw.Elapsed.TotalSeconds:F1}s）");
                    return true;
                }
                Thread.Sleep(500);
            }

            log($"SteamVR 启动超时：vrserver={VrServerRunning()}，namespace={VrInputService.ProbeNamespace()}");
            return false;
        }
        catch (Exception ex)
        {
            log("重启 SteamVR 失败: " + ex.Message);
            return false;
        }
    }

    private static bool WaitAllExit(int ms)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms)
        {
            bool any = false;
            foreach (var name in VrProcs)
            {
                var ps = Process.GetProcessesByName(name);
                if (ps.Length > 0) any = true;
                foreach (var p in ps) p.Dispose();
            }
            if (!any) return true;
            Thread.Sleep(250);
        }
        return false;
    }
}
