using System.Drawing;
using VTR.Localization;

namespace VTR.UI;

/// <summary>
/// 全套暗色模态弹窗与断线重连遮罩：
///   login（含记住登录与自动登录开关）/ callsign / account / edit / channel-delete /
///   roles-delete / confirm / upload / error / disconnect。
/// </summary>
public static class VtrModalRenderer
{
    public static void Draw(VtrDraw d, ShellState s)
    {
        d.Hits.Clear();
        d.ScrollRegions.Clear();
        d.FillRect(new RectangleF(0, 0, d.Width, d.Height), VtrTheme.ModalMask);

        string activeModal = s.Live?.Reconnecting == true ? "disconnect" : s.Modal;

        float mw = activeModal switch
        {
            "edit" => Math.Min(760f, d.Width - 48f),
            "login" => Math.Min(480f, d.Width - 48f),
            "account" => Math.Min(460f, d.Width - 48f),
            _ => Math.Min(440f, d.Width - 48f),
        };
        float mh = activeModal switch
        {
            "edit" => 516f,
            "login" => 532f,
            "account" => 472f,
            "callsign" => 252f,
            "upload" => 282f,
            "channel-delete" => 244f,
            "roles-delete" => 228f,
            "confirm" => 232f,
            "error" => 244f,
            _ => 224f,
        };
        mh = Math.Min(mh, d.Height - 64f);

        float boxY = Math.Max(VtrTheme.TopBarH + 8f, (d.Height - mh) * 0.5f);
        var box = new RectangleF((d.Width - mw) * 0.5f, boxY, mw, mh);
        d.BoxRounded(box, VtrTheme.RadiusMd, VtrTheme.BgPanel, VtrTheme.BorderStrong, 1.5f);

        var hdr = new RectangleF(box.X, box.Y, box.Width, 48f);
        d.Line(hdr.X + 16f, hdr.Bottom, hdr.Right - 16f, hdr.Bottom, VtrTheme.Border);
        string title = activeModal switch
        {
            "login" => Loc.T("modal.login.title"),
            "callsign" => Loc.T("modal.callsign.title"),
            "account" => Loc.T("modal.account.title"),
            "edit" => string.IsNullOrEmpty(s.EditingChannel) ? Loc.T("modal.edit.title_new") : Loc.T("modal.edit.title_edit"),
            "channel-delete" => Loc.T("modal.del_ch.title"),
            "roles-delete" => Loc.T("modal.del_role.title"),
            "confirm" => Loc.T("modal.confirm.title"),
            "upload" => Loc.T("modal.upload.title"),
            "error" => Loc.T("modal.error.title"),
            _ => Loc.T("modal.disconnect.title"),
        };
        d.Text(title, new RectangleF(hdr.X + 18f, hdr.Y, hdr.Width - 64f, hdr.Height), 15f, VtrTheme.TextMain, bold: true);

        bool canClose = activeModal is not "disconnect" && !(activeModal == "login" && s.Live?.Session == null);
        if (canClose)
            d.TactileButton(new RectangleF(hdr.Right - 42f, hdr.Y + 9f, 30f, 30f), "✕", "close", "", VtrButtonStyle.Subtle, fontSize: 12f);

        var body = new RectangleF(box.X + 18f, hdr.Bottom + 14f, box.Width - 36f, Math.Max(80f, box.Bottom - hdr.Bottom - 28f));

        switch (activeModal)
        {
            case "login": DrawLogin(d, s, body); break;
            case "callsign": DrawCallsign(d, s, body); break;
            case "account": DrawAccount(d, s, body); break;
            case "edit": DrawEditChannel(d, s, body); break;
            case "channel-delete": DrawChannelDelete(d, s, body); break;
            case "roles-delete": DrawRoleDelete(d, s, body); break;
            case "confirm": DrawPunishConfirm(d, s, body); break;
            case "upload": DrawUpload(d, s, body); break;
            case "error": DrawError(d, s, body); break;
            default: DrawDisconnect(d, s, body); break;
        }
    }

    private static void DrawLogin(VtrDraw d, ShellState s, RectangleF b)
    {
        float y = b.Y;
        d.TextField(new RectangleF(b.X, y, b.Width, 58f), Loc.T("modal.login.address"), "address", placeholder: "http://127.0.0.1:49061");
        y += 66f;
        d.TextField(new RectangleF(b.X, y, b.Width, 58f), Loc.T("modal.login.callsign"), "callsign", placeholder: Loc.T("modal.login.callsign_ph"));
        y += 68f;

        d.Text(Loc.T("modal.login.auth"), new RectangleF(b.X, y, b.Width, 18f), 12f, VtrTheme.TextSub, bold: true);
        y += 22f;
        string auth = s.Choices.GetValueOrDefault("auth", "匿名");
        d.SegmentedGroup(new RectangleF(b.X, y, b.Width, 38f),
        [
            new(Loc.T("modal.login.auth_anon"), "radio", "auth|匿名", auth == "匿名"),
            new(Loc.T("modal.login.auth_token"), "radio", "auth|令牌", auth == "令牌"),
            new(Loc.T("modal.login.auth_account"), "radio", "auth|账号", auth == "账号"),
        ], fontSize: 12.5f, mono: false);
        y += 48f;

        if (auth == "账号")
        {
            float half = (b.Width - 10f) * 0.5f;
            d.TextField(new RectangleF(b.X, y, half, 58f), Loc.T("modal.login.username"), "username");
            d.TextField(new RectangleF(b.X + half + 10f, y, half, 58f), Loc.T("modal.login.password"), "password", secret: true);
        }
        else if (auth == "令牌")
        {
            d.TextField(new RectangleF(b.X, y, b.Width, 58f), Loc.T("modal.login.token"), "token", secret: true, placeholder: Loc.T("modal.login.token_ph"));
        }
        else
        {
            var note = new RectangleF(b.X, y, b.Width, 52f);
            d.BoxRounded(note, VtrTheme.RadiusSm, VtrTheme.BgInput, VtrTheme.Border, 1f);
            d.Text(Loc.T("modal.login.anon_note"),
                new RectangleF(note.X + 12f, note.Y + 8f, note.Width - 24f, note.Height - 14f), 12f, VtrTheme.TextSub, wrap: true);
        }
        y += 66f;

        // 记住登录 + 自动登录 并排开关
        float optW = (b.Width - 10f) * 0.5f;
        d.ToggleTile(new RectangleF(b.X, y, optW, 42f), Loc.T("modal.login.remember"), s.Switches.GetValueOrDefault("remember", true), "toggle", "remember", fontSize: 12.5f);
        d.ToggleTile(new RectangleF(b.X + optW + 10f, y, optW, 42f), Loc.T("modal.login.auto_login"), s.Switches.GetValueOrDefault("auto", false), "toggle", "auto", fontSize: 12.5f);
        y += 50f;

        if (!string.IsNullOrEmpty(s.ErrorText))
        {
            var errBox = new RectangleF(b.X, y, b.Width, 36f);
            d.BoxRounded(errBox, VtrTheme.RadiusSm, VtrTheme.DangerSoft, VtrTheme.DangerBorder, 1f);
            d.Text(s.ErrorText, new RectangleF(errBox.X + 10f, errBox.Y, errBox.Width - 72f, errBox.Height), 12f, VtrTheme.DangerText);
            d.TactileButton(new RectangleF(errBox.Right - 62f, errBox.Y + 4f, 56f, 28f), Loc.T("modal.login.err_detail"), "modal", "error", VtrButtonStyle.Subtle, fontSize: 11.5f);
        }

        float fy = b.Bottom - 40f;
        d.TactileButton(new RectangleF(b.X, fy, 86f, 40f), Loc.T("modal.login.test"), "test", "", VtrButtonStyle.Default);
        bool busy = s.Live?.Busy == true;
        bool canConnect = s.Live == null || (!busy && !s.Live.Connected);
        d.TactileButton(new RectangleF(b.Right - 108f, fy, 108f, 40f),
            busy ? Loc.T("modal.login.connecting") : Loc.T("modal.login.connect"), "connect", "", VtrButtonStyle.Primary, enabled: canConnect);
    }

    private static void DrawCallsign(VtrDraw d, ShellState s, RectangleF b)
    {
        float y = b.Y;
        d.TextField(new RectangleF(b.X, y, b.Width, 58f), Loc.T("modal.callsign.label"), "callsign", placeholder: Loc.T("modal.login.callsign_ph"));
        y += 68f;
        d.Text(Loc.T("modal.callsign.hint"), new RectangleF(b.X, y, b.Width, 24f), 12f, VtrTheme.TextSub);
        if (!string.IsNullOrEmpty(s.ErrorText))
            d.Text(s.ErrorText, new RectangleF(b.X, y + 26f, b.Width, 22f), 12f, VtrTheme.DangerText);

        float fy = b.Bottom - 40f;
        d.TactileButton(new RectangleF(b.Right - 188f, fy, 88f, 40f), Loc.T("modal.callsign.save"), "save-callsign", "", VtrButtonStyle.Primary);
        d.TactileButton(new RectangleF(b.Right - 92f, fy, 92f, 40f), Loc.T("common.cancel"), "close", "", VtrButtonStyle.Default);
    }

    private static void DrawAccount(VtrDraw d, ShellState s, RectangleF b)
    {
        bool permanent = s.Live?.Session?.User?.Kind == "permanent";
        float y = b.Y;

        var info = new RectangleF(b.X, y, b.Width, 56f);
        d.BoxRounded(info, VtrTheme.RadiusSm, VtrTheme.BgInput, VtrTheme.Border, 1f);
        string serverUrl = s.Fields.GetValueOrDefault("address", "—");
        string callsign = s.Live?.Session?.Callsign ?? s.Fields.GetValueOrDefault("callsign", "—");
        d.Text(serverUrl, new RectangleF(info.X + 12f, info.Y + 8f, info.Width - 24f, 18f), 12f, VtrTheme.TextSub, mono: true);
        d.Text($"{(permanent ? Loc.T("modal.account.perm_badge") : Loc.T("modal.account.temp_badge"))}  ·  {callsign}",
            new RectangleF(info.X + 12f, info.Y + 30f, info.Width - 24f, 18f), 12f, permanent ? VtrTheme.RxGreen : VtrTheme.TxAmber, bold: true);
        y += 66f;

        if (!permanent)
        {
            d.Text(Loc.T("modal.account.promote_title"), new RectangleF(b.X, y, b.Width, 20f), 12f, VtrTheme.TextSub);
            y += 28f;
            d.TextField(new RectangleF(b.X, y, b.Width, 58f), Loc.T("modal.account.new_user"), "username"); y += 66f;
            d.TextField(new RectangleF(b.X, y, b.Width, 58f), Loc.T("modal.account.set_pw"), "password", secret: true); y += 66f;
            d.TextField(new RectangleF(b.X, y, b.Width, 58f), Loc.T("modal.account.confirm_pw"), "password2", secret: true); y += 66f;
        }
        else
        {
            d.Text(Loc.T("modal.account.chpw_title"), new RectangleF(b.X, y, b.Width, 20f), 12f, VtrTheme.TextSub);
            y += 28f;
            d.TextField(new RectangleF(b.X, y, b.Width, 58f), Loc.T("modal.account.old_pw"), "old_password", secret: true); y += 66f;
            d.TextField(new RectangleF(b.X, y, b.Width, 58f), Loc.T("modal.account.new_pw"), "new_password", secret: true); y += 66f;
            d.TextField(new RectangleF(b.X, y, b.Width, 58f), Loc.T("modal.account.confirm_pw"), "new_password2", secret: true); y += 66f;
        }

        if (!string.IsNullOrEmpty(s.ErrorText))
            d.Text(s.ErrorText, new RectangleF(b.X, y, b.Width, 22f), 12f, VtrTheme.DangerText);

        float fy = b.Bottom - 40f;
        d.TactileButton(new RectangleF(b.X, fy, 96f, 40f), Loc.T("modal.account.logout"), "logout", "", VtrButtonStyle.Danger);
        d.TactileButton(new RectangleF(b.Right - 196f, fy, 96f, 40f),
            permanent ? Loc.T("modal.account.chpw_btn") : Loc.T("modal.account.promote_btn"),
            permanent ? "change-password" : "promote", "", VtrButtonStyle.Primary);
        d.TactileButton(new RectangleF(b.Right - 92f, fy, 92f, 40f), Loc.T("common.close"), "close", "", VtrButtonStyle.Default);
    }

    private static void DrawEditChannel(VtrDraw d, ShellState s, RectangleF b)
    {
        float leftW = b.Width * 0.54f;
        float rightX = b.X + leftW + 14f;
        float rightW = b.Width - leftW - 14f;
        float y = b.Y;

        d.TextField(new RectangleF(b.X, y, leftW, 58f), Loc.T("modal.edit.name"), "channel-name");
        y += 68f;

        d.Text(Loc.T("modal.edit.kind"), new RectangleF(b.X, y, leftW, 18f), 12f, VtrTheme.TextSub, bold: true);
        y += 22f;
        string kind = s.Choices.GetValueOrDefault("kind", "voice");
        d.SegmentedGroup(new RectangleF(b.X, y, leftW, 38f),
        [
            new(Loc.T("modal.edit.kind_voice"), "radio", "kind|voice", kind == "voice"),
            new(Loc.T("modal.edit.kind_bcast"), "radio", "kind|broadcast", kind == "broadcast"),
        ], fontSize: 12f, mono: false);
        y += 50f;

        d.TextField(new RectangleF(b.X, y, leftW, 58f), Loc.T("modal.edit.desc"), "description");
        y += 68f;
        d.TextField(new RectangleF(b.X, y, leftW, 58f), Loc.T("modal.edit.capacity"), "capacity", placeholder: "80");

        float ry = b.Y;
        var rolesPanel = new RectangleF(rightX, ry, rightW, 176f);
        d.BoxRounded(rolesPanel, VtrTheme.RadiusSm, VtrTheme.BgBase, VtrTheme.Border, 1f);
        d.Text(Loc.T("modal.edit.roles"), new RectangleF(rolesPanel.X + 10f, rolesPanel.Y + 8f, rolesPanel.Width - 20f, 18f), 11.5f, VtrTheme.TextSub, bold: true);
        var roles = s.CatalogRoles.ToArray();
        string allowLbl = Loc.T("roles.allow");
        var rolesList = new RectangleF(rolesPanel.X + 2f, rolesPanel.Y + 30f, rolesPanel.Width - 4f, rolesPanel.Height - 34f);
        float rolesTotalH = 4f + roles.Length * 34f;
        float rolesMaxScroll = Math.Max(0f, rolesTotalH - rolesList.Height);
        s.ScrollMax["edit-roles"] = rolesMaxScroll;
        s.EditRolesScrollPx = Math.Clamp(s.EditRolesScrollPx, 0f, rolesMaxScroll);
        d.RegisterScrollRegion(rolesList, "edit-roles", rolesMaxScroll);
        float roleSbW = rolesMaxScroll > 0f ? VtrTheme.ScrollBarW : 0f;
        var rolesClip = new RectangleF(rolesList.X, rolesList.Y, rolesList.Width - roleSbW, rolesList.Height);
        d.PushClip(rolesClip);
        if (roles.Length == 0)
        {
            d.Text(Loc.T("modal.edit.no_roles"), new RectangleF(rolesList.X + 8f, rolesList.Y + 6f, rolesClip.Width - 16f, 20f), 12f, VtrTheme.TextDim);
        }
        else
        {
            for (int i = 0; i < roles.Length; i++)
            {
                var r = new RectangleF(rolesList.X + 6f, rolesList.Y + 2f + i * 34f - s.EditRolesScrollPx, rolesClip.Width - 12f, 30f);
                if (!d.IsVisible(r)) continue;
                bool on = s.EditRoles.Contains(roles[i]);
                d.ToggleTile(r, s.RoleLabel(roles[i]), on, "bind-role", roles[i], onLabel: allowLbl, offLabel: "-", fontSize: 12f);
            }
        }
        d.PopClip();
        if (rolesMaxScroll > 0f)
        {
            d.ScrollBar(new RectangleF(rolesList.Right - VtrTheme.ScrollBarW, rolesList.Y, VtrTheme.ScrollBarW, rolesList.Height),
                s.EditRolesScrollPx, rolesMaxScroll, rolesList.Height / Math.Max(1f, rolesTotalH), "scroll-bar", "edit-roles");
        }

        ry += 186f;
        var bcastPanel = new RectangleF(rightX, ry, rightW, 176f);
        d.BoxRounded(bcastPanel, VtrTheme.RadiusSm, VtrTheme.BgBase, VtrTheme.Border, 1f);
        d.Text(kind == "voice" ? Loc.T("modal.edit.bindings") : Loc.T("modal.edit.bcast_no_bind"),
            new RectangleF(bcastPanel.X + 10f, bcastPanel.Y + 8f, bcastPanel.Width - 20f, 18f), 11.5f, VtrTheme.TextSub, bold: true);
        if (kind == "voice")
        {
            var bcasts = (s.Live?.Channels ?? []).Where(c => c.Kind == "broadcast").ToArray();
            string bindOn = Loc.T("modal.edit.bind_on");
            var bcastsList = new RectangleF(bcastPanel.X + 2f, bcastPanel.Y + 30f, bcastPanel.Width - 4f, bcastPanel.Height - 34f);
            float bcastsTotalH = 4f + bcasts.Length * 34f;
            float bcastsMaxScroll = Math.Max(0f, bcastsTotalH - bcastsList.Height);
            s.ScrollMax["edit-bcasts"] = bcastsMaxScroll;
            s.EditBcastsScrollPx = Math.Clamp(s.EditBcastsScrollPx, 0f, bcastsMaxScroll);
            d.RegisterScrollRegion(bcastsList, "edit-bcasts", bcastsMaxScroll);
            float bcastSbW = bcastsMaxScroll > 0f ? VtrTheme.ScrollBarW : 0f;
            var bcastsClip = new RectangleF(bcastsList.X, bcastsList.Y, bcastsList.Width - bcastSbW, bcastsList.Height);
            d.PushClip(bcastsClip);
            if (bcasts.Length == 0)
            {
                d.Text(Loc.T("modal.edit.no_bcast"), new RectangleF(bcastsList.X + 8f, bcastsList.Y + 6f, bcastsClip.Width - 16f, 20f), 12f, VtrTheme.TextDim);
            }
            else
            {
                for (int i = 0; i < bcasts.Length; i++)
                {
                    var r = new RectangleF(bcastsList.X + 6f, bcastsList.Y + 2f + i * 34f - s.EditBcastsScrollPx, bcastsClip.Width - 12f, 30f);
                    if (!d.IsVisible(r)) continue;
                    bool on = s.EditBindings.Contains(bcasts[i].Id);
                    d.ToggleTile(r, bcasts[i].Name, on, "bind-broadcast", bcasts[i].Id, onLabel: bindOn, offLabel: "-", fontSize: 12f);
                }
            }
            d.PopClip();
            if (bcastsMaxScroll > 0f)
            {
                d.ScrollBar(new RectangleF(bcastsList.Right - VtrTheme.ScrollBarW, bcastsList.Y, VtrTheme.ScrollBarW, bcastsList.Height),
                    s.EditBcastsScrollPx, bcastsMaxScroll, bcastsList.Height / Math.Max(1f, bcastsTotalH), "scroll-bar", "edit-bcasts");
            }
        }

        float fy = b.Bottom - 40f;
        string summary = (s.EditRoles.Count == 0 ? Loc.T("modal.edit.summary_public") : Loc.F("modal.edit.summary_roles", s.EditRoles.Count))
            + "  ·  " + (kind == "voice"
                ? (s.EditBindings.Count == 0 ? Loc.T("modal.edit.summary_nobind") : Loc.F("modal.edit.summary_binds", s.EditBindings.Count))
                : Loc.T("modal.edit.kind_bcast"));
        d.Text(summary, new RectangleF(b.X, fy, b.Width - 200f, 40f), 12f, VtrTheme.TextSub);
        d.TactileButton(new RectangleF(b.Right - 188f, fy, 88f, 40f), Loc.T("modal.edit.save"), "save-channel", "", VtrButtonStyle.Primary, enabled: s.EditorCanSave);
        d.TactileButton(new RectangleF(b.Right - 92f, fy, 92f, 40f), Loc.T("common.cancel"), "close", "", VtrButtonStyle.Default);
    }

    private static void DrawChannelDelete(VtrDraw d, ShellState s, RectangleF b)
    {
        bool isBcast = s.Live?.Channels.FirstOrDefault(c => c.Id == s.PendingDeleteChannel)?.Kind == "broadcast"
            || (s.Live == null && s.PendingDeleteChannel == "全体广播");
        d.Text(Loc.F("modal.del_ch.msg", s.ChannelName(s.PendingDeleteChannel)), new RectangleF(b.X, b.Y + 6f, b.Width, 26f), 14f, VtrTheme.TextMain, bold: true);
        d.Text(isBcast ? Loc.T("modal.del_ch.warn_bcast") : Loc.T("modal.del_ch.warn_voice"),
            new RectangleF(b.X, b.Y + 40f, b.Width, 56f), 12.5f, isBcast ? VtrTheme.DangerText : VtrTheme.TextSub, wrap: true);

        float fy = b.Bottom - 40f;
        d.TactileButton(new RectangleF(b.Right - 188f, fy, 88f, 40f), Loc.T("modal.del_ch.confirm"), "confirm-delete-channel", "", VtrButtonStyle.Danger);
        d.TactileButton(new RectangleF(b.Right - 92f, fy, 92f, 40f), Loc.T("common.cancel"), "close", "", VtrButtonStyle.Default);
    }

    private static void DrawRoleDelete(VtrDraw d, ShellState s, RectangleF b)
    {
        if (s.Live == null && s.LastAdminRole(s.PendingDeleteRole))
        {
            d.Text(Loc.T("modal.del_role.last_admin"), new RectangleF(b.X, b.Y + 14f, b.Width, 48f), 13f, VtrTheme.DangerText, wrap: true);
            d.TactileButton(new RectangleF(b.Right - 92f, b.Bottom - 40f, 92f, 40f), Loc.T("common.ok"), "close", "", VtrButtonStyle.Primary);
            return;
        }
        int cnt = s.Live?.Roles.FirstOrDefault(r => r.Id == s.PendingDeleteRole)?.Members.Length
            ?? s.MemberRoles.Values.Count(roles => roles.Contains(s.PendingDeleteRole));
        d.Text(Loc.F("modal.del_role.msg", cnt), new RectangleF(b.X, b.Y + 10f, b.Width, 56f), 13f, VtrTheme.TextSub, wrap: true);

        float fy = b.Bottom - 40f;
        d.TactileButton(new RectangleF(b.Right - 188f, fy, 88f, 40f), Loc.T("modal.del_role.confirm"), "confirm-delete-role", "", VtrButtonStyle.Danger);
        d.TactileButton(new RectangleF(b.Right - 92f, fy, 92f, 40f), Loc.T("common.cancel"), "close", "", VtrButtonStyle.Default);
    }

    private static void DrawPunishConfirm(VtrDraw d, ShellState s, RectangleF b)
    {
        d.Text(Loc.F("modal.confirm.msg", s.Member, s.Punishment), new RectangleF(b.X, b.Y + 8f, b.Width, 26f), 14f, VtrTheme.TextMain, bold: true);
        d.Text(Loc.T("modal.confirm.hint"), new RectangleF(b.X, b.Y + 42f, b.Width, 38f), 12.5f, VtrTheme.DangerText, wrap: true);
        float fy = b.Bottom - 40f;
        d.TactileButton(new RectangleF(b.Right - 188f, fy, 88f, 40f), Loc.T("modal.confirm.ok"), "close", "", VtrButtonStyle.Danger);
        d.TactileButton(new RectangleF(b.Right - 92f, fy, 92f, 40f), Loc.T("common.cancel"), "close", "", VtrButtonStyle.Default);
    }

    private static void DrawUpload(VtrDraw d, ShellState s, RectangleF b)
    {
        d.TextField(new RectangleF(b.X, b.Y, b.Width, 58f), Loc.T("modal.upload.file"), "file", readOnly: true);
        float pct = s.Live == null ? s.Sliders.GetValueOrDefault("upload", 45f) / 100f : s.BgmUploadPercent / 100f;
        var trk = new RectangleF(b.X, b.Y + 82f, b.Width, 10f);
        d.BoxRounded(trk, 5f, VtrTheme.BgInput, VtrTheme.BorderStrong, 1f);
        d.FillRounded(new RectangleF(trk.X, trk.Y, Math.Max(8f, trk.Width * Math.Clamp(pct, 0f, 1f)), 10f), 5f, VtrTheme.Accent);
        d.Text(Loc.F("modal.upload.progress", MathF.Round(pct * 100f)), new RectangleF(b.X, b.Y + 100f, b.Width, 22f), 12f, VtrTheme.TextSub, mono: true);

        float fy = b.Bottom - 40f;
        d.TactileButton(new RectangleF(b.X, fy, 104f, 40f), Loc.T("modal.upload.start"), "upload", "", VtrButtonStyle.Primary);
        d.TactileButton(new RectangleF(b.Right - 92f, fy, 92f, 40f), Loc.T("common.close"), "close", "", VtrButtonStyle.Default);
    }

    private static void DrawError(VtrDraw d, ShellState s, RectangleF b)
    {
        var box = new RectangleF(b.X, b.Y + 4f, b.Width, 100f);
        d.BoxRounded(box, VtrTheme.RadiusSm, VtrTheme.BgInput, VtrTheme.DangerBorder, 1f);
        string msg = string.IsNullOrEmpty(s.ErrorText) ? "—" : s.ErrorText;
        d.Text(msg, new RectangleF(box.X + 12f, box.Y + 10f, box.Width - 24f, box.Height - 20f), 12.5f, VtrTheme.DangerText, mono: true, wrap: true);

        float fy = b.Bottom - 40f;
        d.TactileButton(new RectangleF(b.Right - 188f, fy, 88f, 40f), Loc.T("modal.error.copy"), "click", "copy", VtrButtonStyle.Default);
        d.TactileButton(new RectangleF(b.Right - 92f, fy, 92f, 40f), Loc.T("common.close"), "close", "", VtrButtonStyle.Primary);
    }

    private static void DrawDisconnect(VtrDraw d, ShellState s, RectangleF b)
    {
        bool reconnecting = s.Live?.Reconnecting == true;
        d.Text(reconnecting ? Loc.T("top.conn.reconnecting") : Loc.T("modal.disconnect.title"),
            new RectangleF(b.X, b.Y + 8f, b.Width, 26f), 14f, reconnecting ? VtrTheme.TxAmber : VtrTheme.TextMain, bold: true);
        d.Text(reconnecting
                ? (s.BgmOffline ? Loc.T("modal.disconnect.msg_bgm") : Loc.T("modal.disconnect.msg"))
                : Loc.T("modal.disconnect.msg_idle"),
            new RectangleF(b.X, b.Y + 40f, b.Width, 54f), 12.5f, VtrTheme.TextSub, wrap: true);

        float fy = b.Bottom - 40f;
        d.TactileButton(new RectangleF(b.Right - 196f, fy, 92f, 40f), Loc.T("modal.disconnect.retry"), "reconnect", "", VtrButtonStyle.Primary, enabled: !reconnecting);
        d.TactileButton(new RectangleF(b.Right - 96f, fy, 96f, 40f), Loc.T("modal.account.logout"), "logout", "", VtrButtonStyle.Danger);
    }
}
