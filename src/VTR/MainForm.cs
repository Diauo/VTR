using System.Diagnostics;
using VTR.Config;
using VTR.Services;
using VTR.UI;

namespace VTR;

/// <summary>VTR 1.0 主窗口：认证 → 选频道 → 配方 → 多 Room 语音 → PTT。</summary>
public sealed class MainForm : Form
{
    private readonly AppConfig _cfg = AppConfig.Load();
    private readonly ControlClient _ctl = new();
    private readonly RoomVoice _voice = new();
    private readonly AudioService _audio = new();
    private readonly VrInputService _vr = new();
    private readonly PttController _ptt = new();
    private readonly BgmService _bgm = new();

    private readonly System.Windows.Forms.Timer _ui = new() { Interval = 100 };

    // ---- 控件 ----
    private readonly TextBox _txtServer = new();
    private readonly ComboBox _cbMode = new();
    private readonly TextBox _txtCallsign = new();
    private readonly TextBox _txtCred = new();
    private readonly Button _btnConnect = new();
    private readonly Button _btnDisconnect = new();
    private readonly Label _lblState = new();

    private readonly ListBox _lstChannels = new();
    private readonly Button _btnJoinChannel = new();
    private readonly Button _btnRefresh = new();
    private readonly Button _btnBgm = new();
    private readonly Label _lblChannelHint = new();

    private readonly ComboBox _cbInput = new();
    private readonly ComboBox _cbOutput = new();
    private readonly Button _btnTest = new();
    private readonly Label _lblTest = new();

    private readonly ComboBox _cbPttMode = new();
    private readonly NumericUpDown _numOn = new();
    private readonly NumericUpDown _numOff = new();
    private readonly Label _lblVr = new();

    private readonly Label _lblCurrent = new();
    private readonly Label _lblRooms = new();
    private readonly Label _lblStats = new();
    private readonly Label _lblPtt = new();
    private readonly ListBox _lstMembers = new();
    private readonly TextBox _txtLog = new();

    private readonly Dictionary<string, DateTime> _lastAudio = new();
    private readonly ContextMenuStrip _memberMenu = new();
    private List<ControlClient.Member> _members = new();
    private DateTime _nextMembersPoll = DateTime.MinValue;
    private ControlClient.Member? _menuTarget;
    private string? _currentChannelId;
    private bool _busy;

    public MainForm()
    {
        Text = "VTR 虚拟战术无线电 1.0";
        ClientSize = new Size(1120, 760);
        MinimumSize = new Size(1000, 700);
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        DoubleBuffered = true;
        BuildUi();
        WireServices();
        LoadConfigToUi();
        _ui.Start();
    }

    // ------------------------------------------------------------ UI
    private void BuildUi()
    {
        var header = new Panel { Dock = DockStyle.Top, Height = 62, BackColor = Theme.Panel };
        header.Paint += (_, e) =>
        {
            using var b = new SolidBrush(Theme.Text);
            e.Graphics.DrawString("VTR 虚拟战术无线电", Theme.Title, b, 18, 12);
            using var dim = new SolidBrush(Theme.TextDim);
            e.Graphics.DrawString("1.0", Theme.Mono, dim, 214, 21);
        };
        Controls.Add(header);

        _lblState.SetBounds(header.Width - 420, 18, 400, 26);
        _lblState.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        _lblState.TextAlign = ContentAlignment.MiddleRight;
        _lblState.ForeColor = Theme.TextDim;
        header.Controls.Add(_lblState);

        var left = new Panel { Dock = DockStyle.Left, Width = 440, AutoScroll = true, Padding = new Padding(14) };
        Controls.Add(left);

        // ---- 服务器 ----
        var pConn = Section(left, "服务器与身份", 14, 14, 412, 208);
        AddLabel(pConn, "控制服务地址", 12, 26);
        _txtServer.SetBounds(12, 46, 388, 24);
        pConn.Controls.Add(_txtServer);

        AddLabel(pConn, "认证方式", 12, 78);
        _cbMode.SetBounds(12, 98, 150, 24);
        _cbMode.DropDownStyle = ComboBoxStyle.DropDownList;
        _cbMode.Items.AddRange(new object[] { "匿名（呼号即用）", "固定 Token", "账号密码" });
        _cbMode.SelectedIndex = 0;
        pConn.Controls.Add(_cbMode);

        AddLabel(pConn, "呼号", 176, 78);
        _txtCallsign.SetBounds(176, 98, 224, 24);
        pConn.Controls.Add(_txtCallsign);

        AddLabel(pConn, "Token / 账号:密码", 12, 128);
        _txtCred.SetBounds(12, 148, 388, 24);
        pConn.Controls.Add(_txtCred);

        _btnConnect.Text = "连接";
        _btnConnect.SetBounds(12, 178, 96, 26);
        pConn.Controls.Add(_btnConnect);
        _btnDisconnect.Text = "断开";
        _btnDisconnect.SetBounds(116, 178, 96, 26);
        _btnDisconnect.Enabled = false;
        pConn.Controls.Add(_btnDisconnect);

        // ---- 频道 ----
        var pCh = Section(left, "频道", 14, 236, 412, 250);
        _lstChannels.SetBounds(12, 26, 388, 150);
        _lstChannels.IntegralHeight = false;
        pCh.Controls.Add(_lstChannels);

        _btnJoinChannel.Text = "加入 / 切换到此频道";
        _btnJoinChannel.SetBounds(12, 184, 200, 26);
        pCh.Controls.Add(_btnJoinChannel);
        _btnRefresh.Text = "刷新";
        _btnRefresh.SetBounds(220, 184, 80, 26);
        pCh.Controls.Add(_btnRefresh);
        _btnBgm.Text = "播放列表";
        _btnBgm.SetBounds(308, 184, 92, 26);
        pCh.Controls.Add(_btnBgm);
        _lblChannelHint.SetBounds(12, 214, 388, 20);
        _lblChannelHint.ForeColor = Theme.TextDim;
        pCh.Controls.Add(_lblChannelHint);

        // ---- 音频 ----
        var pAudio = Section(left, "音频", 14, 500, 412, 150);
        AddLabel(pAudio, "麦克风", 12, 26);
        _cbInput.SetBounds(12, 46, 388, 24);
        _cbInput.DropDownStyle = ComboBoxStyle.DropDownList;
        pAudio.Controls.Add(_cbInput);

        AddLabel(pAudio, "输出", 12, 78);
        _cbOutput.SetBounds(12, 98, 280, 24);
        _cbOutput.DropDownStyle = ComboBoxStyle.DropDownList;
        pAudio.Controls.Add(_cbOutput);
        _btnTest.Text = "测试";
        _btnTest.SetBounds(300, 98, 100, 24);
        pAudio.Controls.Add(_btnTest);
        _lblTest.SetBounds(12, 124, 388, 18);
        _lblTest.ForeColor = Theme.TextDim;
        pAudio.Controls.Add(_lblTest);

        // ---- PTT ----
        var pPtt = Section(left, "PTT", 14, 664, 412, 156);
        AddLabel(pPtt, "触发方式", 12, 26);
        _cbPttMode.SetBounds(12, 46, 180, 24);
        _cbPttMode.DropDownStyle = ComboBoxStyle.DropDownList;
        _cbPttMode.Items.AddRange(new object[] { "靠近头显", "靠近+按住扳机", "按住扳机", "按住握持" });
        pPtt.Controls.Add(_cbPttMode);

        AddLabel(pPtt, "进入(cm)", 208, 26);
        _numOn.SetBounds(208, 46, 70, 24); _numOn.Minimum = 5; _numOn.Maximum = 100; _numOn.Value = 20;
        pPtt.Controls.Add(_numOn);
        AddLabel(pPtt, "退出(cm)", 292, 26);
        _numOff.SetBounds(292, 46, 70, 24); _numOff.Minimum = 5; _numOff.Maximum = 150; _numOff.Value = 28;
        pPtt.Controls.Add(_numOff);

        _lblVr.SetBounds(12, 80, 388, 60);
        _lblVr.ForeColor = Theme.TextDim;
        pPtt.Controls.Add(_lblVr);

        // ---- 右侧 ----
        var right = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 14, 14, 14) };
        Controls.Add(right);

        var card = new Panel { Dock = DockStyle.Top, Height = 96, BackColor = Theme.Panel };
        right.Controls.Add(card);
        _lblCurrent.SetBounds(16, 14, 620, 26);
        _lblCurrent.Font = new Font("Segoe UI", 12f, FontStyle.Bold);
        card.Controls.Add(_lblCurrent);
        _lblRooms.SetBounds(16, 44, 620, 20);
        _lblRooms.ForeColor = Theme.TextDim;
        card.Controls.Add(_lblRooms);
        _lblStats.SetBounds(16, 66, 620, 20);
        _lblStats.ForeColor = Theme.TextDim;
        card.Controls.Add(_lblStats);
        _lblPtt.SetBounds(650, 14, 200, 40);
        _lblPtt.Font = new Font("Segoe UI", 18f, FontStyle.Bold);
        _lblPtt.TextAlign = ContentAlignment.MiddleRight;
        _lblPtt.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        card.Controls.Add(_lblPtt);

        var mid = new Panel { Dock = DockStyle.Top, Height = 210, BackColor = Theme.Panel, Padding = new Padding(12) };
        right.Controls.Add(mid);
        var lblMembers = new Label { Text = "在线成员", Dock = DockStyle.Top, Height = 22, ForeColor = Theme.TextDim };
        mid.Controls.Add(lblMembers);
        _lstMembers.Dock = DockStyle.Fill;
        _lstMembers.IntegralHeight = false;
        mid.Controls.Add(_lstMembers);
        BuildMemberMenu();

        var logHost = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Panel, Padding = new Padding(12) };
        right.Controls.Add(logHost);
        _txtLog.Dock = DockStyle.Fill;
        _txtLog.Multiline = true;
        _txtLog.ReadOnly = true;
        _txtLog.ScrollBars = ScrollBars.Vertical;
        _txtLog.BackColor = Theme.PanelAlt;
        _txtLog.ForeColor = Theme.TextDim;
        _txtLog.Font = Theme.MonoSmall;
        logHost.Controls.Add(_txtLog);

        foreach (Control c in AllControls(this)) Theme.Darken(c);
        _txtLog.BackColor = Theme.PanelAlt;
    }

    private void BuildMemberMenu()
    {
        var mute = new ToolStripMenuItem("禁言（当前频道）");
        mute.Click += async (_, _) => await MemberOpAsync("mute");
        var unmute = new ToolStripMenuItem("解除禁言");
        unmute.Click += async (_, _) => await MemberOpAsync("unmute");
        var move = new ToolStripMenuItem("移到我的频道");
        move.Click += async (_, _) => await MemberOpAsync("move");
        var kick = new ToolStripMenuItem("踢出（24 小时）");
        kick.Click += async (_, _) => await MemberOpAsync("kick");
        _memberMenu.Items.AddRange(new ToolStripItem[] { mute, unmute, new ToolStripSeparator(), move, kick });
        _lstMembers.ContextMenuStrip = _memberMenu;
        _lstMembers.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Right) return;
            int i = _lstMembers.IndexFromPoint(e.Location);
            if (i < 0) { _menuTarget = null; return; }
            _lstMembers.SelectedIndex = i;
            _menuTarget = (_lstMembers.Items[i] as MemberRow)?.Member;
        };
    }

    private async Task MemberOpAsync(string op)
    {
        var target = _menuTarget;
        if (target is null) return;
        try
        {
            switch (op)
            {
                case "mute":
                    await _ctl.MuteAsync(target.Identity, target.ChannelId, true);
                    Log($"已禁言 {target.Name}（{target.ChannelName}）");
                    break;
                case "unmute":
                    await _ctl.MuteAsync(target.Identity, target.ChannelId, false);
                    Log($"已解除 {target.Name} 的禁言");
                    break;
                case "move":
                    if (_currentChannelId is null) { Log("先加入一个频道"); return; }
                    await _ctl.MoveAsync(target.Identity, _currentChannelId);
                    Log($"已把 {target.Name} 移出频道，他需要重新选频道");
                    break;
                case "kick":
                    if (MessageBox.Show(this, $"确认把 {target.Name} 踢出并封禁 24 小时？", "踢出",
                            MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
                    await _ctl.KickAsync(target.Identity, 24, "管理员操作");
                    Log($"已踢出 {target.Name}");
                    break;
            }
        }
        catch (Exception ex) { Log($"{op} 失败：{ex.Message}"); }
    }

    private sealed record MemberRow(ControlClient.Member Member, string Text)
    {
        public override string ToString() => Text;
    }

    private static IEnumerable<Control> AllControls(Control root)
    {
        foreach (Control c in root.Controls)
        {
            yield return c;
            foreach (var d in AllControls(c)) yield return d;
        }
    }

    private static Panel Section(Control parent, string title, int x, int y, int w, int h)
    {
        var p = new Panel { Left = x, Top = y, Width = w, Height = h, BackColor = Theme.Panel };
        p.Paint += (_, e) =>
        {
            using var b = new SolidBrush(Theme.TextDim);
            e.Graphics.DrawString(title, Theme.MonoSmall, b, 12, 6);
        };
        parent.Controls.Add(p);
        return p;
    }

    private static void AddLabel(Control parent, string text, int x, int y)
    {
        var l = new Label { Text = text, Left = x, Top = y, AutoSize = true, ForeColor = Theme.TextDim };
        parent.Controls.Add(l);
    }

    // ------------------------------------------------------------ 装配
    private void WireServices()
    {
        _ctl.BaseUrl = _cfg.ServerApi;

        _voice.Log += m => Ui(() => Log(m));
        _voice.RemoteAudio += (key, pcm) =>
        {
            _audio.TouchRemote(key);
            _audio.PushRemote(key, pcm);
            _lastAudio[key] = DateTime.UtcNow;
        };
        _voice.RemoteStarted += (key, _) => _audio.TouchRemote(key);
        _voice.RemoteEnded += key => _audio.RemoveRemote(key);
        _voice.Changed += () => Ui(RefreshMembers);

        _audio.FrameReady += frame => _voice.PushMicFrame(frame);
        _ptt.Changed += on =>
        {
            _voice.SetTalking(on);
            _bgm.SetDucked(on);
            Ui(() =>
            {
                _lblPtt.Text = on ? "发射" : "待机";
                _lblPtt.ForeColor = on ? Theme.PttOn : Theme.TextDim;
            });
        };

        _vr.Updated += s => _ptt.Update(s);

        _btnConnect.Click += async (_, _) => await ConnectAsync();
        _btnDisconnect.Click += async (_, _) => await DisconnectAsync();
        _btnJoinChannel.Click += async (_, _) => await JoinSelectedChannelAsync();
        _btnRefresh.Click += async (_, _) => await RefreshChannelsAsync();
        _btnTest.Click += async (_, _) => await TestAudioAsync();
        _btnBgm.Click += (_, _) => OpenBgm();
        _cbInput.SelectedIndexChanged += (_, _) => SwitchInput();
        _cbOutput.SelectedIndexChanged += (_, _) => SwitchOutput();
        _cbPttMode.SelectedIndexChanged += (_, _) =>
        {
            _ptt.TriggerMode = (PttTrigger)_cbPttMode.SelectedIndex;
            _cfg.PttMode = _cbPttMode.SelectedIndex;
            _cfg.Save();
        };
        _numOn.ValueChanged += (_, _) =>
        {
            _ptt.OnThresholdM = (double)_numOn.Value / 100;
            _cfg.OnM = (double)_numOn.Value / 100; _cfg.Save();
        };
        _numOff.ValueChanged += (_, _) =>
        {
            _ptt.OffThresholdM = (double)_numOff.Value / 100;
            _cfg.OffM = (double)_numOff.Value / 100; _cfg.Save();
        };

        _ui.Tick += (_, _) => Tick();
        _audio.StartPlayback();
        _vr.Start();
    }

    private void LoadConfigToUi()
    {
        _txtServer.Text = _cfg.ServerApi;
        _txtCallsign.Text = string.IsNullOrWhiteSpace(_cfg.Callsign) ? NewCallsign() : _cfg.Callsign;
        _cbMode.SelectedIndex = Math.Clamp(_cfg.AuthMode, 0, 2);
        _txtCred.Text = _cfg.AuthSecret;
        _cbPttMode.SelectedIndex = Math.Clamp(_cfg.PttMode, 0, 3);
        _ptt.TriggerMode = (PttTrigger)_cbPttMode.SelectedIndex;
        _numOn.Value = (decimal)(_cfg.OnM * 100);
        _numOff.Value = (decimal)(_cfg.OffM * 100);
        _ptt.OnThresholdM = _cfg.OnM;
        _ptt.OffThresholdM = _cfg.OffM;

        _cbInput.Items.Clear();
        _cbInput.Items.Add("系统默认");
        foreach (var d in AudioService.InputDevices()) _cbInput.Items.Add(d);
        _cbInput.SelectedIndex = 0;
        _cbOutput.Items.Clear();
        _cbOutput.Items.Add("系统默认");
        foreach (var d in AudioService.OutputDevices()) _cbOutput.Items.Add(d);
        _cbOutput.SelectedIndex = 0;

        Log("VTR 1.0 启动。呼号：" + _txtCallsign.Text);
    }

    private static string NewCallsign()
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        var rnd = Random.Shared;
        return "VTR-" + new string(Enumerable.Range(0, 4).Select(_ => alphabet[rnd.Next(alphabet.Length)]).ToArray());
    }

    // ------------------------------------------------------------ 连接
    private async Task ConnectAsync()
    {
        if (_busy) return;
        _busy = true;
        _btnConnect.Enabled = false;
        try
        {
            _cfg.ServerApi = _txtServer.Text.Trim();
            _cfg.Callsign = _txtCallsign.Text.Trim();
            _cfg.AuthMode = _cbMode.SelectedIndex;
            _cfg.AuthSecret = _txtCred.Text;
            _cfg.Save();
            _ctl.BaseUrl = _cfg.ServerApi;

            SetState("连接中…", Theme.Warn);
            var mode = _cbMode.SelectedIndex;
            JoinResult r;
            if (mode == 0)
                r = await _ctl.JoinAnonAsync(_cfg.Callsign);
            else if (mode == 1)
                r = await _ctl.JoinTokenAsync(_txtCred.Text.Trim(), _cfg.Callsign);
            else
            {
                var parts = _txtCred.Text.Split(':', 2);
                if (parts.Length != 2) throw new ControlClient.ApiException("账号密码请写成 用户名:密码");
                r = await _ctl.JoinAccountAsync(parts[0], parts[1], _cfg.Callsign);
            }

            _txtCallsign.Text = r.Callsign;
            _voice.SetTalking(false);
            ApplyChannels(r.Channels);
            _btnDisconnect.Enabled = true;
            SetState($"已连接 · {r.Callsign}", Theme.Ok);
            Log($"已加入服务器，身份 {r.Identity}，可见频道 {r.Channels.Count} 个");
            if (r.Channels.Count > 0) await JoinChannelAsync(r.Channels[0].Id);
        }
        catch (Exception ex)
        {
            SetState("连接失败", Theme.Bad);
            Log("连接失败：" + ex.Message);
            MessageBox.Show(this, ex.Message, "连接失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            _busy = false;
            _btnConnect.Enabled = true;
        }
    }

    private async Task DisconnectAsync()
    {
        _ptt.ForceOff("断开");
        _voice.SetTalking(false);
        await _voice.LeaveAllAsync();
        await _ctl.LeaveAsync();
        _currentChannelId = null;
        _btnDisconnect.Enabled = false;
        SetState("未连接", Theme.TextDim);
        _lblCurrent.Text = "未加入频道";
        _lblRooms.Text = "";
        _lstMembers.Items.Clear();
        Log("已断开");
    }

    private void ApplyChannels(List<ChannelInfo> channels)
    {
        _lstChannels.Items.Clear();
        foreach (var c in channels)
        {
            var tag = c.Kind == "broadcast" ? "广播" : c.Access == "restricted" ? "受限" : "公开";
            var flags = (c.CanListen ? "听" : "—") + (c.CanTransmit ? " 说" : "");
            _lstChannels.Items.Add(new ChannelRow(c, $"[{tag}] {c.Name}   {flags}"));
        }
        _lblChannelHint.Text = channels.Count == 0 ? "没有可见频道" : "选择频道后点“加入 / 切换”";
    }

    private sealed record ChannelRow(ChannelInfo Info, string Text)
    {
        public override string ToString() => Text;
    }

    private async Task JoinSelectedChannelAsync()
    {
        if (_lstChannels.SelectedItem is ChannelRow row) await JoinChannelAsync(row.Info.Id);
    }

    private async Task JoinChannelAsync(string channelId)
    {
        try
        {
            _ptt.ForceOff("切换频道");
            _voice.SetTalking(false);
            var recipe = await _ctl.SelectChannelAsync(channelId);
            await _voice.ApplyRecipeAsync(recipe.Rooms(), _ctl.Identity ?? "", _ctl.ServerWs ?? "");
            _currentChannelId = channelId;
            _bgm.ApiBase = _ctl.BaseUrl;
            _bgm.Sid = _ctl.Sid ?? "";
            _bgm.ChannelId = recipe.Bindings.FirstOrDefault()?.ChannelId ?? "";
            _bgmChannels = recipe.Bindings.Select(b => (b.ChannelId, b.Name)).ToList();
            _bgmLoadedFor = _bgm.ChannelId;
            if (!string.IsNullOrEmpty(_bgm.ChannelId)) await _bgm.LoadAsync(_bgm.ChannelId!);
            _lblCurrent.Text = "当前频道：" + recipe.Talk.Name +
                (recipe.Bindings.Count > 0 ? $"（绑定 {string.Join("、", recipe.Bindings.Select(b => b.Name))}）" : "");
            _lastAudio.Clear();
            RefreshMembers();
            Log($"已切换到 {recipe.Talk.Name}，房间 {recipe.Rooms().Count()} 条");
        }
        catch (Exception ex)
        {
            Log("切换频道失败：" + ex.Message);
            MessageBox.Show(this, ex.Message, "切换频道失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private List<(string Id, string Name)> _bgmChannels = new();
    private string? _bgmLoadedFor;

    private void OpenBgm()
    {
        if (_ctl.Sid is null) { Log("先连接服务器"); return; }
        _bgm.ApiBase = _ctl.BaseUrl;
        _bgm.Sid = _ctl.Sid;
        if (_bgmChannels.Count == 0) { Log("当前频道没有绑定广播频道"); return; }
        new BgmForm(_bgm, _bgmChannels).Show(this);
    }

    private async Task RefreshChannelsAsync()
    {
        try { ApplyChannels(await _ctl.RefreshChannelsAsync()); }
        catch (Exception ex) { Log("刷新频道失败：" + ex.Message); }
    }

    // ------------------------------------------------------------ 音频
    private async Task TestAudioAsync()
    {
        _lblTest.Text = "测试中…";
        var (ok, peak) = await _audio.PlayTestToneVerifiedAsync();
        _lblTest.Text = ok ? $"输出正常（回环峰值 {peak:P0}）" : "无法验证输出（非默认设备或无回环）";
        _lblTest.ForeColor = ok ? Theme.Ok : Theme.Warn;
    }

    private void SwitchInput()
    {
        _cfg.Input = _cbInput.SelectedIndex - 1;
        _cfg.Save();
        _audio.InputDeviceNumber = _cfg.Input;
        _audio.StopCapture();
        _audio.StartCapture();
        Log("麦克风：" + _cbInput.Text);
    }

    private void SwitchOutput()
    {
        _cfg.Output = _cbOutput.SelectedIndex - 1;
        _cfg.Save();
        _audio.OutputDeviceNumber = _cfg.Output;
        _audio.StopPlayback();
        _audio.StartPlayback();
        Log("输出：" + _cbOutput.Text);
    }

    // ------------------------------------------------------------ 界面刷新
    private void Tick()
    {
        RefreshVr();
        if (_ctl.Sid is not null && DateTime.UtcNow >= _nextMembersPoll)
        {
            _nextMembersPoll = DateTime.UtcNow.AddSeconds(3);
            _ = PollMembersAsync();
        }
        _lblStats.Text = $"房间 {_voice.RoomCount} · 订阅 {_voice.SubscriptionCount} · 上行帧 {_voice.FramesSent} " +
                         $"· 有声 {_voice.VoiceFramesSent} · 峰 {_voice.TxPeak:P0}";
        if (!_ptt.IsOn)
        {
            _lblPtt.Text = "待机";
            _lblPtt.ForeColor = Theme.TextDim;
        }
    }

    private void RefreshVr()
    {
        var state = _vr.IsInitialized ? "已连接 SteamVR" : _vr.Paused ? "已暂停（等待重试）" : "未连接";
        _lblVr.Text = string.IsNullOrEmpty(_vr.LastError)
            ? $"VR：{state}"
            : $"VR：{state}\n{_vr.LastError}";
    }

    private async Task PollMembersAsync()
    {
        try
        {
            var list = await _ctl.MembersAsync();
            _members = list;
            Ui(RefreshMembers);
            if (!string.IsNullOrEmpty(_bgm.ChannelId) && _bgmLoadedFor == _bgm.ChannelId)
                await _bgm.LoadAsync(_bgm.ChannelId);
        }
        catch { /* 轮询失败不影响语音 */ }
    }

    private void RefreshMembers()
    {
        Ui(() =>
        {
            var connected = string.Join("、", _voice.ConnectedNames);
            _lblRooms.Text = string.IsNullOrEmpty(connected) ? "未连接任何房间" : "已连接：" + connected;

            var selected = (_lstMembers.SelectedItem as MemberRow)?.Member.Identity;
            _lstMembers.BeginUpdate();
            _lstMembers.Items.Clear();
            foreach (var m in _members.OrderBy(x => x.ChannelName).ThenBy(x => x.Name))
            {
                bool active = _lastAudio.Any(kv => kv.Key.EndsWith("|" + m.Identity, StringComparison.Ordinal)
                                                   && DateTime.UtcNow - kv.Value < TimeSpan.FromMilliseconds(600));
                _lstMembers.Items.Add(new MemberRow(m, $"{(active ? "▲ " : "   ")}{m.ChannelName} · {m.Name}"));
            }
            if (selected is not null)
                for (int i = 0; i < _lstMembers.Items.Count; i++)
                    if ((_lstMembers.Items[i] as MemberRow)?.Member.Identity == selected) { _lstMembers.SelectedIndex = i; break; }
            _lstMembers.EndUpdate();
        });
    }

    private void SetState(string text, Color color)
    {
        _lblState.Text = text;
        _lblState.ForeColor = color;
    }

    private void Log(string msg)
    {
        var line = $"{DateTime.Now:HH:mm:ss} {msg}";
        VTR.UI.Log.Info(msg);
        if (_txtLog.Lines.Length > 800)
            _txtLog.Text = string.Join(Environment.NewLine, _txtLog.Lines.TakeLast(400));
        _txtLog.AppendText((_txtLog.TextLength > 0 ? Environment.NewLine : "") + line);
    }

    private void Ui(Action action)
    {
        if (IsDisposed) return;
        if (InvokeRequired) { try { BeginInvoke(action); } catch { } }
        else action();
    }

    protected override async void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        _ui.Stop();
        _ptt.ForceOff("退出");
        try { await _voice.DisposeAsync(); } catch { }
        await _ctl.LeaveAsync();
        _audio.Dispose();
        _vr.Dispose();
    }
}
