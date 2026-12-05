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
public enum PttSource { ALL, KEYBOARD, MOUSE, VR, TEMP, OPEN_MIC }

public sealed class PttController
{
    private readonly Func<long> _clock;
    public PttController(Func<long>? clock = null) => _clock = clock ?? (() => Environment.TickCount64);

    private bool _arming, _distanceOn;
    private long _armStartMs;

    public double OnThresholdM { get; set; } = 0.20;
    public double OffThresholdM { get; set; } = 0.28;
    public int DebounceMs { get; set; } = 80;

    public PttTrigger TriggerMode { get; set; } = PttTrigger.Distance;

    /// <summary>四功能映射接管 VR 手势后置 true：Update 只认手动源（键鼠 / VR 手势），不再自行做距离判定。</summary>
    public bool ManualOnly { get; set; }

    /// <summary>扳机判定的模拟量阈值：很多手柄只在 rAxis1 上报扳机行程。</summary>
    private const float TriggerAxisThreshold = 0.5f;

    /// <summary>手动 PTT（按钮 / 全局热键）。</summary>
    private readonly HashSet<PttSource> _sources = new();
    private bool _manualPtt, _emergency;
    private readonly Dictionary<string, string> _blocks = new();
    public bool ManualPtt { get => _manualPtt || _sources.Count > 0; set => _manualPtt = value; }
    public bool IsOpenMicActive => _sources.Contains(PttSource.OPEN_MIC);
    public void SetSource(PttSource source, bool held)
    {
        if (held) _sources.Add(source); else _sources.Remove(source);
    }
    public void ReleaseSource(PttSource source)
    {
        if (source == PttSource.ALL) { _sources.Clear(); _manualPtt = false; }
        else _sources.Remove(source);
    }
    public void SetSafetyBlock(string key, string? reason)
    {
        if (reason == null) _blocks.Remove(key);
        else if (_blocks.GetValueOrDefault(key) != reason) { _blocks[key] = reason; ForceOff(reason); }
    }
    public bool HasSafetyBlock(string key) => _blocks.ContainsKey(key);
    public bool EmergencyMuted => _emergency;
    public void ClearEmergency()
    {
        _emergency = false;
        ForceOff(_blocks.Count > 0 ? _blocks.Values.Last() : "紧急静音已解除，请释放 PTT");
    }
    public event Action<PttState>? StateChanged;
    void SetState(PttState value, string reason)
    {
        bool was = IsOn;
        bool changed = State != value || Reason != reason;
        State = value; Reason = reason;
        if (was != IsOn) Changed?.Invoke(IsOn);
        if (changed) StateChanged?.Invoke(value);
    }

    /// <summary>总开关：关掉后无论什么手势都不发射。</summary>
    private bool _enabled = true;
    public bool Enabled
    {
        get => _enabled;
        set { if (_enabled && !value) ForceOff("PTT 已禁用"); _enabled = value; }
    }

    private volatile PttState _state = PttState.IDLE;
    public PttState State { get => _state; private set => _state = value; }
    public bool IsOn => State == PttState.TRANSMITTING;
    private bool _trackingValid, _trackingRecoveryNeeded;
    private bool _leftTracked, _rightTracked, _lostLeft, _lostRight;

    public void ObserveSafety(VrSnapshot raw, bool manualHeld)
    {
        if (State == PttState.SAFE_OFF && !_emergency && _blocks.Count > 0)
            ForceOff(_blocks.Values.Last());
        bool valid = raw.HmdValid && raw.AnyHandValid;
        bool left = raw.HmdValid && float.IsFinite(raw.LeftDist);
        bool right = raw.HmdValid && float.IsFinite(raw.RightDist);
        _lostLeft |= _leftTracked && !left;
        _lostRight |= _rightTracked && !right;
        if ((_trackingValid && !valid) || (_leftTracked && !left) || (_rightTracked && !right))
        { _trackingRecoveryNeeded = true; ForceOff("追踪失效"); }
        _leftTracked = left; _rightTracked = right;
        _trackingValid = valid;
        if (State == PttState.SAFE_OFF && Enabled && !_emergency && _blocks.Count == 0 && (!_trackingRecoveryNeeded || (valid && (!_lostLeft || left) && (!_lostRight || right))) && !manualHeld &&
            !raw.LeftTrigger && !raw.RightTrigger && !raw.LeftGrip && !raw.RightGrip &&
            raw.LeftTriggerAxis < .5f && raw.RightTriggerAxis < .5f && (!raw.HmdValid || raw.MinDist > (float)OffThresholdM))
        { SetState(PttState.IDLE, "待机"); _trackingRecoveryNeeded = _lostLeft = _lostRight = false; }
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
        else if (ManualOnly)
        {
            want = ManualPtt;
            reason = want ? ManualReason() : "待机";
        }
        else
        {
            want = EvaluateVr(s, out reason);
            if (ManualPtt) { want = true; reason = _sources.Contains(PttSource.OPEN_MIC) ? "自由麦常开" : "手动 PTT"; }
        }

        if (want != IsOn)
        {
            SetState(want ? PttState.TRANSMITTING : PttState.IDLE, reason);
        }
        else if (Reason != reason)
        {
            Reason = reason;
        }
    }

    string ManualReason() => _sources.Contains(PttSource.TEMP) ? "临时频道自动 PTT"
        : _sources.Contains(PttSource.OPEN_MIC) ? "自由麦常开"
        : _sources.Contains(PttSource.VR) ? "VR 手势" : "手动 PTT";

    private bool EvaluateVr(VrSnapshot s, out string reason)
    {
        switch (TriggerMode)
        {
            case PttTrigger.TriggerOnly:
                bool trigger = TriggerHeld(s);
                reason = trigger ? "扳机按住" : "松开扳机";
                return trigger;
            case PttTrigger.GripOnly:
                bool grip = s.HmdValid && ((float.IsFinite(s.LeftDist) && s.LeftGrip) || (float.IsFinite(s.RightDist) && s.RightGrip));
                reason = grip ? "握持按住" : "松开握持";
                return grip;
            case PttTrigger.DistanceAndTrigger when !TriggerHeld(s):
                _arming = _distanceOn = false; reason = "未按扳机"; return false;
            default: return DistanceGate(s, out reason);
        }
    }

    private static bool TriggerHeld(VrSnapshot s) =>
        s.HmdValid && ((float.IsFinite(s.LeftDist) && (s.LeftTrigger || s.LeftTriggerAxis > TriggerAxisThreshold)) ||
        (float.IsFinite(s.RightDist) && (s.RightTrigger || s.RightTriggerAxis > TriggerAxisThreshold)));

    /// <summary>原来的"靠近头显"判定，带迟滞与去抖。</summary>
    private bool DistanceGate(VrSnapshot s, out string reason)
    {
        if (!s.HmdValid || !s.AnyHandValid)
        {
            // 追踪失效：立刻关，且不允许沿用上一帧坐标
            _arming = _distanceOn = false;
            reason = "追踪失效";
            return false;
        }

        double d = s.MinDist;
        if (_distanceOn)
        {
            bool hold = d <= (float)OffThresholdM;
            if (!hold) _arming = _distanceOn = false;
            reason = hold ? $"保持（{d:F2}m）" : $"超出退出阈值（{d:F2}m）";
            return hold;
        }

        if (d <= (float)OnThresholdM)
        {
            if (!_arming)
            {
                _arming = true;
                _armStartMs = _clock();
            }
            bool elapsed = _clock() - _armStartMs >= DebounceMs;
            reason = elapsed ? $"进入（{d:F2}m）" : $"去抖中（{d:F2}m）";
            _distanceOn = elapsed;
            return elapsed;
        }

        _arming = false;
        reason = $"待机（{d:F2}m）";
        return false;
    }

    /// <summary>切换频道/配方时调用：正在发射才真打断，待机时静默复位，不留下「请释放 PTT」的假安全态。</summary>
    public void ReleaseForRouteChange(string reason)
    {
        if (IsOn) { ForceOff(reason); return; }
        if (State == PttState.SAFE_OFF) return;
        _arming = _distanceOn = false;
        SetState(PttState.IDLE, "待机");
    }

    /// <summary>强制关闭（断连、退出、紧急静音、切台打断或异常时调用，并立即关闭自由麦源防止锁死安全态）。</summary>
    public void ForceOff(string reason)
    {
        _arming = _distanceOn = false;
        _sources.Remove(PttSource.OPEN_MIC);
        if (reason == "manual") _emergency = true;
        SetState(PttState.SAFE_OFF, _emergency ? "manual · 紧急静音" : reason);
    }
}
