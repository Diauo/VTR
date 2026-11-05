using VTR.Services;
using VTR.UI;

namespace VTR;

public sealed class BgmForm : SurfaceForm
{
    private readonly BgmService _bgm;
    private readonly SemaphoreSlim _operations;
    private readonly List<(string Id, string Name)> _channels;
    private readonly FlatButton _channel = new(""), _play = new("播放") { Primary = true },
        _stop = new("停止"), _upload = new("上传音频"), _close = new("关闭");
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 2000 };
    private readonly List<(RectangleF Rect, BgmAsset Asset)> _hits = new();
    private string? _selected;
    private int _offset;
    private bool _busy;
    public BgmForm(BgmService bgm, List<(string Id, string Name)> channels, SemaphoreSlim? operations = null) : base("播放列表", 600, 560)
    {
        _bgm = bgm; _channels = channels; _operations = operations ?? new SemaphoreSlim(1, 1);
        Controls.AddRange(new Control[] { _channel, _play, _stop, _upload, _close });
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
            await bgm.PlayAsync(asset, false);
        });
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
        foreach (var c in new[] { _channel, _play, _stop, _upload }) c.Enabled = false;
        await _operations.WaitAsync();
        try { if (!IsDisposed) await RunAsync(action); }
        finally
        {
            _operations.Release();
            _busy = false;
            if (!IsDisposed) foreach (var c in new[] { _channel, _play, _stop, _upload }) c.Enabled = true;
        }
    }
    protected override void LayoutSurface()
    {
        Place(_channel, 24, 76, 552, 40);
        Place(_play, 24, 496, 88, 40); Place(_stop, 124, 496, 88, 40);
        Place(_upload, 224, 496, 120, 40); Place(_close, 488, 496, 88, 40);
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
            Draw.TextMid(g, playing ? "播放中" : $"{i + 1:00}", Theme.Tiny, Theme.TextMuted, new RectangleF(r.X + Theme.Fx(8), r.Y, Theme.Fx(52), r.Height));
            Draw.TextMid(g, a.Name, Theme.Body, Theme.Text, new RectangleF(r.X + Theme.Fx(64), r.Y, r.Width - Theme.Fx(150), r.Height));
            Draw.TextMid(g, $"{a.Size / 1024:N0} KB", Theme.NumSmall, Theme.TextFaint, new RectangleF(r.Right - Theme.Fx(80), r.Y, Theme.Fx(72), r.Height), StringAlignment.Far);
            _hits.Add((r, a));
        }
        if (assets.Length == 0) Label(g, "暂无曲目 · 上传音频后选择并播放", 24, 152, 552);
        Label(g, $"{assets.Length} 首 · 滚轮翻页 · 缓存上限 {_bgm.CacheLimitMb} MB", 24, 424, 552);
        Label(g, StatusText.Length > 0 ? StatusText : _bgm.Playback?.AssetId != null ? $"正在播放 · 由 {_bgm.Playback.By} 发起" : "当前没有播放", 24, 456, 552);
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
