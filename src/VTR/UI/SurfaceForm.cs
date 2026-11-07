using System.Drawing.Drawing2D;

namespace VTR.UI;

// Dialogs use the same DPI, bounds, title drag and error boundary as the console.
public abstract class SurfaceForm : Form
{
    protected float LogicalWidth, LogicalHeight;
    protected string StatusText = "";
    protected SurfaceForm(string title, float width, float height)
    {
        Text = title; LogicalWidth = width; LogicalHeight = height;
        AutoScaleMode = AutoScaleMode.None; FormBorderStyle = FormBorderStyle.None;
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
        Theme.Init(DeviceDpi); BackColor = Theme.Side; StartPosition = FormStartPosition.CenterParent;
        KeyPreview = true; AutoScroll = true; AutoScrollMinSize = new Size(Theme.Px(width), Theme.Px(height));
        SizeSurface();
    }
    private void SizeSurface()
    {
        AutoScrollMinSize = new Size(Theme.Px(LogicalWidth), Theme.Px(LogicalHeight));
        var area = Screen.FromControl(this).WorkingArea;
        ClientSize = new Size(Math.Min(Theme.Px(LogicalWidth), area.Width), Math.Min(Theme.Px(LogicalHeight), area.Height));
    }
    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e); Theme.Init(e.DeviceDpiNew); SizeSurface(); LayoutSurface(); Invalidate(true);
    }
    protected override void OnShown(EventArgs e) { base.OnShown(e); Theme.Init(DeviceDpi); SizeSurface(); LayoutSurface(); }
    protected abstract void LayoutSurface();
    protected void Place(Control control, float x, float y, float width, float height)
        => control.Bounds = Theme.R(x, y, width, height);
    protected void Label(Graphics g, string text, float x, float y, float width = 0)
        => Draw.Text(g, text, Theme.Small, Theme.TextMuted, Theme.Fx(x), Theme.Fx(y), width: Theme.Fx(width));
    protected async Task RunAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) { StatusText = "操作失败：" + ex.Message; }
        if (!IsDisposed) Invalidate(true);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        Theme.Init(DeviceDpi);
        base.OnPaint(e); var g = e.Graphics; g.TranslateTransform(AutoScrollPosition.X, AutoScrollPosition.Y); g.SmoothingMode = SmoothingMode.AntiAlias;
        Draw.Stroke(g, new RectangleF(0, 0, Width - Theme.Fx(1), Height - Theme.Fx(1)), Theme.Stroke);
        Draw.Text(g, Text, Theme.H2, Theme.Text, Theme.Fx(24), Theme.Fx(24), width: Width - Theme.Fx(48));
    }
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }
    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg == 0x84 && m.Result == (IntPtr)1)
        {
            long packed = m.LParam.ToInt64();
            var p = PointToClient(new Point((short)packed, (short)(packed >> 16)));
            if (p.Y < Theme.Px(64)) m.Result = (IntPtr)2;
        }
    }
}
