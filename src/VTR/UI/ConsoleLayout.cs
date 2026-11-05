using System.Drawing;

namespace VTR.UI;

// Geometry has no WinForms or GDI dependency, so all supported canvases can be checked on any host.
internal sealed class ConsoleLayout
{
    public RectangleF Sidebar { get; }
    public RectangleF Dock { get; }
    public RectangleF Ptt { get; }
    public RectangleF Meter { get; }
    public RectangleF Bgm { get; }
    public RectangleF Members { get; }
    public float ContentWidth { get; }
    public ConsoleLayout(float width, float height)
    {
        Sidebar = new(0, 0, 252, height);
        ContentWidth = width - 316;
        Dock = new(252, height - 184, width - 252, 184);
        Ptt = new(284, Dock.Y + 24, 240, 84);
        Meter = new(Ptt.Right + 24, Dock.Y + 24, ContentWidth - 264, 84);
        Bgm = new(284, Dock.Y + 124, ContentWidth, 40);
        Members = new(284, 284, ContentWidth, Dock.Y - 284 - 16);
    }
    public (RectangleF[] Visible, RectangleF? Overflow) ArrangeMembers(IReadOnlyList<float> desiredWidths, int count)
    {
        float x = Members.X, y = Members.Y;
        var result = new List<RectangleF>();
        int visible = Math.Min(8, count);
        for (int i = 0; i < visible; i++)
        {
            float width = Math.Min((Members.Width - 16) / 3, Math.Max(80, desiredWidths[i]));
            if (x > Members.X && x + width > Members.Right + .01f) { x = Members.X; y += 48; }
            result.Add(new(x, y, width, 40)); x += width + 8;
        }
        RectangleF? overflow = null;
        if (count > visible)
        {
            if (x + 80 > Members.Right) { x = Members.X; y += 48; }
            overflow = new(x, y, 80, 40);
        }
        return (result.ToArray(), overflow);
    }
}
