using System.Drawing;
using VTR.Localization;

namespace VTR.UI;

/// <summary>
/// 管理员全宽三栏权限管理页（仅 Admin 可见）：
///   左栏 220px：角色列表 + 「+ 新建」
///   中栏自适应：名称 / 说明 / 管理员权限 / 可用频道网格 / 保存与删除
///   右栏 248px：成员列表（单点击「移除」，零右键）
/// </summary>
public static class VtrAdminPage
{
    public static void Draw(VtrDraw d, ShellState s, RectangleF ws)
    {
        float pad = 16f;
        float gap = 12f;
        float featH = 62f;
        var featRect = new RectangleF(ws.X + pad, ws.Y + pad, Math.Max(300f, ws.Width - pad * 2f), featH);
        DrawServerFeaturesBar(d, s, featRect);

        float topY = featRect.Bottom + gap;
        float leftW = 220f;
        float rightW = 248f;
        float midW = Math.Max(260f, ws.Width - pad * 2f - leftW - rightW - gap * 2f);
        float colH = Math.Max(240f, ws.Bottom - pad - topY);

        var leftRect = new RectangleF(ws.X + pad, topY, leftW, colH);
        var midRect = new RectangleF(leftRect.Right + gap, topY, midW, colH);
        var rightRect = new RectangleF(midRect.Right + gap, topY, rightW, colH);

        DrawRoleList(d, s, leftRect);
        DrawRoleEditor(d, s, midRect);
        DrawRoleMembers(d, s, rightRect);
    }

    private static void DrawServerFeaturesBar(VtrDraw d, ShellState s, RectangleF rect)
    {
        d.Card(rect);
        var feat = s.Features;
        float x = rect.X + 12f;
        float cy = rect.Y + (rect.Height - 36f) * 0.5f;

        // 标题与模型状态标签
        string title = Loc.T("roles.feat.title");
        float titleW = Math.Min(150f, d.MeasureText(title, 13f, bold: true) + 6f);
        d.Text(title, new RectangleF(x, rect.Y + 8f, titleW, 20f), 13f, VtrTheme.TextMain, bold: true);
        string sttBadge = feat.SttReady ? Loc.T("roles.feat.stt_ready") : Loc.T("roles.feat.stt_missing");
        d.BadgeTag(x, rect.Y + 32f, sttBadge,
            feat.SttReady ? VtrTheme.RxSoft : VtrTheme.DangerSoft,
            feat.SttReady ? VtrTheme.RxGreen : VtrTheme.DangerText, height: 18f);
        x += Math.Max(titleW, 136f) + 10f;

        // 头像系统总开关 + 字幕系统总开关
        float swW = Math.Clamp((rect.Right - x - 290f) * 0.5f, 128f, 180f);
        d.ToggleTile(new RectangleF(x, cy, swW, 36f), Loc.T("roles.feat.avatar"),
            feat.AvatarEnabled, "admin-feat-avatar", "", fontSize: 12f);
        x += swW + 8f;

        d.ToggleTile(new RectangleF(x, cy, swW, 36f), Loc.T("roles.feat.stt"),
            feat.SttEnabled, "admin-feat-stt", "", fontSize: 12f);
        x += swW + 12f;

        // 单频道并发上限 & 全服并发上限微调步进器
        float rightAvail = rect.Right - 12f - x;
        if (rightAvail >= 220f)
        {
            float stepGroupW = Math.Min(138f, (rightAvail - 8f) * 0.5f);
            DrawCapStepper(d, new RectangleF(x, cy, stepGroupW, 36f), Loc.T("roles.feat.ch_cap"), feat.SttMaxChannel, "admin-stt-ch-step");
            DrawCapStepper(d, new RectangleF(x + stepGroupW + 8f, cy, stepGroupW, 36f), Loc.T("roles.feat.gl_cap"), feat.SttMaxGlobal, "admin-stt-gl-step");
        }
    }

    private static void DrawCapStepper(VtrDraw d, RectangleF r, string label, int value, string action)
    {
        d.BoxRounded(r, VtrTheme.RadiusSm, VtrTheme.BgBase, VtrTheme.Border, 1f);
        d.Text(label, new RectangleF(r.X + 6f, r.Y, Math.Max(28f, r.Width - 78f), r.Height), 11.5f, VtrTheme.TextSub, bold: true);
        float btnW = 24f;
        float bx = r.Right - 4f - btnW;
        d.TactileButton(new RectangleF(bx, r.Y + 4f, btnW, r.Height - 8f), "+", action, "+1", VtrButtonStyle.Default, fontSize: 12f);
        bx -= 26f;
        d.Text(value.ToString(), new RectangleF(bx, r.Y, 26f, r.Height), 12.5f, VtrTheme.Accent, bold: true, mono: true, align: StringAlignment.Center);
        bx -= btnW;
        d.TactileButton(new RectangleF(bx, r.Y + 4f, btnW, r.Height - 8f), "-", action, "-1", VtrButtonStyle.Default, fontSize: 12f);
    }

    private static void DrawRoleList(VtrDraw d, ShellState s, RectangleF rect)
    {
        d.Card(rect);
        float cx = rect.X + 12f, cw = rect.Width - 24f;
        d.Text(Loc.T("roles.list_title"), new RectangleF(cx, rect.Y + 12f, cw - 66f, 28f), 14f, VtrTheme.TextMain, bold: true);
        d.TactileButton(new RectangleF(rect.Right - 12f - 62f, rect.Y + 11f, 62f, 30f), Loc.T("roles.new"), "new-role", "", VtrButtonStyle.Primary, fontSize: 12f);
        d.Line(cx, rect.Y + 48f, rect.Right - 12f, rect.Y + 48f, VtrTheme.Border);

        var roles = s.AvailableRoles.ToList();
        var listArea = new RectangleF(rect.X, rect.Y + 52f, rect.Width, Math.Max(40f, rect.Height - 58f));
        float totalH = 10f + roles.Count * 50f;
        float maxScroll = Math.Max(0f, totalH - listArea.Height);
        s.ScrollMax["admin-roles"] = maxScroll;
        s.AdminRoleScrollPx = Math.Clamp(s.AdminRoleScrollPx, 0f, maxScroll);
        d.RegisterScrollRegion(listArea, "admin-roles", maxScroll);

        float itemW = listArea.Width - 20f - (maxScroll > 0 ? VtrTheme.ScrollBarW : 0f);
        d.PushClip(new RectangleF(listArea.X, listArea.Y, listArea.Width - (maxScroll > 0 ? VtrTheme.ScrollBarW : 0f), listArea.Height));
        float y = listArea.Y + 4f - s.AdminRoleScrollPx;
        foreach (string roleId in roles)
        {
            var r = new RectangleF(listArea.X + 10f, y, itemW, 44f);
            if (d.IsVisible(r))
            {
                bool active = s.SelectedRole == roleId;
                bool isAdm = s.RoleAdmins.GetValueOrDefault(roleId);
                var hit = d.AddHit(r, "role", roleId, s.RoleLabel(roleId));
                bool hov = d.IsHovered(hit.Key);
                d.BoxRounded(r, VtrTheme.RadiusSm,
                    active ? VtrTheme.RxSoft : hov ? VtrTheme.BgCardHover : VtrTheme.BgCard,
                    active ? VtrTheme.RxGreen : hov && d.VrMode ? VtrTheme.Accent : VtrTheme.Border, 1f);

                float badgeW = isAdm ? 44f : 0f;
                d.Text(s.RoleLabel(roleId), new RectangleF(r.X + 12f, r.Y, Math.Max(40f, r.Width - 20f - badgeW), r.Height),
                    13f, active ? Color.White : VtrTheme.TextMain, bold: true);
                if (isAdm)
                    d.BadgeTag(r.Right - 46f, r.Y + 12f, Loc.T("roles.admin_badge"), VtrTheme.TxAmber, VtrTheme.DarkInkAlt, height: 20f);
            }
            y += 50f;
        }
        d.PopClip();

        if (maxScroll > 0f)
        {
            d.ScrollBar(new RectangleF(listArea.Right - VtrTheme.ScrollBarW, listArea.Y, VtrTheme.ScrollBarW, listArea.Height),
                s.AdminRoleScrollPx, maxScroll, listArea.Height / Math.Max(1f, totalH), "scroll-bar", "admin-roles");
        }
    }

    private static void DrawRoleEditor(VtrDraw d, ShellState s, RectangleF rect)
    {
        d.Card(rect);
        float cx = rect.X + 16f, cw = rect.Width - 32f, cy = rect.Y + 14f;
        string title = string.IsNullOrEmpty(s.SelectedRole)
            ? Loc.T("roles.editor_empty")
            : Loc.F("roles.editor_title", s.RoleLabel(s.SelectedRole));
        d.Text(title, new RectangleF(cx, cy, cw, 24f), 14f, VtrTheme.TextMain, bold: true);
        d.Line(cx, cy + 32f, cx + cw, cy + 32f, VtrTheme.Border);
        cy += 42f;

        float halfW = (cw - 10f) * 0.5f;
        d.TextField(new RectangleF(cx, cy, halfW, 58f), Loc.T("roles.name"), "role-name");
        d.TextField(new RectangleF(cx + halfW + 10f, cy, halfW, 58f), Loc.T("roles.desc"), "role-description");
        cy += 68f;

        bool isAdmin = s.Switches.GetValueOrDefault("role-admin");
        d.ToggleTile(new RectangleF(cx, cy, cw, 46f), Loc.T("roles.is_admin"), isAdmin, "toggle", "role-admin");
        cy += 56f;

        var channels = s.RealChannelIds.ToArray();
        d.Text(Loc.F("roles.channels", channels.Length), new RectangleF(cx, cy, cw, 20f), 12f, VtrTheme.TextSub, bold: true);
        cy += 24f;

        float footerH = 54f;
        var gridBox = new RectangleF(cx, cy, cw, Math.Max(80f, rect.Bottom - footerH - cy - 6f));
        d.BoxRounded(gridBox, VtrTheme.RadiusSm, VtrTheme.BgBase, VtrTheme.Border, 1f);

        int cols = gridBox.Width >= 340f ? 2 : 1;
        int rows = (channels.Length + cols - 1) / cols;
        float totalH = 12f + rows * 48f;
        float maxScroll = Math.Max(0f, totalH - gridBox.Height);
        s.ScrollMax["admin-channels"] = maxScroll;
        s.AdminChannelScrollPx = Math.Clamp(s.AdminChannelScrollPx, 0f, maxScroll);
        float scrollPx = s.AdminChannelScrollPx;
        d.RegisterScrollRegion(gridBox, "admin-channels", maxScroll);

        float innerW = gridBox.Width - 16f - (maxScroll > 0 ? VtrTheme.ScrollBarW : 0f);
        float tileW = (innerW - (cols - 1) * 8f) / cols;
        d.PushClip(new RectangleF(gridBox.X + 2f, gridBox.Y + 2f, gridBox.Width - 4f - (maxScroll > 0 ? VtrTheme.ScrollBarW : 0f), gridBox.Height - 4f));
        string allowLbl = Loc.T("roles.allow");
        string denyLbl = Loc.T("roles.deny");
        for (int i = 0; i < channels.Length; i++)
        {
            int col = i % cols, row = i / cols;
            var tr = new RectangleF(gridBox.X + 8f + col * (tileW + 8f), gridBox.Y + 8f + row * 48f - scrollPx, tileW, 42f);
            if (d.IsVisible(tr))
            {
                string chId = channels[i];
                bool allowed = s.Switches.GetValueOrDefault("role-channel:" + chId);
                d.ToggleTile(tr, s.ChannelName(chId), allowed, "toggle", "role-channel:" + chId, onLabel: allowLbl, offLabel: denyLbl, fontSize: 12.5f);
            }
        }
        d.PopClip();
        if (maxScroll > 0f)
        {
            d.ScrollBar(new RectangleF(gridBox.Right - VtrTheme.ScrollBarW, gridBox.Y + 2f, VtrTheme.ScrollBarW, gridBox.Height - 4f),
                s.AdminChannelScrollPx, maxScroll, gridBox.Height / Math.Max(1f, totalH), "scroll-bar", "admin-channels");
        }

        float fy = rect.Bottom - 50f;
        d.TactileButton(new RectangleF(cx, fy, 88f, 38f), Loc.T("roles.save"), "save-role", "", VtrButtonStyle.Primary, enabled: s.RoleCanSave);
        d.TactileButton(new RectangleF(cx + 96f, fy, 88f, 38f), Loc.T("roles.delete"), "delete-role", "", VtrButtonStyle.Danger, enabled: !string.IsNullOrEmpty(s.SelectedRole));
    }

    private static void DrawRoleMembers(VtrDraw d, ShellState s, RectangleF rect)
    {
        d.Card(rect);
        var members = s.MembersInRole.ToArray();
        float cx = rect.X + 12f, cw = rect.Width - 24f;
        d.Text(Loc.F("roles.members_title", members.Length), new RectangleF(cx, rect.Y + 12f, cw, 28f), 14f, VtrTheme.TextMain, bold: true);
        d.Line(cx, rect.Y + 48f, rect.Right - 12f, rect.Y + 48f, VtrTheme.Border);

        var listArea = new RectangleF(rect.X, rect.Y + 52f, rect.Width, Math.Max(40f, rect.Height - 58f));
        float totalH = 10f + Math.Max(1, members.Length) * 48f;
        float maxScroll = Math.Max(0f, totalH - listArea.Height);
        s.ScrollMax["admin-members"] = maxScroll;
        s.AdminMemberScrollPx = Math.Clamp(s.AdminMemberScrollPx, 0f, maxScroll);
        d.RegisterScrollRegion(listArea, "admin-members", maxScroll);

        float itemW = listArea.Width - 20f - (maxScroll > 0 ? VtrTheme.ScrollBarW : 0f);
        d.PushClip(new RectangleF(listArea.X, listArea.Y, listArea.Width - (maxScroll > 0 ? VtrTheme.ScrollBarW : 0f), listArea.Height));
        if (members.Length == 0)
        {
            d.Text(Loc.T("roles.members_empty"), new RectangleF(listArea.X + 12f, listArea.Y + 14f, itemW, 24f), 12f, VtrTheme.TextDim);
        }
        else
        {
            float y = listArea.Y + 4f - s.AdminMemberScrollPx;
            string removeLbl = Loc.T("roles.remove_member");
            foreach (string uid in members)
            {
                var r = new RectangleF(listArea.X + 10f, y, itemW, 42f);
                if (d.IsVisible(r))
                {
                    d.BoxRounded(r, VtrTheme.RadiusSm, VtrTheme.BgCard, VtrTheme.Border, 1f);
                    d.Text(s.MemberLabel(uid), new RectangleF(r.X + 10f, r.Y, Math.Max(40f, r.Width - 70f), r.Height), 13f, VtrTheme.TextMain, bold: true);
                    d.TactileButton(new RectangleF(r.Right - 56f, r.Y + 6f, 48f, 30f), removeLbl, "remove-role-member-id", uid, VtrButtonStyle.Danger, fontSize: 11.5f);
                }
                y += 48f;
            }
        }
        d.PopClip();

        if (maxScroll > 0f)
        {
            d.ScrollBar(new RectangleF(listArea.Right - VtrTheme.ScrollBarW, listArea.Y, VtrTheme.ScrollBarW, listArea.Height),
                s.AdminMemberScrollPx, maxScroll, listArea.Height / Math.Max(1f, totalH), "scroll-bar", "admin-members");
        }
    }
}
