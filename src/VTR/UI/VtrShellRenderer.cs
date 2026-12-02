using System.Drawing;

namespace VTR.UI;

/// <summary>
/// VTR 新版现代科技游戏风（Dark Sci-Fi Game UI）四区固定骨架渲染器：
///   1. 顶栏 48px（可点击 VTR 品牌跳关于页 + 呼号/连接/SteamVR/名册胶囊）
///   2. 左侧极简导航 Rail 76px（通讯台 / 广播BGM / VR中心 / 设置 / 权限管理[管理]）
///   3. 主工作区 + 右侧可折叠名册 268px（窄屏/VR 手背模式自动浮层抽屉，零右键内联管理）
///   4. 底部常驻 70px 电台收发总控条（切角状态块 / 上一台 / 手动PTT / 下一台 / 10段VU / 紧急静音F12）
/// </summary>
public static class VtrShellRenderer
{
    public static void Draw(VtrDraw d)
    {
        var s = d.State;

        // 1. 顶栏（48px）
        DrawTopBar(d, s);

        // 2. 底部常驻总控条（70px）
        var dockRect = new RectangleF(0, d.Height - VtrTheme.DockH, d.Width, VtrTheme.DockH);
        DrawTransceiverDock(d, s, dockRect);

        // 3. 中部主体区域（左导航 Rail + 主工作区 + 右侧名册）
        float bodyY = VtrTheme.TopBarH;
        float bodyH = Math.Max(120f, d.Height - VtrTheme.TopBarH - VtrTheme.DockH);

        var navRect = new RectangleF(0, bodyY, VtrTheme.NavRailW, bodyH);
        DrawNavRail(d, s, navRect);

        bool overlayRoster = d.VrMode || d.Width < 1020f;
        bool dockedRoster = s.RosterOpen && !overlayRoster && s.Page != "roles";
        float wsX = VtrTheme.NavRailW;
        float wsW = Math.Max(240f, d.Width - VtrTheme.NavRailW - (dockedRoster ? VtrTheme.RosterW : 0f));
        var wsRect = new RectangleF(wsX, bodyY, wsW, bodyH);

        // 工作区裁剪并分发当前页面
        d.PushClip(wsRect);
        DrawWorkspacePage(d, s, wsRect);
        d.PopClip();

        // 4. 右侧可折叠名册（宽屏停靠 / 窄屏与 VR 手背浮层抽屉）
        if (s.RosterOpen && s.Page != "roles")
        {
            var rosterRect = new RectangleF(d.Width - VtrTheme.RosterW, bodyY, VtrTheme.RosterW, bodyH);
            if (overlayRoster)
            {
                // 抽屉左侧暗影分隔条，突出层级而不使用模糊
                d.FillRect(new RectangleF(rosterRect.X - 10f, bodyY, 10f, bodyH), Color.FromArgb(140, 2, 4, 8));
            }
            DrawRosterPanel(d, s, rosterRect);
        }

        // 5. 自绘下拉菜单弹层（输入/输出设备、临时频道选择、授角下拉等）
        if (s.MenuKey.Length > 0 && s.Live?.Reconnecting != true && s.Modal.Length == 0)
            DrawDropdownOverlay(d, s);

        // 6. 弹窗与断线重连全屏遮罩（阻塞底层所有命中区）
        if (s.Modal.Length > 0 || s.Live?.Reconnecting == true)
            DrawModalOverlay(d, s);

        // 7. 顶部居中 Toast 提示
        if (s.Toast.Length > 0 && DateTime.UtcNow < s.ToastUntil)
            DrawToast(d, s.Toast);
    }

    private static void DrawTopBar(VtrDraw d, ShellState s)
    {
        var bar = new RectangleF(0, 0, d.Width, VtrTheme.TopBarH);
        d.FillGradientRect(bar, VtrTheme.BgTopStart, VtrTheme.BgTopEnd, 0f);
        d.Line(0, VtrTheme.TopBarH - 1f, d.Width, VtrTheme.TopBarH - 1f, VtrTheme.Border);

        // 左上角可点击 VTR 品牌按钮 → 跳转「关于」页
        string roleText = s.OwnRole;
        float roleTagW = MathF.Ceiling(d.MeasureText(roleText, 11f, bold: true, mono: true)) + 14f;
        float brandW = d.Width >= 1020f ? 220f + roleTagW : 90f + roleTagW;
        var brandRect = new RectangleF(10f, 7f, MathF.Min(brandW, 330f), 34f);
        var brandHit = d.AddHit(brandRect, "page", "about", "关于 VTR");
        bool brandActive = s.Page == "about";
        bool brandHover = d.IsHovered(brandHit.Key);
        if (brandActive)
            d.BoxRounded(brandRect, VtrTheme.RadiusSm, VtrTheme.AccentSoft, VtrTheme.Accent, 1f);
        else if (brandHover)
            d.BoxRounded(brandRect, VtrTheme.RadiusSm, VtrTheme.BgCard, VtrTheme.BorderStrong, 1f);

        // 切角 VTR 徽标
        var markRect = new RectangleF(brandRect.X + 6f, brandRect.Y + 5f, 44f, 24f);
        d.FillChamfer(markRect, 5f, VtrTheme.Accent);
        d.Text("VTR", markRect, 12f, VtrTheme.DarkInk, bold: true, mono: true, align: StringAlignment.Center);

        float bx = markRect.Right + 10f;
        if (d.Width >= 1020f)
        {
            float brandTitleW = d.MeasureText("Virtual Tactical Radio", 14f, bold: true) + 4f;
            d.Text("Virtual Tactical Radio", new RectangleF(bx, brandRect.Y, brandTitleW, brandRect.Height), 14f, VtrTheme.TextMain, bold: true);
            bx += brandTitleW + 6f;
        }
        d.BadgeTag(bx, brandRect.Y + 7f, roleText, Color.FromArgb(23, 33, 51), VtrTheme.TextSub);

        // 右侧态势胶囊组（从右向左排布，确保窄屏不截断关键信息）
        float rx = d.Width - 12f;
        float py = 8f;
        float ph = 32f;

        // 4) 名册开关胶囊
        int onlineCount = CountOnlineUsers(s);
        string rosterLabel = $"名册  {onlineCount} 在线";
        float rosterW = Math.Max(104f, d.MeasureText(rosterLabel, 12f, bold: true) + 22f);
        rx -= rosterW;
        DrawTopPill(d, new RectangleF(rx, py, rosterW, ph),
            "toggle-roster", "", "名册",
            dotColor: null,
            textLeft: "名册",
            textAccent: $"{onlineCount} 在线",
            accentColor: VtrTheme.RxGreen,
            active: s.RosterOpen && s.Page != "roles");
        rx -= 8f;

        // 3) SteamVR 状态与双手距离胶囊
        string lDist = s.LeftDistance is float lf ? lf.ToString("0.00") + "m" : "—";
        string rDist = s.RightDistance is float rf ? rf.ToString("0.00") + "m" : "—";
        string vrDetail = s.VrReady ? $"L:{lDist} R:{rDist}" : (s.Live == null ? "L:0.34m R:0.18m" : "未连接");
        float vrW = Math.Max(178f, d.MeasureText("SteamVR", 12f, bold: true) + d.MeasureText(vrDetail, 12f, mono: true) + 42f);
        rx -= vrW;
        bool vrOk = s.Live == null || s.VrReady;
        DrawTopPill(d, new RectangleF(rx, py, vrW, ph),
            "page", "vr", "VR 中心",
            dotColor: vrOk ? VtrTheme.RxGreen : VtrTheme.TextDim,
            textLeft: "SteamVR",
            textAccent: vrDetail,
            accentColor: VtrTheme.TextSub,
            active: s.Page == "vr");
        rx -= 8f;

        // 2) 服务器连接态 + 延迟胶囊
        bool connected = s.Live == null || (s.Live.Connected && !s.Live.Reconnecting && !s.MediaReconnecting);
        string connLabel = s.Live == null ? "已连接"
            : s.BgmOffline ? "离线续播"
            : s.Live.Reconnecting || s.MediaReconnecting ? "重连中"
            : s.Live.Connected ? "已连接" : "离线";
        string pingStr = s.Live == null ? "22ms" : (s.PingMs is int p ? p + "ms" : "—");
        float connW = Math.Max(108f, d.MeasureText(connLabel, 12f, bold: true) + d.MeasureText(pingStr, 12f, mono: true) + 42f);
        rx -= connW;
        DrawTopPill(d, new RectangleF(rx, py, connW, ph),
            "modal", connected ? "disconnect" : "login", "连接状态",
            dotColor: connected ? VtrTheme.RxGreen : VtrTheme.DangerRed,
            textLeft: connLabel,
            textAccent: pingStr,
            accentColor: connected ? VtrTheme.RxGreen : VtrTheme.DangerText,
            active: false);
        rx -= 8f;

        // 1) 呼号与账号胶囊
        string callsign = s.Live?.Session?.Callsign ?? s.Fields.GetValueOrDefault("callsign", "未登录");
        if (string.IsNullOrWhiteSpace(callsign)) callsign = "未登录";
        string userSub = d.Width >= 1060f ? $"· {roleText}" : "";
        float wantUserW = d.MeasureText(callsign, 12f, bold: true) + (userSub.Length > 0 ? d.MeasureText(userSub, 12f) + 6f : 0f) + 38f;
        float userW = Math.Clamp(wantUserW, 96f, Math.Max(96f, rx - brandRect.Right - 10f));
        rx -= userW;
        if (rx > brandRect.Right + 6f)
        {
            DrawTopPill(d, new RectangleF(rx, py, userW, ph),
                "modal", s.Live?.Connected == true ? "account" : "login", "账号管理",
                dotColor: s.Live == null || s.Live.Connected ? VtrTheme.RxGreen : VtrTheme.TextDim,
                textLeft: callsign,
                textAccent: userSub,
                accentColor: VtrTheme.TextSub,
                active: s.Modal is "account" or "login");
        }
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
            float leftShown = Math.Min(leftW, Math.Max(32f, avail - Math.Min(accentNeed, avail * 0.68f) - 6f));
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
            ("lobby", "通讯台", VtrIcon.Comms, false),
            ("broadcast", "广播/BGM", VtrIcon.Broadcast, s.BroadcastBusy),
            ("vr", "VR 中心", VtrIcon.Vr, false),
            ("settings", "设置", VtrIcon.Settings, false),
        };
        if (s.Admin)
            items.Add(("roles", "权限管理", VtrIcon.Admin, false));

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
            case "broadcast":
                DrawPlaceholderPage(d, ws, "广播 / BGM 同步播控", "将在 Milestone 3 中接入完整广播曲库与本地缓存页面");
                break;
            case "vr":
                DrawPlaceholderPage(d, ws, "VR 控制与覆层校准中心", "将在 Milestone 3 中接入 4 子标签 VR 中心");
                break;
            case "settings":
                DrawPlaceholderPage(d, ws, "系统设置与全局无线电音效", "将在 Milestone 3 中接入设置页");
                break;
            case "about":
                DrawPlaceholderPage(d, ws, "关于 Virtual Tactical Radio", "将在 Milestone 3 中接入关于页");
                break;
            case "roles":
            case "admin":
                if (s.Admin) DrawPlaceholderPage(d, ws, "角色与权限管理", "将在 Milestone 4 中接入管理员三栏权限页");
                else VtrCommsPage.Draw(d, s, ws);
                break;
            default:
                VtrCommsPage.Draw(d, s, ws);
                break;
        }
    }

    private static void DrawPlaceholderPage(VtrDraw d, RectangleF ws, string title, string subtitle)
    {
        var card = new RectangleF(ws.X + 24f, ws.Y + 24f, ws.Width - 48f, 120f);
        d.Card(card, VtrTheme.BgPanel, VtrTheme.BorderStrong);
        d.Text(title, new RectangleF(card.X + 18f, card.Y + 20f, card.Width - 36f, 26f), 16f, VtrTheme.TextMain, bold: true);
        d.Text(subtitle, new RectangleF(card.X + 18f, card.Y + 54f, card.Width - 36f, 22f), 13f, VtrTheme.TextSub);
    }

    // ── 右侧可折叠名册（零右键：管理员行内点击「管理」展开 授角/禁言/移出 24h）──
    private static void DrawRosterPanel(VtrDraw d, ShellState s, RectangleF panel)
    {
        d.FillRect(panel, VtrTheme.BgPanel);
        d.Line(panel.X, panel.Top, panel.X, panel.Bottom, VtrTheme.Border);

        var allUsers = GetRosterRows(s);
        int onlineCount = allUsers.Count(u => u.Online);
        var filtered = s.RosterFilter == "online" ? allUsers.Where(u => u.Online).ToList() : allUsers;

        // 头部 46px
        float hdrH = 46f;
        d.Line(panel.X, panel.Top + hdrH, panel.Right, panel.Top + hdrH, VtrTheme.Border);
        d.Text($"名册 ({onlineCount}/{allUsers.Count})", new RectangleF(panel.X + 12f, panel.Top, 108f, hdrH), 12f, VtrTheme.TextSub, bold: true);

        float fx = panel.Right - 10f;
        fx -= 28f;
        d.TactileButton(new RectangleF(fx, panel.Top + 8f, 28f, 30f), "✕", "toggle-roster", "", VtrButtonStyle.Subtle, fontSize: 12f);
        fx -= 44f;
        DrawFilterChip(d, new RectangleF(fx, panel.Top + 8f, 40f, 30f), "全部", s.RosterFilter == "all", "roster-filter", "all");
        fx -= 54f;
        DrawFilterChip(d, new RectangleF(fx, panel.Top + 8f, 50f, 30f), "仅在线", s.RosterFilter == "online", "roster-filter", "online");

        // 列表滚动区
        var listRect = new RectangleF(panel.X, panel.Top + hdrH, panel.Width, Math.Max(40f, panel.Height - hdrH));
        float contentW = listRect.Width - 16f - VtrTheme.ScrollBarW;

        // 计算总高度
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
        foreach (var u in filtered)
        {
            bool expanded = s.Admin && s.ExpandedUserId == u.UserId;
            float rowH = expanded ? 98f : 58f;
            var card = new RectangleF(listRect.X + 8f, y, contentW, rowH);
            if (d.IsVisible(card))
            {
                d.BoxRounded(card, VtrTheme.RadiusSm, VtrTheme.BgCard, expanded ? VtrTheme.BorderStrong : VtrTheme.Border, 1f);

                // 第一行：在线点 + 呼号 + [禁言] + 右侧「管理」或身份标签
                d.Dot(card.X + 14f, card.Y + 18f, 4f, u.Online ? VtrTheme.RxGreen : VtrTheme.TextDim);
                float nameRight = s.Admin ? card.Right - 58f : card.Right - 76f;
                float nameMaxW = Math.Max(40f, nameRight - (card.X + 24f));
                d.Text(u.Name, new RectangleF(card.X + 24f, card.Y + 6f, nameMaxW, 22f), 13f, u.Online ? VtrTheme.TextMain : VtrTheme.TextSub, bold: true);

                if (u.Muted)
                {
                    float nw = Math.Min(nameMaxW - 38f, d.MeasureText(u.Name, 13f, bold: true) + 6f);
                    d.BadgeTag(card.X + 24f + nw, card.Y + 8f, "禁言", VtrTheme.DangerRed, Color.White, height: 18f);
                }

                if (s.Admin)
                {
                    d.TactileButton(new RectangleF(card.Right - 52f, card.Y + 6f, 44f, 26f), "管理", "toggle-user-admin", u.UserId,
                        expanded ? VtrButtonStyle.Primary : VtrButtonStyle.Subtle, fontSize: 11f);
                }
                else
                {
                    d.Text(u.RoleTag, new RectangleF(card.Right - 78f, card.Y + 6f, 70f, 22f), 11f, VtrTheme.TextDim, align: StringAlignment.Far);
                }

                // 第二行：所在频道 + 身份
                d.Text(u.Line, new RectangleF(card.X + 12f, card.Y + 32f, card.Width * 0.58f, 18f), 11f, u.Online ? VtrTheme.TextSub : VtrTheme.TextDim);
                d.Text(u.RoleTag, new RectangleF(card.X + card.Width * 0.58f, card.Y + 32f, card.Width * 0.42f - 10f, 18f), 11f, VtrTheme.TextDim, align: StringAlignment.Far);

                // 管理员行内管理动作条（零右键）
                if (expanded)
                {
                    d.Line(card.X + 8f, card.Y + 56f, card.Right - 8f, card.Y + 56f, VtrTheme.Border);
                    float ay = card.Y + 62f;
                    float ax = card.X + 8f;
                    float aw = (card.Width - 28f) / 3f;
                    d.TactileButton(new RectangleF(ax, ay, aw, 28f), "授角", "inline-grant-user", u.UserId, VtrButtonStyle.Subtle, fontSize: 11f);
                    d.TactileButton(new RectangleF(ax + aw + 6f, ay, aw, 28f), u.Muted ? "解禁" : "禁言",
                        u.Muted ? "inline-unmute-user" : "inline-mute-user", u.UserId, VtrButtonStyle.Subtle, enabled: u.Online, fontSize: 11f);
                    d.TactileButton(new RectangleF(ax + (aw + 6f) * 2f, ay, aw, 28f), "移出24h", "inline-kick-user", u.UserId,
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

    // ── 底部 70px 电台收发总控条（全页常驻）─────────────────────────────────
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

        // 解析当前发射态
        string badgeTxt = "IDLE";
        Color badgeBg = Color.FromArgb(28, 38, 54);
        Color badgeFg = VtrTheme.TextSub;
        string targetTitle = "未选择发射频道";
        string targetSub = "双击频道行上线";

        string activeTxId = s.Live != null
            ? (s.Live.IsSwitchingTx ? (s.Live.PendingChannelId ?? s.Live.TxChannelId ?? "") : (s.Live.TxChannelId ?? ""))
            : s.Target;
        bool hasTarget = !string.IsNullOrEmpty(activeTxId) || s.BroadcastBusy;

        if (s.Emergency)
        {
            badgeTxt = "MUTE"; badgeBg = VtrTheme.DangerRed; badgeFg = Color.White;
            targetTitle = "紧急静音已锁定";
            targetSub = "按 F12 或点击右侧按钮恢复发射";
        }
        else if (s.PttSafeOff)
        {
            badgeTxt = "SAFE"; badgeBg = VtrTheme.DangerRed; badgeFg = Color.White;
            targetTitle = "SAFE_OFF 安全断路";
            targetSub = string.IsNullOrEmpty(s.PttStatus) ? "请松开按键后恢复待机" : s.PttStatus;
        }
        else if (s.IsTempBorrowed || s.IsTempConnecting)
        {
            badgeTxt = "TEMP"; badgeBg = VtrTheme.TempCyan; badgeFg = VtrTheme.DarkInk;
            string tName = s.TempTargetChannel.Length > 0 ? s.ChannelName(s.TempTargetChannel) : "临时频道";
            targetTitle = (s.IsTempConnecting ? "临时连接中 · " : "临时借用 · ") + tName;
            targetSub = "松手后自动退出并切回原发射台";
        }
        else if (s.BroadcastBusy)
        {
            badgeTxt = s.Talking ? "发射中" : "BCAST";
            badgeBg = VtrTheme.BcastPurple; badgeFg = Color.White;
            string bName = s.Live?.Channels.FirstOrDefault(c => c.Kind == "broadcast" && s.Live.Listening.Contains(c.Id))?.Name ?? "全体广播";
            targetTitle = bName;
            targetSub = "独占广播模式 · 全员收听";
        }
        else if (!string.IsNullOrEmpty(activeTxId))
        {
            bool txConnecting = s.Live != null && (s.Live.IsSwitchingTx || !s.Live.TxMediaReady);
            badgeTxt = txConnecting ? "连接中" : (s.Talking ? "发射中" : "TX");
            badgeBg = s.Talking ? VtrTheme.TxBright : VtrTheme.TxAmber;
            badgeFg = VtrTheme.DarkInkAlt;
            targetTitle = s.ChannelName(activeTxId);
            targetSub = txConnecting ? "正在建立发射媒体通道…"
                : s.Talking ? "正在向频道发射语音…"
                : "按住空格 / 手势 / 右侧按钮发言";
        }

        // 左侧切角状态徽章 + 标题
        float cy = dock.Y + (dock.Height - 44f) * 0.5f;
        var badgeRect = new RectangleF(14f, cy, 66f, 44f);
        d.FillChamfer(badgeRect, 6f, badgeBg);
        d.Text(badgeTxt, badgeRect, 13f, badgeFg, bold: true, mono: true, align: StringAlignment.Center);

        float rightBtnW = 136f;
        var muteRect = new RectangleF(dock.Right - rightBtnW - 14f, dock.Y + 12f, rightBtnW, VtrTheme.DockButtonH);

        // 中部控制组宽计算
        float prevW = 86f, pttW = 176f, nextW = 86f, vuW = d.Width >= 1040f ? 104f : 0f, dbW = d.Width >= 1040f ? 44f : 0f;
        float centerTotalW = prevW + 8f + pttW + 8f + nextW + (vuW > 0 ? 12f + vuW + 6f + dbW : 0f);
        float leftInfoX = badgeRect.Right + 10f;
        float centerX = MathF.Max(leftInfoX + 168f, (dock.Width - centerTotalW) * 0.5f + 16f);
        if (centerX + centerTotalW > muteRect.Left - 12f)
            centerX = MathF.Max(leftInfoX + 120f, muteRect.Left - 12f - centerTotalW);

        float leftInfoW = Math.Max(80f, centerX - leftInfoX - 10f);
        d.Text(targetTitle, new RectangleF(leftInfoX, dock.Y + 13f, leftInfoW, 24f), 15f, VtrTheme.TextMain, bold: true);
        d.Text(targetSub, new RectangleF(leftInfoX, dock.Y + 38f, leftInfoW, 18f), 11f, dangerState ? VtrTheme.DangerText : VtrTheme.TextSub);

        // 中部：上一台 / 按住手动 PTT (Space) / 下一台 / 10段 VU + dB
        float btnY = dock.Y + 12f;
        bool canSwitch = !s.BroadcastBusy && (s.Live == null || s.Live.Connected);
        d.TactileButton(new RectangleF(centerX, btnY, prevW, VtrTheme.DockButtonH), "◀ 上一台", "switch-channel", "prev",
            VtrButtonStyle.Default, enabled: canSwitch, fontSize: 13f);

        // 手动 PTT 专用大按钮
        var pttRect = new RectangleF(centerX + prevW + 8f, btnY, pttW, VtrTheme.DockButtonH);
        bool pttEnabled = !dangerState && hasTarget;
        var pttHit = d.AddHit(pttRect, "ptt", "", "按住手动 PTT", enabled: pttEnabled, hold: true);
        bool pttHover = pttEnabled && d.IsHovered(pttHit.Key);
        Color pttBg = !pttEnabled ? Color.FromArgb(20, 27, 41) : s.Talking ? VtrTheme.TxAmber : pttHover ? Color.FromArgb(30, 44, 66) : Color.FromArgb(20, 30, 46);
        Color pttBorder = !pttEnabled ? Color.FromArgb(71, 85, 105) : VtrTheme.TxAmber;
        Color pttFg = !pttEnabled ? VtrTheme.TextSub : s.Talking ? VtrTheme.DarkInkAlt : VtrTheme.TxLabel;
        d.BoxRounded(pttRect, VtrTheme.RadiusSm, pttBg, pttBorder, 2f);
        d.Text(s.Talking ? "● 正在发射 (松开结束)" : "按住手动 PTT (Space)", pttRect, 13.5f, pttFg, bold: true, align: StringAlignment.Center);

        float nextX = pttRect.Right + 8f;
        d.TactileButton(new RectangleF(nextX, btnY, nextW, VtrTheme.DockButtonH), "下一台 ▶", "switch-channel", "next",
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

        // 右侧：高对比紧急静音 (F12)
        var muteHit = d.AddHit(muteRect, "emergency", "", s.Emergency ? "解除静音" : "紧急静音");
        bool muteHover = d.IsHovered(muteHit.Key);
        Color mBg = s.Emergency ? VtrTheme.DangerRed : muteHover ? VtrTheme.DangerBtnHov : VtrTheme.DangerBtnBg;
        Color mBorder = s.Emergency ? Color.FromArgb(254, 205, 211) : muteHover ? VtrTheme.DangerRed : VtrTheme.DangerBorder;
        Color mFg = s.Emergency ? Color.White : VtrTheme.DangerText;
        d.BoxRounded(muteRect, VtrTheme.RadiusSm, mBg, mBorder, 2f);
        d.Text(s.Emergency ? "解除静音 (F12)" : "紧急静音 (F12)", muteRect, 13f, mFg, bold: true, align: StringAlignment.Center);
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

        // 点击背景空白关闭弹层
        d.AddHit(new RectangleF(0, 0, d.Width, d.Height), "close-menu", "", "关闭菜单");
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

    private static void DrawModalOverlay(VtrDraw d, ShellState s)
    {
        // 模态弹窗遮罩清空下层全部命中区，仅顶部模态响应交互
        d.Hits.Clear();
        d.ScrollRegions.Clear();
        d.FillRect(new RectangleF(0, 0, d.Width, d.Height), VtrTheme.ModalMask);

        float mw = Math.Min(480f, d.Width - 40f);
        float mh = 220f;
        var box = new RectangleF((d.Width - mw) * 0.5f, (d.Height - mh) * 0.5f, mw, mh);
        d.BoxRounded(box, VtrTheme.RadiusMd, VtrTheme.BgPanel, VtrTheme.BorderStrong, 1.5f);
        string title = s.Live?.Reconnecting == true ? "连接中断，正在重连" : $"弹窗：{s.Modal}";
        d.Text(title, new RectangleF(box.X + 18f, box.Y + 14f, box.Width - 76f, 28f), 15f, VtrTheme.TextMain, bold: true);
        if (s.Live?.Reconnecting != true)
            d.TactileButton(new RectangleF(box.Right - 46f, box.Y + 12f, 32f, 30f), "✕", "close", "", VtrButtonStyle.Subtle);
        d.Line(box.X + 16f, box.Y + 50f, box.Right - 16f, box.Y + 50f, VtrTheme.Border);
        d.Text("完整暗色弹窗体系将在 Milestone 4 接入。", new RectangleF(box.X + 18f, box.Y + 68f, box.Width - 36f, 24f), 13f, VtrTheme.TextSub);
        if (s.Live?.Reconnecting == true)
        {
            d.TactileButton(new RectangleF(box.Right - 108f, box.Bottom - 54f, 92f, 38f), "退出登录", "logout", "", VtrButtonStyle.Danger);
        }
        else
        {
            d.TactileButton(new RectangleF(box.Right - 108f, box.Bottom - 54f, 92f, 38f), "关闭", "close", "", VtrButtonStyle.Primary);
        }
    }

    private static void DrawToast(VtrDraw d, string message)
    {
        float tw = Math.Clamp(d.MeasureText(message, 13f, bold: true) + 32f, 160f, Math.Min(540f, d.Width - 40f));
        var rect = new RectangleF((d.Width - tw) * 0.5f, VtrTheme.TopBarH + 8f, tw, 34f);
        d.BoxRounded(rect, VtrTheme.RadiusSm, VtrTheme.ToastBg, VtrTheme.Accent, 1f);
        d.Text(message, rect, 13f, Color.White, bold: true, align: StringAlignment.Center);
    }

    internal static List<RosterRow> GetRosterRows(ShellState s)
    {
        if (s.Live != null) return s.Roster;
        // Demo 模式构造统一名册行
        var rows = new List<RosterRow>(s.Members.Count);
        for (int i = 0; i < s.Members.Count; i++)
        {
            var m = s.Members[i];
            string status = s.MemberStatus(i);
            bool online = status != "空闲" || i < 9;
            var roleIds = s.MemberRoles.GetValueOrDefault(m.Name)?.ToArray() ?? [];
            string roleTag = roleIds.Length > 0 ? "[" + s.RoleLabel(roleIds[0]) + "]" : "无身份";
            rows.Add(new RosterRow(m.Name, m.Name, roleTag, online ? s.MemberChannel(i) : "离线", online, roleIds, [m.Name], status == "已禁言"));
        }
        return rows;
    }

    private static int CountOnlineUsers(ShellState s) => GetRosterRows(s).Count(u => u.Online);
}
