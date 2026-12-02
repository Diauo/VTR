using System.Drawing;

namespace VTR.UI;

/// <summary>
/// 管理员全宽三栏权限管理页（仅 Admin 可见）：
///   左栏 224px：角色列表 + 「+ 新建」按钮
///   中栏自适应：角色名 / 描述输入框 + is_admin 开关磁贴 + 可进入频道 2 列勾选网格 + 保存/删除按钮
///   右栏 252px：所属成员列表（每行显式「移除」按钮，零右键单点击移除）
/// </summary>
public static class VtrAdminPage
{
    public static void Draw(VtrDraw d, ShellState s, RectangleF ws)
    {
        float pad = 16f;
        float gap = 12f;
        float leftW = 224f;
        float rightW = 252f;
        float midW = Math.Max(260f, ws.Width - pad * 2f - leftW - rightW - gap * 2f);
        float colH = Math.Max(240f, ws.Height - pad * 2f);

        var leftRect = new RectangleF(ws.X + pad, ws.Y + pad, leftW, colH);
        var midRect = new RectangleF(leftRect.Right + gap, ws.Y + pad, midW, colH);
        var rightRect = new RectangleF(midRect.Right + gap, ws.Y + pad, rightW, colH);

        DrawRoleList(d, s, leftRect);
        DrawRoleEditor(d, s, midRect);
        DrawRoleMembers(d, s, rightRect);
    }

    private static void DrawRoleList(VtrDraw d, ShellState s, RectangleF rect)
    {
        d.Card(rect);
        float cx = rect.X + 12f, cw = rect.Width - 24f;
        d.Text("角色列表", new RectangleF(cx, rect.Y + 12f, cw - 66f, 28f), 14f, VtrTheme.TextMain, bold: true);
        d.TactileButton(new RectangleF(rect.Right - 12f - 62f, rect.Y + 11f, 62f, 30f), "+ 新建", "new-role", "", VtrButtonStyle.Primary, fontSize: 12f);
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

                float badgeW = isAdm ? 48f : 0f;
                d.Text(s.RoleLabel(roleId), new RectangleF(r.X + 12f, r.Y, Math.Max(40f, r.Width - 20f - badgeW), r.Height),
                    13f, active ? Color.White : VtrTheme.TextMain, bold: true);
                if (isAdm)
                    d.BadgeTag(r.Right - 52f, r.Y + 12f, "ADMIN", VtrTheme.TxAmber, VtrTheme.DarkInkAlt, height: 20f);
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
        string roleName = string.IsNullOrEmpty(s.SelectedRole) ? "未选择角色" : s.RoleLabel(s.SelectedRole);
        d.Text($"角色配置 · {roleName}", new RectangleF(cx, cy, cw, 24f), 14f, VtrTheme.TextMain, bold: true);
        d.Line(cx, cy + 32f, cx + cw, cy + 32f, VtrTheme.Border);
        cy += 42f;

        // 名称 + 描述双栏输入
        float halfW = (cw - 10f) * 0.5f;
        d.TextField(new RectangleF(cx, cy, halfW, 58f), "角色名称", "role-name", placeholder: "输入角色名");
        d.TextField(new RectangleF(cx + halfW + 10f, cy, halfW, 58f), "角色描述", "role-description", placeholder: "职责与权限说明");
        cy += 68f;

        // 管理员权限开关磁贴
        bool isAdmin = s.Switches.GetValueOrDefault("role-admin");
        d.ToggleTile(new RectangleF(cx, cy, cw, 48f), "管理员权限 (is_admin)", isAdmin, "toggle", "role-admin");
        cy += 58f;

        // 可进入频道勾选网格
        var channels = s.RealChannelIds.ToArray();
        d.Text($"可进入频道勾选（共 {channels.Length} 个）：", new RectangleF(cx, cy, cw, 20f), 12f, VtrTheme.TextSub, bold: true);
        cy += 24f;

        float footerH = 54f;
        var gridBox = new RectangleF(cx, cy, cw, Math.Max(80f, rect.Bottom - footerH - cy - 6f));
        d.BoxRounded(gridBox, VtrTheme.RadiusSm, VtrTheme.BgBase, VtrTheme.Border, 1f);

        int cols = gridBox.Width >= 340f ? 2 : 1;
        int rows = (channels.Length + cols - 1) / cols;
        float totalH = 12f + rows * 48f;
        float maxScroll = Math.Max(0f, totalH - gridBox.Height);
        s.ScrollMax["admin-channels"] = maxScroll;
        float scrollPx = Math.Clamp(s.RoleChannelScroll * 48f, 0f, maxScroll);
        d.RegisterScrollRegion(gridBox, "admin-channels", maxScroll);

        float innerW = gridBox.Width - 16f - (maxScroll > 0 ? VtrTheme.ScrollBarW : 0f);
        float tileW = (innerW - (cols - 1) * 8f) / cols;
        d.PushClip(new RectangleF(gridBox.X + 2f, gridBox.Y + 2f, gridBox.Width - 4f - (maxScroll > 0 ? VtrTheme.ScrollBarW : 0f), gridBox.Height - 4f));
        for (int i = 0; i < channels.Length; i++)
        {
            int col = i % cols, row = i / cols;
            var tr = new RectangleF(gridBox.X + 8f + col * (tileW + 8f), gridBox.Y + 8f + row * 48f - scrollPx, tileW, 42f);
            if (d.IsVisible(tr))
            {
                string chId = channels[i];
                bool allowed = s.Switches.GetValueOrDefault("role-channel:" + chId);
                d.ToggleTile(tr, s.ChannelName(chId), allowed, "toggle", "role-channel:" + chId, onLabel: "允许", offLabel: "禁止", fontSize: 12.5f);
            }
        }
        d.PopClip();

        // 底部保存 / 删除按钮
        float fy = rect.Bottom - 50f;
        if (!s.RoleCanSave)
            d.Text("请输入角色名后保存", new RectangleF(cx + 210f, fy, Math.Max(60f, cw - 210f), 38f), 12f, VtrTheme.DangerText, align: StringAlignment.Far);
        d.TactileButton(new RectangleF(cx, fy, 96f, 38f), "保存修改", "save-role", "", VtrButtonStyle.Primary, enabled: s.RoleCanSave);
        d.TactileButton(new RectangleF(cx + 104f, fy, 96f, 38f), "删除角色", "delete-role", "", VtrButtonStyle.Danger, enabled: !string.IsNullOrEmpty(s.SelectedRole));
    }

    private static void DrawRoleMembers(VtrDraw d, ShellState s, RectangleF rect)
    {
        d.Card(rect);
        var members = s.MembersInRole.ToArray();
        float cx = rect.X + 12f, cw = rect.Width - 24f;
        d.Text($"所属成员 ({members.Length})", new RectangleF(cx, rect.Y + 12f, cw, 28f), 14f, VtrTheme.TextMain, bold: true);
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
            d.Text("该角色下暂无成员", new RectangleF(listArea.X + 12f, listArea.Y + 14f, itemW, 24f), 12f, VtrTheme.TextDim);
        }
        else
        {
            float y = listArea.Y + 4f - s.AdminMemberScrollPx;
            foreach (string uid in members)
            {
                var r = new RectangleF(listArea.X + 10f, y, itemW, 42f);
                if (d.IsVisible(r))
                {
                    d.BoxRounded(r, VtrTheme.RadiusSm, VtrTheme.BgCard, VtrTheme.Border, 1f);
                    d.Text(s.MemberLabel(uid), new RectangleF(r.X + 10f, r.Y, Math.Max(40f, r.Width - 70f), r.Height), 13f, VtrTheme.TextMain, bold: true);
                    d.TactileButton(new RectangleF(r.Right - 56f, r.Y + 6f, 48f, 30f), "移除", "remove-role-member-id", uid, VtrButtonStyle.Danger, fontSize: 11.5f);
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
