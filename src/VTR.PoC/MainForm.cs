using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Drawing.Drawing2D;
using VTR.Config;
using VTR.Services;
using VTR.UI;

namespace VTR;

public sealed class MainForm : Form
{
    private readonly AppConfig _cfg = AppConfig.Load();
    private readonly VrInputService _vr = new();
    private readonly PttController _ptt = new();
    private readonly AudioService _audio = new();
    private readonly LiveKitVoiceService _voice = new();

    private readonly System.Windows.Forms.Timer _ui = new() { Interval = 50 };

    private VrSnapshot _snap;
    private float _micLevel;
    private volatile bool _closing;

    private XrRuntimeInfo? _rt;
    private int _rtTicks;
    private int _uiTicks;
    private bool _hotkeyLatch;

    private const int WmHotkey = 0x0312;
    private const int HotkeyIdPtt = 0x5649; // 'VI'
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;

    // 控件
    private readonly TextBox _txtServer = new();
    private readonly TextBox _txtRoom = new();
    private readonly TextBox _txtToken = new();
    private readonly Label _lblCallsign = new();
    private readonly Label _lblTest = new();
    private readonly TextBox _txtKey = new();
    private readonly CheckBox _chkAuto = new();
    private readonly Button _btnConnect = new();
    private readonly Button _btnDisconnect = new();
    private readonly Label _lblLk = new();
    private readonly ComboBox _cbInput = new();
    private readonly ComboBox _cbOutput = new();
    private readonly CheckBox _chkPtt = new();
    private readonly NumericUpDown _numOn = new();
    private readonly NumericUpDown _numOff = new();
    private readonly NumericUpDown _numDebounce = new();
    private readonly Button _btnManual = new();
    private readonly ComboBox _cbMode = new();
    private Label _lblHmd = new();
    private Label _lblLeft = new();
    private Label _lblRight = new();
    private Label _lblButtons = new();
    private Label _lblPeers = new();
    private Label _lblFrames = new();
    private readonly Label _lblTrack = new();
    private readonly Label _lblReason = new();
    private readonly Label _lblRuntime = new();
    private readonly Label _lblElevate = new();
    private readonly Button _btnElevate = new();
    private readonly Button _btnRetry = new();
    private readonly ListBox _lstMembers = new();
    private readonly Label _lblMemberErr = new();
    private readonly Dictionary<string, (DateTime At, float Peak)> _lastVoice = new();
    private readonly string _identity = NewCallsign();
    private string _memberSnapshot = "";
    private DateTime _connectedAt = DateTime.MinValue;
    private long _lastVoiceCount;
    private DateTime _lastVoiceChange = DateTime.MinValue;
    private volatile bool _manualDisconnect;
    private volatile bool _connecting;
    private readonly ListBox _log = new();
    private readonly PttLamp _lamp = new();

    public MainForm()
    {
        Text = "VTR 虚拟战术无线电 · PoC 0.9";
        ClientSize = new Size(1080, 760);
        MinimumSize = new Size(980, 700);
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        DoubleBuffered = true;

        BuildUi();
        ApplyConfig();
        WireEvents();

        RestartAudio();
        _vr.Start();

        Log.Line += OnLogLine;
        _ui.Tick += OnUiTick;
        _ui.Start();
    }

    // ---------------- UI ----------------

    private void BuildUi()
    {
        // ---------- 顶部 ----------
        var header = new Panel { Dock = DockStyle.Top, Height = 66, BackColor = Theme.Panel };
        Controls.Add(header);

        header.Controls.Add(new Label
        {
            Text = "VTR · 虚拟战术无线电",
            Font = Theme.Title,
            ForeColor = Theme.Text,
            AutoSize = true,
            Location = new Point(18, 10),
        });

        _lblCallsign.Text = "呼号 " + _identity + " · 每次启动自动生成";
        _lblCallsign.Font = Theme.MonoSmall;
        _lblCallsign.ForeColor = Theme.TextDim;
        _lblCallsign.AutoSize = true;
        _lblCallsign.Location = new Point(20, 40);
        header.Controls.Add(_lblCallsign);

        _lblLk.Text = "未连接";
        _lblLk.Font = Theme.Mono;
        _lblLk.ForeColor = Theme.TextDim;
        _lblLk.AutoSize = true;
        header.Controls.Add(_lblLk);
        header.Resize += (_, _) => _lblLk.Location = new Point(header.Width - _lblLk.Width - 20, 24);

        // ---------- 底部日志 ----------
        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 150, BackColor = Theme.Panel };
        Controls.Add(bottom);

        _log.Dock = DockStyle.Fill;
        _log.BackColor = Theme.PanelAlt;
        _log.ForeColor = Theme.TextDim;
        _log.BorderStyle = BorderStyle.None;
        _log.Font = Theme.MonoSmall;
        _log.HorizontalScrollbar = true;
        bottom.Controls.Add(_log);

        var logBar = new Panel { Dock = DockStyle.Bottom, Height = 36, Padding = new Padding(8, 4, 8, 4) };
        bottom.Controls.Add(logBar);

        var btnExport = new Button { Text = "导出日志", Width = 92, Height = 26, Dock = DockStyle.Right };
        btnExport.Click += (_, _) => ExportLog();
        logBar.Controls.Add(btnExport);

        // ---------- 主体：左右两列 ----------
        var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 10, 12, 8), BackColor = Theme.Bg };
        Controls.Add(body);
        body.BringToFront();

        // 留出 18px 给可能的竖向滚动条，避免分组被裁掉
        var left = new Panel { Dock = DockStyle.Left, Width = 470, AutoScroll = true, BackColor = Theme.Bg };
        body.Controls.Add(left);

        var right = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg };
        body.Controls.Add(right);
        right.BringToFront();

        BuildLeftColumn(left);

        right.Resize += (_, _) => LayoutRight(right);
        BuildRightPanel(right);
        LayoutRight(right);

        Theme.Darken(this);
    }

    private void BuildLeftColumn(Panel left)
    {
        // 连接
        var lk = Group("连接", 0, 0, 436, 192);
        left.Controls.Add(lk);

        AddLabel(lk, "服务器", 12, 24);
        _txtServer.SetBounds(12, 44, 412, 24);
        lk.Controls.Add(_txtServer);

        AddLabel(lk, "房间", 12, 76);
        _txtRoom.SetBounds(12, 96, 196, 24);
        lk.Controls.Add(_txtRoom);

        AddLabel(lk, "房间口令", 220, 76);
        _txtKey.SetBounds(220, 96, 204, 24);
        _txtKey.UseSystemPasswordChar = true;
        lk.Controls.Add(_txtKey);

        _chkAuto.Text = "启动时自动连接";
        _chkAuto.SetBounds(12, 128, 220, 22);
        _chkAuto.Checked = true;
        lk.Controls.Add(_chkAuto);

        _btnConnect.Text = "连接";
        _btnConnect.SetBounds(12, 154, 120, 30);
        lk.Controls.Add(_btnConnect);

        _btnDisconnect.Text = "断开";
        _btnDisconnect.SetBounds(140, 154, 120, 30);
        _btnDisconnect.Enabled = false;
        lk.Controls.Add(_btnDisconnect);

        _txtToken.Visible = false;
        lk.Controls.Add(_txtToken);

        // 音频
        var au = Group("音频", 0, 202, 436, 158);
        left.Controls.Add(au);

        AddLabel(au, "麦克风", 12, 26);
        _cbInput.SetBounds(72, 22, 352, 24);
        _cbInput.DropDownStyle = ComboBoxStyle.DropDownList;
        au.Controls.Add(_cbInput);

        AddLabel(au, "扬声器", 12, 58);
        _cbOutput.SetBounds(72, 54, 352, 24);
        _cbOutput.DropDownStyle = ComboBoxStyle.DropDownList;
        au.Controls.Add(_cbOutput);

        var btnTone = new Button { Text = "测试播放", Bounds = new Rectangle(12, 90, 120, 30) };
        btnTone.Click += async (_, _) => await RunSpeakerTestAsync();
        au.Controls.Add(btnTone);

        var btnRefresh = new Button { Text = "刷新设备", Bounds = new Rectangle(140, 90, 100, 30) };
        btnRefresh.Click += (_, _) => LoadDevices();
        au.Controls.Add(btnRefresh);

        _lblTest.Font = Theme.MonoSmall;
        _lblTest.ForeColor = Theme.TextDim;
        _lblTest.SetBounds(12, 126, 412, 20);
        _lblTest.Text = "";
        au.Controls.Add(_lblTest);

        // 空间 PTT
        var pt = Group("空间 PTT", 0, 370, 436, 156);
        left.Controls.Add(pt);

        _chkPtt.Text = "启用手柄靠近头显发射";
        _chkPtt.SetBounds(12, 22, 300, 22);
        pt.Controls.Add(_chkPtt);

        AddLabel(pt, "进入 (cm)", 12, 54);
        _numOn.SetBounds(100, 50, 70, 24);
        _numOn.Minimum = 2; _numOn.Maximum = 100; _numOn.DecimalPlaces = 0; _numOn.Increment = 1;
        pt.Controls.Add(_numOn);

        AddLabel(pt, "退出 (cm)", 200, 54);
        _numOff.SetBounds(290, 50, 70, 24);
        _numOff.Minimum = 3; _numOff.Maximum = 150; _numOff.DecimalPlaces = 0; _numOff.Increment = 1;
        pt.Controls.Add(_numOff);

        AddLabel(pt, "触发方式", 12, 86);
        _cbMode.SetBounds(86, 82, 150, 24);
        _cbMode.DropDownStyle = ComboBoxStyle.DropDownList;
        _cbMode.Items.AddRange(new object[] { "靠近头显", "靠近+按住扳机", "按住扳机", "按住握持" });
        _cbMode.SelectedIndex = 0;
        pt.Controls.Add(_cbMode);

        AddLabel(pt, "去抖 (ms)", 250, 86);
        _numDebounce.SetBounds(330, 82, 70, 24);
        _numDebounce.Minimum = 0; _numDebounce.Maximum = 1000; _numDebounce.Increment = 10;
        pt.Controls.Add(_numDebounce);

        _btnManual.Text = "按住手动发射";
        _btnManual.SetBounds(12, 114, 200, 30);
        pt.Controls.Add(_btnManual);
    }

    private void BuildRightPanel(Panel right)
    {
        right.Controls.Add(_lamp);
        right.Controls.Add(_lblReason);
        right.Controls.Add(_lblElevate);
        right.Controls.Add(_btnElevate);
        right.Controls.Add(_btnRetry);

        _lblReason.ForeColor = Theme.TextDim;
        _lblElevate.ForeColor = Theme.Warn;

        _btnElevate.Text = "以管理员身份重启";
        _btnElevate.Visible = false;

        _btnRetry.Text = "重试连接";
        _btnRetry.Visible = false;

        var members = Group("频道成员（▲ 正在发射）", 0, 0, 400, 300);
        right.Controls.Add(members);

        _lstMembers.BorderStyle = BorderStyle.None;
        _lstMembers.BackColor = Theme.Panel;
        _lstMembers.ForeColor = Theme.Text;
        _lstMembers.Font = Theme.Mono;
        _lstMembers.IntegralHeight = false;
        members.Controls.Add(_lstMembers);

        _lblMemberErr.ForeColor = Theme.Bad;
        _lblMemberErr.Text = "";
        members.Controls.Add(_lblMemberErr);

        right.Controls.Add(_lblRuntime);
        right.Controls.Add(_lblTrack);
        right.Controls.Add(_lblFrames);

        _lblTrack.ForeColor = Theme.TextDim;
        _lblTrack.Font = Theme.MonoSmall;
        _lblTrack.Text = "";

        _lblRuntime.ForeColor = Theme.TextDim;
        _lblRuntime.Font = Theme.MonoSmall;
        _lblRuntime.Text = "OpenXR 运行时：检测中…";

        _lblFrames.ForeColor = Theme.TextDim;
        _lblFrames.Font = Theme.MonoSmall;
        _lblFrames.Text = "";
    }

    /// <summary>右侧用代码排版，避免窗口尺寸变化时控件重叠或被裁掉。</summary>
    private void LayoutRight(Panel right)
    {
        int w = right.ClientSize.Width;
        int h = right.ClientSize.Height;

        _lamp.SetBounds(0, 0, 170, 104);

        _lblReason.SetBounds(182, 6, Math.Max(180, w - 194), 22);

        var hint = _lblElevate;
        hint.SetBounds(182, 30, Math.Max(180, w - 194), 52);

        _btnElevate.SetBounds(182, 84, 150, 28);
        _btnRetry.SetBounds(340, 84, 100, 28);

        int membersTop = 112;
        int footerH = 76;
        int membersH = Math.Max(180, h - membersTop - footerH - 6);

        var members = right.Controls.OfType<GroupBox>().FirstOrDefault();
        if (members is not null)
        {
            members.SetBounds(0, membersTop, w, membersH);
            _lstMembers.SetBounds(10, 24, Math.Max(160, w - 24), Math.Max(80, membersH - 92));
            _lblMemberErr.SetBounds(10, membersH - 62, Math.Max(160, w - 24), 52);
        }

        _lblRuntime.SetBounds(0, membersTop + membersH + 6, w, 18);
        _lblTrack.SetBounds(0, membersTop + membersH + 26, w, 18);
        _lblFrames.SetBounds(0, membersTop + membersH + 46, w, 18);
    }

    private static GroupBox Group(string text, int x, int y, int w, int h) =>
        new() { Text = text, Bounds = new Rectangle(x, y, w, h), ForeColor = Theme.TextDim };

    private static void AddLabel(Control parent, string text, int x, int y) =>
        parent.Controls.Add(new Label { Text = text, AutoSize = true, ForeColor = Theme.TextDim, Location = new Point(x, y) });

    private static void AddStatus(Control parent, string caption, int x, int y, out Label value)
    {
        parent.Controls.Add(new Label
        {
            Text = caption, AutoSize = true, ForeColor = Theme.TextDim, Location = new Point(x, y),
        });
        value = new Label
        {
            Text = "—", AutoSize = true, ForeColor = Theme.Text, Font = Theme.Mono, Location = new Point(x + 170, y - 2),
        };
        parent.Controls.Add(value);
    }

    // ---------------- 逻辑 ----------------

    private void ApplyConfig()
    {
        _txtServer.Text = _cfg.ServerUrl;
        _txtRoom.Text = _cfg.Room;
        _txtToken.Text = _cfg.Token;
        _cfg.Identity = _identity;
        _txtKey.Text = _cfg.RoomKey;
        _chkAuto.Checked = _cfg.AutoConnect;
        _chkPtt.Checked = _cfg.PttEnabled;
        _numOn.Value = (decimal)Math.Round(_cfg.OnThresholdM * 100);
        _numOff.Value = (decimal)Math.Round(_cfg.OffThresholdM * 100);
        _numDebounce.Value = _cfg.DebounceMs;
        _cbMode.SelectedIndex = Math.Clamp(_cfg.PttMode, 0, 3);
        _ptt.TriggerMode = (PttTrigger)_cbMode.SelectedIndex;

        _ptt.Enabled = _cfg.PttEnabled;
        _ptt.OnThresholdM = _cfg.OnThresholdM;
        _ptt.OffThresholdM = _cfg.OffThresholdM;
        _ptt.DebounceMs = _cfg.DebounceMs;

        LoadDevices();
    }

    private void LoadDevices()
    {
        _cbInput.Items.Clear();
        _cbInput.Items.Add("（系统默认）");
        foreach (var d in AudioService.InputDevices()) _cbInput.Items.Add(d);
        _cbInput.SelectedIndex = 0;

        _cbOutput.Items.Clear();
        _cbOutput.Items.Add("（系统默认）");
        foreach (var d in AudioService.OutputDevices()) _cbOutput.Items.Add(d);
        _cbOutput.SelectedIndex = 0;

        if (!string.IsNullOrEmpty(_cfg.InputDevice))
        {
            int i = _cbInput.Items.IndexOf(_cfg.InputDevice);
            if (i >= 0) _cbInput.SelectedIndex = i;
        }
        if (!string.IsNullOrEmpty(_cfg.OutputDevice))
        {
            int i = _cbOutput.Items.IndexOf(_cfg.OutputDevice);
            if (i >= 0) _cbOutput.SelectedIndex = i;
        }
    }

    private void WireEvents()
    {
        _vr.Updated += OnVrUpdated;
        _ptt.Changed += OnPttChanged;
        _audio.FrameReady += OnFrameReady;
        _voice.Disconnected += OnVoiceDisconnected;
        _audio.MicLevel += v => _micLevel = v;
        _voice.RemoteAudio += (id, samples) =>
        {
            _audio.PushRemote(id, samples);

            // 只有真的有声才点亮 ▲ —— 静音帧也走这条回调，不能拿它当"在说话"
            float peak = 0f;
            for (int i = 0; i < samples.Length; i++)
            {
                float a = Math.Abs((int)samples[i]) / 32768f;
                if (a > peak) peak = a;
            }
            if (peak > 0.004f) _lastVoice[id] = (DateTime.UtcNow, peak);
        };
        _voice.RemoteTrackStarted += id => _audio.AddRemote(id);
        _voice.RemoteTrackEnded += id => _audio.RemoveRemote(id);
        _voice.Log += msg => Log.Info(msg);
        _voice.ParticipantsChanged += () => { };

        _btnConnect.Click += async (_, _) => await ConnectAsync();
        _btnDisconnect.Click += async (_, _) => await DisconnectAsync();
        _cbMode.SelectedIndexChanged += (_, _) =>
        {
            _ptt.TriggerMode = (PttTrigger)_cbMode.SelectedIndex;
            _cfg.PttMode = _cbMode.SelectedIndex;
            Log.Info("PTT 触发方式: " + _cbMode.Text);
        };

        _chkPtt.CheckedChanged += (_, _) =>
        {
            _ptt.Enabled = _chkPtt.Checked;
            _cfg.PttEnabled = _chkPtt.Checked;
            if (!_chkPtt.Checked) _ptt.ForceOff("PTT 已禁用");
        };
        _numOn.ValueChanged += (_, _) =>
        {
            _ptt.OnThresholdM = (double)_numOn.Value / 100.0;
            if (_ptt.OffThresholdM <= _ptt.OnThresholdM) _numOff.Value = _numOn.Value + 5;
        };
        _numOff.ValueChanged += (_, _) => _ptt.OffThresholdM = (double)_numOff.Value / 100.0;
        _numDebounce.ValueChanged += (_, _) => _ptt.DebounceMs = (int)_numDebounce.Value;

        _btnElevate.Click += (_, _) =>
        {
            if (Equals(_btnElevate.Tag, "restart")) RestartSteamVr();
            else RelaunchAsAdmin();
        };

        _btnRetry.Click += (_, _) =>
        {
            _vr.RequestRetry();
            _btnRetry.Visible = false;
        };

        _btnManual.MouseDown += (_, _) => _ptt.ManualPtt = true;
        _btnManual.MouseUp += (_, _) => _ptt.ManualPtt = false;
        _btnManual.Leave += (_, _) => _ptt.ManualPtt = false;

        _cbInput.SelectedIndexChanged += (_, _) => RestartAudio();
        _cbOutput.SelectedIndexChanged += (_, _) => RestartAudio();
    }

    private static string NewCallsign()
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        var chars = new char[4];
        for (int i = 0; i < 4; i++) chars[i] = alphabet[Random.Shared.Next(alphabet.Length)];
        return "VTR-" + new string(chars);
    }

    private async Task RunSpeakerTestAsync()
    {
        _lblTest.ForeColor = Theme.TextDim;
        _lblTest.Text = "正在测试播放…";
        Log.Info("开始播放测试音（440Hz）");

        var (ok, peak) = await _audio.PlayTestToneVerifiedAsync();
        if (!ok)
        {
            _lblTest.ForeColor = Theme.Bad;
            _lblTest.Text = "播放链路没起来（看日志里的扬声器报错）";
            return;
        }
        if (peak < 0)
        {
            _lblTest.ForeColor = Theme.Warn;
            _lblTest.Text = "已播放，但无法回环验证（输出不是系统默认设备）";
            Log.Info("测试音已播放；回环验证只覆盖系统默认输出设备");
            return;
        }
        if (peak > 0.005f)
        {
            _lblTest.ForeColor = Theme.Ok;
            _lblTest.Text = $"播放正常 · 检测到输出电平 {peak:P0}";
            Log.Info($"测试音回环检测通过，输出电平 {peak:P0}");
        }
        else
        {
            _lblTest.ForeColor = Theme.Bad;
            _lblTest.Text = "没有检测到输出电平：设备静音/虚拟声卡/音量为 0";
            Log.Warn("测试音已播放，但系统输出回环没有测到电平");
        }
    }

    private void SetMemberError(string? msg)
    {
        // 可能在 SDK 的回调线程上调用，统一切回 UI 线程
        if (InvokeRequired)
        {
            try { BeginInvoke(() => SetMemberError(msg)); } catch { }
            return;
        }

        string text = msg ?? "";
        if (_lblMemberErr.Text == text) return;
        _lblMemberErr.Text = text;
        if (text.Length > 0) Log.Warn("[界面异常] " + text.Replace("\n", " "));
    }

    private void OnVoiceDisconnected()
    {
        if (_manualDisconnect) return;

        double ago = (DateTime.UtcNow - _connectedAt).TotalSeconds;
        if (ago < 5 && _connectedAt != DateTime.MinValue)
            SetMemberError("连接被服务端断开：最常见原因是呼号重复 —— 同一呼号只能有一个人在线。");
        else
            SetMemberError("与服务器断开连接。");

        BeginInvoke(() =>
        {
            _btnConnect.Enabled = true;
            _btnDisconnect.Enabled = false;
            _lblLk.Text = "未连接";
            _lblLk.ForeColor = Theme.Bad;
        });
    }

    /// <summary>成员列表：▲ = 正在发射，· = 在信道里但没说话。</summary>
    private void RefreshMembers()
    {
        var sb = new System.Text.StringBuilder();

        bool selfTx = _ptt.IsOn && _micLevel > 0.004f;
        int selfLevel = selfTx ? (int)Math.Round(Math.Min(1f, _micLevel) * 100) : 0;
        sb.AppendFormat("{0} {1,-14} {2,3}%（你）\n", selfTx ? "▲" : "·", _identity, selfLevel);

        foreach (var id in _voice.RemoteIdentities().OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            bool seen = _lastVoice.TryGetValue(id, out var act);
            bool tx = seen && act.Peak > 0.004f && (DateTime.UtcNow - act.At).TotalMilliseconds < 700;
            int level = tx ? (int)Math.Round(Math.Min(1f, act.Peak) * 100) : 0;
            sb.AppendFormat("{0} {1,-14} {2,3}%\n", tx ? "▲" : "·", id, level);
        }

        string text = sb.ToString();
        if (text == _memberSnapshot) return;
        _memberSnapshot = text;

        _lstMembers.BeginUpdate();
        _lstMembers.Items.Clear();
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            _lstMembers.Items.Add(line);
        _lstMembers.EndUpdate();
    }

    private void RestartAudio()
    {
        try
        {
            _audio.StopCapture();
            _audio.StopPlayback();
            _audio.InputDeviceNumber = _cbInput.SelectedIndex <= 0 ? -1 : _cbInput.SelectedIndex - 1;
            _audio.OutputDeviceNumber = _cbOutput.SelectedIndex <= 0 ? -1 : _cbOutput.SelectedIndex - 1;
            _audio.StartCapture();
            _audio.StartPlayback();
        }
        catch (Exception ex)
        {
            Log.Error("音频设备切换失败: " + ex.Message);
        }
    }

    private async Task ConnectAsync()
    {
        if (_connecting) return;      // 自动连接和手动点击可能撞在一起
        _connecting = true;

        string serverUrl = _txtServer.Text.Trim();
        string room = _txtRoom.Text.Trim();
        string identity = _identity;
        string key = _txtKey.Text.Trim();

        _btnConnect.Enabled = false;
        try
        {
            SaveCfg();
            SetMemberError(null);

            string token;
            if (key.Length > 0)
            {
                // 连接前先问服务端：这个呼号是不是已经在里面了
                var (members, _) = await TokenClient.ListMembersAsync(_cfg.ApiBase, room, key);
                if (members is not null &&
                    members.Any(x => string.Equals(x, identity, StringComparison.OrdinalIgnoreCase)))
                {
                    var answer = MessageBox.Show(
                        this,
                        $"呼号「{identity}」已经在房间里了。\n\n"
                        + "可能是朋友用了同一个呼号，也可能是你自己在另一台设备上还连着。\n"
                        + "同一呼号只能有一个人在线 —— 继续连接会把对方踢下线。",
                        "呼号冲突",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Warning,
                        MessageBoxDefaultButton.Button2);
                    if (answer != DialogResult.Yes)
                    {
                        SetMemberError("呼号冲突，已取消连接。重开程序会拿到新呼号。");
                        _btnConnect.Enabled = true;
                        return;
                    }
                }

                _lblLk.Text = "鉴权中…";
                _lblLk.ForeColor = Theme.TextDim;
                Log.Info($"向鉴权服务请求 Token（房间 {room}，呼号 {identity}）");
                var r = await TokenClient.FetchAsync(_cfg.ApiBase, room, identity, key);
                if (string.IsNullOrEmpty(r.Token))
                    throw new Exception(r.Error ?? "鉴权失败");
                token = r.Token;
                if (!string.IsNullOrEmpty(r.Url)) serverUrl = r.Url;
                Log.Info("鉴权成功，Token 已获取");
            }
            else if (_cfg.Token.Length > 0)
            {
                token = _cfg.Token;      // 手工 Token 兜底（老配置）
                Log.Info("使用配置里的手工 Token");
            }
            else
            {
                throw new Exception("没有房间口令，也没有手工 Token");
            }

            _lblLk.Text = "连接中…";
            await _voice.ConnectAsync(serverUrl, token);
            _btnDisconnect.Enabled = true;
            _lblLk.Text = "已连接";
            _lblLk.ForeColor = Theme.Ok;
            _connectedAt = DateTime.UtcNow;
            _lastVoiceChange = DateTime.UtcNow;
            SetMemberError(null);
            RefreshMembers();
        }
        catch (Exception ex)
        {
            Log.Error("连接失败: " + ex.Message);
            _lblLk.Text = "连接失败";
            _lblLk.ForeColor = Theme.Bad;
            SetMemberError("连接失败：" + ex.Message);
            _btnConnect.Enabled = true;
        }
        finally
        {
            _connecting = false;
        }
    }

    private async Task DisconnectAsync()
    {
        _manualDisconnect = true;
        _ptt.ForceOff("连接断开");
        await _voice.DisconnectAsync();
        _btnConnect.Enabled = true;
        _btnDisconnect.Enabled = false;
        _lblLk.Text = "未连接";
        _lblLk.ForeColor = Theme.TextDim;
        SetMemberError(null);
        _memberSnapshot = "";
        _lastVoice.Clear();
        RefreshMembers();
        _manualDisconnect = false;
    }

    private void SaveCfg()
    {
        _cfg.ServerUrl = _txtServer.Text.Trim();
        _cfg.Room = _txtRoom.Text.Trim();
        _cfg.Identity = _identity;
        _cfg.RoomKey = _txtKey.Text.Trim();
        _cfg.AutoConnect = _chkAuto.Checked;
        _cfg.OnThresholdM = (double)_numOn.Value / 100.0;
        _cfg.OffThresholdM = (double)_numOff.Value / 100.0;
        _cfg.DebounceMs = (int)_numDebounce.Value;
        _cfg.PttMode = _cbMode.SelectedIndex;
        _cfg.PttEnabled = _chkPtt.Checked;
        _cfg.InputDevice = _cbInput.SelectedIndex > 0 ? _cbInput.Text : "";
        _cfg.OutputDevice = _cbOutput.SelectedIndex > 0 ? _cbOutput.Text : "";
        _cfg.Save();
    }

    private void OnVrUpdated(VrSnapshot s)
    {
        _snap = s;
        _ptt.Update(s);
        _voice.Muted = !_ptt.IsOn;
    }

    private void OnPttChanged(bool on)
    {
        _voice.Muted = !on;
        Log.Info(on ? "PTT ON → 开始发射" : "PTT OFF → 静音门控");
        if (IsHandleCreated && !_closing)
            BeginInvoke(() => { _lamp.Active = on; _lamp.Invalidate(); });
    }

    private void OnFrameReady(short[] frame)
    {
        _voice.PushMicFrame(frame);
    }

    private void OnLogLine(string line)
    {
        if (_closing || !IsHandleCreated) return;
        try
        {
            BeginInvoke(() =>
            {
                _log.Items.Add(line);
                if (_log.Items.Count > 500) _log.Items.RemoveAt(0);
                _log.TopIndex = _log.Items.Count - 1;
            });
        }
        catch { }
    }

    private void OnUiTick(object? sender, EventArgs e)
    {
        var s = _snap;
        // 三段分开显示，避免把"运行时找到了/客户端连上了/位姿有效"混成一句
        if (!_vr.IsInitialized)
        {
            _lblHmd.Text = "未连接 · 初始化失败";
            _lblHmd.ForeColor = Theme.Warn;
        }
        else
        {
            _lblHmd.Text = s.HmdValid
                ? "已连接 · 追踪正常"
                : "已连接 · " + (string.IsNullOrEmpty(s.Status) ? "无位姿" : s.Status);
            _lblHmd.ForeColor = s.HmdValid ? Theme.Ok : Theme.Warn;
        }
        string left = float.IsNaN(s.LeftDist) ? "—" : $"{s.LeftDist * 100:F0}cm";
        string right = float.IsNaN(s.RightDist) ? "—" : $"{s.RightDist * 100:F0}cm";
        string keys = $"扳机 L{s.LeftTriggerAxis:0.00} R{s.RightTriggerAxis:0.00} · 握持 {(s.LeftGrip ? "左" : "—")}{(s.RightGrip ? "右" : "")}";
        _lblTrack.Text = $"追踪 {_lblHmd.Text} · 左 {left} 右 {right} · {keys} · 房间 {_voice.ParticipantCount} 人";
        _lblFrames.Text = string.Format(
            "↑{0} 有声{1} 峰{2:P0} ｜ ↓{3} 有声{4} 丢{5}",
            _voice.FramesSent, _voice.VoiceFramesSent, _voice.TxPeak,
            _audio.RxFrames, _audio.RxVoiceFrames, _audio.RxDropped);
        _lblReason.Text = _ptt.IsOn ? "发射中 · " + _ptt.Reason : _ptt.Reason;
        _lamp.Active = _ptt.IsOn;
        _lamp.Level = _micLevel;
        _lamp.Invalidate();

        if (++_uiTicks % 5 == 0) RefreshMembers();

        long vc = _voice.VoiceFramesSent;
        if (vc != _lastVoiceCount)
        {
            _lastVoiceCount = vc;
            _lastVoiceChange = DateTime.UtcNow;
        }
        if (_ptt.IsOn && _voice.Connected && (DateTime.UtcNow - _lastVoiceChange).TotalSeconds > 2)
            SetMemberError("PTT 已开，但 2 秒内没有采集到声音：麦克风可能选成了虚拟设备。");
        else if (_lblMemberErr.Text.StartsWith("PTT 已开"))
            SetMemberError(null);

        // 每 2 秒刷一次运行时（注册表读取不必每帧做）
        if (++_rtTicks % 40 == 0 || _rt is null)
        {
            _rt = RuntimeDetector.Query();
            _lblRuntime.Text = RuntimeDetector.Describe(_rt);
            _lblRuntime.ForeColor = _rt.IsSteamVr ? Theme.Ok : Theme.Warn;
        }

        var rt = _rt!;
        bool needRestart = _vr.NeedsSteamVrRestart;
        bool paused = _vr.Paused;
        bool needAdmin = _vr.NeedsElevation && !needRestart;
        bool runtimeMismatch = !needRestart && !paused && !needAdmin && !_vr.IsInitialized && !rt.IsSteamVr;

        string hint = "";
        string action = "";
        if (needRestart || paused)
        {
            hint = "SteamVR 的命名空间入口不可用：新连接一律超时（已连接的不受影响）。\n"
                 + "客户端修不了，只能重启 SteamVR —— 会中断当前 VR 会话。";
            action = "restart";
        }
        else if (needAdmin)
        {
            hint = "SteamVR 以管理员权限运行，VTR 权限不足。\n需要以管理员身份重启 VTR。";
            action = "elevate";
        }
        else if (runtimeMismatch)
        {
            hint = $"当前活动 OpenXR 运行时是 {rt.ActiveName}，VRChat 没走 SteamVR，\n所以 OpenVR 读不到位姿。切回 SteamVR 运行时即可，或先用热键 PTT。";
        }

        if (_lblElevate.Text != hint) _lblElevate.Text = hint;
        bool show = hint.Length > 0;
        if (_lblElevate.Visible != show) _lblElevate.Visible = show;

        bool showAction = action.Length > 0;
        if (_btnElevate.Visible != showAction) _btnElevate.Visible = showAction;
        _btnElevate.Tag = action;
        _btnElevate.Text = action == "restart" ? "重启 SteamVR" : "以管理员身份重启";

        if (_btnRetry.Visible != paused) _btnRetry.Visible = paused;
    }

    private void RestartSteamVr()
    {
        var answer = MessageBox.Show(
            this,
            "重启 SteamVR 会中断当前 VR 会话（VRChat 会被踢出 VR），然后自动重新启动 SteamVR。\n\n只在你确认现在可以中断 VR 时继续。",
            "重启 SteamVR",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes) return;

        _btnElevate.Enabled = false;
        _btnRetry.Enabled = false;
        Log.Info("用户请求重启 SteamVR");

        var t = new Thread(() =>
        {
            bool ok = SteamVrControl.Restart(msg => Log.Info("[SteamVR] " + msg));
            if (ok)
            {
                Log.Info("[SteamVR] 重启完成，恢复连接尝试");
                _vr.RequestRetry();
            }
            else
            {
                Log.Warn("[SteamVR] 重启未成功，保留现场，请手工从 Steam 启动 SteamVR");
            }

            BeginInvoke(() =>
            {
                _btnElevate.Enabled = true;
                _btnRetry.Enabled = true;
            });
        })
        { IsBackground = true, Name = "vtr-steamvr-restart" };
        t.Start();
    }

    private void RelaunchAsAdmin()
    {
        try
        {
            var psi = new ProcessStartInfo(Application.ExecutablePath)
            {
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = AppContext.BaseDirectory,
            };
            Process.Start(psi);
            Close();
        }
        catch (Exception ex)
        {
            Log.Warn("提权重启被取消或失败: " + ex.Message);
        }
    }

    private void ExportLog()
    {
        try
        {
            var target = Path.Combine(AppContext.BaseDirectory,
                $"vtr-log-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            var lines = new List<string>();
            foreach (var item in _log.Items) lines.Add(item?.ToString() ?? "");
            File.WriteAllLines(target, lines);
            Log.Info("日志已导出: " + target);
        }
        catch (Exception ex)
        {
            Log.Error("导出日志失败: " + ex.Message);
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // 全局热键兜底：Ctrl+Alt+Space 切换发射（没有可用追踪时的唯一手段）
        if (!RegisterHotKey(Handle, HotkeyIdPtt, ModControl | ModAlt, 0x20))
            Log.Warn("热键 Ctrl+Alt+Space 注册失败（可能被其他程序占用）");
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmHotkey && m.WParam.ToInt32() == HotkeyIdPtt)
        {
            _hotkeyLatch = !_hotkeyLatch;
            _ptt.ManualPtt = _hotkeyLatch;
            Log.Info(_hotkeyLatch ? "热键 PTT ON（Ctrl+Alt+Space 再按一次关闭）" : "热键 PTT OFF");
            return;
        }
        base.WndProc(ref m);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        // 启动即连：口令在配置里就直接鉴权，不用再手工贴 token
        if (_chkAuto.Checked && _txtKey.Text.Trim().Length > 0)
            _ = ConnectAsync();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _closing = true;
        _ui.Stop();
        try { UnregisterHotKey(Handle, HotkeyIdPtt); } catch { }
        try { SaveCfg(); } catch { }
        _ptt.ForceOff("程序退出");
        _vr.Dispose();
        _audio.Dispose();
        try { _voice.DisposeAsync().AsTask().Wait(1500); } catch { }
        base.OnFormClosing(e);
    }

    /// <summary>PTT 指示灯：大圆点 + 电平条。</summary>
    private sealed class PttLamp : Panel
    {
        public bool Active { get; set; }
        public float Level { get; set; }

        public PttLamp()
        {
            DoubleBuffered = true;
            BackColor = Theme.Panel;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Panel);

            var rect = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = Theme.Round(rect, 10))
            using (var pen = new Pen(Theme.Line))
                g.DrawPath(pen, path);

            var color = Active ? Theme.PttOn : Theme.TextDim;
            using (var b = new SolidBrush(Color.FromArgb(Active ? 40 : 20, color)))
                g.FillEllipse(b, 18, 22, 76, 76);
            using (var b = new SolidBrush(color))
                g.FillEllipse(b, 32, 36, 48, 48);

            using var f = new Font("Segoe UI", 13f, FontStyle.Bold);
            using var tb = new SolidBrush(Active ? Theme.PttOn : Theme.TextDim);
            g.DrawString(Active ? "发射" : "待机", f, tb, 108, 34);

            // 电平条
            var barBg = new Rectangle(108, 66, Math.Max(40, Width - 128), 10);
            using (var b = new SolidBrush(Theme.PanelAlt)) g.FillRectangle(b, barBg);
            int w = (int)(barBg.Width * Math.Clamp(Level, 0f, 1f));
            if (w > 0)
                using (var b = new SolidBrush(Active ? Theme.PttOn : Theme.Accent))
                    g.FillRectangle(b, new Rectangle(barBg.X, barBg.Y, w, barBg.Height));
        }
    }
}
