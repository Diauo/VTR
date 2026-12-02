using System.Drawing;

namespace VTR.UI;

/// <summary>
/// 关于 VTR 页面（点击左上角 VTR 品牌徽标进入）：
///   - 展示版本号（读取程序集版本）、构建技术栈、预留「检查更新」按钮
///   - 开发者占位信息与仓库地址（支持一键复制）
///   - 4 张核心架构特性高亮卡片与「返回通讯台」按钮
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

        float heroH = 136f;
        float midH = twoCol ? 196f : (196f + 12f + 178f);
        float featH = contentW >= 720f ? 148f : 232f;
        float totalH = pad + heroH + 14f + midH + 14f + featH + pad;

        float maxScroll = Math.Max(0f, totalH - ws.Height);
        s.ScrollMax["about"] = maxScroll;
        s.AboutScrollPx = Math.Clamp(s.AboutScrollPx, 0f, maxScroll);
        d.RegisterScrollRegion(ws, "about", maxScroll);

        d.PushClip(new RectangleF(ws.X, ws.Y, ws.Width - VtrTheme.ScrollBarW, ws.Height));

        float x = ws.X + pad;
        float y = ws.Y + pad - s.AboutScrollPx;

        // ── 卡片 1：品牌 Hero + 版本与检查更新 ─────────────────────────────
        var hero = new RectangleF(x, y, contentW, heroH);
        if (d.IsVisible(hero))
        {
            d.FillGradientRounded(hero, VtrTheme.RadiusMd, Color.FromArgb(16, 26, 43), VtrTheme.BgPanel, 30f, VtrTheme.BorderStrong, 1f);
            float cx = hero.X + 18f, cy = hero.Y + 18f;

            var mark = new RectangleF(cx, cy, 74f, 46f);
            d.FillChamfer(mark, 7f, VtrTheme.Accent);
            d.Text("VTR", mark, 20f, VtrTheme.DarkInk, bold: true, mono: true, align: StringAlignment.Center);

            d.Text("Virtual Tactical Radio", new RectangleF(mark.Right + 14f, cy - 2f, 280f, 28f), 20f, VtrTheme.TextMain, bold: true);
            d.Text("面向 VRChat MilSim / RP 团队的 Windows 战术无线电客户端", new RectangleF(mark.Right + 14f, cy + 28f, Math.Max(140f, hero.Width - 360f), 20f), 13f, VtrTheme.TextSub);

            d.TactileButton(new RectangleF(hero.Right - 18f - 104f, cy + 4f, 104f, 38f), "返回通讯台", "page", "lobby", VtrButtonStyle.Default);
            d.TactileButton(new RectangleF(hero.Right - 18f - 104f - 8f - 96f, cy + 4f, 96f, 38f), "检查更新", "check-update", "", VtrButtonStyle.Primary);

            float metaY = hero.Y + 84f;
            d.Line(cx, metaY, hero.Right - 18f, metaY, VtrTheme.Border);
            float mx = cx;
            mx += d.BadgeTag(mx, metaY + 14f, "当前版本 " + AppVersion, VtrTheme.AccentSoft, VtrTheme.Accent) + 10f;
            mx += d.BadgeTag(mx, metaY + 14f, "构建环境 .NET 10 · WinForms GDI+", Color.FromArgb(24, 34, 51), VtrTheme.TextSub) + 12f;
            d.Text("更新状态：" + s.AboutUpdateStatus, new RectangleF(mx, metaY + 12f, Math.Max(80f, hero.Right - 18f - mx), 24f), 12f, VtrTheme.TextSub, mono: true);
        }

        y += heroH + 14f;

        // ── 中部双栏：开发者信息 / 仓库地址与反馈 ───────────────────────────
        float colW = twoCol ? (contentW - 12f) * 0.5f : contentW;
        var devCard = new RectangleF(x, y, colW, 196f);
        var repoCard = twoCol ? new RectangleF(x + colW + 12f, y, colW, 196f) : new RectangleF(x, y + 208f, colW, 178f);

        if (d.IsVisible(devCard))
        {
            d.Card(devCard);
            float cx = devCard.X + 16f, cw = devCard.Width - 32f, cy = devCard.Y + 14f;
            d.Text("开发者与项目信息", new RectangleF(cx, cy, cw, 22f), 14f, VtrTheme.TextMain, bold: true);
            cy += 34f;

            (string K, string V, bool Mono)[] rows =
            [
                ("开发维护", DeveloperName, false),
                ("客户端架构", ".NET 10 / WinForms / OpenVR", true),
                ("语音与控制面", "LiveKit / NAudio / FastAPI", true),
                ("VR 覆层支持", "SteamVR 头显 HUD + 手背 UI 投射", false),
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
            d.Text("仓库地址与反馈", new RectangleF(cx, cy, cw, 22f), 14f, VtrTheme.TextMain, bold: true);
            cy += 32f;
            d.Text("源码仓库 / Issue 反馈 / 版本发布页（暂未公开，占位地址）：", new RectangleF(cx, cy, cw, 18f), 12f, VtrTheme.TextSub);
            cy += 24f;

            float copyW = 68f;
            var urlBox = new RectangleF(cx, cy, cw - copyW - 8f, 38f);
            d.BoxRounded(urlBox, VtrTheme.RadiusSm, VtrTheme.BgInput, VtrTheme.BorderStrong, 1f);
            d.Text(RepoUrl, new RectangleF(urlBox.X + 10f, urlBox.Y, urlBox.Width - 20f, urlBox.Height), 12f, VtrTheme.Accent, mono: true);
            d.TactileButton(new RectangleF(urlBox.Right + 8f, cy, copyW, 38f), "复制", "copy-repo-url", RepoUrl, VtrButtonStyle.Default);
            cy += 48f;

            d.Text("说明：检查更新功能已预留接口，后续接入 Release 元数据与增量校验；本地凭据均通过 Windows DPAPI 加密存储，不上传明文密码。",
                new RectangleF(cx, cy, cw, 50f), 12f, VtrTheme.TextDim, wrap: true);
        }

        y += midH + 14f;

        // ── 底部 4 张特性高亮卡 ─────────────────────────────────────────────
        var featCard = new RectangleF(x, y, contentW, featH);
        if (d.IsVisible(featCard))
        {
            d.Card(featCard);
            float cx = featCard.X + 16f, cw = featCard.Width - 32f, cy = featCard.Y + 14f;
            d.Text("核心组件与额外说明", new RectangleF(cx, cy, cw, 22f), 14f, VtrTheme.TextMain, bold: true);
            cy += 34f;

            (string Title, string Desc, Color Accent)[] items =
            [
                ("低内存占用", "原生 WinForms GDI+ 自绘，无额外浏览器内核与常驻进程开销。", VtrTheme.Accent),
                ("零右键 VR 适配", "针对 0.48m 手背激光操作优化大热区与单手直达路径。", VtrTheme.RxGreen),
                ("安全发射保护", "内置 SAFE_OFF 安全断路与 F12 紧急静音锁死机制。", VtrTheme.TxAmber),
                ("本地缓存回退", "BGM 支持 LRU 本地缓存、说话自动避让与弱网离线续播。", VtrTheme.BcastPurple),
            ];
            int cols = contentW >= 720f ? 4 : 2;
            float gap = 10f;
            float iw = (cw - gap * (cols - 1)) / cols;
            for (int i = 0; i < items.Length; i++)
            {
                int col = i % cols, row = i / cols;
                var r = new RectangleF(cx + col * (iw + gap), cy + row * 84f, iw, 78f);
                d.BoxRounded(r, VtrTheme.RadiusSm, VtrTheme.BgCard, VtrTheme.Border, 1f);
                d.Text(items[i].Title, new RectangleF(r.X + 10f, r.Y + 8f, r.Width - 20f, 20f), 12.5f, items[i].Accent, bold: true);
                d.Text(items[i].Desc, new RectangleF(r.X + 10f, r.Y + 30f, r.Width - 20f, 42f), 11.5f, VtrTheme.TextSub, wrap: true);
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
