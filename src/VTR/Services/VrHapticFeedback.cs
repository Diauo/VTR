using System.Collections.Concurrent;
using Valve.VR;
using VTR.Config;

namespace VTR.Services;

public enum VrHapticEvent
{
    WakeHud,
    SwitchChannel,
    PttPress,
    PttRelease,
}

public enum VrHandTarget
{
    Dominant,
    Left,
    Right,
    Both,
}

/// <summary>
/// 轻量手柄触觉反馈调度器：
/// 由 UI 线程或 VR 线程入队，统一在 vtr-vr 线程内通过 CVRSystem.TriggerHapticPulse 发送脉冲，
/// 保证所有 OpenVR 调用严格单线程执行且支持开关与脉冲时长外置配置。
/// </summary>
public sealed class VrHapticFeedback
{
    private readonly ConcurrentQueue<(VrHapticEvent Kind, VrHandTarget Target)> _queue = new();
    private long _lastWakeTickMs;

    public void Enqueue(VrHapticEvent kind, VrHandTarget target = VrHandTarget.Dominant)
    {
        if (kind == VrHapticEvent.WakeHud)
        {
            long now = Environment.TickCount64;
            if (now - Volatile.Read(ref _lastWakeTickMs) < 180) return;
            Volatile.Write(ref _lastWakeTickMs, now);
        }
        // 避免 SteamVR 断连期间积压过旧事件
        while (_queue.Count > 16) _queue.TryDequeue(out _);
        _queue.Enqueue((kind, target));
    }

    public void Clear()
    {
        while (_queue.TryDequeue(out _)) { }
    }

    /// <summary>只能在 vtr-vr 线程调用。</summary>
    public void Flush(CVRSystem sys, uint leftIndex, uint rightIndex, string dominantHand, VrOverlayConfig.HapticSettings cfg)
    {
        if (!cfg.Enabled)
        {
            Clear();
            return;
        }

        while (_queue.TryDequeue(out var item))
        {
            ushort durationUs = item.Kind switch
            {
                VrHapticEvent.WakeHud => cfg.WakeUs,
                VrHapticEvent.SwitchChannel => cfg.SwitchUs,
                VrHapticEvent.PttPress => cfg.PttPressUs,
                VrHapticEvent.PttRelease => cfg.PttReleaseUs,
                _ => 0,
            };
            if (durationUs == 0) continue;

            uint primary = ResolveDevice(item.Target, dominantHand, leftIndex, rightIndex, out uint secondary);
            TriggerSafe(sys, primary, durationUs);
            if (secondary != OpenVR.k_unTrackedDeviceIndexInvalid && secondary != primary)
                TriggerSafe(sys, secondary, durationUs);
        }
    }

    private static uint ResolveDevice(VrHandTarget target, string dominantHand, uint leftIndex, uint rightIndex, out uint secondary)
    {
        secondary = OpenVR.k_unTrackedDeviceIndexInvalid;
        switch (target)
        {
            case VrHandTarget.Left:
                return leftIndex;
            case VrHandTarget.Right:
                return rightIndex;
            case VrHandTarget.Both:
                secondary = rightIndex;
                return leftIndex;
            default:
                if (dominantHand == "left") return ValidOrFallback(leftIndex, rightIndex);
                if (dominantHand == "right") return ValidOrFallback(rightIndex, leftIndex);
                // auto/any 优先触发可用手柄（若双手都在则轻震双手或优先左手）
                secondary = rightIndex;
                return leftIndex;
        }
    }

    private static uint ValidOrFallback(uint preferred, uint fallback) =>
        IsValidDevice(preferred) ? preferred : fallback;

    private static bool IsValidDevice(uint idx) =>
        idx > 0 && idx < OpenVR.k_unMaxTrackedDeviceCount && idx != OpenVR.k_unTrackedDeviceIndexInvalid;

    private static void TriggerSafe(CVRSystem sys, uint deviceIndex, ushort durationUs)
    {
        if (!IsValidDevice(deviceIndex)) return;
        try
        {
            sys.TriggerHapticPulse(deviceIndex, 0, Math.Min(durationUs, (ushort)3999));
        }
        catch { /* 触觉调用失败不应中断追踪循环 */ }
    }
}
