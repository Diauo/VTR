using System.Drawing.Drawing2D;

namespace VTR.UI;

/// <summary>圆角输入框：自绘外壳 + 无边框 TextBox（保留 IME 输入中文）。</summary>
internal sealed class TextField : Control
{
    private readonly TextBox _tb = new();
    private bool _focus;

    public string Value { get => _tb.Text; set => _tb.Text = value; }
    public bool Password { get => _tb.UseSystemPasswordChar; set => _tb.UseSystemPasswordChar = value; }
    public string Placeholder { get; set; } = "";

    public TextField()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        BackColor = Theme.Side;
        _tb.BorderStyle = BorderStyle.None;
        _tb.BackColor = Theme.PanelAlt;
        _tb.ForeColor = Theme.Text;
        _tb.Font = Theme.Body;
        _tb.AutoSize = false;
        _tb.GotFocus += (_, _) => { _focus = true; Invalidate(); };
        _tb.LostFocus += (_, _) => { _focus = false; Invalidate(); };
        _tb.TextChanged += (_, _) => { if (string.IsNullOrEmpty(_tb.Text)) Invalidate(); };
        Controls.Add(_tb);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        int h = Theme.Px(20);
        _tb.SetBounds(Theme.Px(14), (Height - h) / 2, Math.Max(Theme.Px(20), Width - Theme.Px(28)), h);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
        Draw.Fill(g, r, Theme.PanelAlt, Theme.Fx(8));
        Draw.Stroke(g, r, _focus ? Theme.AccentDim : Theme.Stroke, Theme.Fx(8));
        if (_tb.TextLength == 0 && !string.IsNullOrEmpty(Placeholder))
            Draw.TextMid(g, Placeholder, Theme.Body, Theme.TextFaint, new RectangleF(Theme.Fx(14), 0, Width - Theme.Fx(28), Height));
    }
}

/// <summary>自绘按钮：主按钮（亮底）与次按钮（描边）两种。</summary>
internal sealed class FlatButton : Control
{
    private bool _hover, _down;
    public bool Primary { get; set; }
    public Color? Accent { get; set; }

    public FlatButton(string text)
    {
        Text = text;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        BackColor = Theme.Side;
        ForeColor = Theme.Text;
        Font = Theme.BodyBold;
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); OnClick(EventArgs.Empty); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
        var accent = Accent ?? Theme.Accent;

        if (Primary)
        {
            var fill = _down ? Theme.Alpha(accent, 200) : _hover ? accent : Theme.Alpha(accent, 235);
            Draw.Fill(g, r, fill, Theme.Fx(10));
            Draw.TextMid(g, Text, Font, Theme.Bg, r, StringAlignment.Center);
        }
        else
        {
            Draw.Fill(g, r, _down ? Theme.PanelAlt : _hover ? Theme.Panel : Color.Transparent, Theme.Fx(10));
            Draw.Stroke(g, r, _hover ? Theme.Alpha(Theme.Text, 60) : Theme.Stroke, Theme.Fx(10));
            Draw.TextMid(g, Text, Font, _hover ? Theme.Text : Theme.TextDim, r, StringAlignment.Center);
        }
    }
}

/// <summary>可点击的设置行：左边标题，右边当前值 + 循环切换。</summary>
internal sealed class OptionRow : Control
{
    private bool _hover;
    public string Label { get; set; } = "";
    public string Value { get; set; } = "";
    public event Action? Clicked;

    public OptionRow()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        BackColor = Theme.Side;
        Height = Theme.Px(46);
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { Clicked?.Invoke(); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (_hover) Draw.Fill(g, new RectangleF(0, 0, Width, Height), Theme.PanelAlt, Theme.Fx(8));
        Draw.TextMid(g, Label, Theme.Body, Theme.TextDim, new RectangleF(Theme.Fx(10), 0, Width * 0.5f, Height));
        Draw.TextMid(g, Value, Theme.Small, _hover ? Theme.Text : Theme.TextMuted,
            new RectangleF(0, 0, Width - Theme.Fx(12), Height), StringAlignment.Far);
    }
}
