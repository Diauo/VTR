namespace VTR.Services;

public enum InputAction { None, Ptt, Next, Previous, Temporary }

public sealed record InputBinding
{
    [System.Text.Json.Serialization.JsonPropertyName("func")] public string Func { get; init; } = "ptt";
    [System.Text.Json.Serialization.JsonPropertyName("hand")] public string Hand { get; init; } = "";
    [System.Text.Json.Serialization.JsonPropertyName("trigger")] public bool Trigger { get; init; }
    [System.Text.Json.Serialization.JsonPropertyName("grip")] public bool Grip { get; init; }
    [System.Text.Json.Serialization.JsonPropertyName("stick")] public bool Stick { get; init; }
    [System.Text.Json.Serialization.JsonPropertyName("channel_id")] public string? ChannelId { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public bool Valid => Hand is "left" or "right" &&
        Func is "ptt" or "next" or "previous" or "temporary" && (Func != "temporary" || !string.IsNullOrWhiteSpace(ChannelId));
}

// 四功能映射：每个物理组合（手 + 扳机/握持状态）至多命中一个功能，
// 冲突优先级 临时频道 > 发射 > 切换。手靠近头显为固定门控（0.20/0.28 m、去抖 80 ms），
// 不做开关。发射按住即触发，切换在上升沿触发一次，临时频道按住借用、松开或离开范围归还。
public sealed class InputMapping(Func<long>? clock = null)
{
    public const float EnterM = 0.20f;
    public const float ExitM = 0.28f;
    public const int DebounceMs = 80;

    private readonly Func<long> _clock = clock ?? (() => Environment.TickCount64);
    public InputBinding[]? Bindings { get; set; }
    /// <summary>禁用右手手柄触发任何无线电手势（双手持枪防误触）。</summary>
    public bool DisableRightHand { get; set; }

    private readonly bool[] _near = new bool[2];
    private readonly long[] _armStart = new long[2];
    private readonly InputAction[] _matched = new InputAction[2];
    private string? _temporary;

    /// <summary>当前是否有手命中「发射」且靠近头显。</summary>
    public bool TransmitHeld { get; private set; }
    /// <summary>当前借用的临时频道（按住期间非空）。</summary>
    public string? TemporaryChannel => _temporary;
    /// <summary>实际命中的功能名，用于 VR 页调试行。</summary>
    public string HitFunction { get; private set; } = "无";

    /// <summary>切换上升沿：+1 向前、-1 向后。</summary>
    public event Action<int>? Switch;
    /// <summary>临时频道借用开始（频道 id）或归还（null）。</summary>
    public event Action<string?>? TemporaryChanged;

    public void Reset()
    {
        SetTemporary(null);
        Array.Clear(_near); Array.Clear(_armStart); Array.Clear(_matched);
        TransmitHeld = false; HitFunction = "无";
    }

    public void Update(VrSnapshot s)
    {
        string? temporary = null;
        int switch1 = 0, switch2 = 0;
        for (int hand = 0; hand < 2; hand++)
        {
            if (hand == 1 && DisableRightHand)
            {
                _near[1] = false;
                _armStart[1] = 0;
                _matched[1] = InputAction.None;
                continue;
            }
            float distance = hand == 0 ? s.LeftDist : s.RightDist;
            bool tracked = s.HmdValid && float.IsFinite(distance);
            bool wasNear = _near[hand];
            bool inZone = tracked && distance <= (wasNear ? ExitM : EnterM);
            long now = _clock();
            if (!inZone) _armStart[hand] = 0;
            else if (!wasNear && _armStart[hand] == 0) _armStart[hand] = now;
            bool near = inZone && (wasNear || now - _armStart[hand] >= DebounceMs);
            _near[hand] = near;
            bool trigger = hand == 0 ? s.LeftTrigger || s.LeftTriggerAxis > .5f : s.RightTrigger || s.RightTriggerAxis > .5f;
            bool grip = hand == 0 ? s.LeftGrip : s.RightGrip;
            bool stick = hand == 0 ? s.LeftStick : s.RightStick;
            string? channel = null;
            var matched = near ? Match(hand == 0 ? "left" : "right", trigger, grip, stick, out channel) : InputAction.None;
            if (matched == InputAction.Temporary && channel != null) temporary ??= channel;
            if (matched != _matched[hand])
            {
                // 必须先提交状态再触发事件：若事件订阅方（如切频触发 SessionController.Changed）
                // 同步重入 Update(raw)，旧代码会把 _matched[hand] 留在 None 导致无限递归 StackOverflow。
                _matched[hand] = matched;
                if (matched is InputAction.Next or InputAction.Previous)
                {
                    int dir = matched == InputAction.Next ? 1 : -1;
                    if (hand == 0) switch1 = dir; else switch2 = dir;
                }
            }
        }
        TransmitHeld = _matched[0] == InputAction.Ptt || _matched[1] == InputAction.Ptt;
        HitFunction = temporary != null ? "临时频道"
            : TransmitHeld ? "发射"
            : _matched[0] is InputAction.Next or InputAction.Previous ? FunctionName(_matched[0])
            : _matched[1] is InputAction.Next or InputAction.Previous ? FunctionName(_matched[1])
            : "无";

        bool tempChanged = temporary != _temporary;
        if (tempChanged) _temporary = temporary;

        // 所有内部状态全部提交完成后再派发事件，确保订阅方无论是否同步重入都不会看到半更新状态。
        if (switch1 != 0) Switch?.Invoke(switch1);
        if (switch2 != 0) Switch?.Invoke(switch2);
        if (tempChanged) TemporaryChanged?.Invoke(temporary);
    }

    static int ButtonCount(InputBinding b) => (b.Trigger ? 1 : 0) + (b.Grip ? 1 : 0) + (b.Stick ? 1 : 0);

    InputAction Match(string hand, bool trigger, bool grip, bool stick, out string? channel)
    {
        channel = null;
        // 按键数量更多（更具体）的绑定优先，保证「仅抬手触发 PTT（0 按键）」不会遮蔽同手的切台/组合键；
        // 按键数量相同时保持原冲突优先级：临时频道 > 发射 > 切换。
        var binding = Bindings?
            .Where(b => b.Valid && b.Hand == hand && (!b.Trigger || trigger) && (!b.Grip || grip) && (!b.Stick || stick))
            .OrderByDescending(ButtonCount)
            .ThenBy(b => b.Func switch { "temporary" => 0, "ptt" => 1, _ => 2 })
            .FirstOrDefault();
        if (binding == null) return InputAction.None;
        channel = binding.ChannelId;
        return binding.Func switch
        {
            "ptt" => InputAction.Ptt,
            "next" => InputAction.Next,
            "previous" => InputAction.Previous,
            "temporary" => InputAction.Temporary,
            _ => InputAction.None,
        };
    }

    static string FunctionName(InputAction action) => action switch
    {
        InputAction.Next => "向前循环切换",
        InputAction.Previous => "向后循环切换",
        InputAction.Ptt => "发射",
        InputAction.Temporary => "临时频道",
        _ => "无",
    };

    void SetTemporary(string? channel)
    {
        if (channel == _temporary) return;
        _temporary = channel;
        TemporaryChanged?.Invoke(channel);
    }
}
