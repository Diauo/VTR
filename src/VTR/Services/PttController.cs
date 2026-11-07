using System.Diagnostics;

namespace VTR.Services;

/// <summary>发射的触发方式。</summary>
public enum PttTrigger
{
    /// <summary>手柄靠近头显（默认，最"无线电"）。</summary>
    Distance = 0,
    /// <summary>先按住扳机，再靠近头显 —— 防误触。</summary>
    DistanceAndTrigger = 1,
    /// <summary>按住扳机就发射，不看到头显距离。</summary>
    TriggerOnly = 2,
    /// <summary>按住握持键就发射（握拳）。</summary>
    GripOnly = 3,
}

/// <summary>
/// PTT 状态机。进入阈值 + 退出阈值构成迟滞，避免手柄停在边界时反复触发；
/// 追踪失效、松手、断连都必须立刻回到 OFF。
/// </summary>
public enum PttState { IDLE, TRANSMITTING, SAFE_OFF }
public enum PttSource { ALL, KEYBOARD, MOUSE, VR }

public sealed class PttController
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private bool _arming;
    private long _armStartMs;

    public double OnThresholdM { get; set; } = 0.20;
    public double OffThresholdM { get; set; } = 0.28;
    public int DebounceMs { get; set; } = 80;

    public PttTrigger TriggerMode { get; set; } = PttTrigger.Distance;

    /// <summary>扳机判定的模拟量阈值：很多手柄只在 rAxis1 上报扳机行程。</summary>
    private const float TriggerAxisThreshold = 0.5f;

    /// <summary>手动 PTT（按钮 / 全局热键）。</summary>
    public bool ManualPtt { get; set; }

    /// <summary>总开关：关掉后无论什么手势都不发射。</summary>
    private bool _enabled = true;
    public bool Enabled
    {
        get => _enabled;
        set { if (_enabled && !value) ForceOff("PTT 已禁用"); _enabled = value; }
    }

    public PttState State { get; private set; } = PttState.IDLE;
    public bool IsOn => State == PttState.TRANSMITTING;
    private bool _trackingValid, _trackingRecoveryNeeded;
    private bool _leftTracked, _rightTracked, _lostLeft, _lostRight;

    public void ObserveSafety(VrSnapshot raw, bool manualHeld)
    {
        bool valid = raw.HmdValid && raw.AnyHandValid;
        bool left = raw.HmdValid && float.IsFinite(raw.LeftDist);
        bool right = raw.HmdValid && float.IsFinite(raw.RightDist);
        _lostLeft |= _leftTracked && !left;
        _lostRight |= _rightTracked && !right;
        if ((_trackingValid && !valid) || (_leftTracked && !left) || (_rightTracked && !right))
        { _trackingRecoveryNeeded = true; ForceOff("追踪失效"); }
        _leftTracked = left; _rightTracked = right;
        _trackingValid = valid;
        if (State == PttState.SAFE_OFF && Enabled && (!_trackingRecoveryNeeded || (valid && (!_lostLeft || left) && (!_lostRight || right))) && !manualHeld &&
            !raw.LeftTrigger && !raw.RightTrigger && !raw.LeftGrip && !raw.RightGrip &&
            raw.LeftTriggerAxis < .5f && raw.RightTriggerAxis < .5f && raw.MinDist > OffThresholdM)
        { State = PttState.IDLE; _trackingRecoveryNeeded = _lostLeft = _lostRight = false; }
    }

    /// <summary>最近一次判定的原因，用于界面和日志。</summary>
    public string Reason { get; private set; } = "初始";

    public event Action<bool>? Changed;

    public void Update(VrSnapshot s)
    {
        if (State == PttState.SAFE_OFF) return;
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
        else
        {
            bool trigger = TriggerHeld(s);
            bool grip = s.HmdValid && ((!float.IsNaN(s.LeftDist) && s.LeftGrip) || (!float.IsNaN(s.RightDist) && s.RightGrip));

            switch (TriggerMode)
            {
                case PttTrigger.TriggerOnly:
                    want = trigger;
                    reason = trigger ? "扳机按住" : "松开扳机";
                    break;

                case PttTrigger.GripOnly:
                    want = grip;
                    reason = grip ? "握持按住" : "松开握持";
                    break;

                case PttTrigger.DistanceAndTrigger:
                    if (!trigger)
                    {
                        _arming = false;
                        want = false; reason = "未按扳机";
                    }
                    else
                    {
                        want = DistanceGate(s, out reason);
                    }
                    break;

                default:
                    want = DistanceGate(s, out reason);
                    break;
            }
        }

        if (want != IsOn)
        {
            State = want ? PttState.TRANSMITTING : PttState.IDLE;
            Reason = reason;
            Changed?.Invoke(want);
        }
        else if (Reason != reason)
        {
            Reason = reason;
        }
    }

    private static bool TriggerHeld(VrSnapshot s) =>
        s.HmdValid && ((!float.IsNaN(s.LeftDist) && (s.LeftTrigger || s.LeftTriggerAxis > TriggerAxisThreshold)) ||
        (!float.IsNaN(s.RightDist) && (s.RightTrigger || s.RightTriggerAxis > TriggerAxisThreshold)));

    /// <summary>原来的"靠近头显"判定，带迟滞与去抖。</summary>
    private bool DistanceGate(VrSnapshot s, out string reason)
    {
        if (!s.HmdValid || !s.AnyHandValid)
        {
            // 追踪失效：立刻关，且不允许沿用上一帧坐标
            _arming = false;
            reason = "追踪失效";
            return false;
        }

        double d = s.MinDist;
        if (IsOn)
        {
            bool hold = d <= OffThresholdM;
            reason = hold ? $"保持（{d:F2}m）" : $"超出退出阈值（{d:F2}m）";
            return hold;
        }

        if (d < OnThresholdM)
        {
            if (!_arming)
            {
                _arming = true;
                _armStartMs = _clock.ElapsedMilliseconds;
            }
            bool elapsed = _clock.ElapsedMilliseconds - _armStartMs >= DebounceMs;
            reason = elapsed ? $"进入（{d:F2}m）" : $"去抖中（{d:F2}m）";
            return elapsed;
        }

        _arming = false;
        reason = $"待机（{d:F2}m）";
        return false;
    }

    /// <summary>强制关闭（断连、退出、异常时调用）。</summary>
    public void ForceOff(string reason)
    {
        _arming = false;
        if (State != PttState.SAFE_OFF || Reason != reason)
        {
            bool was = IsOn;
            State = PttState.SAFE_OFF;
            Reason = reason;
            if (was) Changed?.Invoke(false);
        }
    }
}
