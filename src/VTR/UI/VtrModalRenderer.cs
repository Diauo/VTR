using System.Drawing;

namespace VTR.UI;

/// <summary>
/// 全套暗色科技风弹窗与断线自动重连全屏遮罩：
///   login / callsign / account / edit (含角色与广播源绑定) / channel-delete /
///   roles-delete / confirm / upload / error / disconnect (重连遮罩)。
/// </summary>
public static class VtrModalRenderer
{
    public static void Draw(VtrDraw d, ShellState s)
    {
        // 模态弹窗清空底层命中区，防止点击穿透
        d.Hits.Clear();
        d.ScrollRegions.Clear();
        d.FillRect(new RectangleF(0, 0, d.Width, d.Height), VtrTheme.ModalMask);

        string activeModal = s.Live?.Reconnecting == true ? "disconnect" : s.Modal;
        bool isEdit = activeModal == "edit";

        float mw = activeModal switch
        {
            "edit" => Math.Min(760f, d.Width - 48f),
            "login" => Math.Min(500f, d.Width - 48f),
            "account" => Math.Min(480f, d.Width - 48f),
            _ => Math.Min(460f, d.Width - 48f),
        };
        float mh = activeModal switch
        {
            "edit" => 520f,
            "login" => 490f,
            "account" => 476f,
            "callsign" => 260f,
            "upload" => 290f,
            "channel-delete" => 256f,
            "roles-delete" => 232f,
            "confirm" => 240f,
            "error" => 248f,
            _ => 228f,
        };
        mh = Math.Min(mh, d.Height - 40f);

        var box = new RectangleF((d.Width - mw) * 0.5f, (d.Height - mh) * 0.5f, mw, mh);
        d.BoxRounded(box, VtrTheme.RadiusMd, VtrTheme.BgPanel, VtrTheme.BorderStrong, 1.5f);

        string title = activeModal switch
        {
            "login" => "连接至 VTR 服务器",
            "callsign" => "首次设置战术呼号",
            "account" => "账号与连接管理",
            "edit" => string.IsNullOrEmpty(s.EditingChannel) ? "新建战术频道" : "编辑战术频道",
            "channel-delete" => "确认删除频道",
            "roles-delete" => "确认删除角色",
            "confirm" => "处罚确认",
            "upload" => "BGM 音频上传",
            "error" => "连接错误详情",
            "disconnect" => s.Live?.Reconnecting == true ? "连接中断 · 正在自动重连" : "连接状态管理",
            _ => "提示",
        };

        // 标题栏
        d.Text(title, new RectangleF(box.X + 18f, box.Y + 14f, box.Width - 76f, 28f), 15.5f, VtrTheme.TextMain, bold: true);
        bool canClose = s.Live?.Reconnecting != true && !(activeModal == "login" && s.Live != null && s.Live.Session == null);
        if (canClose)
            d.TactileButton(new RectangleF(box.Right - 48f, box.Y + 12f, 34f, 30f), "✕", "close", "", VtrButtonStyle.Subtle, fontSize: 12.5f);
        d.Line(box.X + 16f, box.Y + 52f, box.Right - 16f, box.Y + 52f, VtrTheme.Border);

        var body = new RectangleF(box.X + 18f, box.Y + 64f, box.Width - 36f, box.Height - 80f);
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
        d.TextField(new RectangleF(b.X, y, b.Width, 60f), "服务器控制地址", "address", placeholder: "http://127.0.0.1:49061");
        y += 70f;
        d.TextField(new RectangleF(b.X, y, b.Width, 60f), "战术呼号 (2–16 字符)", "callsign", placeholder: "例如：指挥官 / Viper-1");
        y += 72f;

        d.Text("身份验证方式", new RectangleF(b.X, y, b.Width, 18f), 12f, VtrTheme.TextSub, bold: true);
        y += 22f;
        string auth = s.Choices.GetValueOrDefault("auth", "匿名");
        d.SegmentedGroup(new RectangleF(b.X, y, b.Width, 38f),
        [
            new("匿名（临时号）", "radio", "auth|匿名", auth == "匿名"),
            new("固定令牌", "radio", "auth|令牌", auth == "令牌"),
            new("账号密码", "radio", "auth|账号", auth == "账号"),
        ], fontSize: 12.5f, mono: false);
        y += 50f;

        if (auth == "账号")
        {
            float half = (b.Width - 10f) * 0.5f;
            d.TextField(new RectangleF(b.X, y, half, 60f), "账号", "username", placeholder: "用户名");
            d.TextField(new RectangleF(b.X + half + 10f, y, half, 60f), "密码", "password", secret: true, placeholder: "密码");
        }
        else if (auth == "令牌")
        {
            d.TextField(new RectangleF(b.X, y, b.Width, 60f), "访问令牌 (Token)", "token", secret: true, placeholder: "粘贴服务器颁发的 Token");
        }
        else
        {
            var note = new RectangleF(b.X, y, b.Width, 56f);
            d.BoxRounded(note, VtrTheme.RadiusSm, VtrTheme.BgInput, VtrTheme.Border, 1f);
            d.Text("匿名登录将基于本机指纹自动创建 30 天滚动临时账号，后续可随时在「账号管理」一键转正。",
                new RectangleF(note.X + 12f, note.Y + 10f, note.Width - 24f, note.Height - 16f), 12f, VtrTheme.TextSub, wrap: true);
        }
        y += 72f;

        if (!string.IsNullOrEmpty(s.ErrorText))
        {
            var errBox = new RectangleF(b.X, y, b.Width, 38f);
            d.BoxRounded(errBox, VtrTheme.RadiusSm, VtrTheme.DangerSoft, VtrTheme.DangerBorder, 1f);
            d.Text(s.ErrorText, new RectangleF(errBox.X + 10f, errBox.Y, errBox.Width - 96f, errBox.Height), 12f, VtrTheme.DangerText);
            d.TactileButton(new RectangleF(errBox.Right - 84f, errBox.Y + 4f, 78f, 30f), "错误详情", "modal", "error", VtrButtonStyle.Subtle, fontSize: 11.5f);
        }

        float fy = b.Bottom - 40f;
        d.TactileButton(new RectangleF(b.X, fy, 112f, 40f), "连接测试", "test", "", VtrButtonStyle.Default);
        bool canConnect = s.Live == null || (!s.Live.Busy && !s.Live.Connected);
        d.TactileButton(new RectangleF(b.Right - 118f, fy, 118f, 40f), "连接上线", "connect", "", VtrButtonStyle.Primary, enabled: canConnect);
    }

    private static void DrawCallsign(VtrDraw d, ShellState s, RectangleF b)
    {
        float y = b.Y;
        d.TextField(new RectangleF(b.X, y, b.Width, 60f), "战术呼号", "callsign", placeholder: "输入 2–16 个字符的呼号");
        y += 70f;
        d.Text("支持中文、符号与空格（长度 2–16）；重名将由服务端自动区分。", new RectangleF(b.X, y, b.Width, 24f), 12f, VtrTheme.TextSub);
        if (!string.IsNullOrEmpty(s.ErrorText))
            d.Text(s.ErrorText, new RectangleF(b.X, y + 28f, b.Width, 22f), 12f, VtrTheme.DangerText);

        float fy = b.Bottom - 40f;
        d.TactileButton(new RectangleF(b.Right - 196f, fy, 92f, 40f), "保存", "save-callsign", "", VtrButtonStyle.Primary);
        d.TactileButton(new RectangleF(b.Right - 96f, fy, 96f, 40f), "取消", "close", "", VtrButtonStyle.Default);
    }

    private static void DrawAccount(VtrDraw d, ShellState s, RectangleF b)
    {
        bool permanent = s.Live?.Session?.User?.Kind == "permanent";
        float y = b.Y;

        var info = new RectangleF(b.X, y, b.Width, 56f);
        d.BoxRounded(info, VtrTheme.RadiusSm, VtrTheme.BgInput, VtrTheme.Border, 1f);
        string serverUrl = s.Fields.GetValueOrDefault("address", "—");
        string callsign = s.Live?.Session?.Callsign ?? s.Fields.GetValueOrDefault("callsign", "—");
        d.Text("服务器: " + serverUrl, new RectangleF(info.X + 12f, info.Y + 8f, info.Width - 24f, 18f), 12f, VtrTheme.TextSub, mono: true);
        d.Text($"账号状态: {(permanent ? "永久账号" : "30 天临时账号")}  ·  呼号: {callsign}",
            new RectangleF(info.X + 12f, info.Y + 30f, info.Width - 24f, 18f), 12f, permanent ? VtrTheme.RxGreen : VtrTheme.TxAmber, bold: true);
        y += 66f;

        if (!permanent)
        {
            d.Text("绑定用户名与密码即可一键转正，保留当前账号 ID 与全部角色。", new RectangleF(b.X, y, b.Width, 20f), 12f, VtrTheme.TextSub);
            y += 28f;
            d.TextField(new RectangleF(b.X, y, b.Width, 58f), "用户名 (2–16 字符)", "username"); y += 66f;
            d.TextField(new RectangleF(b.X, y, b.Width, 58f), "密码 (至少 6 位)", "password", secret: true); y += 66f;
            d.TextField(new RectangleF(b.X, y, b.Width, 58f), "确认密码", "password2", secret: true); y += 66f;
        }
        else
        {
            d.Text("修改密码：旧密码立即失效，已登录的设备不受影响。", new RectangleF(b.X, y, b.Width, 20f), 12f, VtrTheme.TextSub);
            y += 28f;
            d.TextField(new RectangleF(b.X, y, b.Width, 58f), "当前密码", "old_password", secret: true); y += 66f;
            d.TextField(new RectangleF(b.X, y, b.Width, 58f), "新密码 (至少 6 位)", "new_password", secret: true); y += 66f;
            d.TextField(new RectangleF(b.X, y, b.Width, 58f), "确认新密码", "new_password2", secret: true); y += 66f;
        }

        if (!string.IsNullOrEmpty(s.ErrorText))
            d.Text(s.ErrorText, new RectangleF(b.X, y, b.Width, 22f), 12f, VtrTheme.DangerText);

        float fy = b.Bottom - 40f;
        d.TactileButton(new RectangleF(b.X, fy, 102f, 40f), "退出登录", "logout", "", VtrButtonStyle.Danger);
        d.TactileButton(new RectangleF(b.Right - 200f, fy, 100f, 40f), permanent ? "保存密码" : "一键转正",
            permanent ? "change-password" : "promote", "", VtrButtonStyle.Primary);
        d.TactileButton(new RectangleF(b.Right - 92f, fy, 92f, 40f), "关闭", "close", "", VtrButtonStyle.Default);
    }

    private static void DrawEditChannel(VtrDraw d, ShellState s, RectangleF b)
    {
        float leftW = b.Width * 0.54f;
        float rightX = b.X + leftW + 14f;
        float rightW = b.Width - leftW - 14f;
        float y = b.Y;

        // 左半：基础频道属性
        d.TextField(new RectangleF(b.X, y, leftW, 58f), "频道名称", "channel-name", placeholder: "例如：装甲分队 / 指挥频道");
        y += 68f;

        d.Text("频道类型", new RectangleF(b.X, y, leftW, 18f), 12f, VtrTheme.TextSub, bold: true);
        y += 22f;
        string kind = s.Choices.GetValueOrDefault("kind", "voice");
        d.SegmentedGroup(new RectangleF(b.X, y, leftW, 38f),
        [
            new("语音频道（多听单发）", "radio", "kind|voice", kind == "voice"),
            new("广播频道（独占）", "radio", "kind|broadcast", kind == "broadcast"),
        ], fontSize: 12f, mono: false);
        y += 50f;

        d.TextField(new RectangleF(b.X, y, leftW, 58f), "频道描述", "description", placeholder: "用途说明");
        y += 68f;
        d.TextField(new RectangleF(b.X, y, leftW, 58f), "软容量上限（仅提示不阻断）", "capacity", placeholder: "80");

        // 右半：角色准入绑定 + 广播源绑定（全部行内显式勾选，无需二次弹窗）
        float ry = b.Y;
        var rolesPanel = new RectangleF(rightX, ry, rightW, 178f);
        d.BoxRounded(rolesPanel, VtrTheme.RadiusSm, VtrTheme.BgBase, VtrTheme.Border, 1f);
        d.Text("准入角色（全不选 = 所有人可进）", new RectangleF(rolesPanel.X + 10f, rolesPanel.Y + 8f, rolesPanel.Width - 20f, 18f), 11.5f, VtrTheme.TextSub, bold: true);
        var roles = s.CatalogRoles.Take(4).ToArray();
        for (int i = 0; i < roles.Length; i++)
        {
            var r = new RectangleF(rolesPanel.X + 8f, rolesPanel.Y + 32f + i * 34f, rolesPanel.Width - 16f, 30f);
            bool on = s.EditRoles.Contains(roles[i]);
            d.ToggleTile(r, s.RoleLabel(roles[i]), on, "bind-role", roles[i], onLabel: "允许", offLabel: "—", fontSize: 12f);
        }
        if (roles.Length == 0)
            d.Text("服务器尚无角色", new RectangleF(rolesPanel.X + 10f, rolesPanel.Y + 36f, rolesPanel.Width - 20f, 20f), 12f, VtrTheme.TextDim);

        ry += 188f;
        var bcastPanel = new RectangleF(rightX, ry, rightW, 178f);
        d.BoxRounded(bcastPanel, VtrTheme.RadiusSm, VtrTheme.BgBase, VtrTheme.Border, 1f);
        d.Text(kind == "voice" ? "绑定广播源（被动收听）" : "广播频道不可绑定其它广播",
            new RectangleF(bcastPanel.X + 10f, bcastPanel.Y + 8f, bcastPanel.Width - 20f, 18f), 11.5f, VtrTheme.TextSub, bold: true);
        if (kind == "voice")
        {
            var bcasts = (s.Live?.Channels ?? []).Where(c => c.Kind == "broadcast").Take(4).ToArray();
            for (int i = 0; i < bcasts.Length; i++)
            {
                var r = new RectangleF(bcastPanel.X + 8f, bcastPanel.Y + 32f + i * 34f, bcastPanel.Width - 16f, 30f);
                bool on = s.EditBindings.Contains(bcasts[i].Id);
                d.ToggleTile(r, bcasts[i].Name, on, "bind-broadcast", bcasts[i].Id, onLabel: "绑定", offLabel: "—", fontSize: 12f);
            }
            if (bcasts.Length == 0)
                d.Text("暂无广播频道", new RectangleF(bcastPanel.X + 10f, bcastPanel.Y + 36f, bcastPanel.Width - 20f, 20f), 12f, VtrTheme.TextDim);
        }

        // 底部保存 / 取消
        float fy = b.Bottom - 40f;
        string summary = (s.EditRoles.Count == 0 ? "准入：所有人" : $"准入：{s.EditRoles.Count} 个角色")
            + "  ·  " + (kind == "voice" ? (s.EditBindings.Count == 0 ? "未绑定广播" : $"绑定 {s.EditBindings.Count} 个广播") : "独占广播");
        d.Text(summary, new RectangleF(b.X, fy, b.Width - 220f, 40f), 12f, VtrTheme.TextSub);
        d.TactileButton(new RectangleF(b.Right - 204f, fy, 104f, 40f), "保存频道", "save-channel", "", VtrButtonStyle.Primary, enabled: s.EditorCanSave);
        d.TactileButton(new RectangleF(b.Right - 92f, fy, 92f, 40f), "取消", "close", "", VtrButtonStyle.Default);
    }

    private static void DrawChannelDelete(VtrDraw d, ShellState s, RectangleF b)
    {
        bool isBcast = s.Live?.Channels.FirstOrDefault(c => c.Id == s.PendingDeleteChannel)?.Kind == "broadcast"
            || (s.Live == null && s.PendingDeleteChannel == "全体广播");
        d.Text($"确认删除频道「{s.ChannelName(s.PendingDeleteChannel)}」？", new RectangleF(b.X, b.Y + 6f, b.Width, 26f), 14f, VtrTheme.TextMain, bold: true);
        d.Text(isBcast ? "警告：删除广播频道将同步清空其全部曲库与音频文件，且不可恢复；所有绑定该广播的频道会自动解除绑定。" : "频道内所有成员将被移出该频道。",
            new RectangleF(b.X, b.Y + 40f, b.Width, 64f), 12.5f, isBcast ? VtrTheme.DangerText : VtrTheme.TextSub, wrap: true);

        float fy = b.Bottom - 40f;
        d.TactileButton(new RectangleF(b.Right - 204f, fy, 104f, 40f), "确认删除", "confirm-delete-channel", "", VtrButtonStyle.Danger);
        d.TactileButton(new RectangleF(b.Right - 92f, fy, 92f, 40f), "取消", "close", "", VtrButtonStyle.Default);
    }

    private static void DrawRoleDelete(VtrDraw d, ShellState s, RectangleF b)
    {
        if (s.Live == null && s.LastAdminRole(s.PendingDeleteRole))
        {
            d.Text("这是最后一个管理角色，删除后将无人能够管理系统。", new RectangleF(b.X, b.Y + 14f, b.Width, 48f), 13f, VtrTheme.DangerText, wrap: true);
            d.TactileButton(new RectangleF(b.Right - 96f, b.Bottom - 40f, 96f, 40f), "知道了", "close", "", VtrButtonStyle.Primary);
            return;
        }
        int cnt = s.Live?.Roles.FirstOrDefault(r => r.Id == s.PendingDeleteRole)?.Members.Length
            ?? s.MemberRoles.Values.Count(roles => roles.Contains(s.PendingDeleteRole));
        d.Text($"该角色下共有 {cnt} 名成员，删除后他们将失去该角色授予的所有频道与管理权限。",
            new RectangleF(b.X, b.Y + 10f, b.Width, 56f), 13f, VtrTheme.TextSub, wrap: true);

        float fy = b.Bottom - 40f;
        d.TactileButton(new RectangleF(b.Right - 204f, fy, 104f, 40f), "确认删除", "confirm-delete-role", "", VtrButtonStyle.Danger);
        d.TactileButton(new RectangleF(b.Right - 92f, fy, 92f, 40f), "取消", "close", "", VtrButtonStyle.Default);
    }

    private static void DrawPunishConfirm(VtrDraw d, ShellState s, RectangleF b)
    {
        d.Text($"将 {s.Member} {s.Punishment}？", new RectangleF(b.X, b.Y + 8f, b.Width, 26f), 14f, VtrTheme.TextMain, bold: true);
        d.Text("作用范围：服务器全部频道 · 24 小时内不可重新加入。", new RectangleF(b.X, b.Y + 42f, b.Width, 38f), 12.5f, VtrTheme.DangerText, wrap: true);
        float fy = b.Bottom - 40f;
        d.TactileButton(new RectangleF(b.Right - 200f, fy, 100f, 40f), "确认执行", "close", "", VtrButtonStyle.Danger);
        d.TactileButton(new RectangleF(b.Right - 92f, fy, 92f, 40f), "取消", "close", "", VtrButtonStyle.Default);
    }

    private static void DrawUpload(VtrDraw d, ShellState s, RectangleF b)
    {
        d.TextField(new RectangleF(b.X, b.Y, b.Width, 58f), "音频文件名", "file", readOnly: true);
        float pct = s.Live == null ? s.Sliders.GetValueOrDefault("upload", 45f) / 100f : s.BgmUploadPercent / 100f;
        var trk = new RectangleF(b.X, b.Y + 84f, b.Width, 10f);
        d.BoxRounded(trk, 5f, VtrTheme.BgInput, VtrTheme.BorderStrong, 1f);
        d.FillRounded(new RectangleF(trk.X, trk.Y, Math.Max(8f, trk.Width * Math.Clamp(pct, 0f, 1f)), 10f), 5f, VtrTheme.Accent);
        d.Text($"上传进度：{MathF.Round(pct * 100f)}%", new RectangleF(b.X, b.Y + 102f, b.Width, 22f), 12f, VtrTheme.TextSub, mono: true);

        float fy = b.Bottom - 40f;
        d.TactileButton(new RectangleF(b.X, fy, 112f, 40f), "开始上传", "upload", "", VtrButtonStyle.Primary);
        d.TactileButton(new RectangleF(b.Right - 92f, fy, 92f, 40f), "关闭", "close", "", VtrButtonStyle.Default);
    }

    private static void DrawError(VtrDraw d, ShellState s, RectangleF b)
    {
        var box = new RectangleF(b.X, b.Y + 4f, b.Width, 100f);
        d.BoxRounded(box, VtrTheme.RadiusSm, VtrTheme.BgInput, VtrTheme.DangerBorder, 1f);
        string msg = string.IsNullOrEmpty(s.ErrorText) ? "原因：示例服务器不可用。" : s.ErrorText;
        d.Text(msg, new RectangleF(box.X + 12f, box.Y + 10f, box.Width - 24f, box.Height - 20f), 12.5f, VtrTheme.DangerText, mono: true, wrap: true);

        float fy = b.Bottom - 40f;
        d.TactileButton(new RectangleF(b.Right - 200f, fy, 100f, 40f), "复制详情", "click", "copy", VtrButtonStyle.Default);
        d.TactileButton(new RectangleF(b.Right - 92f, fy, 92f, 40f), "关闭", "close", "", VtrButtonStyle.Primary);
    }

    private static void DrawDisconnect(VtrDraw d, ShellState s, RectangleF b)
    {
        bool reconnecting = s.Live?.Reconnecting == true;
        d.Text(reconnecting ? "控制连接已中断，正在指数退避自动重连…" : "当前连接状态",
            new RectangleF(b.X, b.Y + 8f, b.Width, 26f), 14f, reconnecting ? VtrTheme.TxAmber : VtrTheme.TextMain, bold: true);
        d.Text(reconnecting
                ? (s.BgmOffline ? "恢复连接后将自动还原全部频道关系；本地缓存 BGM 正在离线继续播放。" : "恢复连接后将自动还原全部频道监听与发射关系。")
                : "可手动触发重新握手，或退出当前账号返回登录界面。",
            new RectangleF(b.X, b.Y + 40f, b.Width, 54f), 12.5f, VtrTheme.TextSub, wrap: true);

        float fy = b.Bottom - 40f;
        d.TactileButton(new RectangleF(b.Right - 208f, fy, 104f, 40f), "重新连接", "reconnect", "", VtrButtonStyle.Primary, enabled: !reconnecting);
        d.TactileButton(new RectangleF(b.Right - 96f, fy, 96f, 40f), "退出登录", "logout", "", VtrButtonStyle.Danger);
    }
}
