using System.Drawing;
using VTR.Localization;

namespace VTR.UI;

/// <summary>
/// 系统设置页：
///   - 无线电音效（实验，全局作用于语音频道，广播保持原声）
///   - 常规与登录（语言选择 / 记住凭据 / 自动登录 / 关闭隐藏到托盘）
///   - 音频设备与账号快捷操作
///   - 桌面端快捷键
/// </summary>
public static class VtrSettingsPage
{
    public static void Draw(VtrDraw d, ShellState s, RectangleF ws)
    {
        float pad = 16f;
        float contentW = ws.Width - pad * 2f - VtrTheme.ScrollBarW;
        bool twoCol = contentW >= 600f;

        float topRowH = twoCol ? 286f : (160f + 12f + 286f);
        float audioCardH = 250f;
        float enhanceCardH = 196f;
        float keyCardH = 108f;
        float totalH = pad + topRowH + 14f + audioCardH + 14f + enhanceCardH + 14f + keyCardH + pad;

        float maxScroll = Math.Max(0f, totalH - ws.Height);
        s.ScrollMax["settings"] = maxScroll;
        s.SettingsScrollPx = Math.Clamp(s.SettingsScrollPx, 0f, maxScroll);
        d.RegisterScrollRegion(ws, "settings", maxScroll);

        d.PushClip(new RectangleF(ws.X, ws.Y, ws.Width - VtrTheme.ScrollBarW, ws.Height));

        float x = ws.X + pad;
        float y = ws.Y + pad - s.SettingsScrollPx;

        float colW = twoCol ? (contentW - 12f) * 0.5f : contentW;
        var dspCard = new RectangleF(x, y, colW, twoCol ? topRowH : 160f);
        var genCard = twoCol ? new RectangleF(x + colW + 12f, y, colW, topRowH) : new RectangleF(x, y + 172f, colW, 286f);

        // ── 卡片 1：无线电音效 ──────────────────────────────────────────────
        if (d.IsVisible(dspCard))
        {
            d.Card(dspCard);
            float cx = dspCard.X + 16f, cw = dspCard.Width - 32f, cy = dspCard.Y + 14f;
            d.Text(Loc.T("settings.dsp.title"), new RectangleF(cx, cy, cw - 52f, 22f), 14f, VtrTheme.TextMain, bold: true);
            string tag = Loc.T("settings.dsp.tag");
            float tagW = d.MeasureText(tag, 11f, bold: true, mono: true) + 14f;
            d.BadgeTag(dspCard.Right - 16f - tagW, cy + 1f, tag, VtrTheme.AccentSoft, VtrTheme.Accent);
            cy += 38f;

            float segW = Math.Min(cw, 264f);
            d.SegmentedGroup(new RectangleF(cx, cy, segW, 40f),
            [
                new(Loc.T("settings.dsp.off"), "set-radio-effect", "off", s.RadioEffect == "off"),
                new(Loc.T("settings.dsp.walkie"), "set-radio-effect", "walkie", s.RadioEffect == "walkie"),
                new(Loc.T("settings.dsp.combine"), "set-radio-effect", "combine", s.RadioEffect == "combine"),
            ], fontSize: 12.5f, mono: false);
            cy += 52f;

            d.Text(Loc.T("settings.dsp.note"), new RectangleF(cx, cy, cw, 48f), 12f, VtrTheme.TextSub, wrap: true);
        }

        // ── 卡片 2：常规与登录（含语言下拉）──────────────────────────────────
        if (d.IsVisible(genCard))
        {
            d.Card(genCard);
            float cx = genCard.X + 16f, cw = genCard.Width - 32f, cy = genCard.Y + 14f;
            d.Text(Loc.T("settings.general.title"), new RectangleF(cx, cy, cw, 22f), 14f, VtrTheme.TextMain, bold: true);
            cy += 34f;

            d.DropdownField(new RectangleF(cx, cy, cw, 58f), Loc.T("settings.general.language"), "language", Loc.CurrentDisplayName);
            cy += 68f;

            d.ToggleTile(new RectangleF(cx, cy, cw, 46f), Loc.T("settings.general.remember"), s.Switches.GetValueOrDefault("remember", true), "toggle", "remember"); cy += 54f;
            d.ToggleTile(new RectangleF(cx, cy, cw, 46f), Loc.T("settings.general.auto_login"), s.Switches.GetValueOrDefault("auto", false), "toggle", "auto"); cy += 54f;
            d.ToggleTile(new RectangleF(cx, cy, cw, 46f), Loc.T("settings.general.close_to_tray"), s.Switches.GetValueOrDefault("close-to-tray", false), "toggle", "close-to-tray");
        }

        y += topRowH + 14f;

        // ── 卡片 3：音频设备与账号 ───────────────────────────────────────────
        var audioCard = new RectangleF(x, y, contentW, audioCardH);
        if (d.IsVisible(audioCard))
        {
            d.Card(audioCard);
            float cx = audioCard.X + 16f, cw = audioCard.Width - 32f, cy = audioCard.Y + 14f;
            d.Text(Loc.T("settings.audio.title"), new RectangleF(cx, cy, cw, 22f), 14f, VtrTheme.TextMain, bold: true);
            cy += 34f;

            float halfW = (cw - 12f) * 0.5f;
            d.DropdownField(new RectangleF(cx, cy, halfW, 58f), Loc.T("settings.audio.input"), "input");
            d.DropdownField(new RectangleF(cx + halfW + 12f, cy, halfW, 58f), Loc.T("settings.audio.output"), "output");
            cy += 68f;

            string gVal = s.GlobalVolume == 0 ? $"{Loc.T("user_menu.muted_local")} (0%)" : $"{s.GlobalVolume}%";
            string mVal = s.MicVolume == 0 ? $"{Loc.T("user_menu.self_muted")} (0%)" : $"{s.MicVolume}%";
            d.SliderRow(new RectangleF(cx, cy, halfW, 46f), Loc.T("settings.audio.global_vol"), "global-volume", 0f, 300f, valueOverride: gVal, baselineMark: 100f);
            d.SliderRow(new RectangleF(cx + halfW + 12f, cy, halfW, 46f), Loc.T("settings.audio.mic_vol"), "mic-volume", 0f, 300f, valueOverride: mVal, baselineMark: 100f);
            cy += 60f;

            d.TactileButton(new RectangleF(cx, cy, 88f, 38f), Loc.T("settings.audio.tone"), "click", "tone", VtrButtonStyle.Default, fontSize: 12.5f);
            d.TactileButton(new RectangleF(cx + 96f, cy, 98f, 38f), Loc.T("settings.audio.mic"), "mic-test", "", VtrButtonStyle.Default, hold: true, fontSize: 12.5f);

            float rx = audioCard.Right - 16f;
            rx -= 92f;
            d.TactileButton(new RectangleF(rx, cy, 92f, 38f), Loc.T("settings.audio.logout"), "logout", "", VtrButtonStyle.Danger);
            rx -= 86f;
            d.TactileButton(new RectangleF(rx, cy, 78f, 38f), Loc.T("settings.audio.account"), "modal", "account", VtrButtonStyle.Default);
            rx -= 86f;
            d.TactileButton(new RectangleF(rx, cy, 78f, 38f), Loc.T("settings.audio.save"), "click", "save-settings", VtrButtonStyle.Primary);
        }

        y += audioCardH + 14f;

        // ── 卡片 3.5：战术头像上传与 VR 增强显示本地开关 ──────────────────────
        var enhCard = new RectangleF(x, y, contentW, enhanceCardH);
        if (d.IsVisible(enhCard))
        {
            d.Card(enhCard);
            float cx = enhCard.X + 16f, cw = enhCard.Width - 32f, cy = enhCard.Y + 14f;
            d.Text(Loc.T("settings.enhance.title"), new RectangleF(cx, cy, cw, 22f), 14f, VtrTheme.TextMain, bold: true);
            cy += 32f;

            bool srvAvatarOn = s.Live == null || s.Features.AvatarEnabled;
            bool srvSttOn = s.Live == null || s.Features.SttActive;
            bool canUploadAvatar = srvAvatarOn && (s.Live == null || (s.Live.Connected && s.Live.Session?.User != null));

            // 上行：玩家自定义头像管理（128×128 自动缩放上传）
            var avBar = new RectangleF(cx, cy, cw, 48f);
            d.BoxRounded(avBar, VtrTheme.RadiusSm, VtrTheme.BgInput, VtrTheme.Border, 1f);
            string avStatus = !srvAvatarOn ? Loc.T("settings.enhance.avatar_srv_off")
                : !string.IsNullOrEmpty(s.SelfAvatarHash) ? Loc.T("settings.enhance.avatar_custom")
                : Loc.T("settings.enhance.avatar_default");
            d.Text(avStatus, new RectangleF(avBar.X + 12f, avBar.Y, Math.Max(120f, avBar.Width - 220f), avBar.Height),
                12.5f, srvAvatarOn ? VtrTheme.TextMain : VtrTheme.TextDim);

            d.TactileButton(new RectangleF(avBar.Right - 96f, avBar.Y + 6f, 88f, 36f),
                Loc.T("settings.enhance.clear_avatar"), "clear-avatar", "", VtrButtonStyle.Default,
                enabled: canUploadAvatar && (!string.IsNullOrEmpty(s.SelfAvatarHash) || s.Live == null), fontSize: 12f);
            d.TactileButton(new RectangleF(avBar.Right - 196f, avBar.Y + 6f, 92f, 36f),
                Loc.T("settings.enhance.upload_avatar"), "upload-avatar", "", VtrButtonStyle.Primary,
                enabled: canUploadAvatar, fontSize: 12f);
            cy += 58f;

            // 下行：三个客户端本地独立开关（HUD 常驻模式 / VR 常驻头像 / VR 滚动字幕）
            float swW = (cw - 20f) / 3f;
            d.ToggleTile(new RectangleF(cx, cy, swW, 48f), Loc.T("vr.overlay.sw_ambient"),
                s.Switches.GetValueOrDefault("ovl-hud-ambient", true), "toggle", "ovl-hud-ambient", fontSize: 12f);
            d.ToggleTile(new RectangleF(cx + swW + 10f, cy, swW, 48f),
                srvAvatarOn ? Loc.T("settings.enhance.avatars") : Loc.T("vr.overlay.sw_avatars_srv_off"),
                srvAvatarOn && s.Switches.GetValueOrDefault("ovl-hud-avatars", true),
                "toggle", "ovl-hud-avatars", enabled: srvAvatarOn, fontSize: 12f);
            d.ToggleTile(new RectangleF(cx + (swW + 10f) * 2f, cy, swW, 48f),
                srvSttOn ? Loc.T("settings.enhance.subtitles") : Loc.T("vr.overlay.sw_subtitles_srv_off"),
                srvSttOn && s.Switches.GetValueOrDefault("ovl-hud-subtitles", true),
                "toggle", "ovl-hud-subtitles", enabled: srvSttOn, fontSize: 12f);
        }

        y += enhanceCardH + 14f;

        // ── 卡片 4：快捷键 ───────────────────────────────────────────────────
        var keyCard = new RectangleF(x, y, contentW, keyCardH);
        if (d.IsVisible(keyCard))
        {
            d.Card(keyCard);
            float cx = keyCard.X + 16f, cw = keyCard.Width - 32f, cy = keyCard.Y + 14f;
            d.Text(Loc.T("settings.hotkeys.title"), new RectangleF(cx, cy, cw, 22f), 14f, VtrTheme.TextMain, bold: true);
            cy += 34f;

            (string Label, string Key, Color KeyColor)[] hotkeys =
            [
                (Loc.T("settings.hotkeys.ptt"), "Space", VtrTheme.TxAmber),
                (Loc.T("settings.hotkeys.open_mic"), "F11", VtrTheme.TxBright),
                (Loc.T("settings.hotkeys.mute"), "F12", VtrTheme.DangerRed),
                (Loc.T("settings.hotkeys.prev"), "[", VtrTheme.Accent),
                (Loc.T("settings.hotkeys.next"), "]", VtrTheme.Accent),
            ];
            float kw = (cw - 10f * (hotkeys.Length - 1)) / hotkeys.Length;
            for (int i = 0; i < hotkeys.Length; i++)
            {
                var r = new RectangleF(cx + i * (kw + 10f), cy, kw, 40f);
                d.BoxRounded(r, VtrTheme.RadiusSm, VtrTheme.BgCard, VtrTheme.Border, 1f);
                d.Text(hotkeys[i].Label, new RectangleF(r.X + 12f, r.Y, r.Width - 62f, r.Height), 12.5f, VtrTheme.TextSub);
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
