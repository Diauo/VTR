using System.Diagnostics;
using Microsoft.Win32;

namespace VTR.Services;

/// <summary>本机 OpenXR 运行时状态。注册表默认项只是"新实例会选谁"，不等于游戏正在用谁。</summary>
public sealed record XrRuntimeInfo(
    string ActivePath,
    string ActiveName,
    bool IsSteamVr,
    bool IsVdxr,
    bool IsOculus,
    string[] Installed,
    bool SteamVrProcessRunning);

/// <summary>
/// 读 HKLM\SOFTWARE\Khronos\OpenXR\1 的 ActiveRuntime / AvailableRuntimes。
/// 用于在 VTR 只支持 SteamVR 路径时，把"为什么读不到位姿"直接说清楚，
/// 而不是丢一个 121 让用户去猜。
/// </summary>
public static class RuntimeDetector
{
    private const string XrKeyPath = @"SOFTWARE\Khronos\OpenXR\1";

    public static XrRuntimeInfo Query()
    {
        string active = "";
        var installed = new List<string>();

        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var key = baseKey.OpenSubKey(XrKeyPath);
                if (key is null) continue;

                if (active.Length == 0 && key.GetValue("ActiveRuntime") is string s) active = s;

                using var avail = key.OpenSubKey("AvailableRuntimes");
                if (avail is not null)
                {
                    foreach (var valueName in avail.GetValueNames())
                    {
                        var trimmed = valueName.Replace("\\\\", "\\");
                        if (!installed.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
                            installed.Add(trimmed);
                    }
                }
            }
            catch { /* 注册表读不到就当没有，不影响主流程 */ }
        }

        bool steam = active.Contains("steamxr", StringComparison.OrdinalIgnoreCase);
        bool vdxr = active.Contains("virtualdesktop", StringComparison.OrdinalIgnoreCase);
        bool oculus = active.Contains("oculus", StringComparison.OrdinalIgnoreCase);

        string name =
            steam ? "SteamVR" :
            vdxr ? "VDXR（Virtual Desktop）" :
            oculus ? "Oculus / Meta" :
            active.Length == 0 ? "未找到" : "其他";

        bool vrRunning = false;
        try
        {
            var ps = Process.GetProcessesByName("vrserver");
            vrRunning = ps.Length > 0;
            foreach (var p in ps) p.Dispose();
        }
        catch { }

        return new XrRuntimeInfo(active, name, steam, vdxr, oculus, installed.ToArray(), vrRunning);
    }

    /// <summary>给界面用的一句话说明。</summary>
    public static string Describe(XrRuntimeInfo r)
    {
        if (r.IsSteamVr)
            return r.SteamVrProcessRunning ? "SteamVR（运行中）" : "SteamVR（未运行）";

        if (r.ActivePath.Length == 0)
            return "未找到 OpenXR 运行时";

        var owners = new List<string> { r.ActiveName };
        if (!r.IsSteamVr && r.Installed.Any(p => p.Contains("steamxr", StringComparison.OrdinalIgnoreCase)))
            owners.Add("系统里也装了 SteamVR");
        return string.Join(" · ", owners);
    }
}
