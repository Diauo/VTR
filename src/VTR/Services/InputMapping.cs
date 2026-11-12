namespace VTR.Services;

public enum InputAction { None, Ptt, Next, Previous, Temporary }

public sealed record InputBinding
{
    [System.Text.Json.Serialization.JsonPropertyName("func")] public string Func { get; init; } = "ptt";
    [System.Text.Json.Serialization.JsonPropertyName("hand")] public string Hand { get; init; } = "";
    [System.Text.Json.Serialization.JsonPropertyName("trigger")] public bool Trigger { get; init; }
    [System.Text.Json.Serialization.JsonPropertyName("grip")] public bool Grip { get; init; }
    [System.Text.Json.Serialization.JsonPropertyName("channel_id")] public string? ChannelId { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public bool Valid => Hand is "left" or "right" &&
        Func is "ptt" or "next" or "previous" or "temporary" && (Func != "temporary" || !string.IsNullOrWhiteSpace(ChannelId));
}

// Each hand matches one exact combination. A switch requires a fresh press inside the zone.
public sealed class InputMapping(Func<long>? clock = null)
{
    private readonly Func<long> _clock = clock ?? (() => Environment.TickCount64);
    public bool LeftEnabled { get; set; } = true;
    public bool RightEnabled { get; set; } = true;
    public InputAction[] Actions { get; set; } = { InputAction.None, InputAction.Ptt, InputAction.Next, InputAction.None };
    public InputBinding[]? Bindings { get; init; }
    public string? TemporaryChannel { get; private set; }
    public event Action<string?>? TemporaryChanged;
    private readonly bool[] _near = new bool[2];
    private readonly int[] _previous = new int[2];
    private readonly long[] _pressedAt = new long[2];
    public string Status { get; private set; } = "等待手柄";
    public event Action<int>? Switch;
    public void Reset() { SetTemporary(null); Array.Clear(_near); Array.Clear(_previous); Array.Clear(_pressedAt); }
    public VrSnapshot Evaluate(VrSnapshot s, double enter, double exit, bool transmitting)
    {
        bool[] ptt = new bool[2];
        string? temporary = null;
        for (int hand = 0; hand < 2; hand++)
        {
            float distance = hand == 0 ? s.LeftDist : s.RightDist;
            bool enabled = hand == 0 ? LeftEnabled : RightEnabled;
            bool wasNear = _near[hand];
            bool near = enabled && s.HmdValid && float.IsFinite(distance) && distance <= (wasNear ? exit : enter);
            bool trigger = hand == 0 ? s.LeftTrigger || s.LeftTriggerAxis > .5f : s.RightTrigger || s.RightTriggerAxis > .5f;
            bool grip = hand == 0 ? s.LeftGrip : s.RightGrip;
            int combo = (trigger ? 1 : 0) + (grip ? 2 : 0);
            var binding = Bindings?.FirstOrDefault(b => b.Valid && b.Hand == (hand == 0 ? "left" : "right") && b.Trigger == trigger && b.Grip == grip);
            var action = Bindings == null ? Actions.ElementAtOrDefault(combo) : binding?.Func switch
            { "ptt" => InputAction.Ptt, "next" => InputAction.Next, "previous" => InputAction.Previous, "temporary" => InputAction.Temporary, _ => InputAction.None };
            long now = _clock();
            if (!near || !wasNear || combo != _previous[hand]) _pressedAt[hand] = near && wasNear && _previous[hand] == 0 && combo != 0 ? now : 0;
            // Brief disambiguation allows trigger + grip to suppress a single button action.
            if (near && _pressedAt[hand] > 0 && now - _pressedAt[hand] >= 90 && action is InputAction.Next or InputAction.Previous)
            {
                _pressedAt[hand] = 0;
                if (!transmitting) Switch?.Invoke(action == InputAction.Next ? 1 : -1);
            }
            if (near && action == InputAction.Temporary && !transmitting && now - _pressedAt[hand] >= 90) temporary = binding?.ChannelId;
            ptt[hand] = near && action == InputAction.Ptt && (combo == 0 || now - _pressedAt[hand] >= 90);
            if (near) Status = $"{(hand == 0 ? "左手" : "右手")} · {new[] { "无按键", "扳机", "抓握", "扳机 + 抓握" }[combo]} → {action}";
            _near[hand] = near; _previous[hand] = combo;
        }
        SetTemporary(temporary);
        return s with { LeftDist = ptt[0] ? s.LeftDist : float.NaN, RightDist = ptt[1] ? s.RightDist : float.NaN };
    }
    void SetTemporary(string? channel)
    {
        if (channel == TemporaryChannel) return;
        TemporaryChannel = channel; TemporaryChanged?.Invoke(channel);
    }
}
