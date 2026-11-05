using System.Drawing.Drawing2D;
using VTR.Services;
using VTR.UI;

namespace VTR;

/// <summary>广播频道播放列表：自绘列表，双击播放，支持上传与停止。</summary>
public sealed class BgmForm : Form
{
    private readonly BgmService _bgm;
    private readonly List<(string Id, string Name)> _channels;
    private readonly Dictionary<string, RectangleF> _hits = new();
    private readonly FlatButton _upload = new("上传音频");
    private readonly FlatButton _stop = new("停止播放");
    private readonly FlatButton _close = new("关闭");
    private readonly System.Windows.Forms.Timer _tick = new() { Interval = 1000 };
    private string _status = "";
    private int _hoverRow = -1;

    public BgmForm(BgmService bgm, List<(string Id, string Name)> channels)
    {
        _bgm = bgm;
        _channels = channels;
        AutoScaleMode = AutoScaleMode.None;
        Theme.Init(DeviceDpi);
        FormBorderStyle = FormBorderStyle.None;
        ClientSize = new Size(Theme.Px(520), Theme.Px(480));
        BackColor = Theme.Side;
        StartPosition = FormStartPosition.CenterParent;
        DoubleBuffered = true;

        _upload.SetBounds(Theme.Px(26), Theme.Px(480 - 70), Theme.Px(130), Theme.Px(40));
        _stop.SetBounds(Theme.Px(166), Theme.Px(480 - 70), Theme.Px(120), Theme.Px(40));
        _close.Primary = true;
        _close.SetBounds(Theme.Px(520 - 26 - 96), Theme.Px(480 - 70), Theme.Px(96), Theme.Px(40));
        _close.Click += (_, _) => Close();
        _upload.Click += async (_, _) => await UploadAsync();
        _stop.Click += async (_, _) => { await _bgm.StopPlaybackAsync(); _status = "已停止"; Invalidate(); };
        Controls.AddRange(new Control[] { _upload, _stop, _close });

        _bgm.Changed += () => Ui(() => { _status = ""; Invalidate(); });
        _tick.Tick += async (_, _) =>
        {
            if (!string.IsNullOrEmpty(_bgm.ChannelId)) await _bgm.LoadAsync(_bgm.ChannelId);
            Invalidate();
        };
        Shown += (_, _) => _tick.Start();
        FormClosed += (_, _) => _tick.Stop();
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };
    }

    private void Ui(Action a)
    {
        if (IsDisposed) return;
        if (InvokeRequired) { try { BeginInvoke(a); } catch { } } else a();
    }

    private async Task UploadAsync()
    {
        using var dlg = new OpenFileDialog { Filter = "音频 (*.mp3;*.wav;*.ogg)|*.mp3;*.wav;*.ogg" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _status = "上传中…"; Invalidate();
        _status = await _bgm.UploadAsync(dlg.FileName) ? "上传完成" : "上传失败";
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Theme.Side);
        using (var p = new Pen(Theme.Stroke)) g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);

        Draw.Text(g, "播放列表", Theme.H2, Theme.Text, Theme.Fx(26), Theme.Fx(22));
        var chName = _channels.FirstOrDefault(c => c.Id == _bgm.ChannelId).Name ?? "广播频道";
        Draw.Text(g, $"{chName} · {_bgm.Assets.Count} 首 · 缓存 {_bgm.CacheLimitMb} MB", Theme.Tiny, Theme.TextFaint, Theme.Fx(26), Theme.Fx(46));

        _hits.Clear();
        float y = Theme.Fx(80);
        var now = _bgm.Playback?.AssetId;
        int i = 0;
        foreach (var a in _bgm.Assets)
        {
            var row = new RectangleF(Theme.Fx(20), y, Theme.Fx(480), Theme.Fx(42));
            bool playing = a.Id == now;
            if (playing) Draw.Fill(g, row, Theme.Alpha(Theme.Accent, 12), Theme.Fx(8));
            else if (i == _hoverRow) Draw.Fill(g, row, Theme.Panel, Theme.Fx(8));

            if (playing)
                Draw.TextMid(g, "▶", Theme.Small, Theme.Accent, new RectangleF(row.X + Theme.Fx(10), row.Y, Theme.Fx(24), row.Height), StringAlignment.Center);
            Draw.TextMid(g, a.Name, Theme.Body, playing ? Theme.Text : Theme.TextDim, row, StringAlignment.Near, Theme.Fx(36));
            Draw.TextMid(g, $"{a.Size / 1024} KB", Theme.NumSmall, Theme.TextFaint, row, StringAlignment.Far, 0);
            _hits[a.Id] = row;
            y += Theme.Fx(46);
            i++;
            if (y > Theme.Px(480 - 130)) break;
        }

        if (_bgm.Assets.Count == 0)
            Draw.Text(g, "还没有音频，点左下角“上传音频”添加", Theme.Small, Theme.TextFaint, Theme.Fx(26), Theme.Fx(86));

        var playing2 = _bgm.Playback;
        string nowText = playing2?.AssetId is null
            ? "当前没有播放"
            : $"正在播放 · 由 {playing2.By} 发起";
        Draw.Text(g, nowText, Theme.Small, Theme.TextMuted, Theme.Fx(26), Theme.Fx(480 - 108));
        if (_status.Length > 0)
            Draw.Text(g, _status, Theme.Tiny, Theme.TextFaint, Theme.Fx(26), Theme.Fx(480 - 90));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int idx = -1, i = 0;
        foreach (var kv in _hits)
        {
            if (kv.Value.Contains(e.Location)) idx = i;
            i++;
        }
        if (idx != _hoverRow) { _hoverRow = idx; Cursor = idx >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
    }

    protected override async void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        foreach (var kv in _hits)
            if (kv.Value.Contains(e.Location))
            {
                var asset = _bgm.Assets.FirstOrDefault(a => a.Id == kv.Key);
                if (asset is not null) { await _bgm.PlayAsync(asset, false); _status = "已切换"; Invalidate(); }
                return;
            }
    }
}
