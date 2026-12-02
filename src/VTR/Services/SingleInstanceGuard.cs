using System.Diagnostics;
using System.Runtime.InteropServices;
using VTR.UI;

namespace VTR.Services;

/// <summary>
/// 单实例防多开锁：
/// - 首次启动持有命名 Mutex 并监听命名 Wake 事件；
/// - 重复启动时立即触发 Wake 事件唤醒已有实例（即便它正隐藏在系统托盘）后直接退出；
/// - 支持提权交接模式（--elevated-restart）：最多等待旧普通权限进程退出 5 秒以平滑接棒。
/// </summary>
internal sealed class SingleInstanceGuard : IDisposable
{
    private const string MutexName = @"Local\VTR.SingleInstance.Mutex.v1";
    private const string WakeEventName = @"Local\VTR.SingleInstance.Wake.v1";

    private readonly Mutex? _mutex;
    private readonly EventWaitHandle? _wakeEvent;
    private readonly ManualResetEventSlim _stopEvent = new(false);
    private Thread? _listener;
    private bool _disposed;

    private SingleInstanceGuard(Mutex? mutex, EventWaitHandle? wakeEvent)
    {
        _mutex = mutex;
        _wakeEvent = wakeEvent;
    }

    public static SingleInstanceGuard? TryAcquire(bool waitForHandover = false)
    {
        Mutex? mutex = null;
        bool owned = false;
        try
        {
            mutex = new Mutex(initiallyOwned: true, MutexName, out owned);
            if (!owned && waitForHandover)
            {
                try { owned = mutex.WaitOne(TimeSpan.FromSeconds(5)); }
                catch (AbandonedMutexException) { owned = true; }
            }
            if (!owned)
            {
                mutex.Dispose();
                SignalExistingInstance();
                return null;
            }

            EventWaitHandle? wake = null;
            try { wake = new EventWaitHandle(false, EventResetMode.AutoReset, WakeEventName); }
            catch (Exception ex) { Log.Warn("单实例唤醒事件创建失败（保留互斥锁继续启动）: " + ex.Message); }
            return new SingleInstanceGuard(mutex, wake);
        }
        catch (UnauthorizedAccessException)
        {
            // 已有管理员权限实例持有同名互斥锁，唤醒已有实例并退出。
            SignalExistingInstance();
            return null;
        }
        catch (Exception ex)
        {
            Log.Warn("单实例锁初始化异常（允许继续启动）: " + ex.Message);
            try { if (owned) mutex?.ReleaseMutex(); } catch { }
            mutex?.Dispose();
            return new SingleInstanceGuard(null, null);
        }
    }

    public void StartWakeListener(Action onWake)
    {
        if (_listener != null || _wakeEvent == null) return;
        _listener = new Thread(() =>
        {
            var handles = new WaitHandle[] { _wakeEvent, _stopEvent.WaitHandle };
            while (!_stopEvent.IsSet)
            {
                try
                {
                    int idx = WaitHandle.WaitAny(handles);
                    if (idx == 0) onWake();
                    else break;
                }
                catch { break; }
            }
        })
        {
            IsBackground = true,
            Name = "vtr-single-instance-wake",
        };
        _listener.Start();
    }

    public static void SignalExistingInstance()
    {
        try
        {
            using var wake = EventWaitHandle.OpenExisting(WakeEventName);
            wake.Set();
            return;
        }
        catch
        {
            // 若已有实例以管理员权限运行、当前进程为普通权限，尝试直接前置已有窗口作为兜底。
        }

        try
        {
            int selfPid = Environment.ProcessId;
            foreach (var proc in Process.GetProcessesByName("VTR"))
            {
                using (proc)
                {
                    if (proc.Id == selfPid) continue;
                    IntPtr hwnd = proc.MainWindowHandle;
                    if (hwnd != IntPtr.Zero)
                    {
                        ShowWindow(hwnd, 9); // SW_RESTORE
                        SetForegroundWindow(hwnd);
                        break;
                    }
                }
            }
        }
        catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _stopEvent.Set(); } catch { }
        try { _listener?.Join(300); } catch { }
        try { _wakeEvent?.Dispose(); } catch { }
        try { _stopEvent.Dispose(); } catch { }
        try { _mutex?.ReleaseMutex(); } catch { }
        try { _mutex?.Dispose(); } catch { }
    }

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}
