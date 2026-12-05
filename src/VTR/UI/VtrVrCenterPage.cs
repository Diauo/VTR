using System.Drawing;
using VTR.Localization;

namespace VTR.UI;

/// <summary>
/// VR 控制与覆层校准中心（4 个子标签：手势 / 覆层与 HUD / 校准 / 调试[管理]）。
/// </summary>
public static class VtrVrCenterPage
{
    public static void Draw(VtrDraw d, ShellState s, RectangleF ws)
    {
        if (s.VrSubTab == "debug" && !s.Admin) s.VrSubTab = "gesture";

        float pad = 16f;
        float contentW = ws.Width - pad * 2f - VtrTheme.ScrollBarW;

        float tabBarH = 58f;
        var tabBar = new RectangleF(ws.X, ws.Y, ws.Width, tabBarH);
        d.FillRect(tabBar, VtrTheme.BgBase);
        d.Line(ws.X + pad, tabBar.Bottom - 1f, ws.Right - pad, tabBar.Bottom - 1f, VtrTheme.Border);

        var tabs = new List<(string Id, string Label)>
        {
            ("gesture", Loc.T("vr.tab.gesture")),
            ("overlay", Loc.T("vr.tab.overlay")),
            ("calib", Loc.T("vr.tab.calib")),
        };
        if (s.Admin) tabs.Add(("debug", Loc.T("vr.tab.debug")));

        float tx = ws.X + pad;
        foreach (var tab in tabs)
        {
            float tw = Math.Max(88f, d.MeasureText(tab.Label, 13f, bold: true) + 30f);
            var r = new RectangleF(tx, ws.Y + 10f, tw, 40f);
            bool active = s.VrSubTab == tab.Id;
            var hit = d.AddHit(r, "vr-subtab", tab.Id, tab.Label);
            bool hov = d.IsHovered(hit.Key);
            d.BoxRounded(r, VtrTheme.RadiusSm,
                active ? VtrTheme.AccentSoft : hov ? VtrTheme.BgCardHover : VtrTheme.BgCard,
                active || (hov && d.VrMode) ? VtrTheme.Accent : hov ? VtrTheme.BorderStrong : VtrTheme.Border, 1f);
            d.Text(tab.Label, r, 13f, active ? VtrTheme.Accent : hov ? Color.White : VtrTheme.TextSub, bold: true, align: StringAlignment.Center);
            tx += tw + 8f;
        }

        var bodyArea = new RectangleF(ws.X, tabBar.Bottom, ws.Width, Math.Max(80f, ws.Height - tabBarH));
        float totalH = MeasureTabHeight(s, contentW);
        float maxScroll = Math.Max(0f, totalH - bodyArea.Height);
        s.ScrollMax["vr"] = maxScroll;
        s.VrScrollPx = Math.Clamp(s.VrScrollPx, 0f, maxScroll);
        d.RegisterScrollRegion(bodyArea, "vr", maxScroll);

        d.PushClip(new RectangleF(bodyArea.X, bodyArea.Y, bodyArea.Width - VtrTheme.ScrollBarW, bodyArea.Height));
        float x = bodyArea.X + pad;
        float y = bodyArea.Y + 14f - s.VrScrollPx;

        switch (s.VrSubTab)
        {
            case "overlay": DrawOverlayTab(d, s, x, y, contentW); break;
            case "calib": DrawCalibTab(d, s, x, y, contentW); break;
            case "debug": DrawDebugTab(d, s, x, y, contentW); break;
            default: DrawGestureTab(d, s, x, y, contentW); break;
        }

        d.PopClip();

        if (maxScroll > 0f)
        {
            d.ScrollBar(new RectangleF(bodyArea.Right - VtrTheme.ScrollBarW, bodyArea.Y, VtrTheme.ScrollBarW, bodyArea.Height),
                s.VrScrollPx, maxScroll, bodyArea.Height / Math.Max(1f, totalH), "scroll-bar", "vr");
        }
    }

    private static float MeasureTabHeight(ShellState s, float w)
    {
        bool twoCol = w >= 600f;
        return s.VrSubTab switch
        {
            "overlay" => 14f + (w >= 720f ? 56f : 118f) + 12f + (w >= 720f ? 56f : 118f) + 14f + (twoCol ? 414f : 746f) + 20f,
            "calib" => 14f + (twoCol ? 548f : 790f) + 20f,
            "debug" => 14f + 420f + 20f,
            _ => 14f + (s.VrUnavailable ? 210f : 168f) + 14f + 242f + 14f + (164f + Math.Max(1, s.TemporaryChannels.Count) * 68f) + 20f,
        };
    }

    private static void DrawGestureTab(VtrDraw d, ShellState s, float x, float y, float w)
    {
        float card1H = s.VrUnavailable ? 210f : 168f;
        var card1 = new RectangleF(x, y, w, card1H);
        if (d.IsVisible(card1))
        {
            d.Card(card1);
            float cx = card1.X + 16f, cw = card1.Width - 32f, cy = card1.Y + 14f;
            d.Text(Loc.T("vr.gesture.zone_title"), new RectangleF(cx, cy, cw * 0.5f, 22f), 14f, VtrTheme.TextMain, bold: true);

            string lStr = s.LeftDistance is float l ? l.ToString("0.00") + "m" : "—";
            string rStr = s.RightDistance is float r ? r.ToString("0.00") + "m" : "—";
            string vrStatusTxt = s.Live == null ? $"{Loc.T("vr.status.ready")} · L:0.34m R:0.18m"
                : s.VrReady ? $"{Loc.T("vr.status.ready")} · L:{lStr} R:{rStr}"
                : s.VrStatus;
            d.Text(vrStatusTxt, new RectangleF(cx + cw * 0.42f, cy, cw * 0.58f, 22f), 12f,
                s.Live == null || s.VrReady ? VtrTheme.RxGreen : VtrTheme.DangerText, mono: true, align: StringAlignment.Far);
            cy += 34f;

            float sw = (cw - 24f) / 3f;
            d.SliderRow(new RectangleF(cx, cy, sw, 46f), Loc.T("vr.gesture.enter"), "enter", 0.05f, 0.50f);
            d.SliderRow(new RectangleF(cx + sw + 12f, cy, sw, 46f), Loc.T("vr.gesture.exit"), "exit", 0.05f, 0.60f);
            d.SliderRow(new RectangleF(cx + (sw + 12f) * 2f, cy, sw, 46f), Loc.T("vr.gesture.debounce"), "debounce", 0f, 300f);
            cy += 54f;

            d.ToggleTile(new RectangleF(cx, cy, cw, 44f), Loc.T("vr.gesture.disable_right"),
                s.Switches.GetValueOrDefault("disable-right-hand"), "toggle", "disable-right-hand", fontSize: 12.5f);
            cy += 52f;

            if (s.VrUnavailable)
            {
                var warnRect = new RectangleF(cx, cy, cw, 38f);
                d.BoxRounded(warnRect, VtrTheme.RadiusSm, VtrTheme.DangerSoft, VtrTheme.DangerBorder, 1f);
                float btnW = s.VrNeedsElevation ? 136f : 0f;
                d.Text(string.IsNullOrEmpty(s.VrHint) ? Loc.T("vr.status.waiting") : s.VrHint,
                    new RectangleF(warnRect.X + 10f, warnRect.Y, warnRect.Width - btnW - 20f, warnRect.Height), 12f, VtrTheme.DangerText);
                if (s.VrNeedsElevation)
                    d.TactileButton(new RectangleF(warnRect.Right - 132f, warnRect.Y + 4f, 126f, 30f), Loc.T("vr.status.elevate"), "vr-elevate", "", VtrButtonStyle.Danger, fontSize: 12f);
            }
        }
        y += card1H + 14f;

        float card2H = 242f;
        var card2 = new RectangleF(x, y, w, card2H);
        if (d.IsVisible(card2))
        {
            d.Card(card2);
            float cx = card2.X + 16f, cw = card2.Width - 32f, cy = card2.Y + 14f;
            d.Text(Loc.T("vr.gesture.base_title"), new RectangleF(cx, cy, 160f, 22f), 14f, VtrTheme.TextMain, bold: true);
            d.Text(Loc.T("vr.gesture.combo_tip"), new RectangleF(cx + 160f, cy, cw - 160f, 22f), 12f, VtrTheme.TextSub, align: StringAlignment.Far);
            cy += 34f;

            (string Label, string Key)[] baseItems =
            [
                (Loc.T("vr.gesture.func.ptt"), "map:发射"),
                (Loc.T("vr.gesture.func.next"), "map:向前循环切换"),
                (Loc.T("vr.gesture.func.prev"), "map:向后循环切换"),
            ];
            foreach (var it in baseItems)
            {
                DrawGestureRow(d, s, new RectangleF(cx, cy, cw, 58f), it.Label, it.Key, isTemp: false, channelId: null);
                cy += 64f;
            }
        }
        y += card2H + 14f;

        int tempRows = s.TemporaryChannels.Count;
        float card3H = 164f + Math.Max(1, tempRows) * 68f;
        var card3 = new RectangleF(x, y, w, card3H);
        if (d.IsVisible(card3))
        {
            d.Card(card3);
            float cx = card3.X + 16f, cw = card3.Width - 32f, cy = card3.Y + 14f;
            d.Text(Loc.T("vr.gesture.temp_title"), new RectangleF(cx, cy, cw - 70f, 22f), 14f, VtrTheme.TextMain, bold: true);
            string cntBadge = Loc.F("vr.gesture.temp_count", tempRows);
            float bw = d.MeasureText(cntBadge, 11f, bold: true, mono: true) + 14f;
            d.BadgeTag(card3.Right - 16f - bw, cy + 1f, cntBadge, VtrTheme.TempSoft, VtrTheme.TempCyan);
            cy += 34f;

            var addBar = new RectangleF(cx, cy, cw, 54f);
            d.BoxRounded(addBar, VtrTheme.RadiusSm, Color.FromArgb(12, 17, 27), VtrTheme.Border, 1f);
            d.Text(Loc.T("vr.gesture.temp_select"), new RectangleF(addBar.X + 12f, addBar.Y, 72f, addBar.Height), 12f, VtrTheme.TextSub, bold: true);

            string candidateId = ResolveTempAddCandidate(s);
            string candidateLabel = string.IsNullOrEmpty(candidateId) ? Loc.T("vr.gesture.temp_none_avail") : s.ChannelName(candidateId);
            float addBtnW = 86f;
            float dropX = addBar.X + 86f;
            float dropW = Math.Max(120f, addBar.Right - addBtnW - 22f - dropX);
            d.DropdownField(new RectangleF(dropX, addBar.Y + 8f, dropW, 38f), "", "temp-add-channel", candidateLabel, enabled: candidateId.Length > 0);
            d.TactileButton(new RectangleF(addBar.Right - addBtnW - 10f, addBar.Y + 8f, addBtnW, 38f),
                Loc.T("vr.gesture.temp_add"), "add-temp-selected", candidateId, VtrButtonStyle.Primary, enabled: candidateId.Length > 0, fontSize: 12.5f);
            cy += 64f;

            if (tempRows == 0)
            {
                var empty = new RectangleF(cx, cy, cw, 56f);
                d.BoxRounded(empty, VtrTheme.RadiusSm, VtrTheme.BgCard, VtrTheme.Border, 1f);
                d.Text(Loc.T("vr.gesture.temp_empty"), empty, 12.5f, VtrTheme.TextDim, align: StringAlignment.Center);
                cy += 66f;
            }
            else
            {
                foreach (string chId in s.TemporaryChannels)
                {
                    DrawGestureRow(d, s, new RectangleF(cx, cy, cw, 60f), s.ChannelName(chId), "temp:" + chId, isTemp: true, channelId: chId);
                    cy += 68f;
                }
            }

            var dbgRect = new RectangleF(cx, cy + 2f, cw, 36f);
            d.BoxRounded(dbgRect, VtrTheme.RadiusSm, VtrTheme.BgInput, VtrTheme.Border, 1f);
            string dbgLine = s.Live == null
                ? Loc.F("vr.gesture.debug_prefix", "L=0.34m · R=0.18m | 待机")
                : Loc.F("vr.gesture.debug_prefix", $"{s.VrDebug}  {s.VrDebugTarget}");
            d.Text(dbgLine, new RectangleF(dbgRect.X + 12f, dbgRect.Y, dbgRect.Width - 24f, dbgRect.Height), 12f, VtrTheme.TextSub, mono: true);
        }
    }

    private static void DrawGestureRow(VtrDraw d, ShellState s, RectangleF row, string title, string key, bool isTemp, string? channelId)
    {
        if (!d.IsVisible(row)) return;
        d.BoxRounded(row, VtrTheme.RadiusSm, VtrTheme.BgCard, VtrTheme.Border, 1f);
        if (isTemp) d.FillRounded(new RectangleF(row.X, row.Y, 3.5f, row.Height), 1.5f, VtrTheme.TempCyan);

        bool leftOn = s.Switches.GetValueOrDefault(key + ":left");
        bool rightOn = s.Switches.GetValueOrDefault(key + ":right");
        bool trigOn = s.Switches.GetValueOrDefault(key + ":trigger");
        bool gripOn = s.Switches.GetValueOrDefault(key + ":grip");
        bool stickOn = s.Switches.GetValueOrDefault(key + ":stick");
        bool rightDisabled = s.Switches.GetValueOrDefault("disable-right-hand");
        bool suppressedByRight = rightOn && rightDisabled;

        string trigLbl = Loc.T("vr.gesture.key_trigger");
        string gripLbl = Loc.T("vr.gesture.key_grip");
        string stickLbl = Loc.T("vr.gesture.key_stick");
        string leftLbl = Loc.T("vr.gesture.hand_left");
        string rightLbl = Loc.T("vr.gesture.hand_right");

        var btnNames = new List<string>(3);
        if (trigOn) btnNames.Add(trigLbl);
        if (gripOn) btnNames.Add(gripLbl);
        if (stickOn) btnNames.Add(stickLbl);
        string handName = leftOn ? leftLbl : rightOn ? rightLbl : Loc.T("vr.gesture.hand_none");
        string comboSummary = $"{handName} · {(btnNames.Count > 0 ? string.Join(" + ", btnNames) : Loc.T("vr.gesture.key_none"))}"
            + (suppressedByRight ? $" ({Loc.T("vr.gesture.right_disabled_tag")})" : "");

        float lx = row.X + 14f;
        if (isTemp)
        {
            float tagW = d.BadgeTag(lx, row.Y + 9f, Loc.T("dock.badge.temp"), VtrTheme.TempSoft, VtrTheme.TempCyan, height: 18f);
            d.Text(title, new RectangleF(lx + tagW + 6f, row.Y + 6f, 160f, 24f), 13.5f, VtrTheme.TextMain, bold: true);
        }
        else
        {
            d.Text(title, new RectangleF(lx, row.Y + 6f, 180f, 24f), 13.5f, VtrTheme.TextMain, bold: true);
        }
        d.Text(comboSummary, new RectangleF(lx, row.Y + 32f, 230f, 18f), 11f,
            (leftOn || rightOn) && !suppressedByRight ? (isTemp ? VtrTheme.TempCyan : VtrTheme.Accent) : VtrTheme.DangerText, mono: true);

        float rx = row.Right - 10f;
        float by = row.Y + (row.Height - 38f) * 0.5f;

        if (isTemp && channelId != null)
        {
            rx -= 56f;
            d.TactileButton(new RectangleF(rx, by, 56f, 38f), Loc.T("vr.gesture.temp_remove"), "delete-temporary", channelId, VtrButtonStyle.Danger, fontSize: 12f);
            rx -= 8f;
        }

        float comboW = 198f;
        rx -= comboW;
        d.SegmentedGroup(new RectangleF(rx, by, comboW, 38f),
        [
            new((trigOn ? "✓ " : "") + trigLbl, "gesture-btn", key + ":trigger", trigOn, AmberActive: true),
            new((gripOn ? "✓ " : "") + gripLbl, "gesture-btn", key + ":grip", gripOn, AmberActive: true),
            new((stickOn ? "✓ " : "") + stickLbl, "gesture-btn", key + ":stick", stickOn, AmberActive: true),
        ], fontSize: 12f, mono: false);
        rx -= 10f;

        float handW = 112f;
        rx -= handW;
        d.SegmentedGroup(new RectangleF(rx, by, handW, 38f),
        [
            new(leftLbl, "hand", key + ":left", leftOn),
            new(rightLbl, "hand", key + ":right", rightOn, Enabled: !rightDisabled),
        ], fontSize: 12f, mono: false);
    }

    private static void DrawOverlayTab(VtrDraw d, ShellState s, float x, float y, float w)
    {
        bool fourCol = w >= 720f;
        float gap = 10f;
        int cols = fourCol ? 4 : 2;
        float tileW = (w - gap * (cols - 1)) / cols;
        (string Title, string Key)[] toggles =
        [
            (Loc.T("vr.overlay.sw_master"), "ovl-enabled"),
            (Loc.T("vr.overlay.sw_hud"), "ovl-hud-enabled"),
            (Loc.T("vr.overlay.sw_wrist"), "ovl-wrist-enabled"),
            (Loc.T("vr.overlay.sw_haptics"), "ovl-haptics-enabled"),
        ];
        for (int i = 0; i < toggles.Length; i++)
        {
            int col = i % cols, row = i / cols;
            var r = new RectangleF(x + col * (tileW + gap), y + row * 58f, tileW, 52f);
            if (d.IsVisible(r))
                d.ToggleTile(r, toggles[i].Title, s.Switches.GetValueOrDefault(toggles[i].Key, true), "toggle", toggles[i].Key);
        }
        y += (fourCol ? 56f : 114f) + 12f;

        // 第二排开关：双模式常驻开关 + 头像显示 + 滚动字幕显示（受服务端总开关联动管控）
        bool srvAvatarOn = s.Live == null || s.Features.AvatarEnabled;
        bool srvSttOn = s.Live == null || s.Features.SttActive;
        (string Title, string Key, bool Enabled)[] enhToggles =
        [
            (Loc.T("vr.overlay.sw_ambient"), "ovl-hud-ambient", true),
            (srvAvatarOn ? Loc.T("vr.overlay.sw_avatars") : Loc.T("vr.overlay.sw_avatars_srv_off"), "ovl-hud-avatars", srvAvatarOn),
            (srvSttOn ? Loc.T("vr.overlay.sw_subtitles") : Loc.T("vr.overlay.sw_subtitles_srv_off"), "ovl-hud-subtitles", srvSttOn),
        ];
        int enhCols = fourCol ? 3 : 2;
        float enhTileW = (w - gap * (enhCols - 1)) / enhCols;
        for (int i = 0; i < enhToggles.Length; i++)
        {
            int col = i % enhCols, row = i / enhCols;
            var r = new RectangleF(x + col * (enhTileW + gap), y + row * 58f, enhTileW, 52f);
            if (d.IsVisible(r))
            {
                bool isOn = enhToggles[i].Enabled && s.Switches.GetValueOrDefault(enhToggles[i].Key, true);
                d.ToggleTile(r, enhToggles[i].Title, isOn, "toggle", enhToggles[i].Key, enabled: enhToggles[i].Enabled, fontSize: 12.5f);
            }
        }
        y += (fourCol ? 56f : 114f) + 14f;

        bool twoCol = w >= 600f;
        float colW = twoCol ? (w - 12f) * 0.5f : w;
        var hudCard = new RectangleF(x, y, colW, 404f);
        var wristCard = twoCol ? new RectangleF(x + colW + 12f, y, colW, 404f) : new RectangleF(x, y + 418f, colW, 316f);

        if (d.IsVisible(hudCard))
        {
            d.Card(hudCard);
            float cx = hudCard.X + 16f, cw = hudCard.Width - 32f, cy = hudCard.Y + 14f;
            d.Text(Loc.T("vr.overlay.hud_title"), new RectangleF(cx, cy, cw, 22f), 14f, VtrTheme.TextMain, bold: true);
            cy += 34f;
            d.SliderRow(new RectangleF(cx, cy, cw, 44f), Loc.T("vr.overlay.hud_width"), "ovl-hud-width", 0.25f, 0.80f); cy += 48f;
            d.SliderRow(new RectangleF(cx, cy, cw, 44f), Loc.T("vr.overlay.hud_dist"), "ovl-hud-dist", 0.45f, 1.20f); cy += 48f;
            d.SliderRow(new RectangleF(cx, cy, cw, 44f), Loc.T("vr.overlay.hud_curve"), "ovl-hud-curve", 0.00f, 0.50f); cy += 48f;
            d.SliderRow(new RectangleF(cx, cy, cw, 44f), Loc.T("vr.overlay.hud_alpha"), "ovl-hud-alpha", 20f, 100f); cy += 48f;
            d.SliderRow(new RectangleF(cx, cy, cw, 44f), Loc.T("vr.overlay.hud_ox"), "ovl-hud-ox", -0.30f, 0.30f); cy += 48f;
            d.SliderRow(new RectangleF(cx, cy, cw, 44f), Loc.T("vr.overlay.hud_oy"), "ovl-hud-oy", -0.25f, 0.25f); cy += 52f;

            // 激活态右侧停靠头像排布方式（横向 / 竖向）
            float lblW = Math.Max(120f, cw - 156f);
            d.Text(Loc.T("vr.overlay.avatar_layout"), new RectangleF(cx, cy, lblW, 36f), 12.5f, VtrTheme.TextSub, bold: true);
            d.SegmentedGroup(new RectangleF(cx + cw - 148f, cy, 148f, 36f),
            [
                new(Loc.T("vr.overlay.layout_horiz"), "ovl-avatar-layout", "horizontal", s.OverlayActiveAvatarLayout != "vertical"),
                new(Loc.T("vr.overlay.layout_vert"), "ovl-avatar-layout", "vertical", s.OverlayActiveAvatarLayout == "vertical"),
            ], fontSize: 12f, mono: false);
        }

        if (d.IsVisible(wristCard))
        {
            d.Card(wristCard);
            float cx = wristCard.X + 16f, cw = wristCard.Width - 32f, cy = wristCard.Y + 14f;
            d.Text(Loc.T("vr.overlay.wrist_title"), new RectangleF(cx, cy, cw, 22f), 14f, VtrTheme.TextMain, bold: true);
            cy += 34f;
            d.ToggleTile(new RectangleF(cx, cy, cw, 48f), Loc.T("vr.overlay.sw_laser"), s.Switches.GetValueOrDefault("ovl-laser-enabled", true), "toggle", "ovl-laser-enabled");
            cy += 58f;
            d.SliderRow(new RectangleF(cx, cy, cw, 44f), Loc.T("vr.overlay.wrist_width"), "ovl-wrist-width", 0.15f, 0.90f); cy += 52f;
            d.SliderRow(new RectangleF(cx, cy, cw, 44f), Loc.T("vr.overlay.wrist_alpha"), "ovl-wrist-alpha", 20f, 100f); cy += 52f;
            d.SliderRow(new RectangleF(cx, cy, cw, 44f), Loc.T("vr.overlay.ray_oz"), "ovl-ray-oz", -0.12f, 0.12f); cy += 60f;
            d.TactileButton(new RectangleF(cx, cy, cw, 38f), Loc.T("vr.overlay.reset_all"), "ovl-reset-all", "", VtrButtonStyle.Default);
        }
    }

    private static void DrawCalibTab(VtrDraw d, ShellState s, float x, float y, float w)
    {
        bool twoCol = w >= 600f;
        float colW = twoCol ? (w - 12f) * 0.5f : w;
        var leftCard = new RectangleF(x, y, colW, 534f);
        var rightCard = twoCol ? new RectangleF(x + colW + 12f, y, colW, 296f) : new RectangleF(x, y + 548f, colW, 240f);

        if (d.IsVisible(leftCard))
        {
            d.Card(leftCard);
            float cx = leftCard.X + 16f, cw = leftCard.Width - 32f, cy = leftCard.Y + 14f;
            d.Text(Loc.T("vr.calib.fine_title"), new RectangleF(cx, cy, cw, 22f), 14f, VtrTheme.TextMain, bold: true);
            cy += 34f;

            float hw = (cw - 10f) * 0.56f;
            float sw = cw - 10f - hw;
            d.SegmentedGroup(new RectangleF(cx, cy, hw, 38f),
            [
                new(Loc.T("vr.calib.hand_auto"), "ovl-wrist-hand-set", "auto", s.OverlayWristHandLabel == "auto"),
                new(Loc.T("vr.gesture.hand_left"), "ovl-wrist-hand-set", "left", s.OverlayWristHandLabel == "左手"),
                new(Loc.T("vr.gesture.hand_right"), "ovl-wrist-hand-set", "right", s.OverlayWristHandLabel == "右手"),
            ], fontSize: 12f, mono: false);
            d.SegmentedGroup(new RectangleF(cx + hw + 10f, cy, sw, 38f),
            [
                new(Loc.T("vr.calib.side_back"), "ovl-wrist-side-set", "back", s.OverlayWristSideLabel != "内侧"),
                new(Loc.T("vr.calib.side_inner"), "ovl-wrist-side-set", "inner", s.OverlayWristSideLabel == "内侧"),
            ], fontSize: 12f, mono: false);
            cy += 48f;

            d.ToggleTile(new RectangleF(cx, cy, cw, 48f), Loc.T("vr.overlay.sw_wrist_always"), s.OverlayWristAlwaysShow, "ovl-wrist-always", "");
            cy += 58f;

            d.SliderRow(new RectangleF(cx, cy, cw, 44f), Loc.T("vr.overlay.wrist_maxdist"), "ovl-wrist-maxdist", 0.30f, 0.85f); cy += 48f;
            d.SliderRow(new RectangleF(cx, cy, cw, 44f), Loc.T("vr.calib.ray_pitch"), "ovl-ray-pitch", -60f, 30f); cy += 48f;
            d.SliderRow(new RectangleF(cx, cy, cw, 44f), Loc.T("vr.calib.ray_yaw"), "ovl-ray-yaw", -45f, 45f); cy += 48f;
            d.SliderRow(new RectangleF(cx, cy, cw, 44f), Loc.T("vr.calib.show_angle"), "ovl-wrist-show", 15f, 65f); cy += 48f;
            d.SliderRow(new RectangleF(cx, cy, cw, 44f), Loc.T("vr.calib.ox"), "ovl-wrist-ox", -0.25f, 0.25f); cy += 48f;
            d.SliderRow(new RectangleF(cx, cy, cw, 44f), Loc.T("vr.calib.oy"), "ovl-wrist-oy", -0.25f, 0.25f); cy += 48f;
            d.SliderRow(new RectangleF(cx, cy, cw, 44f), Loc.T("vr.calib.oz"), "ovl-wrist-oz", -0.25f, 0.25f);
        }

        if (d.IsVisible(rightCard))
        {
            d.Card(rightCard);
            float cx = rightCard.X + 16f, cw = rightCard.Width - 32f, cy = rightCard.Y + 14f;
            d.Text(Loc.T("vr.calib.auto_title"), new RectangleF(cx, cy, cw, 22f), 14f, VtrTheme.TextMain, bold: true);
            cy += 34f;

            string poseTxt = s.OverlayAutoCalSeconds > 0
                ? Loc.F("vr.calib.auto_wrist_cd", s.OverlayAutoCalSeconds)
                : Loc.T("vr.calib.auto_wrist");
            d.TactileButton(new RectangleF(cx, cy, cw, 56f), poseTxt, "ovl-auto-cal", "",
                s.OverlayAutoCalSeconds > 0 ? VtrButtonStyle.Tx : VtrButtonStyle.Primary, fontSize: 15f);
            cy += 66f;

            string rayTxt = s.OverlayAutoRayCalSeconds > 0
                ? Loc.F("vr.calib.auto_ray_cd", s.OverlayAutoRayCalSeconds)
                : Loc.T("vr.calib.auto_ray");
            d.TactileButton(new RectangleF(cx, cy, cw, 56f), rayTxt, "ovl-auto-ray-cal", "",
                s.OverlayAutoRayCalSeconds > 0 ? VtrButtonStyle.Tx : VtrButtonStyle.Default, fontSize: 15f);
            cy += 68f;

            d.TactileButton(new RectangleF(cx, cy, cw, 40f), Loc.T("vr.calib.reset_wrist"), "ovl-wrist-reset", "", VtrButtonStyle.Default);
            cy += 48f;
            d.Text(Loc.T("vr.calib.save_hint"), new RectangleF(cx, cy, cw, 20f), 11.5f, VtrTheme.TextDim);
        }
    }

    private static void DrawDebugTab(VtrDraw d, ShellState s, float x, float y, float w)
    {
        var card = new RectangleF(x, y, w, 400f);
        if (!d.IsVisible(card)) return;
        d.Card(card);
        float cx = card.X + 16f, cw = card.Width - 32f, cy = card.Y + 14f;

        d.Text(Loc.T("vr.debug.title"), new RectangleF(cx, cy, cw - 240f, 36f), 14f, VtrTheme.TextMain, bold: true);
        d.TactileButton(new RectangleF(card.Right - 16f - 96f, cy, 96f, 36f), Loc.T("vr.debug.copy"), "ovl-copy-debug", "", VtrButtonStyle.Default, fontSize: 12.5f);
        d.TactileButton(new RectangleF(card.Right - 16f - 96f - 8f - 116f, cy, 116f, 36f), Loc.T("vr.debug.apply_rec"), "ovl-apply-rec", "", VtrButtonStyle.Primary, fontSize: 12.5f);
        cy += 48f;

        var term = new RectangleF(cx, cy, cw, 224f);
        d.BoxRounded(term, VtrTheme.RadiusSm, VtrTheme.BgInput, VtrTheme.Border, 1f);
        string[] lines =
        [
            s.OverlayDebugHmd,
            s.OverlayDebugLeft,
            s.OverlayDebugRight,
            s.OverlayDebugWristStatus,
            s.OverlayDebugWristAngles,
            s.OverlayDebugWristConfig,
            s.OverlayDebugRay,
            s.OverlayDebugRecommended,
        ];
        float ty = term.Y + 10f;
        foreach (var line in lines)
        {
            d.Text(line, new RectangleF(term.X + 12f, ty, term.Width - 24f, 24f), 12f, Color.FromArgb(125, 211, 252), mono: true);
            ty += 25f;
        }
        cy += 236f;

        float tw = (cw - 16f) / 3f;
        d.ToggleTile(new RectangleF(cx, cy, tw, 48f), Loc.T("vr.overlay.sw_hud_always"), s.OverlayHudAlwaysShow, "ovl-hud-always", "");
        d.ToggleTile(new RectangleF(cx + tw + 8f, cy, tw, 48f), Loc.T("vr.debug.hud_flip"), s.Switches.GetValueOrDefault("ovl-hud-flip"), "toggle", "ovl-hud-flip");
        d.ToggleTile(new RectangleF(cx + (tw + 8f) * 2f, cy, tw, 48f), Loc.T("vr.debug.wrist_flip"), s.Switches.GetValueOrDefault("ovl-wrist-flip"), "toggle", "ovl-wrist-flip");
        cy += 58f;
        d.Text(s.OverlayConfigPathHint, new RectangleF(cx, cy, cw, 20f), 11.5f, VtrTheme.TextDim, mono: true);
    }

    internal static string ResolveTempAddCandidate(ShellState s)
    {
        var voiceIds = s.Live != null
            ? s.Live.Channels.Where(c => c.Kind == "voice" && c.CanEnter && c.CanTransmit).Select(c => c.Id).ToList()
            : new List<string> { "公共频道", "指挥频道", "后勤频道", "保障频道", "医疗频道" };
        var available = voiceIds.Where(id => !s.TemporaryChannels.Contains(id)).ToList();
        if (available.Count == 0) return "";
        if (!string.IsNullOrEmpty(s.TempAddChannelId) && available.Contains(s.TempAddChannelId))
            return s.TempAddChannelId;
        s.TempAddChannelId = available[0];
        return available[0];
    }
}
