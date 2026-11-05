using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing.Drawing2D;
using VTR.Config;
using VTR.Services;
using VTR.UI;

namespace VTR;

public sealed class MainForm : Form
{
    private readonly SemaphoreSlim _operations = new(1, 1);
    private readonly AppConfig _cfg = AppConfig.Load();
    private readonly ControlClient _ctl = new();
    private readonly RoomVoice _voice = new();
    private readonly AudioService _audio = new();
    private readonly VrInputService _vr = new();
    private readonly PttController _ptt = new();
    private readonly BgmService _bgm = new();
    private readonly System.Windows.Forms.Timer _tick = new() { Interval = 60 };
    private readonly ConcurrentDictionary<string, DateTime> _lastAudio = new();
    private readonly List<string> _events = new();
    private List<ControlClient.Member> _members = new();
    private readonly Dictionary<string, RectangleF> _hits = new();
    private readonly List<(RectangleF Rect, ControlClient.Member Member)> _chips = new();
    private string? _channelId;
    private string _channelName = "", _state = "未连接", _hover = "", _pressed = "", _toast = "";
    private int _channelNo, _channelScroll, _eventScroll;
    private List<BindingTarget> _bindings = new();
    private bool _demo, _drawerOpen, _switching, _polling, _closing, _closed;
    private float _drawerProgress, _micLevel, _scale;
    private bool _mousePtt, _keyPtt;
    private DateTime _txSince, _toastUntil, _lastMembersPoll, _lastBgmPoll;
    private VrSnapshot _snapshot = new(false, float.NaN, float.NaN, false, false, false, false, 0, 0, "未连接");
    private BgmForm? _playlist;
    private ControlClient.Member? _management;
    private RectangleF _managementRect;
    private ConsoleLayout _layout = new(1120, 760);
    public static bool RenderOnly { get; set; }
    public static Size? SimulatedWorkArea { get; set; }
    private bool Connected => _ctl.Sid != null || _demo;
    private bool CanTransmit => _ctl.Sid != null && _channelId != null && _ptt.Enabled && !_switching && !_closing;

    public MainForm()
    {
        Text = "VTR · 虚拟战术无线电"; AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.CenterScreen;
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
        Theme.Init(DeviceDpi); _scale = Theme.S; BackColor = Theme.Bg; ApplySize(); KeyPreview = true;
        _audio.InputDeviceNumber = _cfg.Input; _audio.OutputDeviceNumber = _cfg.Output;
        _ptt.TriggerMode = (PttTrigger)Math.Clamp(_cfg.PttMode, 0, 3);
        _ptt.OnThresholdM = Math.Clamp(_cfg.OnM, .05, 1);
        _ptt.OffThresholdM = Math.Clamp(_cfg.OffM, _ptt.OnThresholdM + .02, 1.5);
        _ptt.DebounceMs = _cfg.DebounceMs; _ptt.Enabled = false;
        if (!RenderOnly) Wire();
        _tick.Tick += async (_, _) =>
        {
            float target = _drawerOpen ? 1 : 0;
            _drawerProgress += Math.Clamp(target - _drawerProgress, -.16f, .16f);
            if (CanTransmit) _ptt.Update(_snapshot);
            await PollAsync();
            if (!IsDisposed) Invalidate();
        };
    }
    private void ApplySize()
    {
        var area = SimulatedWorkArea ?? Screen.FromControl(this).WorkingArea.Size;
        ClientSize = new Size(Math.Min(Theme.Px(1120), area.Width), Math.Min(Theme.Px(760), area.Height));
        MinimumSize = new Size(Math.Min(Theme.Px(960), area.Width), Math.Min(Theme.Px(700), area.Height));
    }
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e); float old = _scale; Theme.Init(DeviceDpi); _scale = Theme.S;
        if (Math.Abs(old - Theme.S) > .001f) ApplySize();
    }
    protected override void OnDpiChanged(DpiChangedEventArgs e)
    { base.OnDpiChanged(e); Theme.Init(e.DeviceDpiNew); _scale = Theme.S; ApplySize(); Invalidate(true); }
    private void Ui(Action action)
    {
        if (IsDisposed || _closing || !IsHandleCreated) return;
        if (InvokeRequired) { try { BeginInvoke(action); } catch (InvalidOperationException) { } }
        else action();
    }
    private void Push(string message)
    {
        _events.Add($"{DateTime.Now:HH:mm:ss}|{message}");
        if (_events.Count > 200) _events.RemoveAt(0);
        Invalidate();
    }
    private void Toast(string message)
    { _toast = message; _toastUntil = DateTime.UtcNow.AddSeconds(4); Push(message); }
    private void Wire()
    {
        _ctl.BaseUrl = _cfg.ServerApi;
        _voice.Log += message => Ui(() => Push(message));
        _voice.RemoteAudio += (key, pcm) =>
        {
            if (_closing) return;
            _audio.TouchRemote(key); _audio.PushRemote(key, pcm);
            var now = DateTime.UtcNow;
            bool started = !_lastAudio.TryGetValue(key, out var previous) || now - previous > TimeSpan.FromMilliseconds(600);
            _lastAudio[key] = now;
            if (started) Ui(() =>
            {
                var member = _members.FirstOrDefault(m => key.EndsWith("|" + m.Identity, StringComparison.Ordinal));
                if (member != null) Push(member.Name + "开始发言");
            });
        };
        _voice.RemoteStarted += (key, _) => { if (!_closing) _audio.TouchRemote(key); };
        _voice.RemoteEnded += key => { if (_closing) return; _audio.RemoveRemote(key); _lastAudio.TryRemove(key, out _); };
        _voice.Changed += () => Ui(Invalidate);
        _audio.FrameReady += frame => { if (!_closing) _voice.PushMicFrame(frame); };
        _audio.MicLevel += level => _micLevel = level;
        _ptt.Changed += on => Ui(() =>
        {
            _voice.SetTalking(on); _bgm.SetDucked(on);
            if (on) _txSince = DateTime.UtcNow;
            Push(on ? "开始发言" : "结束发言");
        });
        _vr.Updated += snapshot => Ui(() => { _snapshot = snapshot; _ptt.Update(snapshot); });
        _bgm.Log += message => Ui(() => Push("BGM · " + message));
        _bgm.Changed += () => Ui(Invalidate);
    }
    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (RenderOnly) return;
        try { _audio.StartPlayback(); } catch (Exception ex) { Toast("输出不可用：" + ex.Message); }
        try { _vr.Start(); } catch (Exception ex) { Toast("SteamVR：" + ex.Message); }
        _tick.Start();
    }
    private async Task ConnectAsync()
    {
        ReleasePtt();
        using var dialog = new ConnectDialog(_cfg, async dlg =>
        {
            _ctl.BaseUrl = dlg.Server;
            var result = dlg.AuthMode switch
            {
                1 => await _ctl.JoinTokenAsync(dlg.Secret, dlg.Callsign),
                2 => await _ctl.JoinAccountAsync(dlg.User, dlg.Password, dlg.Callsign),
                _ => await _ctl.JoinAnonAsync(dlg.Callsign)
            };
            _cfg.ServerApi = dlg.Server; _cfg.Callsign = dlg.Callsign;
            _cfg.AuthMode = dlg.AuthMode; _cfg.AuthSecret = dlg.Secret; _cfg.Save();
            _state = "已连接"; Push("已加入服务器 · " + result.Callsign);
        });
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var channel = _ctl.Channels.FirstOrDefault(c => c.Kind != "broadcast");
        if (channel != null) await JoinChannelAsync(channel);
        Invalidate();
    }
    private async Task JoinChannelAsync(ChannelInfo channel)
    {
        if (_switching || _closing) return;
        _switching = true; ReleasePtt(); _ptt.Enabled = false;
        await _operations.WaitAsync();
        try
        {
            if (_closing) return;
            var recipe = await _ctl.SelectChannelAsync(channel.Id);
            if (!RenderOnly) await _voice.ApplyRecipeAsync(recipe.Rooms(), _ctl.Identity ?? "", _ctl.ServerWs ?? "");
            _channelId = channel.Id; _channelName = channel.Name;
            _channelNo = Math.Max(1, _ctl.Channels.FindIndex(c => c.Id == channel.Id) + 1);
            _bindings = recipe.Bindings; _lastAudio.Clear();
            _bgm.ApiBase = _ctl.BaseUrl; _bgm.Sid = _ctl.Sid ?? "";
            _bgm.ChannelId = recipe.Bindings.FirstOrDefault()?.ChannelId ?? "";
            if (!string.IsNullOrEmpty(_bgm.ChannelId)) await _bgm.LoadAsync(_bgm.ChannelId);
            else
            {
                _bgm.PlaybackOverride(new BgmPlayback(null, 0, 0, false, null));
                if (!RenderOnly) await _bgm.SyncPlaybackAsync();
            }
            if (!RenderOnly) { _audio.StopCapture(); _audio.StartCapture(); }
            _ptt.Enabled = recipe.Talk.TalkAllowed;
            Push($"切换到 {channel.Name} · 绑定 {_bindings.Count} 个广播");
        }
        catch (Exception ex) { Toast("切换失败：" + ex.Message); }
        finally { _operations.Release(); _switching = false; if (!IsDisposed) Invalidate(); }
    }
    private async Task PollAsync()
    {
        if (_ctl.Sid == null || _polling || _closing || _switching) return;
        if (!await _operations.WaitAsync(0)) return;
        _polling = true;
        try
        {
            if (DateTime.UtcNow - _lastMembersPoll > TimeSpan.FromSeconds(3))
            {
                _lastMembersPoll = DateTime.UtcNow; _members = await _ctl.MembersAsync();
                await _ctl.RefreshChannelsAsync();
            }
            if (_playlist == null && DateTime.UtcNow - _lastBgmPoll > TimeSpan.FromSeconds(2) && _bgm.ChannelId.Length > 0)
            { _lastBgmPoll = DateTime.UtcNow; await _bgm.LoadAsync(_bgm.ChannelId); }
        }
        catch (Exception ex) { Push("刷新失败：" + ex.Message); }
        finally { _polling = false; _operations.Release(); }
    }

    // Paint and hit testing consume the same logical rectangles. Scaling happens once here.
    protected override void OnPaint(PaintEventArgs e) => PaintCore(e.Graphics, ClientSize);
    public void PaintCore(Graphics graphics, Size canvas)
    {
        Theme.Init(DeviceDpi); _scale = Theme.S;
        var saved = graphics.Save();
        try
        {
            graphics.Clear(Theme.Bg); graphics.ScaleTransform(Theme.S, Theme.S);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            _hits.Clear(); _chips.Clear();
            // Fonts already contain the scale; undo it locally in the text helpers.
            float w = canvas.Width / Theme.S, h = canvas.Height / Theme.S;
            _layout = new ConsoleLayout(w, h);
            Sidebar(graphics, h); Titlebar(graphics, w);
            if (Connected) Context(graphics, w, h); else Welcome(graphics, w, h);
            if (_drawerProgress > 0) Drawer(graphics, w, h);
            if (_management != null) Management(graphics);
            if (DateTime.UtcNow < _toastUntil)
            {
                var r = new RectangleF(276, h - 220, Math.Max(1, w - 300), 44);
                Draw.Fill(graphics, r, Theme.PanelAlt, 8); T(graphics, _toast, Theme.Small, Theme.TextDim, r, 12);
            }
            Draw.Stroke(graphics, new RectangleF(0, 0, w - 1, h - 1), Theme.Stroke);
        }
        finally { graphics.Restore(saved); }
    }
    private static void T(Graphics g, string text, Font font, Color color, RectangleF r, float pad = 0, StringAlignment alignment = StringAlignment.Near)
    {
        // Pixel fonts and logical coordinates stay identical on screen and bitmap targets.
        Draw.TextMid(g, text, Theme.LogicalFont(font), color, r, alignment, pad);
    }
    private static void TextAt(Graphics g, string text, Font font, Color color, float x, float y, float width, float height = 24)
        => T(g, text, font, color, new RectangleF(x, y, Math.Max(1, width), height));
    private void Button(Graphics g, string id, RectangleF r, string text, bool primary = false)
    {
        _hits[id] = r;
        Draw.Fill(g, r, primary ? Theme.Text : _hover == id ? Theme.PanelAlt : Theme.Panel, 8);
        Draw.Stroke(g, r, Theme.Stroke, 8);
        T(g, text, Theme.BodyBold, primary ? Theme.Bg : Theme.TextDim, r, alignment: StringAlignment.Center);
    }
    private void Titlebar(Graphics g, float w)
    {
        DrawIcon(g, "settings", new RectangleF(w - 168, 16, 32, 32));
        DrawIcon(g, "events", new RectangleF(w - 128, 16, 32, 32));
        DrawIcon(g, "minimize", new RectangleF(w - 88, 16, 32, 32));
        DrawIcon(g, "close", new RectangleF(w - 48, 16, 32, 32));
    }
    private void DrawIcon(Graphics g, string id, RectangleF r)
    {
        _hits[id] = r;
        if (_hover == id) Draw.Fill(g, r, Theme.PanelAlt, 8);
        using var pen = new Pen(Theme.TextMuted, 1.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        float x = r.X + 9, y = r.Y + 9;
        if (id == "close") { g.DrawLine(pen, x + 2, y + 2, x + 12, y + 12); g.DrawLine(pen, x + 12, y + 2, x + 2, y + 12); }
        else if (id == "minimize") g.DrawLine(pen, x + 1, y + 8, x + 13, y + 8);
        else for (int i = 0; i < 3; i++)
        {
            float yy = y + 2 + i * 5; g.DrawLine(pen, x, yy, x + 14, yy);
            if (id == "settings") Draw.Circle(g, x + (i == 1 ? 10 : 4), yy, 2, Theme.TextDim);
        }
    }
    private void Sidebar(Graphics g, float h)
    {
        Draw.Fill(g, new RectangleF(0, 0, 252, h), Theme.Side);
        using var pen = new Pen(Theme.Stroke); g.DrawLine(pen, 251, 0, 251, h);
        TextAt(g, "VTR", Theme.Brand, Theme.Text, 24, 24, 100, 28);
        TextAt(g, "VOICE TERMINAL", Theme.Tiny, Theme.TextFaint, 24, 56, 204);
        Draw.Circle(g, 29, 110, 3, Theme.TextMuted);
        TextAt(g, _demo ? "炎黄" : _ctl.Callsign is { Length: > 0 } name ? name : "尚未登录", Theme.BodyBold, Theme.TextDim, 44, 96, 184);
        TextAt(g, _state, Theme.Tiny, Theme.TextFaint, 44, 120, 184);
        float bottom = h - 136;
        var clip = g.Save(); g.SetClip(new RectangleF(12, 168, 228, Math.Max(1, bottom - 180)));
        float y = 168 - _channelScroll;
        var channels = _ctl.Channels.ToList();
        if (_demo) channels = new() { new("demo-ch", "公共频道", "voice", "public", 50, true, true, false), new("squad", "行动小队", "voice", "public", 50, true, true, false), new("demo-b1", "全体广播", "broadcast", "public", 80, true, false, false), new("demo-b2", "玩家指挥部", "broadcast", "public", 60, true, false, false) };
        foreach (bool broadcast in new[] { false, true })
        {
            TextAt(g, broadcast ? "广播只收" : "小队频道", Theme.Tiny, Theme.TextFaint, 24, y, 204); y += 32;
            foreach (var channel in channels.Where(c => (c.Kind == "broadcast") == broadcast))
            {
                var r = new RectangleF(16, y, 220, 40); bool selected = channel.Id == _channelId;
                if (selected || _hover == "channel:" + channel.Id) Draw.Fill(g, r, Theme.Panel, 8);
                if (selected) Draw.Fill(g, new RectangleF(16, y + 12, 3, 16), Theme.Text, 1);
                TextAt(g, channel.Name, Theme.Body, selected ? Theme.Text : Theme.TextDim, 32, y, 150, 40);
                T(g, broadcast ? "RX" : _members.Count(m => m.ChannelId == channel.Id).ToString(), Theme.NumSmall, Theme.TextMuted, new RectangleF(188, y, 32, 40), alignment: StringAlignment.Far);
                if (r.Y >= 168 && r.Bottom <= bottom - 12) _hits["channel:" + channel.Id] = r;
                y += 44;
            }
            y += 20;
        }
        g.Restore(clip);
        g.DrawLine(pen, 24, bottom, 228, bottom);
        TextAt(g, _vr.IsInitialized ? "SteamVR · 已连接" : "SteamVR · 未连接", Theme.Small, Theme.TextMuted, 24, bottom + 16, 204);
        TextAt(g, $"上行 {_voice.FramesSent * 960L / 1048576d:0.0} MB", Theme.NumSmall, Theme.TextFaint, 24, bottom + 44, 204);
        TextAt(g, $"{(_demo ? 3 : _voice.RoomCount)} 个房间 · 私有 {PrivateMb()} MB", Theme.Tiny, Theme.TextFaint, 24, bottom + 72, 204);
    }
    private void Welcome(Graphics g, float w, float h)
    {
        float x = 284, width = w - x - 32;
        TextAt(g, "准备就绪", Theme.Tiny, Theme.TextMuted, x, 104, width);
        TextAt(g, "加入频道，保持联络", Theme.H1, Theme.Text, x, 144, width, 56);
        TextAt(g, "使用呼号连接服务器，与小队共享同一个频道。", Theme.Body, Theme.TextMuted, x, 216, width);
        TextAt(g, "匿名连接无需账号，也可以使用令牌或账号登录。", Theme.Small, Theme.TextFaint, x, 248, width);
        Button(g, "connect", new RectangleF(x, 312, 168, 48), "连接服务器", true);
        TextAt(g, _cfg.ServerApi, Theme.NumSmall, Theme.TextFaint, x, 376, width);
    }
    private List<ControlClient.Member> Members()
    {
        var result = _members.Where(m => m.ChannelId == _channelId).ToList();
        if (_ctl.Sid != null && _channelId != null && result.All(m => m.Identity != _ctl.Identity))
            result.Insert(0, new(_ctl.Identity ?? "", _ctl.Callsign, _channelId, _channelName));
        return result;
    }
    private bool Speaking(ControlClient.Member member)
        => (member.Identity == _ctl.Identity && _ptt.IsOn) || (_demo && member.Identity == "a") ||
            _lastAudio.Any(k => k.Key.EndsWith("|" + member.Identity, StringComparison.Ordinal) && DateTime.UtcNow - k.Value < TimeSpan.FromMilliseconds(600));
    private void Context(Graphics g, float w, float h)
    {
        float x = 284, width = w - x - 32;
        var members = Members();
        TextAt(g, $"CH {_channelNo:00} · VOICE", Theme.NumSmall, Theme.TextMuted, x, 88, width);
        TextAt(g, _channelName.Length == 0 ? "选择一个频道" : _channelName, Theme.H1, Theme.Text, x, 120, width, 56);
        TextAt(g, $"{members.Count} 人在线 · 绑定 {_bindings.Count} 个广播", Theme.Small, Theme.TextMuted, x, 188, width);
        TextAt(g, "成员", Theme.Tiny, Theme.TextFaint, x, 244, width);
        using var font = new Font(Theme.UiFont, 12.5f, GraphicsUnit.Pixel);
        var labels = members.Take(8).Select(member => member.Name +
            (member.Identity == _ctl.Identity || (_demo && member.Identity == "me") ? " · 你" : "")).ToArray();
        var desired = members.Take(8).Select((member, i) => g.MeasureString(labels[i], font).Width + (Speaking(member) ? 88 : 56)).ToArray();
        var placement = _layout.ArrangeMembers(desired, members.Count);
        for (int i = 0; i < placement.Visible.Length; i++)
        {
            var member = members[i]; bool speaking = Speaking(member);
            var r = placement.Visible[i];
            Draw.Fill(g, r, speaking ? Theme.AccentBg : Theme.Panel, 10);
            Draw.Stroke(g, r, speaking ? Theme.AccentDim : Theme.Stroke, 10);
            Draw.Circle(g, r.X + 20, r.Y + 20, 12, speaking ? Theme.Accent : Theme.Stroke);
            var initial = System.Globalization.StringInfo.GetNextTextElement(string.IsNullOrEmpty(member.Name) ? "?" : member.Name);
            T(g, initial, Theme.Small, speaking ? Theme.Bg : Theme.TextDim, new RectangleF(r.X + 8, r.Y + 8, 24, 24), alignment: StringAlignment.Center);
            TextAt(g, labels[i], Theme.Body, Theme.TextDim, r.X + 40, r.Y, r.Width - (speaking ? 76 : 48), 40);
            if (speaking) TextAt(g, "TX", Theme.NumSmall, Theme.Accent, r.Right - 30, r.Y, 24, 40);
            _chips.Add((r, member));
        }
        if (placement.Overflow is { } more)
            T(g, $"+{members.Count - 8} 人", Theme.Small, Theme.TextMuted, more, alignment: StringAlignment.Center);
        DrawDock(g, w, h);
    }
    private void DrawDock(Graphics g, float w, float h)
    {
        // Two rows avoid competing minimum widths at 960 logical pixels.
        float x = 284, width = w - x - 32, y = h - 184;
        Draw.Fill(g, new RectangleF(252, y, w - 252, 184), Theme.Side);
        using var pen = new Pen(Theme.Stroke); g.DrawLine(pen, 252, y, w, y);
        var ptt = _layout.Ptt; _hits["ptt"] = ptt;
        Draw.Fill(g, ptt, _ptt.IsOn ? Theme.AccentBg : Theme.Panel, 14);
        Draw.Stroke(g, ptt, _ptt.IsOn ? Theme.AccentDim : Theme.Stroke, 14);
        string timer = (DateTime.UtcNow - _txSince).ToString(@"mm\:ss");
        TextAt(g, _ptt.IsOn ? "正在发射 " + timer : "按住说话", Theme.Ptt, _ptt.IsOn ? Theme.Accent : Theme.Text, x + 16, y + 36, 208, 28);
        TextAt(g, "鼠标按住 / 空格 · 松开结束", Theme.Tiny, Theme.TextMuted, x + 16, y + 72, 208);
        float mx = x + 264, mw = width - 264;
        TextAt(g, "麦克风", Theme.Small, Theme.TextMuted, mx, y + 28, mw * .55f);
        T(g, _micLevel < .0001f ? "无输入" : $"{20 * Math.Log10(_micLevel):0} dB", Theme.NumSmall, Theme.TextFaint, new RectangleF(mx + mw * .55f, y + 28, mw * .45f, 24), alignment: StringAlignment.Far);
        Draw.Bar(g, new RectangleF(mx, y + 64, mw, 6), Math.Clamp(_micLevel * 6, 0, 1), _ptt.IsOn ? Theme.Accent : Theme.TextMuted, Theme.Stroke);
        TextAt(g, $"{(_demo ? 3 : _voice.RoomCount)} 个房间 · 按住即可发言", Theme.Tiny, Theme.TextFaint, mx, y + 84, mw);
        var bgm = _layout.Bgm; _hits["bgm"] = bgm;
        if (_hover == "bgm") Draw.Fill(g, bgm, Theme.Panel, 8);
        var playback = _bgm.Playback;
        string track = playback?.AssetId == null ? "未播放" : _bgm.Assets.FirstOrDefault(a => a.Id == playback.AssetId)?.Name ?? "音频";
        TextAt(g, "BGM", Theme.NumSmall, Theme.TextFaint, x, bgm.Y, 48, 40);
        TextAt(g, track, Theme.Body, Theme.TextDim, x + 56, bgm.Y, Math.Max(40, width - 310), 40);
        string detail = "打开播放列表  ›";
        if (playback?.AssetId != null)
        {
            var elapsed = TimeSpan.FromSeconds(Math.Max(0, DateTimeOffset.UtcNow.ToUnixTimeSeconds() - playback.StartedAt + playback.OffsetMs / 1000d));
            detail = $"{elapsed:mm\\:ss} · {playback.By}  ›";
        }
        T(g, detail, Theme.Small, Theme.TextMuted, new RectangleF(x + width - 240, bgm.Y, 240, 40), alignment: StringAlignment.Far);
    }
    private void Drawer(Graphics g, float w, float h)
    {
        float x = w - 320 * _drawerProgress;
        Draw.Fill(g, new RectangleF(x, 64, 320, h - 64), Theme.Side);
        Draw.Stroke(g, new RectangleF(x, 64, 320, h - 64), Theme.Stroke);
        TextAt(g, "最近事件", Theme.H2, Theme.Text, x + 24, 88, 220, 32);
        Button(g, "drawer-close", new RectangleF(x + 264, 88, 32, 32), "×");
        var saved = g.Save(); g.SetClip(new RectangleF(x + 16, 144, 288, h - 168));
        float y = 144;
        foreach (var line in _events.AsEnumerable().Reverse().Skip(_eventScroll))
        {
            var parts = line.Split('|', 2);
            TextAt(g, parts[0], Theme.NumSmall, Theme.TextFaint, x + 24, y, 272);
            TextAt(g, parts.Length > 1 ? parts[1] : "", Theme.Small, Theme.TextDim, x + 24, y + 24, 272);
            y += 72; if (y > h) break;
        }
        if (_events.Count == 0) TextAt(g, "连接后，事件会显示在这里", Theme.Small, Theme.TextFaint, x + 24, 144, 272);
        g.Restore(saved);
    }
    private void Management(Graphics g)
    {
        Draw.Fill(g, _managementRect, Theme.PanelAlt, 10); Draw.Stroke(g, _managementRect, Theme.Stroke, 10);
        string[] labels = { "禁言", "解除禁言", "移到我的频道", "踢出 · 24 小时" };
        for (int i = 0; i < labels.Length; i++) Button(g, "manage:" + i, new RectangleF(_managementRect.X + 8, _managementRect.Y + 8 + i * 40, 184, 36), labels[i]);
    }
    private static int PrivateMb()
    { using var process = Process.GetCurrentProcess(); return (int)(process.PrivateMemorySize64 / 1048576); }
    private PointF Logical(Point p) => new(p.X / _scale, p.Y / _scale);
    private string Hit(Point location)
    {
        var p = Logical(location);
        if (_management != null) return _hits.Reverse().FirstOrDefault(k => k.Key.StartsWith("manage:") && k.Value.Contains(p)).Key ?? "dismiss";
        if (_drawerProgress > 0 && p.X >= ClientSize.Width / _scale - 320 * _drawerProgress && p.Y >= 64)
            return _hits.GetValueOrDefault("drawer-close").Contains(p) ? "drawer-close" : "drawer-body";
        return _hits.Reverse().FirstOrDefault(k => k.Value.Contains(p)).Key ?? "";
    }
    protected override void OnMouseMove(MouseEventArgs e)
    { base.OnMouseMove(e); _hover = Hit(e.Location); Cursor = _hover.Length > 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = ""; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Right && !_drawerOpen)
        {
            var member = _chips.FirstOrDefault(c => c.Rect.Contains(Logical(e.Location))).Member;
            if (member != null && _ctl.Channels.FirstOrDefault(c => c.Id == _channelId)?.CanManage == true)
            {
                ReleasePtt(); _management = member;
                var point = Logical(e.Location);
                _managementRect = new RectangleF(Math.Min(point.X, ClientSize.Width / _scale - 208), Math.Min(point.Y, ClientSize.Height / _scale - 184), 200, 176);
                Invalidate();
            }
            return;
        }
        if (e.Button != MouseButtons.Left) return;
        _pressed = Hit(e.Location);
        if (_pressed == "ptt" && CanTransmit) { _mousePtt = true; Capture = true; UpdateManualPtt(); }
    }
    protected override async void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e); string action = Hit(e.Location); string pressed = _pressed; _pressed = "";
        _mousePtt = false; Capture = false; UpdateManualPtt();
        if (e.Button != MouseButtons.Left || action != pressed) return;
        try { await ActivateAsync(action); }
        catch (Exception ex) { Toast("操作失败：" + ex.Message); }
    }
    private async Task ActivateAsync(string action)
    {
        switch (action)
        {
            case "close": Close(); break;
            case "minimize": ReleasePtt(); WindowState = FormWindowState.Minimized; break;
            case "events": _drawerOpen = !_drawerOpen; break;
            case "drawer-close": _drawerOpen = false; break;
            case "connect": await ConnectAsync(); break;
            case "settings":
                ReleasePtt(); using (var dlg = new SettingsDialog(_cfg, _audio, _ptt, _vr, _bgm)) dlg.ShowDialog(this);
                Push("设置已更新"); break;
            case "bgm":
                ReleasePtt();
                if (_bindings.Count == 0) { Toast("当前频道没有绑定广播"); break; }
                if (_playlist != null) { _playlist.Activate(); break; }
                _playlist = new BgmForm(_bgm, _bindings.Select(b => (b.ChannelId, b.Name)).ToList(), _operations);
                _playlist.FormClosed += (_, _) => _playlist = null; _playlist.Show(this); break;
            case "dismiss": _management = null; break;
            default:
                if (action.StartsWith("channel:"))
                {
                    var channel = _ctl.Channels.FirstOrDefault(c => c.Id == action[8..]);
                    if (channel != null) { _playlist?.Close(); await JoinChannelAsync(channel); }
                }
                else if (action.StartsWith("manage:") && _management is { } member)
                {
                    _management = null;
                    switch (action)
                    {
                        case "manage:0": await _ctl.MuteAsync(member.Identity, member.ChannelId, true); break;
                        case "manage:1": await _ctl.MuteAsync(member.Identity, member.ChannelId, false); break;
                        case "manage:2": if (_channelId != null) await _ctl.MoveAsync(member.Identity, _channelId); break;
                        case "manage:3": await _ctl.KickAsync(member.Identity, 24, "管理员操作"); break;
                    }
                    Push("管理操作完成 · " + member.Name);
                }
                break;
        }
        Invalidate();
    }
    private void UpdateManualPtt()
    { _ptt.ManualPtt = CanTransmit && (_mousePtt || _keyPtt); _ptt.Update(_snapshot); Invalidate(); }
    private void ReleasePtt()
    { _mousePtt = _keyPtt = false; _ptt.ManualPtt = false; _ptt.ForceOff("松开 / 窗口失焦"); }
    protected override void OnMouseCaptureChanged(EventArgs e)
    { base.OnMouseCaptureChanged(e); if (!Capture) { _mousePtt = false; UpdateManualPtt(); } }
    protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); ReleasePtt(); }
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Space && CanTransmit) { _keyPtt = true; UpdateManualPtt(); return true; }
        if (keyData == Keys.Escape) { _drawerOpen = false; _management = null; ReleasePtt(); Invalidate(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }
    protected override void OnKeyUp(KeyEventArgs e)
    { base.OnKeyUp(e); if (e.KeyCode == Keys.Space) { _keyPtt = false; UpdateManualPtt(); } }
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e); var p = Logical(e.Location);
        if (_drawerOpen && p.X > ClientSize.Width / _scale - 320)
            _eventScroll = Math.Clamp(_eventScroll - Math.Sign(e.Delta), 0, Math.Max(0, _events.Count - 1));
        else if (p.X < 252)
            _channelScroll = Math.Clamp(_channelScroll - Math.Sign(e.Delta) * 44, 0, Math.Max(0, _ctl.Channels.Count * 44 + 128 - (int)(ClientSize.Height / _scale - 316)));
        Invalidate();
    }
    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg != 0x84 || m.Result != (IntPtr)1) return;
        long packed = m.LParam.ToInt64(); var p = PointToClient(new Point((short)packed, (short)(packed >> 16)));
        if (p.Y < 64 * _scale && Hit(p).Length == 0) m.Result = (IntPtr)2;
    }
    public void DemoPopulate(string fixture = "demo")
    {
        _demo = true; _state = "已连接"; _channelId = "demo-ch"; _channelName = "公共频道"; _channelNo = 1;
        _bindings = new() { new("demo-b1", "全体广播", 80, "t"), new("demo-b2", "玩家指挥部", 60, "t") };
        string[] names = { "炎黄", "栗子", "雷子", "Kestrel", "阿岚", "老鹰", "小满", "北风" };
        _members = names.Select((name, index) => new ControlClient.Member(index == 0 ? "me" : ((char)('a' + index - 1)).ToString(), name, "demo-ch", "公共频道")).ToList();
        _bgm.ChannelId = "demo-b1"; _bgm.Assets.Add(new("demo1", "战斗 BGM.mp3", "h1", 5500000));
        _bgm.PlaybackOverride(new("demo1", DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 134, 0, false, "导演"));
        if (fixture == "demo-many")
            _members.AddRange(Enumerable.Range(0, 24).Select(i => new ControlClient.Member("extra" + i, "队员" + i, "demo-ch", "公共频道")));
        if (fixture == "demo-long")
        {
            _channelName = "特别长的频道名称 · 应当在标题区域内截断而不覆盖其他元素";
            _members = _members.Select(m => m with { Name = "很长的中文呼号和 English Callsign " + m.Name }).ToList();
        }
        if (fixture == "demo-drawer") { _drawerOpen = true; _drawerProgress = 1; }
        Push("已连接 · 3 个房间"); Push("切换到公共频道 · 绑定 2 个广播"); Push("栗子开始发言");
    }
    public async Task AutoConnectAsync(string api)
    {
        _ctl.BaseUrl = api;
        var result = await _ctl.JoinAnonAsync(string.IsNullOrWhiteSpace(_cfg.Callsign) ? "界面自检" : _cfg.Callsign);
        _state = "已连接"; Push("已加入服务器 · " + result.Callsign);
        var channel = result.Channels.FirstOrDefault(c => c.Kind != "broadcast");
        if (channel != null) await JoinChannelAsync(channel);
        await PollAsync();
    }
    protected override async void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (_closed || RenderOnly) return;
        e.Cancel = true; if (_closing) return;
        ReleasePtt(); _closing = true; _ptt.Enabled = false; _tick.Stop(); _playlist?.Close();
        await _operations.WaitAsync();
        try { await _voice.DisposeAsync(); await _ctl.LeaveAsync(); }
        catch (Exception ex) { Log.Crash(ex); }
        finally { _operations.Release(); _closed = true; Close(); }
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { _tick.Dispose(); _bgm.Dispose(); _audio.Dispose(); _vr.Dispose(); _ctl.Dispose(); }
        base.Dispose(disposing);
    }
}
