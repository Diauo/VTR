using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using VTR.Config;
using VTR.UI;

namespace VTR;

/// <summary>连接对话框：自绘，深色，三段式认证。</summary>
public sealed class ConnectDialog : Form
{
    private readonly TextField _server = new();
    private readonly TextField _callsign = new();
    private readonly TextField _cred = new();
    private readonly FlatButton _ok = new("连接");
    private readonly FlatButton _cancel = new("取消");
    private string _hint = "";
    private Color _hintColor = Theme.TextMuted;
    private int _mode;
    private RectangleF[] _segs = Array.Empty<RectangleF>();
    private int _hoverSeg = -1;

    public string Server => _server.Value.Trim();
    public string Callsign => _callsign.Value.Trim();
    public int AuthMode => _mode;
    public string Secret => _cred.Value.Trim();
    public string User { get; private set; } = "";
    public string Password { get; private set; } = "";

    public ConnectDialog(AppConfig cfg)
    {
        AutoScaleMode = AutoScaleMode.None;
        Theme.Init(DeviceDpi);
        FormBorderStyle = FormBorderStyle.None;
        ClientSize = new Size(Theme.Px(520), Theme.Px(392));
        BackColor = Theme.Side;
        StartPosition = FormStartPosition.CenterParent;
        DoubleBuffered = true;

        _server.Value = cfg.ServerApi;
        _callsign.Value = string.IsNullOrWhiteSpace(cfg.Callsign) ? RandomCallsign() : cfg.Callsign;
        _mode = Math.Clamp(cfg.AuthMode, 0, 2);
        _cred.Value = cfg.AuthSecret;

        _cred.Password = false;

        _ok.Primary = true;
        _ok.SetBounds(Theme.Px(520 - 34 - 120), Theme.Px(330), Theme.Px(120), Theme.Px(40));
        _cancel.SetBounds(Theme.Px(520 - 34 - 120 - 12 - 96), Theme.Px(330), Theme.Px(96), Theme.Px(40));
        _ok.Click += (_, _) => Accept();
        _cancel.Click += (_, _) => DialogResult = DialogResult.Cancel;
        Controls.AddRange(new Control[] { _server, _callsign, _cred, _ok, _cancel });

        _server.SetBounds(Theme.Px(34), Theme.Px(112), Theme.Px(452), Theme.Px(40));
        _callsign.SetBounds(Theme.Px(34), Theme.Px(192), Theme.Px(452), Theme.Px(40));
        _cred.SetBounds(Theme.Px(34), Theme.Px(300), Theme.Px(452), Theme.Px(40));

        UpdateCredVisibility();
        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) Accept(); if (e.KeyCode == Keys.Escape) DialogResult = DialogResult.Cancel; };
    }

    private void Accept()
    {
        if (string.IsNullOrWhiteSpace(Server)) { Hint("请填服务器地址", Theme.Bad); return; }
        if (string.IsNullOrWhiteSpace(Callsign)) { Hint("请填呼号", Theme.Bad); return; }
        if (_mode == 1 && string.IsNullOrWhiteSpace(Secret)) { Hint("请填 Token", Theme.Bad); return; }
        if (_mode == 2)
        {
            var parts = Secret.Split(':', 2);
            if (parts.Length != 2) { Hint("账号密码写成 用户名:密码", Theme.Bad); return; }
            User = parts[0]; Password = parts[1];
        }
        DialogResult = DialogResult.OK;
    }

    private void Hint(string s, Color c) { _hint = s; _hintColor = c; Invalidate(); }

    private void UpdateCredVisibility()
    {
        bool show = _mode != 0;
        _cred.Visible = show;
        if (show) _cred.Placeholder = _mode == 1 ? "令牌（由管理员发放）" : "用户名:密码";
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Theme.Side);
        using (var p = new Pen(Theme.Stroke)) g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);

        Draw.Text(g, "连接服务器", Theme.H2, Theme.Text, Theme.Fx(34), Theme.Fx(26));
        Draw.Text(g, "呼号会显示给同频道的人，可使用中文与符号", Theme.Tiny, Theme.TextFaint, Theme.Fx(34), Theme.Fx(50));

        Draw.Text(g, "服务器地址", Theme.Tiny, Theme.TextMuted, Theme.Fx(34), Theme.Fx(88));
        Draw.Text(g, "呼号", Theme.Tiny, Theme.TextMuted, Theme.Fx(34), Theme.Fx(168));
        Draw.Text(g, "认证方式", Theme.Tiny, Theme.TextMuted, Theme.Fx(34), Theme.Fx(240));

        // 分段控件
        float x = Theme.Fx(34), y = Theme.Fx(258), w = Theme.Fx(452), h = Theme.Fx(32);
        Draw.Fill(g, new RectangleF(x, y, w, h), Theme.PanelAlt, Theme.Fx(8));
        string[] labels = { "匿名", "令牌", "账号" };
        _segs = new RectangleF[3];
        float sw = w / 3f;
        for (int i = 0; i < 3; i++)
        {
            var r = new RectangleF(x + i * sw + 2, y + 2, sw - 4, h - 4);
            _segs[i] = r;
            if (i == _mode) Draw.Fill(g, r, Theme.Panel, Theme.Fx(6));
            else if (i == _hoverSeg) Draw.Fill(g, r, Theme.Alpha(Theme.Panel, 120), Theme.Fx(6));
            Draw.TextMid(g, labels[i], Theme.Small, i == _mode ? Theme.Text : Theme.TextMuted, r, StringAlignment.Center);
        }

        if (_mode != 0)
            Draw.Text(g, _mode == 1 ? "令牌" : "账号", Theme.Tiny, Theme.TextMuted, Theme.Fx(34), Theme.Fx(292));

        if (_hint.Length > 0)
            Draw.Text(g, _hint, Theme.Tiny, _hintColor, Theme.Fx(34), Theme.Fx(366));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int seg = -1;
        for (int i = 0; i < _segs.Length; i++) if (_segs[i].Contains(e.Location)) seg = i;
        if (seg != _hoverSeg) { _hoverSeg = seg; Cursor = seg >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        for (int i = 0; i < _segs.Length; i++)
            if (_segs[i].Contains(e.Location))
            {
                _mode = i;
                UpdateCredVisibility();
                return;
            }
    }

    // 无边框窗口拖动
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    protected override void WndProc(ref Message m)
    {
        const int WM_NCHITTEST = 0x84, HTCLIENT = 1, HTCAPTION = 2;
        base.WndProc(ref m);
        if (m.Msg == WM_NCHITTEST && (int)m.Result == HTCLIENT)
        {
            var p = PointToClient(new Point(m.LParam.ToInt32() & 0xFFFF, (m.LParam.ToInt32() >> 16) & 0xFFFF));
            if (p.Y < Theme.Px(72)) m.Result = (IntPtr)HTCAPTION;
        }
    }

    private static string RandomCallsign()
    {
        const string abc = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        return new string(Enumerable.Range(0, 4).Select(_ => abc[Random.Shared.Next(abc.Length)]).ToArray());
    }
}
