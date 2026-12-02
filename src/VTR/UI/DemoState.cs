namespace VTR.UI;

// Deterministic fake data, used exclusively by offline demo rendering and layout checks.
public sealed class DemoState : ShellState
{
    public DemoState()
    {
        Selected = Target = AdminChannel = "公共频道";
        Admin = true;
        Playback = "播放中"; SelectedTrack = "开场进行曲";
        Fields["address"] = "https://radio.example.test"; Fields["callsign"] = "指挥官";
        Fields["channel-name"] = "公共频道"; Fields["description"] = "任务协调与公共通话";
        Fields["file"] = "开场进行曲.wav"; Fields["file-size"] = "8.4 MB";
        SelectedRole = "前线督导"; RoleMember = Member = "秋风";
        ErrorText = "连接测试失败：示例服务器不可用。";
        foreach (string key in new[] { "map:发射:left", "map:发射:trigger", "map:向前循环切换:right", "map:向后循环切换:right", "map:向后循环切换:trigger", "temp:指挥频道:left", "temp:指挥频道:trigger", "temp:后勤频道:right", "temp:后勤频道:grip" }) Switches[key] = true;
        foreach (var pair in RoleNames.ToDictionary(name => name, name => name)) RoleLabels[pair.Key] = pair.Value;
        foreach (var pair in RoleNames.ToDictionary(role => role, role => role == "战争铁匠")) RoleAdmins[pair.Key] = pair.Value;
        foreach (var pair in new Dictionary<string, HashSet<string>>()
            {
                ["指挥官"] = ["战争铁匠"], ["秋风"] = ["前线督导"], ["青山"] = ["前线督导"],
                ["白露"] = ["前线督导"], ["远航"] = ["前线督导"], ["晨星"] = ["前线督导"],
                ["山海"] = ["前线督导"], ["流云"] = ["凡人辅助军"], ["松涛"] = [],
                ["栗子"] = ["凡人辅助军"], ["飞羽"] = ["后勤辎重队"], ["星河"] = ["后勤辎重队"],
            }) MemberRoles[pair.Key] = pair.Value;
        foreach (var pair in new Dictionary<string, string>()
            { ["战争铁匠"] = "服务器管理", ["前线督导"] = "活动现场指挥", ["凡人辅助军"] = "日常通话", ["后勤辎重队"] = "临时来访" }) RoleDescriptions[pair.Key] = pair.Value;
        foreach (var pair in new Dictionary<string, HashSet<string>>()
            { ["战争铁匠"] = ["公共频道", "指挥频道", "全体广播"], ["前线督导"] = ["公共频道", "指挥频道"], ["凡人辅助军"] = ["公共频道", "全体广播"], ["后勤辎重队"] = ["公共频道"] }) RoleChannels[pair.Key] = pair.Value;
        foreach (var pair in new Dictionary<string, HashSet<string>>()
            { ["公共频道"] = ["战争铁匠", "凡人辅助军", "后勤辎重队", "前线督导"], ["指挥频道"] = ["战争铁匠", "前线督导"], ["全体广播"] = ["战争铁匠", "凡人辅助军"] }) ChannelRoles[pair.Key] = pair.Value;
        TemporaryChannels.AddRange(["指挥频道", "后勤频道"]);
        Members.AddRange([
            ("指挥官", "公共频道", "收听"), ("秋风", "公共频道", "收听"),
            ("栗子", "全体广播", "发射中"), ("青山", "公共频道", "收听"),
            ("白露", "公共频道", "已禁言"), ("远航", "公共频道", "收听"),
            ("晨星", "公共频道", "收听"), ("山海", "全体广播", "收听"),
            ("流云", "全体广播", "发射中"), ("松涛", "—", "空闲"),
            ("飞羽", "—", "空闲"), ("星河", "—", "空闲"),
        ]);
        SelectRole(SelectedRole);
        JoinedChannels.Add("公共频道");
        JoinedChannels.Add("指挥频道");
        ChannelPans["指挥频道"] = "left";
    }
    public static DemoState Fixture(string screen)
    {
        if (!Screens.Contains(screen)) throw new ArgumentException("Unknown screen: " + screen);
        var s = new DemoState();
        if (screen is "lobby" or "broadcast" or "vr" or "admin" or "roles" or "settings" or "about" or "lobby2" or "lobby2b" or "edit2" or "roles2") s.Page = screen;
        else s.Modals.Add(screen);
        if (screen == "roles-delete") { s.Page = "roles"; s.PendingDeleteRole = s.SelectedRole; }
        if (screen == "admin") s.Activate(new Hit { Action = "edit-channel", Enabled = true });
        s.Toast = "";
        if (screen == "broadcast") { s.Selected = "全体广播"; s.BroadcastBusy = true; }
        // Demonstrate a Shift range followed by a Ctrl selection in the required lobby renders.
        if (screen == "lobby") { s.SelectMember("秋风"); s.SelectMember("青山", shift: true); s.SelectMember("远航", control: true); }
        return s;
    }
}
