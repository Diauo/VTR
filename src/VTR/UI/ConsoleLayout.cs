using System.Drawing;

namespace VTR.UI;

// The painter and platform independent checks share these workspace bounds.
internal sealed class ConsoleLayout(float width, float height)
{
    public RectangleF Sidebar => new(0, 0, 220, height);
    public RectangleF Content => new(236, 80, width - 500, height - 100);
    public RectangleF Devices => new(width - 248, 80, 232, height - 80);
    public RectangleF Details => new(Content.X, 80, Content.Width, 128);
    public RectangleF Bindings => new(Content.X, 220, Content.Width, 104);
    public RectangleF Members => new(Content.X, 336, Content.Width, Math.Max(132, height - 524));
    public RectangleF Join => new(Content.X, height - 138, (Content.Width - 12) / 2, 40);
    public RectangleF Leave => new(Join.Right + 12, Join.Y, Join.Width, 40);
    public RectangleF Select => new(Content.X, height - 86, Content.Width, 50);
    public RectangleF Ptt => new(Content.X + 16, 470, Content.Width - 32, 74);
    public RectangleF Emergency => new(Content.X + 16, 558, Content.Width - 32, 52);
    public static float Scale(float width, float height, float dpiScale) => Math.Min(dpiScale, Math.Min(width / 960, height / 700));
}
