using VTR.Services;
using VTR.UI;

namespace VTR;

public sealed class MembersDialog : SurfaceForm
{
    private readonly ControlClient _ctl;
    private readonly ListBox _members = new() { SelectionMode = SelectionMode.MultiExtended, BackColor = Theme.Panel, ForeColor = Theme.Text, BorderStyle = BorderStyle.None };
    private readonly FlatButton _mute = new("禁言频道"), _unmute = new("解除禁言"), _remove = new("移出服务器"), _ban = new("封禁 24 小时"), _refresh = new("刷新在线成员"), _records = new("查看封禁记录"), _close = new("关闭");
    private List<ControlClient.Member> _data = new();
    private bool _busy;
    public MembersDialog(ControlClient ctl) : base("频道成员与现场处置 · 支持多选", 820, 650)
    {
        _ctl = ctl; _members.Font = Theme.Body;
        Controls.AddRange(new Control[] { _members, _mute, _unmute, _remove, _ban, _refresh, _records, _close });
        _refresh.Click += async (_, _) => await RunAsync(RefreshAsync);
        _mute.Click += async (_, _) => await ApplyAsync("禁言当前频道", m => ctl.MuteAsync(m.Identity, m.ChannelId, true));
        _unmute.Click += async (_, _) => await ApplyAsync("解除当前频道禁言", m => ctl.MuteAsync(m.Identity, m.ChannelId, false));
        _remove.Click += async (_, _) => await ApplyAsync("从服务器所有频道移出（不封禁）", m => ctl.KickAsync(m.Identity, 0, "现场移出"));
        _ban.Click += async (_, _) => await ApplyAsync("封禁服务器 24 小时，并移出所有频道", m => ctl.KickAsync(m.Identity, 24, "现场封禁"));
        foreach (var c in new Control[] { _mute, _unmute, _remove, _ban, _records }) c.Visible = ctl.IsAdmin;
        _records.Enabled = ctl.IsAdmin;
        _records.Click += async (_, _) => await RunAsync(async () =>
        {
            var state = await ctl.AdminStateAsync();
            var records = state.GetProperty("bans").EnumerateArray().Select(b => $"{b.GetProperty("subject").GetString()} · {b.GetProperty("reason").GetString()} · 截止 {DateTimeOffset.FromUnixTimeSeconds((long)b.GetProperty("until").GetDouble()).LocalDateTime:g}");
            MessageBox.Show(this, string.Join(Environment.NewLine, records.DefaultIfEmpty("暂无封禁记录")), "服务器封禁记录");
        });
        _close.Click += (_, _) => Close(); Shown += async (_, _) => await RunAsync(RefreshAsync); LayoutSurface();
    }
    private async Task RefreshAsync()
    {
        _data = (await _ctl.MembersAsync()).Where(m => _ctl.IsAdmin).ToList();
        _members.Items.Clear(); foreach (var m in _data) _members.Items.Add($"{m.Name}     ·     {m.ChannelName}     ·     在线");
        StatusText = $"{_data.Count} 条在线频道关系 · Ctrl / Shift 多选 · 权限由服务端再次校验";
    }
    private async Task ApplyAsync(string label, Func<ControlClient.Member, Task> action)
    {
        if (_busy) return;
        var selected = _members.SelectedIndices.Cast<int>().Select(i => _data[i]).ToList();
        if (selected.Count == 0) { StatusText = "请先选择成员"; Invalidate(); return; }
        if (MessageBox.Show(this, $"{label}：\n{string.Join("、", selected.Select(m => m.Name).Distinct())}\n确认执行？", "操作确认", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
        _busy = true; foreach (Control c in Controls) c.Enabled = false;
        try
        {
            int succeeded = 0;
            foreach (var member in selected) { await action(member); succeeded++; }
            await RefreshAsync(); StatusText = $"{label} · 已完成 {succeeded} 项";
        }
        catch (Exception ex) { StatusText = "操作中断；已完成的操作保留。" + ex.Message; }
        finally { _busy = false; foreach (Control c in Controls) c.Enabled = true; _records.Enabled = _ctl.IsAdmin; Invalidate(); }
    }
    protected override void LayoutSurface()
    {
        Place(_refresh, 24, 76, 180, 40); Place(_records, 220, 76, 180, 40);
        Place(_members, 24, 138, 772, 350);
        Place(_mute, 24, 510, 180, 44); Place(_unmute, 220, 510, 180, 44); Place(_remove, 416, 510, 180, 44); Place(_ban, 612, 510, 184, 44);
        Place(_close, 652, 590, 144, 40);
    }
    protected override void OnPaint(PaintEventArgs e) { base.OnPaint(e); Label(e.Graphics, StatusText, 24, 568, 772); }
}
