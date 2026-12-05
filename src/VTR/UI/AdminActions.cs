using VTR.Services;

namespace VTR.UI;

// Live commands share the session gate with polling. Drafts change only on explicit edits.
public sealed class AdminActions(ShellState state, AppState app, SessionController session, Action<string> toast)
{
    public async Task<bool> ActivateAsync(Hit hit)
    {
        // 纯界面草稿（开窗、勾选、菜单展开）不碰网络，直接交给本地状态机——
        // 这些动作曾经被这里的 command 名单吞掉，表现就是「按钮是假的」。
        if (hit.Action is "new-role" or "role" or "role-member" or "edit-role" or "delete-role" or "new-channel" or "edit-channel"
            or "grant-menu" or "bind-panel" or "bind-ok" or "bind-role" or "bind-broadcast")
        { state.Activate(hit); return true; }
        bool command = hit.Action is "remove-role-member" or "remove-role-member-id" or "save-role" or "confirm-delete-role" or "save-channel" or "grant-role"
            or "grant-user" or "mute-user" or "unmute-user" or "kick-user" or "delete-channel" or "confirm-delete-channel"
            or "admin-feat-avatar" or "admin-feat-stt" or "admin-stt-ch-step" or "admin-stt-gl-step"
            || hit.Action == "click" && hit.Value == "delete-channel";
        if (!command) return false;
        if (!hit.Enabled || !state.Admin || !app.Connected || app.Busy) return true;
        switch (hit.Action)
        {
            case "save-role":
                if (!state.RoleCanSave || state.SelectedRole.Length == 0) return true;
                string name = state.Fields["role-name"].Trim();
                string? id = state.NewRoleDraft ? null : state.SelectedRole;
                var body = new { name, description = state.Fields["role-description"], is_admin = state.Switches.GetValueOrDefault("role-admin"), channels = state.RealChannelIds.Where(c => state.Switches.GetValueOrDefault("role-channel:" + c)).ToArray() };
                if (await session.AdminAsync(async client => { await client.SaveRoleAsync(id, body); }))
                {
                    state.NewRoleDraft = false;
                    LiveShell.Sync(state, app);
                    var saved = app.Roles.FirstOrDefault(r => id != null ? r.Id == id : r.Name == name);
                    if (saved != null) state.SelectRole(saved.Id);
                    toast("角色已保存");
                }
                break;
            case "confirm-delete-role":
                if (state.NewRoleDraft) { state.NewRoleDraft = false; state.CloseModal(); LiveShell.Sync(state, app); break; }
                if (await session.AdminAsync(async client => { await client.DeleteRoleAsync(state.PendingDeleteRole); }))
                { state.PendingDeleteRole = ""; state.CloseModal(); LiveShell.Sync(state, app); toast("角色已删除"); }
                break;
            case "remove-role-member":
            case "remove-role-member-id":
                string targetMember = hit.Action == "remove-role-member-id" && hit.Value.Length > 0 ? hit.Value : state.RoleMember;
                if (targetMember.Length == 0) break;
                if (await session.AdminAsync(async client => { await client.RevokeRoleAsync(state.SelectedRole, [targetMember]); }))
                { LiveShell.Sync(state, app); state.RoleMember = state.MembersInRole.FirstOrDefault() ?? ""; toast("身份已移除"); }
                break;
            case "grant-role":
                string role = hit.Value;
                var identities = state.SelectedMembers.Where(i => i >= 0 && i < state.Members.Count).Select(i => state.Members[i].Name).ToArray();
                if (identities.Length == 0) break;
                // Anonymous identities have no users-table row and cannot receive roles.
                if (identities.Any(i => !state.MemberUserIds.ContainsKey(i))) { toast("匿名成员无法授予身份，请使用账号或令牌登录"); break; }
                var users = identities.Select(i => state.MemberUserIds[i]).Distinct().ToArray();
                bool revoke = app.Roles.FirstOrDefault(r => r.Id == role) is { } existing && users.All(existing.Members.Contains);
                state.CloseMenu();
                if (await session.AdminAsync(async client =>
                    { if (revoke) await client.RevokeRoleAsync(role, users); else await client.GrantRoleAsync(role, users); }))
                { LiveShell.Sync(state, app); toast(revoke ? "身份已移除" : "身份已授予"); }
                break;
            case "grant-user":
                string grantRole = hit.Value;
                var grantIds = state.SelectedUsers.ToArray();
                if (grantIds.Length == 0 || app.Roles.All(r => r.Id != grantRole)) break;
                bool revokeAll = app.Roles.First(r => r.Id == grantRole).Members is { } members && grantIds.All(members.Contains);
                if (state.MenuKey != "user-menu") state.CloseMenu();
                if (await session.AdminAsync(async client =>
                    { if (revokeAll) await client.RevokeRoleAsync(grantRole, grantIds); else await client.GrantRoleAsync(grantRole, grantIds); }))
                { LiveShell.Sync(state, app); toast(revokeAll ? "身份已移除" : "身份已授予"); }
                break;
            case "mute-user":
            case "unmute-user":
                bool muted = hit.Action == "mute-user";
                var muteIds = state.SelectedUserRows.SelectMany(r => r.Identities).Distinct().ToArray();
                if (muteIds.Length == 0) break;
                if (await session.AdminAsync(async client => { foreach (string identity in muteIds) await client.MuteAsync(identity, "", muted); }))
                { state.CloseMenu(); toast(muted ? "已禁言" : "已解除禁言"); }
                break;
            case "kick-user":
                var kickIds = state.SelectedUserRows.SelectMany(r => r.Identities).Distinct().ToArray();
                if (kickIds.Length == 0) break;
                if (await session.AdminAsync(async client => { foreach (string identity in kickIds) await client.KickAsync(identity); }))
                { state.SelectedUsers.Clear(); state.CloseMenu(); toast("已移出服务器"); }
                break;
            case "save-channel":
                if (string.IsNullOrWhiteSpace(state.Fields["channel-name"])) { toast("请输入频道名称"); break; }
                if (!int.TryParse(state.Fields["capacity"], out int capacity) || capacity < 1) { toast("软上限必须为正整数"); break; }
                string? cid = state.EditingChannel.Length == 0 ? null : state.EditingChannel;
                // 广播频道禁止带 bindings 字段（服务端连空数组也拒绝）；语音频道按草稿提交。
                string kind = state.Choices["kind"];
                var channel = new Dictionary<string, object?>
                {
                    ["name"] = state.Fields["channel-name"].Trim(), ["kind"] = kind,
                    ["description"] = state.Fields["description"], ["soft_limit"] = capacity,
                    ["access"] = state.EditRoles.Count == 0 ? "public" : "restricted",
                    ["role_ids"] = state.EditRoles.Where(r => app.Roles.Any(role => role.Id == r)).ToArray(),
                };
                if (kind == "voice")
                    channel["bindings"] = state.EditBindings
                        .Where(b => app.Channels.Any(ch => ch.Id == b && ch.Kind == "broadcast")).ToArray();
                if (await session.AdminAsync(client => client.SaveChannelAsync(cid, channel)))
                {
                    state.AdminChannel = cid ?? app.Channels.LastOrDefault(c => c.Name == (string?)channel["name"])?.Id ?? state.AdminChannel;
                    state.CloseModal(); LiveShell.Sync(state, app); toast("频道已保存");
                }
                break;
            case "delete-channel":
                if (!app.Channels.Any(c => c.Id == hit.Value)) break;
                state.AdminChannel = hit.Value; state.PendingDeleteChannel = hit.Value; state.Open("channel-delete"); break;
            case "click":
                if (!app.Channels.Any(c => c.Id == state.AdminChannel)) break;
                state.PendingDeleteChannel = state.AdminChannel; state.Open("channel-delete"); break;
            case "confirm-delete-channel":
                if (await session.AdminAsync(client => client.DeleteChannelAsync(state.PendingDeleteChannel)))
                { state.PendingDeleteChannel = ""; state.CloseModal(); LiveShell.Sync(state, app); toast("频道已删除"); }
                break;
            case "admin-feat-avatar":
            {
                bool next = !app.Features.AvatarEnabled;
                if (await session.AdminAsync(async client => { app.Features = await client.SaveAdminFeaturesAsync(avatarEnabled: next); }))
                { LiveShell.Sync(state, app); toast(next ? "已开启全服头像系统" : "已关闭全服头像系统"); }
                break;
            }
            case "admin-feat-stt":
            {
                bool next = !app.Features.SttEnabled;
                if (await session.AdminAsync(async client => { app.Features = await client.SaveAdminFeaturesAsync(sttEnabled: next); }))
                {
                    LiveShell.Sync(state, app);
                    toast(!next ? "已关闭全服语音字幕" : app.Features.SttReady ? "已开启全服语音字幕" : "已开启字幕开关（等待服务端加载模型）");
                }
                break;
            }
            case "admin-stt-ch-step":
            {
                int delta = int.TryParse(hit.Value, out int d) ? d : 0;
                int next = Math.Clamp(app.Features.SttMaxChannel + delta, 1, 16);
                if (next == app.Features.SttMaxChannel) break;
                if (await session.AdminAsync(async client => { app.Features = await client.SaveAdminFeaturesAsync(sttMaxChannel: next); }))
                { LiveShell.Sync(state, app); toast($"单频道字幕并发上限：{next} 路"); }
                break;
            }
            case "admin-stt-gl-step":
            {
                int delta = int.TryParse(hit.Value, out int d) ? d : 0;
                int next = Math.Clamp(app.Features.SttMaxGlobal + delta, 1, 32);
                if (next == app.Features.SttMaxGlobal) break;
                if (await session.AdminAsync(async client => { app.Features = await client.SaveAdminFeaturesAsync(sttMaxGlobal: next); }))
                { LiveShell.Sync(state, app); toast($"全服字幕并发上限：{next} 路"); }
                break;
            }
            default: state.Activate(hit); break;
        }
        return true;
    }
}
