using System.Drawing;
using VTR.Services;

namespace VTR.UI;

/// <summary>
/// 通讯台（一体化频道总览）渲染器：
///   - 顶部工具栏（已接入语音台数 + 双击提示 + 全部展开/收起 + [管理员] + 新建频道）
///   - 独占广播激活时吸顶显示紫色迷你播控条
///   - 单栏大视野展示「广播频道 · 独占模式」与「语音频道 · 多听单发」
///   - 行内严格等宽对齐：[L 左 | C 中 | R 右] + 104px 发射状态槽（切为发射 / ● 当前发射）+ [退出]
///   - 左侧 34×34 ▾/▸ 展开/收起频道内在线成员胶囊与动态绿色 EQ 波形
///   - 零右键：管理员可通过卡片右侧显式「管理」按钮行内展开 编辑 / 上移 / 下移 / 删除
///   - 底部可折叠「音频自检条」（全局音效摘要 / 测试音 440Hz / 按住测麦 / 展开输入输出设备下拉）
/// </summary>
public static class VtrCommsPage
{
    private readonly record struct ChannelView(
        string Id,
        string Name,
        string Kind,
        string Description,
        int SoftLimit,
        bool CanEnter,
        bool CanTransmit,
        bool Joined,
        bool IsTx,
        bool IsBcastActive,
        string PendingOp,
        bool TxMediaReady,
        string? BoundBroadcastName,
        List<(string Name, string Role, bool Talking, float Level)> Members);

    public static void Draw(VtrDraw d, ShellState s, RectangleF ws)
    {
        var channels = BuildChannelViews(s);
        var bcasts = channels.Where(c => c.Kind == "broadcast").ToList();
        var voices = channels.Where(c => c.Kind != "broadcast").ToList();
        int joinedVoiceCount = voices.Count(c => c.Joined);
        var activeBcast = bcasts.FirstOrDefault(c => c.IsBcastActive);

        // 1. 顶部工具栏（46px）
        float toolbarH = 46f;
        var toolbar = new RectangleF(ws.X, ws.Y, ws.Width, toolbarH);
        d.FillRect(toolbar, VtrTheme.BgPanel);
        d.Line(toolbar.X, toolbar.Bottom - 1f, toolbar.Right, toolbar.Bottom - 1f, VtrTheme.Border);

        float tx = toolbar.X + 16f;
        d.Text("战术频道总览", new RectangleF(tx, toolbar.Y, 104f, toolbarH), 15f, VtrTheme.TextMain, bold: true);
        tx += 108f;
        tx += d.BadgeTag(tx, toolbar.Y + 13f, $"已接入 {joinedVoiceCount} 个语音台", VtrTheme.RxSoft, VtrTheme.RxText) + 10f;

        // 右侧工具按钮
        float rx = toolbar.Right - 14f;
        if (s.Admin)
        {
            rx -= 92f;
            var addBtn = new RectangleF(rx, toolbar.Y + 8f, 92f, 30f);
            var addHit = d.AddHit(addBtn, "new-channel", "", "新建频道");
            bool hov = d.IsHovered(addHit.Key);
            d.BoxRounded(addBtn, VtrTheme.RadiusSm, hov ? VtrTheme.AccentSoft : VtrTheme.BgCard, VtrTheme.Accent, 1f);
            d.Text("+ 新建频道", addBtn, 12f, VtrTheme.Accent, bold: true, align: StringAlignment.Center);
            rx -= 6f;
        }
        rx -= 72f;
        d.TactileButton(new RectangleF(rx, toolbar.Y + 8f, 72f, 30f), "全部收起", "collapse-all-channels", "", VtrButtonStyle.Subtle, fontSize: 12f);
        rx -= 104f;
        d.TactileButton(new RectangleF(rx, toolbar.Y + 8f, 98f, 30f), "全部展开成员", "expand-all-channels", "", VtrButtonStyle.Subtle, fontSize: 12f);

        if (rx - tx > 150f)
        {
            d.Text("双击频道行直接加入/切换发射台（原发射台自动转收听）",
                new RectangleF(tx, toolbar.Y, rx - tx - 10f, toolbarH), 12f, VtrTheme.TextSub);
        }

        // 2. 底部可折叠音频自检条（收起 46px / 展开 128px）
        float audioH = s.AudioExpanded ? 128f : 46f;
        var audioBar = new RectangleF(ws.X, ws.Bottom - audioH, ws.Width, audioH);
        DrawAudioDrawer(d, s, audioBar);

        // 3. 中部可滚动频道列表
        var scrollArea = new RectangleF(ws.X, toolbar.Bottom, ws.Width, Math.Max(80f, ws.Height - toolbarH - audioH));
        float contentW = scrollArea.Width - 32f - VtrTheme.ScrollBarW;

        // 预计算总内容高度
        float totalH = 14f;
        if (activeBcast.Id != null) totalH += 108f + 12f;
        if (bcasts.Count > 0)
        {
            totalH += 22f + 8f;
            foreach (var c in bcasts) totalH += MeasureCardHeight(d, s, c, contentW) + 10f;
        }
        totalH += 26f + 8f;
        foreach (var c in voices) totalH += MeasureCardHeight(d, s, c, contentW) + 10f;
        totalH += 14f;

        float maxScroll = Math.Max(0f, totalH - scrollArea.Height);
        s.ScrollMax["comms"] = maxScroll;
        s.CommsScrollPx = Math.Clamp(s.CommsScrollPx, 0f, maxScroll);
        d.RegisterScrollRegion(scrollArea, "comms", maxScroll);

        d.PushClip(new RectangleF(scrollArea.X, scrollArea.Y, scrollArea.Width - VtrTheme.ScrollBarW, scrollArea.Height));

        float y = scrollArea.Y + 14f - s.CommsScrollPx;
        float x = scrollArea.X + 16f;

        // 独占广播迷你控台（吸顶于列表首部）
        if (activeBcast.Id != null)
        {
            var deckRect = new RectangleF(x, y, contentW, 108f);
            if (d.IsVisible(deckRect)) DrawBroadcastMiniDeck(d, s, activeBcast, deckRect);
            y += 108f + 12f;
        }

        // 分区 1：广播频道 · 独占模式
        if (bcasts.Count > 0)
        {
            DrawSectionHeader(d, x, y, contentW, "广播频道 · 独占模式", "点击左侧 ▸ 查看内部成员");
            y += 28f;
            foreach (var ch in bcasts)
            {
                float cardH = MeasureCardHeight(d, s, ch, contentW);
                var cardRect = new RectangleF(x, y, contentW, cardH);
                if (d.IsVisible(cardRect)) DrawChannelCard(d, s, ch, cardRect);
                y += cardH + 10f;
            }
            y += 4f;
        }

        // 分区 2：语音频道 · 多听单发
        DrawSectionHeader(d, x, y, contentW, "语音频道 · 多听单发", "已加入频道直接显示 L/C/R 声道与退出键");
        y += 28f;
        foreach (var ch in voices)
        {
            float cardH = MeasureCardHeight(d, s, ch, contentW);
            var cardRect = new RectangleF(x, y, contentW, cardH);
            if (d.IsVisible(cardRect)) DrawChannelCard(d, s, ch, cardRect);
            y += cardH + 10f;
        }

        d.PopClip();

        if (maxScroll > 0f)
        {
            d.ScrollBar(new RectangleF(scrollArea.Right - VtrTheme.ScrollBarW, scrollArea.Y, VtrTheme.ScrollBarW, scrollArea.Height),
                s.CommsScrollPx, maxScroll, scrollArea.Height / Math.Max(1f, totalH), "scroll-bar", "comms");
        }
    }

    private static void DrawSectionHeader(VtrDraw d, float x, float y, float w, string left, string right)
    {
        if (!d.IsVisible(new RectangleF(x, y, w, 22f))) return;
        d.Text(left, new RectangleF(x + 2f, y, w * 0.55f, 20f), 11f, VtrTheme.TextDim, bold: true);
        d.Text(right, new RectangleF(x + w * 0.45f, y, w * 0.55f - 2f, 20f), 11f, VtrTheme.TextDim, align: StringAlignment.Far);
    }

    private static void DrawBroadcastMiniDeck(VtrDraw d, ShellState s, ChannelView bcast, RectangleF rect)
    {
        d.FillGradientRounded(rect, VtrTheme.RadiusMd, VtrTheme.BcastDeckL, VtrTheme.BcastDeckR, 0f, VtrTheme.BcastPurple, 1f);

        // 第一行：状态标签 + 广播频道名 + 打开完整广播页 + 退出广播
        float lx = rect.X + 14f;
        float topY = rect.Y + 12f;
        lx += d.BadgeTag(lx, topY + 6f, "独占广播已激活", VtrTheme.BcastPurple, Color.White) + 10f;
        d.Text(bcast.Name, new RectangleF(lx, topY, 160f, 32f), 15f, VtrTheme.TextMain, bold: true);
        float nameW = Math.Min(160f, d.MeasureText(bcast.Name, 15f, bold: true) + 10f);
        float rightBtnsX = rect.Right - 14f - 86f - 8f - 142f;
        if (rightBtnsX - (lx + nameW) > 120f)
            d.Text("当前已退出其他语音频道，全员同步收听", new RectangleF(lx + nameW, topY, rightBtnsX - (lx + nameW) - 8f, 32f), 12f, VtrTheme.BcastText);

        d.TactileButton(new RectangleF(rightBtnsX, topY - 2f, 142f, 36f), "打开完整广播页 →", "page", "broadcast", VtrButtonStyle.Bcast, fontSize: 12.5f);
        d.TactileButton(new RectangleF(rect.Right - 100f, topY - 2f, 86f, 36f), "退出广播", "leave-channel", bcast.Id, VtrButtonStyle.Danger, fontSize: 12.5f);

        // 第二行：⏮ / 播放暂停 / ⏭ + 曲目名 + Seek 进度条
        float row2Y = rect.Y + 56f;
        bool canCtrl = s.Live == null || s.CanControlBgm || s.BroadcastBusy;
        d.TactileButton(new RectangleF(rect.X + 14f, row2Y, 42f, 38f), "⏮", "click", "previous-track", VtrButtonStyle.Default, enabled: canCtrl);
        d.TactileButton(new RectangleF(rect.X + 64f, row2Y, 82f, 38f), s.BgmPlaying ? "⏸ 暂停" : "▶ 播放", "bgm", s.BgmPlaying ? "pause" : "play", VtrButtonStyle.Bcast, enabled: canCtrl);
        d.TactileButton(new RectangleF(rect.X + 154f, row2Y, 42f, 38f), "⏭", "click", "next-track", VtrButtonStyle.Default, enabled: canCtrl);

        float seekX = rect.X + 208f;
        float seekW = Math.Max(120f, rect.Right - seekX - 16f);
        string trackTitle = s.Live == null ? "01_Briefing_Dark_Ambient.ogg" : s.BgmTrackName;
        d.Text(trackTitle, new RectangleF(seekX, row2Y, seekW - 92f, 18f), 12f, VtrTheme.TextMain, bold: true);
        d.Text(s.Live == null ? "01:46 / 04:12" : s.BgmClock, new RectangleF(seekX + seekW - 92f, row2Y, 92f, 18f), 11f, VtrTheme.TextSub, mono: true, align: StringAlignment.Far);

        var seekHitRect = new RectangleF(seekX, row2Y + 18f, seekW, 20f);
        d.AddHit(seekHitRect, "bgm-seek", "", "播放进度", enabled: canCtrl, min: 0f, max: Math.Max(1f, s.BgmDurationMs));
        float prog = s.Live == null ? 0.42f : Math.Clamp(s.BgmProgress, 0f, 1f);
        var trk = new RectangleF(seekX, row2Y + 25f, seekW, 6f);
        d.FillRounded(trk, 3f, VtrTheme.BgInput);
        d.FillRounded(new RectangleF(trk.X, trk.Y, Math.Max(6f, trk.Width * prog), 6f), 3f, VtrTheme.BcastPurple);
        d.Dot(trk.X + trk.Width * prog, trk.Y + 3f, 5.5f, Color.White);
    }

    private static float MeasureCardHeight(VtrDraw d, ShellState s, ChannelView ch, float cardW)
    {
        float h = 62f; // Header
        if (s.Admin && s.ExpandedAdminChannelId == ch.Id) h += 42f;
        if (!s.CollapsedChannel(ch.Id))
        {
            if (ch.Members.Count == 0)
            {
                h += 36f;
            }
            else
            {
                float availW = Math.Max(160f, cardW - 68f);
                float cx = 0f;
                int rows = 1;
                foreach (var m in ch.Members)
                {
                    float pw = MeasureMemberPillWidth(d, m.Name, m.Role, m.Talking);
                    if (cx > 0f && cx + pw > availW) { rows++; cx = 0f; }
                    cx += pw + 8f;
                }
                h += 18f + rows * 34f;
            }
        }
        return h;
    }

    private static float MeasureMemberPillWidth(VtrDraw d, string name, string role, bool talking)
    {
        float nw = d.MeasureText(name, 13f, bold: true);
        float rw = string.IsNullOrEmpty(role) ? 0f : d.MeasureText($"[{role}]", 11f) + 6f;
        return MathF.Ceiling((talking ? 26f : 22f) + nw + rw + 18f);
    }

    private static void DrawChannelCard(VtrDraw d, ShellState s, ChannelView ch, RectangleF card)
    {
        Color leftBar = ch.IsBcastActive ? VtrTheme.BcastPurple
            : ch.IsTx ? VtrTheme.TxAmber
            : ch.Joined ? VtrTheme.RxGreen
            : VtrTheme.BorderIdle;
        Color cardBorder = ch.IsBcastActive ? VtrTheme.BcastBorder
            : ch.IsTx ? VtrTheme.TxBorder
            : ch.Joined ? VtrTheme.RxBorder
            : VtrTheme.Border;

        // 卡片主底板 + 状态左渐变光晕
        if (ch.IsBcastActive)
            d.FillGradientRounded(card, VtrTheme.RadiusMd, Color.FromArgb(36, 26, 54), VtrTheme.BgCard, 0f, cardBorder, 1f);
        else if (ch.IsTx)
            d.FillGradientRounded(card, VtrTheme.RadiusMd, Color.FromArgb(40, 34, 24), VtrTheme.BgCard, 0f, cardBorder, 1f);
        else if (ch.Joined)
            d.FillGradientRounded(card, VtrTheme.RadiusMd, Color.FromArgb(18, 38, 36), VtrTheme.BgCard, 0f, cardBorder, 1f);
        else
            d.BoxRounded(card, VtrTheme.RadiusMd, VtrTheme.BgCard, cardBorder, 1f);

        // 左侧 4px 实色状态竖条
        d.FillRounded(new RectangleF(card.X, card.Y, 4f, card.Height), 2f, leftBar);

        // ── Header（62px 高，支持双击直接加入/切换发射，不误退当前 TX）──
        var hdr = new RectangleF(card.X + 4f, card.Y, card.Width - 4f, 62f);
        var hdrHit = d.AddHit(hdr, "select-channel", ch.Id, ch.Name, enabled: ch.CanEnter,
            doubleClickAction: "activate-channel", doubleClickValue: ch.Id);
        if (ch.CanEnter && d.IsHovered(hdrHit.Key))
        {
            d.FillRect(hdr, Color.FromArgb(8, 255, 255, 255));
            if (d.VrMode) d.StrokeRect(new RectangleF(hdr.X + 1f, hdr.Y + 1f, hdr.Width - 2f, hdr.Height - 2f), VtrTheme.Accent, 2f);
        }

        // 左侧 34×34 展开/收起按钮
        var expRect = new RectangleF(hdr.X + 10f, hdr.Y + 14f, 34f, 34f);
        var expHit = d.AddHit(expRect, "toggle-channel-expand", ch.Id, "展开/收起成员");
        bool expHov = d.IsHovered(expHit.Key);
        d.BoxRounded(expRect, VtrTheme.RadiusSm, Color.FromArgb(15, 21, 33), expHov ? VtrTheme.Accent : VtrTheme.Border, expHov && d.VrMode ? 2f : 1f);
        bool expanded = !s.CollapsedChannel(ch.Id);
        d.DrawIcon(expanded ? VtrIcon.ChevronDown : VtrIcon.ChevronRight,
            new RectangleF(expRect.X + 10f, expRect.Y + 10f, 14f, 14f), expHov ? Color.White : VtrTheme.TextSub, 1.8f);

        // 右侧行内操作区（严格等宽纵向对齐！）
        float rightEdge = hdr.Right - 12f;
        float btnY = hdr.Y + 12f;
        float btnH = VtrTheme.MinButtonH; // 38px

        if (s.Admin)
        {
            rightEdge -= 48f;
            bool admOpen = s.ExpandedAdminChannelId == ch.Id;
            d.TactileButton(new RectangleF(rightEdge, btnY, 48f, btnH), "管理", "toggle-channel-admin", ch.Id,
                admOpen ? VtrButtonStyle.Primary : VtrButtonStyle.Subtle, fontSize: 12f);
            rightEdge -= 8f;
        }

        bool busyPending = ch.PendingOp.Length > 0;
        if (ch.Kind == "voice" && ch.Joined)
        {
            // 1) 退出（固定 64px）
            rightEdge -= 64f;
            d.TactileButton(new RectangleF(rightEdge, btnY, 64f, btnH),
                ch.PendingOp == "leave" ? "退出中" : "退出", "leave-channel", ch.Id,
                VtrButtonStyle.Danger, enabled: !busyPending, fontSize: 13f);
            rightEdge -= 8f;

            // 2) 固定宽度 104px 发射状态槽（TX 锁定占位 / RX 切为发射）
            rightEdge -= VtrTheme.TxSlotW;
            if (ch.IsTx)
            {
                string txTxt = !ch.TxMediaReady ? "连接中…" : "● 当前发射";
                d.TactileButton(new RectangleF(rightEdge, btnY, VtrTheme.TxSlotW, btnH), txTxt,
                    "noop", ch.Id, VtrButtonStyle.TxActiveLocked, enabled: false, fontSize: 12.5f);
            }
            else
            {
                string txTxt = ch.PendingOp == "select" ? "切换中…" : "切为发射";
                d.TactileButton(new RectangleF(rightEdge, btnY, VtrTheme.TxSlotW, btnH), txTxt,
                    "activate-channel", ch.Id, VtrButtonStyle.Tx, enabled: !busyPending && ch.CanTransmit, fontSize: 13f);
            }
            rightEdge -= 8f;

            // 3) 分段声像控件 [L 左 | C 中 | R 右]（固定 150px）
            float panW = 150f;
            rightEdge -= panW;
            string pan = s.ChannelPan(ch.Id);
            d.SegmentedGroup(new RectangleF(rightEdge, btnY, panW, btnH),
            [
                new("L 左", "channel-pan", ch.Id + "|left", pan == "left"),
                new("C 中", "channel-pan", ch.Id + "|center", pan == "center"),
                new("R 右", "channel-pan", ch.Id + "|right", pan == "right"),
            ], fontSize: 12f, mono: true);
            rightEdge -= 10f;
        }
        else if (ch.Kind == "voice" && !ch.Joined && ch.CanEnter)
        {
            float joinTxW = 104f;
            rightEdge -= joinTxW;
            d.TactileButton(new RectangleF(rightEdge, btnY, joinTxW, btnH),
                ch.PendingOp == "select" ? "切换中…" : "加入并发射", "activate-channel", ch.Id,
                VtrButtonStyle.Default, enabled: !busyPending && ch.CanTransmit && !s.BroadcastBusy, fontSize: 13f);
            rightEdge -= 8f;

            float listenW = 76f;
            rightEdge -= listenW;
            d.TactileButton(new RectangleF(rightEdge, btnY, listenW, btnH),
                ch.PendingOp == "join" ? "加入中…" : "仅收听", "join-listen-channel", ch.Id,
                VtrButtonStyle.Subtle, enabled: !busyPending && !s.BroadcastBusy, fontSize: 12.5f);
            rightEdge -= 10f;
        }
        else if (ch.Kind == "broadcast" && ch.CanEnter)
        {
            float bW = ch.IsBcastActive ? 92f : 118f;
            rightEdge -= bW;
            if (ch.IsBcastActive)
                d.TactileButton(new RectangleF(rightEdge, btnY, bW, btnH), "退出广播", "leave-channel", ch.Id, VtrButtonStyle.Danger, enabled: !busyPending);
            else
                d.TactileButton(new RectangleF(rightEdge, btnY, bW, btnH), "进入独占广播", "activate-channel", ch.Id, VtrButtonStyle.Default, enabled: !busyPending);
            rightEdge -= 10f;
        }

        // 标题与副标题块
        float titleX = expRect.Right + 10f;
        float titleMaxW = Math.Max(80f, rightEdge - titleX);
        Color titleColor = ch.CanEnter ? VtrTheme.TextMain : VtrTheme.TextDim;

        float nameW = Math.Min(titleMaxW, d.MeasureText(ch.Name, 15f, bold: true) + 6f);
        d.Text(ch.Name, new RectangleF(titleX, hdr.Y + 9f, nameW, 22f), 15f, titleColor, bold: true);

        float tagX = titleX + nameW + 6f;
        if (ch.IsBcastActive && tagX + 74f <= rightEdge)
            tagX += d.BadgeTag(tagX, hdr.Y + 10f, "独占广播中", VtrTheme.BcastPurple, Color.White) + 6f;
        else if (ch.PendingOp.Length > 0 && tagX + 60f <= rightEdge)
        {
            string pLabel = ch.PendingOp switch { "join" => "加入中", "leave" => "退出中", _ => "切换中" };
            tagX += d.BadgeTag(tagX, hdr.Y + 10f, pLabel, VtrTheme.TxSoft, VtrTheme.TxBright, VtrTheme.TxAmber) + 6f;
        }
        else if (ch.IsTx && tagX + 58f <= rightEdge)
            tagX += d.BadgeTag(tagX, hdr.Y + 10f, ch.TxMediaReady ? "发射 TX" : "连接中", VtrTheme.TxAmber, VtrTheme.DarkInkAlt) + 6f;
        else if (ch.Joined && tagX + 58f <= rightEdge)
            tagX += d.BadgeTag(tagX, hdr.Y + 10f, "收听 RX", VtrTheme.RxSoft, VtrTheme.RxText, VtrTheme.RxBorder) + 6f;

        if (!ch.CanEnter && tagX + 42f <= rightEdge)
            tagX += d.BadgeTag(tagX, hdr.Y + 10f, "无权", Color.FromArgb(30, 41, 59), VtrTheme.TextSub) + 6f;

        if (!string.IsNullOrEmpty(ch.BoundBroadcastName) && tagX + 64f <= rightEdge)
            d.BadgeTag(tagX, hdr.Y + 10f, "听 " + ch.BoundBroadcastName, VtrTheme.BcastSoft, VtrTheme.BcastText, VtrTheme.BcastBorder);

        // 副标题：人数/软容量 · 描述
        bool overSoft = ch.SoftLimit > 0 && ch.Members.Count > ch.SoftLimit;
        string countStr = ch.SoftLimit > 0 ? $"{ch.Members.Count}/{ch.SoftLimit} 人" : $"{ch.Members.Count} 人";
        float cntW = d.MeasureText(countStr, 12f, mono: true) + 6f;
        d.Text(countStr, new RectangleF(titleX, hdr.Y + 35f, cntW, 18f), 12f, overSoft ? VtrTheme.DangerRed : VtrTheme.TextSub, mono: true);
        if (titleMaxW - cntW > 20f)
            d.Text("·  " + (string.IsNullOrEmpty(ch.Description) ? "—" : ch.Description),
                new RectangleF(titleX + cntW + 2f, hdr.Y + 35f, titleMaxW - cntW - 2f, 18f), 12f, VtrTheme.TextSub);

        float curY = hdr.Bottom;

        // 管理员行内管理条（零右键：编辑 / 上移 / 下移 / 删除）
        if (s.Admin && s.ExpandedAdminChannelId == ch.Id)
        {
            var admBar = new RectangleF(card.X + 4f, curY, card.Width - 4f, 42f);
            d.FillRect(admBar, Color.FromArgb(16, 22, 34));
            d.Line(admBar.X, admBar.Y, admBar.Right, admBar.Y, VtrTheme.Border);
            float ax = admBar.X + 54f;
            float ay = admBar.Y + 6f;
            d.TactileButton(new RectangleF(ax, ay, 82f, 30f), "编辑频道", "edit-channel", ch.Id, VtrButtonStyle.Subtle, fontSize: 12f);
            d.TactileButton(new RectangleF(ax + 90f, ay, 68f, 30f), "↑ 上移", "channel-up", ch.Id, VtrButtonStyle.Subtle, fontSize: 12f);
            d.TactileButton(new RectangleF(ax + 166f, ay, 68f, 30f), "↓ 下移", "channel-down", ch.Id, VtrButtonStyle.Subtle, fontSize: 12f);
            d.TactileButton(new RectangleF(ax + 242f, ay, 82f, 30f), "删除频道", "delete-channel", ch.Id, VtrButtonStyle.Danger, fontSize: 12f);
            curY += 42f;
        }

        // 可展开成员托盘
        if (expanded)
        {
            var tray = new RectangleF(card.X + 4f, curY, card.Width - 4f, card.Bottom - curY);
            d.FillRect(tray, VtrTheme.BgTray);
            d.Line(tray.X, tray.Y, tray.Right, tray.Y, VtrTheme.Border);

            float mx = tray.X + 52f;
            float my = tray.Y + 9f;
            float maxRight = tray.Right - 12f;

            if (ch.Members.Count == 0)
            {
                d.Text("当前频道暂无成员", new RectangleF(mx, tray.Y, maxRight - mx, tray.Height), 12f, VtrTheme.TextDim);
            }
            else
            {
                foreach (var m in ch.Members)
                {
                    float pw = MeasureMemberPillWidth(d, m.Name, m.Role, m.Talking);
                    if (mx > tray.X + 52f && mx + pw > maxRight)
                    {
                        mx = tray.X + 52f;
                        my += 34f;
                    }
                    var pill = new RectangleF(mx, my, Math.Min(pw, maxRight - mx), 28f);
                    d.BoxRounded(pill, VtrTheme.RadiusSm,
                        m.Talking ? VtrTheme.RxSoft : Color.FromArgb(20, 28, 43),
                        m.Talking ? VtrTheme.RxGreen : VtrTheme.Border, 1f);

                    float px = pill.X + 9f;
                    if (m.Talking)
                    {
                        d.EqBars(px, pill.Y + 8f, m.Level);
                        px += 16f;
                    }
                    else
                    {
                        d.Dot(px + 4f, pill.Y + 14f, 3.5f, VtrTheme.RxGreen);
                        px += 13f;
                    }

                    float nw = d.MeasureText(m.Name, 13f, bold: true) + 4f;
                    d.Text(m.Name, new RectangleF(px, pill.Y, nw, pill.Height), 13f, m.Talking ? VtrTheme.RxTalkingTxt : VtrTheme.TextMain, bold: true);
                    if (!string.IsNullOrEmpty(m.Role))
                        d.Text($"[{m.Role}]", new RectangleF(px + nw + 2f, pill.Y, Math.Max(0, pill.Right - px - nw - 6f), pill.Height), 11f, VtrTheme.TextDim);

                    mx += pill.Width + 8f;
                }
            }
        }
    }

    private static void DrawAudioDrawer(VtrDraw d, ShellState s, RectangleF bar)
    {
        d.FillRect(bar, VtrTheme.BgPanel);
        d.Line(bar.X, bar.Y, bar.Right, bar.Y, VtrTheme.Border);

        float x = bar.X + 16f;
        float hy = bar.Y + 8f;
        d.Text("音频自检", new RectangleF(x, hy, 58f, 30f), 12f, VtrTheme.TextSub, bold: true);
        x += 64f;

        string dspTxt = "全局音效: " + ShellState.EffectLabel(s.RadioEffect);
        float dspW = d.MeasureText(dspTxt, 12f, mono: true) + 10f;
        d.Text(dspTxt, new RectangleF(x, hy, dspW, 30f), 12f, VtrTheme.TextDim, mono: true);
        x += dspW + 8f;

        d.TactileButton(new RectangleF(x, hy, 96f, 30f), "测试音 440Hz", "click", "tone", VtrButtonStyle.Subtle, fontSize: 12f);
        x += 104f;
        d.TactileButton(new RectangleF(x, hy, 82f, 30f), "按住测麦", "mic-test", "", VtrButtonStyle.Subtle, hold: true, fontSize: 12f);

        d.TactileButton(new RectangleF(bar.Right - 134f, hy, 118f, 30f),
            s.AudioExpanded ? "收起设备 ▾" : "输入/输出设备 ▴", "toggle-audio-drawer", "", VtrButtonStyle.Subtle, fontSize: 12f);

        if (s.AudioExpanded)
        {
            d.Line(bar.X + 16f, bar.Y + 46f, bar.Right - 16f, bar.Y + 46f, VtrTheme.Border);
            float colW = (bar.Width - 44f) * 0.5f;
            d.DropdownField(new RectangleF(bar.X + 16f, bar.Y + 56f, colW, 60f), "输入设备 (麦克风)", "input");
            d.DropdownField(new RectangleF(bar.X + 28f + colW, bar.Y + 56f, colW, 60f), "输出设备 (耳机)", "output");
        }
    }

    private static List<ChannelView> BuildChannelViews(ShellState s)
    {
        var list = new List<ChannelView>();
        if (s.Live != null)
        {
            var byId = s.Live.Channels.ToDictionary(c => c.Id);
            foreach (var ch in s.Live.Channels)
            {
                bool joined = s.Live.Listening.Contains(ch.Id);
                bool isBcast = ch.Kind == "broadcast";
                bool isTx = !isBcast && s.Live.TxChannelId == ch.Id;
                string pendingOp = s.Live.PendingChannelId == ch.Id ? (s.Live.PendingOperation ?? "") : "";
                string? boundName = null;
                if (!isBcast && ch.Bindings.Length > 0 && byId.TryGetValue(ch.Bindings[0], out var bRow))
                    boundName = bRow.Name;

                var members = new List<(string Name, string Role, bool Talking, float Level)>();
                var seen = new HashSet<string>();
                foreach (var u in s.Live.Presence.Where(u => u.Online && u.Channels.Contains(ch.Id)))
                {
                    if (!seen.Add(u.UserId)) continue;
                    string id = u.Identities.FirstOrDefault() ?? "";
                    bool self = s.Live.Session is { } me && me.Identity == id;
                    float lv = s.MemberLevels.GetValueOrDefault(id);
                    bool talking = lv > 0.01f || (self && s.Talking);
                    members.Add((u.Name, u.Roles.Length > 0 ? u.Roles[0].Name : "无身份", talking, Math.Max(lv, self && s.Talking ? (s.MicLevel ?? 0.5f) : 0f)));
                }

                list.Add(new ChannelView(
                    ch.Id, ch.Name, ch.Kind, ch.Description, ch.SoftLimit,
                    ch.CanEnter, ch.CanTransmit, joined, isTx,
                    IsBcastActive: isBcast && joined,
                    PendingOp: pendingOp,
                    TxMediaReady: s.Live.TxMediaReady,
                    BoundBroadcastName: boundName,
                    Members: members));
            }
            return list;
        }

        // Demo 离线演示数据（忠实还原原型多状态效果）
        var demoRows = new (string Id, string Kind, string Desc, int Cap, string? Bound)[]
        {
            ("全体广播", "broadcast", "战区全员指挥广播与同步 BGM", 80, null),
            ("公共频道", "voice", "任务协调与公共通话", 80, "全体广播"),
            ("指挥频道", "voice", "小队长联席与战术协调", 20, "全体广播"),
        };
        foreach (var dr in demoRows)
        {
            bool isBcast = dr.Kind == "broadcast";
            bool joined = isBcast ? s.BroadcastBusy : s.JoinedChannels.Contains(dr.Id);
            bool isTx = !isBcast && s.Target == dr.Id && joined;
            var mems = new List<(string Name, string Role, bool Talking, float Level)>();
            for (int i = 0; i < s.Members.Count; i++)
            {
                if (s.MemberChannel(i) != dr.Id) continue;
                string st = s.MemberStatus(i);
                string role = s.MemberRoles.GetValueOrDefault(s.Members[i].Name)?.FirstOrDefault() is string r ? s.RoleLabel(r) : "无身份";
                mems.Add((s.Members[i].Name, role, st == "发射中", st == "发射中" ? 0.72f : 0f));
            }
            list.Add(new ChannelView(dr.Id, dr.Id, dr.Kind, dr.Desc, dr.Cap, true, true, joined, isTx, isBcast && s.BroadcastBusy, "", true, dr.Bound, mems));
        }
        return list;
    }
}
