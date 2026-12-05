using System.Drawing;
using VTR.Localization;

namespace VTR.UI;

/// <summary>
/// 广播 / BGM 播控页面：
///   - 顶部播控卡片（未在广播频道时显示「进入广播」快捷条）
///   - 左下曲库列表（播放 / 缓存状态 / 管理员上传与删除）
///   - 右下本地收听与缓存设置
/// </summary>
public static class VtrBroadcastPage
{
    public static void Draw(VtrDraw d, ShellState s, RectangleF ws)
    {
        float pad = 16f;
        float contentW = ws.Width - pad * 2f - VtrTheme.ScrollBarW;
        bool inBcast = s.BroadcastBusy;
        bool canControl = s.Live == null ? inBcast : (s.CanControlBgm || (inBcast && s.Live.Connected && !s.Live.Busy && !s.BgmBusy));
        bool canManageTracks = s.Admin && (s.Live == null || (s.Live.Connected && !s.BgmBusy));

        var tracks = GetTrackRows(s);
        var enterableBcast = s.Live?.Channels.FirstOrDefault(c => c.Kind == "broadcast" && c.CanEnter);
        bool showEnterPrompt = !inBcast && (s.Live == null || enterableBcast != null);

        float topCardH = showEnterPrompt ? 172f : 120f;
        bool twoCol = contentW >= 620f;
        float trackListH = Math.Max(140f, 66f + Math.Max(1, tracks.Count) * 56f);
        float localCardH = 316f;
        float gridH = twoCol ? Math.Max(trackListH, localCardH) : (trackListH + 14f + localCardH);
        float totalH = pad + topCardH + 14f + gridH + pad;

        float maxScroll = Math.Max(0f, totalH - ws.Height);
        s.ScrollMax["broadcast"] = maxScroll;
        s.BroadcastScrollPx = Math.Clamp(s.BroadcastScrollPx, 0f, maxScroll);
        d.RegisterScrollRegion(ws, "broadcast", maxScroll);

        d.PushClip(new RectangleF(ws.X, ws.Y, ws.Width - VtrTheme.ScrollBarW, ws.Height));

        float x = ws.X + pad;
        float y = ws.Y + pad - s.BroadcastScrollPx;

        // ── 卡片 1：播控 ────────────────────────────────────────────────────
        var topCard = new RectangleF(x, y, contentW, topCardH);
        if (d.IsVisible(topCard))
        {
            d.Card(topCard);
            float cx = topCard.X + 16f;
            float cw = topCard.Width - 32f;
            float cy = topCard.Y + 14f;

            d.Text(Loc.T("bgm.section.player"), new RectangleF(cx, cy, 180f, 24f), 14f, VtrTheme.TextMain, bold: true);
            string stLabel = inBcast ? Loc.T("bgm.status.active") : Loc.T("bgm.status.local_only");
            float stW = d.MeasureText(stLabel, 11f, bold: true, mono: true) + 16f;
            d.BadgeTag(topCard.Right - 16f - stW, cy + 2f, stLabel,
                inBcast ? VtrTheme.BcastPurple : Color.FromArgb(30, 41, 59),
                inBcast ? Color.White : VtrTheme.TextSub);
            cy += 34f;

            if (showEnterPrompt)
            {
                var banner = new RectangleF(cx, cy, cw, 46f);
                d.BoxRounded(banner, VtrTheme.RadiusSm, Color.FromArgb(26, 19, 40), Color.FromArgb(91, 33, 182), 1f);
                string bName = enterableBcast?.Name ?? "全体广播";
                string bId = enterableBcast?.Id ?? "全体广播";
                string enterTxt = Loc.F("bgm.enter_named", bName);
                float enterW = Math.Max(124f, d.MeasureText(enterTxt, 12.5f, bold: true) + 24f);
                d.Text(Loc.T("bgm.banner_hint"),
                    new RectangleF(banner.X + 12f, banner.Y, Math.Max(80f, banner.Width - enterW - 28f), banner.Height), 12.5f, VtrTheme.BcastText);
                d.TactileButton(new RectangleF(banner.Right - enterW - 8f, banner.Y + 4f, enterW, 38f),
                    enterTxt, "activate-channel", bId, VtrButtonStyle.Bcast, fontSize: 12.5f);
                cy += 56f;
            }

            float bx = cx;
            d.TactileButton(new RectangleF(bx, cy + 4f, 84f, 38f), Loc.T("bgm.prev"), "click", "previous-track", VtrButtonStyle.Default, enabled: canControl, fontSize: 12.5f);
            bx += 92f;
            d.TactileButton(new RectangleF(bx, cy + 4f, 82f, 38f), s.BgmPlaying ? Loc.T("comms.bcast.pause") : Loc.T("comms.bcast.play"),
                "bgm", s.BgmPlaying ? "pause" : "play", VtrButtonStyle.Bcast, enabled: canControl, fontSize: 12.5f);
            bx += 90f;
            d.TactileButton(new RectangleF(bx, cy + 4f, 84f, 38f), Loc.T("bgm.next"), "click", "next-track", VtrButtonStyle.Default, enabled: canControl, fontSize: 12.5f);
            bx += 92f;
            bool loopOn = s.Switches.GetValueOrDefault("loop");
            d.TactileButton(new RectangleF(bx, cy + 4f, 82f, 38f), loopOn ? Loc.T("bgm.loop_on") : Loc.T("bgm.loop_off"), "toggle", "loop",
                loopOn ? VtrButtonStyle.Primary : VtrButtonStyle.Default, enabled: canControl, fontSize: 12.5f);
            bx += 94f;

            float seekW = Math.Max(120f, topCard.Right - 16f - bx);
            string curTitle = s.Live == null ? "01_Briefing_Dark_Ambient.ogg" : s.BgmTrackName;
            string djMeta = s.Live == null ? Loc.F("bgm.by", "指挥官", 18) : Loc.F("bgm.by", s.BgmBy, s.BgmRevision);
            float metaW = Math.Min(seekW * 0.5f, d.MeasureText(djMeta, 11f, mono: true) + 6f);
            d.Text(curTitle, new RectangleF(bx, cy, Math.Max(40f, seekW - metaW - 6f), 18f), 12.5f, VtrTheme.TextMain, bold: true);
            d.Text(djMeta, new RectangleF(bx + seekW - metaW, cy, metaW, 18f), 11f, VtrTheme.TextSub, mono: true, align: StringAlignment.Far);

            var seekHit = new RectangleF(bx, cy + 20f, seekW, 24f);
            d.AddHit(seekHit, "bgm-seek", "", Loc.T("comms.bcast.seek_tip"), enabled: canControl, min: 0f, max: Math.Max(1f, s.BgmDurationMs));
            float prog = s.Live == null ? 0.42f : Math.Clamp(s.BgmProgress, 0f, 1f);
            var trk = new RectangleF(bx, cy + 28f, seekW, 8f);
            d.BoxRounded(trk, 4f, VtrTheme.BgInput, VtrTheme.BorderStrong, 1f);
            d.FillRounded(new RectangleF(trk.X, trk.Y, Math.Max(8f, trk.Width * prog), 8f), 4f, canControl ? VtrTheme.BcastPurple : VtrTheme.BorderIdle);
            d.Dot(trk.X + trk.Width * prog, trk.Y + 4f, 6f, canControl ? Color.White : VtrTheme.TextDim);
        }

        y += topCardH + 14f;

        // ── 下方双栏：曲库 / 本地设置 ───────────────────────────────────────
        float colW = twoCol ? (contentW - 12f) * 0.5f : contentW;
        var tracksCard = new RectangleF(x, y, colW, twoCol ? gridH : trackListH);
        var localCard = twoCol
            ? new RectangleF(x + colW + 12f, y, colW, gridH)
            : new RectangleF(x, y + trackListH + 14f, colW, localCardH);

        if (d.IsVisible(tracksCard))
        {
            d.Card(tracksCard);
            float cx = tracksCard.X + 16f;
            float cw = tracksCard.Width - 32f;
            float cy = tracksCard.Y + 14f;

            string listTitle = s.BgmUploading
                ? Loc.F("bgm.section.tracks_uploading", tracks.Count, s.BgmUploadPercent)
                : Loc.F("bgm.section.tracks", tracks.Count);
            d.Text(listTitle, new RectangleF(cx, cy, cw - 92f, 32f), 14f, VtrTheme.TextMain, bold: true);
            if (canManageTracks)
                d.TactileButton(new RectangleF(tracksCard.Right - 16f - 82f, cy - 3f, 82f, 36f), Loc.T("bgm.upload"), "modal", "upload", VtrButtonStyle.Primary, fontSize: 12.5f);
            cy += 42f;

            if (tracks.Count == 0)
            {
                var empty = new RectangleF(cx, cy, cw, 56f);
                d.BoxRounded(empty, VtrTheme.RadiusSm, VtrTheme.BgCard, VtrTheme.Border, 1f);
                d.Text(Loc.T("bgm.empty_tracks"), empty, 12.5f, VtrTheme.TextDim, align: StringAlignment.Center);
            }
            else
            {
                string delLbl = Loc.T("bgm.delete");
                string playLbl = Loc.T("bgm.play");
                string playingLbl = Loc.T("bgm.playing");
                string cachedLbl = Loc.T("bgm.cached");
                string uncachedLbl = Loc.T("bgm.uncached");
                foreach (var t in tracks)
                {
                    bool playing = s.SelectedTrack == t.Id || (s.Live != null && s.BgmTrackName == t.Name && s.BgmPlaying);
                    var row = new RectangleF(cx, cy, cw, 50f);
                    if (d.IsVisible(row))
                    {
                        var rowHit = d.AddHit(row, "track", t.Id, t.Name, enabled: true, doubleClickAction: "play-track", doubleClickValue: t.Id);
                        bool hov = d.IsHovered(rowHit.Key);
                        d.BoxRounded(row, VtrTheme.RadiusSm,
                            playing ? VtrTheme.BcastSoft : hov ? VtrTheme.BgCardHover : VtrTheme.BgCard,
                            playing ? VtrTheme.BcastPurple : hov && d.VrMode ? VtrTheme.Accent : VtrTheme.Border, 1f);

                        float rightBtnX = row.Right - 8f;
                        if (canManageTracks)
                        {
                            rightBtnX -= 50f;
                            d.TactileButton(new RectangleF(rightBtnX, row.Y + 10f, 50f, 30f), delLbl, "delete-track-id", t.Id, VtrButtonStyle.Danger, fontSize: 11.5f);
                            rightBtnX -= 6f;
                        }
                        if (canControl)
                        {
                            rightBtnX -= 56f;
                            d.TactileButton(new RectangleF(rightBtnX, row.Y + 10f, 56f, 30f), playing ? playingLbl : playLbl, "play-track", t.Id,
                                playing ? VtrButtonStyle.Bcast : VtrButtonStyle.Subtle, fontSize: 11.5f);
                            rightBtnX -= 6f;
                        }

                        float infoW = Math.Max(60f, rightBtnX - (row.X + 12f));
                        d.Text(t.Name, new RectangleF(row.X + 12f, row.Y + 6f, infoW, 20f), 13f, VtrTheme.TextMain, bold: true);
                        string subLeft = $"{t.Duration} · {t.Size} · ";
                        float subW = d.MeasureText(subLeft, 11f, mono: true);
                        d.Text(subLeft, new RectangleF(row.X + 12f, row.Y + 27f, subW, 16f), 11f, VtrTheme.TextSub, mono: true);
                        d.Text(t.Cached ? cachedLbl : uncachedLbl, new RectangleF(row.X + 12f + subW, row.Y + 27f, 60f, 16f), 11f,
                            t.Cached ? VtrTheme.RxGreen : VtrTheme.TextDim, mono: true);
                    }
                    cy += 56f;
                }
            }
        }

        if (d.IsVisible(localCard))
        {
            d.Card(localCard);
            float cx = localCard.X + 16f;
            float cw = localCard.Width - 32f;
            float cy = localCard.Y + 14f;

            d.Text(Loc.T("bgm.section.local"), new RectangleF(cx, cy, cw, 24f), 14f, VtrTheme.TextMain, bold: true);
            cy += 34f;

            d.ToggleTile(new RectangleF(cx, cy, cw, 48f), Loc.T("bgm.local_enable"), s.Switches.GetValueOrDefault("bgm-local", true), "toggle", "bgm-local");
            cy += 56f;

            d.ToggleTile(new RectangleF(cx, cy, cw, 48f), Loc.T("bgm.ducking"), s.Switches.GetValueOrDefault("duck", true), "toggle", "duck");
            cy += 58f;

            d.SliderRow(new RectangleF(cx, cy, cw, 44f), Loc.T("bgm.volume"), "volume", 0f, 100f);
            cy += 52f;

            string cacheTitle = Loc.F("bgm.cache_limit", s.Live == null ? "142 MB" : s.BgmCacheStatus);
            d.SliderRow(new RectangleF(cx, cy, cw, 44f), cacheTitle, "cache", 50f, 1000f);
            cy += 54f;

            float halfBtn = (cw - 8f) * 0.5f;
            d.TactileButton(new RectangleF(cx, cy, halfBtn, 38f), Loc.T("bgm.cache_clear_unused"), "click", "clear-unused", VtrButtonStyle.Default);
            d.TactileButton(new RectangleF(cx + halfBtn + 8f, cy, halfBtn, 38f), Loc.T("bgm.cache_clear"), "click", "clear-cache", VtrButtonStyle.Danger);
        }

        d.PopClip();

        if (maxScroll > 0f)
        {
            d.ScrollBar(new RectangleF(ws.Right - VtrTheme.ScrollBarW, ws.Y, VtrTheme.ScrollBarW, ws.Height),
                s.BroadcastScrollPx, maxScroll, ws.Height / Math.Max(1f, totalH), "scroll-bar", "broadcast");
        }
    }

    private static List<BgmTrackRow> GetTrackRows(ShellState s)
    {
        if (s.Live != null) return s.BgmTracks;
        return
        [
            new("t1", "01_Briefing_Dark_Ambient.ogg", "04:12", "5.8 MB", true),
            new("t2", "02_Assault_Sector_Seven.ogg", "03:45", "5.1 MB", true),
            new("t3", "03_Evac_Chopper_Inbound.ogg", "02:58", "4.0 MB", false),
            new("t4", "04_Radio_Static_Interlude.ogg", "01:20", "1.9 MB", true),
        ];
    }
}
