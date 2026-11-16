using System.Runtime.InteropServices;
using Valve.VR;
using VTR.UI;

namespace VTR.Services;

/// <summary>
/// SteamVR 动作层（IVRInput）：读手柄按键的现行方式。
///
/// 为什么不继续用 GetControllerStateWithPose：OpenVR 头文件把它标为
/// "deprecated in favor of the new IVRInput system"。legacy 路径读的是原始按钮位掩码
/// （1&lt;&lt;2 握持、1&lt;&lt;33 扳机），而 SteamVR 现在只保证按键映射到「动作」上——
/// Quest/PICO 这类设备走 oculus_touch / pico_controller profile 时，原始位不再可靠。
/// 症状正是本项目实测到的：距离（位姿）正常，扳机/握持永远为 0。
///
/// OVR Advanced Settings 用的就是这条路：action_manifest.json + 每设备默认绑定
/// + SetActionManifestPath + UpdateActionState + GetDigitalActionData。
///
/// 生命周期约束：本类只能在 VrInputService 的 VR 线程上创建/使用/释放——
/// IVRInput 的句柄跟着 VR_Init 的会话走，跨线程调用会读到已失效的 FnTable。
/// </summary>
internal sealed class VrActionInput
{
    const string SetPath = "/actions/radio";
    const string ActionTriggerLeft = "/actions/radio/in/TriggerLeft";
    const string ActionTriggerRight = "/actions/radio/in/TriggerRight";
    const string ActionGripLeft = "/actions/radio/in/GripLeft";
    const string ActionGripRight = "/actions/radio/in/GripRight";
    const string ActionTriggerLeftValue = "/actions/radio/in/TriggerLeftValue";
    const string ActionTriggerRightValue = "/actions/radio/in/TriggerRightValue";
    const string ActionGripLeftValue = "/actions/radio/in/GripLeftValue";
    const string ActionGripRightValue = "/actions/radio/in/GripRightValue";

    // 这些阈值在 SteamVR 绑定界面里被用户改动后依然成立：动作本身是语义化的。
    const float AnalogPressThreshold = 0.55f;   // 扳机行程当作按下的门槛
    const float GripPressThreshold = 0.35f;     // 握持行程当作按下的门槛（比扳机早触发更顺手）

    readonly CVRInput _input;
    readonly ulong _set;
    readonly ulong _triggerLeft, _triggerRight, _gripLeft, _gripRight;
    readonly ulong _triggerLeftValue, _triggerRightValue, _gripLeftValue, _gripRightValue;
    readonly VRActiveActionSet_t[] _active;
    readonly int _setSize = Marshal.SizeOf<VRActiveActionSet_t>();

    public bool Ready { get; private set; }
    /// <summary>失败原因（已去重，可直接展示）。空串表示没有故障。</summary>
    public string Error { get; private set; } = "";
    /// <summary>动作清单是否被 SteamVR 接受；false 时调用方应回落到 legacy 读取。</summary>
    public bool ManifestAccepted { get; private set; }

    VrActionInput(CVRInput input, ulong set, ulong tl, ulong tr, ulong gl, ulong gr,
        ulong tlv, ulong trv, ulong glv, ulong grv)
    {
        _input = input;
        _set = set;
        _triggerLeft = tl; _triggerRight = tr; _gripLeft = gl; _gripRight = gr;
        _triggerLeftValue = tlv; _triggerRightValue = trv;
        _gripLeftValue = glv; _gripRightValue = grv;
        _active = new[] { new VRActiveActionSet_t { ulActionSet = set, ulRestrictedToDevice = OpenVR.k_ulInvalidInputValueHandle, nPriority = 0 } };
    }

    /// <summary>
    /// 建立动作层。manifestPath 必须指向随包发布的 action_manifest.json 绝对路径。
    /// 任一步失败都返回 null 并把原因写进 error，调用方回落 legacy（而不是整块失效）。
    /// </summary>
    public static VrActionInput? TryCreate(string manifestPath, out string error)
    {
        error = "";
        try
        {
            var input = OpenVR.Input;
            if (input is null) { error = "SteamVR 未提供 IVRInput 接口"; return null; }

            if (!File.Exists(manifestPath))
            {
                error = $"找不到动作清单 {manifestPath}";
                return null;
            }

            var manifestError = input.SetActionManifestPath(manifestPath);
            if (manifestError != EVRInputError.None)
            {
                // MismatchedActionManifest = Steam 合作伙伴后台另有一份清单，会覆盖本地；
                // 对非上架应用不会发生，但如实报告，别假装成功。
                error = "动作清单被拒绝: " + manifestError;
                return null;
            }

            ulong set = 0;
            var e = input.GetActionSetHandle(SetPath, ref set);
            if (e != EVRInputError.None || set == 0) { error = $"取动作集失败: {e}"; return null; }

            ulong tl = 0, tr = 0, gl = 0, gr = 0, tlv = 0, trv = 0, glv = 0, grv = 0;
            if (!Handle(input, ActionTriggerLeft, ref tl, out error)) return null;
            if (!Handle(input, ActionTriggerRight, ref tr, out error)) return null;
            if (!Handle(input, ActionGripLeft, ref gl, out error)) return null;
            if (!Handle(input, ActionGripRight, ref gr, out error)) return null;
            if (!Handle(input, ActionTriggerLeftValue, ref tlv, out error)) return null;
            if (!Handle(input, ActionTriggerRightValue, ref trv, out error)) return null;
            if (!Handle(input, ActionGripLeftValue, ref glv, out error)) return null;
            if (!Handle(input, ActionGripRightValue, ref grv, out error)) return null;

            return new VrActionInput(input, set, tl, tr, gl, gr, tlv, trv, glv, grv)
            { Ready = true, ManifestAccepted = true };
        }
        catch (Exception ex)
        {
            error = "动作层初始化异常: " + ex.Message;
            return null;
        }
    }

    static bool Handle(CVRInput input, string name, ref ulong handle, out string error)
    {
        error = "";
        var e = input.GetActionHandle(name, ref handle);
        if (e != EVRInputError.None || handle == 0)
        {
            error = $"取动作句柄失败 {name}: {e}";
            return false;
        }
        return true;
    }

    /// <summary>每次采样前必须调用，否则动作状态不刷新（SteamVR 要求每帧一次）。</summary>
    public bool UpdateState()
    {
        if (!Ready) return false;
        try
        {
            var e = _input.UpdateActionState(_active, (uint)_setSize);
            if (e != EVRInputError.None)
            {
                // NoActiveActionSet 在 SteamVR 正在退出/切换场景应用时是常态，不算硬故障。
                if (e != EVRInputError.NoActiveActionSet) SetError("更新动作状态失败: " + e);
                return e == EVRInputError.NoActiveActionSet;
            }
            ClearError();
            return true;
        }
        catch (Exception ex) { SetError("更新动作状态异常: " + ex.Message); return false; }
    }

    /// <summary>
    /// 读取双手按键。bActive=false 表示该动作当前没有绑定来源（或设备不在），
    /// 这时必须当作「没按下」，不能沿用上一帧。
    /// </summary>
    public Hands Read()
    {
        bool tl = Digital(_triggerLeft);
        bool tr = Digital(_triggerRight);
        bool gl = Digital(_gripLeft);
        bool gr = Digital(_gripRight);

        float tlv = Analog(_triggerLeftValue);
        float trv = Analog(_triggerRightValue);
        float glv = Analog(_gripLeftValue);
        float grv = Analog(_gripRightValue);

        // 行程越过门槛同样算按下：部分设备 click 位不随行程更新，
        // 两个来源取或，才不会出现「按住扳机没反应」。
        tl |= tlv >= AnalogPressThreshold;
        tr |= trv >= AnalogPressThreshold;
        gl |= glv >= GripPressThreshold;
        gr |= grv >= GripPressThreshold;

        return new Hands(tl, tr, gl, gr, tlv, trv);
    }

    bool Digital(ulong action)
    {
        if (action == 0) return false;
        var data = new InputDigitalActionData_t();
        var e = _input.GetDigitalActionData(action, ref data,
            (uint)Marshal.SizeOf<InputDigitalActionData_t>(), OpenVR.k_ulInvalidInputValueHandle);
        if (e != EVRInputError.None) return false;
        return data.bActive && data.bState;
    }

    float Analog(ulong action)
    {
        if (action == 0) return 0f;
        var data = new InputAnalogActionData_t();
        var e = _input.GetAnalogActionData(action, ref data,
            (uint)Marshal.SizeOf<InputAnalogActionData_t>(), OpenVR.k_ulInvalidInputValueHandle);
        if (e != EVRInputError.None) return 0f;
        return data.bActive ? data.x : 0f;
    }

    void SetError(string message)
    {
        if (Error == message) return;
        Error = message;
        Log.Warn("VR 动作层: " + message);
    }

    void ClearError()
    {
        if (Error.Length == 0) return;
        Error = "";
    }

    public readonly record struct Hands(
        bool TriggerLeft, bool TriggerRight, bool GripLeft, bool GripRight,
        float TriggerLeftValue, float TriggerRightValue);
}
