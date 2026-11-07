using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing.Drawing2D;
using VTR.Config;
using VTR.Services;
using VTR.UI;

namespace VTR;

public sealed partial class MainForm : Form
{
    private readonly SemaphoreSlim _operations = new(1, 1);
    private readonly AppConfig _cfg = AppConfig.Load();
    private readonly ControlClient _ctl = new();
    private readonly RoomVoice _voice = new();
    private readonly AudioService _audio = new();
    private readonly VrInputService _vr = new();
    private readonly PttController _ptt = new();
    private readonly BgmService _bgm = new();
    private readonly Dictionary<string, BgmService> _otherMusic = new();
    private readonly System.Windows.Forms.Timer _tick = new() { Interval = 60 };
    private readonly ConcurrentDictionary<string, DateTime> _lastAudio = new();
    private readonly List<string> _events = new();
    private List<ControlClient.Member> _members = new();
    private readonly Dictionary<string, RectangleF> _hits = new();
    private readonly List<(RectangleF Rect, ControlClient.Member Member)> _chips = new();
    private string? _channelId;
    private string _recipeSignature = "";
    private string _channelName = "", _state = "未连接", _hover = "", _pressed = "", _toast = "";
    private int _channelScroll, _eventScroll, _memberScroll;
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
    private bool CanTransmit => _ctl.Sid != null && _txId != null && _talkAllowed && _voice.PublisherReady && !_emergency && !_switching && !_closing && !_inputTesting;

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
        ApplyMapping();
        _mapping.Switch += direction => { if (!_switching && !_ptt.IsOn) _ = CycleTransmitAsync(direction); };
        if (!RenderOnly) Wire();
        _tick.Tick += async (_, _) =>
        {
            float target = _drawerOpen ? 1 : 0;
            _drawerProgress += Math.Clamp(target - _drawerProgress, -.16f, .16f);
            UpdateInputs();
            bool Duck(string cid) => BgmDucking.ShouldDuck(cid, _ptt.IsOn, _txId, _lastAudio, DateTime.UtcNow);
            _bgm.SetDucked(Duck(_bgm.ChannelId));
            foreach (var music in _otherMusic.Values) music.SetDucked(Duck(music.ChannelId));
            await _bgm.SyncPlaybackAsync();
            foreach (var music in _otherMusic.Values.ToArray()) await music.SyncPlaybackAsync();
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
        _bgm.Subscribe(_voice);
        _voice.Connected += cid => Ui(() =>
        {
            _lastBgmPoll = DateTime.MinValue;
        });
        _voice.Log += message => Ui(() => Push(message));
        _voice.RemoteAudio += (key, pcm) =>
        {
            if (_closing) return;
            _audio.TouchRemote(key); _audio.PushRemote(key, pcm);
            var now = DateTime.UtcNow;
            bool started = !_lastAudio.TryGetValue(key, out var previous) || now - previous > TimeSpan.FromMilliseconds(600);
            if (pcm.Any(value => Math.Abs((int)value) > 330)) _lastAudio[key] = now;
            if (started) Ui(() =>
            {
                var member = _members.FirstOrDefault(m => key.EndsWith("|" + m.Identity, StringComparison.Ordinal));
                if (member != null) Push(member.Name + "开始发言");
            });
        };
        _voice.RemoteStarted += (key, _) => { if (!_closing) _audio.TouchRemote(key); };
        _voice.RemoteEnded += key =>
        {
            if (_closing) return;
            if (key.EndsWith("|*"))
            {
                foreach (var actual in _lastAudio.Keys.Where(k => k.StartsWith(key[..^1], StringComparison.Ordinal))) { _audio.RemoveRemote(actual); _lastAudio.TryRemove(actual, out _); }
            }
            else { _audio.RemoveRemote(key); _lastAudio.TryRemove(key, out _); }
        };
        _voice.Changed += () => Ui(Invalidate);
        _voice.ConnectionLost += () => Ui(() => { ReleasePtt(); Toast("语音连接中断 · 请松开按键并将手柄移出激活区后重试"); });
        _audio.FrameReady += frame => { if (!_closing) _voice.PushMicFrame(frame); };
        _audio.MicLevel += level => _micLevel = level;
        _ptt.Changed += on => Ui(() =>
        {
            _voice.SetTalking(on);
            if (on) _txSince = DateTime.UtcNow;
            Push(on ? "开始发言" : "结束发言");
        });
        _vr.Updated += snapshot => Ui(() => { _snapshot = snapshot; UpdateInputs(); });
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
        if (_cfg.AutoLogin && _cfg.RememberLogin) _ = TryAutoConnectAsync();
    }
    private async Task ConnectAsync()
    {
        ReleasePtt(); _talkAllowed = false;
        await _operations.WaitAsync();
        try { _playlist?.Close(); foreach (var music in _otherMusic.Values) music.Dispose(); _otherMusic.Clear(); _bgm.PlaybackOverride(new(null, 0, 0, false, null)); await _bgm.SyncPlaybackAsync(); await _voice.LeaveAllAsync(); await _ctl.LeaveAsync(); _joined.Clear(); _txId = null; _bindings.Clear(); }
        finally { _operations.Release(); }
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
            _cfg.AuthMode = dlg.AuthMode; _cfg.AuthSecret = dlg.RememberLogin ? dlg.Secret : ""; _cfg.RememberLogin = dlg.RememberLogin; _cfg.AutoLogin = dlg.AutoLogin; _cfg.Save();
            _state = "已连接"; Push("已加入服务器 · " + result.Callsign);
        });
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var channel = _ctl.Channels.FirstOrDefault(c => c.Kind != "broadcast");
        if (channel != null) { _channelId = channel.Id; _channelName = channel.Name; await JoinChannelAsync(channel); }
        Invalidate();
    }
    private Task JoinChannelAsync(ChannelInfo channel) => ChangeMembershipAsync(channel, channel.CanTransmit ? "select" : "join");
    private async Task ChangeMembershipAsync(ChannelInfo channel, string operation)
    {
        if (!CanChangeMembership(channel, operation)) return;
        _switching = true; ReleasePtt(); _ptt.Enabled = false;
        await _operations.WaitAsync();
        try
        {
            if (_closing) return;
            var recipe = operation switch
            {
                "join" => await _ctl.JoinChannelAsync(channel.Id),
                "leave" => await _ctl.LeaveChannelAsync(channel.Id),
                _ => await _ctl.SelectChannelAsync(channel.Id)
            };
            await ApplyRecipeAsync(recipe);
            Push($"{(operation == "join" ? "加入收听" : operation == "leave" ? "退出收听" : "当前发射")} · {channel.Name}");
            if (operation == "select") _feedback.Play(_cfg.Feedback, _cfg.ShortNames.GetValueOrDefault(channel.Id, channel.Name), channel.Name);
        }
        catch (Exception ex) { _talkAllowed = false; Toast("频道操作失败：" + ex.Message); }
        finally { _operations.Release(); _switching = false; if (!IsDisposed) Invalidate(); }
    }
    private static string RecipeSignature(Recipe recipe) => string.Join(";", recipe.Rooms().OrderBy(r => r.ChannelId).Select(r => $"{r.ChannelId}:{r.CanPublish}:{r.Name}:{r.Priority}"));
    private async Task ApplyRecipeAsync(Recipe recipe)
    {
        ReleasePtt(); _talkAllowed = false;
        _recipeSignature = RecipeSignature(recipe);
        if (!RenderOnly) await _voice.ApplyRecipeAsync(recipe.Rooms(), _ctl.Identity ?? "", _ctl.ServerWs ?? "");
        _txId = recipe.Talk?.ChannelId; _talkAllowed = recipe.Talk?.TalkAllowed == true;
        _joined = (recipe.Channels ?? recipe.Rooms().Select(r => r.ChannelId).ToList()).ToHashSet();
        _bindings = recipe.Bindings;
        _lastBgmPoll = DateTime.MinValue;
        _bgm.OutputDeviceNumber = _cfg.Output;
        _bgm.ApiBase = _ctl.BaseUrl; _bgm.Sid = _ctl.Sid ?? "";
        foreach (var stale in _otherMusic.Keys.Where(id => !recipe.Rooms().Any(r => r.ChannelId == id)).ToList()) { _otherMusic[stale].Dispose(); _otherMusic.Remove(stale); }
        var musicChannel = _ctl.Channels.FirstOrDefault(c => c.Id == _txId && c.Kind == "broadcast")?.Id ?? recipe.Bindings.FirstOrDefault()?.ChannelId ?? "";
        _bgm.ChannelId = musicChannel;
        if (musicChannel.Length > 0) await _bgm.LoadAsync(musicChannel);
        else { _bgm.PlaybackOverride(new(null, 0, 0, false, null)); if (!RenderOnly) await _bgm.SyncPlaybackAsync(); }
        if (!RenderOnly && _talkAllowed && !_audio.Capturing) _audio.StartCapture();
        _ptt.Enabled = CanTransmit;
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
                var session = await _ctl.SessionChannelsAsync();
                bool allowed = session.Channels.Any(c => c.Id == session.TxChannelId && c.TalkAllowed);
                var remaining = session.Channels.FirstOrDefault();
                var recipe = remaining == null ? null : await _ctl.JoinChannelAsync(remaining.Id); // idempotent recipe refresh, preserves TX
                if (session.TxChannelId != _txId || !_joined.SetEquals(session.Channels.Select(c => c.Id)) || allowed != _talkAllowed || (recipe != null && RecipeSignature(recipe) != _recipeSignature))
                {
                    ReleasePtt(); _talkAllowed = false;
                    if (recipe != null) await ApplyRecipeAsync(recipe);
                    else
                    {
                        await _voice.LeaveAllAsync(); _joined.Clear(); _txId = null; _bindings.Clear();
                        foreach (var music in _otherMusic.Values) music.Dispose(); _otherMusic.Clear();
                        _bgm.ChannelId = ""; _bgm.PlaybackOverride(new(null, 0, 0, false, null)); await _bgm.SyncPlaybackAsync();
                    }
                }
            }
            if (DateTime.UtcNow - _lastBgmPoll > TimeSpan.FromSeconds(30) && _bgm.ChannelId.Length > 0)
            {
                _lastBgmPoll = DateTime.UtcNow;
                var ids = _bindings.Select(b => b.ChannelId).Concat(_ctl.Channels.Where(c => c.Kind == "broadcast" && _joined.Contains(c.Id)).Select(c => c.Id)).Distinct().ToHashSet();
                foreach (var stale in _otherMusic.Keys.Where(id => !ids.Contains(id) || id == _bgm.ChannelId).ToList()) { _otherMusic[stale].Dispose(); _otherMusic.Remove(stale); }
                await _bgm.LoadAsync(_bgm.ChannelId);
                foreach (var id in ids.Where(id => id != _bgm.ChannelId))
                {
                    if (!_otherMusic.TryGetValue(id, out var music)) { _otherMusic[id] = music = new BgmService { ApiBase = _ctl.BaseUrl, Sid = _ctl.Sid ?? "", OutputDeviceNumber = _cfg.Output }; music.Subscribe(_voice); music.Log += message => Ui(() => Push("BGM · " + message)); }
                    if (music.OutputDeviceNumber != _cfg.Output) music.ConfigureOutput(_cfg.Output);
                    await music.LoadAsync(id);
                }
            }
        }
        catch (Exception ex) { ReleasePtt(); _talkAllowed = false; Push("刷新失败：" + ex.Message); }
        finally { _polling = false; _operations.Release(); }
    }

    // Paint and hit testing consume the same logical rectangles. Scaling happens once here.
    protected override void OnPaint(PaintEventArgs e) => PaintCore(e.Graphics, ClientSize);
    public void PaintCore(Graphics graphics, Size canvas)
    {
        Theme.Init(DeviceDpi); _scale = ConsoleLayout.Scale(canvas.Width, canvas.Height, Theme.S);
        var saved = graphics.Save();
        try
        {
            graphics.Clear(Theme.Bg); graphics.ScaleTransform(_scale, _scale);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            _hits.Clear(); _chips.Clear();
            // Fonts already contain the scale; undo it locally in the text helpers.
            float w = canvas.Width / _scale, h = canvas.Height / _scale;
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
    private bool CanChangeMembership(ChannelInfo channel, string operation)
        => new ChannelActions(Connected, _switching || _closing, false,
            _joined.Contains(channel.Id), channel.Id == _txId, channel.CanListen, channel.CanTransmit).Enabled(operation);
    private bool ActionEnabled(string id)
    {
        var selected = DisplayChannels().FirstOrDefault(c => c.Id == _channelId);
        bool canSwitch = Connected && !_switching && !_closing;
        return id switch
        {
            "join" or "leave" or "select" => selected != null && CanChangeMembership(selected, id),
            "previous" or "next" or "direct" => canSwitch && DisplayChannels().Any(c => _joined.Contains(c.Id) && c.CanTransmit && c.Id != _txId),
            "ptt" => CanTransmit,
            "members" => !_demo && Connected && (_ctl.IsAdmin),
            "admin" => !_demo && Connected && (_ctl.IsAdmin),
            "bgm" => !_demo && Connected && _ctl.Channels.Any(c => c.Kind == "broadcast" && (_joined.Contains(c.Id) || _bindings.Any(b => b.ChannelId == c.Id))),
            "connect" => !_switching && !_closing,
            _ => !_closing
        };
    }
    private void Button(Graphics g, string id, RectangleF r, string text, bool primary = false)
    {
        bool enabled = ActionEnabled(id);
        if (enabled) _hits[id] = r;
        bool selected = (id == "lobby" && !_vrPage) || (id == "vr" && _vrPage);
        Draw.Fill(g, r, enabled && primary ? Theme.AccentBg : selected || (enabled && _hover == id) ? Theme.PanelAlt : Theme.Panel, 8);
        Draw.Stroke(g, r, selected ? Theme.TextMuted : Theme.Stroke, 8);
        if (selected) Draw.Fill(g, new RectangleF(r.X, r.Y + 10, 3, r.Height - 20), Theme.TextDim, 1);
        T(g, text, Theme.BodyBold, !enabled ? Theme.TextFaint : primary ? Theme.Accent : Theme.TextDim, r, alignment: StringAlignment.Center);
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
    private List<ControlClient.Member> Members()
    {
        var result = _members.Where(m => m.ChannelId == _channelId).ToList();
        if (_ctl.Sid != null && _channelId != null && _joined.Contains(_channelId) && result.All(m => m.Identity != _ctl.Identity))
            result.Insert(0, new(_ctl.Identity ?? "", _ctl.Callsign, _channelId, _channelName));
        return result;
    }
    private bool Speaking(ControlClient.Member member)
        => (member.Identity == _ctl.Identity && _ptt.IsOn) || (_demo && member.Identity == "a") ||
            _lastAudio.Any(k => k.Key.EndsWith("|" + member.Identity, StringComparison.Ordinal) && DateTime.UtcNow - k.Value < TimeSpan.FromMilliseconds(600));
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
        string[] labels = { "禁言当前频道", "解除禁言", "移出服务器（不封禁）", "封禁服务器 · 24 小时" };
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
            if (member != null && (_ctl.IsAdmin))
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
        if (_pressed == "ptt") { _mousePtt = true; Capture = true; UpdateManualPtt(); }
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
        if (!ActionEnabled(action)) return;
        switch (action)
        {
            case "close": Close(); break;
            case "minimize": ReleasePtt(PttSource.KEYBOARD); ReleasePtt(PttSource.MOUSE); WindowState = FormWindowState.Minimized; break;
            case "events": _drawerOpen = !_drawerOpen; break;
            case "drawer-close": _drawerOpen = false; break;
            case "connect": await ConnectAsync(); break;
            case "lobby": _vrPage = false; break;
            case "vr": _vrPage = true; break;
            case "emergency": _emergency = !_emergency; ReleasePtt(); UpdateInputs(); break;
            case "next": await CycleTransmitAsync(1); break;
            case "previous": await CycleTransmitAsync(-1); break;
            case "input":
                ReleasePtt(); _inputTesting = true;
                try { using var dlg = new InputDialog(_cfg, () => _snapshot); dlg.ShowDialog(this); }
                finally { _inputTesting = false; ApplyMapping(); } break;
            case "members":
                ReleasePtt(); using (var dlg = new MembersDialog(_ctl)) dlg.ShowDialog(this); break;
            case "direct":
                var menu = new ContextMenuStrip { BackColor = Theme.Panel, ForeColor = Theme.Text };
                foreach (var candidate in _ctl.Channels.Where(c => _joined.Contains(c.Id) && c.CanTransmit))
                { var c = candidate; menu.Items.Add(c.Name, null, async (_, _) => await ChangeMembershipAsync(c, "select")).Enabled = CanChangeMembership(c, "select"); }
                if (menu.Items.Count == 0) menu.Items.Add("请先加入可发射频道").Enabled = false;
                menu.Closed += (_, _) => menu.Dispose(); menu.Show(this, PointToClient(Cursor.Position)); break;
            case "admin":
                ReleasePtt();
                using (var dlg = new ChannelEditorDialog(_ctl)) dlg.ShowDialog(this);
                _cfg.ShortNames = Config.AppConfig.Load().ShortNames;
                await _ctl.RefreshChannelsAsync(); break;
            case "join": case "leave": case "select":
                var selected = _ctl.Channels.FirstOrDefault(c => c.Id == _channelId);
                if (selected != null) await ChangeMembershipAsync(selected, action); break;
            case "settings":
                ReleasePtt(); using (var dlg = new SettingsDialog(_cfg, _audio, _ptt, _vr, _bgm, () => { using var admin = new ChannelEditorDialog(_ctl); admin.ShowDialog(this); })) dlg.ShowDialog(this);
                _cfg.ShortNames = Config.AppConfig.Load().ShortNames; ApplyMapping(); Push("设置已更新"); break;
            case "bgm":
                ReleasePtt();
                var broadcastChoices = _ctl.Channels.Where(c => c.Kind == "broadcast" && (_joined.Contains(c.Id) || _bindings.Any(b => b.ChannelId == c.Id))).Select(c => (c.Id, c.Name)).ToList();
                if (broadcastChoices.Count == 0) { Toast("加入频道后可查看关联广播"); break; }
                if (_playlist != null) { _playlist.Activate(); break; }
                _playlist = new BgmForm(_bgm, broadcastChoices, _operations, () => _members, id => _joined.Contains(id), () => _ctl.IsAdmin);
                _playlist.FormClosed += (_, _) => _playlist = null; _playlist.Show(this); break;
            case "dismiss": _management = null; break;
            default:
                if (action.StartsWith("channel:"))
                {
                    var channel = _ctl.Channels.FirstOrDefault(c => c.Id == action[8..]);
                    if (channel != null) { _channelId = channel.Id; _channelName = channel.Name; _memberScroll = 0; }
                }
                else if (action.StartsWith("manage:") && _management is { } member)
                {
                    _management = null;
                    switch (action)
                    {
                        case "manage:0": await _ctl.MuteAsync(member.Identity, member.ChannelId, true); break;
                        case "manage:1": await _ctl.MuteAsync(member.Identity, member.ChannelId, false); break;
                        case "manage:2":
                            if (MessageBox.Show(this, $"将 {member.Name} 从服务器所有频道移出，不封禁？", "确认移出", MessageBoxButtons.OKCancel) == DialogResult.OK) await _ctl.KickAsync(member.Identity, 0, "现场移出"); break;
                        case "manage:3":
                            if (MessageBox.Show(this, $"封禁 {member.Name} 24 小时并从所有频道移出？", "确认封禁", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) == DialogResult.OK) await _ctl.KickAsync(member.Identity, 24, "管理员操作"); break;
                    }
                    Push("管理操作完成 · " + member.Name);
                }
                break;
        }
        Invalidate();
    }
    private void UpdateManualPtt()
    { _ptt.ManualPtt = CanTransmit && (_mousePtt || _keyPtt); UpdateInputs(); Invalidate(); }
    private void ReleasePtt(PttSource source = PttSource.ALL)
    {
        if (source is PttSource.ALL or PttSource.VR) { _ptt.ForceOff("安全停发"); return; }
        if (source == PttSource.KEYBOARD) _keyPtt = false;
        if (source == PttSource.MOUSE) _mousePtt = false;
        _ptt.ManualPtt = _mousePtt || _keyPtt;
        UpdateInputs();
    }
    protected override void OnMouseCaptureChanged(EventArgs e)
    { base.OnMouseCaptureChanged(e); if (!Capture) { _mousePtt = false; UpdateManualPtt(); } }
    protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); ReleasePtt(PttSource.KEYBOARD); ReleasePtt(PttSource.MOUSE); }
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Space) { _keyPtt = true; UpdateManualPtt(); return true; }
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
        else if (p.X < 220)
            _channelScroll = Math.Clamp(_channelScroll - Math.Sign(e.Delta) * 44, 0, Math.Max(0, DisplayChannels().Count * 68 + 120 - (int)(ClientSize.Height / _scale - 338)));
        else _memberScroll = Math.Clamp(_memberScroll - Math.Sign(e.Delta), 0, Math.Max(0, Members().Count - 1));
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
        _demo = true; _txId = "demo-ch"; _joined = new() { "demo-ch", "squad" }; _vrPage = fixture == "demo-vr"; _state = "已连接"; _channelId = "demo-ch"; _channelName = "绿队";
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
        if (channel != null) { _channelId = channel.Id; _channelName = channel.Name; await JoinChannelAsync(channel); }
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
        if (disposing) { _tick.Dispose(); foreach (var music in _otherMusic.Values) music.Dispose(); _feedback.Dispose(); _bgm.Dispose(); _audio.Dispose(); _vr.Dispose(); _ctl.Dispose(); }
        base.Dispose(disposing);
    }
}
