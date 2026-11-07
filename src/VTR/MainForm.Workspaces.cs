using VTR.Services;
using VTR.UI;

namespace VTR;

public sealed partial class MainForm
{
    private async Task TryAutoConnectAsync()
    {
        try
        {
            if (_cfg.AuthMode == 0) await AutoConnectAsync(_cfg.ServerApi);
            else
            {
                _ctl.BaseUrl = _cfg.ServerApi;
                var parts = _cfg.AuthSecret.Split(':', 2);
                var login = _cfg.AuthMode == 1 ? await _ctl.JoinTokenAsync(_cfg.AuthSecret, _cfg.Callsign)
                    : await _ctl.JoinAccountAsync(parts[0], parts.Length > 1 ? parts[1] : "", _cfg.Callsign);
                _state = "已连接";
                var channel = login.Channels.FirstOrDefault(c => c.Kind != "broadcast");
                if (channel != null) { _channelId = channel.Id; _channelName = channel.Name; await JoinChannelAsync(channel); }
            }
        }
        catch (Exception ex) { _talkAllowed = false; Toast("自动登录失败：" + ex.Message); }
    }
    private readonly InputMapping _mapping = new();
    private readonly ChannelFeedback _feedback = new();
    private HashSet<string> _joined = new();
    private string? _txId;
    private bool _talkAllowed, _emergency, _vrPage, _inputTesting, _needsRelease;
    private void ApplyMapping()
    {
        _ptt.OnThresholdM = _cfg.OnM; _ptt.OffThresholdM = _cfg.OffM; _ptt.DebounceMs = _cfg.DebounceMs;
        _mapping.LeftEnabled = _cfg.LeftHand; _mapping.RightEnabled = _cfg.RightHand;
        _mapping.Actions = _cfg.Mapping.Select(x => (InputAction)x).ToArray(); _mapping.Reset();
    }
    private void UpdateInputs()
    {
        if (_needsRelease && !_mousePtt && !_keyPtt && !_snapshot.LeftTrigger && !_snapshot.RightTrigger && !_snapshot.LeftGrip && !_snapshot.RightGrip && _snapshot.LeftTriggerAxis < .5f && _snapshot.RightTriggerAxis < .5f && _snapshot.MinDist > _ptt.OffThresholdM) _needsRelease = false;
        _ptt.Enabled = CanTransmit;
        var sample = _snapshot;
        if (_inputTesting) { _ptt.Update(sample); return; }
        if (_cfg.MappingEnabled)
        {
            sample = _mapping.Evaluate(sample, _ptt.OnThresholdM, _ptt.OffThresholdM, _ptt.IsOn);
            _ptt.TriggerMode = PttTrigger.Distance;
        }
        else _ptt.TriggerMode = (PttTrigger)Math.Clamp(_cfg.PttMode, 0, 3);
        _ptt.Update(sample);
    }
    private async Task CycleTransmitAsync(int direction)
    {
        if (_ptt.IsOn || _switching || _closing || _inputTesting) return;
        var choices = _ctl.Channels.Where(c => _joined.Contains(c.Id) && c.CanTransmit).ToList();
        if (choices.Count == 0) { Toast("请先加入可发射的频道"); return; }
        int i = choices.FindIndex(c => c.Id == _txId);
        await ChangeMembershipAsync(choices[(i + direction + choices.Count) % choices.Count], "select");
    }
    private List<ChannelInfo> DisplayChannels() => _demo ? new()
    {
        new("demo-ch", "绿队", "voice", "public", 50, true, true, true),
        new("squad", "指挥频道", "voice", "restricted", 50, true, true, false),
        new("red", "红队", "voice", "public", 50, true, true, false),
        new("demo-b1", "导演部广播", "broadcast", "public", 80, true, false, false),
        new("demo-b2", "玩家指挥广播", "broadcast", "public", 60, true, false, false)
    } : _ctl.Channels;
    private string TxName => DisplayChannels().FirstOrDefault(c => c.Id == _txId)?.Name ?? "尚未选择";
    private void Card(Graphics g, RectangleF r, string title)
    {
        Draw.Fill(g, r, Theme.Panel, 10); Draw.Stroke(g, r, Theme.Stroke, 10);
        TextAt(g, title, Theme.BodyBold, Theme.Text, r.X + 16, r.Y + 10, r.Width - 32, 28);
        using var pen = new Pen(Theme.Stroke); g.DrawLine(pen, r.X + 12, r.Y + 48, r.Right - 12, r.Y + 48);
    }
    private void Sidebar(Graphics g, float h)
    {
        Draw.Fill(g, new RectangleF(0, 0, 220, h), Theme.Side);
        TextAt(g, "VTR", Theme.Brand, Theme.Accent, 20, 16, 180, 36);
        TextAt(g, "虚拟战术无线电", Theme.Small, Theme.TextMuted, 20, 54, 180);
        Button(g, "lobby", new(12, 94, 196, 40), "通信大厅", !_vrPage);
        Button(g, "vr", new(12, 142, 196, 40), "VR 控制面板", _vrPage);
        float y = 210 - _channelScroll;
        var saved = g.Save(); g.SetClip(new RectangleF(8, 202, 204, Math.Max(1, h - 338)));
        foreach (bool broadcast in new[] { false, true })
        {
            TextAt(g, broadcast ? "关联广播源" : "战术频道", Theme.Small, Theme.TextMuted, 20, y, 180); y += 34;
            foreach (var c in DisplayChannels().Where(c => (c.Kind == "broadcast") == broadcast))
            {
                var r = new RectangleF(12, y, 196, 60);
                bool joined = _joined.Contains(c.Id), tx = c.Id == _txId;
                if (c.Id == _channelId || tx) { Draw.Fill(g, r, Theme.AccentBg, 8); Draw.Stroke(g, r, Theme.AccentDim, 8); }
                TextAt(g, c.Name, Theme.BodyBold, tx ? Theme.Accent : Theme.Text, 24, y + 4, 168);
                TextAt(g, tx ? "当前发射 · 已加入" : joined ? "已加入 · 收听中" : broadcast ? _bindings.Any(b => b.ChannelId == c.Id) ? "自动收听中" : "未绑定" : "未加入", Theme.Tiny, Theme.TextMuted, 24, y + 30, 168);
                bool actionable = !broadcast || c.CanTransmit || c.CanManage;
                if (actionable && y >= 202 && y + 60 <= h - 136) _hits["channel:" + c.Id] = r;
                y += 68;
            }
            y += 18;
        }
        g.Restore(saved);
        TextAt(g, _demo ? "炎黄 · 已连接" : _ctl.Callsign.Length > 0 ? _ctl.Callsign + " · " + _state : "尚未登录", Theme.Small, Theme.TextDim, 20, h - 116, 180);
        TextAt(g, "VTR Tactical Dark", Theme.Tiny, Theme.TextMuted, 20, h - 88, 180);
        Button(g, "connect", new(12, h - 52, 196, 36), Connected ? "重新连接服务器" : "连接服务器");
    }
    private void Welcome(Graphics g, float w, float h)
    {
        float x = 244, width = w - 268;
        Card(g, new(x, 94, width, h - 118), "登录与服务器连接");
        TextAt(g, "保持联络，协同行动", Theme.H1, Theme.Text, x + 28, 178, width - 56, 56);
        TextAt(g, "独立语音通信 · 多频道监听 · SteamVR 手柄输入", Theme.Body, Theme.TextMuted, x + 28, 256, width - 56);
        TextAt(g, "匿名 / 身份 Token / 账户密码", Theme.Body, Theme.Accent, x + 28, 312, width - 56);
        TextAt(g, _cfg.ServerApi, Theme.NumSmall, Theme.TextMuted, x + 28, 360, width - 56);
        Button(g, "connect", new(x + 28, 424, Math.Min(360, width - 56), 60), "连接并登录", true);
        TextAt(g, "广播随频道自动收听；发射目标可在 VR 控制面板切换。", Theme.Small, Theme.TextMuted, x + 28, 524, width - 56);
    }
    private void Context(Graphics g, float w, float h)
    {
        float x = _layout.Content.X, right = _layout.Devices.X, cw = _layout.Content.Width;
        Button(g, "lobby", new(x, 16, 112, 40), "通信大厅", !_vrPage);
        Button(g, "vr", new(x + 124, 16, 128, 40), "VR 控制面板", _vrPage);
        if (_vrPage) VrWorkspace(g, x, cw, h); else LobbyWorkspace(g, x, cw, h);
        DeviceCards(g, right, 232, h);
    }
    private void LobbyWorkspace(Graphics g, float x, float width, float h)
    {
        var channel = DisplayChannels().FirstOrDefault(c => c.Id == _channelId);
        Card(g, _layout.Details, channel?.Kind == "broadcast" ? "多人广播频道" : "频道详情");
        TextAt(g, _channelName.Length > 0 ? _channelName : "选择频道查看详情", Theme.H1, Theme.Text, x + 16, 134, width - 32, 40);
        TextAt(g, _channelId == _txId ? "当前发射 · 已加入收听" : _channelId != null && _joined.Contains(_channelId) ? "已加入 · 收听中" : "尚未加入", Theme.Small, Theme.Accent, x + 16, 178, width - 32);
        Card(g, _layout.Bindings, "自动接收的绑定广播");
        TextAt(g, _bindings.Count == 0 ? "当前没有绑定广播" : string.Join(" · ", _bindings.Select(b => b.Name)), Theme.Small, Theme.TextDim, x + 16, 276, width - 32);
        float membersHeight = Math.Max(132, h - 524);
        Card(g, _layout.Members, channel?.Kind == "broadcast" ? "在线广播成员 / 收听者" : "在线成员");
        var members = Members().Skip(_memberScroll).ToList();
        int limit = Math.Max(1, (int)((membersHeight - 80) / 34));
        for (int i = 0; i < Math.Min(limit, members.Count); i++)
        {
            var m = members[i]; var row = new RectangleF(x + 12, 390 + i * 34, width - 24, 30);
            Draw.Fill(g, row, Speaking(m) ? Theme.AccentBg : Theme.PanelAlt, 6);
            TextAt(g, m.Name, Theme.Body, Theme.TextDim, row.X + 12, row.Y, row.Width - 100, 30);
            TextAt(g, Speaking(m) ? "正在讲话" : "在线", Theme.Small, Speaking(m) ? Theme.Accent : Theme.TextMuted, row.Right - 80, row.Y, 72, 30);
            _chips.Add((row, m));
        }
        if (members.Count == 0) TextAt(g, "暂无在线成员", Theme.Small, Theme.TextMuted, x + 16, 392, width - 32);
        if (members.Count > limit) TextAt(g, $"另有 {members.Count - limit} 位成员 · 右键成员管理", Theme.Tiny, Theme.TextMuted, x + 16, 336 + membersHeight - 26, width - 32);
        if (_ctl.IsAdmin || channel?.CanManage == true) Button(g, "members", new(x + width - 136, 344, 124, 32), "管理在线成员");
        float y = h - 174;
        TextAt(g, channel == null ? "" : $"收听：{(channel.CanListen ? "允许" : "禁止")}    发射：{(channel.CanTransmit ? "允许" : "禁止")}    {(channel.Access == "restricted" ? "受限频道" : "公共频道")}", Theme.Small, Theme.TextMuted, x + 8, y, width - 16);
        float bw = (width - 12) / 2;
        Button(g, "join", _layout.Join, "加入收听", true);
        Button(g, "leave", _layout.Leave, "退出收听");
        Button(g, "select", _layout.Select, "设为当前发射频道", true);
    }
    private void VrWorkspace(Graphics g, float x, float width, float h)
    {
        Card(g, new(x, 80, width, 160), "当前发射频道");
        Button(g, "direct", new(x + 16, 138, width - 32, 58), TxName + "  ▾", true);
        TextAt(g, "监听：" + string.Join("、", DisplayChannels().Where(c => _joined.Contains(c.Id)).Select(c => c.Name)), Theme.Small, Theme.TextDim, x + 20, 206, width - 40);
        Card(g, new(x, 252, width, 140), "切换当前发射频道");
        float bw = (width - 44) / 2;
        Button(g, "previous", new(x + 16, 318, bw, 54), "◀ 上一频道");
        Button(g, "next", new(x + bw + 28, 318, bw, 54), "下一频道 ▶", true);
        Card(g, new(x, 404, width, h - 424), "PTT 通话控制");
        Button(g, "ptt", _layout.Ptt, _ptt.IsOn ? "正在发射 · 松开结束" : "手动 PTT · 按住讲话", true);
        Button(g, "emergency", _layout.Emergency, _emergency ? "已紧急静音 · 点击恢复" : "紧急静音");
        TextAt(g, _emergency ? "所有发射输入已禁用" : _switching ? "正在切换 · 已停止发射" : _ptt.Reason, Theme.Small, _emergency ? Theme.Bad : Theme.TextMuted, x + 16, h - 60, width - 32);
    }
    private void DeviceCards(Graphics g, float x, float width, float h)
    {
        Card(g, new(x, 80, width, 144), "系统与无线电状态");
        TextAt(g, _vr.IsInitialized ? "SteamVR · 已连接" : "SteamVR · 未连接", Theme.BodyBold, _vr.IsInitialized ? Theme.Accent : Theme.Warn, x + 14, 140, width - 28);
        TextAt(g, $"{(_demo ? 4 : _voice.ConnectedNames.Count)} 个语音连接", Theme.Small, Theme.TextMuted, x + 14, 174, width - 28);
        Card(g, new(x, 236, width, 136), "音频设备");
        TextAt(g, _cfg.Input < 0 ? "麦克风 · 系统默认" : "麦克风 · 设备 " + _cfg.Input, Theme.Small, Theme.TextDim, x + 14, 294, width - 28);
        Draw.Bar(g, new(x + 14, 330, width - 28, 6), Math.Clamp(_micLevel * 6, 0, 1), Theme.Accent, Theme.Stroke);
        TextAt(g, _cfg.Output < 0 ? "输出 · 系统默认" : "输出 · 设备 " + _cfg.Output, Theme.Small, Theme.TextMuted, x + 14, 344, width - 28);
        Card(g, new(x, 384, width, 132), "VR 手柄 / 激活范围");
        string Distance(float d) => float.IsFinite(d) ? $"{d * 100:0} cm" : "未追踪";
        // A schematic communicates tracking validity; distances remain the actual OpenVR values.
        float cx = x + width / 2;
        Draw.Fill(g, new(cx - 24, 438, 48, 22), _snapshot.HmdValid ? Theme.AccentBg : Theme.PanelAlt, 7);
        TextAt(g, "HMD", Theme.Tiny, _snapshot.HmdValid ? Theme.Accent : Theme.TextMuted, cx - 18, 437, 38);
        using (var pen = new Pen(Theme.Stroke)) { g.DrawLine(pen, cx - 24, 450, x + 28, 480); g.DrawLine(pen, cx + 24, 450, x + width - 28, 480); }
        Draw.Circle(g, x + 26, 480, 5, _snapshot.LeftDist <= _ptt.OnThresholdM ? Theme.Accent : Theme.TextMuted);
        Draw.Circle(g, x + width - 26, 480, 5, _snapshot.RightDist <= _ptt.OnThresholdM ? Theme.Accent : Theme.TextMuted);
        TextAt(g, $"左 {Distance(_snapshot.LeftDist)}", Theme.Tiny, Theme.TextDim, x + 14, 488, width / 2 - 14);
        TextAt(g, $"右 {Distance(_snapshot.RightDist)}", Theme.Tiny, Theme.TextDim, cx + 8, 488, width / 2 - 14);
        Button(g, "input", new(x, 528, width, 40), "VR 输入配置");
        Button(g, "settings", new(x, 578, width, 36), "麦克风 / 输出设置");
        Button(g, "bgm", new(x, 624, width, 36), "广播与 BGM 控制台");
        if (_ctl.IsAdmin || DisplayChannels().Any(c => c.CanManage)) Button(g, "admin", new(x, 668, width, 28), "频道与成员管理");
    }
}
