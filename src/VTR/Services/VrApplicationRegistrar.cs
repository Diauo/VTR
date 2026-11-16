using Valve.VR;
using VTR.UI;

namespace VTR.Services;

/// <summary>
/// 把 VTR 注册成 SteamVR 认识的正式应用（照 OVR Advanced Settings 的做法）。
///
/// 为什么要注册：不注册时 SteamVR 只看到一个「野客户端」，它既不认这个进程的清单，
/// 也不保证给这类连接分配动作清单与绑定——这正是 VTR 读不到按键的上游原因之一。
/// 注册后：
///   · SteamVR 认识 app_key，动作清单归属明确，绑定可保存、可改键
///   · 可在 SteamVR 绑定界面里给 VTR 单独设键位（不再和 VRChat 抢同一套）
///
/// 注册方式与 OVR 相同：AddApplicationManifest 把 .vrmanifest 装进 SteamVR 应用表。
/// 只在「已安装且工作目录不是本目录」时才重装，避免每次启动都写 SteamVR 配置。
///
/// 本类不自启 SteamVR，也不改任何全局设置——注册纯粹是「让 SteamVR 认识我」。
/// </summary>
internal static class VrApplicationRegistrar
{
    /// <summary>与 .vrmanifest 里的 app_key 必须完全一致。</summary>
    public const string AppKey = "vtr.rz99.tacticalradio";

    /// <summary>
    /// 注册/修复清单。返回 null 表示不需要动作；返回字符串是对用户的说明（已成功或已存在）。
    /// 失败不抛异常：注册失败时 VTR 仍可用 legacy 路径工作，只是按键可能读不到。
    /// </summary>
    public static string? EnsureRegistered(string manifestPath, Action<string> log)
    {
        try
        {
            var applications = OpenVR.Applications;
            if (applications is null) return "SteamVR 未提供应用接口，跳过注册";

            if (!File.Exists(manifestPath))
            {
                log($"注册跳过：找不到 {manifestPath}");
                return "找不到 VTR 的应用清单";
            }

            if (applications.IsApplicationInstalled(AppKey))
            {
                // 已安装：只有当它指向别的目录（例如用户搬了文件夹、或多份部署）才重装。
                // 每次启动都重装会不断改写 SteamVR 配置，属于不必要的副作用。
                var buffer = new System.Text.StringBuilder(1024);
                var propError = EVRApplicationError.None;
                applications.GetApplicationPropertyString(AppKey,
                    EVRApplicationProperty.WorkingDirectory_String, buffer, 1024, ref propError);
                var currentDir = propError == EVRApplicationError.None ? buffer.ToString() : "";
                var wantDir = Path.GetDirectoryName(Path.GetFullPath(manifestPath)) ?? "";
                if (PathsEqual(currentDir, wantDir)) return null;

                log($"VTR 已注册但目录不符（{currentDir} → {wantDir}），重装清单");
                try { applications.RemoveApplicationManifest(manifestPath); } catch { }
            }

            var error = applications.AddApplicationManifest(manifestPath, false);
            if (error != EVRApplicationError.None)
            {
                var name = error.ToString();
                log($"注册清单失败: {name}");
                return "注册 SteamVR 应用失败: " + name;
            }

            log("已注册为 SteamVR 应用: " + AppKey);
            return "已注册为 SteamVR 应用";
        }
        catch (Exception ex)
        {
            log("注册清单异常: " + ex.Message);
            return "注册 SteamVR 应用异常: " + ex.Message;
        }
    }

    /// <summary>SteamVR 里已注册的工作目录是否就是本目录（容忍尾部分隔符与大小写）。</summary>
    static bool PathsEqual(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        static string Norm(string p) =>
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(p.Trim()))
                .Replace('/', '\\');
        try { return string.Equals(Norm(a), Norm(b), StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }
}
