using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace VTR.UI;

public enum VtrIcon
{
    None,
    Comms,
    Broadcast,
    Vr,
    Settings,
    Admin,
    ChevronDown,
    ChevronRight,
    Close,
    Check,
    Lock,
    Prev,
    Next,
    Play,
    Pause,
    Plus,
    Copy,
    Users,
}

public enum VtrButtonStyle
{
    Default,
    Primary,
    Tx,
    TxActiveLocked,
    Danger,
    Bcast,
    Subtle,
    Ghost,
}

public readonly record struct VtrScrollRegion(RectangleF Bounds, string Key, float MaxScroll);

/// <summary>
/// 新版暗色科技游戏风 WinForms GDI+ 渲染上下文与自绘基础控件库。
/// 桌面鼠标事件与 VR 手背归一化激光坐标（VrWristPointerEvent）共用同一份 Hits 列表与悬停高亮逻辑。
/// </summary>
public sealed class VtrDraw
{
    public Graphics Graphics { get; }
    public VtrGdiPool Pool { get; }
    public ShellState State { get; }
    public float Width { get; }
    public float Height { get; }
    public float Scale { get; }
    public bool VrMode { get; }

    public List<Hit> Hits { get; } = [];
    public List<VtrScrollRegion> ScrollRegions { get; } = [];

    private readonly Stack<Region?> _clips = new();
    private RectangleF _currentClip;

    public VtrDraw(Graphics graphics, VtrGdiPool pool, Size pixelSize, float scale, ShellState state, bool vrMode = false)
    {
        Graphics = graphics;
        Pool = pool;
        State = state;
        Scale = Math.Max(0.5f, scale);
        Width = pixelSize.Width / Scale;
        Height = pixelSize.Height / Scale;
        VrMode = vrMode;
        _currentClip = new RectangleF(0, 0, Width, Height);

        graphics.ResetTransform();
        graphics.Clear(VtrTheme.BgBase);
        graphics.ScaleTransform(Scale, Scale);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        graphics.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
    }

    public static int ScalePx(float dip, float scale) => (int)Math.Round(dip * scale);

    // ── 裁剪栈（用于自绘滚动容器） ────────────────────────────────────────────
    public void PushClip(RectangleF rect)
    {
        _clips.Push(Graphics.Clip?.Clone());
        var intersected = RectangleF.Intersect(_currentClip, rect);
        _currentClip = intersected;
        Graphics.SetClip(intersected);
    }

    public void PopClip()
    {
        if (_clips.Count == 0) return;
        var prev = _clips.Pop();
        if (prev != null)
        {
            Graphics.Clip = prev;
            prev.Dispose();
        }
        else
        {
            Graphics.ResetClip();
        }
        _currentClip = Graphics.ClipBounds;
    }

    public bool IsVisible(RectangleF rect) =>
        rect.Bottom >= _currentClip.Top - 2f && rect.Top <= _currentClip.Bottom + 2f;

    public void RegisterScrollRegion(RectangleF bounds, string key, float maxScroll)
    {
        if (maxScroll > 0f)
            ScrollRegions.Add(new VtrScrollRegion(bounds, key, maxScroll));
    }

    public Hit AddHit(RectangleF bounds, string action, string value = "", string label = "",
        bool enabled = true, bool hold = false, float min = 0f, float max = 0f,
        string doubleClickAction = "", string doubleClickValue = "")
    {
        // 自动按当前裁剪区裁剪可点区域，防止滚出可视区的条目被误点。
        var clipped = RectangleF.Intersect(bounds, _currentClip);
        var hit = new Hit
        {
            Bounds = clipped.Width > 0.5f && clipped.Height > 0.5f ? clipped : RectangleF.Empty,
            Action = action,
            Value = value,
            Label = label,
            Enabled = enabled,
            Hold = hold,
            Min = min,
            Max = max,
            DoubleClickAction = doubleClickAction,
            DoubleClickValue = doubleClickValue,
        };
        if (hit.Bounds.Width > 0.5f && hit.Bounds.Height > 0.5f)
            Hits.Add(hit);
        return hit;
    }

    public bool IsHovered(string hitKey) => hitKey.Length > 0 && State.Hover == hitKey;
    public bool IsPressed(string hitKey) => hitKey.Length > 0 && State.Pressed == hitKey;

    // ── 基础矢量绘制原语 ──────────────────────────────────────────────────────
    public static GraphicsPath CreateRoundedRect(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        float d = MathF.Min(radius * 2f, MathF.Min(r.Width, r.Height));
        if (d <= 0.5f)
        {
            path.AddRectangle(r);
            return path;
        }
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    /// <summary>左上直角、右上与左下对角切角的 6 点 Sci-Fi 切角多边形。</summary>
    public static GraphicsPath CreateChamferRect(RectangleF r, float chamfer)
    {
        float c = MathF.Min(chamfer, MathF.Min(r.Width, r.Height) * 0.4f);
        var path = new GraphicsPath();
        path.AddPolygon(
        [
            new PointF(r.Left, r.Top),
            new PointF(r.Right - c, r.Top),
            new PointF(r.Right, r.Top + c),
            new PointF(r.Right, r.Bottom),
            new PointF(r.Left + c, r.Bottom),
            new PointF(r.Left, r.Bottom - c),
        ]);
        path.CloseFigure();
        return path;
    }

    public void FillRect(RectangleF r, Color fill) =>
        Graphics.FillRectangle(Pool.Brush(fill), r);

    public void StrokeRect(RectangleF r, Color stroke, float width = 1f) =>
        Graphics.DrawRectangle(Pool.Pen(stroke, width), r.X, r.Y, r.Width, r.Height);

    public void FillRounded(RectangleF r, float radius, Color fill)
    {
        if (r.Width <= 0.5f || r.Height <= 0.5f) return;
        using var path = CreateRoundedRect(r, radius);
        Graphics.FillPath(Pool.Brush(fill), path);
    }

    public void StrokeRounded(RectangleF r, float radius, Color stroke, float width = 1f)
    {
        if (r.Width <= 0.5f || r.Height <= 0.5f) return;
        using var path = CreateRoundedRect(r, radius);
        Graphics.DrawPath(Pool.Pen(stroke, width), path);
    }

    public void BoxRounded(RectangleF r, float radius, Color? fill, Color? stroke, float strokeWidth = 1f)
    {
        if (r.Width <= 0.5f || r.Height <= 0.5f) return;
        using var path = CreateRoundedRect(r, radius);
        if (fill is { } f) Graphics.FillPath(Pool.Brush(f), path);
        if (stroke is { } s) Graphics.DrawPath(Pool.Pen(s, strokeWidth), path);
    }

    public void FillGradientRounded(RectangleF r, float radius, Color start, Color end, float angleDeg = 0f, Color? stroke = null, float strokeWidth = 1f)
    {
        if (r.Width <= 0.5f || r.Height <= 0.5f) return;
        using var path = CreateRoundedRect(r, radius);
        using var grad = new LinearGradientBrush(r, start, end, angleDeg);
        Graphics.FillPath(grad, path);
        if (stroke is { } s) Graphics.DrawPath(Pool.Pen(s, strokeWidth), path);
    }

    public void FillGradientRect(RectangleF r, Color start, Color end, float angleDeg = 0f)
    {
        if (r.Width <= 0.5f || r.Height <= 0.5f) return;
        using var grad = new LinearGradientBrush(r, start, end, angleDeg);
        Graphics.FillRectangle(grad, r);
    }

    public void FillChamfer(RectangleF r, float chamfer, Color fill, Color? stroke = null, float strokeWidth = 1f)
    {
        if (r.Width <= 0.5f || r.Height <= 0.5f) return;
        using var path = CreateChamferRect(r, chamfer);
        Graphics.FillPath(Pool.Brush(fill), path);
        if (stroke is { } s) Graphics.DrawPath(Pool.Pen(s, strokeWidth), path);
    }

    public void Line(float x1, float y1, float x2, float y2, Color color, float width = 1f) =>
        Graphics.DrawLine(Pool.Pen(color, width), x1, y1, x2, y2);

    public void Dot(float cx, float cy, float radius, Color fill) =>
        Graphics.FillEllipse(Pool.Brush(fill), cx - radius, cy - radius, radius * 2f, radius * 2f);

    public void Text(string text, RectangleF bounds, float sizePx, Color color,
        bool bold = false, bool mono = false, StringAlignment align = StringAlignment.Near, bool wrap = false)
    {
        if (string.IsNullOrEmpty(text) || bounds.Width <= 1f || bounds.Height <= 1f) return;
        var fmt = wrap ? Pool.FmtWrap
            : align == StringAlignment.Center ? Pool.FmtCenter
            : align == StringAlignment.Far ? Pool.FmtRight
            : Pool.FmtLeft;
        Graphics.DrawString(text, Pool.Font(sizePx, bold, mono), Pool.Brush(color), bounds, fmt);
    }

    public float MeasureText(string text, float sizePx, bool bold = false, bool mono = false)
    {
        if (string.IsNullOrEmpty(text)) return 0f;
        return MathF.Ceiling(Graphics.MeasureString(text, Pool.Font(sizePx, bold, mono), 2000, Pool.FmtTypographic).Width) + 2f;
    }

    // ── 矢量图标（DPI 无关，无位图依赖） ──────────────────────────────────────
    public void DrawIcon(VtrIcon icon, RectangleF box, Color color, float strokeWidth = 1.8f)
    {
        if (icon == VtrIcon.None) return;
        var pen = Pool.Pen(color, strokeWidth);
        pen.StartCap = LineCap.Round;
        pen.EndCap = LineCap.Round;
        pen.LineJoin = LineJoin.Round;
        var brush = Pool.Brush(color);

        float x = box.X, y = box.Y, w = box.Width, h = box.Height;
        float Sx(float u) => x + u / 24f * w;
        float Sy(float v) => y + v / 24f * h;

        switch (icon)
        {
            case VtrIcon.Comms:
                Graphics.DrawArc(pen, Sx(4), Sy(2), w * 16f / 24f, h * 16f / 24f, 180, 180);
                Graphics.DrawArc(pen, Sx(7), Sy(5), w * 10f / 24f, h * 10f / 24f, 180, 180);
                StrokeRounded(new RectangleF(Sx(5), Sy(13), w * 14f / 24f, h * 8f / 24f), 2f, color, strokeWidth);
                Dot(Sx(12), Sy(17), w * 1.6f / 24f, color);
                break;

            case VtrIcon.Broadcast:
                using (var poly = new GraphicsPath())
                {
                    poly.AddPolygon(new[] { new PointF(Sx(2), Sy(9)), new PointF(Sx(6), Sy(9)), new PointF(Sx(11), Sy(5)), new PointF(Sx(11), Sy(19)), new PointF(Sx(6), Sy(15)), new PointF(Sx(2), Sy(15)) });
                    Graphics.DrawPath(pen, poly);
                }
                Graphics.DrawArc(pen, Sx(11), Sy(7.5f), w * 5.5f / 24f, h * 9f / 24f, -55, 110);
                Graphics.DrawArc(pen, Sx(13), Sy(4.5f), w * 8.5f / 24f, h * 15f / 24f, -55, 110);
                break;

            case VtrIcon.Vr:
                StrokeRounded(new RectangleF(Sx(2), Sy(7), w * 20f / 24f, h * 10f / 24f), 3f, color, strokeWidth);
                Graphics.DrawLines(pen, [new PointF(Sx(9), Sy(17)), new PointF(Sx(12), Sy(14)), new PointF(Sx(15), Sy(17))]);
                Dot(Sx(8), Sy(12), w * 1.6f / 24f, color);
                Dot(Sx(16), Sy(12), w * 1.6f / 24f, color);
                break;

            case VtrIcon.Settings:
                Graphics.DrawEllipse(pen, Sx(8.5f), Sy(8.5f), w * 7f / 24f, h * 7f / 24f);
                for (int i = 0; i < 8; i++)
                {
                    float ang = i * MathF.PI / 4f;
                    float cos = MathF.Cos(ang), sin = MathF.Sin(ang);
                    Graphics.DrawLine(pen,
                        Sx(12 + cos * 6.5f), Sy(12 + sin * 6.5f),
                        Sx(12 + cos * 9.8f), Sy(12 + sin * 9.8f));
                }
                break;

            case VtrIcon.Admin:
                using (var sh = new GraphicsPath())
                {
                    sh.AddPolygon(new[] { new PointF(Sx(12), Sy(2.5f)), new PointF(Sx(20), Sy(6)), new PointF(Sx(20), Sy(12)), new PointF(Sx(12), Sy(21.5f)), new PointF(Sx(4), Sy(12)), new PointF(Sx(4), Sy(6)) });
                    Graphics.DrawPath(pen, sh);
                }
                break;

            case VtrIcon.ChevronDown:
                Graphics.DrawLines(pen, [new PointF(Sx(6), Sy(9)), new PointF(Sx(12), Sy(15)), new PointF(Sx(18), Sy(9))]);
                break;

            case VtrIcon.ChevronRight:
                Graphics.DrawLines(pen, [new PointF(Sx(9), Sy(6)), new PointF(Sx(15), Sy(12)), new PointF(Sx(9), Sy(18))]);
                break;

            case VtrIcon.Close:
                Graphics.DrawLine(pen, Sx(6), Sy(6), Sx(18), Sy(18));
                Graphics.DrawLine(pen, Sx(18), Sy(6), Sx(6), Sy(18));
                break;

            case VtrIcon.Check:
                Graphics.DrawLines(pen, [new PointF(Sx(5), Sy(12.5f)), new PointF(Sx(10), Sy(17.5f)), new PointF(Sx(19), Sy(7))]);
                break;

            case VtrIcon.Lock:
                StrokeRounded(new RectangleF(Sx(5), Sy(11), w * 14f / 24f, h * 10f / 24f), 2f, color, strokeWidth);
                Graphics.DrawArc(pen, Sx(8), Sy(4), w * 8f / 24f, h * 10f / 24f, 180, 180);
                break;

            case VtrIcon.Play:
                using (var tri = new GraphicsPath())
                {
                    tri.AddPolygon(new[] { new PointF(Sx(7), Sy(5)), new PointF(Sx(19), Sy(12)), new PointF(Sx(7), Sy(19)) });
                    Graphics.FillPath(brush, tri);
                }
                break;

            case VtrIcon.Pause:
                Graphics.FillRectangle(brush, Sx(6), Sy(5), w * 4f / 24f, h * 14f / 24f);
                Graphics.FillRectangle(brush, Sx(14), Sy(5), w * 4f / 24f, h * 14f / 24f);
                break;

            case VtrIcon.Prev:
                Graphics.FillRectangle(brush, Sx(5), Sy(6), w * 2.5f / 24f, h * 12f / 24f);
                using (var tri = new GraphicsPath())
                {
                    tri.AddPolygon(new[] { new PointF(Sx(18), Sy(6)), new PointF(Sx(9), Sy(12)), new PointF(Sx(18), Sy(18)) });
                    Graphics.FillPath(brush, tri);
                }
                break;

            case VtrIcon.Next:
                Graphics.FillRectangle(brush, Sx(16.5f), Sy(6), w * 2.5f / 24f, h * 12f / 24f);
                using (var tri = new GraphicsPath())
                {
                    tri.AddPolygon(new[] { new PointF(Sx(6), Sy(6)), new PointF(Sx(15), Sy(12)), new PointF(Sx(6), Sy(18)) });
                    Graphics.FillPath(brush, tri);
                }
                break;

            case VtrIcon.Plus:
                Graphics.DrawLine(pen, Sx(12), Sy(5), Sx(12), Sy(19));
                Graphics.DrawLine(pen, Sx(5), Sy(12), Sx(19), Sy(12));
                break;

            case VtrIcon.Copy:
                StrokeRounded(new RectangleF(Sx(9), Sy(9), w * 11f / 24f, h * 11f / 24f), 2f, color, strokeWidth);
                StrokeRounded(new RectangleF(Sx(4), Sy(4), w * 11f / 24f, h * 11f / 24f), 2f, color, strokeWidth);
                break;

            case VtrIcon.Users:
                Graphics.DrawEllipse(pen, Sx(6), Sy(4), w * 6f / 24f, h * 6f / 24f);
                Graphics.DrawArc(pen, Sx(2), Sy(12), w * 14f / 24f, h * 12f / 24f, 180, 180);
                Graphics.DrawArc(pen, Sx(13), Sy(5), w * 5f / 24f, h * 5f / 24f, -60, 120);
                break;
        }
    }

    // ── 高热区通用自绘控件 ────────────────────────────────────────────────────
    public Hit TactileButton(RectangleF bounds, string text, string action, string value = "",
        VtrButtonStyle style = VtrButtonStyle.Default, bool enabled = true, bool hold = false,
        float fontSize = 13f, bool mono = false, float radius = VtrTheme.RadiusSm, string? label = null)
    {
        var hit = AddHit(bounds, action, value, label ?? text, enabled, hold);
        bool hovered = enabled && IsHovered(hit.Key);
        bool pressed = enabled && IsPressed(hit.Key);

        Color bg, border, fg;
        float borderW = hovered && VrMode ? 2f : 1f;

        switch (style)
        {
            case VtrButtonStyle.Primary:
                bg = !enabled ? VtrTheme.BgBtn : hovered ? VtrTheme.AccentHover : VtrTheme.Accent;
                border = !enabled ? VtrTheme.Border : VtrTheme.Accent;
                fg = !enabled ? VtrTheme.TextDim : VtrTheme.DarkInk;
                break;
            case VtrButtonStyle.Tx:
                bg = !enabled ? VtrTheme.BgBtn : hovered ? VtrTheme.TxBright : VtrTheme.TxAmber;
                border = !enabled ? VtrTheme.Border : VtrTheme.TxAmber;
                fg = !enabled ? VtrTheme.TextDim : VtrTheme.DarkInkAlt;
                break;
            case VtrButtonStyle.TxActiveLocked:
                bg = VtrTheme.TxSoft;
                border = VtrTheme.TxAmber;
                fg = VtrTheme.TxBright;
                borderW = 1f;
                break;
            case VtrButtonStyle.Danger:
                bg = !enabled ? VtrTheme.BgBtn : hovered ? VtrTheme.DangerRed : VtrTheme.DangerSoft;
                border = !enabled ? VtrTheme.Border : hovered ? VtrTheme.DangerRed : VtrTheme.DangerBorder;
                fg = !enabled ? VtrTheme.TextDim : hovered ? Color.White : VtrTheme.DangerText;
                break;
            case VtrButtonStyle.Bcast:
                bg = !enabled ? VtrTheme.BgBtn : hovered ? Color.FromArgb(186, 108, 255) : VtrTheme.BcastPurple;
                border = !enabled ? VtrTheme.Border : VtrTheme.BcastPurple;
                fg = !enabled ? VtrTheme.TextDim : Color.White;
                break;
            case VtrButtonStyle.Subtle:
                bg = hovered ? VtrTheme.BgCardHover : VtrTheme.BgCard;
                border = hovered ? VtrTheme.Accent : VtrTheme.Border;
                fg = enabled ? VtrTheme.TextMain : VtrTheme.TextDim;
                break;
            case VtrButtonStyle.Ghost:
                bg = hovered ? VtrTheme.BgCard : Color.Transparent;
                border = hovered ? VtrTheme.BorderStrong : Color.Transparent;
                fg = enabled ? VtrTheme.TextMain : VtrTheme.TextDim;
                break;
            default:
                bg = !enabled ? VtrTheme.BgInput : pressed ? VtrTheme.BgCardHover : hovered ? VtrTheme.BgBtnHover : VtrTheme.BgBtn;
                border = !enabled ? VtrTheme.Border : hovered ? VtrTheme.Accent : VtrTheme.BorderStrong;
                fg = enabled ? VtrTheme.TextMain : VtrTheme.TextDim;
                break;
        }

        if (bg.A > 0) FillRounded(bounds, radius, bg);
        if (border.A > 0) StrokeRounded(bounds, radius, border, borderW);
        Text(text, new RectangleF(bounds.X + 4f, bounds.Y, Math.Max(0, bounds.Width - 8f), bounds.Height),
            fontSize, fg, bold: true, mono: mono, align: StringAlignment.Center);
        return hit;
    }

    public readonly record struct SegmentOption(string Text, string Action, string Value, bool Active, bool AmberActive = false, bool Enabled = true);

    /// <summary>凹陷分段开关组（L/C/R 声像、左/右手单选、扳机/握持/摇杆多选组合键、全局音效等）。</summary>
    public void SegmentedGroup(RectangleF bounds, IReadOnlyList<SegmentOption> options, float fontSize = 12f, bool mono = true)
    {
        if (options.Count == 0) return;
        FillRounded(bounds, VtrTheme.RadiusSm, VtrTheme.BgInput);
        float segW = bounds.Width / options.Count;

        for (int i = 0; i < options.Count; i++)
        {
            var opt = options[i];
            var segRect = new RectangleF(bounds.X + i * segW, bounds.Y, i == options.Count - 1 ? bounds.Right - (bounds.X + i * segW) : segW, bounds.Height);
            var hit = AddHit(segRect, opt.Action, opt.Value, opt.Text, opt.Enabled);
            bool hovered = opt.Enabled && IsHovered(hit.Key);

            Color fill = opt.Active
                ? (opt.AmberActive ? VtrTheme.TxAmber : VtrTheme.AccentSoft)
                : (hovered ? VtrTheme.BgCardHover : Color.Transparent);
            Color fg = !opt.Enabled ? VtrTheme.TextDim
                : opt.Active ? (opt.AmberActive ? VtrTheme.DarkInkAlt : VtrTheme.Accent)
                : hovered ? Color.White : VtrTheme.TextSub;

            if (fill.A > 0)
            {
                var inner = new RectangleF(segRect.X + 1f, segRect.Y + 1f, Math.Max(0, segRect.Width - 2f), Math.Max(0, segRect.Height - 2f));
                FillRounded(inner, 2.5f, fill);
            }
            if (i > 0) Line(segRect.X, bounds.Y + 2f, segRect.X, bounds.Bottom - 2f, VtrTheme.Border);
            if (hovered && VrMode) StrokeRect(new RectangleF(segRect.X + 1f, segRect.Y + 1f, segRect.Width - 2f, segRect.Height - 2f), VtrTheme.Accent, 1.5f);

            Text(opt.Text, segRect, fontSize, fg, bold: true, mono: mono, align: StringAlignment.Center);
        }
        StrokeRounded(bounds, VtrTheme.RadiusSm, VtrTheme.BorderStrong, 1f);
    }

    /// <summary>大号开关磁贴（48–52px 高，带 ON/OFF 绿色胶囊）。</summary>
    public Hit ToggleTile(RectangleF bounds, string title, bool isOn, string action, string value,
        string onLabel = "ON", string offLabel = "OFF", bool enabled = true, float fontSize = 13f)
    {
        var hit = AddHit(bounds, action, value, title, enabled);
        bool hovered = enabled && IsHovered(hit.Key);
        Color bg = isOn ? VtrTheme.RxSoft : hovered ? VtrTheme.BgCardHover : VtrTheme.BgCard;
        Color border = hovered ? (VrMode ? VtrTheme.Accent : VtrTheme.BorderStrong) : isOn ? VtrTheme.RxGreen : VtrTheme.Border;
        BoxRounded(bounds, VtrTheme.RadiusSm, bg, border, hovered && VrMode ? 2f : 1f);

        float pillW = Math.Max(40f, MeasureText(isOn ? onLabel : offLabel, 11f, bold: true, mono: true) + 16f);
        var pillRect = new RectangleF(bounds.Right - pillW - 10f, bounds.Y + (bounds.Height - 22f) * 0.5f, pillW, 22f);
        FillRounded(pillRect, 3f, isOn ? VtrTheme.RxGreen : Color.FromArgb(32, 43, 61));
        Text(isOn ? onLabel : offLabel, pillRect, 11f, isOn ? VtrTheme.DarkInk : VtrTheme.TextSub, bold: true, mono: true, align: StringAlignment.Center);

        Text(title, new RectangleF(bounds.X + 12f, bounds.Y, Math.Max(0, pillRect.Left - bounds.X - 18f), bounds.Height),
            fontSize, enabled ? VtrTheme.TextMain : VtrTheme.TextDim, bold: true);
        return hit;
    }

    /// <summary>加粗轨道科技感滑块行（44px 高，适配桌面鼠标与 VR 手背激光拖拽）。</summary>
    public Hit SliderRow(RectangleF bounds, string title, string sliderKey, float min, float max, string? valueOverride = null, bool enabled = true, float? baselineMark = null)
    {
        float val = State.Sliders.GetValueOrDefault(sliderKey, min);
        float ratio = max > min ? Math.Clamp((val - min) / (max - min), 0f, 1f) : 0f;
        string display = valueOverride ?? State.Number(sliderKey);

        Color accentCol = !enabled ? VtrTheme.TextDim
            : baselineMark is float bm
                ? (val <= min + 0.5f && min == 0f ? VtrTheme.DangerRed : val > bm + 0.5f ? VtrTheme.TxAmber : VtrTheme.Accent)
                : VtrTheme.Accent;

        Text(title, new RectangleF(bounds.X, bounds.Y, bounds.Width - 78f, 18f), 12f, enabled ? VtrTheme.TextSub : VtrTheme.TextDim);
        Text(display, new RectangleF(bounds.Right - 76f, bounds.Y, 76f, 18f), 12f, accentCol, bold: true, mono: true, align: StringAlignment.Far);

        var trackHit = new RectangleF(bounds.X, bounds.Y + 18f, bounds.Width, Math.Max(24f, bounds.Height - 18f));
        var hit = AddHit(trackHit, "slider", sliderKey, title, enabled, min: min, max: max);
        bool hovered = enabled && IsHovered(hit.Key);

        float trackY = trackHit.Y + trackHit.Height * 0.5f - 4f;
        var trackRect = new RectangleF(bounds.X, trackY, bounds.Width, 8f);
        BoxRounded(trackRect, 4f, VtrTheme.BgInput, hovered ? VtrTheme.Accent : VtrTheme.BorderStrong, 1f);

        if (baselineMark is float mark && max > min)
        {
            float mr = Math.Clamp((mark - min) / (max - min), 0f, 1f);
            float mx = bounds.X + bounds.Width * mr;
            Line(mx, trackY - 3f, mx, trackY + 11f, VtrTheme.TextDim, 1f);
        }

        if (ratio > 0f || baselineMark is null)
        {
            float fillW = MathF.Max(8f, bounds.Width * ratio);
            FillRounded(new RectangleF(bounds.X, trackY, fillW, 8f), 4f, enabled ? accentCol : VtrTheme.BorderIdle);
        }

        float thumbX = bounds.X + ratio * Math.Max(1f, bounds.Width - 14f);
        var thumbRect = new RectangleF(thumbX, trackY - 4f, 14f, 16f);
        Color thumbFill = !enabled ? VtrTheme.TextDim
            : baselineMark is not null && val <= min + 0.5f && min == 0f ? VtrTheme.DangerRed
            : VtrTheme.TextMain;
        BoxRounded(thumbRect, 4f, thumbFill, hovered ? VtrTheme.Accent : VtrTheme.DarkInk, 1.5f);
        return hit;
    }

    public float BadgeTag(float x, float y, string text, Color bg, Color fg, Color? border = null, float height = 20f)
    {
        float w = MathF.Ceiling(MeasureText(text, 11f, bold: true, mono: true)) + 14f;
        var r = new RectangleF(x, y, w, height);
        BoxRounded(r, 3f, bg, border, 1f);
        Text(text, r, 11f, fg, bold: true, mono: true, align: StringAlignment.Center);
        return w;
    }

    public void EqBars(float x, float y, float level)
    {
        float clamped = Math.Clamp(level, 0.25f, 1f);
        float[] heights = [6f + 4f * clamped, 11f * clamped + 2f, 7f + 3f * clamped];
        for (int i = 0; i < 3; i++)
        {
            float bh = Math.Clamp(heights[i], 3f, 12f);
            FillRounded(new RectangleF(x + i * 4f, y + (12f - bh), 2.5f, bh), 1f, VtrTheme.RxGreen);
        }
    }

    public void VuMeter10(RectangleF bounds, float level, bool inactive = false)
    {
        BoxRounded(bounds, 3f, Color.FromArgb(8, 11, 16), VtrTheme.Border, 1f);
        int lit = inactive ? 0 : (int)MathF.Round(Math.Clamp(level, 0f, 1f) * 10f);
        float gap = 3f;
        float pad = 5f;
        float barW = MathF.Max(3f, (bounds.Width - pad * 2f - gap * 9f) / 10f);
        float barH = bounds.Height - 10f;
        for (int i = 0; i < 10; i++)
        {
            Color col = i >= lit ? Color.FromArgb(26, 36, 52)
                : i < 6 ? VtrTheme.RxGreen
                : i < 8 ? VtrTheme.TxAmber
                : VtrTheme.DangerRed;
            FillRounded(new RectangleF(bounds.X + pad + i * (barW + gap), bounds.Y + 5f, barW, barH), 1f, col);
        }
    }

    public void ScrollBar(RectangleF track, float scrollValue, float maxScroll, float viewportRatio, string scrollAction, string scrollKey = "")
    {
        if (maxScroll <= 0.5f) return;
        FillRect(track, VtrTheme.BgScrollTrk);
        float ratio = Math.Clamp(viewportRatio, 0.08f, 1f);
        float thumbH = MathF.Max(28f, (track.Height - 6f) * ratio);
        float travel = MathF.Max(1f, track.Height - 6f - thumbH);
        float thumbY = track.Y + 3f + travel * Math.Clamp(scrollValue / maxScroll, 0f, 1f);

        var hit = AddHit(track, scrollAction, scrollKey, "滚动条", enabled: true, min: 0f, max: maxScroll);
        bool hovered = IsHovered(hit.Key) || IsPressed(hit.Key);
        FillRounded(new RectangleF(track.X + 2f, thumbY, track.Width - 4f, thumbH), 4f, hovered ? VtrTheme.BgScrollHov : VtrTheme.BgScrollThm);
    }

    public Hit TextField(RectangleF bounds, string label, string fieldKey, bool secret = false, string placeholder = "", bool readOnly = false)
    {
        float y = bounds.Y;
        if (!string.IsNullOrEmpty(label))
        {
            Text(label, new RectangleF(bounds.X, y, bounds.Width, 18f), 12f, VtrTheme.TextSub, bold: true);
            y += 22f;
        }
        var box = new RectangleF(bounds.X, y, bounds.Width, Math.Max(34f, bounds.Bottom - y));
        var hit = AddHit(box, readOnly ? "noop" : "field", fieldKey, label, enabled: !readOnly);
        bool focused = State.Focus == hit.Key;
        bool hovered = !readOnly && IsHovered(hit.Key);

        BoxRounded(box, VtrTheme.RadiusSm, VtrTheme.BgInput,
            focused ? VtrTheme.Accent : hovered ? VtrTheme.AccentBorder : VtrTheme.BorderStrong,
            focused ? 1.5f : 1f);

        string val = State.Fields.GetValueOrDefault(fieldKey, "");
        string shown = string.IsNullOrEmpty(val) ? placeholder : (secret ? new string('●', val.Length) : val);
        Color fg = string.IsNullOrEmpty(val) ? VtrTheme.TextDim : (readOnly ? VtrTheme.Accent : VtrTheme.TextMain);
        Text(shown, new RectangleF(box.X + 10f, box.Y, Math.Max(0, box.Width - 20f), box.Height), 13f, fg, mono: readOnly);
        return hit;
    }

    public Hit DropdownField(RectangleF bounds, string label, string choiceKey, string? displayOverride = null, bool enabled = true)
    {
        float y = bounds.Y;
        if (!string.IsNullOrEmpty(label))
        {
            Text(label, new RectangleF(bounds.X, y, bounds.Width, 18f), 12f, VtrTheme.TextSub, bold: true);
            y += 22f;
        }
        var box = new RectangleF(bounds.X, y, bounds.Width, Math.Max(34f, bounds.Bottom - y));
        var hit = AddHit(box, "dropdown", choiceKey, label, enabled);
        bool hovered = enabled && IsHovered(hit.Key);

        BoxRounded(box, VtrTheme.RadiusSm, VtrTheme.BgInput, hovered ? VtrTheme.Accent : VtrTheme.BorderStrong, hovered && VrMode ? 2f : 1f);
        string text = displayOverride ?? State.Choices.GetValueOrDefault(choiceKey, "—");
        Text(text, new RectangleF(box.X + 10f, box.Y, Math.Max(0, box.Width - 34f), box.Height), 13f, enabled ? VtrTheme.TextMain : VtrTheme.TextDim);
        DrawIcon(VtrIcon.ChevronDown, new RectangleF(box.Right - 24f, box.Y + (box.Height - 14f) * 0.5f, 14f, 14f), VtrTheme.TextSub, 1.8f);
        return hit;
    }

    public void Card(RectangleF bounds, Color? bg = null, Color? border = null) =>
        BoxRounded(bounds, VtrTheme.RadiusMd, bg ?? VtrTheme.BgPanel, border ?? VtrTheme.Border, 1f);
}
