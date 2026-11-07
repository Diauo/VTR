using VTR.Config;
using VTR.Services;
using VTR.UI;

namespace VTR;

public sealed class InputDialog : SurfaceForm
{
    private readonly AppConfig _cfg;
    private readonly Func<VrSnapshot> _sample;
    private readonly ComboBox[] _actions = Enumerable.Range(0, 4).Select(_ => new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList }).ToArray();
    private readonly ComboBox _feedback = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly CheckBox _left = new() { Text = "左手" }, _right = new() { Text = "右手" };
    private readonly NumericUpDown _enter = new() { Minimum = 5, Maximum = 100 }, _exit = new() { Minimum = 7, Maximum = 150 }, _debounce = new() { Minimum = 0, Maximum = 500, Increment = 10 };
    private readonly FlatButton[] _presets = { new("经典对讲"), new("战术电台 · 推荐"), new("双频道") };
    private readonly FlatButton _save = new("应用并保存") { Primary = true }, _cancel = new("取消");
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 100 };
    public InputDialog(AppConfig cfg, Func<VrSnapshot> sample) : base("VR 输入配置 · PTT 与手柄按键映射", 720, 650)
    {
        _cfg = cfg; _sample = sample;
        for (int i = 0; i < 4; i++) { _actions[i].Items.AddRange(new object[] { "无动作", "PTT 发射（按住）", "下一发射频道（按下）", "上一发射频道（按下）" }); _actions[i].SelectedIndex = Math.Clamp(cfg.Mapping[i], 0, 3); }
        _feedback.Items.AddRange(new object[] { "关闭", "提示音", "播报简称", "播报完整频道名", "提示音 + 简称" }); _feedback.SelectedIndex = cfg.Feedback;
        _left.Checked = cfg.LeftHand; _right.Checked = cfg.RightHand;
        _enter.Value = Math.Clamp((decimal)cfg.OnM * 100, 5, 100); _exit.Value = Math.Clamp((decimal)cfg.OffM * 100, 7, 150); _debounce.Value = Math.Clamp(cfg.DebounceMs, 0, 500);
        Controls.AddRange(_actions); Controls.AddRange(_presets); Controls.AddRange(new Control[] { _left, _right, _enter, _exit, _debounce, _feedback, _save, _cancel });
        foreach (Control c in Controls) { c.BackColor = Theme.PanelAlt; c.ForeColor = Theme.Text; c.Font = Theme.Body; }
        for (int i = 0; i < 3; i++) { int preset = i; _presets[i].Click += (_, _) => { int[] values = preset switch { 0 => new[] { 1, 0, 0, 0 }, 1 => new[] { 0, 1, 2, 0 }, _ => new[] { 0, 1, 2, 3 } }; for (int j = 0; j < 4; j++) _actions[j].SelectedIndex = values[j]; }; }
        _cancel.Click += (_, _) => Close();
        _save.Click += (_, _) =>
        {
            if (_exit.Value <= _enter.Value) { StatusText = "退出距离必须大于进入距离"; Invalidate(); return; }
            cfg.Mapping = _actions.Select(c => c.SelectedIndex).ToArray(); cfg.MappingEnabled = true;
            cfg.LeftHand = _left.Checked; cfg.RightHand = _right.Checked; cfg.Feedback = _feedback.SelectedIndex;
            cfg.OnM = (double)_enter.Value / 100; cfg.OffM = (double)_exit.Value / 100; cfg.DebounceMs = (int)_debounce.Value;
            cfg.Save(); DialogResult = DialogResult.OK; Close();
        };
        _timer.Tick += (_, _) => Invalidate(); Shown += (_, _) => _timer.Start(); LayoutSurface();
    }
    protected override void LayoutSurface()
    {
        for (int i = 0; i < 3; i++) Place(_presets[i], 24 + i * 226, 76, 216, 42);
        for (int i = 0; i < 4; i++) Place(_actions[i], 310, 154 + i * 44, 382, 34);
        Place(_left, 180, 346, 100, 32); Place(_right, 300, 346, 100, 32);
        Place(_enter, 180, 394, 110, 34); Place(_exit, 470, 394, 110, 34); Place(_debounce, 180, 440, 110, 34);
        Place(_feedback, 470, 440, 222, 34);
        Place(_cancel, 428, 588, 108, 40); Place(_save, 548, 588, 144, 40);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e); var g = e.Graphics;
        string[] combos = { "靠近头显 + 无按键", "靠近头显 + 扳机", "靠近头显 + 抓握", "靠近头显 + 扳机 + 抓握" };
        for (int i = 0; i < 4; i++) Label(g, combos[i], 24, 160 + i * 44, 280);
        Label(g, "启用手柄", 24, 354); Label(g, "进入距离 / cm", 24, 400); Label(g, "退出距离 / cm", 320, 400);
        Label(g, "去抖时间 / ms", 24, 446); Label(g, "频道切换反馈", 320, 446);
        var s = _sample();
        string Hand(float d, bool t, bool grip) => float.IsFinite(d) ? $"{d * 100:0}cm · 扳机 {(t ? "按下" : "松开")} · 抓握 {(grip ? "按下" : "松开")}" : "未追踪";
        Label(g, "实时测试（只读，不发射） · " + (s.HmdValid ? "HMD 已连接" : "HMD 未追踪"), 24, 496, 668);
        Label(g, "左 " + Hand(s.LeftDist, s.LeftTrigger || s.LeftTriggerAxis > .5f, s.LeftGrip) + " / 右 " + Hand(s.RightDist, s.RightTrigger || s.RightTriggerAxis > .5f, s.RightGrip), 24, 526, 668);
        Label(g, StatusText.Length > 0 ? StatusText : "组合键精确匹配；发射中禁止换台；切换需在激活区内重新按键。", 24, 558, 668);
    }
    protected override void Dispose(bool disposing) { if (disposing) _timer.Dispose(); base.Dispose(disposing); }
}
