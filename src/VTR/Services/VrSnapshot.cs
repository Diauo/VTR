namespace VTR.Services;

/// <summary>一次 VR 采样的快照。距离单位为米，NaN 表示该设备当前无有效姿态。</summary>
public readonly record struct VrSnapshot(
    bool HmdValid,
    float LeftDist,
    float RightDist,
    bool LeftTrigger,
    bool RightTrigger,
    bool LeftGrip,
    bool RightGrip,
    float LeftTriggerAxis,
    float RightTriggerAxis,
    string Status,
    bool LeftStick = false,
    bool RightStick = false)
{
    public bool AnyHandValid =>
        float.IsFinite(LeftDist) || float.IsFinite(RightDist);

    public float MinDist
    {
        get
        {
            float a = !float.IsFinite(LeftDist) ? float.MaxValue : LeftDist;
            float b = !float.IsFinite(RightDist) ? float.MaxValue : RightDist;
            return Math.Min(a, b);
        }
    }
}

