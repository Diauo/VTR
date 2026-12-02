using System.Drawing;
using System.Drawing.Text;

namespace VTR.UI;

/// <summary>
/// VTR 新版现代科技游戏风（Dark Sci-Fi Game UI）集中式配色 Token 与 GDI+ 缓存资源池。
/// 严格对齐 docs/ui-redesign/VTR-UI-DESIGN-SPEC.md 第 2 节，避免每帧重复创建 Font/Brush/Pen 造成 GDI 句柄泄漏。
/// </summary>
public static class VtrTheme
{
    // ── 核心底色与边框 ────────────────────────────────────────────────────────
    public static readonly Color BgOuter      = Color.FromArgb(5, 7, 11);      // #05070B
    public static readonly Color BgBase       = Color.FromArgb(9, 12, 18);     // #090C12
    public static readonly Color BgPanel      = Color.FromArgb(14, 19, 29);    // #0E131D
    public static readonly Color BgNav        = Color.FromArgb(11, 15, 24);    // #0B0F18
    public static readonly Color BgCard       = Color.FromArgb(20, 27, 41);    // #141B29
    public static readonly Color BgCardHover  = Color.FromArgb(26, 35, 52);    // #1A2334
    public static readonly Color BgInput      = Color.FromArgb(11, 15, 23);    // #0B0F17
    public static readonly Color BgTray       = Color.FromArgb(13, 18, 28);    // #0D121C
    public static readonly Color BgBtn        = Color.FromArgb(24, 34, 51);    // #182233
    public static readonly Color BgBtnHover   = Color.FromArgb(34, 48, 71);    // #223047
    public static readonly Color BgTopStart   = Color.FromArgb(13, 18, 28);    // #0D121C
    public static readonly Color BgTopEnd     = Color.FromArgb(17, 24, 39);    // #111827
    public static readonly Color BgDockTop    = Color.FromArgb(14, 20, 31);    // #0E141F
    public static readonly Color BgDockBot    = Color.FromArgb(10, 14, 22);    // #0A0E16
    public static readonly Color BgScrollTrk  = Color.FromArgb(10, 14, 22);    // #0A0E16
    public static readonly Color BgScrollThm  = Color.FromArgb(38, 52, 73);    // #263449
    public static readonly Color BgScrollHov  = Color.FromArgb(58, 79, 110);   // #3A4F6E

    public static readonly Color Border       = Color.FromArgb(30, 41, 59);    // #1E293B
    public static readonly Color BorderStrong = Color.FromArgb(49, 66, 91);    // #31425B
    public static readonly Color BorderIdle   = Color.FromArgb(43, 57, 80);    // #2B3950

    // ── 文字层级 ──────────────────────────────────────────────────────────────
    public static readonly Color TextMain     = Color.FromArgb(241, 245, 249); // #F1F5F9
    public static readonly Color TextSub      = Color.FromArgb(148, 163, 184); // #94A3B8
    public static readonly Color TextDim      = Color.FromArgb(94, 113, 139);  // #5E718B
    public static readonly Color DarkInk      = Color.FromArgb(5, 9, 15);      // #05090F
    public static readonly Color DarkInkAlt   = Color.FromArgb(9, 12, 18);     // #090C12

    // ── 语义状态色 ────────────────────────────────────────────────────────────
    public static readonly Color Accent       = Color.FromArgb(0, 210, 255);   // #00D2FF
    public static readonly Color AccentHover  = Color.FromArgb(56, 223, 255);  // #38DFFF
    public static readonly Color AccentSoft   = Color.FromArgb(36, 0, 210, 255);
    public static readonly Color AccentBorder = Color.FromArgb(128, 0, 210, 255);
    public static readonly Color AccentText   = Color.FromArgb(224, 248, 255); // #E0F8FF

    public static readonly Color TxAmber      = Color.FromArgb(255, 176, 32);  // #FFB020
    public static readonly Color TxBright     = Color.FromArgb(255, 209, 102); // #FFD166
    public static readonly Color TxSoft       = Color.FromArgb(36, 255, 176, 32);
    public static readonly Color TxCardTint   = Color.FromArgb(24, 255, 176, 32);
    public static readonly Color TxBorder     = Color.FromArgb(115, 255, 176, 32);
    public static readonly Color TxLabel      = Color.FromArgb(253, 230, 138); // #FDE68A

    public static readonly Color RxGreen      = Color.FromArgb(16, 229, 136);  // #10E588
    public static readonly Color RxSoft       = Color.FromArgb(32, 16, 229, 136);
    public static readonly Color RxCardTint   = Color.FromArgb(20, 16, 229, 136);
    public static readonly Color RxBorder     = Color.FromArgb(96, 16, 229, 136);
    public static readonly Color RxText       = Color.FromArgb(110, 231, 183); // #6EE7B7
    public static readonly Color RxTalkingTxt = Color.FromArgb(167, 243, 208); // #A7F3D0

    public static readonly Color TempCyan     = Color.FromArgb(0, 229, 255);   // #00E5FF
    public static readonly Color TempSoft     = Color.FromArgb(38, 0, 229, 255);
    public static readonly Color TempDockBg   = Color.FromArgb(10, 32, 41);    // #0A2029

    public static readonly Color BcastPurple  = Color.FromArgb(168, 85, 247);  // #A855F7
    public static readonly Color BcastSoft    = Color.FromArgb(40, 168, 85, 247);
    public static readonly Color BcastCardTint= Color.FromArgb(30, 168, 85, 247);
    public static readonly Color BcastBorder  = Color.FromArgb(140, 168, 85, 247);
    public static readonly Color BcastText    = Color.FromArgb(221, 214, 254); // #DDD6FE
    public static readonly Color BcastDeckL   = Color.FromArgb(30, 19, 48);    // #1E1330
    public static readonly Color BcastDeckR   = Color.FromArgb(20, 25, 40);    // #141928

    public static readonly Color DangerRed    = Color.FromArgb(255, 59, 92);   // #FF3B5C
    public static readonly Color DangerSoft   = Color.FromArgb(40, 255, 59, 92);
    public static readonly Color DangerBorder = Color.FromArgb(140, 255, 59, 92);
    public static readonly Color DangerText   = Color.FromArgb(253, 164, 175); // #FDA4AF
    public static readonly Color DangerDockBg = Color.FromArgb(35, 15, 23);    // #230F17
    public static readonly Color DangerBtnBg  = Color.FromArgb(32, 18, 25);    // #201219
    public static readonly Color DangerBtnHov = Color.FromArgb(51, 20, 32);    // #331420
    public static readonly Color ModalMask    = Color.FromArgb(204, 4, 7, 12); // rgba(4,7,12,0.80)
    public static readonly Color ToastBg      = Color.FromArgb(19, 32, 51);    // #132033

    // ── 几何尺寸常量（逻辑 DIP） ──────────────────────────────────────────────
    public const float TopBarH       = 48f;
    public const float NavRailW      = 76f;
    public const float RosterW       = 268f;
    public const float DockH         = 70f;
    public const float RadiusSm      = 4f;
    public const float RadiusMd      = 6f;
    public const float ScrollBarW    = 12f;
    public const float TxSlotW       = 104f;
    public const float MinButtonH    = 38f;
    public const float DockButtonH   = 46f;

    public static string UiFontFamily { get; } = ResolveFontFamily("Microsoft YaHei UI", "Segoe UI");
    public static string MonoFontFamily { get; } = ResolveFontFamily("Cascadia Mono", "Consolas");

    private static string ResolveFontFamily(string preferred, string fallback)
    {
        try
        {
            using var installed = new InstalledFontCollection();
            foreach (var fam in installed.Families)
            {
                if (string.Equals(fam.Name, preferred, StringComparison.OrdinalIgnoreCase))
                    return preferred;
            }
        }
        catch { }
        return fallback;
    }

    public static Color WithAlpha(Color color, int alpha) =>
        Color.FromArgb(Math.Clamp(alpha, 0, 255), color.R, color.G, color.B);
}

/// <summary>
/// 单画布生命周期内的 GDI+ 对象缓存池（按渲染宿主持有，避免跨线程争用且每帧 0 Font/Brush/Pen 分配）。
/// </summary>
public sealed class VtrGdiPool : IDisposable
{
    private readonly Dictionary<(string Family, int SizeDeci, FontStyle Style), Font> _fonts = new();
    private readonly Dictionary<int, SolidBrush> _brushes = new();
    private readonly Dictionary<(int Argb, int WidthDeci), Pen> _pens = new();

    public StringFormat FmtLeft { get; } = new(StringFormatFlags.NoWrap)
    {
        Trimming = StringTrimming.EllipsisCharacter,
        Alignment = StringAlignment.Near,
        LineAlignment = StringAlignment.Center,
    };

    public StringFormat FmtCenter { get; } = new(StringFormatFlags.NoWrap)
    {
        Trimming = StringTrimming.EllipsisCharacter,
        Alignment = StringAlignment.Center,
        LineAlignment = StringAlignment.Center,
    };

    public StringFormat FmtRight { get; } = new(StringFormatFlags.NoWrap)
    {
        Trimming = StringTrimming.EllipsisCharacter,
        Alignment = StringAlignment.Far,
        LineAlignment = StringAlignment.Center,
    };

    public StringFormat FmtWrap { get; } = new()
    {
        Trimming = StringTrimming.EllipsisWord,
        Alignment = StringAlignment.Near,
        LineAlignment = StringAlignment.Near,
    };

    public StringFormat FmtTypographic { get; } = (StringFormat)StringFormat.GenericTypographic.Clone();

    public Font Font(float sizePx, bool bold = false, bool mono = false)
    {
        string family = mono ? VtrTheme.MonoFontFamily : VtrTheme.UiFontFamily;
        var style = bold ? FontStyle.Bold : FontStyle.Regular;
        int keySize = (int)MathF.Round(sizePx * 10f);
        var key = (family, keySize, style);
        if (!_fonts.TryGetValue(key, out var font))
        {
            font = new Font(family, sizePx, style, GraphicsUnit.Pixel);
            _fonts[key] = font;
        }
        return font;
    }

    public SolidBrush Brush(Color color)
    {
        int argb = color.ToArgb();
        if (!_brushes.TryGetValue(argb, out var brush))
        {
            brush = new SolidBrush(color);
            _brushes[argb] = brush;
        }
        return brush;
    }

    public Pen Pen(Color color, float width = 1f)
    {
        var key = (color.ToArgb(), (int)MathF.Round(width * 10f));
        if (!_pens.TryGetValue(key, out var pen))
        {
            pen = new Pen(color, width);
            _pens[key] = pen;
        }
        return pen;
    }

    public void Dispose()
    {
        foreach (var f in _fonts.Values) f.Dispose();
        foreach (var b in _brushes.Values) b.Dispose();
        foreach (var p in _pens.Values) p.Dispose();
        _fonts.Clear();
        _brushes.Clear();
        _pens.Clear();
        FmtLeft.Dispose();
        FmtCenter.Dispose();
        FmtRight.Dispose();
        FmtWrap.Dispose();
        FmtTypographic.Dispose();
    }
}
