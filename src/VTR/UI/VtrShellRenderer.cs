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

        // 左上角：应用图标 + 品牌（点击进「关于」页）
        string roleText = s.OwnRole;
        float roleTagW = MathF.Ceiling(d.MeasureText(roleText, 11f, bold: true, mono: true)) + 14f;
        bool showFullBrand = d.Width >= 1120f;
        float titleW = showFullBrand ? MathF.Ceiling(d.MeasureText("VTR", 14f, bold: true, mono: true)) + 8f : 0f;
        float brandW = 40f + titleW + roleTagW + 10f;
        var brandRect = new RectangleF(10f, 6f, MathF.Min(brandW, 250f), 36f);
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
        if (showFullBrand)
        {
            d.Text(Loc.T("app.name"), new RectangleF(bx, brandRect.Y, titleW, brandRect.Height), 14f, VtrTheme.TextMain, bold: true, mono: true);
            bx += titleW + 4f;
        }
        d.BadgeTag(bx, brandRect.Y + 8f, roleText, Color.FromArgb(23, 33, 51), VtrTheme.TextSub);

        // 右侧：桌面端先绘制自绘窗口按钮（最小化 / 最大化 / 关闭）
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
        float wantUserW = d.MeasureText(callsign, 12f, bold: true) + 42f;
        float userW = Math.Clamp(wantUserW, 84f, Math.Max(84f, rx - brandRect.Right - 10f));
        rx -= userW;
        if (rx > brandRect.Right + 6f)
        {
            DrawTopPill(d, new RectangleF(rx, py, userW, ph),
                "modal", s.Live?.Connected == true ? "account" : "login", Loc.T("top.callsign_tip"),
                dotColor: s.Live == null || s.Live.Connected ? VtrTheme.RxGreen : VtrTheme.TextDim,
                textLeft: callsign,
                textAccent: "",
                accentColor: VtrTheme.TextSub,
                active: s.Modal is "account" or "login");
        }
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

        var listRect = new RectangleF(panel.X, panel.Top + hdrH, panel.Width, Math.Max(40f, panel.Height - hdrH));
        float contentW = listRect.Width - 16f - VtrTheme.ScrollBarW;

        float totalH = 16f;
        foreach (var u in filtered)
        {
            bool expanded = s.Admin && s.ExpandedUserId == u.UserId;
            totalH += (expanded ? 98f : 58f) + 6f;
        }
        float maxScroll = Math.Max(0f, totalH - listRect.Height);
        s.ScrollMax["roster"] = maxScroll;
        s.RosterScrollPx = Math.Clamp(s.RosterScrollPx, 0f, maxScroll);
        d.RegisterScrollRegion(listRect, "roster", maxScroll);

        d.PushClip(new RectangleF(listRect.X, listRect.Y, listRect.Width - VtrTheme.ScrollBarW, listRect.Height));
        float y = listRect.Y + 8f - s.RosterScrollPx;
        string mutedTag = Loc.T("roster.muted");
        string manageLbl = Loc.T("roster.manage");
        string grantLbl = Loc.T("roster.grant");
        string muteLbl = Loc.T("roster.mute");
        string unmuteLbl = Loc.T("roster.unmute");
        string kickLbl = Loc.T("roster.kick");

        foreach (var u in filtered)
        {
            bool expanded = s.Admin && s.ExpandedUserId == u.UserId;
            float rowH = expanded ? 98f : 58f;
            var card = new RectangleF(listRect.X + 8f, y, contentW, rowH);
            if (d.IsVisible(card))
            {
                d.BoxRounded(card, VtrTheme.RadiusSm, VtrTheme.BgCard, expanded ? VtrTheme.BorderStrong : VtrTheme.Border, 1f);

                d.Dot(card.X + 14f, card.Y + 18f, 4f, u.Online ? VtrTheme.RxGreen : VtrTheme.TextDim);
                float nameRight = s.Admin ? card.Right - 58f : card.Right - 76f;
                float nameMaxW = Math.Max(40f, nameRight - (card.X + 24f));
                d.Text(u.Name, new RectangleF(card.X + 24f, card.Y + 6f, nameMaxW, 22f), 13f, u.Online ? VtrTheme.TextMain : VtrTheme.TextSub, bold: true);

                if (u.Muted)
                {
                    float nw = Math.Min(nameMaxW - 38f, d.MeasureText(u.Name, 13f, bold: true) + 6f);
                    d.BadgeTag(card.X + 24f + nw, card.Y + 8f, mutedTag, VtrTheme.DangerRed, Color.White, height: 18f);
                }

                if (s.Admin)
                {
                    d.TactileButton(new RectangleF(card.Right - 52f, card.Y + 6f, 44f, 26f), manageLbl, "toggle-user-admin", u.UserId,
                        expanded ? VtrButtonStyle.Primary : VtrButtonStyle.Subtle, fontSize: 11f);
                }
                else
                {
                    d.Text(u.RoleTag, new RectangleF(card.Right - 78f, card.Y + 6f, 70f, 22f), 11f, VtrTheme.TextDim, align: StringAlignment.Far);
                }

                d.Text(u.Line, new RectangleF(card.X + 12f, card.Y + 32f, card.Width * 0.58f, 18f), 11f, u.Online ? VtrTheme.TextSub : VtrTheme.TextDim);
                d.Text(u.RoleTag, new RectangleF(card.X + card.Width * 0.58f, card.Y + 32f, card.Width * 0.42f - 10f, 18f), 11f, VtrTheme.TextDim, align: StringAlignment.Far);

                if (expanded)
                {
                    d.Line(card.X + 8f, card.Y + 56f, card.Right - 8f, card.Y + 56f, VtrTheme.Border);
                    float ay = card.Y + 62f;
                    float ax = card.X + 8f;
                    float aw = (card.Width - 28f) / 3f;
                    d.TactileButton(new RectangleF(ax, ay, aw, 28f), grantLbl, "inline-grant-user", u.UserId, VtrButtonStyle.Subtle, fontSize: 11f);
                    d.TactileButton(new RectangleF(ax + aw + 6f, ay, aw, 28f), u.Muted ? unmuteLbl : muteLbl,
                        u.Muted ? "inline-unmute-user" : "inline-mute-user", u.UserId, VtrButtonStyle.Subtle, enabled: u.Online, fontSize: 11f);
                    d.TactileButton(new RectangleF(ax + (aw + 6f) * 2f, ay, aw, 28f), kickLbl, "inline-kick-user", u.UserId,
                        VtrButtonStyle.Danger, enabled: u.Online, fontSize: 11f);
                }
            }
            y += rowH + 6f;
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
            badgeTxt = s.Talking ? Loc.T("dock.badge.tx") : Loc.T("dock.badge.bcast");
            badgeBg = VtrTheme.BcastPurple; badgeFg = Color.White;
            string bName = s.Live?.Channels.FirstOrDefault(c => c.Kind == "broadcast" && s.Live.Listening.Contains(c.Id))?.Name ?? "全体广播";
            targetTitle = bName;
            targetSub = Loc.T("dock.bcast_hint");
        }
        else if (!string.IsNullOrEmpty(activeTxId))
        {
            bool txConnecting = s.Live != null && (s.Live.IsSwitchingTx || !s.Live.TxMediaReady);
            badgeTxt = txConnecting ? Loc.T("dock.badge.connecting") : Loc.T("dock.badge.tx");
            badgeBg = s.Talking ? VtrTheme.TxBright : VtrTheme.TxAmber;
            badgeFg = VtrTheme.DarkInkAlt;
            targetTitle = s.ChannelName(activeTxId);
            targetSub = txConnecting
                ? (s.Live?.IsSwitchingTx == true ? Loc.T("dock.switching_hint") : Loc.T("dock.connecting_hint"))
                : s.Talking ? Loc.T("dock.ptt.tx") : Loc.T("dock.tx_hint");
        }

        float cy = dock.Y + (dock.Height - 44f) * 0.5f;
        var badgeRect = new RectangleF(14f, cy, 62f, 44f);
        d.FillChamfer(badgeRect, 6f, badgeBg);
        d.Text(badgeTxt, badgeRect, 13f, badgeFg, bold: true, align: StringAlignment.Center);

        float rightBtnW = 132f;
        var muteRect = new RectangleF(dock.Right - rightBtnW - 14f, dock.Y + 12f, rightBtnW, VtrTheme.DockButtonH);

        float prevW = 84f, pttW = 166f, nextW = 84f, vuW = d.Width >= 1040f ? 100f : 0f, dbW = d.Width >= 1040f ? 44f : 0f;
        float centerTotalW = prevW + 8f + pttW + 8f + nextW + (vuW > 0 ? 12f + vuW + 6f + dbW : 0f);
        float leftInfoX = badgeRect.Right + 10f;
        float centerX = MathF.Max(leftInfoX + 156f, (dock.Width - centerTotalW) * 0.5f + 12f);
        if (centerX + centerTotalW > muteRect.Left - 12f)
            centerX = MathF.Max(leftInfoX + 112f, muteRect.Left - 12f - centerTotalW);

        float leftInfoW = Math.Max(80f, centerX - leftInfoX - 10f);
        d.Text(targetTitle, new RectangleF(leftInfoX, dock.Y + 13f, leftInfoW, 24f), 15f, VtrTheme.TextMain, bold: true);
        d.Text(targetSub, new RectangleF(leftInfoX, dock.Y + 38f, leftInfoW, 18f), 11f, dangerState ? VtrTheme.DangerText : VtrTheme.TextSub);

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
            : s.Talking ? Loc.T("dock.ptt.tx")
            : Loc.T("dock.ptt");
        d.Text(pttLbl, pttRect, 13.5f, pttFg, bold: true, align: StringAlignment.Center);

        float nextX = pttRect.Right + 8f;
        d.TactileButton(new RectangleF(nextX, btnY, nextW, VtrTheme.DockButtonH), Loc.T("dock.next"), "switch-channel", "next",
            VtrButtonStyle.Default, enabled: canSwitch, fontSize: 13f);

        if (vuW > 0)
        {
            float vuX = nextX + nextW + 12f;
            float mic = s.Live == null ? (s.Talking ? 0.78f : 0.22f) : (s.MicLevel ?? 0f);
            d.VuMeter10(new RectangleF(vuX, dock.Y + 23f, vuW, 24f), mic, inactive: dangerState);
            string dbText = dangerState ? "MUTE"
                : s.Live == null ? (s.Talking ? "-14dB" : "-56dB")
                : s.MicLevel is float lv ? (Math.Clamp(lv, 0f, 1f) * 60f - 60f).ToString("0") + "dB" : "—";
            d.Text(dbText, new RectangleF(vuX + vuW + 6f, dock.Y + 23f, dbW, 24f), 12f, VtrTheme.TextSub, mono: true);
        }

        string emerLbl = s.Emergency ? Loc.T("dock.emergency.on") : Loc.T("dock.emergency");
        var muteHit = d.AddHit(muteRect, "emergency", "", emerLbl);
        bool muteHover = d.IsHovered(muteHit.Key);
        Color mBg = s.Emergency ? VtrTheme.DangerRed : muteHover ? VtrTheme.DangerBtnHov : VtrTheme.DangerBtnBg;
        Color mBorder = s.Emergency ? Color.FromArgb(254, 205, 211) : muteHover ? VtrTheme.DangerRed : VtrTheme.DangerBorder;
        Color mFg = s.Emergency ? Color.White : VtrTheme.DangerText;
        d.BoxRounded(muteRect, VtrTheme.RadiusSm, mBg, mBorder, 2f);
        d.Text(emerLbl, muteRect, 13f, mFg, bold: true, align: StringAlignment.Center);
    }

    private static void DrawDropdownOverlay(VtrDraw d, ShellState s)
    {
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
