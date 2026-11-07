using System.Diagnostics;
using VTR.Config;
using VTR.Services;
using VTR.UI;

namespace VTR;

public sealed class SettingsDialog : SurfaceForm
{
    private readonly AppConfig _cfg;
    private readonly AudioService _audio;
    private readonly PttController _ptt;
    private readonly VrInputService _vr;
    private readonly BgmService _bgm;
    private readonly List<(OptionRow Row, Func<string> Value)> _rows = new();
    private readonly FlatButton _close = new("完成") { Primary = true };
    private readonly string[] _inputs, _outputs;
    private bool _busy;
    public SettingsDialog(AppConfig cfg, AudioService audio, PttController ptt, VrInputService vr, BgmService bgm, Action? admin = null)
        : base("设备与设置", 560, 660)
    {
        _cfg = cfg; _audio = audio; _ptt = ptt; _vr = vr; _bgm = bgm;
        _inputs = Devices(AudioService.InputDevices); _outputs = Devices(AudioService.OutputDevices);
        Add("麦克风", () => _inputs[Math.Clamp(cfg.Input + 1, 0, _inputs.Length - 1)], () =>
        {
            cfg.Input = (cfg.Input + 2) % _inputs.Length - 1; audio.InputDeviceNumber = cfg.Input;
            audio.StopCapture(); audio.StartCapture();
        });
        Add("输出设备", () => _outputs[Math.Clamp(cfg.Output + 1, 0, _outputs.Length - 1)], () =>
        {
            cfg.Output = (cfg.Output + 2) % _outputs.Length - 1; audio.OutputDeviceNumber = cfg.Output;
            audio.StopPlayback(); audio.StartPlayback(); bgm.ConfigureOutput(cfg.Output);
        });
        AddAsync("测试输出", () => "播放测试音", async () =>
        {
            var (ok, peak) = await audio.PlayTestToneVerifiedAsync();
            StatusText = ok ? $"输出正常 · 回环 {peak:P0}" : "无法验证输出，请检查输出设备";
        });
        string[] modes = { "靠近头显", "靠近 + 扳机", "按住扳机", "按住握持" };
        Add("PTT 触发方式", () => modes[(int)ptt.TriggerMode], () =>
        { ptt.TriggerMode = (PttTrigger)(((int)ptt.TriggerMode + 1) % modes.Length); cfg.PttMode = (int)ptt.TriggerMode; cfg.MappingEnabled = false; });
        Add("进入距离", () => $"{ptt.OnThresholdM * 100:0} cm · 点击 +2", () =>
        {
            ptt.OnThresholdM = ptt.OnThresholdM >= 1 ? .06 : Math.Min(1, ptt.OnThresholdM + .02);
            ptt.OffThresholdM = Math.Max(ptt.OffThresholdM, ptt.OnThresholdM + .02);
            cfg.OnM = ptt.OnThresholdM; cfg.OffM = ptt.OffThresholdM;
        });
        Add("退出距离", () => $"{ptt.OffThresholdM * 100:0} cm · 点击 +2", () =>
        {
            ptt.OffThresholdM = ptt.OffThresholdM >= 1.5 ? ptt.OnThresholdM + .02 : Math.Min(1.5, ptt.OffThresholdM + .02);
            cfg.OffM = ptt.OffThresholdM;
        });
        Add("SteamVR", () => vr.IsInitialized ? "已连接 · 重试" : "未连接 · 重试", () => { vr.RequestRetry(); StatusText = "已请求重连 SteamVR"; });
        Add("BGM 缓存上限", () => $"{bgm.CacheLimitMb} MB · 服务器设定", () => { StatusText = "缓存上限由服务器管理员设置"; });
        Add("缓存目录", () => "打开文件夹", () =>
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VTR", "audio");
            Directory.CreateDirectory(dir); Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
        });
        if (admin != null) Add("服务器管理", () => "管理员登录 / 频道与授权", admin);
        Controls.Add(_close); _close.Click += (_, _) => Close(); LayoutSurface();
    }
    private static string[] Devices(Func<string[]> get)
    { try { return new[] { "系统默认" }.Concat(get()).ToArray(); } catch { return new[] { "系统默认" }; } }
    private void Add(string label, Func<string> value, Action action)
        => AddAsync(label, value, () => { action(); return Task.CompletedTask; });
    private void AddAsync(string label, Func<string> value, Func<Task> action)
    {
        var row = new OptionRow { Label = label, Value = value() }; Controls.Add(row); _rows.Add((row, value));
        row.Clicked += async () =>
        {
            if (_busy) return;
            _busy = true;
            await RunAsync(action);
            _cfg.Save();
            if (IsDisposed) { _busy = false; return; }
            foreach (var item in _rows) { item.Row.Value = item.Value(); item.Row.Invalidate(); }
            _busy = false;
        };
    }
    protected override void LayoutSurface()
    {
        for (int i = 0; i < _rows.Count; i++) Place(_rows[i].Row, 16, 80 + i * 48, 528, 46);
        Place(_close, 424, 612, 112, 40);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e); Label(e.Graphics, "点击设置行切换 · 即时生效并保存", 24, 52);
        Label(e.Graphics, StatusText, 24, 580, 512);
    }
}
