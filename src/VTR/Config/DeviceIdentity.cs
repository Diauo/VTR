using System.Net.NetworkInformation;
using Microsoft.Win32;

namespace VTR.Config;

/// <summary>
/// 设备身份：网卡 MAC + Windows 安装 ID。
/// 服务端用它换取临时用户（同一指纹永远对应同一个用户），并在转正时继续沿用。
/// 缺一项时仍可上报（服务端退化为弱指纹），两项都缺则匿名登录会被拒绝。
/// </summary>
public static class DeviceIdentity
{
    public static (string? Mac, string? Hwid) Describe() => (PrimaryMac(), MachineId());

    /// <summary>第一块已启用、非回环、非隧道的物理网卡 MAC，格式 aa:bb:cc:dd:ee:ff。</summary>
    private static string? PrimaryMac()
    {
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                var bytes = nic.GetPhysicalAddress()?.GetAddressBytes();
                if (bytes is null || bytes.Length != 6 || bytes.All(b => b == 0)) continue;
                return string.Join(":", bytes.Select(b => b.ToString("x2")));
            }
        }
        catch { }
        return null;
    }

    /// <summary>HKLM\SOFTWARE\Microsoft\Cryptography\MachineGuid：装机时生成、重装系统才变。</summary>
    private static string? MachineId()
    {
        try
        {
            using var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                .OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            if (key?.GetValue("MachineGuid") is string guid && guid.Length >= 8) return guid;
        }
        catch { }
        try { return Environment.MachineName; } catch { return null; }
    }
}
