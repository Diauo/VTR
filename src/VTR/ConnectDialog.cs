using VTR.Config;
using VTR.Services;
using VTR.UI;

namespace VTR;

public sealed class ConnectDialog : SurfaceForm
{
    private readonly TextField _server = new(), _callsign = new(), _token = new() { Password = true },
        _user = new(), _password = new() { Password = true };
    private readonly FlatButton[] _modes = { new("匿名"), new("令牌"), new("账号") };
    private readonly FlatButton _connect = new("连接") { Primary = true }, _cancel = new("取消");
    private readonly Func<ConnectDialog, Task>? _join;
    private bool _busy;
    private readonly CheckBox _remember = new() { Text = "记住登录（Windows 加密）", ForeColor = Theme.TextDim, BackColor = Theme.Side };
    public bool RememberLogin => _remember.Checked;
    private readonly CheckBox _auto = new() { Text = "自动登录", ForeColor = Theme.TextDim, BackColor = Theme.Side };
    private readonly FlatButton _test = new("测试连接");
    public bool AutoLogin => _auto.Checked && _remember.Checked;
    public string Server => _server.Value.Trim().TrimEnd('/');
    public string Callsign => _callsign.Value.Trim();
    public int AuthMode { get; private set; }
    public string Secret => AuthMode == 2 ? User + ":" + Password : _token.Value.Trim();
    public string User => _user.Value.Trim();
    public string Password => _password.Value;
    public ConnectDialog(AppConfig cfg, Func<ConnectDialog, Task>? join = null) : base("连接服务器", 520, 560)
    {
        _join = join; _auto.Checked = cfg.AutoLogin; _remember.Checked = cfg.RememberLogin; _server.Value = cfg.ServerApi; _callsign.Value = cfg.Callsign;
        _callsign.Placeholder = "你的呼号 · 支持中文";
        _token.Value = cfg.AuthMode == 1 ? cfg.AuthSecret : "";
        if (cfg.AuthMode == 2)
        {
            var parts = cfg.AuthSecret.Split(':', 2); _user.Value = parts[0];
            if (parts.Length == 2) _password.Value = parts[1];
        }
        Controls.AddRange(new Control[] { _server, _callsign, _token, _user, _password, _connect, _cancel, _test, _auto, _remember });
        _test.Click += async (_, _) => await RunAsync(async () =>
        {
            await LoadServerInfoAsync();
        });
        for (int i = 0; i < _modes.Length; i++)
        {
            int index = i; Controls.Add(_modes[i]);
            _modes[i].Click += (_, _) => SelectMode(index);
        }
        _connect.Click += async (_, _) => await AcceptAsync();
        _cancel.Click += (_, _) => { if (!_busy) { DialogResult = DialogResult.Cancel; Close(); } };
        Shown += async (_, _) => await RunAsync(LoadServerInfoAsync);
        _server.Leave += async (_, _) => await RunAsync(LoadServerInfoAsync);
        SelectMode(Math.Clamp(cfg.AuthMode, 0, 2)); LayoutSurface();
    }
    private bool[] _allowed = { true, true, true };
    private async Task LoadServerInfoAsync()
    {
        using var ctl = new ControlClient { BaseUrl = Server };
        var info = await ctl.ServerInfoAsync();
        _allowed = new[] { info.AuthModes.Anon, info.AuthModes.Token, info.AuthModes.Account };
        for (int i = 0; i < 3; i++) _modes[i].Enabled = _allowed[i];
        if (!_allowed[AuthMode] && Array.FindIndex(_allowed, x => x) is var first && first >= 0) SelectMode(first);
        StatusText = info.Name; Invalidate();
    }
    private void SelectMode(int mode)
    {
        AuthMode = mode;
        for (int i = 0; i < 3; i++) _modes[i].Primary = i == mode;
        _token.Visible = mode == 1; _user.Visible = _password.Visible = mode == 2;
        Invalidate(true);
    }
    protected override void LayoutSurface()
    {
        Place(_server, 24, 104, 472, 44); Place(_callsign, 24, 184, 472, 44);
        for (int i = 0; i < 3; i++) Place(_modes[i], 24 + i * 160, 268, 152, 40);
        Place(_token, 24, 352, 472, 44); Place(_user, 24, 352, 224, 44); Place(_password, 264, 352, 232, 44);
        Place(_test, 24, 492, 140, 40); Place(_remember, 24, 446, 310, 32); Place(_auto, 348, 446, 148, 32);
        Place(_cancel, 272, 492, 104, 40); Place(_connect, 388, 492, 108, 40);
    }
    private async Task AcceptAsync()
    {
        if (_busy) return;
        try { await LoadServerInfoAsync(); } catch (Exception ex) { StatusText = ex.Message; Invalidate(); return; }
        StatusText = "";
        if (!_allowed[AuthMode]) StatusText = "服务器未开放该登录方式";
        else if (!Uri.TryCreate(Server, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) StatusText = "请输入有效的 HTTP / HTTPS 服务端地址";
        else if (Callsign.Length == 0) StatusText = "请输入呼号";
        else if (AuthMode == 1 && Secret.Length == 0) StatusText = "请输入令牌";
        else if (AuthMode == 2 && (User.Length == 0 || Password.Length == 0)) StatusText = "请输入账号和密码";
        if (StatusText.Length > 0) { Invalidate(); return; }
        _busy = true; foreach (Control c in Controls) c.Enabled = false;
        _connect.Text = "连接中…";
        try { if (_join != null) await _join(this); DialogResult = DialogResult.OK; Close(); }
        catch (Exception ex) { StatusText = "连接失败：" + ex.Message; }
        finally
        {
            _busy = false;
            if (!IsDisposed) { foreach (Control c in Controls) c.Enabled = true; _connect.Text = "连接"; for (int i = 0; i < 3; i++) _modes[i].Enabled = _allowed[i]; Invalidate(true); }
        }
    }
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (_busy && keyData == Keys.Escape) return true;
        if (keyData == Keys.Enter) { _ = AcceptAsync(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e); var g = e.Graphics;
        Label(g, "服务器地址", 24, 80); Label(g, "呼号", 24, 160); Label(g, "认证方式", 24, 244);
        Label(g, AuthMode switch { 1 => "令牌", 2 => "账号                         密码", _ => "匿名连接无需凭据" }, 24, 328);
        Draw.Text(g, StatusText, Theme.Small, Theme.Bad, Theme.Fx(24), Theme.Fx(424), width: Theme.Fx(472));
    }
}
