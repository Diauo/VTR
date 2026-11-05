using System.Drawing.Drawing2D;

namespace VTR.UI;

// All interactive surfaces share capture, keyboard activation and focus rendering.
internal abstract class VtrControl : Control
{
    protected bool Hovered, Pressed;
    protected VtrControl()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.AllPaintingInWmPaint | ControlStyles.Selectable, true);
        BackColor = Theme.Side;
        TabStop = true;
    }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); Hovered = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); Hovered = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        Focus(); Pressed = true; Capture = true; Invalidate();
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        bool activate = Pressed && e.Button == MouseButtons.Left && ClientRectangle.Contains(e.Location);
        Pressed = false; Capture = false; Invalidate();
        // Control generates Click itself; StandardClick is disabled to keep exactly one activation.
        base.OnMouseUp(e);
        if (activate) OnClick(EventArgs.Empty);
    }
    protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); Pressed = false; Invalidate(); }
    protected override bool ProcessDialogKey(Keys keyData)
    {
        if (keyData is Keys.Space or Keys.Enter) { OnClick(EventArgs.Empty); return true; }
        return base.ProcessDialogKey(keyData);
    }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override void OnPaint(PaintEventArgs e)
    {
        Theme.Init(DeviceDpi);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        PaintSurface(e.Graphics, new RectangleF(Theme.Fx(1), Theme.Fx(1), Width - Theme.Fx(2), Height - Theme.Fx(2)));
        if (Focused) Draw.Stroke(e.Graphics, new RectangleF(Theme.Fx(3), Theme.Fx(3), Width - Theme.Fx(6), Height - Theme.Fx(6)), Theme.TextMuted, Theme.Fx(8));
    }
    protected abstract void PaintSurface(Graphics g, RectangleF bounds);
    protected void DisableStandardClick() => SetStyle(ControlStyles.StandardClick | ControlStyles.StandardDoubleClick, false);
}

internal sealed class TextField : VtrControl
{
    private readonly TextBox _input = new() { BorderStyle = BorderStyle.None, AutoSize = false };
    public string Value { get => _input.Text; set => _input.Text = value; }
    public bool Password { get => _input.UseSystemPasswordChar; set => _input.UseSystemPasswordChar = value; }
    public string Placeholder { get => _input.PlaceholderText; set => _input.PlaceholderText = value; }
    public TextField()
    {
        TabStop = false;
        _input.BackColor = Theme.Panel;
        _input.ForeColor = Theme.Text;
        _input.GotFocus += (_, _) => Invalidate();
        _input.LostFocus += (_, _) => Invalidate();
        Controls.Add(_input);
    }
    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        _input.Font = Theme.Body;
        int h = Math.Max(Theme.Px(22), _input.PreferredHeight);
        _input.SetBounds(Theme.Px(12), (Height - h) / 2, Math.Max(1, Width - Theme.Px(24)), h);
    }
    protected override void PaintSurface(Graphics g, RectangleF r)
    {
        Draw.Fill(g, r, Theme.Panel, Theme.Fx(8));
        Draw.Stroke(g, r, _input.Focused ? Theme.TextMuted : Theme.Stroke, Theme.Fx(8));
    }
}

internal sealed class FlatButton : VtrControl
{
    public bool Primary { get; set; }
    public FlatButton(string text)
    {
        Text = text; Cursor = Cursors.Hand; DisableStandardClick();
        AccessibleName = text; AccessibleRole = AccessibleRole.PushButton;
    }
    protected override void PaintSurface(Graphics g, RectangleF r)
    {
        Draw.Fill(g, r, Primary ? (Pressed ? Theme.TextDim : Theme.Text) : (Hovered ? Theme.PanelAlt : Theme.Panel), Theme.Fx(8));
        Draw.Stroke(g, r, Theme.Stroke, Theme.Fx(8));
        Draw.TextMid(g, Text, Theme.BodyBold, !Enabled ? Theme.TextFaint : Primary ? Theme.Bg : Theme.TextDim, r, StringAlignment.Center);
    }
}

internal sealed class OptionRow : VtrControl
{
    public string Label { get; set; } = "";
    public string Value { get; set; } = "";
    public event Action? Clicked;
    public OptionRow()
    {
        Height = Theme.Px(48); Cursor = Cursors.Hand; DisableStandardClick();
        Click += (_, _) => Clicked?.Invoke();
    }
    protected override void PaintSurface(Graphics g, RectangleF r)
    {
        if (Hovered) Draw.Fill(g, r, Theme.Panel, Theme.Fx(8));
        float split = r.Width * .36f;
        Draw.TextMid(g, Label, Theme.Body, Theme.TextDim, new RectangleF(r.X + Theme.Fx(12), r.Y, split - Theme.Fx(16), r.Height));
        Draw.TextMid(g, Value + "  ›", Theme.Small, Theme.TextMuted, new RectangleF(r.X + split, r.Y, r.Width - split - Theme.Fx(12), r.Height), StringAlignment.Far);
    }
}
