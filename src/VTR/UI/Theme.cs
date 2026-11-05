using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace VTR.UI;

/// <summary>设计令牌：颜色、字体、间距、圆角。全部按 96 DPI 设计，S 为缩放系数。</summary>
internal static class Theme
{
    // ---- 颜色（见 docs/UI-DESIGN.md §三）----
    public static readonly Color Bg = FromHex("#0B0C0E");
    public static readonly Color Side = FromHex("#0E1013");
    public static readonly Color Panel = FromHex("#14171B");
    public static readonly Color PanelAlt = FromHex("#171A1E");
    public static readonly Color Line = FromHex("#1B1E23");
    public static readonly Color Stroke = FromHex("#23272C");

    public static readonly Color Text = FromHex("#F0F3F5");
    public static readonly Color TextDim = FromHex("#B9BEC4");
    public static readonly Color TextMuted = FromHex("#8A9098");
    public static readonly Color TextFaint = FromHex("#666C74");

    public static readonly Color Accent = FromHex("#5BE49B");
    public static readonly Color AccentDim = FromHex("#2F7C57");
    public static readonly Color AccentBg = FromHex("#123024");
    public static readonly Color Warn = FromHex("#E8B44A");
    public static readonly Color Bad = FromHex("#E8655A");
    public static readonly Color PttOn = FromHex("#5BE49B");

    // ---- 缩放与字体 ----
    public static float S { get; private set; } = 1f;
    public static Font Body { get; private set; } = null!;
    public static Font BodyBold { get; private set; } = null!;
    public static Font Small { get; private set; } = null!;
    public static Font Tiny { get; private set; } = null!;
    public static Font Num { get; private set; } = null!;
    public static Font NumSmall { get; private set; } = null!;
    public static Font H1 { get; private set; } = null!;
    public static Font H2 { get; private set; } = null!;
    public static Font Brand { get; private set; } = null!;
    public static Font Ptt { get; private set; } = null!;

    public const string UiFont = "Microsoft YaHei UI";
    public const string NumFont = "Cascadia Mono";

    private static bool _locked;
    private static readonly Dictionary<float, Font[]> Fonts = new();
    private static readonly Dictionary<(string, float, FontStyle), Font> LogicalFonts = new();
    public static Font LogicalFont(Font scaled)
    {
        var key = (scaled.FontFamily.Name, scaled.Size / S, scaled.Style);
        if (!LogicalFonts.TryGetValue(key, out var font))
            LogicalFonts[key] = font = new Font(key.Item1, key.Item2, key.Item3, GraphicsUnit.Pixel);
        return font;
    }

    public static void Init(float dpi)
    {
        if (_locked) return;          // 模拟渲染时锁定缩放，不被真实 DPI 覆盖
        Apply(dpi / 96f);
    }

    /// <summary>强制缩放（用于在任意 DPI 下模拟渲染，验证 125% / 150% 不错位）。</summary>
    public static void OverrideScale(float s)
    {
        _locked = true;
        Apply(s);
    }

    /// <summary>真正设置缩放并重建字体（不改变锁定状态）。</summary>
    private static void Apply(float s)
    {
        if (Body is not null && Math.Abs(S - s) < .001f) return;
        S = Math.Clamp(s, .5f, 4f);
        if (Fonts.TryGetValue(S, out var cached))
        {
            Body = cached[0]; BodyBold = cached[1]; Small = cached[2]; Tiny = cached[3];
            Num = cached[4]; NumSmall = cached[5]; H1 = cached[6]; H2 = cached[7]; Brand = cached[8]; Ptt = cached[9];
            return;
        }
        Body = F(12.5f);
        BodyBold = F(12.5f, FontStyle.Bold);
        Small = F(11f);
        Tiny = F(10f);
        Num = new Font(NumFont, 12f * S, FontStyle.Regular, GraphicsUnit.Pixel);
        NumSmall = new Font(NumFont, 10f * S, FontStyle.Regular, GraphicsUnit.Pixel);
        H1 = F(30f, FontStyle.Bold);
        H2 = F(15f, FontStyle.Bold);
        Brand = F(15f);
        Ptt = F(16.5f, FontStyle.Bold);
        Fonts[S] = new[] { Body, BodyBold, Small, Tiny, Num, NumSmall, H1, H2, Brand, Ptt };
    }

    private static Font F(float px, FontStyle style = FontStyle.Regular)
        => new(UiFont, px * S, style, GraphicsUnit.Pixel);

    public static Color FromHex(string hex)
    {
        hex = hex.TrimStart('#');
        return Color.FromArgb(255,
            Convert.ToInt32(hex[..2], 16), Convert.ToInt32(hex.Substring(2, 2), 16), Convert.ToInt32(hex.Substring(4, 2), 16));
    }

    public static Color Alpha(Color c, int a) => Color.FromArgb(a, c);

    /// <summary>按逻辑像素换算成实际像素。</summary>
    public static int Px(float logical) => (int)Math.Round(logical * S);
    public static float Fx(float logical) => logical * S;
    public static Rectangle R(float x, float y, float w, float h)
        => new(Px(x), Px(y), Px(w), Px(h));
}

/// <summary>GDI+ 绘制原语：圆角矩形、文字对齐、进度条、圆点。</summary>
internal static class Draw
{
    public static GraphicsPath Round(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        if (radius <= 0.5f) { p.AddRectangle(r); return p; }
        float d = radius * 2;
        if (d > r.Width) d = r.Width;
        if (d > r.Height) d = r.Height;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static void Fill(Graphics g, RectangleF r, Color c, float radius = 0)
    {
        using var path = Round(r, radius);
        using var b = new SolidBrush(c);
        g.FillPath(b, path);
    }

    public static void Stroke(Graphics g, RectangleF r, Color c, float radius = 0, float width = 1f)
    {
        using var path = Round(r, radius);
        using var p = new Pen(c, width);
        g.DrawPath(p, path);
    }

    public static void Circle(Graphics g, float cx, float cy, float r, Color c)
    {
        using var b = new SolidBrush(c);
        g.FillEllipse(b, cx - r, cy - r, r * 2, r * 2);
    }

    public static void Text(Graphics g, string s, Font f, Color c, float x, float y,
        StringAlignment h = StringAlignment.Near, StringAlignment v = StringAlignment.Near, float width = 0)
    {
        var fmt = new StringFormat
        {
            Alignment = h,
            LineAlignment = v,
            FormatFlags = StringFormatFlags.NoWrap,
            Trimming = StringTrimming.EllipsisCharacter
        };
        using var b = new SolidBrush(c);
        var rect = width > 0 ? new RectangleF(x, y, width, f.Height * 1.6f) : new RectangleF(x, y, 4000, f.Height * 1.6f);
        g.DrawString(s, f, b, rect, fmt);
        fmt.Dispose();
    }

    /// <summary>垂直居中绘制（y 为行顶）。</summary>
    public static void TextMid(Graphics g, string s, Font f, Color c, RectangleF row,
        StringAlignment h = StringAlignment.Near, float padLeft = 0)
    {
        var fmt = new StringFormat
        {
            Alignment = h, LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap,
            Trimming = StringTrimming.EllipsisCharacter
        };
        using var b = new SolidBrush(c);
        var r = new RectangleF(row.X + padLeft, row.Y, Math.Max(1, row.Width - padLeft), row.Height);
        g.DrawString(s, f, b, r, fmt);
        fmt.Dispose();
    }

    public static void Bar(Graphics g, RectangleF r, float value, Color fg, Color bg)
    {
        Fill(g, r, bg, r.Height / 2);
        float w = Math.Clamp(value, 0, 1) * r.Width;
        if (w < 1) return;
        var fr = new RectangleF(r.X, r.Y, Math.Max(w, r.Height), r.Height);
        using var path = Round(fr, r.Height / 2);
        using var b = new SolidBrush(fg);
        g.FillPath(b, path);
    }

    public static string Elide(Graphics g, string s, Font f, float maxWidth)
    {
        if (g.MeasureString(s, f).Width <= maxWidth) return s;
        var sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        using var b = new SolidBrush(Color.Black);
        var size = new SizeF(maxWidth, f.Height * 1.5f);
        var chars = (int)Math.Max(1, s.Length * maxWidth / Math.Max(1, g.MeasureString(s, f).Width));
        return s[..Math.Min(chars, s.Length)] + "…";
    }
}
