using System.Diagnostics;
using System.Drawing.Drawing2D;
using VTR.Config;
using VTR.Services;
using VTR.UI;

namespace VTR;

/// <summary>设置：设备、PTT、SteamVR、BGM 缓存。全部自绘，点击循环切换。</summary>
public sealed class SettingsDialog : Form
{
    private readonly AppConfig _cfg;
    private readonly AudioService _audio;
    private readonly PttController _ptt;
    private readonly VrInputService _vr;
    private readonly BgmService _bgm;

    private readonly List<OptionRow> _rows = new();
    private readonly FlatButton _close = new("完成");
    private readonly string[] _inputs;
    private readonly string[] _outputs;
    private string _status = "";

    public SettingsDialog(AppConfig cfg, AudioService audio, PttController ptt, VrInputService vr, BgmService bgm)
    {
        _cfg = cfg; _audio = audio; _ptt = ptt; _vr = vr; _bgm = bgm;
        _inputs = new[] { "系统默认" }.Concat(AudioService.InputDevices()).ToArray();
        _outputs = new[] { "系统默认" }.Concat(AudioService.OutputDevices()).ToArray();

        AutoScaleMode = AutoScaleMode.None;
        Theme.Init(DeviceDpi);
        FormBorderStyle = FormBorderStyle.None;
        ClientSize = new Size(Theme.Px(520), Theme.Px(560));
        BackColor = Theme.Side;
        StartPosition = FormStartPosition.CenterParent;
        DoubleBuffered = true;

        int y = Theme.Px(72);
        Add("麦克风", () => _inputs[Math.Clamp(_cfg.Input + 1, 0, _inputs.Length - 1)], CycleInput, ref y);
        Add("输出设备", () => _outputs[Math.Clamp(_cfg.Output + 1, 0, _outputs.Length - 1)], CycleOutput, ref y);
        Add("测试输出", () => "播放 1 秒", async () => await TestAsync(), ref y);
        Add("PTT 触发", () => PttName((int)_ptt.TriggerMode), CyclePtt, ref y);
        Add("进入距离", () => $"{_ptt.OnThresholdM * 100:0} cm", () => BumpOn(2), ref y);
        Add("退出距离", () => $"{_ptt.OffThresholdM * 100:0} cm", () => BumpOff(2), ref y);
        Add("SteamVR", () => _vr.IsInitialized ? "已连接 · 点击重试" : "未连接 · 点击重试", () => { _vr.RequestRetry(); Status("正在重连 SteamVR…"); }, ref y);
        Add("BGM 缓存上限", () => $"{_bgm.CacheLimitMb} MB（服务器设定）", () => { }, ref y);
        Add("缓存目录", () => "打开", OpenCache, ref y);

        _close.Primary = true;
        _close.SetBounds(Theme.Px(520 - 34 - 110), Theme.Px(560 - 34 - 40), Theme.Px(110), Theme.Px(40));
        _close.Click += (_, _) => Close();
        Controls.Add(_close);
    }

    private void Add(string label, Func<string> value, Action onClick, ref int y)
        => AddRow(label, value, () => { onClick(); return Task.CompletedTask; }, ref y);

    private void Add(string label, Func<string> value, Func<Task> onClick, ref int y)
        => AddRow(label, value, onClick, ref y);

    private void AddRow(string label, Func<string> value, Func<Task> onClick, ref int y)
    {
        var row = new OptionRow { Label = label, Left = Theme.Px(26), Top = y, Width = Theme.Px(468) };
        row.Clicked += async () =>
        {
            try { await onClick(); }
            catch (Exception ex) { Status("操作失败：" + ex.Message); }
            row.Value = value();
            row.Invalidate();
        };
        Controls.Add(row);
        row.Value = value();
        _rows.Add(row);
        y += Theme.Px(48);
    }

    private void Status(string s) { _status = s; Invalidate(); }

    private void CycleInput()
    {
        _cfg.Input = (_cfg.Input + 2) % _inputs.Length - 1;
        _audio.InputDeviceNumber = _cfg.Input;
        _audio.StopCapture(); _audio.StartCapture();
        Status("麦克风已切换");
    }

    private void CycleOutput()
    {
        _cfg.Output = (_cfg.Output + 2) % _outputs.Length - 1;
        _audio.OutputDeviceNumber = _cfg.Output;
        _audio.StopPlayback(); _audio.StartPlayback();
        Status("输出设备已切换");
    }

    private async Task TestAsync()
    {
        Status("测试中…");
        var (ok, peak) = await _audio.PlayTestToneVerifiedAsync();
        Status(ok ? $"输出正常（回环 {peak:P0}）" : "无法验证输出");
    }

    private void CyclePtt()
    {
        _ptt.TriggerMode = (PttTrigger)(((int)_ptt.TriggerMode + 1) % 4);
        _cfg.PttMode = (int)_ptt.TriggerMode;
    }

    private void BumpOn(int cm)
    {
        _ptt.OnThresholdM = Math.Clamp(_ptt.OnThresholdM + cm / 100.0, 0.05, 1.0);
        _cfg.OnM = _ptt.OnThresholdM;
    }

    private void BumpOff(int cm)
    {
        _ptt.OffThresholdM = Math.Clamp(_ptt.OffThresholdM + cm / 100.0, _ptt.OnThresholdM + 0.02, 1.5);
        _cfg.OffM = _ptt.OffThresholdM;
    }

    private void OpenCache()
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VTR", "audio");
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
        }
        catch { }
    }

    private static string PttName(int mode) => mode switch
    {
        1 => "靠近 + 扳机",
        2 => "按住扳机",
        3 => "按住握持",
        _ => "靠近头显"
    };

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Theme.Side);
        using (var p = new Pen(Theme.Stroke)) g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);

        Draw.Text(g, "设置", Theme.H2, Theme.Text, Theme.Fx(26), Theme.Fx(24));
        Draw.Text(g, "所有设置即时生效并自动保存", Theme.Tiny, Theme.TextFaint, Theme.Fx(26), Theme.Fx(46));

        if (_status.Length > 0)
            Draw.Text(g, _status, Theme.Tiny, Theme.TextMuted, Theme.Fx(26), Theme.Fx(520));
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        base.OnFormClosed(e);
        _cfg.Save();
    }
}
