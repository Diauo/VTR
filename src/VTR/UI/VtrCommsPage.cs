using System.Drawing;
using VTR.Localization;
using VTR.Services;

namespace VTR.UI;

/// <summary>
/// 通讯台渲染器：
///   - 顶部工具栏（已连台数 + 双击提示 + 展开/收起 + [管理员] 新建）
///   - 广播激活时吸顶显示迷你播控条
///   - 行内严格等宽对齐：[L 左 | C 中 | R 右] + 104px 发射状态槽 + [退出]
///   - 零右键：管理员可通过卡片右侧「管理」展开行内操作条
///   - 底部可折叠音频快捷条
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
        List<(string UserId, string Name, string Role, bool Talking, float Level)> Members);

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
        string titleStr = Loc.T("comms.title");
        float titleW = Math.Max(42f, d.MeasureText(titleStr, 15f, bold: true) + 6f);
        d.Text(titleStr, new RectangleF(tx, toolbar.Y, titleW, toolbarH), 15f, VtrTheme.TextMain, bold: true);
        tx += titleW + 8f;
        tx += d.BadgeTag(tx, toolbar.Y + 13f, Loc.F("comms.joined_badge", joinedVoiceCount), VtrTheme.RxSoft, VtrTheme.RxText) + 10f;

        float rx = toolbar.Right - 14f;
        if (s.Admin)
        {
            string addLbl = Loc.T("comms.new_channel");
            float addW = Math.Max(66f, d.MeasureText(addLbl, 12f, bold: true) + 20f);
            rx -= addW;
            var addBtn = new RectangleF(rx, toolbar.Y + 8f, addW, 30f);
            var addHit = d.AddHit(addBtn, "new-channel", "", addLbl);
            bool hov = d.IsHovered(addHit.Key);
            d.BoxRounded(addBtn, VtrTheme.RadiusSm, hov ? VtrTheme.AccentSoft : VtrTheme.BgCard, VtrTheme.Accent, 1f);
            d.Text(addLbl, addBtn, 12f, VtrTheme.Accent, bold: true, align: StringAlignment.Center);
            rx -= 6f;
        }
        rx -= 56f;
        d.TactileButton(new RectangleF(rx, toolbar.Y + 8f, 56f, 30f), Loc.T("comms.collapse_all"), "collapse-all-channels", "", VtrButtonStyle.Subtle, fontSize: 12f);
        rx -= 62f;
        d.TactileButton(new RectangleF(rx, toolbar.Y + 8f, 56f, 30f), Loc.T("comms.expand_all"), "expand-all-channels", "", VtrButtonStyle.Subtle, fontSize: 12f);

        if (rx - tx > 96f)
            d.Text(Loc.T("comms.hint"), new RectangleF(tx, toolbar.Y, rx - tx - 10f, toolbarH), 12f, VtrTheme.TextSub);

        // 2. 底部可折叠音频快捷条（收起 96px 含全局接收/麦克风输出双滑块 / 展开 172px 含设备选择）
        float audioH = s.AudioExpanded ? 172f : 96f;
        var audioBar = new RectangleF(ws.X, ws.Bottom - audioH, ws.Width, audioH);
        DrawAudioDrawer(d, s, audioBar);

        // 3. 中部可滚动频道列表
        var scrollArea = new RectangleF(ws.X, toolbar.Bottom, ws.Width, Math.Max(80f, ws.Height - toolbarH - audioH));
        float contentW = scrollArea.Width - 32f - VtrTheme.ScrollBarW;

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

        if (activeBcast.Id != null)
        {
            var deckRect = new RectangleF(x, y, contentW, 108f);
            if (d.IsVisible(deckRect)) DrawBroadcastMiniDeck(d, s, activeBcast, deckRect);
            y += 108f + 12f;
        }

        if (bcasts.Count > 0)
        {
            DrawSectionHeader(d, x, y, contentW, Loc.T("comms.section.broadcast"));
            y += 26f;
            foreach (var ch in bcasts)
            {
                float cardH = MeasureCardHeight(d, s, ch, contentW);
                var cardRect = new RectangleF(x, y, contentW, cardH);
                if (d.IsVisible(cardRect)) DrawChannelCard(d, s, ch, cardRect);
                y += cardH + 10f;
            }
            y += 4f;
        }

        DrawSectionHeader(d, x, y, contentW, Loc.T("comms.section.voice"));
        y += 26f;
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

    private static void DrawSectionHeader(VtrDraw d, float x, float y, float w, string left)
    {
        if (!d.IsVisible(new RectangleF(x, y, w, 22f))) return;
        d.Text(left, new RectangleF(x + 2f, y, w - 4f, 20f), 11.5f, VtrTheme.TextDim, bold: true);
    }

    private static void DrawBroadcastMiniDeck(VtrDraw d, ShellState s, ChannelView bcast, RectangleF rect)
    {
        d.FillGradientRounded(rect, VtrTheme.RadiusMd, VtrTheme.BcastDeckL, VtrTheme.BcastDeckR, 0f, VtrTheme.BcastPurple, 1f);

        float lx = rect.X + 14f;
        float topY = rect.Y + 12f;
        lx += d.BadgeTag(lx, topY + 6f, Loc.T("comms.bcast.console_tag"), VtrTheme.BcastPurple, Color.White) + 10f;
        d.Text(bcast.Name, new RectangleF(lx, topY, 200f, 32f), 15f, VtrTheme.TextMain, bold: true);

        float leaveW = 86f;
        float pageW = 92f;
        d.TactileButton(new RectangleF(rect.Right - 14f - leaveW - 8f - pageW, topY - 2f, pageW, 36f),
            Loc.T("nav.broadcast") + " →", "page", "broadcast", VtrButtonStyle.Bcast, fontSize: 12.5f);
        d.TactileButton(new RectangleF(rect.Right - 14f - leaveW, topY - 2f, leaveW, 36f),
            Loc.T("comms.bcast.leave"), "leave-channel", bcast.Id, VtrButtonStyle.Danger, fontSize: 12.5f);

        float row2Y = rect.Y + 56f;
        bool canCtrl = s.Live == null || s.CanControlBgm || s.BroadcastBusy;
        d.TactileButton(new RectangleF(rect.X + 14f, row2Y, 42f, 38f), "⏮", "click", "previous-track", VtrButtonStyle.Default, enabled: canCtrl);
        d.TactileButton(new RectangleF(rect.X + 64f, row2Y, 82f, 38f),
            s.BgmPlaying ? Loc.T("comms.bcast.pause") : Loc.T("comms.bcast.play"),
            "bgm", s.BgmPlaying ? "pause" : "play", VtrButtonStyle.Bcast, enabled: canCtrl);
        d.TactileButton(new RectangleF(rect.X + 154f, row2Y, 42f, 38f), "⏭", "click", "next-track", VtrButtonStyle.Default, enabled: canCtrl);

        float seekX = rect.X + 208f;
        float seekW = Math.Max(120f, rect.Right - seekX - 16f);
        string trackTitle = s.Live == null ? "01_Briefing_Dark_Ambient.ogg" : s.BgmTrackName;
        d.Text(trackTitle, new RectangleF(seekX, row2Y, seekW - 92f, 18f), 12f, VtrTheme.TextMain, bold: true);
        d.Text(s.Live == null ? "01:46 / 04:12" : s.BgmClock, new RectangleF(seekX + seekW - 92f, row2Y, 92f, 18f), 11f, VtrTheme.TextSub, mono: true, align: StringAlignment.Far);

        var seekHitRect = new RectangleF(seekX, row2Y + 18f, seekW, 20f);
        d.AddHit(seekHitRect, "bgm-seek", "", Loc.T("comms.bcast.seek_tip"), enabled: canCtrl, min: 0f, max: Math.Max(1f, s.BgmDurationMs));
        float prog = s.Live == null ? 0.42f : Math.Clamp(s.BgmProgress, 0f, 1f);
        var trk = new RectangleF(seekX, row2Y + 25f, seekW, 6f);
        d.FillRounded(trk, 3f, VtrTheme.BgInput);
        d.FillRounded(new RectangleF(trk.X, trk.Y, Math.Max(6f, trk.Width * prog), 6f), 3f, VtrTheme.BcastPurple);
        d.Dot(trk.X + trk.Width * prog, trk.Y + 3f, 5.5f, Color.White);
    }

    private static float MeasureCardHeight(VtrDraw d, ShellState s, ChannelView ch, float cardW)
    {
        float h = 62f;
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
                    bool isSelf = s.IsSelfUser(m.UserId);
                    int vol = isSelf ? s.MicVolume : s.UserVolume(m.UserId);
                    float pw = MeasureMemberPillWidth(d, m.Name, m.Role, m.Talking, vol, isSelf);
                    if (cx > 0f && cx + pw > availW) { rows++; cx = 0f; }
                    cx += pw + 8f;
                }
                h += 18f + rows * 34f;
            }
        }
        return h;
    }

    private static string FormatMemberVolBadge(int volumePct, bool isSelf)
    {
        if (volumePct == 100) return "";
        if (isSelf) return volumePct == 0 ? Loc.T("user_menu.self_muted") : $"麦{volumePct}%";
        return volumePct == 0 ? Loc.T("user_menu.muted_local") : $"{volumePct}%";
    }

    private static float MeasureMemberPillWidth(VtrDraw d, string name, string role, bool talking, int volumePct, bool isSelf)
    {
        float nw = d.MeasureText(name, 13f, bold: true);
        float rw = string.IsNullOrEmpty(role) ? 0f : d.MeasureText($"[{role}]", 11f) + 6f;
        string vBadge = FormatMemberVolBadge(volumePct, isSelf);
        float vw = vBadge.Length == 0 ? 0f : d.MeasureText(vBadge, 10.5f, bold: true, mono: true) + 12f;
        return MathF.Ceiling((talking ? 26f : 22f) + nw + rw + vw + 18f);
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

        if (ch.IsBcastActive)
            d.FillGradientRounded(card, VtrTheme.RadiusMd, Color.FromArgb(36, 26, 54), VtrTheme.BgCard, 0f, cardBorder, 1f);
        else if (ch.IsTx)
            d.FillGradientRounded(card, VtrTheme.RadiusMd, Color.FromArgb(40, 34, 24), VtrTheme.BgCard, 0f, cardBorder, 1f);
        else if (ch.Joined)
            d.FillGradientRounded(card, VtrTheme.RadiusMd, Color.FromArgb(18, 38, 36), VtrTheme.BgCard, 0f, cardBorder, 1f);
        else
            d.BoxRounded(card, VtrTheme.RadiusMd, VtrTheme.BgCard, cardBorder, 1f);

        d.FillRounded(new RectangleF(card.X, card.Y, 4f, card.Height), 2f, leftBar);

        var hdr = new RectangleF(card.X + 4f, card.Y, card.Width - 4f, 62f);
        var hdrHit = d.AddHit(hdr, "select-channel", ch.Id, ch.Name, enabled: ch.CanEnter,
            doubleClickAction: "activate-channel", doubleClickValue: ch.Id);
        if (ch.CanEnter && d.IsHovered(hdrHit.Key))
        {
            d.FillRect(hdr, Color.FromArgb(8, 255, 255, 255));
            if (d.VrMode) d.StrokeRect(new RectangleF(hdr.X + 1f, hdr.Y + 1f, hdr.Width - 2f, hdr.Height - 2f), VtrTheme.Accent, 2f);
        }

        var expRect = new RectangleF(hdr.X + 10f, hdr.Y + 14f, 34f, 34f);
        var expHit = d.AddHit(expRect, "toggle-channel-expand", ch.Id, Loc.T("comms.card.expand_tip"));
        bool expHov = d.IsHovered(expHit.Key);
        d.BoxRounded(expRect, VtrTheme.RadiusSm, Color.FromArgb(15, 21, 33), expHov ? VtrTheme.Accent : VtrTheme.Border, expHov && d.VrMode ? 2f : 1f);
        bool expanded = !s.CollapsedChannel(ch.Id);
        d.DrawIcon(expanded ? VtrIcon.ChevronDown : VtrIcon.ChevronRight,
            new RectangleF(expRect.X + 10f, expRect.Y + 10f, 14f, 14f), expHov ? Color.White : VtrTheme.TextSub, 1.8f);

        float rightEdge = hdr.Right - 12f;
        float btnY = hdr.Y + 12f;
        float btnH = VtrTheme.MinButtonH;

        if (s.Admin)
        {
            rightEdge -= 48f;
            bool admOpen = s.ExpandedAdminChannelId == ch.Id;
            d.TactileButton(new RectangleF(rightEdge, btnY, 48f, btnH), Loc.T("comms.card.manage"), "toggle-channel-admin", ch.Id,
                admOpen ? VtrButtonStyle.Primary : VtrButtonStyle.Subtle, fontSize: 12f);
            rightEdge -= 8f;
        }

        bool busyPending = ch.PendingOp.Length > 0;
        if (ch.Kind == "voice" && ch.Joined)
        {
            rightEdge -= 64f;
            d.TactileButton(new RectangleF(rightEdge, btnY, 64f, btnH),
                ch.PendingOp == "leave" ? Loc.T("comms.card.leaving") : Loc.T("comms.card.leave"), "leave-channel", ch.Id,
                VtrButtonStyle.Danger, enabled: !busyPending, fontSize: 13f);
            rightEdge -= 8f;

            // 固定宽度 104px 发射状态槽（严格等宽对齐）
            rightEdge -= VtrTheme.TxSlotW;
            if (ch.IsTx)
            {
                string txTxt = !ch.TxMediaReady ? Loc.T("comms.card.tx_connecting") : Loc.T("comms.card.tx_active");
                d.TactileButton(new RectangleF(rightEdge, btnY, VtrTheme.TxSlotW, btnH), txTxt,
                    "noop", ch.Id, VtrButtonStyle.TxActiveLocked, enabled: false, fontSize: 12.5f);
            }
            else
            {
                string txTxt = ch.PendingOp == "select" ? Loc.T("comms.card.tx_switching") : Loc.T("comms.card.tx_switch");
                d.TactileButton(new RectangleF(rightEdge, btnY, VtrTheme.TxSlotW, btnH), txTxt,
                    "activate-channel", ch.Id, VtrButtonStyle.Tx, enabled: !busyPending && ch.CanTransmit, fontSize: 13f);
            }
            rightEdge -= 8f;

            float panW = 132f;
            rightEdge -= panW;
            string pan = s.ChannelPan(ch.Id);
            d.SegmentedGroup(new RectangleF(rightEdge, btnY, panW, btnH),
            [
                new("L " + Loc.T("comms.pan.left"), "channel-pan", ch.Id + "|left", pan == "left"),
                new("C " + Loc.T("comms.pan.center"), "channel-pan", ch.Id + "|center", pan == "center"),
                new("R " + Loc.T("comms.pan.right"), "channel-pan", ch.Id + "|right", pan == "right"),
            ], fontSize: 12f, mono: true);
            rightEdge -= 10f;
        }
        else if (ch.Kind == "voice" && !ch.Joined && ch.CanEnter)
        {
            float joinTxW = 84f;
            rightEdge -= joinTxW;
            d.TactileButton(new RectangleF(rightEdge, btnY, joinTxW, btnH),
                ch.PendingOp == "select" ? Loc.T("comms.card.tx_switching") : Loc.T("comms.card.join"), "activate-channel", ch.Id,
                VtrButtonStyle.Default, enabled: !busyPending && ch.CanTransmit && !s.BroadcastBusy, fontSize: 13f);
            rightEdge -= 8f;

            float listenW = 64f;
            rightEdge -= listenW;
            d.TactileButton(new RectangleF(rightEdge, btnY, listenW, btnH),
                ch.PendingOp == "join" ? Loc.T("comms.card.joining") : Loc.T("comms.card.listen"), "join-listen-channel", ch.Id,
                VtrButtonStyle.Subtle, enabled: !busyPending && !s.BroadcastBusy, fontSize: 12.5f);
            rightEdge -= 10f;
        }
        else if (ch.Kind == "broadcast" && ch.CanEnter)
        {
            float bW = 92f;
            rightEdge -= bW;
            if (ch.IsBcastActive)
                d.TactileButton(new RectangleF(rightEdge, btnY, bW, btnH),
                    ch.PendingOp == "leave" ? Loc.T("comms.bcast.leaving") : Loc.T("comms.bcast.leave"),
                    "leave-channel", ch.Id, VtrButtonStyle.Danger, enabled: !busyPending);
            else
                d.TactileButton(new RectangleF(rightEdge, btnY, bW, btnH),
                    ch.PendingOp == "select" ? Loc.T("comms.bcast.entering") : Loc.T("comms.bcast.enter"),
                    "activate-channel", ch.Id, VtrButtonStyle.Default, enabled: !busyPending);
            rightEdge -= 10f;
        }

        // 标题与状态徽章
        float titleX = expRect.Right + 10f;
        float titleMaxW = Math.Max(80f, rightEdge - titleX);
        Color titleColor = ch.CanEnter ? VtrTheme.TextMain : VtrTheme.TextDim;

        float nameW = Math.Min(titleMaxW, d.MeasureText(ch.Name, 15f, bold: true) + 6f);
        d.Text(ch.Name, new RectangleF(titleX, hdr.Y + 9f, nameW, 22f), 15f, titleColor, bold: true);

        float tagX = titleX + nameW + 6f;
        if (ch.IsBcastActive && tagX + 64f <= rightEdge)
            tagX += d.BadgeTag(tagX, hdr.Y + 10f, Loc.T("comms.card.tag_bcast"), VtrTheme.BcastPurple, Color.White) + 6f;
        else if (ch.PendingOp.Length > 0 && tagX + 56f <= rightEdge)
        {
            string pLabel = ch.PendingOp switch
            {
                "join" => Loc.T("comms.card.joining"),
                "leave" => Loc.T("comms.card.leaving"),
                _ => Loc.T("comms.card.tx_switching"),
            };
            tagX += d.BadgeTag(tagX, hdr.Y + 10f, pLabel, VtrTheme.TxSoft, VtrTheme.TxBright, VtrTheme.TxAmber) + 6f;
        }
        else if (ch.IsTx && tagX + 50f <= rightEdge)
            tagX += d.BadgeTag(tagX, hdr.Y + 10f, ch.TxMediaReady ? Loc.T("comms.card.tag_tx") : Loc.T("comms.card.tx_connecting"), VtrTheme.TxAmber, VtrTheme.DarkInkAlt) + 6f;
        else if (ch.Joined && tagX + 50f <= rightEdge)
            tagX += d.BadgeTag(tagX, hdr.Y + 10f, Loc.T("comms.card.tag_rx"), VtrTheme.RxSoft, VtrTheme.RxText, VtrTheme.RxBorder) + 6f;

        if (!string.IsNullOrEmpty(ch.BoundBroadcastName) && tagX + 64f <= rightEdge)
            d.BadgeTag(tagX, hdr.Y + 10f, Loc.F("comms.card.tag_bound", ch.BoundBroadcastName), VtrTheme.BcastSoft, VtrTheme.BcastText, VtrTheme.BcastBorder);

        bool overSoft = ch.SoftLimit > 0 && ch.Members.Count > ch.SoftLimit;
        string countStr = ch.SoftLimit > 0 ? Loc.F("comms.card.members_count", ch.Members.Count, ch.SoftLimit) : $"{ch.Members.Count}";
        float cntW = d.MeasureText(countStr, 12f, mono: true) + 6f;
        d.Text(countStr, new RectangleF(titleX, hdr.Y + 35f, cntW, 18f), 12f, overSoft ? VtrTheme.DangerRed : VtrTheme.TextSub, mono: true);
        if (titleMaxW - cntW > 20f && !string.IsNullOrEmpty(ch.Description))
            d.Text("·  " + ch.Description,
                new RectangleF(titleX + cntW + 2f, hdr.Y + 35f, titleMaxW - cntW - 2f, 18f), 12f, VtrTheme.TextSub);

        float curY = hdr.Bottom;

        if (s.Admin && s.ExpandedAdminChannelId == ch.Id)
        {
            var admBar = new RectangleF(card.X + 4f, curY, card.Width - 4f, 42f);
            d.FillRect(admBar, Color.FromArgb(16, 22, 34));
            d.Line(admBar.X, admBar.Y, admBar.Right, admBar.Y, VtrTheme.Border);
            float ax = admBar.X + 54f;
            float ay = admBar.Y + 6f;
            d.TactileButton(new RectangleF(ax, ay, 64f, 30f), Loc.T("comms.card.admin_edit"), "edit-channel", ch.Id, VtrButtonStyle.Subtle, fontSize: 12f);
            d.TactileButton(new RectangleF(ax + 72f, ay, 64f, 30f), Loc.T("comms.card.admin_up"), "channel-up", ch.Id, VtrButtonStyle.Subtle, fontSize: 12f);
            d.TactileButton(new RectangleF(ax + 144f, ay, 64f, 30f), Loc.T("comms.card.admin_down"), "channel-down", ch.Id, VtrButtonStyle.Subtle, fontSize: 12f);
            d.TactileButton(new RectangleF(ax + 216f, ay, 64f, 30f), Loc.T("comms.card.admin_delete"), "delete-channel", ch.Id, VtrButtonStyle.Danger, fontSize: 12f);
            curY += 42f;
        }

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
                d.Text(Loc.T("comms.card.empty"), new RectangleF(mx, tray.Y, maxRight - mx, tray.Height), 12f, VtrTheme.TextDim);
            }
            else
            {
                foreach (var m in ch.Members)
                {
                    bool isSelf = s.IsSelfUser(m.UserId);
                    int vol = isSelf ? s.MicVolume : s.UserVolume(m.UserId);
                    float pw = MeasureMemberPillWidth(d, m.Name, m.Role, m.Talking, vol, isSelf);
                    if (mx > tray.X + 52f && mx + pw > maxRight)
                    {
                        mx = tray.X + 52f;
                        my += 34f;
                    }
                    var pill = new RectangleF(mx, my, Math.Min(pw, maxRight - mx), 28f);
                    var mHit = d.AddHit(pill, d.VrMode ? "vr-user-item" : "user-item", m.UserId, m.Name);
                    bool selected = (!d.VrMode || s.MenuKey == "user-menu") && s.SelectedUsers.Contains(m.UserId);
                    bool hov = d.IsHovered(mHit.Key);
                    Color pBg = selected ? VtrTheme.AccentSoft
                        : m.Talking ? VtrTheme.RxSoft
                        : hov ? VtrTheme.BgCardHover
                        : Color.FromArgb(20, 28, 43);
                    Color pBorder = selected ? VtrTheme.Accent
                        : hov && d.VrMode ? VtrTheme.Accent
                        : m.Talking ? VtrTheme.RxGreen
                        : hov ? VtrTheme.BorderStrong
                        : VtrTheme.Border;
                    d.BoxRounded(pill, VtrTheme.RadiusSm, pBg, pBorder, selected || (hov && d.VrMode) ? 1.5f : 1f);

                    float px = pill.X + 9f;
                    if (m.Talking)
                    {
                        d.EqBars(px, pill.Y + 8f, m.Level);
                        px += 16f;
                    }
                    else
                    {
                        d.Dot(px + 4f, pill.Y + 14f, 3.5f, selected ? VtrTheme.Accent : VtrTheme.RxGreen);
                        px += 13f;
                    }

                    float volReserve = 0f;
                    string volLabel = FormatMemberVolBadge(vol, isSelf);
                    if (volLabel.Length > 0)
                    {
                        volReserve = MathF.Ceiling(d.MeasureText(volLabel, 10.5f, bold: true, mono: true)) + 10f;
                    }

                    float nw = d.MeasureText(m.Name, 13f, bold: true) + 4f;
                    float nameAvail = Math.Max(24f, pill.Right - px - volReserve - 6f);
                    float drawnNw = Math.Min(nw, nameAvail);
                    d.Text(m.Name, new RectangleF(px, pill.Y, drawnNw, pill.Height), 13f,
                        selected ? Color.White : m.Talking ? VtrTheme.RxTalkingTxt : VtrTheme.TextMain, bold: true);

                    float rxRole = px + drawnNw + 2f;
                    float roleAvail = Math.Max(0f, pill.Right - rxRole - volReserve - 6f);
                    if (!string.IsNullOrEmpty(m.Role) && roleAvail > 16f)
                        d.Text($"[{m.Role}]", new RectangleF(rxRole, pill.Y, roleAvail, pill.Height), 11f, VtrTheme.TextDim);

                    if (vol != 100)
                    {
                        d.Text(volLabel, new RectangleF(pill.Right - volReserve - 4f, pill.Y, volReserve, pill.Height), 10.5f,
                            vol == 0 ? VtrTheme.DangerRed : (vol > 100 ? VtrTheme.TxAmber : VtrTheme.Accent),
                            bold: true, mono: true, align: StringAlignment.Far);
                    }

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
        string title = Loc.T("comms.audio.title");
        float tw = Math.Max(34f, d.MeasureText(title, 12f, bold: true) + 6f);
        d.Text(title, new RectangleF(x, hy, tw, 30f), 12f, VtrTheme.TextSub, bold: true);
        x += tw + 8f;

        string dspTxt = Loc.F("comms.audio.dsp", s.RadioEffect switch
        {
            "walkie" => Loc.T("settings.dsp.walkie"),
            "combine" => Loc.T("settings.dsp.combine"),
            _ => Loc.T("settings.dsp.off"),
        });
        float dspW = d.MeasureText(dspTxt, 12f, mono: true) + 10f;
        d.Text(dspTxt, new RectangleF(x, hy, dspW, 30f), 12f, VtrTheme.TextDim, mono: true);
        x += dspW + 8f;

        d.TactileButton(new RectangleF(x, hy, 68f, 30f), Loc.T("comms.audio.tone"), "click", "tone", VtrButtonStyle.Subtle, fontSize: 12f);
        x += 76f;
        d.TactileButton(new RectangleF(x, hy, 64f, 30f), Loc.T("comms.audio.mic"), "mic-test", "", VtrButtonStyle.Subtle, hold: true, fontSize: 12f);

        d.TactileButton(new RectangleF(bar.Right - 96f, hy, 80f, 30f),
            s.AudioExpanded ? Loc.T("comms.audio.devices_close") : Loc.T("comms.audio.devices_open"),
            "toggle-audio-drawer", "", VtrButtonStyle.Subtle, fontSize: 12f);

        // 常驻双增益滑块：全局接收音量（0%-300%）+ 麦克风输出音量（0%-300%）并排展示
        float gainY = bar.Y + 46f;
        float gainColW = (bar.Width - 48f) * 0.5f;
        string gVal = s.GlobalVolume == 0 ? $"{Loc.T("user_menu.muted_local")} (0%)" : $"{s.GlobalVolume}%";
        string mVal = s.MicVolume == 0 ? $"{Loc.T("user_menu.self_muted")} (0%)" : $"{s.MicVolume}%";
        d.SliderRow(new RectangleF(bar.X + 16f, gainY, gainColW, 44f), Loc.T("comms.audio.global_vol"), "global-volume", 0f, 300f, valueOverride: gVal, baselineMark: 100f);
        d.SliderRow(new RectangleF(bar.X + 32f + gainColW, gainY, gainColW, 44f), Loc.T("comms.audio.mic_vol"), "mic-volume", 0f, 300f, valueOverride: mVal, baselineMark: 100f);

        if (s.AudioExpanded)
        {
            d.Line(bar.X + 16f, bar.Y + 96f, bar.Right - 16f, bar.Y + 96f, VtrTheme.Border);
            float colW = (bar.Width - 44f) * 0.5f;
            d.DropdownField(new RectangleF(bar.X + 16f, bar.Y + 104f, colW, 60f), Loc.T("comms.audio.input"), "input");
            d.DropdownField(new RectangleF(bar.X + 28f + colW, bar.Y + 104f, colW, 60f), Loc.T("comms.audio.output"), "output");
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

                var members = new List<(string UserId, string Name, string Role, bool Talking, float Level)>();
                var seen = new HashSet<string>();
                foreach (var u in s.Live.Presence.Where(u => u.Online && u.Channels.Contains(ch.Id)))
                {
                    if (!seen.Add(u.UserId)) continue;
                    string id = u.Identities.FirstOrDefault() ?? "";
                    bool self = s.Live.Session is { } me && me.Identity == id;
                    float lv = s.MemberLevels.GetValueOrDefault(id);
                    bool talking = lv > 0.01f || (self && s.Talking);
                    members.Add((u.UserId, u.Name, u.Roles.Length > 0 ? u.Roles[0].Name : "", talking, Math.Max(lv, self && s.Talking ? (s.MicLevel ?? 0.5f) : 0f)));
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

        // Demo 模式构造
        var demoRows = new (string Id, string Kind, string Desc, int Cap, string? Bound)[]
        {
            ("全体广播", "broadcast", "全员指挥广播与同步 BGM", 80, null),
            ("公共频道", "voice", "公共通话与任务协调", 80, "全体广播"),
            ("指挥频道", "voice", "小队长联席通话", 20, "全体广播"),
        };
        foreach (var dr in demoRows)
        {
            bool isBcast = dr.Kind == "broadcast";
            bool joined = isBcast ? s.BroadcastBusy : s.JoinedChannels.Contains(dr.Id);
            bool isTx = !isBcast && s.Target == dr.Id && joined;
            var mems = new List<(string UserId, string Name, string Role, bool Talking, float Level)>();
            for (int i = 0; i < s.Members.Count; i++)
            {
                if (s.MemberChannel(i) != dr.Id) continue;
                string st = s.MemberStatus(i);
                string role = s.MemberRoles.GetValueOrDefault(s.Members[i].Name)?.FirstOrDefault() is string r ? s.RoleLabel(r) : "";
                mems.Add((s.Members[i].Name, s.Members[i].Name, role, st == "发射中", st == "发射中" ? 0.72f : 0f));
            }
            list.Add(new ChannelView(dr.Id, dr.Id, dr.Kind, dr.Desc, dr.Cap, true, true, joined, isTx, isBcast && s.BroadcastBusy, "", true, dr.Bound, mems));
        }
        return list;
    }
}
