// 权限探针：打印本进程与目标进程的完整性级别（IL），并测试 OpenProcess 是否被拒。
// 用法: IlProbe [进程名，默认 vrserver]
using System.Diagnostics;
using System.Runtime.InteropServices;

internal static class Program
{
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const int TokenIntegrityLevel = 18;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr h);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr proc, uint access, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int cls, IntPtr info, int len, out int retLen);

    private static string Integrity(IntPtr token)
    {
        if (!GetTokenInformation(token, TokenIntegrityLevel, IntPtr.Zero, 0, out int len) &&
            Marshal.GetLastWin32Error() != 122 /*ERROR_INSUFFICIENT_BUFFER*/)
            return "?";
        IntPtr buf = Marshal.AllocHGlobal(len);
        try
        {
            if (!GetTokenInformation(token, TokenIntegrityLevel, buf, len, out _)) return "?";
            // TOKEN_MANDATORY_LABEL { SID_AND_ATTRIBUTES { PSID Sid; DWORD Attributes; } }
            IntPtr sid = Marshal.ReadIntPtr(buf);
            int count = Marshal.ReadByte(sid, 1);
            int subAuth = Marshal.ReadInt32(sid, 8 + (count - 1) * 4);
            return subAuth switch
            {
                0x0000 => "Untrusted(0)",
                0x1000 => "Low(1)",
                0x2000 => "Medium(2)",
                0x3000 => "High(3)",
                0x4000 => "System(4)",
                _ => $"0x{subAuth:X}",
            };
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    private static string SelfIntegrity()
    {
        if (!OpenProcessToken(Process.GetCurrentProcess().Handle, 0x0008 /*TOKEN_QUERY*/, out var t))
            return "OpenProcessToken failed " + Marshal.GetLastWin32Error();
        try { return Integrity(t); } finally { CloseHandle(t); }
    }

    private static int Main(string[] args)
    {
        string name = args.Length > 0 ? args[0] : "vrserver";
        Console.WriteLine($"self     : pid={Environment.ProcessId} il={SelfIntegrity()}");
        Console.WriteLine($"session  : {Process.GetCurrentProcess().SessionId}");

        var procs = Process.GetProcessesByName(name);
        if (procs.Length == 0)
        {
            Console.WriteLine($"{name}  : not running");
            return 1;
        }

        foreach (var p in procs)
        {
            Console.Write($"{name} : pid={p.Id} session={p.SessionId} ");
            IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, p.Id);
            if (h == IntPtr.Zero)
            {
                Console.WriteLine($"OpenProcess FAILED err={Marshal.GetLastWin32Error()}");
                continue;
            }
            try
            {
                string il = "?";
                if (OpenProcessToken(h, 0x0008, out var t))
                {
                    il = Integrity(t);
                    CloseHandle(t);
                }
                Console.WriteLine($"OpenProcess OK il={il}");
            }
            finally { CloseHandle(h); }
        }
        return 0;
    }
}
