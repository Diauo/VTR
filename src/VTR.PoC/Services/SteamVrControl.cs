using System.Diagnostics;

namespace VTR.Services;

/// <summary>
/// 重启 SteamVR。<b>只允许由用户明确点击触发</b> —— 它会中断当前 VR 会话。
/// 2026-11-03 的故障（SteamVR_Namespace 卡在 CLOSING，新客户端一律 121）
/// 客户端修不了，只能重启 SteamVR；但重启动作要做得干净，别再把运行时打成半死状态。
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
