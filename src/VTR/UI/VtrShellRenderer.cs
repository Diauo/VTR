using System.Drawing;
using VTR.Localization;

namespace VTR.UI;

/// <summary>
/// VTR 四区固定骨架渲染器：
///   1. 顶栏 48px（应用图标进关于页 + 状态胶囊 + 桌面端自绘 最小化/最大化/关闭 按钮）
///   2. 左侧导航 Rail 76px（通讯 / 广播 / VR / 设置 / 权限[管理]）
///   3. 主工作区 + 右侧可折叠名册 268px（窄屏与 VR 手背模式为浮层抽屉）
///   4. 底部常驻 70px 收发总控条
/// </summary>
public static class VtrShellRenderer
{
    public const float WinControlsTotalW = 122f; // 3×38 + 2×4

    public static void Draw(VtrDraw d)
    {
        var s = d.State;

        // 1. 顶栏（48px）
        DrawTopBar(d, s);

        // 2. 底部常驻总控条（70px）
        var dockRect = new RectangleF(0, d.Height - VtrTheme.DockH, d.Width, VtrTheme.DockH);
        DrawTransceiverDock(d, s, dockRect);

        // 3. 中部主体区域
        float bodyY = VtrTheme.TopBarH;
        float bodyH = Math.Max(120f, d.Height - VtrTheme.TopBarH - VtrTheme.DockH);

        var navRect = new RectangleF(0, bodyY, VtrTheme.NavRailW, bodyH);
        DrawNavRail(d, s, navRect);

        bool rosterOpen = d.VrMode ? s.VrRosterOpen : s.RosterOpen;
        bool overlayRoster = d.VrMode || d.Width < 1020f;
        bool dockedRoster = rosterOpen && !overlayRoster && s.Page != "roles";
        float wsX = VtrTheme.NavRailW;
        float wsW = Math.Max(240f, d.Width - VtrTheme.NavRailW - (dockedRoster ? VtrTheme.RosterW : 0f));
        var wsRect = new RectangleF(wsX, bodyY, wsW, bodyH);

        d.PushClip(wsRect);
        DrawWorkspacePage(d, s, wsRect);
        d.PopClip();

        // 4. 右侧可折叠名册
        if (rosterOpen && s.Page != "roles")
        {
            var rosterRect = new RectangleF(d.Width - VtrTheme.RosterW, bodyY, VtrTheme.RosterW, bodyH);
            if (overlayRoster)
                d.FillRect(new RectangleF(rosterRect.X - 10f, bodyY, 10f, bodyH), Color.FromArgb(140, 2, 4, 8));
            DrawRosterPanel(d, s, rosterRect);
        }

        // 5. 自绘下拉菜单弹层
        if (s.MenuKey.Length > 0 && s.Live?.Reconnecting != true && s.Modal.Length == 0)
            DrawDropdownOverlay(d, s);

        // 6. 弹窗与断线重连遮罩（桌面端在遮罩上方保留最小化/最大化/关闭按钮）
        bool hasModal = s.Modal.Length > 0 || s.Live?.Reconnecting == true;
        if (hasModal)
        {
            DrawModalOverlay(d, s);
            if (!d.VrMode) DrawWindowControls(d, s);
        }

        // 7. 顶部居中 Toast 提示
        if (s.Toast.Length > 0 && DateTime.UtcNow < s.ToastUntil)
            DrawToast(d, s.Toast);

        // 8. 无边框桌面窗口 1px 外描边（非最大化时清晰区分桌面背景）
        if (!d.VrMode && !s.WindowMaximized)
            d.StrokeRect(new RectangleF(0.5f, 0.5f, d.Width - 1f, d.Height - 1f), VtrTheme.BorderStrong, 1f);
    }

    private static void DrawTopBar(VtrDraw d, ShellState s)
    {
        var bar = new RectangleF(0, 0, d.Width, VtrTheme.TopBarH);
        d.FillGradientRect(bar, VtrTheme.BgTopStart, VtrTheme.BgTopEnd, 0f);
        d.Line(0, VtrTheme.TopBarH - 1f, d.Width, VtrTheme.TopBarH - 1f, VtrTheme.Border);

        // 先排布右侧窗口按钮与状态胶囊，从而精准测算左上角 app.full_name 可用自适应宽度
        float rx = d.Width - 10f;
        if (!d.VrMode)
        {
            DrawWindowControls(d, s);
            rx = d.Width - WinControlsTotalW - 18f;
            d.Line(rx + 6f, 12f, rx + 6f, VtrTheme.TopBarH - 12f, VtrTheme.Border);
            rx -= 6f;
        }

        float py = 8f;
        float ph = 32f;

        // 4) 名册开关胶囊
        int onlineCount = CountOnlineUsers(s);
        string rosterLbl = Loc.T("top.roster");
        string onlineStr = Loc.F("top.online_count", onlineCount);
        float rosterW = Math.Max(92f, d.MeasureText(rosterLbl, 12f, bold: true) + d.MeasureText(onlineStr, 12f, mono: true) + 28f);
        rx -= rosterW;
        bool rosterVisible = (d.VrMode ? s.VrRosterOpen : s.RosterOpen) && s.Page != "roles";
        DrawTopPill(d, new RectangleF(rx, py, rosterW, ph),
            d.VrMode ? "toggle-vr-roster" : "toggle-roster", "", rosterLbl,
            dotColor: null,
            textLeft: rosterLbl,
            textAccent: onlineStr,
            accentColor: VtrTheme.RxGreen,
            active: rosterVisible);
        rx -= 8f;

        // 3) VR 状态胶囊
        string lDist = s.LeftDistance is float lf ? lf.ToString("0.00") + "m" : "—";
        string rDist = s.RightDistance is float rf ? rf.ToString("0.00") + "m" : "—";
        string vrDetail = s.VrReady ? $"L:{lDist} R:{rDist}" : (s.Live == null ? "L:0.34m R:0.18m" : Loc.T("top.vr_offline"));
        string vrTitle = Loc.T("top.vr");
        float vrW = Math.Max(142f, d.MeasureText(vrTitle, 12f, bold: true) + d.MeasureText(vrDetail, 12f, mono: true) + 42f);
        rx -= vrW;
        bool vrOk = s.Live == null || s.VrReady;
        DrawTopPill(d, new RectangleF(rx, py, vrW, ph),
            "page", "vr", Loc.T("nav.vr"),
            dotColor: vrOk ? VtrTheme.RxGreen : VtrTheme.TextDim,
            textLeft: vrTitle,
            textAccent: vrDetail,
            accentColor: VtrTheme.TextSub,
            active: s.Page == "vr");
        rx -= 8f;

        // 2) 连接状态胶囊
        bool connected = s.Live == null || (s.Live.Connected && !s.Live.Reconnecting && !s.MediaReconnecting);
        string connLabel = s.Live == null ? Loc.T("top.conn.online")
            : s.BgmOffline ? Loc.T("top.conn.offline_bgm")
            : s.Live.Reconnecting || s.MediaReconnecting ? Loc.T("top.conn.reconnecting")
            : s.Live.Connected ? Loc.T("top.conn.online") : Loc.T("top.conn.disconnected");
        string pingStr = s.Live == null ? "22ms" : (s.PingMs is int p ? p + "ms" : "—");
        float connW = Math.Max(94f, d.MeasureText(connLabel, 12f, bold: true) + d.MeasureText(pingStr, 12f, mono: true) + 40f);
        rx -= connW;
        DrawTopPill(d, new RectangleF(rx, py, connW, ph),
            "modal", connected ? "disconnect" : "login", Loc.T("top.conn.refresh_tip"),
            dotColor: connected ? VtrTheme.RxGreen : VtrTheme.DangerRed,
            textLeft: connLabel,
            textAccent: pingStr,
            accentColor: connected ? VtrTheme.RxGreen : VtrTheme.DangerText,
            active: false);
        rx -= 8f;

        // 1) 呼号与账号胶囊
        string callsign = s.Live?.Session?.Callsign ?? s.Fields.GetValueOrDefault("callsign", "");
        if (string.IsNullOrWhiteSpace(callsign)) callsign = Loc.T("top.conn.disconnected");
        float userW = Math.Clamp(d.MeasureText(callsign, 12f, bold: true) + 38f, 76f, 156f);
        rx -= userW;
        if (rx > 120f)
        {
            DrawTopPill(d, new RectangleF(rx, py, userW, ph),
                "modal", s.Live?.Connected == true ? "account" : "login", Loc.T("top.callsign_tip"),
                dotColor: s.Live == null || s.Live.Connected ? VtrTheme.RxGreen : VtrTheme.TextDim,
                textLeft: callsign,
                textAccent: "",
                accentColor: VtrTheme.TextSub,
                active: s.Modal is "account" or "login");
            rx -= 10f;
        }
        else
        {
            rx += userW;
        }

        // 左上角：应用图标 + app.full_name（按文案宽度自适应）+ 当前身份徽标
        string brandText = Loc.T("app.full_name");
        string roleText = s.OwnRole;
        float titleW = MathF.Ceiling(d.MeasureText(brandText, 14f, bold: true)) + 6f;
        float roleTagW = MathF.Ceiling(d.MeasureText(roleText, 11f, bold: true, mono: true)) + 14f;
        float maxBrandW = Math.Max(120f, rx - 10f);
        bool showRole = 40f + titleW + roleTagW + 14f <= maxBrandW;
        float shownTitleW = Math.Min(titleW, Math.Max(48f, maxBrandW - 44f - (showRole ? roleTagW + 8f : 0f)));
        float brandW = Math.Min(maxBrandW, 40f + shownTitleW + (showRole ? roleTagW + 12f : 6f));

        var brandRect = new RectangleF(10f, 6f, brandW, 36f);
        var brandHit = d.AddHit(brandRect, "page", "about", Loc.T("top.about_tip"));
        bool brandActive = s.Page == "about";
        bool brandHover = d.IsHovered(brandHit.Key);
        if (brandActive)
            d.BoxRounded(brandRect, VtrTheme.RadiusSm, VtrTheme.AccentSoft, VtrTheme.Accent, 1f);
        else if (brandHover)
            d.BoxRounded(brandRect, VtrTheme.RadiusSm, VtrTheme.BgCard, VtrTheme.BorderStrong, 1f);

        var iconRect = new RectangleF(brandRect.X + 4f, brandRect.Y + 4f, 28f, 28f);
        VtrAssets.DrawAppLogo(d, iconRect);

        float bx = iconRect.Right + 8f;
        d.Text(brandText, new RectangleF(bx, brandRect.Y, shownTitleW, brandRect.Height), 14f, VtrTheme.TextMain, bold: true);
        if (showRole)
            d.BadgeTag(bx + shownTitleW + 4f, brandRect.Y + 8f, roleText, Color.FromArgb(23, 33, 51), VtrTheme.TextSub);
    }

    /// <summary>无边框窗口右上角自绘 最小化 / 最大化(还原) / 关闭 按钮（仅桌面端）。</summary>
    private static void DrawWindowControls(VtrDraw d, ShellState s)
    {
        float btnW = 38f, btnH = 32f, gap = 4f;
        float y = 8f;
        float xClose = d.Width - 10f - btnW;
        float xMax = xClose - gap - btnW;
        float xMin = xMax - gap - btnW;

        DrawWinBtn(d, new RectangleF(xMin, y, btnW, btnH), "win-min", Loc.T("win.minimize"), isClose: false, (g, rc, c) =>
        {
            float cy = rc.Y + rc.Height * 0.5f + 1f;
            d.Line(rc.X + 13f, cy, rc.Right - 13f, cy, c, 1.5f);
        });

        DrawWinBtn(d, new RectangleF(xMax, y, btnW, btnH), "win-max",
            s.WindowMaximized ? Loc.T("win.restore") : Loc.T("win.maximize"), isClose: false, (g, rc, c) =>
        {
            if (s.WindowMaximized)
            {
                d.StrokeRect(new RectangleF(rc.X + 15f, rc.Y + 10f, 8.5f, 8.5f), c, 1.4f);
                d.FillRect(new RectangleF(rc.X + 13f, rc.Y + 12.5f, 8.5f, 8.5f), VtrTheme.BgTopEnd);
                d.StrokeRect(new RectangleF(rc.X + 13f, rc.Y + 12.5f, 8.5f, 8.5f), c, 1.4f);
            }
            else
            {
                d.StrokeRect(new RectangleF(rc.X + 13.5f, rc.Y + 10.5f, 11f, 11f), c, 1.5f);
            }
        });

        DrawWinBtn(d, new RectangleF(xClose, y, btnW, btnH), "win-close", Loc.T("win.close"), isClose: true, (g, rc, c) =>
        {
            float padX = 14f, padY = 11f;
            d.Line(rc.X + padX, rc.Y + padY, rc.Right - padX, rc.Bottom - padY, c, 1.6f);
            d.Line(rc.Right - padX, rc.Y + padY, rc.X + padX, rc.Bottom - padY, c, 1.6f);
        });
    }

    private static void DrawWinBtn(VtrDraw d, RectangleF r, string action, string tip, bool isClose, Action<Graphics, RectangleF, Color> glyph)
    {
        var hit = d.AddHit(r, action, "", tip);
        bool hov = d.IsHovered(hit.Key);
        Color bg = hov ? (isClose ? VtrTheme.DangerRed : VtrTheme.BgCardHover) : Color.Transparent;
        Color border = hov ? (isClose ? VtrTheme.DangerRed : VtrTheme.BorderStrong) : Color.Transparent;
        Color fg = hov ? Color.White : VtrTheme.TextSub;
        if (hov) d.BoxRounded(r, VtrTheme.RadiusSm, bg, border, 1f);
        glyph(d.Graphics, r, fg);
    }

    private static void DrawTopPill(VtrDraw d, RectangleF rect, string action, string value, string label,
        Color? dotColor, string textLeft, string textAccent, Color accentColor, bool active)
    {
        var hit = d.AddHit(rect, action, value, label);
        bool hover = d.IsHovered(hit.Key);
        Color bg = active ? VtrTheme.AccentSoft : hover ? VtrTheme.BgCardHover : VtrTheme.BgCard;
        Color border = active || (hover && d.VrMode) ? VtrTheme.Accent : hover ? VtrTheme.BorderStrong : VtrTheme.Border;
        d.BoxRounded(rect, VtrTheme.RadiusSm, bg, border, hover && d.VrMode ? 2f : 1f);

        float x = rect.X + 10f;
        if (dotColor is { } dc)
        {
            d.Dot(x + 4f, rect.Y + rect.Height * 0.5f, 4f, dc);
            x += 14f;
        }
        float leftW = d.MeasureText(textLeft, 12f, bold: true) + 4f;
        float avail = Math.Max(0f, rect.Right - 10f - x);
        if (string.IsNullOrEmpty(textAccent))
        {
            d.Text(textLeft, new RectangleF(x, rect.Y, avail, rect.Height), 12f, VtrTheme.TextMain, bold: true);
        }
        else
        {
            float accentNeed = d.MeasureText(textAccent, 12f, mono: true) + 2f;
            float leftShown = Math.Min(leftW, Math.Max(26f, avail - Math.Min(accentNeed, avail * 0.70f) - 6f));
            float accentW = Math.Max(0f, avail - leftShown - 4f);
            d.Text(textLeft, new RectangleF(x, rect.Y, leftShown, rect.Height), 12f, VtrTheme.TextMain, bold: true);
            d.Text(textAccent, new RectangleF(x + leftShown + 4f, rect.Y, accentW, rect.Height), 12f, accentColor, mono: true, align: StringAlignment.Far);
        }
    }

    private static void DrawNavRail(VtrDraw d, ShellState s, RectangleF rail)
    {
        d.FillRect(rail, VtrTheme.BgNav);
        d.Line(rail.Right - 1f, rail.Top, rail.Right - 1f, rail.Bottom, VtrTheme.Border);

        var items = new List<(string Page, string Label, VtrIcon Icon, bool Badge)>
        {
            ("lobby", Loc.T("nav.comms"), VtrIcon.Comms, false),
            ("broadcast", Loc.T("nav.broadcast"), VtrIcon.Broadcast, s.BroadcastBusy),
            ("vr", Loc.T("nav.vr"), VtrIcon.Vr, false),
            ("settings", Loc.T("nav.settings"), VtrIcon.Settings, false),
        };
        if (s.Admin)
            items.Add(("roles", Loc.T("nav.roles"), VtrIcon.Admin, false));

        float y = rail.Top + 10f;
        foreach (var it in items)
        {
            var btn = new RectangleF(rail.X + 7f, y, 62f, 60f);
            var hit = d.AddHit(btn, "page", it.Page, it.Label);
            bool active = s.Page == it.Page || (it.Page == "lobby" && s.Page is "" or "comms") || (it.Page == "roles" && s.Page == "admin");
            bool hover = d.IsHovered(hit.Key);

            if (active)
            {
                d.BoxRounded(btn, VtrTheme.RadiusMd, VtrTheme.AccentSoft, VtrTheme.AccentBorder, 1f);
                d.FillRounded(new RectangleF(rail.X, btn.Y + 12f, 3f, btn.Height - 24f), 1.5f, VtrTheme.Accent);
            }
            else if (hover)
            {
                d.BoxRounded(btn, VtrTheme.RadiusMd, VtrTheme.BgCard, d.VrMode ? VtrTheme.Accent : Color.Transparent, d.VrMode ? 2f : 1f);
            }

            Color fg = active ? Color.White : hover ? VtrTheme.TextMain : VtrTheme.TextSub;
            d.DrawIcon(it.Icon, new RectangleF(btn.X + 21f, btn.Y + 11f, 20f, 20f), active ? VtrTheme.Accent : fg, 1.8f);
            d.Text(it.Label, new RectangleF(btn.X + 2f, btn.Y + 35f, btn.Width - 4f, 18f), 11f, fg, bold: true, align: StringAlignment.Center);

            if (it.Badge)
                d.Dot(btn.Right - 9f, btn.Top + 9f, 4f, VtrTheme.BcastPurple);

            y += 66f;
        }
    }

    private static void DrawWorkspacePage(VtrDraw d, ShellState s, RectangleF ws)
    {
        switch (s.Page)
        {
            case "broadcast": VtrBroadcastPage.Draw(d, s, ws); break;
            case "vr": VtrVrCenterPage.Draw(d, s, ws); break;
            case "settings": VtrSettingsPage.Draw(d, s, ws); break;
            case "about": VtrAboutPage.Draw(d, s, ws); break;
            case "roles":
            case "admin":
                if (s.Admin) VtrAdminPage.Draw(d, s, ws);
                else VtrCommsPage.Draw(d, s, ws);
                break;
            default: VtrCommsPage.Draw(d, s, ws); break;
        }
    }

    private static void DrawRosterPanel(VtrDraw d, ShellState s, RectangleF panel)
    {
        d.FillRect(panel, VtrTheme.BgPanel);
        d.Line(panel.X, panel.Top, panel.X, panel.Bottom, VtrTheme.Border);

        var allUsers = GetRosterRows(s);
        int onlineCount = allUsers.Count(u => u.Online);
        var filtered = s.RosterFilter == "online" ? allUsers.Where(u => u.Online).ToList() : allUsers;

        float hdrH = 46f;
        d.Line(panel.X, panel.Top + hdrH, panel.Right, panel.Top + hdrH, VtrTheme.Border);
        d.Text(Loc.F("roster.title", onlineCount, allUsers.Count), new RectangleF(panel.X + 12f, panel.Top, 112f, hdrH), 12f, VtrTheme.TextSub, bold: true);

        float fx = panel.Right - 10f;
        fx -= 28f;
        d.TactileButton(new RectangleF(fx, panel.Top + 8f, 28f, 30f), "✕", d.VrMode ? "toggle-vr-roster" : "toggle-roster", "", VtrButtonStyle.Subtle, fontSize: 12f);
        fx -= 44f;
        DrawFilterChip(d, new RectangleF(fx, panel.Top + 8f, 40f, 30f), Loc.T("roster.filter.all"), s.RosterFilter == "all", "roster-filter", "all");
        fx -= 44f;
        DrawFilterChip(d, new RectangleF(fx, panel.Top + 8f, 40f, 30f), Loc.T("roster.filter.online"), s.RosterFilter == "online", "roster-filter", "online");

        float listTop = panel.Top + hdrH;
        // 桌面端通过 Ctrl/Shift 多选超过 1 人时显示提示条，支持取消选择或右键/按钮展开批量菜单
        if (!d.VrMode && s.SelectedUsers.Count > 1)
        {
            var selBar = new RectangleF(panel.X, listTop, panel.Width, 38f);
            d.FillRect(selBar, Color.FromArgb(14, 28, 44));
            d.Line(selBar.X, selBar.Bottom - 1f, selBar.Right, selBar.Bottom - 1f, VtrTheme.AccentBorder);
            d.Text(Loc.F("roster.selected_count", s.SelectedUsers.Count), new RectangleF(selBar.X + 10f, selBar.Y, 90f, selBar.Height), 12f, VtrTheme.Accent, bold: true);
            d.TactileButton(new RectangleF(selBar.Right - 54f, selBar.Y + 5f, 46f, 28f), Loc.T("roster.clear_sel"), "clear-user-selection", "", VtrButtonStyle.Subtle, fontSize: 11f);
            d.TactileButton(new RectangleF(selBar.Right - 118f, selBar.Y + 5f, 58f, 28f), Loc.T("roster.batch_action"), "open-user-menu", "", VtrButtonStyle.Primary, fontSize: 11f);
            listTop = selBar.Bottom;
        }

        var listRect = new RectangleF(panel.X, listTop, panel.Width, Math.Max(40f, panel.Bottom - listTop));
        float contentW = listRect.Width - 16f - VtrTheme.ScrollBarW;

        float totalH = 16f + filtered.Count * 62f;
        float maxScroll = Math.Max(0f, totalH - listRect.Height);
        s.ScrollMax["roster"] = maxScroll;
        s.RosterScrollPx = Math.Clamp(s.RosterScrollPx, 0f, maxScroll);
        d.RegisterScrollRegion(listRect, "roster", maxScroll);

        d.PushClip(new RectangleF(listRect.X, listRect.Y, listRect.Width - VtrTheme.ScrollBarW, listRect.Height));
        float y = listRect.Y + 8f - s.RosterScrollPx;
        string mutedTag = Loc.T("roster.muted");
        string localMuteTag = Loc.T("user_menu.muted_local");

        foreach (var u in filtered)
        {
            var card = new RectangleF(listRect.X + 8f, y, contentW, 56f);
            if (d.IsVisible(card))
            {
                var uHit = d.AddHit(card, d.VrMode ? "vr-user-item" : "user-item", u.UserId, u.Name);
                bool selected = (!d.VrMode || s.MenuKey == "user-menu") && s.SelectedUsers.Contains(u.UserId);
                bool hov = d.IsHovered(uHit.Key);
                Color cBg = selected ? VtrTheme.AccentSoft : hov ? VtrTheme.BgCardHover : VtrTheme.BgCard;
                Color cBorder = selected ? VtrTheme.Accent : hov && d.VrMode ? VtrTheme.Accent : hov ? VtrTheme.BorderStrong : VtrTheme.Border;
                d.BoxRounded(card, VtrTheme.RadiusSm, cBg, cBorder, selected || (hov && d.VrMode) ? 1.5f : 1f);

                d.Dot(card.X + 14f, card.Y + 17f, 4f, selected ? VtrTheme.Accent : u.Online ? VtrTheme.RxGreen : VtrTheme.TextDim);

                bool isSelf = s.IsSelfUser(u.UserId);
                int vol = isSelf ? s.MicVolume : s.UserVolume(u.UserId);
                float rightBadgeW = 0f;
                if (vol != 100)
                {
                    string vStr = isSelf
                        ? (vol == 0 ? Loc.T("user_menu.self_muted") : $"麦{vol}%")
                        : (vol == 0 ? localMuteTag : $"{vol}%");
                    float vw = MathF.Ceiling(d.MeasureText(vStr, 10.5f, bold: true, mono: true)) + 12f;
                    d.BadgeTag(card.Right - vw - 8f, card.Y + 7f, vStr,
                        vol == 0 ? VtrTheme.DangerSoft : Color.FromArgb(24, 38, 56),
                        vol == 0 ? VtrTheme.DangerText : (vol > 100 ? VtrTheme.TxAmber : VtrTheme.Accent), height: 18f);
                    rightBadgeW = vw + 10f;
                }

                float nameMaxW = Math.Max(40f, card.Width - 32f - rightBadgeW - (u.Muted ? 42f : 0f));
                d.Text(u.Name, new RectangleF(card.X + 24f, card.Y + 5f, nameMaxW, 22f), 13f,
                    selected ? Color.White : u.Online ? VtrTheme.TextMain : VtrTheme.TextSub, bold: true);

                if (u.Muted)
                {
                    float nw = Math.Min(nameMaxW, d.MeasureText(u.Name, 13f, bold: true) + 6f);
                    d.BadgeTag(card.X + 24f + nw, card.Y + 7f, mutedTag, VtrTheme.DangerRed, Color.White, height: 18f);
                }

                d.Text(u.Line, new RectangleF(card.X + 12f, card.Y + 31f, card.Width * 0.56f, 18f), 11f, u.Online ? VtrTheme.TextSub : VtrTheme.TextDim);
                d.Text(u.RoleTag, new RectangleF(card.X + card.Width * 0.56f, card.Y + 31f, card.Width * 0.44f - 10f, 18f), 11f, VtrTheme.TextDim, align: StringAlignment.Far);
            }
            y += 62f;
        }
        d.PopClip();

        if (maxScroll > 0f)
        {
            d.ScrollBar(new RectangleF(listRect.Right - VtrTheme.ScrollBarW, listRect.Y, VtrTheme.ScrollBarW, listRect.Height),
                s.RosterScrollPx, maxScroll, listRect.Height / Math.Max(1f, totalH), "scroll-bar", "roster");
        }
    }

    private static void DrawFilterChip(VtrDraw d, RectangleF r, string text, bool active, string action, string value)
    {
        var hit = d.AddHit(r, action, value, text);
        bool hov = d.IsHovered(hit.Key);
        d.BoxRounded(r, VtrTheme.RadiusSm, active ? VtrTheme.AccentSoft : hov ? VtrTheme.BgCardHover : VtrTheme.BgCard,
            active || (hov && d.VrMode) ? VtrTheme.Accent : VtrTheme.Border, 1f);
        d.Text(text, r, 11f, active ? VtrTheme.Accent : VtrTheme.TextSub, bold: true, align: StringAlignment.Center);
    }

    private static void DrawTransceiverDock(VtrDraw d, ShellState s, RectangleF dock)
    {
        bool dangerState = s.Emergency || s.PttSafeOff;
        bool tempState = !dangerState && (s.IsTempBorrowed || s.IsTempConnecting);

        if (dangerState)
        {
            d.FillRect(dock, VtrTheme.DangerDockBg);
            d.Line(0, dock.Top + 1f, dock.Width, dock.Top + 1f, VtrTheme.DangerRed, 2f);
        }
        else if (tempState)
        {
            d.FillRect(dock, VtrTheme.TempDockBg);
            d.Line(0, dock.Top + 1f, dock.Width, dock.Top + 1f, VtrTheme.TempCyan, 2f);
        }
        else
        {
            d.FillGradientRect(dock, VtrTheme.BgDockTop, VtrTheme.BgDockBot, 90f);
            d.Line(0, dock.Top + 1f, dock.Width, dock.Top + 1f, VtrTheme.BorderStrong, 2f);
        }

        string badgeTxt = Loc.T("dock.badge.idle");
        Color badgeBg = Color.FromArgb(28, 38, 54);
        Color badgeFg = VtrTheme.TextSub;
        string targetTitle = Loc.T("dock.no_target");
        string targetSub = Loc.T("dock.no_target_hint");

        string activeTxId = s.Live != null
            ? (s.Live.IsSwitchingTx ? (s.Live.PendingChannelId ?? s.Live.TxChannelId ?? "") : (s.Live.TxChannelId ?? ""))
            : s.Target;
        bool hasTarget = !string.IsNullOrEmpty(activeTxId) || s.BroadcastBusy;

        if (s.Emergency)
        {
            badgeTxt = Loc.T("dock.badge.mute"); badgeBg = VtrTheme.DangerRed; badgeFg = Color.White;
            targetTitle = Loc.T("dock.mute_title");
            targetSub = Loc.T("dock.mute_hint");
        }
        else if (s.PttSafeOff)
        {
            badgeTxt = Loc.T("dock.badge.safe"); badgeBg = VtrTheme.DangerRed; badgeFg = Color.White;
            targetTitle = Loc.T("dock.safe_title");
            targetSub = string.IsNullOrEmpty(s.PttStatus) ? Loc.T("dock.mute_hint") : s.PttStatus;
        }
        else if (s.IsTempBorrowed || s.IsTempConnecting)
        {
            badgeTxt = Loc.T("dock.badge.temp"); badgeBg = VtrTheme.TempCyan; badgeFg = VtrTheme.DarkInk;
            string tName = s.TempTargetChannel.Length > 0 ? s.ChannelName(s.TempTargetChannel) : Loc.T("dock.badge.temp");
            targetTitle = tName;
            targetSub = s.IsTempConnecting ? Loc.T("dock.temp_connecting") : Loc.T("dock.temp_active");
        }
        else if (s.BroadcastBusy)
        {
            badgeTxt = s.OpenMic ? Loc.T("dock.badge.open_mic") : s.Talking ? Loc.T("dock.badge.tx") : Loc.T("dock.badge.bcast");
            badgeBg = s.OpenMic ? VtrTheme.DangerRed : VtrTheme.BcastPurple; badgeFg = Color.White;
            string bName = s.Live?.Channels.FirstOrDefault(c => c.Kind == "broadcast" && s.Live.Listening.Contains(c.Id))?.Name ?? "全体广播";
            targetTitle = bName;
            targetSub = s.OpenMic ? Loc.T("dock.open_mic_hint") : Loc.T("dock.bcast_hint");
        }
        else if (!string.IsNullOrEmpty(activeTxId))
        {
            bool txConnecting = s.Live != null && (s.Live.IsSwitchingTx || !s.Live.TxMediaReady);
            badgeTxt = txConnecting ? Loc.T("dock.badge.connecting") : s.OpenMic ? Loc.T("dock.badge.open_mic") : Loc.T("dock.badge.tx");
            badgeBg = s.OpenMic && !txConnecting ? VtrTheme.DangerRed : s.Talking ? VtrTheme.TxBright : VtrTheme.TxAmber;
            badgeFg = s.OpenMic && !txConnecting ? Color.White : VtrTheme.DarkInkAlt;
            targetTitle = s.ChannelName(activeTxId);
            targetSub = txConnecting
                ? (s.Live?.IsSwitchingTx == true ? Loc.T("dock.switching_hint") : Loc.T("dock.connecting_hint"))
                : s.OpenMic ? Loc.T("dock.open_mic_hint")
                : s.Talking ? Loc.T("dock.ptt.tx") : Loc.T("dock.tx_hint");
        }

        float cy = dock.Y + (dock.Height - 44f) * 0.5f;
        var badgeRect = new RectangleF(14f, cy, 62f, 44f);
        d.FillChamfer(badgeRect, 6f, badgeBg);
        d.Text(badgeTxt, badgeRect, 13f, badgeFg, bold: true, align: StringAlignment.Center);

        // 自由麦与紧急静音同宽、同字号、同样带快捷键尾缀，保持右下角视觉对称
        float muteW = 116f;
        float openMicW = muteW;
        float rightGap = 8f;
        var muteRect = new RectangleF(dock.Right - muteW - 14f, dock.Y + 12f, muteW, VtrTheme.DockButtonH);
        var openMicRect = new RectangleF(muteRect.Left - rightGap - openMicW, dock.Y + 12f, openMicW, VtrTheme.DockButtonH);

        float prevW = 84f, pttW = 166f, nextW = 84f, vuW = d.Width >= 1060f ? 92f : 0f, dbW = d.Width >= 1060f ? 42f : 0f;
        float centerTotalW = prevW + 8f + pttW + 8f + nextW + (vuW > 0 ? 10f + vuW + 6f + dbW : 0f);
        float leftInfoX = badgeRect.Right + 10f;
        float centerX = MathF.Max(leftInfoX + 156f, (dock.Width - centerTotalW) * 0.5f + 12f);
        if (centerX + centerTotalW > openMicRect.Left - 12f)
            centerX = MathF.Max(leftInfoX + 112f, openMicRect.Left - 12f - centerTotalW);

        float leftInfoW = Math.Max(80f, centerX - leftInfoX - 10f);
        d.Text(targetTitle, new RectangleF(leftInfoX, dock.Y + 13f, leftInfoW, 24f), 15f, VtrTheme.TextMain, bold: true);
        d.Text(targetSub, new RectangleF(leftInfoX, dock.Y + 38f, leftInfoW, 18f), 11f, dangerState || s.OpenMic ? VtrTheme.DangerText : VtrTheme.TextSub);

        float btnY = dock.Y + 12f;
        bool canSwitch = !s.BroadcastBusy && (s.Live == null || s.Live.Connected);
        d.TactileButton(new RectangleF(centerX, btnY, prevW, VtrTheme.DockButtonH), Loc.T("dock.prev"), "switch-channel", "prev",
            VtrButtonStyle.Default, enabled: canSwitch, fontSize: 13f);

        var pttRect = new RectangleF(centerX + prevW + 8f, btnY, pttW, VtrTheme.DockButtonH);
        bool pttEnabled = !dangerState && hasTarget;
        var pttHit = d.AddHit(pttRect, "ptt", "", Loc.T("dock.ptt"), enabled: pttEnabled, hold: true);
        bool pttHover = pttEnabled && d.IsHovered(pttHit.Key);
        Color pttBg = !pttEnabled ? Color.FromArgb(20, 27, 41) : s.Talking ? VtrTheme.TxAmber : pttHover ? Color.FromArgb(30, 44, 66) : Color.FromArgb(20, 30, 46);
        Color pttBorder = !pttEnabled ? Color.FromArgb(71, 85, 105) : VtrTheme.TxAmber;
        Color pttFg = !pttEnabled ? VtrTheme.TextSub : s.Talking ? VtrTheme.DarkInkAlt : VtrTheme.TxLabel;
        d.BoxRounded(pttRect, VtrTheme.RadiusSm, pttBg, pttBorder, 2f);
        string pttLbl = s.Emergency ? Loc.T("dock.ptt.mute")
            : s.PttSafeOff ? Loc.T("dock.ptt.safe")
            : s.IsTempBorrowed ? Loc.T("dock.ptt.temp")
            : s.OpenMic && s.Talking ? Loc.T("dock.ptt.open_mic")
            : s.Talking ? Loc.T("dock.ptt.tx")
            : Loc.T("dock.ptt");
        d.Text(pttLbl, pttRect, 13.5f, pttFg, bold: true, align: StringAlignment.Center);

        float nextX = pttRect.Right + 8f;
        d.TactileButton(new RectangleF(nextX, btnY, nextW, VtrTheme.DockButtonH), Loc.T("dock.next"), "switch-channel", "next",
            VtrButtonStyle.Default, enabled: canSwitch, fontSize: 13f);

        if (vuW > 0)
        {
            float vuX = nextX + nextW + 10f;
            float mic = s.Live == null ? (s.Talking ? 0.78f : 0.22f) : (s.MicLevel ?? 0f);
            d.VuMeter10(new RectangleF(vuX, dock.Y + 23f, vuW, 24f), mic, inactive: dangerState);
            string dbText = dangerState ? "MUTE"
                : s.Live == null ? (s.Talking ? "-14dB" : "-56dB")
                : s.MicLevel is float lv ? (Math.Clamp(lv, 0f, 1f) * 60f - 60f).ToString("0") + "dB" : "—";
            d.Text(dbText, new RectangleF(vuX + vuW + 6f, dock.Y + 23f, dbW, 24f), 12f, VtrTheme.TextSub, mono: true);
        }

        // 自由麦切换按钮（紧邻紧急静音左侧，大热区方便桌面与 VR 手背激光顺手点选）
        string openMicLbl = s.OpenMic ? Loc.T("dock.open_mic.on") : Loc.T("dock.open_mic");
        var openMicHit = d.AddHit(openMicRect, "open-mic", "", openMicLbl);
        bool openMicHover = d.IsHovered(openMicHit.Key);
        Color omBg = s.OpenMic ? VtrTheme.TxAmber
            : openMicHover ? Color.FromArgb(34, 46, 68)
            : Color.FromArgb(20, 30, 46);
        Color omBorder = s.OpenMic ? Color.FromArgb(254, 240, 138)
            : openMicHover ? (d.VrMode ? VtrTheme.Accent : VtrTheme.TxAmber)
            : hasTarget ? VtrTheme.BorderStrong : VtrTheme.Border;
        Color omFg = s.OpenMic ? VtrTheme.DarkInkAlt
            : hasTarget ? VtrTheme.TextMain : VtrTheme.TextDim;
        d.BoxRounded(openMicRect, VtrTheme.RadiusSm, omBg, omBorder, s.OpenMic || (openMicHover && d.VrMode) ? 2f : 1.5f);
        d.Text(openMicLbl, openMicRect, 12f, omFg, bold: true, align: StringAlignment.Center);

        string emerLbl = s.Emergency ? Loc.T("dock.emergency.on") : Loc.T("dock.emergency");
        var muteHit = d.AddHit(muteRect, "emergency", "", emerLbl);
        bool muteHover = d.IsHovered(muteHit.Key);
        Color mBg = s.Emergency ? VtrTheme.DangerRed : muteHover ? VtrTheme.DangerBtnHov : VtrTheme.DangerBtnBg;
        Color mBorder = s.Emergency ? Color.FromArgb(254, 205, 211) : muteHover ? VtrTheme.DangerRed : VtrTheme.DangerBorder;
        Color mFg = s.Emergency ? Color.White : VtrTheme.DangerText;
        d.BoxRounded(muteRect, VtrTheme.RadiusSm, mBg, mBorder, 2f);
        d.Text(emerLbl, muteRect, 12f, mFg, bold: true, align: StringAlignment.Center);
    }

    private static void DrawDropdownOverlay(VtrDraw d, ShellState s)
    {
        if (s.MenuKey == "user-menu")
        {
            DrawUserMenuPopover(d, s);
            return;
        }
        if (s.MenuItems.Count == 0) return;
        int visible = Math.Min(s.MenuItems.Count, Math.Max(1, (int)((d.Height - VtrTheme.TopBarH - VtrTheme.DockH - 20f) / 36f)));
        s.MenuScroll = Math.Clamp(s.MenuScroll, 0, Math.Max(0, s.MenuItems.Count - visible));
        var slice = s.MenuItems.Skip(s.MenuScroll).Take(visible).ToList();

        float w = Math.Clamp(slice.Max(i => d.MeasureText(i.Text, 13f)) + 34f, 200f, 340f);
        float h = slice.Count * 36f + 8f;
        float x = Math.Clamp(s.MenuAt.X, 8f, d.Width - w - 8f);
        float y = Math.Clamp(s.MenuAt.Y, VtrTheme.TopBarH + 4f, d.Height - VtrTheme.DockH - h - 4f);

        d.AddHit(new RectangleF(0, 0, d.Width, d.Height), "close-menu", "", Loc.T("common.close"));
        d.BoxRounded(new RectangleF(x, y, w, h), VtrTheme.RadiusMd, VtrTheme.BgPanel, VtrTheme.BorderStrong, 1.5f);

        for (int i = 0; i < slice.Count; i++)
        {
            var item = slice[i];
            var r = new RectangleF(x + 4f, y + 4f + i * 36f, w - 8f, 34f);
            var hit = d.AddHit(r, item.Action, item.Value, item.Text, item.Enabled);
            bool hov = item.Enabled && d.IsHovered(hit.Key);
            if (hov) d.BoxRounded(r, VtrTheme.RadiusSm, VtrTheme.BgCardHover, d.VrMode ? VtrTheme.Accent : Color.Transparent, 1.5f);
            d.Text(item.Text, new RectangleF(r.X + 10f, r.Y, r.Width - 20f, r.Height), 13f,
                item.Enabled ? (hov ? Color.White : VtrTheme.TextMain) : VtrTheme.TextDim);
        }
    }

    /// <summary>
    /// 统一用户操作浮层菜单（支持单选与多选，桌面左右键与 VR 激光单击均可展开）：
    ///   - 所有用户可用：本地音量 0%（本地静音）– 300% 滑块 + 6 档快捷预设
    ///   - 仅管理员可用：批量授予/撤销角色网格 + 禁言 / 解禁 / 移出 24h
    /// </summary>
    private static void DrawUserMenuPopover(VtrDraw d, ShellState s)
    {
        if (s.SelectedUsers.Count == 0) return;

        var allRows = GetRosterRows(s);
        var selectedRows = allRows.Where(r => s.SelectedUsers.Contains(r.UserId)).ToList();
        string headerTitle = s.SelectedUsers.Count == 1
            ? (selectedRows.FirstOrDefault()?.Name ?? s.MemberLabel(s.SelectedUsers.First()))
            : Loc.F("user_menu.multi_title", s.SelectedUsers.Count);

        var roles = s.Admin ? s.CatalogRoles.ToArray() : [];
        int roleRows = roles.Length == 0 ? 1 : (roles.Length + 1) / 2;
        int visibleRoleRows = Math.Min(roleRows, 4);

        float w = 316f;
        float h = 42f + 108f; // 标题 + 本地音量区
        if (s.Admin) h += 10f + 24f + visibleRoleRows * 36f + 10f + 44f;
        h += 10f;

        float x = Math.Clamp(s.MenuAt.X, 8f, d.Width - w - 8f);
        float y = Math.Clamp(s.MenuAt.Y, VtrTheme.TopBarH + 6f, d.Height - VtrTheme.DockH - h - 6f);

        // 点击背景空白关闭浮层
        d.AddHit(new RectangleF(0, 0, d.Width, d.Height), "close-menu", "", Loc.T("common.close"));
        var box = new RectangleF(x, y, w, h);
        // 拦截浮层内空白点击，防止误关菜单
        d.AddHit(box, "noop", "", "");
        d.BoxRounded(box, VtrTheme.RadiusMd, VtrTheme.BgPanel, VtrTheme.BorderStrong, 1.5f);

        float cx = x + 14f, cw = w - 28f, cy = y + 8f;

        // 标题行
        d.Text(headerTitle, new RectangleF(cx, cy, cw - 34f, 28f), 14f, VtrTheme.TextMain, bold: true);
        d.TactileButton(new RectangleF(x + w - 38f, cy, 26f, 26f), "✕", "close-menu", "", VtrButtonStyle.Subtle, fontSize: 11f);
        cy += 32f;
        d.Line(cx, cy, cx + cw, cy, VtrTheme.Border);
        cy += 10f;

        // ── 音量区：点自己时控制麦克风输出音量（0%-300%），点他人时控制单人本地音量（叠加在全局接收音量之上）──
        bool isSelfOnly = s.IsSelfOnlySelected;
        int vol = isSelfOnly ? s.MicVolume : s.SelectedUsersVolume();
        string volSectionTitle = isSelfOnly ? Loc.T("user_menu.self_mic_volume") : Loc.T("user_menu.volume");
        string muteZeroLbl = isSelfOnly ? Loc.T("user_menu.self_muted") : Loc.T("user_menu.muted_local");
        string volTxt;
        if (vol == 0)
        {
            volTxt = $"{muteZeroLbl} (0%)";
        }
        else if (!isSelfOnly && s.GlobalVolume != 100)
        {
            int eff = (int)MathF.Round(vol * s.GlobalVolume / 100f);
            volTxt = $"{vol}% · {Loc.F("user_menu.effective_vol", eff)}";
        }
        else
        {
            volTxt = $"{vol}%";
        }
        d.Text(volSectionTitle, new RectangleF(cx, cy, cw * 0.50f, 20f), 12f, VtrTheme.TextSub, bold: true);
        d.Text(volTxt, new RectangleF(cx + cw * 0.42f, cy, cw * 0.58f, 20f), 12.5f,
            vol == 0 ? VtrTheme.DangerRed : (vol > 100 ? VtrTheme.TxAmber : VtrTheme.Accent), bold: true, mono: true, align: StringAlignment.Far);
        cy += 24f;

        var sliderHitRect = new RectangleF(cx, cy, cw, 24f);
        d.AddHit(sliderHitRect, isSelfOnly ? "mic-vol-slider" : "user-vol-slider", "", volSectionTitle, min: 0f, max: 300f);
        float t = Math.Clamp(vol / 300f, 0f, 1f);
        var track = new RectangleF(cx, cy + 8f, cw, 8f);
        d.BoxRounded(track, 4f, VtrTheme.BgInput, VtrTheme.BorderStrong, 1f);
        // 100% 基准刻度线
        float mark100 = track.X + track.Width / 3f;
        d.Line(mark100, track.Y - 3f, mark100, track.Bottom + 3f, VtrTheme.TextDim, 1f);
        if (t > 0f)
            d.FillRounded(new RectangleF(track.X, track.Y, Math.Max(8f, track.Width * t), 8f), 4f,
                vol > 100 ? VtrTheme.TxAmber : VtrTheme.Accent);
        d.Dot(track.X + track.Width * t, track.Y + 4f, 6.5f, vol == 0 ? VtrTheme.DangerRed : Color.White);
        cy += 30f;

        // 6 档快捷预设：静音(闭麦) / 50% / 100% / 150% / 200% / 300%
        int[] presets = [0, 50, 100, 150, 200, 300];
        float gap = 4f;
        float pw = (cw - gap * (presets.Length - 1)) / presets.Length;
        string presetAction = isSelfOnly ? "set-mic-vol" : "set-user-vol";
        for (int i = 0; i < presets.Length; i++)
        {
            int p = presets[i];
            string pLbl = p == 0 ? muteZeroLbl : $"{p}%";
            bool active = vol == p;
            var style = active ? (p == 0 ? VtrButtonStyle.Danger : VtrButtonStyle.Primary) : VtrButtonStyle.Subtle;
            d.TactileButton(new RectangleF(cx + i * (pw + gap), cy, pw, 30f), pLbl, presetAction, p.ToString(), style, fontSize: 11f);
        }
        cy += 38f;

        // ── 管理员区域（授予/撤销角色 + 禁言/解禁/移出 24h）──────────────────
        if (s.Admin)
        {
            d.Line(cx, cy, cx + cw, cy, VtrTheme.Border);
            cy += 10f;
            d.Text(Loc.T("user_menu.admin_roles"), new RectangleF(cx, cy, cw, 20f), 12f, VtrTheme.TextSub, bold: true);
            cy += 24f;

            if (roles.Length == 0)
            {
                d.Text(Loc.T("user_menu.no_roles"), new RectangleF(cx, cy, cw, 28f), 12f, VtrTheme.TextDim);
                cy += 36f;
            }
            else
            {
                float roleAreaH = visibleRoleRows * 36f;
                var roleArea = new RectangleF(cx, cy, cw, roleAreaH);
                float totalRoleH = roleRows * 36f;
                float roleMaxScroll = Math.Max(0f, totalRoleH - roleAreaH);
                s.ScrollMax["user-menu-roles"] = roleMaxScroll;
                s.UserMenuRolesScrollPx = Math.Clamp(s.UserMenuRolesScrollPx, 0f, roleMaxScroll);
                if (roleMaxScroll > 0f) d.RegisterScrollRegion(roleArea, "user-menu-roles", roleMaxScroll);

                float innerW = cw - (roleMaxScroll > 0f ? VtrTheme.ScrollBarW + 4f : 0f);
                float rw = (innerW - 6f) * 0.5f;
                d.PushClip(new RectangleF(roleArea.X, roleArea.Y, innerW, roleArea.Height));
                for (int i = 0; i < roles.Length; i++)
                {
                    int col = i % 2, row = i / 2;
                    var rr = new RectangleF(cx + col * (rw + 6f), cy + row * 36f - s.UserMenuRolesScrollPx, rw, 30f);
                    if (!d.IsVisible(rr)) continue;
                    string roleId = roles[i];
                    bool allHave = s.Live != null
                        ? (s.Live.Roles.FirstOrDefault(r => r.Id == roleId)?.Members is { } members && s.SelectedUsers.All(members.Contains))
                        : s.SelectedUsers.All(uid => s.MemberRoles.GetValueOrDefault(uid)?.Contains(roleId) == true);
                    string rLabel = (allHave ? "✓ " : "") + s.RoleLabel(roleId);
                    d.TactileButton(rr, rLabel, "grant-user", roleId,
                        allHave ? VtrButtonStyle.Primary : VtrButtonStyle.Subtle, fontSize: 11.5f);
                }
                d.PopClip();
                if (roleMaxScroll > 0f)
                {
                    d.ScrollBar(new RectangleF(roleArea.Right - VtrTheme.ScrollBarW, roleArea.Y, VtrTheme.ScrollBarW, roleArea.Height),
                        s.UserMenuRolesScrollPx, roleMaxScroll, roleAreaH / Math.Max(1f, totalRoleH), "scroll-bar", "user-menu-roles");
                }
                cy += roleAreaH;
            }

            cy += 6f;
            d.Line(cx, cy, cx + cw, cy, VtrTheme.Border);
            cy += 10f;

            bool anyOnline = s.Live == null || selectedRows.Any(r => r.Online);
            float aw = (cw - 12f) / 3f;
            d.TactileButton(new RectangleF(cx, cy, aw, 34f), Loc.T("user_menu.mute"), "mute-user", "", VtrButtonStyle.Default, enabled: anyOnline, fontSize: 12f);
            d.TactileButton(new RectangleF(cx + aw + 6f, cy, aw, 34f), Loc.T("user_menu.unmute"), "unmute-user", "", VtrButtonStyle.Default, enabled: anyOnline, fontSize: 12f);
            d.TactileButton(new RectangleF(cx + (aw + 6f) * 2f, cy, aw, 34f), Loc.T("user_menu.kick"), "kick-user", "", VtrButtonStyle.Danger, enabled: anyOnline, fontSize: 12f);
        }
    }

    private static void DrawModalOverlay(VtrDraw d, ShellState s) => VtrModalRenderer.Draw(d, s);

    private static void DrawToast(VtrDraw d, string message)
    {
        float tw = Math.Clamp(d.MeasureText(message, 13f, bold: true) + 32f, 140f, Math.Min(540f, d.Width - 40f));
        var rect = new RectangleF((d.Width - tw) * 0.5f, VtrTheme.TopBarH + 8f, tw, 34f);
        d.BoxRounded(rect, VtrTheme.RadiusSm, VtrTheme.ToastBg, VtrTheme.Accent, 1f);
        d.Text(message, rect, 13f, Color.White, bold: true, align: StringAlignment.Center);
    }

    internal static List<RosterRow> GetRosterRows(ShellState s)
    {
        if (s.Live != null) return s.Roster;
        var rows = new List<RosterRow>(s.Members.Count);
        for (int i = 0; i < s.Members.Count; i++)
        {
            var m = s.Members[i];
            string status = s.MemberStatus(i);
            bool online = status != "空闲" || i < 9;
            var roleIds = s.MemberRoles.GetValueOrDefault(m.Name)?.ToArray() ?? [];
            string roleTag = roleIds.Length > 0 ? "[" + s.RoleLabel(roleIds[0]) + "]" : "";
            rows.Add(new RosterRow(m.Name, m.Name, roleTag, online ? s.MemberChannel(i) : Loc.T("roster.offline"), online, roleIds, [m.Name], status == "已禁言"));
        }
        return rows;
    }

    private static int CountOnlineUsers(ShellState s) => GetRosterRows(s).Count(u => u.Online);
}
