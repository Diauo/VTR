using System.Diagnostics;
using System.Drawing.Drawing2D;
using VTR.Config;
using VTR.Services;
using VTR.UI;

namespace VTR;

/// <summary>
/// VTR 1.0 主窗口（方案 A · 极简控制台）。
/// 全部自绘：左侧频道栏 + 中间频道上下文 + 底部 PTT 坞 + 右侧事件抽屉。
/// </summary>
public sealed class MainForm : Form
{
    // ---------------- 服务 ----------------
    private readonly AppConfig _cfg = AppConfig.Load();
    private readonly ControlClient _ctl = new();
    private readonly RoomVoice _voice = new();
    private readonly AudioService _audio = new();
    private readonly VrInputService _vr = new();
    private readonly PttController _ptt = new();
    private readonly BgmService _bgm = new();

    private readonly System.Windows.Forms.Timer _tick = new() { Interval = 60 };
    private readonly Dictionary<string, DateTime> _lastAudio = new();
    private readonly List<string> _events = new();
    private List<ControlClient.Member> _members = new();

    // ---------------- 状态 ----------------
    private string? _channelId;
    private string _channelName = "";
    private int _channelNo;
    private List<BindingTarget> _bindings = new();
    private string _state = "未连接";
    private Color _stateColor = Theme.TextFaint;
    private bool _connecting;
    private bool _drawerOpen;
    private bool _demo;
    private bool _pttDown;
    private DateTime _txSince = DateTime.MinValue;
    private float _micLevel;
    private float _micPeak = 0.5f;
    private DateTime _lastMembersPoll = DateTime.MinValue;
    private DateTime _lastBgmPoll = DateTime.MinValue;
    private string _toast = "";
    private DateTime _toastUntil = DateTime.MinValue;

    // ---------------- 布局缓存（供命中测试）----------------
    private RectangleF _pttRect, _drawerBtn, _connectBtn, _settingsBtn, _bgmBtn;
    private readonly List<(RectangleF Rect, ChannelInfo Ch)> _rows = new();
    private readonly List<(RectangleF Rect, ControlClient.Member M)> _chips = new();
    private string _hover = "";
    private float _anim;

    /// <summary>离屏渲染模式：不启动音频/VR/网络，只画界面。</summary>
    public static bool RenderOnly { get; set; }

    public MainForm()
    {
        Text = "VTR 虚拟战术无线电";
        AutoScaleMode = AutoScaleMode.None;      // 布局自己按 DPI 算，交给 WinForms 会双重缩放
        FormBorderStyle = FormBorderStyle.None;
        BackColor = Theme.Bg;
        Theme.Init(DeviceDpi);                   // 先定缩放系数，再定窗口大小
        ApplySize();
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        StartPosition = FormStartPosition.CenterScreen;

        if (!RenderOnly)
        {
            Wire();
            _tick.Start();
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        var before = Theme.S;
        Theme.Init(DeviceDpi);
        if (Math.Abs(before - Theme.S) > 0.01f)          // 句柄创建后拿到真实 DPI，重设窗口尺寸
        {
            ApplySize();
            Invalidate();
        }
    }

    /// <summary>按 DPI 取窗口尺寸，并保证不超出屏幕可用区（高缩放下 1120×760 会撑出屏幕）。</summary>
    /// <summary>模拟渲染用：强制工作区尺寸，便于在固定分辨率下检查布局。</summary>
    public static Size? SimulatedWorkArea { get; set; }

    private void ApplySize()
    {
        var want = new Size(Theme.Px(1120), Theme.Px(760));
        var wa = SimulatedWorkArea is { Width: > 0 } sim
            ? new Rectangle(Point.Empty, sim)
            : (Screen.FromPoint(Cursor.Position) ?? Screen.PrimaryScreen!).WorkingArea;
        int w = Math.Min(want.Width, wa.Width - Theme.Px(32));
        int h = Math.Min(want.Height, wa.Height - Theme.Px(32));
        ClientSize = new Size(w, h);
        MinimumSize = new Size(Math.Min(Theme.Px(940), w), Math.Min(Theme.Px(640), h));
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        Theme.Init(e.DeviceDpiNew);
        ApplySize();
        Invalidate();
    }

    // ================================================================ 服务装配
    private void Wire()
    {
        _ctl.BaseUrl = _cfg.ServerApi;

        _voice.Log += m => Ui(() => { Push(m); Invalidate(); });
        _voice.RemoteAudio += (key, pcm) =>
        {
            _audio.TouchRemote(key);
            _audio.PushRemote(key, pcm);
            _lastAudio[key] = DateTime.UtcNow;
        };
        _voice.RemoteStarted += (key, _) => _audio.TouchRemote(key);
        _voice.RemoteEnded += key => { _audio.RemoveRemote(key); _lastAudio.Remove(key); };
        _voice.Changed += () => Ui(Invalidate);

        _audio.FrameReady += f => _voice.PushMicFrame(f);
        _audio.MicLevel += lv => _micLevel = lv;

        _ptt.Changed += on => Ui(() =>
        {
            _voice.SetTalking(on);
            _bgm.SetDucked(on);
            if (on) _txSince = DateTime.UtcNow;
            Invalidate();
        });

        _vr.Updated += s => _ptt.Update(s);

        _bgm.Changed += () => Ui(Invalidate);
        _bgm.Log += m => Ui(() => Push("BGM " + m));

        _audio.StartPlayback();
        _vr.Start();
    }

    private void Ui(Action a)
    {
        if (IsDisposed) return;
        if (InvokeRequired) { try { BeginInvoke(a); } catch { } } else a();
    }

    private void Push(string line)
    {
        _events.Add($"{DateTime.Now:HH:mm:ss}|{line}");
        if (_events.Count > 200) _events.RemoveRange(0, 100);
    }

    private void Toast(string s)
    {
        _toast = s; _toastUntil = DateTime.UtcNow.AddSeconds(2.4); Invalidate();
    }

    // ================================================================ 连接
    private async Task ConnectAsync()
    {
        if (_connecting) return;
        using var dlg = new ConnectDialog(_cfg);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        _connecting = true;
        _state = "连接中…"; _stateColor = Theme.Warn; Invalidate();
        try
        {
            _cfg.ServerApi = dlg.Server; _cfg.Callsign = dlg.Callsign;
            _cfg.AuthMode = dlg.AuthMode; _cfg.AuthSecret = dlg.Secret; _cfg.Save();
            _ctl.BaseUrl = dlg.Server;

            var r = dlg.AuthMode switch
            {
                1 => await _ctl.JoinTokenAsync(dlg.Secret, dlg.Callsign),
                2 => await _ctl.JoinAccountAsync(dlg.User, dlg.Password, dlg.Callsign),
                _ => await _ctl.JoinAnonAsync(dlg.Callsign)
            };
            _state = "已连接"; _stateColor = Theme.Accent;
            Push($"已加入服务器 · {r.Callsign}");
            if (r.Channels.Count > 0) await JoinChannelAsync(r.Channels[0]);
        }
        catch (Exception ex)
        {
            _state = "连接失败"; _stateColor = Theme.Bad;
            Push("连接失败：" + ex.Message);
            Toast(ex.Message);
        }
        finally { _connecting = false; Invalidate(); }
    }

    private async Task JoinChannelAsync(ChannelInfo ch)
    {
        try
        {
            _ptt.ForceOff("切换频道");
            _voice.SetTalking(false);
            var recipe = await _ctl.SelectChannelAsync(ch.Id);
            if (!RenderOnly)                                  // 渲染模式只取配方，不建媒体连接
                await _voice.ApplyRecipeAsync(recipe.Rooms(), _ctl.Identity ?? "", _ctl.ServerWs ?? "");

            _channelId = ch.Id;
            _channelName = ch.Name;
            _bindings = recipe.Bindings;
            _channelNo = Math.Max(1, _ctl.Channels.FindIndex(c => c.Id == ch.Id) + 1);
            _lastAudio.Clear();

            _bgm.ApiBase = _ctl.BaseUrl;
            _bgm.Sid = _ctl.Sid ?? "";
            _bgm.ChannelId = recipe.Bindings.FirstOrDefault()?.ChannelId ?? "";
            _bgm.SetDucked(_ptt.IsOn);
            if (!string.IsNullOrEmpty(_bgm.ChannelId)) _ = _bgm.LoadAsync(_bgm.ChannelId);

            Push($"切换到 {ch.Name}（{recipe.Bindings.Count} 个广播）");
        }
        catch (Exception ex) { Push("切换频道失败：" + ex.Message); Toast(ex.Message); }
        Invalidate();
    }

    private async Task PollAsync()
    {
        if (_ctl.Sid is null) return;
        try
        {
            if (DateTime.UtcNow - _lastMembersPoll > TimeSpan.FromSeconds(3))
            {
                _lastMembersPoll = DateTime.UtcNow;
                _members = await _ctl.MembersAsync();
                Invalidate();
            }
            if (DateTime.UtcNow - _lastBgmPoll > TimeSpan.FromSeconds(2) && !string.IsNullOrEmpty(_bgm.ChannelId))
            {
                _lastBgmPoll = DateTime.UtcNow;
                await _bgm.LoadAsync(_bgm.ChannelId);
            }
        }
        catch { }
    }

    // ================================================================ 绘制
    protected override void OnPaint(PaintEventArgs e) => PaintCore(e.Graphics, ClientSize);

    /// <summary>把整个界面画到任意尺寸的画布上（截图 / 多 DPI 模拟都走这里）。</summary>
    public void PaintCore(Graphics g, Size canvas)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        g.Clear(Theme.Bg);

        int W = canvas.Width, H = canvas.Height;
        float sideW = Theme.Fx(252);
        var side = new RectangleF(0, 0, sideW, H);
        var main = new RectangleF(sideW, 0, W - sideW, H);

        DrawSidebar(g, side);
        DrawMain(g, main);

        if (_drawerOpen) DrawDrawer(g, new RectangleF(W - Theme.Fx(320), 0, Theme.Fx(320), H));

        if (_toastUntil > DateTime.UtcNow) DrawToast(g, W, H);

        // 细边框，让窗口和桌面分开
        using var p = new Pen(Theme.Stroke);
        g.DrawRectangle(p, 0, 0, W - 1, H - 1);
    }

    private void DrawSidebar(Graphics g, RectangleF r)
    {
        Draw.Fill(g, r, Theme.Side);
        using (var pen = new Pen(Theme.Line)) g.DrawLine(pen, r.Right - 1, 0, r.Right - 1, r.Height);

        float x = Theme.Fx(18), y = Theme.Fx(24), w = r.Width - Theme.Fx(32);

        Draw.Text(g, "VTR", Theme.Brand, Theme.Text, x, y);
        Draw.Text(g, "/ 1.0", Theme.Small, Theme.Accent, x + Theme.Fx(40), y + Theme.Fx(4));

        // 状态点 + 呼号
        float cy = y + Theme.Fx(40);
        Draw.Circle(g, x + Theme.Fx(4), cy + Theme.Fx(6), Theme.Fx(3.2f), _stateColor);
        Draw.Text(g, _demo ? "炎黄" : string.IsNullOrEmpty(_ctl.Callsign) ? "未登录" : _ctl.Callsign, Theme.Body, Theme.TextDim, x + Theme.Fx(16), cy);
        Draw.Text(g, $"{_state} · {(_demo ? 3 : _voice.RoomCount)} 个房间", Theme.Tiny, Theme.TextFaint, x + Theme.Fx(16), cy + Theme.Fx(18));

        y = cy + Theme.Fx(52);

        // 频道分组
        var voice = _ctl.Channels.Where(c => c.Kind != "broadcast").ToList();
        var bc = _ctl.Channels.Where(c => c.Kind == "broadcast").ToList();
        _rows.Clear();

        y = DrawGroup(g, "小队频道", voice, x, y, w);
        y = DrawGroup(g, "广播（只收）", bc, x, y, w);

        // 底部状态
        float fy = r.Height - Theme.Fx(86);
        using (var pen = new Pen(Theme.Line)) g.DrawLine(pen, x - Theme.Fx(4), fy, r.Right - Theme.Fx(14), fy);
        fy += Theme.Fx(12);
        var vrOk = _vr.IsInitialized;
        var vrColor = vrOk ? Theme.Accent : (string.IsNullOrEmpty(_vr.LastError) ? Theme.TextFaint : Theme.Bad);
        Draw.Circle(g, x + Theme.Fx(4), fy + Theme.Fx(7), Theme.Fx(3), vrColor);
        Draw.Text(g, vrOk ? "SteamVR 已连接" : "SteamVR 未连接", Theme.Small, Theme.TextMuted, x + Theme.Fx(16), fy);
        fy += Theme.Fx(19);
        Draw.Text(g, $"上行 {_voice.FramesSent * 480 * 2 / 1024 / 1024} MB · {_voice.RoomCount} 个房间", Theme.Tiny, Theme.TextMuted, x + Theme.Fx(16), fy);
        fy += Theme.Fx(17);
        Draw.Text(g, $"VTR 1.0 · {PrivateMb()} MB", Theme.Tiny, Theme.TextFaint, x + Theme.Fx(16), fy);
    }

    private float DrawGroup(Graphics g, string title, List<ChannelInfo> list, float x, float y, float w)
    {
        title = title.Replace("(只收)", "（只收）");
        Draw.Text(g, title, Theme.Tiny, Theme.TextMuted, x, y);
        y += Theme.Fx(22);
        foreach (var ch in list)
        {
            var row = new RectangleF(x - Theme.Fx(6), y, w + Theme.Fx(8), Theme.Fx(36));
            bool on = ch.Id == _channelId;
            bool hover = _hover == "ch:" + ch.Id;
            if (on) Draw.Fill(g, row, Theme.Panel, Theme.Fx(8));
            else if (hover) Draw.Fill(g, row, Theme.PanelAlt, Theme.Fx(8));
            if (on) Draw.Fill(g, new RectangleF(row.X + Theme.Fx(3), row.Y + Theme.Fx(9), Theme.Fx(2.5f), row.Height - Theme.Fx(18)), Theme.Text, Theme.Fx(1.2f));

            Draw.TextMid(g, ch.Name, Theme.Body, on ? Theme.Text : Theme.TextDim, row, StringAlignment.Near, Theme.Fx(16));

            string tag = ch.Kind == "broadcast" ? "RX" : (_members.Count(m => m.ChannelId == ch.Id) is int n && n > 0 ? n.ToString() : "");
            if (tag.Length > 0)
            {
                var sz = g.MeasureString(tag, Theme.NumSmall);
                var box = new RectangleF(row.Right - Theme.Fx(12) - sz.Width - Theme.Fx(10), row.Y + Theme.Fx(10), sz.Width + Theme.Fx(10), Theme.Fx(17));
                Draw.Fill(g, box, Color.Transparent, Theme.Fx(4));
                Draw.Stroke(g, box, on ? Theme.AccentDim : Theme.Stroke, Theme.Fx(4));
                Draw.TextMid(g, tag, Theme.NumSmall, on ? Theme.Accent : Theme.TextMuted, box, StringAlignment.Center);
            }
            _rows.Add((row, ch));
            y += Theme.Fx(38);
        }
        return y + Theme.Fx(12);
    }

    private void DrawMain(Graphics g, RectangleF r)
    {
        float x = r.X + Theme.Fx(34), y = r.Y + Theme.Fx(28);
        float right = r.Right - Theme.Fx(34);

        // 右上角图标按钮
        _drawerBtn = new RectangleF(right - Theme.Fx(34), y - Theme.Fx(2), Theme.Fx(34), Theme.Fx(30));
        _settingsBtn = new RectangleF(right - Theme.Fx(76), y - Theme.Fx(2), Theme.Fx(34), Theme.Fx(30));
        DrawIconButton(g, _drawerBtn, _drawerOpen, "menu");
        DrawIconButton(g, _settingsBtn, _hover == "settings", "gear");

        if (_ctl.Sid is null && !_demo)
        {
            DrawDisconnected(g, r, x, y);
            return;
        }

        // 标题区
        Draw.Text(g, $"CH {_channelNo:00} · {(_bindings.Count > 0 ? "VOICE" : "VOICE")}", Theme.Tiny, Theme.TextMuted, x, y);
        Draw.Text(g, _channelName, Theme.H1, Theme.Text, x, y + Theme.Fx(20));

        var people = ChannelMembers();
        Draw.Text(g, $"{people.Count} 人在线" + (_bindings.Count > 0 ? $" · 绑定 {_bindings.Count} 个广播" : ""),
            Theme.Small, Theme.TextMuted, x, y + Theme.Fx(68));

        // 发射计时（右上，紧贴图标左侧）
        if (_ptt.IsOn)
        {
            var el = DateTime.UtcNow - _txSince;
            Draw.Text(g, $"发射中 {el.Minutes:00}:{el.Seconds:00}", Theme.Small, Theme.Accent,
                right - Theme.Fx(300), y + Theme.Fx(4), StringAlignment.Near);
        }

        // 成员
        Draw.Text(g, "成员", Theme.Tiny, Theme.TextMuted, x, y + Theme.Fx(98));
        DrawMembers(g, x, y + Theme.Fx(118), right - x);

        // 底部坞
        float dockH = Theme.Fx(162);
        var dock = new RectangleF(r.X, r.Bottom - dockH, r.Width, dockH);
        Draw.Fill(g, dock, Theme.Side);
        using (var pen = new Pen(Theme.Line)) g.DrawLine(pen, r.X, dock.Y, r.Right, dock.Y);

        _pttRect = new RectangleF(x, dock.Y + Theme.Fx(28), Theme.Fx(272), Theme.Fx(104));
        DrawPtt(g);

        // 电平与延迟
        float mx = _pttRect.Right + Theme.Fx(26);
        float mw = Math.Min(Theme.Fx(250), right - mx - Theme.Fx(300));
        if (mw < Theme.Fx(120)) mw = Theme.Fx(120);
        DrawMeter(g, mx, dock.Y + Theme.Fx(26), mw);
        using (var sep = new Pen(Theme.Stroke))
        {
            g.DrawLine(sep, mx - Theme.Fx(16), dock.Y + Theme.Fx(30), mx - Theme.Fx(16), dock.Bottom - Theme.Fx(30));
            g.DrawLine(sep, right - Theme.Fx(300), dock.Y + Theme.Fx(30), right - Theme.Fx(300), dock.Bottom - Theme.Fx(30));
        }

        // BGM
        _bgmBtn = new RectangleF(right - Theme.Fx(280), dock.Y + Theme.Fx(26), Theme.Fx(280), Theme.Fx(64));
        DrawBgm(g);

    }

    private void DrawDisconnected(Graphics g, RectangleF r, float x, float y)
    {
        Draw.Text(g, "未连接", Theme.Tiny, Theme.TextMuted, x, y);
        Draw.Text(g, "选择身份，加入这场行动", Theme.H1, Theme.Text, x, y + Theme.Fx(22));
        Draw.Text(g, "呼号会被同频道的人看到；匿名模式无需账号，进入后由管理员分配频道。",
            Theme.Small, Theme.TextMuted, x, y + Theme.Fx(70));

        _connectBtn = new RectangleF(x, y + Theme.Fx(110), Theme.Fx(168), Theme.Fx(46));
        bool hover = _hover == "connect";
        Draw.Fill(g, _connectBtn, hover ? Theme.Alpha(Theme.Text, 235) : Theme.Text, Theme.Fx(10));
        Draw.TextMid(g, "连接服务器", Theme.BodyBold, Theme.Bg, _connectBtn, StringAlignment.Center);

        Draw.Text(g, _cfg.ServerApi, Theme.Tiny, Theme.TextFaint, x, _connectBtn.Bottom + Theme.Fx(16));
    }

    private List<ControlClient.Member> ChannelMembers()
    {
        var list = _members.Where(m => m.ChannelId == _channelId).ToList();
        if (_ctl.Sid is not null && !string.IsNullOrEmpty(_channelId) && list.All(m => m.Identity != _ctl.Identity))
            list.Insert(0, new ControlClient.Member(_ctl.Identity ?? "", _ctl.Callsign, _channelId!, _channelName));
        return list;
    }

    private void DrawMembers(Graphics g, float x, float y, float width)
    {
        _chips.Clear();
        var list = ChannelMembers();
        if (list.Count == 0)
        {
            Draw.Text(g, "正在获取成员…", Theme.Small, Theme.TextFaint, x, y);
            return;
        }

        float cx = x, cy = y, chipH = Theme.Fx(40);
        int shown = 0;
        foreach (var m in list)
        {
            bool talking = IsTalking(m);
            bool self = m.Identity == _ctl.Identity;
            string label = self ? m.Name + " · 你" : m.Name;
            var f = Theme.Body;
            float w = g.MeasureString(label, f).Width + Theme.Fx(16) + Theme.Fx(24) + Theme.Fx(16);
            if (cx + w > x + width) { cx = x; cy += chipH + Theme.Fx(8); }
            if (cy > y + Theme.Fx(150) && shown >= 6) break;

            var chip = new RectangleF(cx, cy, w, chipH);
            Draw.Fill(g, chip, talking ? Theme.Alpha(Theme.Accent, 14) : Color.Transparent, Theme.Fx(10));
            Draw.Stroke(g, chip, talking ? Theme.AccentDim : Theme.Line, Theme.Fx(10));

            var av = new RectangleF(chip.X + Theme.Fx(8), chip.Y + Theme.Fx(8), Theme.Fx(24), Theme.Fx(24));
            Draw.Fill(g, av, talking ? Theme.Accent : Theme.Stroke, Theme.Fx(12));
            Draw.TextMid(g, First(m.Name), Theme.Body, talking ? Theme.Bg : Theme.TextDim, av, StringAlignment.Center);

            Draw.TextMid(g, label, f, talking ? Theme.Text : Theme.TextDim, chip, StringAlignment.Near, Theme.Fx(40));

            if (talking)
                Draw.Text(g, "TX", Theme.Tiny, Theme.Accent, chip.Right - Theme.Fx(26), chip.Y + Theme.Fx(12));

            _chips.Add((chip, m));
            cx += w + Theme.Fx(8);
            shown++;
        }

        int rest = list.Count - shown;
        if (rest > 0)
        {
            var more = new RectangleF(cx, cy, Theme.Fx(78), chipH);
            Draw.Stroke(g, more, Theme.Line, Theme.Fx(10));
            Draw.TextMid(g, $"+ {rest} 人", Theme.Small, Theme.TextMuted, more, StringAlignment.Center);
        }
    }

    private void DrawPtt(Graphics g)
    {
        bool on = _ptt.IsOn;
        var r = _pttRect;
        var fill = on ? Theme.AccentBg : Theme.Panel;
        var border = on ? Theme.AccentDim : Theme.Stroke;
        Draw.Fill(g, r, fill, Theme.Fx(14));
        Draw.Stroke(g, r, border, Theme.Fx(14), on ? 1.6f : 1f);

        if (on)
        {
            // 外发光
            using var glow = new Pen(Theme.Alpha(Theme.Accent, (int)(20 + 18 * Math.Sin(_anim * 2))), 3f);
            using var path = Draw.Round(r, Theme.Fx(14));
            g.DrawPath(glow, path);
        }

        string big = on ? $"正在发射 {(DateTime.UtcNow - _txSince).Minutes:00}:{(DateTime.UtcNow - _txSince).Seconds:00}" : "按住说话";
        string small = on ? "松开结束 · 扳机" : (IsVrReady() ? "扳机 / 空格" : "SteamVR 未连接 · 空格可用");

        var bf = Theme.Ptt;
        var bs = g.MeasureString(big, bf);
        Draw.Text(g, big, bf, on ? Theme.Accent : Theme.Text, r.X + (r.Width - bs.Width) / 2, r.Y + Theme.Fx(24));
        var ss = g.MeasureString(small, Theme.Tiny);
        Draw.Text(g, small, Theme.Tiny, on ? Theme.AccentDim : Theme.TextMuted, r.X + (r.Width - ss.Width) / 2, r.Y + Theme.Fx(56));

    }

    private void DrawMeter(Graphics g, float x, float y, float w)
    {
        float level = Math.Clamp(_micLevel * 6f, 0, 1);
        _micPeak = Math.Max(level, _micPeak * 0.92f);

        Draw.Text(g, "麦克风", Theme.Tiny, Theme.TextMuted, x, y);
        string db = _micLevel <= 0.0001f ? "无输入" : $"{(int)(20 * Math.Log10(Math.Max(_micLevel, 1e-4f)))} dB";
        Draw.Text(g, db, Theme.NumSmall, Theme.TextMuted, x, y, StringAlignment.Far, StringAlignment.Near, w);
        Draw.Bar(g, new RectangleF(x, y + Theme.Fx(20), w, Theme.Fx(5)), _micPeak, _ptt.IsOn ? Theme.Accent : Theme.Stroke, Theme.Stroke);

        Draw.Text(g, "房间", Theme.Tiny, Theme.TextMuted, x, y + Theme.Fx(38));
        Draw.Text(g, $"{_voice.RoomCount} 个", Theme.NumSmall, Theme.TextMuted, x, y + Theme.Fx(38), StringAlignment.Far, StringAlignment.Near, w);
        Draw.Bar(g, new RectangleF(x, y + Theme.Fx(58), w, Theme.Fx(5)),
            Math.Clamp(_voice.SubscriptionCount / 8f, 0.04f, 1f), Theme.Stroke, Theme.Stroke);
    }

    private void DrawBgm(Graphics g)
    {
        var now = _bgm.Playback;
        var r = _bgmBtn;
        if (now?.AssetId is null)
        {
            Draw.Text(g, "BGM", Theme.Tiny, Theme.TextFaint, r.Right - Theme.Fx(240), r.Y, StringAlignment.Far, StringAlignment.Near, Theme.Fx(240));
            Draw.Text(g, _bindings.Count > 0 ? "未播放" : "无广播", Theme.Small, Theme.TextMuted, r.Right - Theme.Fx(240), r.Y + Theme.Fx(16), StringAlignment.Far, StringAlignment.Near, Theme.Fx(240));
            return;
        }

        var name = _bgm.Assets.FirstOrDefault(a => a.Id == now.AssetId)?.Name ?? "音频";
        var elapsed = TimeSpan.FromSeconds(Math.Max(0, (DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds - now.StartedAt) + now.OffsetMs / 1000.0);

        // 三根跳动小条
        float ex = r.Right - Theme.Fx(240);
        for (int i = 0; i < 3; i++)
        {
            float h = Theme.Fx(4) + Theme.Fx(7) * (float)Math.Abs(Math.Sin(_anim * 2 + i * 0.7));
            Draw.Fill(g, new RectangleF(ex + i * Theme.Fx(4), r.Y + Theme.Fx(20) - h, Theme.Fx(2), h), Theme.Accent, Theme.Fx(1));
        }

        Draw.Text(g, name, Theme.Body, Theme.TextDim, ex + Theme.Fx(18), r.Y, StringAlignment.Near, StringAlignment.Near, Theme.Fx(210));
        Draw.Text(g, $"{elapsed.Minutes:00}:{elapsed.Seconds:00}" + (now.By is null ? "" : $" · {now.By}"),
            Theme.NumSmall, Theme.TextMuted, ex + Theme.Fx(18), r.Y + Theme.Fx(20));
    }

    private void DrawIconButton(Graphics g, RectangleF r, bool active, string kind)
    {
        bool hover = _hover == (active ? "drawer" : "settings");
        if (hover || active) Draw.Fill(g, r, Theme.Panel, Theme.Fx(8));
        var c = active || hover ? Theme.Text : Theme.TextMuted;
        float cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
        using var pen = new Pen(c, Math.Max(1.2f, Theme.Fx(1.3f))) { StartCap = LineCap.Round, EndCap = LineCap.Round };

        if (kind == "menu")
        {
            float w = Theme.Fx(13);
            for (int i = -1; i <= 1; i++)
                g.DrawLine(pen, cx - w / 2, cy + i * Theme.Fx(4.2f), cx + w / 2, cy + i * Theme.Fx(4.2f));
        }
        else
        {
            // 三条滑块，比齿轮更直观
            float w = Theme.Fx(14);
            float[] offsets = { -0.28f, 0.22f, -0.05f };
            for (int i = 0; i < 3; i++)
            {
                float ly = cy + (i - 1) * Theme.Fx(5f);
                g.DrawLine(pen, cx - w / 2, ly, cx + w / 2, ly);
                var knob = cx + offsets[i] * w;
                using var kb = new SolidBrush(active || hover ? Theme.Text : Theme.TextMuted);
                g.FillEllipse(kb, knob - Theme.Fx(2), ly - Theme.Fx(2), Theme.Fx(4), Theme.Fx(4));
            }
        }
    }

    private void DrawDrawer(Graphics g, RectangleF r)
    {
        Draw.Fill(g, r, Theme.Side);
        using (var pen = new Pen(Theme.Line)) g.DrawLine(pen, r.X, 0, r.X, r.Height);

        float x = r.X + Theme.Fx(20), y = Theme.Fx(26);
        Draw.Text(g, "事件", Theme.H2, Theme.Text, x, y);
        y += Theme.Fx(34);

        var items = _events.ToList();
        items.Reverse();
        foreach (var it in items.Take(18))
        {
            var parts = it.Split('|', 2);
            if (parts.Length < 2) continue;
            Draw.Text(g, parts[0], Theme.NumSmall, Theme.TextFaint, x, y);
            Draw.Text(g, parts[1], Theme.Small, Theme.TextDim, x + Theme.Fx(66), y - Theme.Fx(1), StringAlignment.Near, StringAlignment.Near, r.Width - Theme.Fx(96));
            y += Theme.Fx(26);
        }
    }

    private void DrawToast(Graphics g, int W, int H)
    {
        var sz = g.MeasureString(_toast, Theme.Small);
        var r = new RectangleF((W - sz.Width - Theme.Fx(28)) / 2, H - Theme.Fx(58), sz.Width + Theme.Fx(28), Theme.Fx(34));
        Draw.Fill(g, r, Theme.Panel, Theme.Fx(8));
        Draw.Stroke(g, r, Theme.Stroke, Theme.Fx(8));
        Draw.TextMid(g, _toast, Theme.Small, Theme.Text, r, StringAlignment.Center);
    }

    // ================================================================ 交互
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        string h = Hit(e.Location);
        if (h != _hover)
        {
            _hover = h;
            Cursor = h is "ptt" or "connect" or "bgm" or "drawer" or "settings" ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }
    }

    private string Hit(Point p)
    {
        var pt = new PointF(p.X, p.Y);
        if (_pttRect.Contains(pt) && _ctl.Sid is not null) return "ptt";
        if (_connectBtn.Contains(pt) && _ctl.Sid is null) return "connect";
        if (_drawerBtn.Contains(pt)) return "drawer";
        if (_settingsBtn.Contains(pt)) return "settings";
        if (_bgmBtn.Contains(pt) && _bindings.Count > 0) return "bgm";
        foreach (var (rect, ch) in _rows) if (rect.Contains(pt)) return "ch:" + ch.Id;
        foreach (var (rect, m) in _chips) if (rect.Contains(pt)) return "m:" + m.Identity;
        return "";
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Right)
        {
            var pt = new PointF(e.X, e.Y);
            foreach (var (rect, m) in _chips)
                if (rect.Contains(pt)) { ShowMemberMenu(m, e.Location); return; }
        }
    }

    protected override async void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        var pt = new PointF(e.X, e.Y);

        if (_pttDown) { _pttDown = false; _ptt.ManualPtt = false; Invalidate(); }

        if (e.Button != MouseButtons.Left) return;

        if (_pttRect.Contains(pt) && _ctl.Sid is not null)
        {
            _pttDown = true; _ptt.ManualPtt = true; Invalidate();
            return;
        }
        if (_connectBtn.Contains(pt) && _ctl.Sid is null) { await ConnectAsync(); return; }
        if (_drawerBtn.Contains(pt)) { _drawerOpen = !_drawerOpen; Invalidate(); return; }
        if (_settingsBtn.Contains(pt)) { OpenSettings(); return; }
        if (_bgmBtn.Contains(pt) && _bindings.Count > 0) { OpenBgm(); return; }

        foreach (var (rect, ch) in _rows)
            if (rect.Contains(pt)) { await JoinChannelAsync(ch); return; }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = ""; Invalidate();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Space && _ctl.Sid is not null)
        {
            if (!_pttDown) { _pttDown = true; _ptt.ManualPtt = true; Invalidate(); }
            return true;
        }
        if (keyData == Keys.Escape && _drawerOpen) { _drawerOpen = false; Invalidate(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.KeyCode == Keys.Space && _pttDown) { _pttDown = false; _ptt.ManualPtt = false; Invalidate(); }
    }

    private void ShowMemberMenu(ControlClient.Member m, Point at)
    {
        var menu = new ContextMenuStrip { BackColor = Theme.Panel, ForeColor = Theme.Text, Renderer = new ToolStripProfessionalRenderer() };
        var mute = new ToolStripMenuItem("禁言（当前频道）") { ForeColor = Theme.Text, BackColor = Theme.Panel };
        mute.Click += async (_, _) => await OpAsync(() => _ctl.MuteAsync(m.Identity, m.ChannelId, true), $"已禁言 {m.Name}");
        var unmute = new ToolStripMenuItem("解除禁言") { ForeColor = Theme.Text, BackColor = Theme.Panel };
        unmute.Click += async (_, _) => await OpAsync(() => _ctl.MuteAsync(m.Identity, m.ChannelId, false), $"已解除 {m.Name}");
        var move = new ToolStripMenuItem("移到我的频道") { ForeColor = Theme.Text, BackColor = Theme.Panel };
        move.Click += async (_, _) => { if (_channelId is not null) await OpAsync(() => _ctl.MoveAsync(m.Identity, _channelId), $"已移动 {m.Name}"); };
        var kick = new ToolStripMenuItem("踢出（24 小时）") { ForeColor = Theme.Bad, BackColor = Theme.Panel };
        kick.Click += async (_, _) => await OpAsync(() => _ctl.KickAsync(m.Identity, 24, "管理员操作"), $"已踢出 {m.Name}");
        menu.Items.AddRange(new ToolStripItem[] { mute, unmute, new ToolStripSeparator(), move, kick });
        menu.Show(this, at);
    }

    private async Task OpAsync(Func<Task> op, string ok)
    {
        try { await op(); Push(ok); Toast(ok); }
        catch (Exception ex) { Push("操作失败：" + ex.Message); Toast(ex.Message); }
    }

    private void OpenBgm()
    {
        if (_bindings.Count == 0) { Toast("当前频道没有绑定广播频道"); return; }
        var list = _bindings.Select(b => (b.ChannelId, b.Name)).ToList();
        new BgmForm(_bgm, list).Show(this);
    }

    private void OpenSettings()
    {
        using var dlg = new SettingsDialog(_cfg, _audio, _ptt, _vr, _bgm);
        dlg.ShowDialog(this);
        _cfg.Save();
        _bgm.SetDucked(_ptt.IsOn);
        Invalidate();
    }

    // ================================================================ 状态辅助
    private bool IsTalking(ControlClient.Member m)
        => _lastAudio.Any(kv => kv.Key.EndsWith("|" + m.Identity, StringComparison.Ordinal)
                                && DateTime.UtcNow - kv.Value < TimeSpan.FromMilliseconds(600));

    private bool IsVrReady() => _vr.IsInitialized;

    /// <summary>和任务管理器口径一致：私有工作集，而不是含共享页的 WorkingSet。</summary>
    private static int PrivateMb()
    {
        try { using var p = Process.GetCurrentProcess(); p.Refresh(); return (int)(p.PrivateMemorySize64 / 1024 / 1024); }
        catch { return 0; }
    }

    private static string First(string s) => string.IsNullOrEmpty(s) ? "?" : s[..1];

    /// <summary>布局预览用：塞入一组假数据，不连网也能看到"已连接"的完整界面。</summary>
    public void DemoPopulate()
    {
        _demo = true;
        _state = "已连接"; _stateColor = Theme.Accent;
        _channelId = "demo-ch"; _channelName = "公共频道"; _channelNo = 1;
        _bindings = new List<BindingTarget>
        {
            new("demo-b1", "全体广播", 80, "t"),
            new("demo-b2", "玩家指挥部", 60, "t")
        };
        _members = new List<ControlClient.Member>
        {
            new("me", "炎黄", "demo-ch", "公共频道"),
            new("a", "栗子", "demo-ch", "公共频道"),
            new("b", "雷子", "demo-ch", "公共频道"),
            new("c", "Kestrel", "demo-ch", "公共频道"),
            new("d", "阿岚", "demo-ch", "公共频道"),
            new("e", "老鹰", "demo-ch", "公共频道"),
            new("f", "小满", "demo-ch", "公共频道"),
            new("g", "北风", "demo-ch", "公共频道")
        };
        _lastAudio["demo-ch|a"] = DateTime.UtcNow;
        _bgm.ChannelId = "demo-b1";
        _bgm.Assets.Add(new BgmAsset("demo1", "战斗 BGM.mp3", "h1", 5_500_000));
        _bgm.PlaybackOverride(new BgmPlayback("demo1", DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 134, 0, false, "导演"));
        _events.Add($"{DateTime.Now:HH:mm:ss}|已连接 · 3 个房间");
        _events.Add($"{DateTime.Now:HH:mm:ss}|栗子 加入 公共频道");
        _ptt.ManualPtt = false;
    }

    /// <summary>自检/截图用：直接把窗口连上服务器并进入第一个频道。</summary>
    public async Task AutoConnectAsync(string api)
    {
        try
        {
            _cfg.ServerApi = api; _ctl.BaseUrl = api;
            _cfg.Callsign = string.IsNullOrWhiteSpace(_cfg.Callsign) ? "测试" + Random.Shared.Next(10, 99) : _cfg.Callsign;
            var r = await _ctl.JoinAnonAsync(_cfg.Callsign);
            _state = "已连接"; _stateColor = Theme.Accent;
            Push($"已加入服务器 · {r.Callsign}");
            if (r.Channels.Count > 0) await JoinChannelAsync(r.Channels[0]);
            await PollAsync();
        }
        catch (Exception ex) { Push("自检连接失败：" + ex.Message); }
        Invalidate();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _tick.Tick += async (_, _) =>
        {
            _anim += 0.06f;
            await PollAsync();
            if (_ptt.IsOn || _drawerOpen || _toastUntil > DateTime.UtcNow) Invalidate();
            else Invalidate(new Rectangle(0, ClientSize.Height - Theme.Px(160), ClientSize.Width, Theme.Px(160)));
        };
    }

    protected override async void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        _tick.Stop();
        _ptt.ForceOff("退出");
        try { await _voice.DisposeAsync(); } catch { }
        try { await _ctl.LeaveAsync(); } catch { }
        _bgm.Dispose();
        _audio.Dispose();
        _vr.Dispose();
    }
}
