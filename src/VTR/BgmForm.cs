using VTR.Services;
using VTR.UI;

namespace VTR;

/// <summary>广播频道的播放列表窗口：选频道 → 看列表 → 播放/停止/上传。</summary>
public sealed class BgmForm : Form
{
    private readonly BgmService _bgm;
    private readonly ComboBox _cbChannel = new();
    private readonly ListBox _list = new();
    private readonly Button _btnPlay = new();
    private readonly Button _btnStop = new();
    private readonly Button _btnUpload = new();
    private readonly Label _lblNow = new();
    private readonly Label _lblCache = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };
    private readonly List<(string Id, string Name)> _channels;

    public BgmForm(BgmService bgm, List<(string Id, string Name)> channels)
    {
        _bgm = bgm;
        _channels = channels;

        Text = "广播频道 · 播放列表";
        ClientSize = new Size(520, 460);
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        StartPosition = FormStartPosition.CenterParent;

        var top = new Panel { Dock = DockStyle.Top, Height = 84, Padding = new Padding(12) };
        Controls.Add(top);
        var lblCh = new Label { Text = "广播频道", Left = 12, Top = 10, AutoSize = true, ForeColor = Theme.TextDim };
        top.Controls.Add(lblCh);
        _cbChannel.SetBounds(12, 30, 300, 24);
        _cbChannel.DropDownStyle = ComboBoxStyle.DropDownList;
        foreach (var c in _channels) _cbChannel.Items.Add(c.Name);
        if (_cbChannel.Items.Count > 0) _cbChannel.SelectedIndex = 0;
        top.Controls.Add(_cbChannel);

        _btnPlay.Text = "播放所选";
        _btnPlay.SetBounds(12, 300, 110, 30);
        _btnStop.Text = "停止";
        _btnStop.SetBounds(132, 300, 90, 30);
        _btnUpload.Text = "上传音频…";
        _btnUpload.SetBounds(232, 300, 130, 30);

        _list.SetBounds(12, 66, 496, 226);
        _list.IntegralHeight = false;

        _lblNow.SetBounds(12, 336, 496, 40);
        _lblNow.ForeColor = Theme.TextDim;
        _lblCache.SetBounds(12, 376, 496, 20);
        _lblCache.ForeColor = Theme.TextDim;

        Controls.AddRange(new Control[] { _list, _btnPlay, _btnStop, _btnUpload, _lblNow, _lblCache });
        foreach (Control c in Controls) Theme.Darken(c);
        foreach (Control c in top.Controls) Theme.Darken(c);

        _btnPlay.Click += async (_, _) => await PlaySelectedAsync();
        _btnStop.Click += async (_, _) => { await _bgm.StopPlaybackAsync(); RefreshNow(); };
        _btnUpload.Click += async (_, _) => await UploadAsync();
        _cbChannel.SelectedIndexChanged += async (_, _) => await LoadChannelAsync();
        _list.DoubleClick += async (_, _) => await PlaySelectedAsync();
        _bgm.Changed += () => Ui(() => { RefreshList(); RefreshNow(); });
        _bgm.Log += m => Ui(() => _lblCache.Text = m);
        _timer.Tick += async (_, _) =>
        {
            if (string.IsNullOrEmpty(_bgm.ChannelId)) return;
            await _bgm.LoadAsync(_bgm.ChannelId);
            RefreshNow();
        };

        Shown += async (_, _) =>
        {
            await LoadChannelAsync();
            _timer.Start();
        };
        FormClosed += (_, _) => { _timer.Stop(); };
    }

    private async Task LoadChannelAsync()
    {
        if (_cbChannel.SelectedIndex < 0) return;
        _bgm.ChannelId = _channels[_cbChannel.SelectedIndex].Id;
        await _bgm.LoadAsync(_bgm.ChannelId);
        RefreshList();
        RefreshNow();
    }

    private async Task PlaySelectedAsync()
    {
        if (_list.SelectedItem is AssetRow row) await _bgm.PlayAsync(row.Asset, false);
        RefreshNow();
    }

    private async Task UploadAsync()
    {
        using var dlg = new OpenFileDialog { Filter = "音频 (*.mp3;*.wav;*.ogg)|*.mp3;*.wav;*.ogg" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _lblCache.Text = "上传中…";
        if (await _bgm.UploadAsync(dlg.FileName)) _lblCache.Text = "上传完成";
    }

    private void RefreshList()
    {
        var sel = (_list.SelectedItem as AssetRow)?.Asset.Id;
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var a in _bgm.Assets)
        {
            var mark = _bgm.Playback?.AssetId == a.Id ? "▶ " : "   ";
            _list.Items.Add(new AssetRow(a, $"{mark}{a.Name}   ({a.Size / 1024} KB)"));
        }
        _list.EndUpdate();
        if (sel is not null)
            for (int i = 0; i < _list.Items.Count; i++)
                if ((_list.Items[i] as AssetRow)?.Asset.Id == sel) { _list.SelectedIndex = i; break; }
    }

    private void RefreshNow()
    {
        var pb = _bgm.Playback;
        if (pb?.AssetId is null)
        {
            _lblNow.Text = _bgm.Assets.Count == 0 ? "这个频道还没有音频，点“上传音频…”添加" : "当前没有播放";
            return;
        }
        var name = _bgm.Assets.FirstOrDefault(a => a.Id == pb.AssetId)?.Name ?? pb.AssetId;
        var elapsed = Math.Max(0, DateTimeOffset.UtcNow.ToUnixTimeSeconds() - (long)pb.StartedAt) + pb.OffsetMs / 1000;
        _lblNow.Text = $"正在播放：{name}   {elapsed / 60:00}:{elapsed % 60:00}   由 {pb.By} 发起";
        _lblCache.Text = $"缓存上限 {_bgm.CacheLimitMb} MB · 文件数 {_bgm.Assets.Count}";
    }

    private void Ui(Action a)
    {
        if (IsDisposed) return;
        if (InvokeRequired) { try { BeginInvoke(a); } catch { } } else a();
    }

    private sealed record AssetRow(BgmAsset Asset, string Text)
    {
        public override string ToString() => Text;
    }
}
