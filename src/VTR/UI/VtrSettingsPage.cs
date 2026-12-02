using System.Drawing;

namespace VTR.UI;

/// <summary>
/// 系统设置页：
///   - 全局无线电音效（统一收纳在此，标注「实验性」，关闭/对讲机/联合军，作用于全部语音频道，广播保持原声）
///   - 启动与账号安全（Windows DPAPI 记住密码 / 自动登录 / 开机自启）
///   - 默认音频设备与账号管理快捷操作
///   - 桌面端快捷键总览（Space / F12 / [ / ]）
/// </summary>
public static class VtrSettingsPage
{
    public static void Draw(VtrDraw d, ShellState s, RectangleF ws)
    {
        float pad = 16f;
        float contentW = ws.Width - pad * 2f - VtrTheme.ScrollBarW;
        bool twoCol = contentW >= 600f;

        float topRowH = twoCol ? 228f : (164f + 12f + 228f);
        float audioCardH = 196f;
        float keyCardH = 112f;
        float totalH = pad + topRowH + 14f + audioCardH + 14f + keyCardH + pad;

        float maxScroll = Math.Max(0f, totalH - ws.Height);
        s.ScrollMax["settings"] = maxScroll;
        s.SettingsScrollPx = Math.Clamp(s.SettingsScrollPx, 0f, maxScroll);
        d.RegisterScrollRegion(ws, "settings", maxScroll);

        d.PushClip(new RectangleF(ws.X, ws.Y, ws.Width - VtrTheme.ScrollBarW, ws.Height));

        float x = ws.X + pad;
        float y = ws.Y + pad - s.SettingsScrollPx;

        float colW = twoCol ? (contentW - 12f) * 0.5f : contentW;
        var dspCard = new RectangleF(x, y, colW, twoCol ? topRowH : 164f);
        var secCard = twoCol ? new RectangleF(x + colW + 12f, y, colW, topRowH) : new RectangleF(x, y + 176f, colW, 228f);

        // ── 卡片 1：全局无线电音效 ──────────────────────────────────────────
        if (d.IsVisible(dspCard))
        {
            d.Card(dspCard);
            float cx = dspCard.X + 16f, cw = dspCard.Width - 32f, cy = dspCard.Y + 14f;
            d.Text("全局无线电音效（统一生效）", new RectangleF(cx, cy, cw - 60f, 22f), 14f, VtrTheme.TextMain, bold: true);
            float tagW = d.MeasureText("实验性", 11f, bold: true, mono: true) + 14f;
            d.BadgeTag(dspCard.Right - 16f - tagW, cy + 1f, "实验性", VtrTheme.AccentSoft, VtrTheme.Accent);
            cy += 38f;

            float segW = Math.Min(cw, 286f);
            d.SegmentedGroup(new RectangleF(cx, cy, segW, 40f),
            [
                new("关闭(原声)", "set-radio-effect", "off", s.RadioEffect == "off"),
                new("对讲机", "set-radio-effect", "walkie", s.RadioEffect == "walkie"),
                new("联合军", "set-radio-effect", "combine", s.RadioEffect == "combine"),
            ], fontSize: 12.5f, mono: false);
            cy += 52f;

            d.Text("音效作为全局选项统一收纳在此，作用于全部语音频道（广播通道始终保持原声）。点击下方「按住测试麦克风」可实时回放试听当前音效。",
                new RectangleF(cx, cy, cw, 56f), 12f, VtrTheme.TextSub, wrap: true);
        }

        // ── 卡片 2：启动与账号安全 ──────────────────────────────────────────
        if (d.IsVisible(secCard))
        {
            d.Card(secCard);
            float cx = secCard.X + 16f, cw = secCard.Width - 32f, cy = secCard.Y + 14f;
            d.Text("启动与账号安全", new RectangleF(cx, cy, cw, 22f), 14f, VtrTheme.TextMain, bold: true);
            cy += 34f;
            d.ToggleTile(new RectangleF(cx, cy, cw, 48f), "记住密码 (Windows DPAPI 加密)", s.Switches.GetValueOrDefault("remember", true), "toggle", "remember"); cy += 56f;
            d.ToggleTile(new RectangleF(cx, cy, cw, 48f), "启动时自动登录", s.Switches.GetValueOrDefault("auto", false), "toggle", "auto"); cy += 56f;
            d.ToggleTile(new RectangleF(cx, cy, cw, 48f), "开机自启 VTR", s.Switches.GetValueOrDefault("startup", false), "toggle", "startup");
        }

        y += topRowH + 14f;

        // ── 卡片 3：音频设备与保存/账号操作 ─────────────────────────────────
        var audioCard = new RectangleF(x, y, contentW, audioCardH);
        if (d.IsVisible(audioCard))
        {
            d.Card(audioCard);
            float cx = audioCard.X + 16f, cw = audioCard.Width - 32f, cy = audioCard.Y + 14f;
            d.Text("音频设备与账号操作", new RectangleF(cx, cy, cw, 22f), 14f, VtrTheme.TextMain, bold: true);
            cy += 34f;

            float halfW = (cw - 12f) * 0.5f;
            d.DropdownField(new RectangleF(cx, cy, halfW, 60f), "音频输入设备 (麦克风)", "input");
            d.DropdownField(new RectangleF(cx + halfW + 12f, cy, halfW, 60f), "音频输出设备 (扬声器/耳机)", "output");
            cy += 76f;

            // 左侧试音 + 右侧保存/账号/退登
            d.TactileButton(new RectangleF(cx, cy, 108f, 38f), "测试音 440Hz", "click", "tone", VtrButtonStyle.Default, fontSize: 12.5f);
            d.TactileButton(new RectangleF(cx + 116f, cy, 128f, 38f), "按住测试麦克风", "mic-test", "", VtrButtonStyle.Default, hold: true, fontSize: 12.5f);

            float rx = audioCard.Right - 16f;
            rx -= 96f;
            d.TactileButton(new RectangleF(rx, cy, 96f, 38f), "退出登录", "logout", "", VtrButtonStyle.Danger);
            rx -= 104f;
            d.TactileButton(new RectangleF(rx, cy, 96f, 38f), "账号管理", "modal", "account", VtrButtonStyle.Default);
            rx -= 104f;
            d.TactileButton(new RectangleF(rx, cy, 96f, 38f), "保存设置", "click", "save-settings", VtrButtonStyle.Primary);
        }

        y += audioCardH + 14f;

        // ── 卡片 4：桌面端快捷键总览 ────────────────────────────────────────
        var keyCard = new RectangleF(x, y, contentW, keyCardH);
        if (d.IsVisible(keyCard))
        {
            d.Card(keyCard);
            float cx = keyCard.X + 16f, cw = keyCard.Width - 32f, cy = keyCard.Y + 14f;
            d.Text("桌面端快捷键总览", new RectangleF(cx, cy, cw, 22f), 14f, VtrTheme.TextMain, bold: true);
            cy += 36f;

            (string Label, string Key, Color KeyColor)[] hotkeys =
            [
                ("PTT 发射", "Space", VtrTheme.TxAmber),
                ("紧急静音", "F12", VtrTheme.DangerRed),
                ("上一台", "[", VtrTheme.Accent),
                ("下一台", "]", VtrTheme.Accent),
            ];
            float kw = (cw - 30f) / 4f;
            for (int i = 0; i < hotkeys.Length; i++)
            {
                var r = new RectangleF(cx + i * (kw + 10f), cy, kw, 42f);
                d.BoxRounded(r, VtrTheme.RadiusSm, VtrTheme.BgCard, VtrTheme.Border, 1f);
                d.Text(hotkeys[i].Label + ":", new RectangleF(r.X + 12f, r.Y, r.Width - 62f, r.Height), 12.5f, VtrTheme.TextSub, mono: true);
                d.Text(hotkeys[i].Key, new RectangleF(r.Right - 64f, r.Y, 52f, r.Height), 13.5f, hotkeys[i].KeyColor, bold: true, mono: true, align: StringAlignment.Far);
            }
        }

        d.PopClip();

        if (maxScroll > 0f)
        {
            d.ScrollBar(new RectangleF(ws.Right - VtrTheme.ScrollBarW, ws.Y, VtrTheme.ScrollBarW, ws.Height),
                s.SettingsScrollPx, maxScroll, ws.Height / Math.Max(1f, totalH), "scroll-bar", "settings");
        }
    }
}
