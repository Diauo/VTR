using VTR.Services;
using VTR.UI;

namespace VTR;

public sealed class BgmForm : SurfaceForm
{
    private readonly BgmService _bgm;
    private readonly Func<List<ControlClient.Member>> _members;
    private readonly Func<string, bool> _canControl;
    private readonly SemaphoreSlim _operations;
    private readonly Func<bool> _isAdmin;
    private readonly List<(string Id, string Name)> _channels;
    private readonly FlatButton _channel = new(""), _play = new("播放") { Primary = true },
        _pause = new("暂停"), _stop = new("停止"), _upload = new("上传音频"), _close = new("关闭");
    private readonly FlatButton _next = new("下一曲"), _delete = new("移除曲目"), _clear = new("清空列表");
    private readonly CheckBox _loop = new() { Text = "循环", ForeColor = Theme.TextDim, BackColor = Theme.Side }, _duck = new() { Text = "讲话压低 BGM", Checked = true, ForeColor = Theme.TextDim, BackColor = Theme.Side };
    private readonly TrackBar _volume = new() { Minimum = 0, Maximum = 100, Value = 80, TickStyle = TickStyle.None, BackColor = Theme.Side };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 30000 };
    private readonly List<(RectangleF Rect, BgmAsset Asset)> _hits = new();
    private string? _selected;
    private int _offset;
    private bool _busy;
    public BgmForm(BgmService bgm, List<(string Id, string Name)> channels, SemaphoreSlim? operations = null, Func<List<ControlClient.Member>>? members = null, Func<string, bool>? canControl = null, Func<bool>? isAdmin = null) : base("多人广播与 BGM 控制台", 600, 650)
    {
        _isAdmin = isAdmin ?? (() => false);
        _members = members ?? (() => new()); _canControl = canControl ?? (_ => false);
        _bgm = bgm; _channels = channels; _operations = operations ?? new SemaphoreSlim(1, 1);
        Controls.AddRange(new Control[] { _channel, _play, _pause, _stop, _upload, _close, _next, _delete, _clear, _loop, _duck, _volume });
        _volume.ValueChanged += (_, _) => { bgm.Volume = _volume.Value / 100f; bgm.UpdateVolume(); };
        _duck.CheckedChanged += (_, _) => bgm.DuckingEnabled = _duck.Checked;
        _next.Click += async (_, _) => await ExecuteAsync(async () =>
        {
            if (bgm.Assets.Count == 0) return;
            int index = bgm.Assets.FindIndex(a => a.Id == bgm.Playback?.AssetId);
            await bgm.PlayAsync(bgm.Assets[(index + 1) % bgm.Assets.Count], _loop.Checked);
        });
        _delete.Click += async (_, _) => await ExecuteAsync(async () => { if (_selected != null) await bgm.DeleteAsync(_selected); });
        _clear.Click += async (_, _) => await ExecuteAsync(async () =>
        {
            if (MessageBox.Show(this, "清空此广播频道的所有曲目？", "确认清空", MessageBoxButtons.OKCancel) != DialogResult.OK) return;
            await bgm.StopPlaybackAsync(); foreach (var asset in bgm.Assets.ToArray()) await bgm.DeleteAsync(asset.Id);
        });
        _channel.Click += async (_, _) => await ExecuteAsync(async () =>
        {
            if (_channels.Count == 0) return;
            int index = _channels.FindIndex(c => c.Id == bgm.ChannelId);
            _offset = 0; _selected = null;
            await bgm.LoadAsync(_channels[(index + 1) % _channels.Count].Id);
            RefreshChannel();
        });
        _play.Click += async (_, _) => await ExecuteAsync(async () =>
        {
            var asset = bgm.Assets.FirstOrDefault(a => a.Id == _selected);
            if (asset == null) { StatusText = "请先选择曲目"; return; }
            await bgm.PlayAsync(asset, _loop.Checked);
        });
        _pause.Click += async (_, _) => await ExecuteAsync(() => bgm.Playback?.Status == "paused" ? bgm.ResumeAsync() : bgm.PauseAsync());
        _loop.CheckedChanged += async (_, _) => { if (!_busy && _canControl(bgm.ChannelId) && (bgm.Playback?.Status is "playing" or "paused") && _loop.Checked != bgm.Playback.Loop) await ExecuteAsync(() => bgm.SetLoopAsync(_loop.Checked)); };
        _stop.Click += async (_, _) => await ExecuteAsync(() => bgm.StopPlaybackAsync());
        _upload.Click += async (_, _) =>
        {
            using var dialog = new OpenFileDialog { Filter = "音频 (*.mp3;*.wav;*.ogg)|*.mp3;*.wav;*.ogg", CheckFileExists = true };
            if (dialog.ShowDialog(this) == DialogResult.OK)
                await ExecuteAsync(async () => { StatusText = await bgm.UploadAsync(dialog.FileName) ? "上传完成" : "上传失败，请查看事件"; });
        };
        _close.Click += (_, _) => Close();
        bgm.Changed += Changed;
        _timer.Tick += async (_, _) => await ExecuteAsync(async () =>
        { if (!string.IsNullOrEmpty(bgm.ChannelId)) await bgm.LoadAsync(bgm.ChannelId); });
        Shown += (_, _) => _timer.Start();
        RefreshChannel(); LayoutSurface();
    }
    private void RefreshChannel()
    {
        _channel.Text = (_channels.FirstOrDefault(c => c.Id == _bgm.ChannelId).Name ?? "选择广播频道") + "  ›";
        _channel.Invalidate();
        _next.Enabled = _play.Enabled = _stop.Enabled = _canControl(_bgm.ChannelId) && !_busy;
        _pause.Text = _bgm.Playback?.Status == "paused" ? "继续" : "暂停";
        _pause.Enabled = _canControl(_bgm.ChannelId) && !_busy && _bgm.Playback?.Status is "playing" or "paused";
        _stop.Enabled = _canControl(_bgm.ChannelId) && !_busy && _bgm.Playback?.Status is "playing" or "paused";
        _loop.Enabled = _canControl(_bgm.ChannelId) && !_busy;
        if (_bgm.Playback != null) _loop.Checked = _bgm.Playback.Loop;
        _upload.Visible = _delete.Visible = _clear.Visible = _isAdmin();
        _upload.Enabled = _delete.Enabled = _clear.Enabled = _isAdmin() && !_busy;
    }
    private void Changed()
    {
        if (IsDisposed || !IsHandleCreated) return;
        if (InvokeRequired) { try { BeginInvoke(RefreshView); } catch (InvalidOperationException) { } return; }
        RefreshView();
    }
    private void RefreshView()
    {
        if (IsDisposed) return;
        RefreshChannel(); Invalidate();
    }
    private async Task ExecuteAsync(Func<Task> action)
    {
        if (_busy || IsDisposed) return;
        _busy = true;
        foreach (var c in new[] { _channel, _play, _pause, _stop, _upload, _next, _delete, _clear }) c.Enabled = false;
        await _operations.WaitAsync();
        try { if (!IsDisposed) await RunAsync(action); }
        finally
        {
            _operations.Release();
            _busy = false;
            if (!IsDisposed) { _channel.Enabled = true; RefreshChannel(); }
        }
    }
    protected override void LayoutSurface()
    {
        Place(_next, 352, 586, 112, 40);
        Place(_delete, 24, 458, 112, 32); Place(_clear, 148, 458, 112, 32);
        Place(_loop, 282, 458, 80, 32); Place(_duck, 370, 458, 206, 32);
        Place(_pause, 270, 548, 88, 32);
        Place(_volume, 370, 548, 206, 28);
        Place(_channel, 24, 76, 552, 40);
        Place(_play, 24, 586, 88, 40); Place(_stop, 124, 586, 88, 40);
        Place(_upload, 224, 586, 120, 40); Place(_close, 488, 586, 88, 40);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e); var g = e.Graphics; _hits.Clear();
        var assets = _bgm.Assets.ToArray(); _offset = Math.Clamp(_offset, 0, Math.Max(0, assets.Length - 6));
        for (int i = _offset; i < Math.Min(assets.Length, _offset + 6); i++)
        {
            var a = assets[i]; var r = new RectangleF(Theme.Fx(24), Theme.Fx(132 + (i - _offset) * 46), Theme.Fx(552), Theme.Fx(42));
            bool playing = a.Id == _bgm.Playback?.AssetId;
            Draw.Fill(g, r, a.Id == _selected ? Theme.PanelAlt : Theme.Panel, Theme.Fx(8));
            if (playing) Draw.Stroke(g, r, Theme.TextMuted, Theme.Fx(8));
            Draw.TextMid(g, playing ? (_bgm.Playback?.Status == "paused" ? "已暂停" : "播放中") : $"{i + 1:00}", Theme.Tiny, Theme.TextMuted, new RectangleF(r.X + Theme.Fx(8), r.Y, Theme.Fx(52), r.Height));
            Draw.TextMid(g, a.Name, Theme.Body, Theme.Text, new RectangleF(r.X + Theme.Fx(64), r.Y, r.Width - Theme.Fx(150), r.Height));
            Draw.TextMid(g, $"{a.Size / 1024:N0} KB", Theme.NumSmall, Theme.TextFaint, new RectangleF(r.Right - Theme.Fx(80), r.Y, Theme.Fx(72), r.Height), StringAlignment.Far);
            _hits.Add((r, a));
        }
        if (assets.Length == 0) Label(g, "暂无曲目 · 上传音频后选择并播放", 24, 152, 552);
        Label(g, $"{assets.Length} 首 · 滚轮翻页 · 缓存上限 {_bgm.CacheLimitMb} MB", 24, 424, 552);
        var participants = _members().Where(m => m.ChannelId == _bgm.ChannelId).ToList();
        Label(g, "在线广播成员 / 收听者：" + (participants.Count == 0 ? "暂无在线数据" : string.Join("、", participants.Select(m => m.Name).Distinct())), 24, 490, 552);
        Label(g, _canControl(_bgm.ChannelId) ? "已加入且有控制权 · 多位成员可共同控制播放列表" : "只读收听 · 主动加入广播频道后可控制", 24, 522, 552);

        Label(g, StatusText.Length > 0 ? StatusText : _bgm.Playback?.AssetId != null ? $"{(_bgm.Playback.Status == "paused" ? "已暂停" : "正在播放")} · 由 {_bgm.Playback.By} 发起" : "当前没有播放", 24, 550, 238);
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left || _busy) return;
        try { foreach (var hit in _hits) if (hit.Rect.Contains(e.Location)) { _selected = hit.Asset.Id; Invalidate(); break; } }
        catch (Exception ex) { StatusText = ex.Message; Invalidate(); }
    }
    protected override void OnMouseWheel(MouseEventArgs e)
    { base.OnMouseWheel(e); _offset = Math.Clamp(_offset - Math.Sign(e.Delta), 0, Math.Max(0, _bgm.Assets.Count - 6)); Invalidate(); }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { _timer.Stop(); _timer.Dispose(); _bgm.Changed -= Changed; }
        base.Dispose(disposing);
    }
}
