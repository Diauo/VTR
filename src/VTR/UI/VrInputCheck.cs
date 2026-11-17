using Valve.VR;
using VTR.Services;

namespace VTR.UI;

/// <summary>
/// 手柄按键现场诊断（VTR.exe --vrinputcheck）。
///
/// 存在的理由：按键「没反应」有三种完全不同的成因，只看 UI 分不出来——
///   ① 动作清单没发布/路径不对（SetActionManifestPath 失败）
///   ② SteamVR 没注册这个应用，绑定没地方落
///   ③ 清单与绑定都好，但设备没接上 / 该手柄动作确实没绑
/// 这个命令把三层逐个打印出来，并实时显示按键位，用户按住扳机就能看到有没有变化。
/// </summary>
internal static class VrInputCheck
{
    public static int Run(bool verbose)
    {
        try { VrInputService.PreloadNative(); }
        catch (Exception ex) { Console.WriteLine("INPUTCHECK FAIL 预加载 openvr_api.dll: " + ex.Message); return 1; }

        Console.WriteLine("INPUTCHECK base=" + AppContext.BaseDirectory);
        Console.WriteLine("INPUTCHECK actionManifest=" + VrInputService.ActionManifestPath
                          + " exists=" + File.Exists(VrInputService.ActionManifestPath));
        Console.WriteLine("INPUTCHECK appManifest=" + VrInputService.ApplicationManifestPath
                          + " exists=" + File.Exists(VrInputService.ApplicationManifestPath));
        Console.WriteLine($"INPUTCHECK elevated={Elevation.IsElevated} vrserverOutOfReach={Elevation.VrServerOutOfReach()}");
        Console.WriteLine($"INPUTCHECK steamvrRunning={VrServerRunning()} namespace={VrInputService.ProbeNamespace()}");

        var error = EVRInitError.None;
        OpenVR.InitInternal2(ref error, EVRApplicationType.VRApplication_Background, "vtr-check");
        if (error != EVRInitError.None)
        {
            Console.WriteLine($"INPUTCHECK INIT_FAIL {error} ({OpenVR.GetStringForHmdError(error)})");
            Console.WriteLine("INPUTCHECK HINT " + Hint(error));
            return 2;
        }

        try
        {
            var note = VrApplicationRegistrar.EnsureRegistered(VrInputService.ApplicationManifestPath, m => Console.WriteLine("INPUTCHECK log " + m));
            Console.WriteLine("INPUTCHECK registered=" + (note ?? "already"));

            var applications = OpenVR.Applications;
            if (applications is not null)
            {
                bool installed = applications.IsApplicationInstalled(VrApplicationRegistrar.AppKey);
                Console.WriteLine($"INPUTCHECK appInstalled={installed} key={VrApplicationRegistrar.AppKey}");
                if (installed)
                {
                    var buffer = new System.Text.StringBuilder(1024);
                    var propError = EVRApplicationError.None;
                    applications.GetApplicationPropertyString(VrApplicationRegistrar.AppKey,
                        EVRApplicationProperty.WorkingDirectory_String, buffer, 1024, ref propError);
                    Console.WriteLine("INPUTCHECK workingDir=" + (propError == EVRApplicationError.None ? buffer.ToString() : "<" + propError + ">"));
                }
                var keyBuf = new System.Text.StringBuilder(256);
                var keyErr = applications.GetApplicationKeyByProcessId((uint)Environment.ProcessId, keyBuf, 256);
                Console.WriteLine("INPUTCHECK myAppKey="
                    + (keyErr == EVRApplicationError.None ? keyBuf.ToString() : "<" + keyErr + ">"));
            }

            var system = OpenVR.System;
            if (system is null) { Console.WriteLine("INPUTCHECK FAIL 取不到 IVRSystem"); return 3; }
            uint li = system.GetTrackedDeviceIndexForControllerRole(ETrackedControllerRole.LeftHand);
            uint ri = system.GetTrackedDeviceIndexForControllerRole(ETrackedControllerRole.RightHand);
            Console.WriteLine($"INPUTCHECK controllers left={Describe(system, li)} right={Describe(system, ri)}");

            var actions = VrActionInput.TryCreate(VrInputService.ActionManifestPath, out string createError);
            if (actions is null)
            {
                Console.WriteLine("INPUTCHECK ACTIONS_FAIL " + createError);
                Console.WriteLine("INPUTCHECK HINT 动作层建不起来时 VTR 会回落 legacy 位掩码，");
                Console.WriteLine("INPUTCHECK HINT 而 legacy 在 pico_controller / oculus_touch 上读不到扳机与握持——这正是按键没反应的原因。");
                return 4;
            }
            Console.WriteLine("INPUTCHECK actions=ready");

            // 头显绑定自查：SteamVR 会为 HMD 本身单独找一份绑定，
            // 找不到就整条输入链报 "Input will not be available"——
            // 手柄绑定加载成功也没用。这是最难从界面看出来的坑。
            var hmdBinding = Path.Combine(Path.GetDirectoryName(VrInputService.ActionManifestPath)!, "bindings", "generic_hmd.json");
            Console.WriteLine($"INPUTCHECK hmdBinding={hmdBinding} exists={File.Exists(hmdBinding)}");
            if (!File.Exists(hmdBinding))
                Console.WriteLine("INPUTCHECK HINT 缺 HMD 绑定：SteamVR 会报 (pico_hmd) has no configured binding，"
                                  + "整个应用输入不可用。");

            Console.WriteLine();
            Console.WriteLine("按住扳机 / 握持，观察下面数值（约 10 秒）：");
            Console.WriteLine("  T=扳机 G=握持 S=摇杆按下   v=扳机行程");
            for (int i = 0; i < 200; i++)
            {
                actions.UpdateState();
                var h = actions.Read();
                Console.Write($"\r  L T{(h.TriggerLeft ? '1' : '0')} G{(h.GripLeft ? '1' : '0')} S{(h.StickLeft ? '1' : '0')} v={h.TriggerLeftValue:0.000}  |  "
                              + $"R T{(h.TriggerRight ? '1' : '0')} G{(h.GripRight ? '1' : '0')} S{(h.StickRight ? '1' : '0')} v={h.TriggerRightValue:0.000}   ");
                Thread.Sleep(50);
            }
            Console.WriteLine();

            if (!actions.AnyInputSeen)
            {
                Console.WriteLine("INPUTCHECK RESULT 全程没有任何输入值。");
                Console.WriteLine("INPUTCHECK HINT 若确实按着扳机，说明该手柄的默认绑定没被采用：");
                Console.WriteLine("INPUTCHECK HINT SteamVR → 设置 → 控制器 → 管理控制器绑定 → 选 VTR → 手动指定扳机/握持。");
                return 6;
            }
            Console.WriteLine("INPUTCHECK RESULT 收到输入，动作层工作正常。");
            Console.WriteLine("INPUTCHECK DONE");
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine("INPUTCHECK FAIL " + ex.GetType().Name + ": " + ex.Message);
            return 5;
        }
        finally
        {
            try { OpenVR.ShutdownInternal(); } catch { }
        }
    }

    static string Describe(CVRSystem system, uint index)
    {
        if (index == 0 || index == OpenVR.k_unTrackedDeviceIndexInvalid) return "无";
        var buffer = new System.Text.StringBuilder(256);
        var propError = ETrackedPropertyError.TrackedProp_Success;
        system.GetStringTrackedDeviceProperty(index, ETrackedDeviceProperty.Prop_ControllerType_String, buffer, 256, ref propError);
        string type = propError == ETrackedPropertyError.TrackedProp_Success ? buffer.ToString() : "?";
        return $"idx={index} type={type}";
    }

    static string Hint(EVRInitError error) => error switch
    {
        EVRInitError.Init_Internal =>
            "124：本进程不在 SteamVR 的交互式桌面会话里（从 SSH / 计划任务 / 服务启动必然如此，"
            + "与提权无关）。请在桌面里双击运行；远程只能用 vrserver.txt 的日志判断。",
        EVRInitError.Init_NoServerForBackgroundApp =>
            "SteamVR 在跑但命名管道不可用：可能是 namespace 卡在 CLOSING（需重启 SteamVR），或 VTR 权限低于 vrserver。",
        EVRInitError.Init_HmdNotFound => "找不到头显：检查头显是否连接、SteamVR 是否已完成启动。",
        _ => "参见 docs/RUNBOOK.md 的 OpenVR 一节。",
    };

    static bool VrServerRunning()
    {
        try
        {
            var ps = System.Diagnostics.Process.GetProcessesByName("vrserver");
            bool any = ps.Length > 0;
            foreach (var p in ps) p.Dispose();
            return any;
        }
        catch { return false; }
    }
}
