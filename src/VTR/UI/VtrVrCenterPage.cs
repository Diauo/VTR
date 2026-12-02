using System.Drawing;

namespace VTR.UI;

/// <summary>
/// VR 控制与覆层校准中心（整合原 VR 页 + 覆层大弹窗，消除弹窗套弹窗）：
///   4 个子标签：
///     1. 手势映射（近距阈值 + 固定 3 项基础无线电手势 + 独立临时频道借用列表，单选手柄 + 多选组合键触发 + 实时识别调试行）
///     2. 覆层与 HUD（4 大号开关磁贴 + HUD 与手背参数滑块 + 一键恢复默认）
///     3. 手背一键校准（绑定手/挂载面/常驻预览/眼前距离保险 + 54px 超大 5 秒自动校准按钮 + 微调滑块）
///     4. 位姿调试（仅管理员可见：实时世界坐标/欧拉角/射线 UV/反算推荐角 + 一键采用与复制）
/// </summary>
public static class VtrVrCenterPage
{
    public static void Draw(VtrDraw d, ShellState s, RectangleF ws)
    {
        if (s.VrSubTab == "debug" && !s.Admin) s.VrSubTab = "gesture";

        float pad = 16f;
        float contentW = ws.Width - pad * 2f - VtrTheme.ScrollBarW;

        // 顶部子标签条（58px）
        float tabBarH = 58f;
        var tabBar = new RectangleF(ws.X, ws.Y, ws.Width, tabBarH);
        d.FillRect(tabBar, VtrTheme.BgBase);
        d.Line(ws.X + pad, tabBar.Bottom - 1f, ws.Right - pad, tabBar.Bottom - 1f, VtrTheme.Border);

        var tabs = new List<(string Id, string Label)>
        {
            ("gesture", "手势映射"),
            ("overlay", "覆层与 HUD"),
            ("calib", "手背一键校准"),
        };
        if (s.Admin) tabs.Add(("debug", "位姿调试 (管理员)"));

        float tx = ws.X + pad;
        foreach (var tab in tabs)
        {
            float tw = Math.Max(104f, d.MeasureText(tab.Label, 13f, bold: true) + 32f);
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

        // 内容滚动区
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
            "overlay" => 14f + (w >= 720f ? 56f : 118f) + 14f + (twoCol ? 366f : 690f) + 20f,
            "calib" => 14f + (twoCol ? 548f : 790f) + 20f,
            "debug" => 14f + 420f + 20f,
            _ => 14f + (s.VrUnavailable ? 156f : 114f) + 14f + 242f + 14f + (164f + Math.Max(1, s.TemporaryChannels.Count) * 68f) + 20f,
        };
    }

    // ── SubTab 1: 手势映射 ───────────────────────────────────────────────────
    private static void DrawGestureTab(VtrDraw d, ShellState s, float x, float y, float w)
    {
        // Card 1: 近距离阈值 + SteamVR 实时状态
        float card1H = s.VrUnavailable ? 156f : 114f;
        var card1 = new RectangleF(x, y, w, card1H);
        if (d.IsVisible(card1))
        {
            d.Card(card1);
            float cx = card1.X + 16f, cw = card1.Width - 32f, cy = card1.Y + 14f;
            d.Text("近距离手势触发阈值（手柄靠近头显自动生效）", new RectangleF(cx, cy, cw * 0.62f, 22f), 14f, VtrTheme.TextMain, bold: true);

            string lStr = s.LeftDistance is float l ? l.ToString("0.00") + "m" : "—";
            string rStr = s.RightDistance is float r ? r.ToString("0.00") + "m" : "—";
            string vrStatusTxt = s.Live == null ? "SteamVR 追踪正常 · L:0.34m R:0.18m"
                : s.VrReady ? $"SteamVR 追踪正常 · L:{lStr} R:{rStr}"
                : s.VrStatus;
            d.Text(vrStatusTxt, new RectangleF(cx + cw * 0.42f, cy, cw * 0.58f, 22f), 12f,
                s.Live == null || s.VrReady ? VtrTheme.RxGreen : VtrTheme.DangerText, mono: true, align: StringAlignment.Far);
            cy += 34f;

            float sw = (cw - 24f) / 3f;
            d.SliderRow(new RectangleF(cx, cy, sw, 46f), "进入距离 (靠近头显)", "enter", 0.05f, 0.50f);
            d.SliderRow(new RectangleF(cx + sw + 12f, cy, sw, 46f), "退出迟滞距离 (防抖)", "exit", 0.05f, 0.60f);
            d.SliderRow(new RectangleF(cx + (sw + 12f) * 2f, cy, sw, 46f), "去抖时间", "debounce", 0f, 300f);
            cy += 52f;

            if (s.VrUnavailable)
            {
                var warnRect = new RectangleF(cx, cy, cw, 38f);
                d.BoxRounded(warnRect, VtrTheme.RadiusSm, VtrTheme.DangerSoft, VtrTheme.DangerBorder, 1f);
                float btnW = s.VrNeedsElevation ? 148f : 0f;
                d.Text(string.IsNullOrEmpty(s.VrHint) ? "SteamVR 未运行，VR 手势暂不可用" : s.VrHint,
                    new RectangleF(warnRect.X + 10f, warnRect.Y, warnRect.Width - btnW - 20f, warnRect.Height), 12f, VtrTheme.DangerText);
                if (s.VrNeedsElevation)
                    d.TactileButton(new RectangleF(warnRect.Right - 144f, warnRect.Y + 4f, 138f, 30f), "以管理员重启 VTR", "vr-elevate", "", VtrButtonStyle.Danger, fontSize: 12f);
            }
        }
        y += card1H + 14f;

        // Card 2: 基础无线电手势绑定（固定 3 项）
        float card2H = 242f;
        var card2 = new RectangleF(x, y, w, card2H);
        if (d.IsVisible(card2))
        {
            d.Card(card2);
            float cx = card2.X + 16f, cw = card2.Width - 32f, cy = card2.Y + 14f;
            d.Text("基础无线电手势绑定", new RectangleF(cx, cy, 180f, 22f), 14f, VtrTheme.TextMain, bold: true);
            d.Text("左右手为单选 · 扳机 / 握持 / 摇杆支持多选组合键触发", new RectangleF(cx + 180f, cy, cw - 180f, 22f), 12f, VtrTheme.TextSub, align: StringAlignment.Far);
            cy += 34f;

            (string Label, string Key)[] baseItems =
            [
                ("发射 (PTT)", "map:发射"),
                ("向前切换频道", "map:向前循环切换"),
                ("向后切换频道", "map:向后循环切换"),
            ];
            foreach (var it in baseItems)
            {
                DrawGestureRow(d, s, new RectangleF(cx, cy, cw, 58f), it.Label, it.Key, isTemp: false, channelId: null);
                cy += 64f;
            }
        }
        y += card2H + 14f;

        // Card 3: 独立临时频道借用列表 + 底部实时调试行
        int tempRows = s.TemporaryChannels.Count;
        float card3H = 164f + Math.Max(1, tempRows) * 68f;
        var card3 = new RectangleF(x, y, w, card3H);
        if (d.IsVisible(card3))
        {
            d.Card(card3);
            float cx = card3.X + 16f, cw = card3.Width - 32f, cy = card3.Y + 14f;
            d.Text("临时频道借用列表（按住组合键临时加入并自动 PTT）", new RectangleF(cx, cy, cw - 90f, 22f), 14f, VtrTheme.TextMain, bold: true);
            string cntBadge = $"{tempRows} 项绑定";
            float bw = d.MeasureText(cntBadge, 11f, bold: true, mono: true) + 14f;
            d.BadgeTag(card3.Right - 16f - bw, cy + 1f, cntBadge, VtrTheme.TempSoft, VtrTheme.TempCyan);
            cy += 34f;

            // 添加栏：下拉选频道 + "+ 添加到列表"
            var addBar = new RectangleF(cx, cy, cw, 54f);
            d.BoxRounded(addBar, VtrTheme.RadiusSm, Color.FromArgb(12, 17, 27), VtrTheme.Border, 1f);
            d.Text("添加临时频道:", new RectangleF(addBar.X + 12f, addBar.Y, 92f, addBar.Height), 12f, VtrTheme.TextSub, bold: true);

            string candidateId = ResolveTempAddCandidate(s);
            string candidateLabel = string.IsNullOrEmpty(candidateId) ? "暂无可添加语音频道" : s.ChannelName(candidateId);
            float addBtnW = 122f;
            float dropX = addBar.X + 106f;
            float dropW = Math.Max(120f, addBar.Right - addBtnW - 22f - dropX);
            d.DropdownField(new RectangleF(dropX, addBar.Y + 8f, dropW, 38f), "", "temp-add-channel", candidateLabel, enabled: candidateId.Length > 0);
            d.TactileButton(new RectangleF(addBar.Right - addBtnW - 10f, addBar.Y + 8f, addBtnW, 38f),
                "+ 添加到列表", "add-temp-selected", candidateId, VtrButtonStyle.Primary, enabled: candidateId.Length > 0, fontSize: 12.5f);
            cy += 64f;

            if (tempRows == 0)
            {
                var empty = new RectangleF(cx, cy, cw, 56f);
                d.BoxRounded(empty, VtrTheme.RadiusSm, VtrTheme.BgCard, VtrTheme.Border, 1f);
                d.Text("暂未绑定临时频道，可在上方选择语音频道后点击「+ 添加到列表」", empty, 12.5f, VtrTheme.TextDim, align: StringAlignment.Center);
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

            // 底部实时手势识别调试终端行
            var dbgRect = new RectangleF(cx, cy + 2f, cw, 36f);
            d.BoxRounded(dbgRect, VtrTheme.RadiusSm, VtrTheme.BgInput, VtrTheme.Border, 1f);
            string dbgLine = s.Live == null
                ? "实时识别调试：L=0.34m · R=0.18m（已进入近距区） | 按键来源：动作层 | 命中功能：待机"
                : $"实时识别调试：{s.VrDebug}  {s.VrDebugTarget}";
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

        var btnNames = new List<string>(3);
        if (trigOn) btnNames.Add("扳机");
        if (gripOn) btnNames.Add("握持");
        if (stickOn) btnNames.Add("摇杆");
        string handName = leftOn ? "左手" : rightOn ? "右手" : "未选手柄";
        string comboSummary = $"{handName} · {(btnNames.Count > 0 ? string.Join(" + ", btnNames) : "未选按键")}";

        // 左侧标题 + 组合摘要
        float lx = row.X + 14f;
        if (isTemp)
        {
            float tagW = d.BadgeTag(lx, row.Y + 9f, "TEMP", VtrTheme.TempSoft, VtrTheme.TempCyan, height: 18f);
            d.Text(title, new RectangleF(lx + tagW + 6f, row.Y + 6f, 160f, 24f), 13.5f, VtrTheme.TextMain, bold: true);
        }
        else
        {
            d.Text(title, new RectangleF(lx, row.Y + 6f, 180f, 24f), 13.5f, VtrTheme.TextMain, bold: true);
        }
        d.Text(comboSummary, new RectangleF(lx, row.Y + 32f, 210f, 18f), 11f,
            leftOn || rightOn ? (isTemp ? VtrTheme.TempCyan : VtrTheme.Accent) : VtrTheme.DangerText, mono: true);

        // 右侧控件：[左手 | 右手] + [扳机 | 握持 | 摇杆] + (temp: [移除])
        float rx = row.Right - 10f;
        float by = row.Y + (row.Height - 38f) * 0.5f;

        if (isTemp && channelId != null)
        {
            rx -= 60f;
            d.TactileButton(new RectangleF(rx, by, 60f, 38f), "移除", "delete-temporary", channelId, VtrButtonStyle.Danger, fontSize: 12f);
            rx -= 8f;
        }

        float comboW = 198f;
        rx -= comboW;
        d.SegmentedGroup(new RectangleF(rx, by, comboW, 38f),
        [
            new((trigOn ? "✓ " : "") + "扳机", "gesture-btn", key + ":trigger", trigOn, AmberActive: true),
            new((gripOn ? "✓ " : "") + "握持", "gesture-btn", key + ":grip", gripOn, AmberActive: true),
            new((stickOn ? "✓ " : "") + "摇杆", "gesture-btn", key + ":stick", stickOn, AmberActive: true),
        ], fontSize: 12f, mono: false);
        rx -= 10f;

        float handW = 112f;
        rx -= handW;
        d.SegmentedGroup(new RectangleF(rx, by, handW, 38f),
        [
            new("左手", "hand", key + ":left", leftOn),
            new("右手", "hand", key + ":right", rightOn),
        ], fontSize: 12f, mono: false);
    }

    // ── SubTab 2: 覆层与 HUD ──────────────────────────────────────────────────
    private static void DrawOverlayTab(VtrDraw d, ShellState s, float x, float y, float w)
    {
        // 4 个大号开关磁贴
        bool fourCol = w >= 720f;
        float gap = 10f;
        int cols = fourCol ? 4 : 2;
        float tileW = (w - gap * (cols - 1)) / cols;
        (string Title, string Key)[] toggles =
        [
            ("启用 VR 覆层", "ovl-enabled"),
            ("头显战术 HUD", "ovl-hud-enabled"),
            ("手背 UI 投射", "ovl-wrist-enabled"),
            ("手柄震动反馈", "ovl-haptics-enabled"),
        ];
        for (int i = 0; i < toggles.Length; i++)
        {
            int col = i % cols, row = i / cols;
            var r = new RectangleF(x + col * (tileW + gap), y + row * 58f, tileW, 52f);
            if (d.IsVisible(r))
                d.ToggleTile(r, toggles[i].Title, s.Switches.GetValueOrDefault(toggles[i].Key, true), "toggle", toggles[i].Key);
        }
        y += (fourCol ? 56f : 114f) + 14f;

        bool twoCol = w >= 600f;
        float colW = twoCol ? (w - 12f) * 0.5f : w;
        var hudCard = new RectangleF(x, y, colW, 356f);
        var wristCard = twoCol ? new RectangleF(x + colW + 12f, y, colW, 356f) : new RectangleF(x, y + 370f, colW, 316f);

        if (d.IsVisible(hudCard))
        {
            d.Card(hudCard);
            float cx = hudCard.X + 16f, cw = hudCard.Width - 32f, cy = hudCard.Y + 14f;
            d.Text("头显战术 HUD 参数（靠近 20cm 自动唤起）", new RectangleF(cx, cy, cw, 22f), 14f, VtrTheme.TextMain, bold: true);
            cy += 34f;
            d.SliderRow(new RectangleF(cx, cy, cw, 44f), "HUD 面板大小", "ovl-hud-width", 0.25f, 0.80f); cy += 48f;
            d.SliderRow(new RectangleF(cx, cy, cw, 44f), "HUD 视距", "ovl-hud-dist", 0.45f, 1.20f); cy += 48f;
            d.SliderRow(new RectangleF(cx, cy, cw, 44f), "HUD 弧度", "ovl-hud-curve", 0.00f, 0.50f); cy += 48f;
            d.SliderRow(new RectangleF(cx, cy, cw, 44f), "HUD 透明度", "ovl-hud-alpha", 20f, 100f); cy += 48f;
            d.SliderRow(new RectangleF(cx, cy, cw, 44f), "HUD 左右偏移", "ovl-hud-ox", -0.30f, 0.30f); cy += 48f;
            d.SliderRow(new RectangleF(cx, cy, cw, 44f), "HUD 上下偏移", "ovl-hud-oy", -0.25f, 0.25f);
        }

        if (d.IsVisible(wristCard))
        {
            d.Card(wristCard);
            float cx = wristCard.X + 16f, cw = wristCard.Width - 32f, cy = wristCard.Y + 14f;
            d.Text("手背 UI 投射参数", new RectangleF(cx, cy, cw, 22f), 14f, VtrTheme.TextMain, bold: true);
            cy += 34f;
            d.ToggleTile(new RectangleF(cx, cy, cw, 48f), "辅助 3D 激光射线显示", s.Switches.GetValueOrDefault("ovl-laser-enabled", true), "toggle", "ovl-laser-enabled");
            cy += 58f;
            d.SliderRow(new RectangleF(cx, cy, cw, 44f), "手背面板宽度", "ovl-wrist-width", 0.15f, 0.90f); cy += 52f;
            d.SliderRow(new RectangleF(cx, cy, cw, 44f), "手背透明度", "ovl-wrist-alpha", 20f, 100f); cy += 52f;
            d.SliderRow(new RectangleF(cx, cy, cw, 44f), "短距射线最大距离", "ovl-wrist-ray", 0.20f, 0.55f); cy += 60f;
            d.TactileButton(new RectangleF(cx, cy, cw, 38f), "恢复全部覆层默认设置", "ovl-reset-all", "", VtrButtonStyle.Default);
        }
    }

    // ── SubTab 3: 手背一键校准 ────────────────────────────────────────────────
    private static void DrawCalibTab(VtrDraw d, ShellState s, float x, float y, float w)
    {
        bool twoCol = w >= 600f;
        float colW = twoCol ? (w - 12f) * 0.5f : w;
        var leftCard = new RectangleF(x, y, colW, 534f);
        var rightCard = twoCol ? new RectangleF(x + colW + 12f, y, colW, 300f) : new RectangleF(x, y + 548f, colW, 240f);

        if (d.IsVisible(leftCard))
        {
            d.Card(leftCard);
            float cx = leftCard.X + 16f, cw = leftCard.Width - 32f, cy = leftCard.Y + 14f;
            d.Text("手背挂载方位与位置微调", new RectangleF(cx, cy, cw, 22f), 14f, VtrTheme.TextMain, bold: true);
            cy += 34f;

            float hw = (cw - 10f) * 0.56f;
            float sw = cw - 10f - hw;
            d.SegmentedGroup(new RectangleF(cx, cy, hw, 38f),
            [
                new("自动", "ovl-wrist-hand-set", "auto", s.OverlayWristHandLabel == "auto"),
                new("左手", "ovl-wrist-hand-set", "left", s.OverlayWristHandLabel == "左手"),
                new("右手", "ovl-wrist-hand-set", "right", s.OverlayWristHandLabel == "右手"),
            ], fontSize: 12f, mono: false);
            d.SegmentedGroup(new RectangleF(cx + hw + 10f, cy, sw, 38f),
            [
                new("手背", "ovl-wrist-side-set", "back", s.OverlayWristSideLabel != "内侧"),
                new("内侧", "ovl-wrist-side-set", "inner", s.OverlayWristSideLabel == "内侧"),
            ], fontSize: 12f, mono: false);
            cy += 48f;

            d.ToggleTile(new RectangleF(cx, cy, cw, 48f), "常驻预览手背面板（调参时开启）", s.OverlayWristAlwaysShow, "ovl-wrist-always", "");
            cy += 58f;

            d.SliderRow(new RectangleF(cx, cy, cw, 44f), "眼前距离保险（手放腿上自动隐藏）", "ovl-wrist-maxdist", 0.30f, 0.85f); cy += 48f;
            d.SliderRow(new RectangleF(cx, cy, cw, 44f), "激光俯仰角", "ovl-ray-pitch", -60f, 30f); cy += 48f;
            d.SliderRow(new RectangleF(cx, cy, cw, 44f), "激光偏航角", "ovl-ray-yaw", -45f, 45f); cy += 48f;
            d.SliderRow(new RectangleF(cx, cy, cw, 44f), "翻手显示夹角", "ovl-wrist-show", 15f, 65f); cy += 48f;
            d.SliderRow(new RectangleF(cx, cy, cw, 44f), "左右偏移 X", "ovl-wrist-ox", -0.25f, 0.25f); cy += 48f;
            d.SliderRow(new RectangleF(cx, cy, cw, 44f), "上下偏移 Y", "ovl-wrist-oy", -0.25f, 0.25f); cy += 48f;
            d.SliderRow(new RectangleF(cx, cy, cw, 44f), "前后偏移 Z", "ovl-wrist-oz", -0.25f, 0.25f);
        }

        if (d.IsVisible(rightCard))
        {
            d.Card(rightCard);
            float cx = rightCard.X + 16f, cw = rightCard.Width - 32f, cy = rightCard.Y + 14f;
            d.Text("5 秒自动校准（戴头显单手直接点按）", new RectangleF(cx, cy, cw, 22f), 14f, VtrTheme.TextMain, bold: true);
            cy += 34f;

            string poseTxt = s.OverlayAutoCalSeconds > 0
                ? $"保持自然看表姿势... {s.OverlayAutoCalSeconds}s（点此取消）"
                : "5 秒自动校准手背姿势";
            d.TactileButton(new RectangleF(cx, cy, cw, 56f), poseTxt, "ovl-auto-cal", "",
                s.OverlayAutoCalSeconds > 0 ? VtrButtonStyle.Tx : VtrButtonStyle.Primary, fontSize: 15f);
            cy += 66f;

            string rayTxt = s.OverlayAutoRayCalSeconds > 0
                ? $"用另一只手自然指向面板中央... {s.OverlayAutoRayCalSeconds}s（取消）"
                : "5 秒自动校准激光指向";
            d.TactileButton(new RectangleF(cx, cy, cw, 56f), rayTxt, "ovl-auto-ray-cal", "",
                s.OverlayAutoRayCalSeconds > 0 ? VtrButtonStyle.Tx : VtrButtonStyle.Default, fontSize: 15f);
            cy += 68f;

            d.TactileButton(new RectangleF(cx, cy, cw, 40f), "恢复手背默认位姿与尺寸", "ovl-wrist-reset", "", VtrButtonStyle.Default);
            cy += 48f;
            d.Text("所有修改自动热写入 data\\vr_overlay.json 并实时生效。", new RectangleF(cx, cy, cw, 20f), 11.5f, VtrTheme.TextDim);
        }
    }

    // ── SubTab 4: 管理员位姿调试 ──────────────────────────────────────────────
    private static void DrawDebugTab(VtrDraw d, ShellState s, float x, float y, float w)
    {
        var card = new RectangleF(x, y, w, 400f);
        if (!d.IsVisible(card)) return;
        d.Card(card);
        float cx = card.X + 16f, cw = card.Width - 32f, cy = card.Y + 14f;

        d.Text("管理员实时位姿调试（仅管理员可见）", new RectangleF(cx, cy, cw - 300f, 36f), 14f, VtrTheme.TextMain, bold: true);
        d.TactileButton(new RectangleF(card.Right - 16f - 122f, cy, 122f, 36f), "复制调试数据", "ovl-copy-debug", "", VtrButtonStyle.Default, fontSize: 12.5f);
        d.TactileButton(new RectangleF(card.Right - 16f - 122f - 8f - 154f, cy, 154f, 36f), "一键采用推荐角度", "ovl-apply-rec", "", VtrButtonStyle.Primary, fontSize: 12.5f);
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
        d.ToggleTile(new RectangleF(cx, cy, tw, 48f), "HUD 常驻显示", s.OverlayHudAlwaysShow, "ovl-hud-always", "");
        d.ToggleTile(new RectangleF(cx + tw + 8f, cy, tw, 48f), "HUD 垂直翻转", s.Switches.GetValueOrDefault("ovl-hud-flip"), "toggle", "ovl-hud-flip");
        d.ToggleTile(new RectangleF(cx + (tw + 8f) * 2f, cy, tw, 48f), "手背垂直翻转", s.Switches.GetValueOrDefault("ovl-wrist-flip"), "toggle", "ovl-wrist-flip");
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
