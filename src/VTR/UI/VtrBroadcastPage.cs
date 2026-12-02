using System.Drawing;

namespace VTR.UI;

/// <summary>
/// 广播 / BGM 同步播控页面：
///   - 顶部独占广播同步播控卡片（未在广播频道时提供一键进入广播引导条）
///   - 左下曲库列表（播放 / 缓存状态 / 管理员上传与删除）
///   - 右下本地收听与缓存管理（所有队员可用：总开关 / Ducking / 本地音量 / LRU 缓存上限 / 清理）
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

        // 估算总高度
        float topCardH = showEnterPrompt ? 174f : 122f;
        bool twoCol = contentW >= 620f;
        float trackListH = Math.Max(140f, 66f + Math.Max(1, tracks.Count) * 56f);
        float localCardH = 318f;
        float gridH = twoCol ? Math.Max(trackListH, localCardH) : (trackListH + 14f + localCardH);
        float totalH = pad + topCardH + 14f + gridH + pad;

        float maxScroll = Math.Max(0f, totalH - ws.Height);
        s.ScrollMax["broadcast"] = maxScroll;
        s.BroadcastScrollPx = Math.Clamp(s.BroadcastScrollPx, 0f, maxScroll);
        d.RegisterScrollRegion(ws, "broadcast", maxScroll);

        d.PushClip(new RectangleF(ws.X, ws.Y, ws.Width - VtrTheme.ScrollBarW, ws.Height));

        float x = ws.X + pad;
        float y = ws.Y + pad - s.BroadcastScrollPx;

        // ── 卡片 1：同步广播与 BGM 播控 ──────────────────────────────────────
        var topCard = new RectangleF(x, y, contentW, topCardH);
        if (d.IsVisible(topCard))
        {
            d.Card(topCard);
            float cx = topCard.X + 16f;
            float cw = topCard.Width - 32f;
            float cy = topCard.Y + 14f;

            d.Text("同步广播与 BGM 播控", new RectangleF(cx, cy, 200f, 24f), 14f, VtrTheme.TextMain, bold: true);
            string stLabel = inBcast ? "独占广播已激活" : "未在广播频道（仅可调节本地收听）";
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
                float enterW = Math.Max(154f, d.MeasureText($"立即进入「{bName}」", 12.5f, bold: true) + 22f);
                d.Text("需先进入一个广播频道才能向全员同步切歌与控制进度条。",
                    new RectangleF(banner.X + 12f, banner.Y, Math.Max(80f, banner.Width - enterW - 28f), banner.Height), 12.5f, VtrTheme.BcastText);
                d.TactileButton(new RectangleF(banner.Right - enterW - 8f, banner.Y + 4f, enterW, 38f),
                    $"立即进入「{bName}」", "activate-channel", bId, VtrButtonStyle.Bcast, fontSize: 12.5f);
                cy += 56f;
            }

            // 播控按钮行 + Seek 条
            float bx = cx;
            d.TactileButton(new RectangleF(bx, cy + 4f, 84f, 38f), "⏮ 上一首", "click", "previous-track", VtrButtonStyle.Default, enabled: canControl, fontSize: 12.5f);
            bx += 92f;
            d.TactileButton(new RectangleF(bx, cy + 4f, 82f, 38f), s.BgmPlaying ? "⏸ 暂停" : "▶ 播放", "bgm", s.BgmPlaying ? "pause" : "play", VtrButtonStyle.Bcast, enabled: canControl, fontSize: 12.5f);
            bx += 90f;
            d.TactileButton(new RectangleF(bx, cy + 4f, 84f, 38f), "⏭ 下一首", "click", "next-track", VtrButtonStyle.Default, enabled: canControl, fontSize: 12.5f);
            bx += 92f;
            bool loopOn = s.Switches.GetValueOrDefault("loop");
            d.TactileButton(new RectangleF(bx, cy + 4f, 82f, 38f), loopOn ? "循环: 开" : "循环: 关", "toggle", "loop",
                loopOn ? VtrButtonStyle.Primary : VtrButtonStyle.Default, enabled: canControl, fontSize: 12.5f);
            bx += 94f;

            float seekW = Math.Max(120f, topCard.Right - 16f - bx);
            string curTitle = s.Live == null ? "01_Briefing_Dark_Ambient.ogg" : s.BgmTrackName;
            string djMeta = s.Live == null ? "DJ: 指挥官 · rev #18" : $"DJ: {s.BgmBy} · rev #{s.BgmRevision}";
            float metaW = Math.Min(seekW * 0.5f, d.MeasureText(djMeta, 11f, mono: true) + 6f);
            d.Text(curTitle, new RectangleF(bx, cy, Math.Max(40f, seekW - metaW - 6f), 18f), 12.5f, VtrTheme.TextMain, bold: true);
            d.Text(djMeta, new RectangleF(bx + seekW - metaW, cy, metaW, 18f), 11f, VtrTheme.TextSub, mono: true, align: StringAlignment.Far);

            var seekHit = new RectangleF(bx, cy + 20f, seekW, 24f);
            d.AddHit(seekHit, "bgm-seek", "", "播放进度", enabled: canControl, min: 0f, max: Math.Max(1f, s.BgmDurationMs));
            float prog = s.Live == null ? 0.42f : Math.Clamp(s.BgmProgress, 0f, 1f);
            var trk = new RectangleF(bx, cy + 28f, seekW, 8f);
            d.BoxRounded(trk, 4f, VtrTheme.BgInput, VtrTheme.BorderStrong, 1f);
            d.FillRounded(new RectangleF(trk.X, trk.Y, Math.Max(8f, trk.Width * prog), 8f), 4f, canControl ? VtrTheme.BcastPurple : VtrTheme.BorderIdle);
            d.Dot(trk.X + trk.Width * prog, trk.Y + 4f, 6f, canControl ? Color.White : VtrTheme.TextDim);
        }

        y += topCardH + 14f;

        // ── 下方双栏：左曲库列表 / 右本地收听与缓存 ───────────────────────────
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

            string listTitle = s.BgmUploading ? $"曲库列表 ({tracks.Count}) · 上传 {s.BgmUploadPercent}%" : $"曲库列表 ({tracks.Count})";
            d.Text(listTitle, new RectangleF(cx, cy, cw - 110f, 32f), 14f, VtrTheme.TextMain, bold: true);
            if (canManageTracks)
                d.TactileButton(new RectangleF(tracksCard.Right - 16f - 102f, cy - 3f, 102f, 36f), "+ 上传音频", "modal", "upload", VtrButtonStyle.Primary, fontSize: 12.5f);
            cy += 42f;

            if (tracks.Count == 0)
            {
                var empty = new RectangleF(cx, cy, cw, 56f);
                d.BoxRounded(empty, VtrTheme.RadiusSm, VtrTheme.BgCard, VtrTheme.Border, 1f);
                d.Text("曲库为空，管理员可点击右上角「+ 上传音频」添加", empty, 12.5f, VtrTheme.TextDim, align: StringAlignment.Center);
            }
            else
            {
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
                            d.TactileButton(new RectangleF(rightBtnX, row.Y + 10f, 50f, 30f), "删除", "delete-track-id", t.Id, VtrButtonStyle.Danger, fontSize: 11.5f);
                            rightBtnX -= 6f;
                        }
                        if (canControl)
                        {
                            rightBtnX -= 56f;
                            d.TactileButton(new RectangleF(rightBtnX, row.Y + 10f, 56f, 30f), playing ? "播放中" : "播放", "play-track", t.Id,
                                playing ? VtrButtonStyle.Bcast : VtrButtonStyle.Subtle, fontSize: 11.5f);
                            rightBtnX -= 6f;
                        }

                        float infoW = Math.Max(60f, rightBtnX - (row.X + 12f));
                        d.Text(t.Name, new RectangleF(row.X + 12f, row.Y + 6f, infoW, 20f), 13f, VtrTheme.TextMain, bold: true);
                        string subLeft = $"{t.Duration} · {t.Size} · ";
                        float subW = d.MeasureText(subLeft, 11f, mono: true);
                        d.Text(subLeft, new RectangleF(row.X + 12f, row.Y + 27f, subW, 16f), 11f, VtrTheme.TextSub, mono: true);
                        d.Text(t.Cached ? "已缓存" : "未缓存", new RectangleF(row.X + 12f + subW, row.Y + 27f, 60f, 16f), 11f,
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

            d.Text("本地收听与缓存（所有队员可用）", new RectangleF(cx, cy, cw, 24f), 14f, VtrTheme.TextMain, bold: true);
            cy += 34f;

            d.ToggleTile(new RectangleF(cx, cy, cw, 48f), "本地 BGM 收听总开关", s.Switches.GetValueOrDefault("bgm-local", true), "toggle", "bgm-local");
            cy += 56f;

            d.ToggleTile(new RectangleF(cx, cy, cw, 48f), "说话自动避让压低 BGM (Ducking)", s.Switches.GetValueOrDefault("duck", true), "toggle", "duck");
            cy += 58f;

            d.SliderRow(new RectangleF(cx, cy, cw, 44f), "本地 BGM 音量", "volume", 0f, 100f);
            cy += 52f;

            string cacheTitle = s.Live == null ? "本地 LRU 缓存上限 (已用 142 MB)" : $"本地 LRU 缓存上限 ({s.BgmCacheStatus})";
            d.SliderRow(new RectangleF(cx, cy, cw, 44f), cacheTitle, "cache", 50f, 1000f);
            cy += 54f;

            float halfBtn = (cw - 8f) * 0.5f;
            d.TactileButton(new RectangleF(cx, cy, halfBtn, 38f), "清理未使用", "click", "clear-unused", VtrButtonStyle.Default);
            d.TactileButton(new RectangleF(cx + halfBtn + 8f, cy, halfBtn, 38f), "立即清理", "click", "clear-cache", VtrButtonStyle.Danger);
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
