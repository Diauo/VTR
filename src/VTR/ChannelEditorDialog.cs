using System.Text.Json;
using VTR.Services;
using VTR.UI;

namespace VTR;

// Uses the server's separate administrator session, never substitutes local channel permissions.
public sealed class ChannelEditorDialog : SurfaceForm
{
    private readonly ControlClient _ctl;
    private readonly TextField _password = new() { Password = true }, _name = new(), _description = new(), _tags = new(), _short = new();
    private readonly ComboBox _channels = new() { DropDownStyle = ComboBoxStyle.DropDownList }, _kind = new() { DropDownStyle = ComboBoxStyle.DropDownList }, _access = new() { DropDownStyle = ComboBoxStyle.DropDownList }, _users = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly CheckedListBox _bindings = new() { CheckOnClick = true, BorderStyle = BorderStyle.FixedSingle };
    private readonly CheckBox _listen = new() { Text = "收听" }, _transmit = new() { Text = "发射" }, _manage = new() { Text = "管理" };
    private readonly FlatButton _login = new("管理员登录"), _save = new("保存更改") { Primary = true }, _copy = new("另存为新频道"), _delete = new("删除频道"), _grant = new("应用成员授权"), _close = new("关闭");
    private readonly Config.AppConfig _cfg = Config.AppConfig.Load();
    private List<JsonElement> _data = new(), _userData = new(), _broadcasts = new();
    private bool _busy;
    public ChannelEditorDialog(ControlClient ctl) : base("频道创建与管理", 820, 660)
    {
        _ctl = ctl; _password.Placeholder = "服务器管理员口令";
        _kind.Items.AddRange(new object[] { "战术频道", "广播频道" }); _kind.SelectedIndex = 0;
        _access.Items.AddRange(new object[] { "公共", "受限" }); _access.SelectedIndex = 0;
        Controls.AddRange(new Control[] { _password, _name, _description, _tags, _short, _channels, _kind, _access, _users, _bindings, _listen, _transmit, _manage, _login, _save, _copy, _delete, _grant, _close });
        foreach (Control c in new Control[] { _channels, _kind, _access, _users, _bindings, _listen, _transmit, _manage }) { c.BackColor = Theme.PanelAlt; c.ForeColor = Theme.Text; c.Font = Theme.Body; }
        _channels.SelectedIndexChanged += (_, _) => SelectChannel();
        _kind.SelectedIndexChanged += (_, _) => _bindings.Enabled = _kind.SelectedIndex == 0 && ctl.IsAdmin;
        _login.Click += async (_, _) => await ExecuteAsync(async () => { await ctl.AdminLoginAsync(_password.Value); _password.Value = ""; await LoadStateAsync(); });
        _save.Click += async (_, _) => await SaveAsync(false); _copy.Click += async (_, _) => await SaveAsync(true);
        _delete.Click += async (_, _) => await ExecuteAsync(async () =>
        {
            if (_channels.SelectedIndex <= 0) return;
            if (MessageBox.Show(this, "删除频道会移除其绑定与成员授权，确认删除？", "删除频道", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
            await ctl.DeleteChannelAsync(Id()); await LoadStateAsync();
        });
        _grant.Click += async (_, _) => await ExecuteAsync(async () =>
        {
            if (_channels.SelectedIndex <= 0 || _users.SelectedIndex < 0) throw new InvalidOperationException("先选择已有频道与成员");
            await ctl.GrantAsync(Id(), _userData[_users.SelectedIndex].GetProperty("id").GetString()!, _listen.Checked, _transmit.Checked, _manage.Checked);
            StatusText = "成员授权已保存（以勾选值覆盖原授权）";
        });
        _close.Click += (_, _) => Close(); Shown += async (_, _) => { if (ctl.IsAdmin) await ExecuteAsync(LoadStateAsync); };
        EnableEditor(); LayoutSurface();
    }
    private string Id() => _data[_channels.SelectedIndex - 1].GetProperty("id").GetString()!;
    private void EnableEditor()
    {
        foreach (var c in new Control[] { _channels, _name, _description, _tags, _short, _kind, _access, _bindings, _users, _listen, _transmit, _manage, _save, _copy, _delete, _grant }) c.Enabled = _ctl.IsAdmin && !_busy;
        _kind.Enabled = _ctl.IsAdmin && !_busy && _channels.SelectedIndex <= 0;
        _bindings.Enabled = _ctl.IsAdmin && !_busy && _kind.SelectedIndex == 0;
    }
    private async Task ExecuteAsync(Func<Task> action)
    {
        if (_busy) return; _busy = true; EnableEditor(); _login.Enabled = false;
        try { await action(); } catch (Exception ex) { StatusText = ex.Message; }
        finally { _busy = false; EnableEditor(); _login.Enabled = true; Invalidate(); }
    }
    private async Task LoadStateAsync()
    {
        var state = await _ctl.AdminStateAsync();
        _data = state.GetProperty("channels").EnumerateArray().Select(x => x.Clone()).ToList();
        _userData = state.GetProperty("users").EnumerateArray().Select(x => x.Clone()).ToList();
        _broadcasts = _data.Where(x => x.GetProperty("kind").GetString() == "broadcast").ToList();
        _channels.Items.Clear(); _channels.Items.Add("＋ 创建新频道"); foreach (var c in _data) _channels.Items.Add(c.GetProperty("name").GetString()!);
        _users.Items.Clear(); foreach (var u in _userData) _users.Items.Add(u.GetProperty("name").GetString()!);
        _bindings.Items.Clear(); foreach (var b in _broadcasts) _bindings.Items.Add(b.GetProperty("name").GetString()!);
        _channels.SelectedIndex = 0; StatusText = "管理员已登录 · 频道与成员授权由服务器校验";
    }
    private void SelectChannel()
    {
        for (int i = 0; i < _bindings.Items.Count; i++) _bindings.SetItemChecked(i, false);
        if (_channels.SelectedIndex <= 0) { _name.Value = _description.Value = _tags.Value = _short.Value = ""; _kind.Enabled = true; return; }
        var c = _data[_channels.SelectedIndex - 1];
        _name.Value = c.GetProperty("name").GetString() ?? ""; _description.Value = c.GetProperty("description").GetString() ?? "";
        _tags.Value = string.Join(", ", JsonSerializer.Deserialize<string[]>(c.GetProperty("tags").GetString() ?? "[]") ?? Array.Empty<string>());
        _kind.SelectedIndex = c.GetProperty("kind").GetString() == "broadcast" ? 1 : 0;
        _kind.Enabled = false; _access.SelectedIndex = c.GetProperty("access").GetString() == "restricted" ? 1 : 0;
        _short.Value = _cfg.ShortNames.GetValueOrDefault(Id(), _name.Value);
        var bound = JsonSerializer.Deserialize<string[]>(c.GetProperty("bindings").GetString() ?? "[]") ?? Array.Empty<string>();
        for (int i = 0; i < _broadcasts.Count; i++) _bindings.SetItemChecked(i, bound.Contains(_broadcasts[i].GetProperty("id").GetString()));
    }
    private Task SaveAsync(bool copy) => ExecuteAsync(async () =>
    {
        if (string.IsNullOrWhiteSpace(_name.Value)) throw new InvalidOperationException("请输入频道名称");
        var body = new Dictionary<string, object> { ["name"] = _name.Value.Trim(), ["description"] = _description.Value, ["tags"] = _tags.Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), ["access"] = _access.SelectedIndex == 0 ? "public" : "restricted" };
        bool create = copy || _channels.SelectedIndex <= 0;
        if (create) body["kind"] = _kind.SelectedIndex == 0 ? "voice" : "broadcast";
        if (_kind.SelectedIndex == 0) body["bindings"] = _bindings.CheckedIndices.Cast<int>().Select(i => _broadcasts[i].GetProperty("id").GetString()).ToArray();
        if (!create) { _cfg.ShortNames[Id()] = _short.Value.Trim().Length > 0 ? _short.Value.Trim() : _name.Value; _cfg.Save(); }
        await _ctl.SaveChannelAsync(create ? null : Id(), body); await LoadStateAsync(); StatusText = "频道已保存";
    });
    protected override void LayoutSurface()
    {
        Place(_password, 24, 76, 550, 38); Place(_login, 590, 76, 206, 38);
        Place(_channels, 24, 134, 772, 36);
        Place(_name, 140, 192, 320, 36); Place(_kind, 580, 192, 216, 36);
        Place(_tags, 140, 244, 320, 36); Place(_access, 580, 244, 216, 36);
        Place(_description, 140, 296, 656, 36); Place(_short, 140, 348, 320, 36);
        Place(_bindings, 24, 424, 390, 122); Place(_users, 440, 424, 356, 34);
        Place(_listen, 440, 466, 94, 30); Place(_transmit, 550, 466, 94, 30); Place(_manage, 660, 466, 94, 30); Place(_grant, 440, 508, 356, 38);
        Place(_save, 24, 600, 174, 40); Place(_copy, 210, 600, 190, 40); Place(_delete, 412, 600, 174, 40); Place(_close, 622, 600, 174, 40);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e); var g = e.Graphics;
        Label(g, "频道名称", 24, 200); Label(g, "频道类型", 480, 200); Label(g, "标签（逗号分隔）", 24, 252, 112); Label(g, "访问类型", 480, 252);
        Label(g, "描述", 24, 304); Label(g, "本地播报简称", 24, 356); Label(g, "绑定广播源（战术频道自动收听）", 24, 396); Label(g, "频道成员授权（覆盖选定成员权限）", 440, 396);
        Label(g, StatusText, 24, 564, 772);
    }
}
