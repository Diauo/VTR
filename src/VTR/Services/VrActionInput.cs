using System.Runtime.InteropServices;
using Valve.VR;
using VTR.UI;

namespace VTR.Services;

/// <summary>
/// SteamVR 动作层（IVRInput）：读手柄按键的现行方式。
///
/// 为什么不用 GetControllerStateWithPose：OpenVR 头文件明确标它
/// "deprecated in favor of the new IVRInput system"，且原始位掩码
/// （1&lt;&lt;2 握持、1&lt;&lt;33 扳机）在新 controller profile 下不再可靠。
///
/// 为什么扳机/握持都按 vector1 处理：实测 pico_controller（Quest 3 走 Steam Link）
/// 的 input_source 是
///     /input/trigger  type=trigger  click=None  value=True
///     /input/grip     type=trigger  click=None  value=True
/// ——它根本没有 click 输入。绑 boolean 动作到 click 上会被 SteamVR 静默忽略，
/// 这就是「按了键程序不知道」的直接原因。只有 Vive/WMR 的握持是真正的 button，
/// 所以单独留了 GripPressed boolean 动作给它们。
///
/// 生命周期约束：本类只能在 VrInputService 的 VR 线程上创建/使用/释放——
/// IVRInput 句柄跟着 VR_Init 的会话走，跨线程调用会读到失效的 FnTable。
/// </summary>
internal sealed class VrActionInput
{
    const string SetPath = "/actions/radio";

    // 模拟量（扳机/有行程的握持）
    const string ActionTriggerLeft = "/actions/radio/in/TriggerLeft";
    const string ActionTriggerRight = "/actions/radio/in/TriggerRight";
    const string ActionGripLeft = "/actions/radio/in/GripLeft";
    const string ActionGripRight = "/actions/radio/in/GripRight";
    // 纯按钮（Vive / WMR 的握持）
    const string ActionGripLeftPressed = "/actions/radio/in/GripLeftPressed";
    const string ActionGripRightPressed = "/actions/radio/in/GripRightPressed";
    // 摇杆按下与二维摇杆轴（用于手背 UI 滚动）
    const string ActionStickLeft = "/actions/radio/in/StickPressLeft";
    const string ActionStickRight = "/actions/radio/in/StickPressRight";
    const string ActionStickAxisLeft = "/actions/radio/in/StickAxisLeft";
    const string ActionStickAxisRight = "/actions/radio/in/StickAxisRight";

    const float TriggerPressThreshold = 0.55f;
    const float GripPressThreshold = 0.35f;

    static readonly uint ActiveSetSize = (uint)Marshal.SizeOf<VRActiveActionSet_t>();
    static readonly uint DigitalDataSize = (uint)Marshal.SizeOf<InputDigitalActionData_t>();
    static readonly uint AnalogDataSize = (uint)Marshal.SizeOf<InputAnalogActionData_t>();

    readonly CVRInput _input;
    readonly ulong _triggerLeft, _triggerRight, _gripLeft, _gripRight;
    readonly ulong _gripLeftPressed, _gripRightPressed;
    readonly ulong _stickLeft, _stickRight;
    readonly ulong _stickAxisLeft, _stickAxisRight;
    readonly VRActiveActionSet_t[] _active;
    EVRInputError _lastUpdateError = EVRInputError.None;
    volatile string _error = "";

    public bool Ready { get; private set; }
    /// <summary>动作层是否已成功绑定至少一只手的摇杆二维轴（已绑定时无需回退 legacy GetControllerStateWithPose）。</summary>
    public bool HasStickAxis => _stickAxisLeft != 0 || _stickAxisRight != 0;
    /// <summary>运行期失败原因（已去重）。空串表示正常。</summary>
    public string Error => _error;
    /// <summary>是否有动作收到过非零值，用于区分「绑错」与「没按」。</summary>
    public bool AnyInputSeen { get; private set; }

    VrActionInput(CVRInput input, ulong set,
        ulong tl, ulong tr, ulong gl, ulong gr, ulong glp, ulong grp,
        ulong sl, ulong sr, ulong sal, ulong sar)
    {
        _input = input;
        _triggerLeft = tl; _triggerRight = tr; _gripLeft = gl; _gripRight = gr;
        _gripLeftPressed = glp; _gripRightPressed = grp;
        _stickLeft = sl; _stickRight = sr;
        _stickAxisLeft = sal; _stickAxisRight = sar;
        _active = new[]
        {
            new VRActiveActionSet_t
            {
                ulActionSet = set,
                ulRestrictedToDevice = OpenVR.k_ulInvalidInputValueHandle,
                nPriority = 0,
            }
        };
    }

    /// <summary>
    /// 建立动作层。manifestPath 必须指向随包发布的 action_manifest.json 绝对路径。
    /// 只有「动作集 + 扳机」是必需的；握持动作缺失只降级不失败（例如只有扳机的设备）。
    /// </summary>
    public static VrActionInput? TryCreate(string manifestPath, out string error)
    {
        error = "";
        try
        {
            var input = OpenVR.Input;
            if (input is null) { error = "SteamVR 未提供 IVRInput 接口"; return null; }
            if (!File.Exists(manifestPath)) { error = $"找不到动作清单 {manifestPath}"; return null; }

            var manifestError = input.SetActionManifestPath(manifestPath);
            if (manifestError != EVRInputError.None)
            {
                error = "动作清单被拒绝: " + manifestError;
                return null;
            }

            ulong set = 0;
            var e = input.GetActionSetHandle(SetPath, ref set);
            if (e != EVRInputError.None || set == 0) { error = $"取动作集失败: {e}"; return null; }

            ulong tl = 0, tr = 0;
            if (!Handle(input, ActionTriggerLeft, ref tl, out error)) return null;
            if (!Handle(input, ActionTriggerRight, ref tr, out error)) return null;

            // 握持/按钮动作允许缺失：拿不到就当「该设备没有这个输入」。
            ulong gl = 0, gr = 0, glp = 0, grp = 0, sl = 0, sr = 0, sal = 0, sar = 0;
            Optional(input, ActionGripLeft, ref gl);
            Optional(input, ActionGripRight, ref gr);
            Optional(input, ActionGripLeftPressed, ref glp);
            Optional(input, ActionGripRightPressed, ref grp);
            Optional(input, ActionStickLeft, ref sl);
            Optional(input, ActionStickRight, ref sr);
            Optional(input, ActionStickAxisLeft, ref sal);
            Optional(input, ActionStickAxisRight, ref sar);

            return new VrActionInput(input, set, tl, tr, gl, gr, glp, grp, sl, sr, sal, sar) { Ready = true };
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

    static void Optional(CVRInput input, string name, ref ulong handle)
    {
        try { if (input.GetActionHandle(name, ref handle) != EVRInputError.None) handle = 0; }
        catch { handle = 0; }
    }

    /// <summary>每次采样前必须调用，否则动作状态不刷新（SteamVR 要求每次读取前更新）。</summary>
    public bool UpdateState()
    {
        if (!Ready) return false;
        try
        {
            var e = _input.UpdateActionState(_active, ActiveSetSize);
            if (e == EVRInputError.None) { _lastUpdateError = EVRInputError.None; ClearError(); return true; }
            // NoActiveActionSet 在 SteamVR 退出/切场景时是常态，不算硬故障。
            if (e != EVRInputError.NoActiveActionSet && e != _lastUpdateError)
            {
                _lastUpdateError = e;
                SetError("更新动作状态失败: " + e);
            }
            return false;
        }
        catch (Exception ex) { _lastUpdateError = EVRInputError.None; SetError("更新动作状态异常: " + ex.Message); return false; }
    }

    /// <summary>
    /// 读取双手按键。bActive=false 表示该动作当前没有绑定来源（或设备不在），
    /// 必须当作「没按下」，不能沿用上一帧——否则 PTT 会粘住。
    /// </summary>
    public Hands Read()
    {
        float tlv = Analog(_triggerLeft);
        float trv = Analog(_triggerRight);
        float glv = Analog(_gripLeft);
        float grv = Analog(_gripRight);

        // 纯按钮握持：只有值的设备这里是 false，靠上面的行程判定。
        bool glp = Digital(_gripLeftPressed);
        bool grp = Digital(_gripRightPressed);
        // 摇杆按下是纯 boolean：pico 的 /input/joystick 只有 click 没有 value。
        bool sl = Digital(_stickLeft);
        bool sr = Digital(_stickRight);
        float sly = AnalogY(_stickAxisLeft);
        float sry = AnalogY(_stickAxisRight);

        bool tl = tlv >= TriggerPressThreshold;
        bool tr = trv >= TriggerPressThreshold;
        bool gl = glv >= GripPressThreshold || glp;
        bool gr = grv >= GripPressThreshold || grp;

        if (tl || tr || gl || gr || sl || sr || tlv > 0.05f || trv > 0.05f || glv > 0.05f || grv > 0.05f)
            AnyInputSeen = true;

        return new Hands(tl, tr, gl, gr, tlv, trv, sl, sr, sly, sry);
    }

    bool Digital(ulong action)
    {
        if (action == 0) return false;
        var data = new InputDigitalActionData_t();
        var e = _input.GetDigitalActionData(action, ref data,
            DigitalDataSize, OpenVR.k_ulInvalidInputValueHandle);
        if (e != EVRInputError.None) return false;
        return data.bActive && data.bState;
    }

    float Analog(ulong action)
    {
        if (action == 0) return 0f;
        var data = new InputAnalogActionData_t();
        var e = _input.GetAnalogActionData(action, ref data,
            AnalogDataSize, OpenVR.k_ulInvalidInputValueHandle);
        if (e != EVRInputError.None) return 0f;
        return data.bActive ? data.x : 0f;
    }

    float AnalogY(ulong action)
    {
        if (action == 0) return 0f;
        var data = new InputAnalogActionData_t();
        var e = _input.GetAnalogActionData(action, ref data,
            AnalogDataSize, OpenVR.k_ulInvalidInputValueHandle);
        if (e != EVRInputError.None) return 0f;
        return data.bActive ? data.y : 0f;
    }

    void SetError(string message)
    {
        if (_error == message) return;
        _error = message;
        Log.Warn("VR 动作层: " + message);
    }

    void ClearError()
    {
        if (_error.Length == 0) return;
        _error = "";
    }

    public readonly record struct Hands(
        bool TriggerLeft, bool TriggerRight, bool GripLeft, bool GripRight,
        float TriggerLeftValue, float TriggerRightValue,
        bool StickLeft = false, bool StickRight = false,
        float StickLeftY = 0f, float StickRightY = 0f);
}
