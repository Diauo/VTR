using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using VTR.Config;

namespace VTR.Services;

/// <summary>
/// 头显双模式战术 HUD 轻量离屏 GDI+ 渲染器：
/// - 主表面（handle_comms）：常驻模式仅在左上角渲染最多 3 个抢占式战术头像（无人说话全透明隐藏）；
///   激活模式在左上角显示完整电台 HUD，同时 3 个头像平滑过渡停靠至电台 HUD 右侧顶部对齐（支持横向/竖向紧凑排列）。
/// - 字幕表面（handle_subtitles）：中下方 COD 风格滚动字幕（最多 4 行，去大边框、黑色描边 + 极淡局部底条）。
/// 输出紧凑 RGBA 缓冲供 OpenVR D3D11 GPU 乒乓上传或 SetOverlayRaw 提交。
/// </summary>
public sealed class VrHudRenderer : IDisposable
{
    private Bitmap? _bitmap;
    private byte[] _rgba = [];
    private GCHandle _pinned;
    private int _width;
    private int _height;
    private long _shrinkEligibleSinceMs;

    private Bitmap? _subBitmap;
    private byte[] _subRgba = [];
    private GCHandle _subPinned;
    private int _subWidth;
    private int _subHeight;

    private AvatarCacheService? _fallbackAvatarCache;

    private const float PadX = 14f;
    private const float PadTop = 12f;
    private const float PadBottom = 12f;
    private const float BlockGap = 8f;
    private const float ChannelBlockH = 152f;
    private const float HintBlockH = 38f;
    private const float SpeakersStartY = PadTop + ChannelBlockH + BlockGap + HintBlockH + BlockGap;
    private const float SpeakerRowH = 34f;
    private const float SpeakerRowGap = 5f;
    private const float SpeakerBlockPadV = 14f;
    private const int HeightBucketPx = 64;
    private const int MaxTextureHeight = 2048;

    // 抢占式头像卡片尺寸参数（常驻态清晰易辨；激活态紧凑停靠，避免侵入中心准星区）
    private const float AmbientAvatarW = 112f;
    private const float AmbientAvatarH = 146f;
    private const float AmbientAvatarGap = 10f;
    private const float ActiveRadioW = 626f;
    private const float ActiveDockGap = 10f;
    private const float ActiveHorizAvatarW = 76f;
    private const float ActiveHorizAvatarH = 104f;
    private const float ActiveHorizAvatarGap = 6f;
    private const float ActiveVertAvatarW = 80f;
    private const float ActiveVertAvatarH = 106f;
    private const float ActiveVertAvatarGap = 6f;

    // 中下方 COD 滚动字幕表面参数
    public const int SubtitleSurfaceWidth = 1080;
    public const int SubtitleSurfaceHeight = 196;
    private const float SubtitleRowStep = 38f;
    private const float SubtitleTopMargin = 26f;

    private readonly Font _fontSmall;
    private readonly Font _fontChannelSub;
    private readonly Font _fontChannelMain;
    private readonly Font _fontBadge;
    private readonly Font _fontSpeaker;
    private readonly Font _fontHintKey;
    private readonly Font _fontHintLabel;
    private readonly Font _fontAvatarName;
    private readonly Font _fontAvatarNameCompact;
    private readonly Font _fontSubtitleTag;
    private readonly Font _fontSubtitleName;
    private readonly Font _fontSubtitleBody;
    private readonly StringFormat _fmtNear;
    private readonly StringFormat _fmtCenter;
    private readonly StringFormat _fmtTypographic;
    private readonly StringFormat _fmtSubtitle;
    private readonly StringFormat _fmtSubtitleBody;
    private readonly SolidBrush _scratchBrush = new(Color.White);
    private readonly Pen _scratchPen = new(Color.White, 1f);

    // 战术夜视仪友好调色板
    private static readonly Color TacGreen = Color.FromArgb(104, 224, 158);
    private static readonly Color TacAmber = Color.FromArgb(242, 184, 75);
    private static readonly Color TacRed = Color.FromArgb(236, 72, 72);
    private static readonly Color TextBright = Color.FromArgb(236, 245, 240);
    private static readonly Color TextDim = Color.FromArgb(174, 192, 183);
    private static readonly Color TextMuted = Color.FromArgb(136, 154, 146);

    public int Width => _width;
    public int Height => _height;
    public IntPtr BufferPtr => _pinned.IsAllocated ? _pinned.AddrOfPinnedObject() : IntPtr.Zero;

    public int SubtitleWidth => _subWidth;
    public int SubtitleHeight => _subHeight;
    public IntPtr SubtitleBufferPtr => _subPinned.IsAllocated ? _subPinned.AddrOfPinnedObject() : IntPtr.Zero;

    public VrHudRenderer()
    {
        _fontSmall = new Font("Microsoft YaHei UI", 13.5f, FontStyle.Regular, GraphicsUnit.Pixel);
        _fontChannelSub = new Font("Microsoft YaHei UI", 15f, FontStyle.Regular, GraphicsUnit.Pixel);
        _fontChannelMain = new Font("Microsoft YaHei UI", 28f, FontStyle.Bold, GraphicsUnit.Pixel);
        _fontBadge = new Font("Microsoft YaHei UI", 14.5f, FontStyle.Bold, GraphicsUnit.Pixel);
        _fontSpeaker = new Font("Microsoft YaHei UI", 16f, FontStyle.Regular, GraphicsUnit.Pixel);
        _fontHintKey = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold, GraphicsUnit.Pixel);
        _fontHintLabel = new Font("Microsoft YaHei UI", 13.5f, FontStyle.Regular, GraphicsUnit.Pixel);
        _fontAvatarName = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold, GraphicsUnit.Pixel);
        _fontAvatarNameCompact = new Font("Microsoft YaHei UI", 11.5f, FontStyle.Bold, GraphicsUnit.Pixel);
        _fontSubtitleTag = new Font("Microsoft YaHei UI", 17f, FontStyle.Bold, GraphicsUnit.Pixel);
        _fontSubtitleName = new Font("Microsoft YaHei UI", 17.5f, FontStyle.Bold, GraphicsUnit.Pixel);
        _fontSubtitleBody = new Font("Microsoft YaHei UI", 18f, FontStyle.Regular, GraphicsUnit.Pixel);
        _fmtNear = new StringFormat(StringFormatFlags.NoWrap)
        {
            Trimming = StringTrimming.EllipsisCharacter,
            Alignment = StringAlignment.Near,
            LineAlignment = StringAlignment.Center,
        };
        _fmtCenter = new StringFormat(StringFormatFlags.NoWrap)
        {
            Trimming = StringTrimming.EllipsisCharacter,
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
        };
        _fmtTypographic = (StringFormat)StringFormat.GenericTypographic.Clone();
        _fmtTypographic.FormatFlags |= StringFormatFlags.NoWrap;
        _fmtSubtitle = (StringFormat)StringFormat.GenericTypographic.Clone();
        _fmtSubtitle.FormatFlags |= StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces;
        _fmtSubtitle.Alignment = StringAlignment.Near;
        _fmtSubtitle.LineAlignment = StringAlignment.Center;
        _fmtSubtitle.Trimming = StringTrimming.None;
        _fmtSubtitleBody = (StringFormat)_fmtSubtitle.Clone();
        _fmtSubtitleBody.Trimming = StringTrimming.EllipsisCharacter;
    }

    private SolidBrush Brush(Color c)
    {
        _scratchBrush.Color = c;
        return _scratchBrush;
    }

    private Pen Pen(Color c, float width = 1f)
    {
        _scratchPen.Color = c;
        _scratchPen.Width = width;
        return _scratchPen;
    }

    private AvatarCacheService ResolveAvatarCache(AvatarCacheService? provided) =>
        provided ?? (_fallbackAvatarCache ??= new AvatarCacheService());

    /// <summary>计算容纳全部发声人或竖向停靠头像所需的画布高度（向上按 64px 桶对齐）。</summary>
    public static int ComputeRequiredHeight(VrHudState state, VrOverlayConfig.HudOverlaySettings cfg, float modeBlend = 1f)
    {
        int baseH = cfg.TextureHeight;
        if (modeBlend <= 0.01f)
            return baseH;

        int count = state.Speakers.Count;
        float spkH = count == 0
            ? 32f
            : count * SpeakerRowH + (count - 1) * SpeakerRowGap + SpeakerBlockPadV;
        float neededF = SpeakersStartY + spkH + PadBottom;

        if (state.AvatarsFeatureEnabled && cfg.ActiveAvatarLayout == "vertical" && state.AvatarList.Count > 0)
        {
            float vertH = PadTop + AvatarSlotManager.MaxSlots * ActiveVertAvatarH + (AvatarSlotManager.MaxSlots - 1) * ActiveVertAvatarGap + PadBottom;
            neededF = MathF.Max(neededF, vertH);
        }

        int needed = (int)MathF.Ceiling(neededF);
        if (needed <= baseH) return baseH;

        int extra = needed - baseH;
        int bucketed = baseH + ((extra + HeightBucketPx - 1) / HeightBucketPx) * HeightBucketPx;
        return Math.Min(bucketed, MaxTextureHeight);
    }

    /// <summary>计算主画布所需宽度：激活态横向停靠头像时自动扩展宽度，其余态保持基础宽度。</summary>
    public static int ComputeRequiredWidth(VrHudState state, VrOverlayConfig.HudOverlaySettings cfg, float modeBlend = 1f)
    {
        int baseW = cfg.TextureWidth;
        if (!state.AvatarsFeatureEnabled || state.AvatarList.Count == 0 || modeBlend <= 0.01f)
            return baseW;

        if (cfg.ActiveAvatarLayout == "vertical")
        {
            int vertW = (int)MathF.Ceiling(PadX + ActiveRadioW + ActiveDockGap + ActiveVertAvatarW + PadX);
            return Math.Max(baseW, vertW);
        }

        // 横向紧凑停靠：电台区(626) + 间距(10) + 3张紧凑卡(76*3 + 6*2 = 240) + 左右留白(28) = 904px
        int horizW = (int)MathF.Ceiling(
            PadX + ActiveRadioW + ActiveDockGap
            + AvatarSlotManager.MaxSlots * ActiveHorizAvatarW
            + (AvatarSlotManager.MaxSlots - 1) * ActiveHorizAvatarGap + PadX);
        return Math.Max(baseW, horizW);
    }

    /// <summary>渲染左上角主 HUD（常驻头像 / 激活完整电台 + 右侧让位头像）。</summary>
    public void Render(VrHudState state, VrOverlayConfig.HudOverlaySettings cfg, float modeBlend = 1f, AvatarCacheService? avatarCache = null)
    {
        float clampedBlend = Math.Clamp(modeBlend, 0f, 1f);
        int targetW = ComputeRequiredWidth(state, cfg, clampedBlend);
        int targetH = ComputeRequiredHeight(state, cfg, clampedBlend);
        int chosenH = targetH;

        // 增高立即生效；回缩留 1.5s 迟滞避免临界人数波动反复重建 D3D11 纹理
        if (_bitmap != null && _width == targetW && targetH < _height)
        {
            long now = Environment.TickCount64;
            if (_shrinkEligibleSinceMs == 0) _shrinkEligibleSinceMs = now;
            if (now - _shrinkEligibleSinceMs < 1500)
                chosenH = _height;
            else
                _shrinkEligibleSinceMs = 0;
        }
        else
        {
            _shrinkEligibleSinceMs = 0;
        }

        EnsureSurface(targetW, chosenH);
        using (var g = Graphics.FromImage(_bitmap!))
        {
            DrawPrimaryScene(g, state, cfg, _width, _height, clampedBlend, ResolveAvatarCache(avatarCache));
        }
        ConvertBgraToRgba(_bitmap!, _rgba, _width, _height);
    }

    /// <summary>渲染中下方 COD 滚动字幕独立表面。</summary>
    public void RenderSubtitles(VrHudState state, VrOverlayConfig.HudOverlaySettings cfg)
    {
        EnsureSubtitleSurface(SubtitleSurfaceWidth, SubtitleSurfaceHeight);
        using (var g = Graphics.FromImage(_subBitmap!))
        {
            DrawSubtitleScene(g, state, cfg, _subWidth, _subHeight);
        }
        ConvertBgraToRgba(_subBitmap!, _subRgba, _subWidth, _subHeight);
    }

    /// <summary>导出单张主 HUD 表面 PNG（兼容旧 --render-hud 调用）。</summary>
    public void RenderToPng(VrHudState state, VrOverlayConfig.HudOverlaySettings cfg, string outputPath, float modeBlend = 1f, AvatarCacheService? avatarCache = null)
    {
        int targetW = ComputeRequiredWidth(state, cfg, modeBlend);
        int targetH = ComputeRequiredHeight(state, cfg, modeBlend);
        EnsureSurface(targetW, targetH);
        using (var g = Graphics.FromImage(_bitmap!))
        {
            DrawPrimaryScene(g, state, cfg, _width, _height, modeBlend, ResolveAvatarCache(avatarCache));
        }
        SaveBitmapPng(_bitmap!, outputPath);
    }

    /// <summary>
    /// 导出 1680×960 模拟 VR 目镜全景验收图：
    /// 同屏合成左上角主 HUD（常驻或激活态 + 头像）与中下方 COD 滚动字幕，并附极淡中心准星十字参考，
    /// 便于离线肉眼校验无重叠、无裁切、不侵入中心准星区。
    /// </summary>
    public void RenderVisorPreviewToPng(
        VrHudState state,
        VrOverlayConfig.HudOverlaySettings cfg,
        bool activeMode,
        string outputPath,
        AvatarCacheService? avatarCache = null)
    {
        float modeBlend = activeMode ? 1f : 0f;
        var cache = ResolveAvatarCache(avatarCache);
        Render(state, cfg, modeBlend, cache);
        RenderSubtitles(state, cfg);

        const int previewW = 1680;
        const int previewH = 960;
        using var canvas = new Bitmap(previewW, previewH, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(canvas))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.FromArgb(255, 13, 18, 21));

            // 模拟夜战目镜微暗背景网格与中心准星参考（确认 HUD 与头像绝不侵入中心准星）
            using (var gridPen = new Pen(Color.FromArgb(22, 120, 170, 155), 1f))
            {
                for (int gx = 0; gx < previewW; gx += 80) g.DrawLine(gridPen, gx, 0, gx, previewH);
                for (int gy = 0; gy < previewH; gy += 80) g.DrawLine(gridPen, 0, gy, previewW, gy);
            }

            float cx = previewW * 0.5f;
            float cy = previewH * 0.5f;
            using (var crossPen = new Pen(Color.FromArgb(90, 236, 184, 75), 1.5f))
            {
                g.DrawEllipse(crossPen, cx - 54f, cy - 54f, 108f, 108f);
                g.DrawLine(crossPen, cx - 18f, cy, cx - 6f, cy);
                g.DrawLine(crossPen, cx + 6f, cy, cx + 18f, cy);
                g.DrawLine(crossPen, cx, cy - 18f, cx, cy - 6f);
                g.DrawLine(crossPen, cx, cy + 6f, cx, cy + 18f);
            }
            DrawTextCentered(g, "CENTER CROSSHAIR SAFE ZONE", _fontSmall, Color.FromArgb(95, 242, 184, 75),
                new RectangleF(cx - 140f, cy + 58f, 280f, 20f));

            // 缩放比例：将 768px 映射为左侧 ~640px 视口宽度（确保激活态横向停靠头像右边界仍位于中心准星左侧！）
            float scale = activeMode && cfg.ActiveAvatarLayout == "horizontal" ? 0.80f : 0.86f;
            float primaryW = _width * scale;
            float primaryH = _height * scale;
            if (_bitmap != null)
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(_bitmap, new RectangleF(32f, 28f, primaryW, primaryH));
            }

            // 中下方 COD 滚动字幕区
            if (_subBitmap != null && state.SubtitlesFeatureEnabled && state.SubtitleList.Count > 0)
            {
                float subW = Math.Min(previewW - 80f, _subWidth * 1.02f);
                float subH = _subHeight * 1.02f;
                float subX = (previewW - subW) * 0.5f;
                float subY = previewH - subH - 26f;
                g.DrawImage(_subBitmap, new RectangleF(subX, subY, subW, subH));
            }

            // 右上角预览模式标识
            string modeLabel = activeMode
                ? $"VR VISOR PREVIEW // ACTIVE MODE ({cfg.ActiveAvatarLayout.ToUpperInvariant()})"
                : "VR VISOR PREVIEW // AMBIENT MODE (COMBAT IDLE)";
            DrawText(g, modeLabel, _fontBadge, Color.FromArgb(170, TacGreen),
                new RectangleF(previewW - 460f, 18f, 430f, 24f));
        }

        SaveBitmapPng(canvas, outputPath);
    }

    private static void SaveBitmapPng(Bitmap bmp, string outputPath)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        bmp.Save(outputPath, ImageFormat.Png);
    }

    private void EnsureSurface(int width, int height)
    {
        if (_bitmap != null && _width == width && _height == height) return;
        ReleasePrimarySurface();
        _width = width;
        _height = height;
        _bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        _rgba = new byte[width * height * 4];
        _pinned = GCHandle.Alloc(_rgba, GCHandleType.Pinned);
    }

    private void EnsureSubtitleSurface(int width, int height)
    {
        if (_subBitmap != null && _subWidth == width && _subHeight == height) return;
        ReleaseSubtitleSurface();
        _subWidth = width;
        _subHeight = height;
        _subBitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        _subRgba = new byte[width * height * 4];
        _subPinned = GCHandle.Alloc(_subRgba, GCHandleType.Pinned);
    }

    private void DrawPrimaryScene(
        Graphics g,
        VrHudState s,
        VrOverlayConfig.HudOverlaySettings cfg,
        int w,
        int h,
        float modeBlend,
        AvatarCacheService avatarCache)
    {
        g.CompositingMode = CompositingMode.SourceCopy;
        g.Clear(Color.Transparent);
        g.CompositingMode = CompositingMode.SourceOver;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

        float t = SmoothStep(modeBlend);
        int baseBackdropAlpha = (int)Math.Clamp(MathF.Round(cfg.PanelBackdropAlpha * 255f), 0f, 245f);
        bool hasAvatars = s.AvatarsFeatureEnabled && s.AvatarList.Count > 0;
        float radioW = hasAvatars ? ActiveRadioW : (w - PadX * 2f);

        // ══════════════════════════════════════════════════════════════════
        // 激活态完整电台 HUD（仅在 modeBlend > 0.01 时淡入绘制）
        // ══════════════════════════════════════════════════════════════════
        if (t > 0.01f)
        {
            int radioBackdropA = (int)MathF.Round(baseBackdropAlpha * t);

            var chanRect = new RectangleF(PadX, PadTop, radioW, ChannelBlockH);
            Color rawAccent = s.EmergencyMuted ? TacRed
                : s.Transmitting ? TacRed
                : s.TxConnecting || s.IsTemporaryBorrow ? TacAmber
                : s.Connected ? TacGreen : TextMuted;
            Color frameAccent = WithAlpha(rawAccent, t);

            DrawTacticalBlock(g, chanRect, radioBackdropA, frameAccent, cornerSize: 12f);
            DrawChannelModule(g, s, chanRect, t);

            var hintRect = new RectangleF(PadX, chanRect.Bottom + BlockGap, radioW, HintBlockH);
            DrawHintsModule(g, s, cfg, hintRect, radioBackdropA, t);

            float spkY = hintRect.Bottom + BlockGap;
            float spkAvailH = Math.Max(48f, h - PadBottom - spkY);
            DrawSpeakersModule(g, s, new RectangleF(PadX, spkY, radioW, spkAvailH), radioBackdropA, t);
        }

        // ══════════════════════════════════════════════════════════════════
        // 抢占式头像区（最多 3 个）：
        // - 常驻态（t=0）：左上角从左往右排列，无人说话完全隐藏
        // - 激活态（t=1）：平滑让位停靠在电台 HUD 右侧、顶部对齐（支持横向/竖向）
        // ══════════════════════════════════════════════════════════════════
        if (hasAvatars)
        {
            bool verticalDock = cfg.ActiveAvatarLayout == "vertical";
            float dockX = PadX + radioW + ActiveDockGap;
            var cards = s.AvatarList;

            for (int i = 0; i < cards.Count; i++)
            {
                var card = cards[i];
                if (card.Alpha <= 0.01f) continue;

                float ambX = PadX + card.VisualSlotPos * (AmbientAvatarW + AmbientAvatarGap);
                float ambY = PadTop;

                float actW = verticalDock ? ActiveVertAvatarW : ActiveHorizAvatarW;
                float actH = verticalDock ? ActiveVertAvatarH : ActiveHorizAvatarH;
                float actX = verticalDock
                    ? dockX
                    : dockX + card.VisualSlotPos * (ActiveHorizAvatarW + ActiveHorizAvatarGap);
                float actY = verticalDock
                    ? PadTop + card.VisualSlotPos * (ActiveVertAvatarH + ActiveVertAvatarGap)
                    : PadTop;

                float cx = Lerp(ambX, actX, t);
                float cy = Lerp(ambY, actY, t);
                float cw = Lerp(AmbientAvatarW, actW, t);
                float ch = Lerp(AmbientAvatarH, actH, t);

                DrawAvatarCard(g, new RectangleF(cx, cy, cw, ch), card, baseBackdropAlpha, compact: t > 0.5f, avatarCache);
            }
        }
    }

    private void DrawAvatarCard(
        Graphics g,
        RectangleF rect,
        VrHudAvatarCard card,
        int baseBackdropAlpha,
        bool compact,
        AvatarCacheService avatarCache)
    {
        float alpha = Math.Clamp(card.Alpha, 0f, 1f);
        int bgA = (int)Math.Clamp(MathF.Round(baseBackdropAlpha * alpha * 0.96f), 0f, 245f);
        Color borderColor = WithAlpha(card.ChannelColor, alpha * (card.IsSpeaking ? 0.95f : 0.62f));

        // 暗黑战术半透明衬底
        g.FillRectangle(Brush(Color.FromArgb(bgA, 10, 15, 13)), rect);

        // 频道标识色细边框 + 四角战术角标
        g.DrawRectangle(Pen(WithAlpha(card.ChannelColor, alpha * 0.45f), 1f), rect.X, rect.Y, rect.Width, rect.Height);
        float c = compact ? 6f : 8f;
        var cornerPen = Pen(borderColor, compact ? 1.6f : 2f);
        float x0 = rect.X, y0 = rect.Y, x1 = rect.Right, y1 = rect.Bottom;
        g.DrawLine(cornerPen, x0, y0, x0 + c, y0); g.DrawLine(cornerPen, x0, y0, x0, y0 + c);
        g.DrawLine(cornerPen, x1, y0, x1 - c, y0); g.DrawLine(cornerPen, x1, y0, x1, y0 + c);
        g.DrawLine(cornerPen, x0, y1, x0 + c, y1); g.DrawLine(cornerPen, x0, y1, x0, y1 - c);
        g.DrawLine(cornerPen, x1, y1, x1 - c, y1); g.DrawLine(cornerPen, x1, y1, x1, y1 - c);

        // 方形战术头像区域（居中偏上）
        float pad = compact ? 5f : 7f;
        float rmsBarH = compact ? 3.5f : 4f;
        float nameH = compact ? 18f : 22f;
        float maxImgSide = MathF.Min(rect.Width - pad * 2f, rect.Height - pad * 2f - nameH - rmsBarH - 2f);
        float imgSide = MathF.Max(24f, maxImgSide);
        float imgX = rect.X + (rect.Width - imgSide) * 0.5f;
        float imgY = rect.Y + pad;
        var imgRect = new RectangleF(imgX, imgY, imgSide, imgSide);

        avatarCache.DrawAvatar(g, imgRect, card.AvatarHash, card.Callsign, card.ChannelColor, alpha);

        // 极淡水平扫描线质感（增强战术 HUD 目镜沉浸感）
        var scanPen = Pen(Color.FromArgb((int)MathF.Round(38 * alpha), 0, 8, 6), 1f);
        for (float sy = imgRect.Top + 2f; sy < imgRect.Bottom; sy += 3f)
            g.DrawLine(scanPen, imgRect.Left, sy, imgRect.Right, sy);

        // 头像内框微弱高光边
        g.DrawRectangle(Pen(WithAlpha(card.ChannelColor, alpha * 0.72f), 1f),
            imgRect.X, imgRect.Y, imgRect.Width, imgRect.Height);

        // 左上角极小实时发声频道色标点
        if (card.IsSpeaking)
        {
            float dot = compact ? 5f : 6f;
            g.FillRectangle(Brush(WithAlpha(card.ChannelColor, alpha)), imgRect.X + 3f, imgRect.Y + 3f, dot, dot);
        }

        // 底部呼号
        float nameY = imgRect.Bottom + 2f;
        var nameRect = new RectangleF(rect.X + 3f, nameY, rect.Width - 6f, nameH);
        Color nameCol = WithAlpha(card.IsSpeaking ? TextBright : TextDim, alpha);
        DrawTextCentered(g, card.Callsign, compact ? _fontAvatarNameCompact : _fontAvatarName, nameCol, nameRect);

        // 底部极细实时 RMS 音量条（分辨 3 人中此刻谁在发声）
        var rmsTrack = new RectangleF(rect.X + 3f, rect.Bottom - rmsBarH - 2f, rect.Width - 6f, rmsBarH);
        g.FillRectangle(Brush(Color.FromArgb((int)MathF.Round(75 * alpha), 255, 255, 255)), rmsTrack);
        float rms = Math.Clamp(card.RmsLevel, 0f, 1f);
        if (rms > 0.01f)
        {
            float fillW = MathF.Max(3f, rmsTrack.Width * rms);
            int r = (int)(card.ChannelColor.R + (255 - card.ChannelColor.R) * rms * 0.35f);
            int gr = (int)(card.ChannelColor.G + (255 - card.ChannelColor.G) * rms * 0.35f);
            int b = (int)(card.ChannelColor.B + (255 - card.ChannelColor.B) * rms * 0.35f);
            g.FillRectangle(Brush(Color.FromArgb((int)MathF.Round(240 * alpha), r, gr, b)),
                rmsTrack.X, rmsTrack.Y, fillW, rmsTrack.Height);
        }
    }

    private void DrawSubtitleScene(Graphics g, VrHudState s, VrOverlayConfig.HudOverlaySettings cfg, int w, int h)
    {
        g.CompositingMode = CompositingMode.SourceCopy;
        g.Clear(Color.Transparent);
        g.CompositingMode = CompositingMode.SourceOver;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

        if (!s.SubtitlesFeatureEnabled || s.SubtitleList.Count == 0) return;

        var lines = s.SubtitleList;
        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            float y = SubtitleTopMargin + line.VisualRowIndex * SubtitleRowStep;
            if (y < -SubtitleRowStep || y > h) continue;

            // 上下边界软裁切淡出，让滚出/滚入无生硬切边
            float edgeAlpha = 1f;
            if (y < 14f) edgeAlpha = Math.Clamp((y + 12f) / 26f, 0f, 1f);
            else if (y > h - 36f) edgeAlpha = Math.Clamp((h - y) / 36f, 0f, 1f);

            float alpha = Math.Clamp(line.Alpha * edgeAlpha, 0f, 1f);
            if (alpha <= 0.02f) continue;

            string tagPart = "[" + Truncate(line.ChannelName, 8) + "] ";
            string namePart = Truncate(line.SenderName, 14) + "：";
            string bodyPart = line.Text;

            float tagW = MathF.Ceiling(g.MeasureString(tagPart, _fontSubtitleTag, 1600, _fmtSubtitle).Width) + 2f;
            float nameW = MathF.Ceiling(g.MeasureString(namePart, _fontSubtitleName, 1600, _fmtSubtitle).Width) + 2f;
            float maxBodyW = MathF.Max(160f, w - 44f - tagW - nameW);
            float rawBodyW = MathF.Ceiling(g.MeasureString(bodyPart, _fontSubtitleBody, 1600, _fmtSubtitle).Width) + 4f;
            float bodyW = MathF.Min(rawBodyW, maxBodyW);

            float totalTextW = tagW + nameW + bodyW;
            float padH = 14f;
            float pillW = MathF.Min(w - 16f, totalTextW + padH * 2f);
            float pillH = 32f;
            float pillX = (w - pillW) * 0.5f;
            var pillRect = new RectangleF(pillX, y, pillW, pillH);

            // 去大边框：仅绘制紧贴文字宽度的极淡半透明局部底条 + 左侧 3px 频道色细标
            int pillBgA = (int)Math.Clamp(MathF.Round(118f * alpha), 0f, 160f);
            g.FillRectangle(Brush(Color.FromArgb(pillBgA, 6, 10, 9)), pillRect);
            g.FillRectangle(Brush(WithAlpha(line.ChannelColor, alpha * 0.92f)), pillRect.X, pillRect.Y + 4f, 3f, pillRect.Height - 8f);

            float tx = pillRect.X + padH;
            DrawOutlinedText(g, tagPart, _fontSubtitleTag, WithAlpha(line.ChannelColor, alpha), alpha,
                new RectangleF(tx, pillRect.Y, tagW + 2f, pillRect.Height), _fmtSubtitle);
            tx += tagW;

            DrawOutlinedText(g, namePart, _fontSubtitleName, WithAlpha(TextBright, alpha), alpha,
                new RectangleF(tx, pillRect.Y, nameW + 2f, pillRect.Height), _fmtSubtitle);
            tx += nameW;

            Color bodyColor = line.IsFinal
                ? Color.FromArgb((int)MathF.Round(250 * alpha), 248, 252, 250)
                : Color.FromArgb((int)MathF.Round(240 * alpha), 226, 244, 236);
            DrawOutlinedText(g, bodyPart, _fontSubtitleBody, bodyColor, alpha,
                new RectangleF(tx, pillRect.Y, MathF.Max(40f, pillRect.Right - padH - tx + 2f), pillRect.Height), _fmtSubtitleBody);
        }
    }

    private void DrawOutlinedText(Graphics g, string text, Font font, Color fg, float alpha, RectangleF bounds, StringFormat fmt)
    {
        if (bounds.Width <= 2f || bounds.Height <= 2f) return;
        Color outline = Color.FromArgb((int)Math.Clamp(MathF.Round(215f * alpha), 0f, 235f), 0, 0, 0);
        var ob = Brush(outline);
        g.DrawString(text, font, ob, new RectangleF(bounds.X - 1f, bounds.Y, bounds.Width, bounds.Height), fmt);
        g.DrawString(text, font, ob, new RectangleF(bounds.X + 1f, bounds.Y, bounds.Width, bounds.Height), fmt);
        g.DrawString(text, font, ob, new RectangleF(bounds.X, bounds.Y - 1f, bounds.Width, bounds.Height), fmt);
        g.DrawString(text, font, ob, new RectangleF(bounds.X, bounds.Y + 1.2f, bounds.Width, bounds.Height), fmt);
        g.DrawString(text, font, Brush(fg), bounds, fmt);
    }

    private void DrawChannelModule(Graphics g, VrHudState s, RectangleF rect, float alphaScale)
    {
        float x = rect.X + 18f;
        float w = rect.Width - 36f;

        string statusTag = !s.Connected ? "VTR // OFFLINE"
            : s.EmergencyMuted ? "VTR // EMERGENCY MUTE"
            : s.TxConnecting ? (s.IsTemporaryBorrow ? "VTR // TEMP CONNECTING" : "VTR // CONNECTING")
            : s.SafeOff ? "VTR // SAFE-OFF"
            : s.IsTemporaryBorrow ? "VTR // TEMP OVERRIDE"
            : s.OpenMic && s.Transmitting ? "VTR // OPEN MIC · 自由麦常开"
            : s.Transmitting ? "VTR // TRANSMITTING"
            : s.OpenMic ? "VTR // OPEN MIC"
            : "VTR // COMMS STANDBY";
        Color statusColor = WithAlpha(!s.Connected ? TextMuted
            : s.EmergencyMuted || s.Transmitting ? TacRed
            : s.OpenMic || s.TxConnecting || s.IsTemporaryBorrow ? TacAmber : Color.FromArgb(180, TacGreen), alphaScale);
        DrawText(g, statusTag, _fontSmall, statusColor, new RectangleF(x, rect.Y + 7f, w * 0.78f, 18f));

        string prevText = string.IsNullOrEmpty(s.PrevChannelName) ? "▲  —" : "▲  " + s.PrevChannelName;
        DrawText(g, prevText, _fontChannelSub, WithAlpha(TextMuted, alphaScale), new RectangleF(x + 12f, rect.Y + 26f, w - 120f, 22f));

        float mainY = rect.Y + 50f;
        float mainH = 40f;
        Color barColor = WithAlpha(s.Transmitting ? TacRed : s.TxConnecting ? TacAmber : s.CurrentChannelColor, alphaScale);
        g.FillRectangle(Brush(barColor), x, mainY + 4f, 4.5f, mainH - 8f);

        bool wideOpenMicBadge = s.OpenMic && !s.EmergencyMuted && !s.IsTemporaryBorrow;
        float badgeW = wideOpenMicBadge ? 124f : 82f;
        float badgeReserve = badgeW + 14f;
        string currentTitle = string.IsNullOrEmpty(s.CurrentChannelName) ? "无发射目标" : s.CurrentChannelName;
        Color titleColor = WithAlpha(!s.Connected ? TextDim
            : s.Transmitting ? Color.FromArgb(255, 248, 248)
            : s.TxConnecting ? TacAmber
            : TextBright, alphaScale);
        DrawText(g, currentTitle, _fontChannelMain, titleColor, new RectangleF(x + 14f, mainY, w - badgeReserve - 16f, mainH));

        float badgeX = rect.Right - 18f - badgeW;
        float badgeY = mainY + 6f;
        var badgeRect = new RectangleF(badgeX, badgeY, badgeW, 28f);
        if (s.EmergencyMuted)
        {
            DrawBadge(g, badgeRect, "MUTE", WithAlpha(TacRed, alphaScale), filled: true, alphaScale);
        }
        else if (s.TxConnecting)
        {
            DrawBadge(g, badgeRect, wideOpenMicBadge ? "自由麦·连" : "连接中", WithAlpha(TacAmber, alphaScale), filled: true, alphaScale);
        }
        else if (s.Transmitting)
        {
            if (s.IsTemporaryBorrow)
                DrawBadge(g, badgeRect, "TX·临", WithAlpha(TacRed, alphaScale), filled: true, alphaScale);
            else if (s.OpenMic)
            {
                g.FillRectangle(Brush(WithAlpha(TacRed, alphaScale)), badgeRect);
                g.DrawRectangle(Pen(WithAlpha(TacAmber, alphaScale), 2f), badgeRect.X, badgeRect.Y, badgeRect.Width, badgeRect.Height);
                DrawTextCentered(g, "TX · 自由麦", _fontBadge, WithAlpha(Color.White, alphaScale), badgeRect);
            }
            else
                DrawBadge(g, badgeRect, "● TX", WithAlpha(TacRed, alphaScale), filled: true, alphaScale);
        }
        else if (s.IsTemporaryBorrow)
        {
            DrawBadge(g, badgeRect, "TMP", WithAlpha(TacAmber, alphaScale), filled: false, alphaScale);
        }
        else if (s.OpenMic)
        {
            DrawBadge(g, badgeRect, "自由麦", WithAlpha(TacAmber, alphaScale), filled: true, alphaScale);
        }
        else if (s.Connected && !string.IsNullOrEmpty(s.CurrentChannelId))
        {
            DrawBadge(g, badgeRect, s.CurrentIsBroadcast ? "BCST" : "RX",
                WithAlpha(s.CurrentIsBroadcast ? TacAmber : Color.FromArgb(160, TacGreen), alphaScale), filled: false, alphaScale);
        }

        string nextText = string.IsNullOrEmpty(s.NextChannelName) ? "▼  —" : "▼  " + s.NextChannelName;
        DrawText(g, nextText, _fontChannelSub, WithAlpha(TextMuted, alphaScale), new RectangleF(x + 12f, rect.Y + 92f, w - 120f, 22f));

        g.DrawLine(Pen(Color.FromArgb((int)(55 * alphaScale), 160, 195, 175), 1f), x, rect.Y + 118f, rect.Right - 18f, rect.Y + 118f);

        DrawListeningStrip(g, s.ListeningChannels, new RectangleF(x, rect.Y + 123f, w, 24f), alphaScale);
    }

    private void DrawListeningStrip(Graphics g, IReadOnlyList<VrHudChannelChip> channels, RectangleF area, float alphaScale)
    {
        if (channels.Count == 0)
        {
            DrawText(g, "监听频道：无", _fontSmall, WithAlpha(TextMuted, alphaScale), area);
            return;
        }

        float cx = area.X;
        float maxRight = area.Right;
        int shown = 0;

        for (int i = 0; i < channels.Count; i++)
        {
            var ch = channels[i];
            string label = ch.IsBroadcast ? "[广]" + ch.Name : ch.Name;
            if (label.Length > 8) label = label[..7] + "…";

            float textW = MeasureWidth(g, label, _fontSmall);
            float chipW = textW + 22f;

            int remaining = channels.Count - i;
            float reserve = remaining > 1 ? 38f : 0f;
            if (cx + chipW + reserve > maxRight && shown > 0)
            {
                DrawText(g, $"+{remaining}", _fontSmall, WithAlpha(TextDim, alphaScale), new RectangleF(cx + 2f, area.Y, maxRight - cx, area.Height));
                break;
            }

            var chipRect = new RectangleF(cx, area.Y + 1f, Math.Min(chipW, maxRight - cx), area.Height - 2f);
            Color fill = ch.IsTransmit
                ? Color.FromArgb((int)(55 * alphaScale), ch.AccentColor.R, ch.AccentColor.G, ch.AccentColor.B)
                : Color.FromArgb((int)(26 * alphaScale), 255, 255, 255);
            g.FillRectangle(Brush(fill), chipRect);

            if (ch.IsTransmit)
            {
                g.DrawRectangle(Pen(Color.FromArgb((int)(190 * alphaScale), ch.AccentColor), 1f), chipRect.X, chipRect.Y, chipRect.Width, chipRect.Height);
            }

            g.FillRectangle(Brush(WithAlpha(ch.AccentColor, alphaScale)), chipRect.X + 5f, chipRect.Y + 6f, 4f, chipRect.Height - 12f);

            DrawText(g, label, _fontSmall, WithAlpha(ch.IsTransmit ? TextBright : TextDim, alphaScale),
                new RectangleF(chipRect.X + 12f, chipRect.Y, chipRect.Width - 14f, chipRect.Height));

            cx += chipRect.Width + 7f;
            shown++;
        }
    }

    private void DrawSpeakersModule(Graphics g, VrHudState s, RectangleF area, int backdropAlpha, float alphaScale)
    {
        if (s.Speakers.Count == 0)
        {
            var idleRect = new RectangleF(area.X, area.Y, Math.Min(230f, area.Width * 0.42f), 32f);
            DrawTacticalBlock(g, idleRect, (int)(backdropAlpha * 0.55f), WithAlpha(Color.FromArgb(110, TacGreen), alphaScale), cornerSize: 7f);
            DrawText(g, "RX  ·  静默待机", _fontSmall, WithAlpha(TextMuted, alphaScale), new RectangleF(idleRect.X + 14f, idleRect.Y, idleRect.Width - 20f, idleRect.Height));
            return;
        }

        int maxRows = Math.Max(1, (int)((area.Height - SpeakerBlockPadV + SpeakerRowGap) / (SpeakerRowH + SpeakerRowGap)));
        int count = Math.Min(s.Speakers.Count, maxRows);
        float blockH = count * SpeakerRowH + (count - 1) * SpeakerRowGap + SpeakerBlockPadV;
        var blockRect = new RectangleF(area.X, area.Y, area.Width, Math.Min(blockH, area.Height));

        DrawTacticalBlock(g, blockRect, backdropAlpha, WithAlpha(Color.FromArgb(180, TacGreen), alphaScale), cornerSize: 10f);

        float y = blockRect.Y + 7f;
        float x = blockRect.X + 14f;
        float w = blockRect.Width - 28f;

        for (int i = 0; i < count; i++)
        {
            var sp = s.Speakers[i];
            float alphaFactor = Math.Clamp(sp.TailAlpha * alphaScale, 0f, 1f);
            int a255 = (int)MathF.Round(alphaFactor * 255f);
            if (a255 <= 2) continue;

            var rowRect = new RectangleF(x, y, w, SpeakerRowH);
            Color accent = Color.FromArgb(a255, sp.ChannelColor.R, sp.ChannelColor.G, sp.ChannelColor.B);

            g.FillRectangle(Brush(Color.FromArgb((int)(34 * alphaFactor), sp.ChannelColor.R, sp.ChannelColor.G, sp.ChannelColor.B)), rowRect);
            g.FillRectangle(Brush(accent), rowRect.X, rowRect.Y + 4f, 3.5f, rowRect.Height - 8f);

            string chTag = "[" + Truncate(sp.ChannelName, 6) + "]";
            float tagW = Math.Clamp(MeasureWidth(g, chTag, _fontSmall) + 10f, 64f, 126f);
            DrawText(g, chTag, _fontSmall, accent, new RectangleF(rowRect.X + 10f, rowRect.Y, tagW, rowRect.Height));

            float waveW = 110f;
            float nameX = rowRect.X + 10f + tagW + 4f;
            float nameW = Math.Max(60f, rowRect.Right - waveW - 12f - nameX);
            Color nameColor = sp.IsTail
                ? Color.FromArgb(a255, TextDim.R, TextDim.G, TextDim.B)
                : Color.FromArgb(a255, TextBright.R, TextBright.G, TextBright.B);
            string displayName = sp.IsSelf
                ? sp.Callsign + (s.OpenMic && !s.IsTemporaryBorrow ? " [TX · 自由麦]" : " [TX]")
                : sp.Callsign;
            DrawText(g, displayName, _fontSpeaker, nameColor, new RectangleF(nameX, rowRect.Y, nameW, rowRect.Height));

            var waveRect = new RectangleF(rowRect.Right - waveW - 4f, rowRect.Y + 5f, waveW, rowRect.Height - 10f);
            DrawWaveformBars(g, waveRect, sp.WaveformBars, accent, alphaFactor, sp.IsTail);

            y += SpeakerRowH + SpeakerRowGap;
        }
    }

    private void DrawWaveformBars(Graphics g, RectangleF area, float[] bars, Color accent, float alphaFactor, bool isTail)
    {
        int n = bars.Length > 0 ? bars.Length : VoiceActivityTracker.WaveformBars;
        float gap = 4f;
        float barW = Math.Max(4f, (area.Width - gap * (n - 1)) / n);
        float centerY = area.Y + area.Height * 0.5f;

        g.DrawLine(Pen(Color.FromArgb((int)(70 * alphaFactor), accent.R, accent.G, accent.B), 1f), area.X, centerY, area.Right, centerY);

        for (int i = 0; i < n; i++)
        {
            float v = i < bars.Length ? Math.Clamp(bars[i], 0f, 1f) : 0f;
            float bh = isTail ? 2.5f : Math.Max(3f, v * area.Height);
            float bx = area.X + i * (barW + gap);
            float by = centerY - bh * 0.5f;

            int r = (int)(accent.R + (255 - accent.R) * v * 0.30f);
            int gr = (int)(accent.G + (255 - accent.G) * v * 0.30f);
            int b = (int)(accent.B + (255 - accent.B) * v * 0.30f);
            int a = (int)Math.Clamp(alphaFactor * (isTail ? 120f : 170f + v * 85f), 0f, 255f);

            g.FillRectangle(Brush(Color.FromArgb(a, r, gr, b)), bx, by, barW, bh);
        }
    }

    private void DrawHintsModule(Graphics g, VrHudState s, VrOverlayConfig.HudOverlaySettings cfg, RectangleF rect, int backdropAlpha, float alphaScale)
    {
        float idleAlpha = cfg.HintIdleAlpha;
        float boost = Math.Clamp(s.HintHighlightProgress, 0f, 1f);
        float effectiveAlpha = (idleAlpha + (1f - idleAlpha) * boost) * alphaScale;

        int bgA = (int)MathF.Round(backdropAlpha * (0.62f + 0.38f * boost));
        Color cornerColor = boost > 0.05f
            ? Color.FromArgb((int)((120 + 135 * boost) * alphaScale), TacAmber.R, TacAmber.G, TacAmber.B)
            : Color.FromArgb((int)(90 * effectiveAlpha), TacGreen.R, TacGreen.G, TacGreen.B);

        DrawTacticalBlock(g, rect, bgA, cornerColor, cornerSize: 7f);

        float cx = rect.X + 12f;
        float maxRight = rect.Right - 12f;
        int baseTextA = (int)MathF.Round(effectiveAlpha * 255f);
        float itemGap = s.Hints.Count >= 5 ? 6f : 10f;

        foreach (var item in s.Hints)
        {
            bool active = item.Highlighted && boost > 0.05f;
            int itemA = active ? (int)MathF.Round(255f * alphaScale) : baseTextA;
            string keyChip = item.KeysText;
            float keyW = MeasureWidth(g, keyChip, _fontHintKey) + 12f;
            float labelW = MeasureWidth(g, item.ActionLabel, _fontHintLabel) + 10f;
            float totalW = keyW + labelW + itemGap;

            if (cx + keyW + 20f > maxRight) break;

            var keyRect = new RectangleF(cx, rect.Y + 8f, keyW, rect.Height - 16f);
            Color keyBg = active
                ? Color.FromArgb((int)(220 * alphaScale), TacAmber.R, TacAmber.G, TacAmber.B)
                : Color.FromArgb((int)(55 * effectiveAlpha), 140, 210, 175);
            Color keyBorder = active
                ? WithAlpha(TacAmber, alphaScale)
                : Color.FromArgb((int)(145 * effectiveAlpha), TacGreen.R, TacGreen.G, TacGreen.B);
            Color keyFg = active
                ? Color.FromArgb((int)(255 * alphaScale), 16, 20, 18)
                : Color.FromArgb(itemA, TacGreen.R, TacGreen.G, TacGreen.B);

            g.FillRectangle(Brush(keyBg), keyRect);
            g.DrawRectangle(Pen(keyBorder, 1f), keyRect.X, keyRect.Y, keyRect.Width, keyRect.Height);

            DrawTextCentered(g, keyChip, _fontHintKey, keyFg, keyRect);

            Color lblColor = active
                ? Color.FromArgb((int)(255 * alphaScale), 250, 232, 188)
                : Color.FromArgb(itemA, TextBright.R, TextBright.G, TextBright.B);
            DrawText(g, item.ActionLabel, _fontHintLabel, lblColor,
                new RectangleF(keyRect.Right + 4f, rect.Y, Math.Min(labelW, maxRight - keyRect.Right - 4f), rect.Height));

            cx += totalW;
        }
    }

    private void DrawTacticalBlock(Graphics g, RectangleF rect, int backdropAlpha, Color cornerAccent, float cornerSize)
    {
        g.FillRectangle(Brush(Color.FromArgb(Math.Clamp(backdropAlpha, 0, 255), 10, 15, 13)), rect);

        g.DrawLine(Pen(Color.FromArgb(Math.Min(65, (int)cornerAccent.A), cornerAccent.R, cornerAccent.G, cornerAccent.B), 1f),
            rect.X + cornerSize, rect.Y, rect.Right - cornerSize, rect.Y);

        var pen = Pen(cornerAccent, 2f);
        float x0 = rect.X, y0 = rect.Y, x1 = rect.Right, y1 = rect.Bottom, c = cornerSize;
        g.DrawLine(pen, x0, y0, x0 + c, y0); g.DrawLine(pen, x0, y0, x0, y0 + c);
        g.DrawLine(pen, x1, y0, x1 - c, y0); g.DrawLine(pen, x1, y0, x1, y0 + c);
        g.DrawLine(pen, x0, y1, x0 + c, y1); g.DrawLine(pen, x0, y1, x0, y1 - c);
        g.DrawLine(pen, x1, y1, x1 - c, y1); g.DrawLine(pen, x1, y1, x1, y1 - c);
    }

    private void DrawBadge(Graphics g, RectangleF rect, string text, Color color, bool filled, float alphaScale)
    {
        if (filled)
        {
            g.FillRectangle(Brush(color), rect);
            DrawTextCentered(g, text, _fontBadge, Color.FromArgb((int)(255 * alphaScale), 18, 18, 18), rect);
        }
        else
        {
            g.FillRectangle(Brush(Color.FromArgb((int)(40 * alphaScale), color.R, color.G, color.B)), rect);
            g.DrawRectangle(Pen(color, 1.5f), rect.X, rect.Y, rect.Width, rect.Height);
            DrawTextCentered(g, text, _fontBadge, color, rect);
        }
    }

    private void DrawText(Graphics g, string text, Font font, Color color, RectangleF bounds)
    {
        if (bounds.Width <= 2f || bounds.Height <= 2f) return;
        g.DrawString(text, font, Brush(color), bounds, _fmtNear);
    }

    private void DrawTextCentered(Graphics g, string text, Font font, Color color, RectangleF bounds)
    {
        g.DrawString(text, font, Brush(color), bounds, _fmtCenter);
    }

    private float MeasureWidth(Graphics g, string text, Font font) =>
        g.MeasureString(text, font, 1600, _fmtTypographic).Width;

    private static string Truncate(string s, int maxChars) =>
        s.Length <= maxChars ? s : s[..Math.Max(1, maxChars - 1)] + "…";

    private static float SmoothStep(float x)
    {
        float t = Math.Clamp(x, 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;

    private static Color WithAlpha(Color c, float scale) =>
        Color.FromArgb((int)Math.Clamp(MathF.Round(c.A * Math.Clamp(scale, 0f, 1f)), 0f, 255f), c.R, c.G, c.B);

    private static unsafe void ConvertBgraToRgba(Bitmap bitmap, byte[] rgba, int width, int height)
    {
        var rect = new Rectangle(0, 0, width, height);
        var data = bitmap.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            int srcStride = data.Stride;
            int dstStride = width * 4;
            byte* srcBase = (byte*)data.Scan0;

            fixed (byte* dstBase = rgba)
            {
                for (int y = 0; y < height; y++)
                {
                    byte* s = srcBase + y * srcStride;
                    byte* d = dstBase + y * dstStride;
                    for (int x = 0; x < width; x++)
                    {
                        d[0] = s[2];
                        d[1] = s[1];
                        d[2] = s[0];
                        d[3] = s[3];
                        s += 4;
                        d += 4;
                    }
                }
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    private void ReleasePrimarySurface()
    {
        if (_pinned.IsAllocated) _pinned.Free();
        _bitmap?.Dispose();
        _bitmap = null;
        _rgba = [];
        _width = _height = 0;
    }

    private void ReleaseSubtitleSurface()
    {
        if (_subPinned.IsAllocated) _subPinned.Free();
        _subBitmap?.Dispose();
        _subBitmap = null;
        _subRgba = [];
        _subWidth = _subHeight = 0;
    }

    public void Dispose()
    {
        ReleasePrimarySurface();
        ReleaseSubtitleSurface();
        _fallbackAvatarCache?.Dispose();
        _fallbackAvatarCache = null;
        _fontSmall.Dispose();
        _fontChannelSub.Dispose();
        _fontChannelMain.Dispose();
        _fontBadge.Dispose();
        _fontSpeaker.Dispose();
        _fontHintKey.Dispose();
        _fontHintLabel.Dispose();
        _fontAvatarName.Dispose();
        _fontAvatarNameCompact.Dispose();
        _fontSubtitleTag.Dispose();
        _fontSubtitleName.Dispose();
        _fontSubtitleBody.Dispose();
        _fmtNear.Dispose();
        _fmtCenter.Dispose();
        _fmtTypographic.Dispose();
        _fmtSubtitle.Dispose();
        _fmtSubtitleBody.Dispose();
        _scratchBrush.Dispose();
        _scratchPen.Dispose();
    }
}
