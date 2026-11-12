using VTR.Services;

namespace VTR.UI;

public static class LiveShell
{
    public static void Sync(ShellState state, AppState app, Func<ControlClient.Member, float>? speakingLevel = null)
    {
        state.Admin = app.Session?.User?.IsAdmin == true;
        state.Target = app.TxChannelId ?? "";
        state.BroadcastBusy = app.Channels.Any(c => c.Kind == "broadcast" && app.Listening.Contains(c.Id));
        if (!app.Connected) state.Talking = false;
        if (!app.Channels.Any(c => c.Id == state.Selected)) state.Selected = app.Channels.FirstOrDefault()?.Id ?? "";
        if (!app.Channels.Any(c => c.Id == state.AdminChannel)) state.AdminChannel = app.Channels.FirstOrDefault()?.Id ?? "";
        state.SoftCapacity = state.CurrentChannel?.SoftLimit ?? 0;
        var selected = state.SelectedMembers.Where(i => i < state.Members.Count).Select(i => state.Members[i].Name).ToHashSet();
        state.Members.Clear(); state.MemberRoles.Clear(); state.MemberLevels.Clear(); state.SelectedMembers.Clear();
        foreach (var group in app.Members.Where(m => m.Online).GroupBy(m => m.Identity))
        {
            var member = group.First();
            float level = group.Max(m => speakingLevel?.Invoke(m) ?? 0);
            bool speaking = level > .01f;
            state.MemberLevels[member.Name] = level;
            string status = member.Muted ? "已禁言" : speaking || member.Identity == app.Session?.Identity && state.Talking ? "发射中" : "收听";
            state.Members.Add((member.Name, string.Join(" / ", group.Select(m => m.ChannelName).Distinct()), status));
            var roles = member.Identity == app.Session?.Identity ? app.Session.User?.Roles.Select(r => r.Id) ?? [] : member.RoleIds;
            state.MemberRoles[member.Name] = roles.ToHashSet();
            if (selected.Contains(member.Name)) state.SelectedMembers.Add(state.Members.Count - 1);
        }
        state.MemberAnchor = Math.Min(state.MemberAnchor, state.Members.Count - 1);
        state.RoleLabels.Clear(); state.RoleAdmins.Clear(); state.RoleDescriptions.Clear(); state.RoleChannels.Clear();
        foreach (var role in app.Roles)
        {
            state.RoleLabels[role.Id] = role.Name; state.RoleAdmins[role.Id] = role.IsAdmin;
            state.RoleDescriptions[role.Id] = role.Description; state.RoleChannels[role.Id] = role.Channels.ToHashSet();
        }
        state.ChannelRoles.Clear();
        foreach (var channel in app.Channels) state.ChannelRoles[channel.Id] = channel.RoleIds.ToHashSet();
        if (!state.RoleLabels.ContainsKey(state.SelectedRole) && app.Roles.FirstOrDefault() is { } first)
        { state.SelectedRole = first.Id; state.Fields["role-name"] = first.Name; state.Fields["role-description"] = first.Description; }
        if (!state.Admin && state.Page is "admin" or "roles") state.Page = "lobby";
    }
}
