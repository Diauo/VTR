using System.Diagnostics;

namespace VTR.Services;

/// <summary>
/// 空间手势 PTT 状态机。
/// 进入阈值 + 退出阈值构成迟滞，避免手柄停在边界时反复触发；
/// 追踪失效、手动释放、连接断开都必须立刻回到 OFF。
/// </summary>
public sealed class PttController
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private bool _arming;
    private long _armStartMs;

    public double OnThresholdM { get; set; } = 0.20;
    public double OffThresholdM { get; set; } = 0.28;
    public int DebounceMs { get; set; } = 80;

    /// <summary>手动 PTT（按住测试按钮时为 true）。</summary>
    public bool ManualPtt { get; set; }

    /// <summary>总开关：关掉后无论距离多近都不发射。</summary>
    public bool Enabled { get; set; } = true;

    public bool IsOn { get; private set; }

    /// <summary>最近一次判定的原因，用于界面和日志。</summary>
    public string Reason { get; private set; } = "初始";

    public event Action<bool>? Changed;

    public void Update(VrSnapshot s)
    {
        bool want;
        string reason;

        if (!Enabled)
        {
            want = false; reason = "PTT 已禁用";
        }
        else if (ManualPtt)
        {
            want = true; reason = "手动 PTT";
        }
        else if (!s.AnyHandValid)
        {
            // 追踪失效：立刻关，且不允许沿用上一帧坐标
            _arming = false;
            want = false; reason = "追踪失效";
        }
        else
        {
            double d = s.MinDist;
            if (IsOn)
            {
                want = d <= OffThresholdM;
                reason = want ? $"保持（{d:F2}m）" : $"超出退出阈值（{d:F2}m）";
            }
            else
            {
                if (d < OnThresholdM)
                {
                    if (!_arming) { _arming = true; _armStartMs = _clock.ElapsedMilliseconds; }
                    bool elapsed = _clock.ElapsedMilliseconds - _armStartMs >= DebounceMs;
                    want = elapsed;
                    reason = elapsed ? $"进入（{d:F2}m）" : $"去抖中（{d:F2}m）";
                }
                else
                {
                    _arming = false;
                    want = false; reason = $"待机（{d:F2}m）";
                }
            }
        }

        if (want != IsOn)
        {
            IsOn = want;
            Reason = reason;
            Changed?.Invoke(want);
        }
        else if (Reason != reason)
        {
            Reason = reason;
        }
    }

    /// <summary>强制关闭（断连、退出、异常时调用）。</summary>
    public void ForceOff(string reason)
    {
        _arming = false;
        if (IsOn || Reason != reason)
        {
            bool was = IsOn;
            IsOn = false;
            Reason = reason;
            if (was) Changed?.Invoke(false);
        }
    }
}
