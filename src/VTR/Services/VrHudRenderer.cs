using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using VTR.Config;

namespace VTR.Services;

/// <summary>
/// 头显战术 HUD（handle_comms）轻量离屏 GDI+ 渲染器。
/// 风格：去大边框、全透明底色、局部深黑半透明衬底 + 细微战术取景框角标 + 战术绿/琥珀黄高亮，
/// 输出紧凑 RGBA 字节缓冲供 OpenVR SetOverlayRaw 直接提交（复用的固定缓冲，避免每帧大数组 GC）。
/// </summary>
public sealed class VrHudRenderer : IDisposable
{
    private Bitmap? _bitmap;
    private byte[] _rgba = [];
    private GCHandle _pinned;
    private int _width;
    private int _height;
    private long _shrinkEligibleSinceMs;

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

    private readonly Font _fontSmall;
    private readonly Font _fontChannelSub;
    private readonly Font _fontChannelMain;
    private readonly Font _fontBadge;
    private readonly Font _fontSpeaker;
    private readonly Font _fontHintKey;
    private readonly Font _fontHintLabel;
    private readonly StringFormat _fmtNear;
    private readonly StringFormat _fmtCenter;
    private readonly StringFormat _fmtTypographic;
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

    public VrHudRenderer()
    {
        _fontSmall = new Font("Microsoft YaHei UI", 13.5f, FontStyle.Regular, GraphicsUnit.Pixel);
        _fontChannelSub = new Font("Microsoft YaHei UI", 15f, FontStyle.Regular, GraphicsUnit.Pixel);
        _fontChannelMain = new Font("Microsoft YaHei UI", 28f, FontStyle.Bold, GraphicsUnit.Pixel);
        _fontBadge = new Font("Microsoft YaHei UI", 14.5f, FontStyle.Bold, GraphicsUnit.Pixel);
        _fontSpeaker = new Font("Microsoft YaHei UI", 16f, FontStyle.Regular, GraphicsUnit.Pixel);
        _fontHintKey = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold, GraphicsUnit.Pixel);
        _fontHintLabel = new Font("Microsoft YaHei UI", 13.5f, FontStyle.Regular, GraphicsUnit.Pixel);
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

    /// <summary>计算容纳全部发声人所需的画布高度（不低于基础高度，向上按 64px 桶对齐，防止频繁重建纹理）。</summary>
    public static int ComputeRequiredHeight(VrHudState state, VrOverlayConfig.HudOverlaySettings cfg)
    {
        int baseH = cfg.TextureHeight;
        int count = state.Speakers.Count;
        float spkH = count == 0
            ? 32f
            : count * SpeakerRowH + (count - 1) * SpeakerRowGap + SpeakerBlockPadV;
        int needed = (int)MathF.Ceiling(SpeakersStartY + spkH + PadBottom);
        if (needed <= baseH) return baseH;

        int extra = needed - baseH;
        int bucketed = baseH + ((extra + HeightBucketPx - 1) / HeightBucketPx) * HeightBucketPx;
        return Math.Min(bucketed, MaxTextureHeight);
    }

    /// <summary>渲染 HUD 状态并更新内部 RGBA 缓冲（供 SetOverlayTexture/SetOverlayRaw 提交）。</summary>
    public void Render(VrHudState state, VrOverlayConfig.HudOverlaySettings cfg)
    {
        int targetH = ComputeRequiredHeight(state, cfg);
        int chosenH = targetH;

        // 增高立即生效以显示新增发声人；回缩留 1.5s 迟滞避免临界人数波动反复重建 D3D11 纹理
        if (_bitmap != null && _width == cfg.TextureWidth && targetH < _height)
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

        EnsureSurface(cfg.TextureWidth, chosenH);
        using (var g = Graphics.FromImage(_bitmap!))
        {
            DrawScene(g, state, cfg, _width, _height);
        }
        ConvertBgraToRgba();
    }

    /// <summary>导出当前 HUD 画面为 PNG（供无头显离屏视觉验收）。</summary>
    public void RenderToPng(VrHudState state, VrOverlayConfig.HudOverlaySettings cfg, string outputPath)
    {
        int targetH = ComputeRequiredHeight(state, cfg);
        EnsureSurface(cfg.TextureWidth, targetH);
        using (var g = Graphics.FromImage(_bitmap!))
        {
            DrawScene(g, state, cfg, _width, _height);
        }
        string? dir = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        _bitmap!.Save(outputPath, ImageFormat.Png);
    }

    private void EnsureSurface(int width, int height)
    {
        if (_bitmap != null && _width == width && _height == height) return;
        ReleaseSurface();
        _width = width;
        _height = height;
        _bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        _rgba = new byte[width * height * 4];
        _pinned = GCHandle.Alloc(_rgba, GCHandleType.Pinned);
    }

    private void DrawScene(Graphics g, VrHudState s, VrOverlayConfig.HudOverlaySettings cfg, int w, int h)
    {
        g.CompositingMode = CompositingMode.SourceCopy;
        g.Clear(Color.Transparent);
        g.CompositingMode = CompositingMode.SourceOver;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

        int backdropAlpha = (int)Math.Clamp(MathF.Round(cfg.PanelBackdropAlpha * 255f), 0f, 245f);
        float contentW = w - PadX * 2f;

        // ══════════════════════════════════════════════════════════════════
        // 模块 1（顶部固定）：频道信息区（滚轮三行 + 已监听频道色标条）
        // ══════════════════════════════════════════════════════════════════
        var chanRect = new RectangleF(PadX, PadTop, contentW, ChannelBlockH);
        Color frameAccent = s.EmergencyMuted ? TacRed
            : s.Transmitting ? TacRed
            : s.TxConnecting || s.IsTemporaryBorrow ? TacAmber
            : s.Connected ? TacGreen : TextMuted;

        DrawTacticalBlock(g, chanRect, backdropAlpha, frameAccent, cornerSize: 12f);
        DrawChannelModule(g, s, chanRect);

        // ══════════════════════════════════════════════════════════════════
        // 模块 2（紧贴频道区下方）：游戏式动态操作提示条（不再悬空在最底部）
        // ══════════════════════════════════════════════════════════════════
        var hintRect = new RectangleF(PadX, chanRect.Bottom + BlockGap, contentW, HintBlockH);
        DrawHintsModule(g, s, cfg, hintRect, backdropAlpha);

        // ══════════════════════════════════════════════════════════════════
        // 模块 3（自由向下延伸，无人数硬上限）：实时发声列表
        // ══════════════════════════════════════════════════════════════════
        float spkY = hintRect.Bottom + BlockGap;
        float spkAvailH = Math.Max(48f, h - PadBottom - spkY);
        DrawSpeakersModule(g, s, new RectangleF(PadX, spkY, contentW, spkAvailH), backdropAlpha);
    }

    private void DrawChannelModule(Graphics g, VrHudState s, RectangleF rect)
    {
        float x = rect.X + 18f;
        float w = rect.Width - 36f;

        // 顶部微字状态眉标
        string statusTag = !s.Connected ? "VTR // OFFLINE"
            : s.EmergencyMuted ? "VTR // EMERGENCY MUTE"
            : s.TxConnecting ? (s.IsTemporaryBorrow ? "VTR // TEMP CONNECTING" : "VTR // CONNECTING")
            : s.SafeOff ? "VTR // SAFE-OFF"
            : s.IsTemporaryBorrow ? "VTR // TEMP OVERRIDE"
            : s.OpenMic && s.Transmitting ? "VTR // OPEN MIC · 自由麦常开"
            : s.Transmitting ? "VTR // TRANSMITTING"
            : s.OpenMic ? "VTR // OPEN MIC"
            : "VTR // COMMS STANDBY";
        Color statusColor = !s.Connected ? TextMuted
            : s.EmergencyMuted || s.Transmitting ? TacRed
            : s.OpenMic || s.TxConnecting || s.IsTemporaryBorrow ? TacAmber : Color.FromArgb(180, TacGreen);
        DrawText(g, statusTag, _fontSmall, statusColor, new RectangleF(x, rect.Y + 7f, w * 0.78f, 18f));

        // 滚轮第 1 行：上一频道（暗色小字）
        string prevText = string.IsNullOrEmpty(s.PrevChannelName) ? "▲  —" : "▲  " + s.PrevChannelName;
        DrawText(g, prevText, _fontChannelSub, TextMuted, new RectangleF(x + 12f, rect.Y + 26f, w - 120f, 22f));

        // 滚轮第 2 行：当前发射频道（高亮大字 + 左侧频道色条 + 右侧 TX/连接中/TMP/MUTE 徽章）
        float mainY = rect.Y + 50f;
        float mainH = 40f;
        Color barColor = s.Transmitting ? TacRed : s.TxConnecting ? TacAmber : s.CurrentChannelColor;
        g.FillRectangle(Brush(barColor), x, mainY + 4f, 4.5f, mainH - 8f);

        bool wideOpenMicBadge = s.OpenMic && !s.EmergencyMuted && !s.IsTemporaryBorrow;
        float badgeW = wideOpenMicBadge ? 124f : 82f;
        float badgeReserve = badgeW + 14f;
        string currentTitle = string.IsNullOrEmpty(s.CurrentChannelName) ? "无发射目标" : s.CurrentChannelName;
        Color titleColor = !s.Connected ? TextDim
            : s.Transmitting ? Color.FromArgb(255, 248, 248)
            : s.TxConnecting ? TacAmber
            : TextBright;
        DrawText(g, currentTitle, _fontChannelMain, titleColor, new RectangleF(x + 14f, mainY, w - badgeReserve - 16f, mainH));

        // 右侧 TX / 自由麦 / 连接中 / TMP / MUTE 徽章
        float badgeX = rect.Right - 18f - badgeW;
        float badgeY = mainY + 6f;
        var badgeRect = new RectangleF(badgeX, badgeY, badgeW, 28f);
        if (s.EmergencyMuted)
        {
            DrawBadge(g, badgeRect, "MUTE", TacRed, filled: true);
        }
        else if (s.TxConnecting)
        {
            DrawBadge(g, badgeRect, wideOpenMicBadge ? "自由麦·连" : "连接中", TacAmber, filled: true);
        }
        else if (s.Transmitting)
        {
            if (s.IsTemporaryBorrow)
                DrawBadge(g, badgeRect, "TX·临", TacRed, filled: true);
            else if (s.OpenMic)
            {
                g.FillRectangle(Brush(TacRed), badgeRect);
                g.DrawRectangle(Pen(TacAmber, 2f), badgeRect.X, badgeRect.Y, badgeRect.Width, badgeRect.Height);
                DrawTextCentered(g, "TX · 自由麦", _fontBadge, Color.White, badgeRect);
            }
            else
                DrawBadge(g, badgeRect, "● TX", TacRed, filled: true);
        }
        else if (s.IsTemporaryBorrow)
        {
            DrawBadge(g, badgeRect, "TMP", TacAmber, filled: false);
        }
        else if (s.OpenMic)
        {
            DrawBadge(g, badgeRect, "自由麦", TacAmber, filled: true);
        }
        else if (s.Connected && !string.IsNullOrEmpty(s.CurrentChannelId))
        {
            DrawBadge(g, badgeRect, s.CurrentIsBroadcast ? "BCST" : "RX", s.CurrentIsBroadcast ? TacAmber : Color.FromArgb(160, TacGreen), filled: false);
        }

        // 滚轮第 3 行：下一频道（暗色小字）
        string nextText = string.IsNullOrEmpty(s.NextChannelName) ? "▼  —" : "▼  " + s.NextChannelName;
        DrawText(g, nextText, _fontChannelSub, TextMuted, new RectangleF(x + 12f, rect.Y + 92f, w - 120f, 22f));

        // 细分隔线
        g.DrawLine(Pen(Color.FromArgb(55, 160, 195, 175), 1f), x, rect.Y + 118f, rect.Right - 18f, rect.Y + 118f);

        // 底部紧凑监听频道列表（带频道标识色）
        DrawListeningStrip(g, s.ListeningChannels, new RectangleF(x, rect.Y + 123f, w, 24f));
    }

    private void DrawListeningStrip(Graphics g, IReadOnlyList<VrHudChannelChip> channels, RectangleF area)
    {
        if (channels.Count == 0)
        {
            DrawText(g, "监听频道：无", _fontSmall, TextMuted, area);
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

            // 预留 "+N" 省略指示位
            int remaining = channels.Count - i;
            float reserve = remaining > 1 ? 38f : 0f;
            if (cx + chipW + reserve > maxRight && shown > 0)
            {
                DrawText(g, $"+{remaining}", _fontSmall, TextDim, new RectangleF(cx + 2f, area.Y, maxRight - cx, area.Height));
                break;
            }

            var chipRect = new RectangleF(cx, area.Y + 1f, Math.Min(chipW, maxRight - cx), area.Height - 2f);
            Color fill = ch.IsTransmit
                ? Color.FromArgb(55, ch.AccentColor.R, ch.AccentColor.G, ch.AccentColor.B)
                : Color.FromArgb(26, 255, 255, 255);
            g.FillRectangle(Brush(fill), chipRect);

            if (ch.IsTransmit)
            {
                g.DrawRectangle(Pen(Color.FromArgb(190, ch.AccentColor), 1f), chipRect.X, chipRect.Y, chipRect.Width, chipRect.Height);
            }

            // 频道标识色点
            g.FillRectangle(Brush(ch.AccentColor), chipRect.X + 5f, chipRect.Y + 6f, 4f, chipRect.Height - 12f);

            DrawText(g, label, _fontSmall, ch.IsTransmit ? TextBright : TextDim,
                new RectangleF(chipRect.X + 12f, chipRect.Y, chipRect.Width - 14f, chipRect.Height));

            cx += chipRect.Width + 7f;
            shown++;
        }
    }

    private void DrawSpeakersModule(Graphics g, VrHudState s, RectangleF area, int backdropAlpha)
    {
        if (s.Speakers.Count == 0)
        {
            // 无发言时仅画一条极薄的静默待机指示，保持大面积透明不遮挡视野。
            var idleRect = new RectangleF(area.X, area.Y, Math.Min(230f, area.Width * 0.42f), 32f);
            DrawTacticalBlock(g, idleRect, (int)(backdropAlpha * 0.55f), Color.FromArgb(110, TacGreen), cornerSize: 7f);
            DrawText(g, "RX  ·  静默待机", _fontSmall, TextMuted, new RectangleF(idleRect.X + 14f, idleRect.Y, idleRect.Width - 20f, idleRect.Height));
            return;
        }

        int maxRows = Math.Max(1, (int)((area.Height - SpeakerBlockPadV + SpeakerRowGap) / (SpeakerRowH + SpeakerRowGap)));
        int count = Math.Min(s.Speakers.Count, maxRows);
        float blockH = count * SpeakerRowH + (count - 1) * SpeakerRowGap + SpeakerBlockPadV;
        var blockRect = new RectangleF(area.X, area.Y, area.Width, Math.Min(blockH, area.Height));

        DrawTacticalBlock(g, blockRect, backdropAlpha, Color.FromArgb(180, TacGreen), cornerSize: 10f);

        float y = blockRect.Y + 7f;
        float x = blockRect.X + 14f;
        float w = blockRect.Width - 28f;

        for (int i = 0; i < count; i++)
        {
            var sp = s.Speakers[i];
            float alphaFactor = Math.Clamp(sp.TailAlpha, 0f, 1f);
            int a255 = (int)MathF.Round(alphaFactor * 255f);
            if (a255 <= 2) continue;

            var rowRect = new RectangleF(x, y, w, SpeakerRowH);
            Color accent = Color.FromArgb(a255, sp.ChannelColor.R, sp.ChannelColor.G, sp.ChannelColor.B);

            // 轻微单行衬条
            g.FillRectangle(Brush(Color.FromArgb((int)(34 * alphaFactor), sp.ChannelColor.R, sp.ChannelColor.G, sp.ChannelColor.B)), rowRect);

            // 左侧频道标识色竖条
            g.FillRectangle(Brush(accent), rowRect.X, rowRect.Y + 4f, 3.5f, rowRect.Height - 8f);

            // [频道] 标牌
            string chTag = "[" + Truncate(sp.ChannelName, 6) + "]";
            float tagW = Math.Clamp(MeasureWidth(g, chTag, _fontSmall) + 10f, 64f, 130f);
            DrawText(g, chTag, _fontSmall, accent, new RectangleF(rowRect.X + 10f, rowRect.Y, tagW, rowRect.Height));

            // 呼号
            float waveW = 116f;
            float nameX = rowRect.X + 10f + tagW + 4f;
            float nameW = Math.Max(60f, rowRect.Right - waveW - 12f - nameX);
            Color nameColor = sp.IsTail
                ? Color.FromArgb(a255, TextDim.R, TextDim.G, TextDim.B)
                : Color.FromArgb(a255, TextBright.R, TextBright.G, TextBright.B);
            string displayName = sp.IsSelf
                ? sp.Callsign + (s.OpenMic && !s.IsTemporaryBorrow ? " [TX · 自由麦]" : " [TX]")
                : sp.Callsign;
            DrawText(g, displayName, _fontSpeaker, nameColor, new RectangleF(nameX, rowRect.Y, nameW, rowRect.Height));

            // 右侧 8 根动态 RMS 音频波形竖条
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

        // 中心静噪基线
        g.DrawLine(Pen(Color.FromArgb((int)(70 * alphaFactor), accent.R, accent.G, accent.B), 1f), area.X, centerY, area.Right, centerY);

        for (int i = 0; i < n; i++)
        {
            float v = i < bars.Length ? Math.Clamp(bars[i], 0f, 1f) : 0f;
            float bh = isTail ? 2.5f : Math.Max(3f, v * area.Height);
            float bx = area.X + i * (barW + gap);
            float by = centerY - bh * 0.5f;

            // 高电平段略偏亮白，增强动态节奏感
            int r = (int)(accent.R + (255 - accent.R) * v * 0.30f);
            int gr = (int)(accent.G + (255 - accent.G) * v * 0.30f);
            int b = (int)(accent.B + (255 - accent.B) * v * 0.30f);
            int a = (int)Math.Clamp(alphaFactor * (isTail ? 120f : 170f + v * 85f), 0f, 255f);

            g.FillRectangle(Brush(Color.FromArgb(a, r, gr, b)), bx, by, barW, bh);
        }
    }

    private void DrawHintsModule(Graphics g, VrHudState s, VrOverlayConfig.HudOverlaySettings cfg, RectangleF rect, int backdropAlpha)
    {
        float idleAlpha = cfg.HintIdleAlpha;
        float boost = Math.Clamp(s.HintHighlightProgress, 0f, 1f);
        float effectiveAlpha = idleAlpha + (1f - idleAlpha) * boost;

        int bgA = (int)MathF.Round(backdropAlpha * (0.62f + 0.38f * boost));
        Color cornerColor = boost > 0.05f
            ? Color.FromArgb((int)(120 + 135 * boost), TacAmber.R, TacAmber.G, TacAmber.B)
            : Color.FromArgb((int)(90 * effectiveAlpha), TacGreen.R, TacGreen.G, TacGreen.B);

        DrawTacticalBlock(g, rect, bgA, cornerColor, cornerSize: 7f);

        float cx = rect.X + 12f;
        float maxRight = rect.Right - 12f;
        int baseTextA = (int)MathF.Round(effectiveAlpha * 255f);
        float itemGap = s.Hints.Count >= 5 ? 8f : 12f;

        foreach (var item in s.Hints)
        {
            bool active = item.Highlighted && boost > 0.05f;
            int itemA = active ? 255 : baseTextA;
            string keyChip = item.KeysText;
            float keyW = MeasureWidth(g, keyChip, _fontHintKey) + 14f;
            float labelW = MeasureWidth(g, item.ActionLabel, _fontHintLabel) + 12f;
            float totalW = keyW + labelW + itemGap;

            if (cx + keyW + 24f > maxRight) break;

            var keyRect = new RectangleF(cx, rect.Y + 8f, keyW, rect.Height - 16f);
            Color keyBg = active
                ? Color.FromArgb(220, TacAmber.R, TacAmber.G, TacAmber.B)
                : Color.FromArgb((int)(55 * effectiveAlpha), 140, 210, 175);
            Color keyBorder = active
                ? TacAmber
                : Color.FromArgb((int)(145 * effectiveAlpha), TacGreen.R, TacGreen.G, TacGreen.B);
            Color keyFg = active
                ? Color.FromArgb(255, 16, 20, 18)
                : Color.FromArgb(itemA, TacGreen.R, TacGreen.G, TacGreen.B);

            g.FillRectangle(Brush(keyBg), keyRect);
            g.DrawRectangle(Pen(keyBorder, 1f), keyRect.X, keyRect.Y, keyRect.Width, keyRect.Height);

            DrawTextCentered(g, keyChip, _fontHintKey, keyFg, keyRect);

            Color lblColor = active
                ? Color.FromArgb(255, 250, 232, 188)
                : Color.FromArgb(itemA, TextBright.R, TextBright.G, TextBright.B);
            DrawText(g, item.ActionLabel, _fontHintLabel, lblColor,
                new RectangleF(keyRect.Right + 5f, rect.Y, Math.Min(labelW, maxRight - keyRect.Right - 5f), rect.Height));

            cx += totalW;
        }
    }

    /// <summary>去大边框：仅绘制局部深黑半透明衬底 + 四角战术取景框角标。</summary>
    private void DrawTacticalBlock(Graphics g, RectangleF rect, int backdropAlpha, Color cornerAccent, float cornerSize)
    {
        g.FillRectangle(Brush(Color.FromArgb(Math.Clamp(backdropAlpha, 0, 255), 10, 15, 13)), rect);

        // 极细内部顶边微光，提升夜间层次感
        g.DrawLine(Pen(Color.FromArgb(Math.Min(65, (int)cornerAccent.A), cornerAccent.R, cornerAccent.G, cornerAccent.B), 1f),
            rect.X + cornerSize, rect.Y, rect.Right - cornerSize, rect.Y);

        // 四角 L 形取景框角标
        var pen = Pen(cornerAccent, 2f);
        float x0 = rect.X, y0 = rect.Y, x1 = rect.Right, y1 = rect.Bottom, c = cornerSize;
        g.DrawLine(pen, x0, y0, x0 + c, y0); g.DrawLine(pen, x0, y0, x0, y0 + c);
        g.DrawLine(pen, x1, y0, x1 - c, y0); g.DrawLine(pen, x1, y0, x1, y0 + c);
        g.DrawLine(pen, x0, y1, x0 + c, y1); g.DrawLine(pen, x0, y1, x0, y1 - c);
        g.DrawLine(pen, x1, y1, x1 - c, y1); g.DrawLine(pen, x1, y1, x1, y1 - c);
    }

    private void DrawBadge(Graphics g, RectangleF rect, string text, Color color, bool filled)
    {
        if (filled)
        {
            g.FillRectangle(Brush(color), rect);
            DrawTextCentered(g, text, _fontBadge, Color.FromArgb(255, 18, 18, 18), rect);
        }
        else
        {
            g.FillRectangle(Brush(Color.FromArgb(40, color.R, color.G, color.B)), rect);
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

    private float MeasureWidth(Graphics g, string text, Font font)
    {
        return g.MeasureString(text, font, 1000, _fmtTypographic).Width;
    }

    private static string Truncate(string s, int maxChars) =>
        s.Length <= maxChars ? s : s[..Math.Max(1, maxChars - 1)] + "…";

    private unsafe void ConvertBgraToRgba()
    {
        if (_bitmap is null) return;
        var rect = new Rectangle(0, 0, _width, _height);
        var data = _bitmap.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            int w = _width;
            int h = _height;
            int srcStride = data.Stride;
            int dstStride = w * 4;
            byte* srcBase = (byte*)data.Scan0;

            fixed (byte* dstBase = _rgba)
            {
                for (int y = 0; y < h; y++)
                {
                    byte* s = srcBase + y * srcStride;
                    byte* d = dstBase + y * dstStride;
                    for (int x = 0; x < w; x++)
                    {
                        // GDI+ Format32bppArgb 小端字节序为 B, G, R, A -> OpenVR SetOverlayRaw 需 R, G, B, A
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
            _bitmap.UnlockBits(data);
        }
    }

    private void ReleaseSurface()
    {
        if (_pinned.IsAllocated) _pinned.Free();
        _bitmap?.Dispose();
        _bitmap = null;
        _rgba = [];
        _width = _height = 0;
    }

    public void Dispose()
    {
        ReleaseSurface();
        _fontSmall.Dispose();
        _fontChannelSub.Dispose();
        _fontChannelMain.Dispose();
        _fontBadge.Dispose();
        _fontSpeaker.Dispose();
        _fontHintKey.Dispose();
        _fontHintLabel.Dispose();
        _fmtNear.Dispose();
        _fmtCenter.Dispose();
        _fmtTypographic.Dispose();
        _scratchBrush.Dispose();
        _scratchPen.Dispose();
    }
}
