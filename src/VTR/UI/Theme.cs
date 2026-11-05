using System.Drawing;
using System.Drawing.Drawing2D;

namespace VTR.UI;

/// <summary>深色主题：颜色、字体、圆角与文字绘制的小工具集。</summary>
internal static class Theme
{
    public static readonly Color Bg = Color.FromArgb(18, 20, 24);
    public static readonly Color Panel = Color.FromArgb(26, 29, 35);
    public static readonly Color PanelAlt = Color.FromArgb(33, 37, 44);
    public static readonly Color Line = Color.FromArgb(48, 53, 62);
    public static readonly Color Text = Color.FromArgb(232, 236, 242);
    public static readonly Color TextDim = Color.FromArgb(150, 158, 170);
    public static readonly Color Accent = Color.FromArgb(0, 176, 255);
    public static readonly Color Ok = Color.FromArgb(64, 210, 132);
    public static readonly Color Warn = Color.FromArgb(255, 176, 32);
    public static readonly Color Bad = Color.FromArgb(255, 82, 82);
    public static readonly Color PttOn = Color.FromArgb(64, 210, 132);

    public static readonly Font Title = new("Segoe UI", 15f, FontStyle.Bold, GraphicsUnit.Point);
    public static readonly Font Body = new("Segoe UI", 9.5f, GraphicsUnit.Point);
    public static readonly Font Mono = new("Consolas", 9.5f, GraphicsUnit.Point);
    public static readonly Font MonoSmall = new("Consolas", 8.5f, GraphicsUnit.Point);
    public static readonly Font Ptt = new("Segoe UI", 26f, FontStyle.Bold, GraphicsUnit.Point);

    public static GraphicsPath Round(Rectangle r, int radius)
    {
        var p = new GraphicsPath();
        int d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static void PaintPanel(Graphics g, Rectangle r, Color fill, Color border, int radius = 10)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Round(r, radius);
        using var b = new SolidBrush(fill);
        g.FillPath(b, path);
        using var pen = new Pen(border);
        g.DrawPath(pen, path);
    }

    /// <summary>把 WinForms 控件刷成深色底。</summary>
    public static void Darken(Control c)
    {
        c.BackColor = Panel;
        c.ForeColor = Text;
        switch (c)
        {
            case TextBox tb:
                tb.BorderStyle = BorderStyle.FixedSingle;
                tb.BackColor = PanelAlt;
                break;
            case ComboBox cb:
                cb.FlatStyle = FlatStyle.Flat;
                cb.BackColor = PanelAlt;
                break;
            case Button btn:
                btn.FlatStyle = FlatStyle.Flat;
                btn.FlatAppearance.BorderColor = Line;
                btn.FlatAppearance.MouseOverBackColor = PanelAlt;
                btn.BackColor = PanelAlt;
                break;
            case CheckBox chk:
                chk.FlatStyle = FlatStyle.Flat;
                break;
            case GroupBox gb:
                gb.ForeColor = TextDim;
                break;
        }
        foreach (Control child in c.Controls) Darken(child);
    }
}
