using System.Drawing;
using VTR.Localization;

namespace VTR.UI;

/// <summary>
/// 关于 VTR 页面（点击左上角应用图标进入）：
///   - 展示 512px 应用徽标、版本号、构建环境、预留「检查更新」
///   - 开发者与仓库占位信息（支持一键复制）
///   - 4 张核心特性卡片
/// </summary>
public static class VtrAboutPage
{
    public const string DeveloperName = "VTR Project Team";
    public const string RepoUrl = "https://github.com/vtr-project/virtual-tactical-radio";

    public static string AppVersion
    {
        get
        {
            var v = typeof(VtrAboutPage).Assembly.GetName().Version;
            return v != null ? $"v{v.Major}.{v.Minor}.{v.Build}" : "v1.7.1";
        }
    }

    public static void Draw(VtrDraw d, ShellState s, RectangleF ws)
    {
        float pad = 16f;
        float contentW = ws.Width - pad * 2f - VtrTheme.ScrollBarW;
        bool twoCol = contentW >= 600f;

        float heroH = 140f;
        float midH = twoCol ? 192f : (192f + 12f + 168f);
        float featH = contentW >= 720f ? 142f : 226f;
        float totalH = pad + heroH + 14f + midH + 14f + featH + pad;

        float maxScroll = Math.Max(0f, totalH - ws.Height);
        s.ScrollMax["about"] = maxScroll;
        s.AboutScrollPx = Math.Clamp(s.AboutScrollPx, 0f, maxScroll);
        d.RegisterScrollRegion(ws, "about", maxScroll);

        d.PushClip(new RectangleF(ws.X, ws.Y, ws.Width - VtrTheme.ScrollBarW, ws.Height));

        float x = ws.X + pad;
        float y = ws.Y + pad - s.AboutScrollPx;

        // ── 卡片 1：应用图标 + 版本与检查更新 ──────────────────────────────
        var hero = new RectangleF(x, y, contentW, heroH);
        if (d.IsVisible(hero))
        {
            d.FillGradientRounded(hero, VtrTheme.RadiusMd, Color.FromArgb(16, 26, 43), VtrTheme.BgPanel, 30f, VtrTheme.BorderStrong, 1f);
            float cx = hero.X + 18f, cy = hero.Y + 16f;

            var logoRect = new RectangleF(cx, cy, 56f, 56f);
            VtrAssets.DrawAppLogo(d, logoRect);

            d.Text(Loc.T("app.full_name"), new RectangleF(logoRect.Right + 14f, cy + 2f, 280f, 28f), 20f, VtrTheme.TextMain, bold: true);
            d.Text(Loc.T("about.subtitle"), new RectangleF(logoRect.Right + 14f, cy + 32f, Math.Max(140f, hero.Width - 340f), 20f), 13f, VtrTheme.TextSub);

            d.TactileButton(new RectangleF(hero.Right - 18f - 80f, cy + 8f, 80f, 38f), Loc.T("about.back"), "page", "lobby", VtrButtonStyle.Default);
            d.TactileButton(new RectangleF(hero.Right - 18f - 80f - 8f - 96f, cy + 8f, 96f, 38f), Loc.T("about.check_update"), "check-update", "", VtrButtonStyle.Primary);

            float metaY = hero.Y + 86f;
            d.Line(cx, metaY, hero.Right - 18f, metaY, VtrTheme.Border);
            float mx = cx;
            mx += d.BadgeTag(mx, metaY + 14f, $"{Loc.T("about.version")} {AppVersion}", VtrTheme.AccentSoft, VtrTheme.Accent) + 10f;
            mx += d.BadgeTag(mx, metaY + 14f, ".NET 10 · WinForms GDI+", Color.FromArgb(24, 34, 51), VtrTheme.TextSub) + 12f;
            string updTxt = string.IsNullOrEmpty(s.AboutUpdateStatus) ? Loc.T("about.update_idle") : s.AboutUpdateStatus;
            d.Text(updTxt, new RectangleF(mx, metaY + 12f, Math.Max(80f, hero.Right - 18f - mx), 24f), 12f, VtrTheme.TextSub, mono: true);
        }

        y += heroH + 14f;

        // ── 中部双栏：项目信息 / 仓库地址 ───────────────────────────────────
        float colW = twoCol ? (contentW - 12f) * 0.5f : contentW;
        var devCard = new RectangleF(x, y, colW, 192f);
        var repoCard = twoCol ? new RectangleF(x + colW + 12f, y, colW, 192f) : new RectangleF(x, y + 204f, colW, 168f);

        if (d.IsVisible(devCard))
        {
            d.Card(devCard);
            float cx = devCard.X + 16f, cw = devCard.Width - 32f, cy = devCard.Y + 14f;
            d.Text(Loc.T("about.dev_title"), new RectangleF(cx, cy, cw, 22f), 14f, VtrTheme.TextMain, bold: true);
            cy += 34f;

            (string K, string V, bool Mono)[] rows =
            [
                (Loc.T("about.developer"), DeveloperName, false),
                (Loc.T("about.runtime"), ".NET 10 / WinForms / OpenVR", true),
                ("Audio / RTC", "LiveKit / NAudio / FastAPI", true),
                ("VR", "SteamVR HUD + Wrist UI", true),
            ];
            for (int i = 0; i < rows.Length; i++)
            {
                d.Text(rows[i].K, new RectangleF(cx, cy, 100f, 26f), 13f, VtrTheme.TextSub);
                d.Text(rows[i].V, new RectangleF(cx + 104f, cy, cw - 104f, 26f), 13f, VtrTheme.TextMain, bold: i == 0, mono: rows[i].Mono, align: StringAlignment.Far);
                if (i < rows.Length - 1) d.Line(cx, cy + 31f, cx + cw, cy + 31f, VtrTheme.Border);
                cy += 36f;
            }
        }

        if (d.IsVisible(repoCard))
        {
            d.Card(repoCard);
            float cx = repoCard.X + 16f, cw = repoCard.Width - 32f, cy = repoCard.Y + 14f;
            d.Text(Loc.T("about.repo"), new RectangleF(cx, cy, cw, 22f), 14f, VtrTheme.TextMain, bold: true);
            cy += 36f;

            float copyW = 68f;
            var urlBox = new RectangleF(cx, cy, cw - copyW - 8f, 38f);
            d.BoxRounded(urlBox, VtrTheme.RadiusSm, VtrTheme.BgInput, VtrTheme.BorderStrong, 1f);
            d.Text(RepoUrl, new RectangleF(urlBox.X + 10f, urlBox.Y, urlBox.Width - 20f, urlBox.Height), 12f, VtrTheme.Accent, mono: true);
            d.TactileButton(new RectangleF(urlBox.Right + 8f, cy, copyW, 38f), Loc.T("about.copy"), "copy-repo-url", RepoUrl, VtrButtonStyle.Default);
        }

        y += midH + 14f;

        // ── 底部 4 张特性卡 ──────────────────────────────────────────────────
        var featCard = new RectangleF(x, y, contentW, featH);
        if (d.IsVisible(featCard))
        {
            d.Card(featCard);
            float cx = featCard.X + 16f, cw = featCard.Width - 32f, cy = featCard.Y + 14f;
            d.Text(Loc.T("about.features_title"), new RectangleF(cx, cy, cw, 22f), 14f, VtrTheme.TextMain, bold: true);
            cy += 34f;

            (string Title, string Desc, Color Accent)[] items =
            [
                (Loc.T("about.feat.1.title"), Loc.T("about.feat.1.desc"), VtrTheme.Accent),
                (Loc.T("about.feat.2.title"), Loc.T("about.feat.2.desc"), VtrTheme.RxGreen),
                (Loc.T("about.feat.3.title"), Loc.T("about.feat.3.desc"), VtrTheme.BcastPurple),
                (Loc.T("about.feat.4.title"), Loc.T("about.feat.4.desc"), VtrTheme.TxAmber),
            ];
            int cols = contentW >= 720f ? 4 : 2;
            float gap = 10f;
            float iw = (cw - gap * (cols - 1)) / cols;
            for (int i = 0; i < items.Length; i++)
            {
                int col = i % cols, row = i / cols;
                var r = new RectangleF(cx + col * (iw + gap), cy + row * 82f, iw, 74f);
                d.BoxRounded(r, VtrTheme.RadiusSm, VtrTheme.BgCard, VtrTheme.Border, 1f);
                d.Text(items[i].Title, new RectangleF(r.X + 10f, r.Y + 8f, r.Width - 20f, 20f), 12.5f, items[i].Accent, bold: true);
                d.Text(items[i].Desc, new RectangleF(r.X + 10f, r.Y + 30f, r.Width - 20f, 38f), 11.5f, VtrTheme.TextSub, wrap: true);
            }
        }

        d.PopClip();

        if (maxScroll > 0f)
        {
            d.ScrollBar(new RectangleF(ws.Right - VtrTheme.ScrollBarW, ws.Y, VtrTheme.ScrollBarW, ws.Height),
                s.AboutScrollPx, maxScroll, ws.Height / Math.Max(1f, totalH), "scroll-bar", "about");
        }
    }
}
