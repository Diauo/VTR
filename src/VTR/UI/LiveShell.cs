using VTR.Services;

namespace VTR.UI;

public static class LiveShell
{
    public static void Sync(ShellState state, AppState app, Func<ControlClient.Member, float>? speakingLevel = null)
    {
        state.Admin = app.Session?.User?.IsAdmin == true;
        state.Features = app.Features;
        string selfUid = app.Session?.User?.Id ?? "";
        state.SelfAvatarHash = !string.IsNullOrEmpty(app.Session?.User?.AvatarHash)
            ? app.Session!.User!.AvatarHash
            : app.Presence.FirstOrDefault(u => u.UserId == selfUid)?.AvatarHash ?? "";
        state.Target = app.TxChannelId ?? "";
        state.BroadcastBusy = app.Channels.Any(c => c.Kind == "broadcast" && app.Listening.Contains(c.Id));
        if (!app.Connected) state.Talking = false;
        if (!app.Channels.Any(c => c.Id == state.Selected)) state.Selected = app.Channels.FirstOrDefault()?.Id ?? "";
        if (!app.Channels.Any(c => c.Id == state.AdminChannel)) state.AdminChannel = app.Channels.FirstOrDefault()?.Id ?? "";
        state.SoftCapacity = state.CurrentChannel?.SoftLimit ?? 0;
        var selected = state.SelectedMembers.Where(i => i < state.Members.Count).Select(i => state.Members[i].Name).ToHashSet();
        string? anchor = state.MemberAnchor >= 0 && state.MemberAnchor < state.Members.Count ? state.Members[state.MemberAnchor].Name : null;
        state.Members.Clear(); state.MemberRoles.Clear(); state.MemberLevels.Clear(); state.SelectedMembers.Clear();
        state.MemberLabels.Clear(); state.MemberUserIds.Clear();
        foreach (var user in app.Administration?.Users ?? []) state.MemberLabels[user.Id] = user.Name;
        foreach (var session in app.Administration?.Online ?? [])
            if (session.UserId is { } uid) state.MemberLabels[uid] = session.Callsign;
        // 右栏：全体用户（含离线）。在线在前，同名按名字排。
        state.Roster.Clear();
        foreach (var user in app.Presence
                     .OrderByDescending(u => u.Online)
                     .ThenBy(u => u.Name, StringComparer.CurrentCulture))
        {
            string tag = user.Roles.Length == 0 ? "无身份"
                : "[" + user.Roles[0].Name + "]" + (user.Roles.Length > 1 ? " +" + (user.Roles.Length - 1) : "");
            string line = !user.Online ? "离线"
                : user.Channels.Count == 0 ? "在线 · 未进频道"
                : string.Join(" / ", user.Channels.Select(state.ChannelName));
            state.Roster.Add(new RosterRow(user.UserId, user.Name, tag, line, user.Online,
                user.Roles.Select(r => r.Id).ToArray(), user.Identities?.ToArray() ?? [], user.State == "muted"));
        }
        var roster = app.Members.Where(m => m.Online).ToList();
        // 名单已由 /api/presence 提供（含未加入频道的人），不再从媒体房补人。
        if (app.Session is { } self && !roster.Any(m => m.Identity == self.Identity))
            roster.Add(new(self.Identity, self.Callsign, app.TxChannelId ?? "", state.ChannelName(app.TxChannelId ?? ""))
                { UserId = app.Session.User?.Id ?? "" });
        foreach (var group in roster.GroupBy(m => m.Identity))
        {
            var member = group.First();
            var session = app.Administration?.Online.FirstOrDefault(s => s.Identity == member.Identity);
            string? uid = !string.IsNullOrEmpty(member.UserId) ? member.UserId
                : session?.UserId ?? (member.Identity == app.Session?.Identity ? app.Session.User?.Id : null);
            if (uid != null) state.MemberUserIds[member.Identity] = uid;
            state.MemberLabels[member.Identity] = session?.Callsign ?? member.Name;
            float level = group.Max(m => speakingLevel?.Invoke(m) ?? 0);
            state.MemberLevels[member.Identity] = level;
            if (member.Identity == app.Session?.Identity && state.Talking) { level = state.MicLevel ?? 0; state.MemberLevels[member.Identity] = level; }
            string status = member.Identity == app.Session?.Identity && state.Emergency ? "已静音" : session?.Muted == true || member.Muted ? "已禁言" : level > .01f || member.Identity == app.Session?.Identity && state.Talking ? "发射中" : group.Any(m => m.ChannelId.Length > 0) ? "收听" : "空闲";
            state.Members.Add((member.Identity, string.Join(" / ", group.Select(m => m.ChannelName).Distinct()), status));
            var roles = app.Administration != null ? app.Roles.Where(r => uid != null && r.Members.Contains(uid)).Select(r => r.Id)
                : member.Identity == app.Session?.Identity ? app.Session.User?.Roles.Select(r => r.Id) ?? [] : member.RoleIds;
            state.MemberRoles[member.Identity] = roles.ToHashSet();
            if (selected.Contains(member.Identity)) state.SelectedMembers.Add(state.Members.Count - 1);
        }
        state.MemberAnchor = state.Members.FindIndex(m => m.Name == anchor);
        // 选中按 user_id 保存，刷新时只丢掉已经不存在的人。
        state.SelectedUsers.RemoveWhere(id => !state.Roster.Any(r => r.UserId == id));
        state.UserAnchor = Math.Clamp(state.UserAnchor, -1, state.Roster.Count - 1);
        state.RoleLabels.Clear(); state.RoleAdmins.Clear(); state.RoleDescriptions.Clear(); state.RoleChannels.Clear();
        foreach (var role in app.Roles)
        {
            state.RoleLabels[role.Id] = role.Name; state.RoleAdmins[role.Id] = role.IsAdmin;
            state.RoleDescriptions[role.Id] = role.Description; state.RoleChannels[role.Id] = role.Channels.ToHashSet();
        }
        state.ChannelRoles.Clear();
        foreach (var channel in app.Channels) state.ChannelRoles[channel.Id] = channel.RoleIds.ToHashSet();
        if (state.NewRoleDraft && state.Admin)
        {
            state.RoleLabels[state.SelectedRole] = state.Fields["role-name"];
            state.RoleDescriptions[state.SelectedRole] = state.Fields["role-description"];
            state.RoleAdmins[state.SelectedRole] = state.Switches.GetValueOrDefault("role-admin");
            state.RoleChannels[state.SelectedRole] = state.RealChannelIds.Where(c => state.Switches.GetValueOrDefault("role-channel:" + c)).ToHashSet();
        }
        else if (!state.RoleLabels.ContainsKey(state.SelectedRole))
        {
            if (app.Roles.FirstOrDefault() is { } first) state.SelectRole(first.Id);
            else { state.SelectedRole = state.RoleMember = ""; state.Fields["role-name"] = state.Fields["role-description"] = ""; }
        }
        if (!state.Admin)
        {
            state.NewRoleDraft = false;
            if (state.Page is "admin" or "roles") { state.Page = "lobby"; state.Modals.Clear(); state.CloseMenu(); }
        }
    }
}
