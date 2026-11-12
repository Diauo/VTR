using System.Drawing;
using System.Globalization;

namespace VTR.UI;

// This model is deliberately isolated from Services, configuration, devices and disk.
public sealed class PrototypeState
{
    public static readonly string[] Screens = ["login", "lobby", "broadcast", "vr", "admin", "settings", "confirm", "upload", "error", "disconnect"];
    public string Page = "lobby", Selected = "公共频道", Target = "公共频道", AdminChannel = "公共频道";
    public bool Admin = true, Talking, Emergency;
    public int SoftCapacity = 80, MemberScroll;
    public readonly List<(string Name, string Channel, string Status)> Members =
    [
        ("指挥官", "公共频道", "收听"), ("秋风", "公共频道", "收听"),
        ("栗子", "全体广播", "发射中"), ("青山", "公共频道", "收听"),
        ("白露", "公共频道", "已禁言"), ("远航", "公共频道", "收听"),
        ("晨星", "公共频道", "收听"), ("山海", "全体广播", "收听"),
        ("流云", "全体广播", "发射中"), ("松涛", "—", "空闲"),
        ("飞羽", "—", "空闲"), ("星河", "—", "空闲"),
    ];
    public string MemberChannel(int index) => index == 0 ? (Target.Length > 0 ? Target : JoinedChannels.FirstOrDefault() ?? "—") : Members[index].Channel;
    public string MemberStatus(int index) => index == 0 ? SelfStatus : Members[index].Status;
    public int ChannelCount(string channel) => Enumerable.Range(0, Members.Count).Count(i => MemberChannel(i) == channel);
    public int Occupancy => ChannelCount(Selected);
    public int VisibleMemberRows(float height) => Math.Max(1, (int)((height - 28 - 134) / 32));
    public int MaxMemberScroll(float height) => Math.Max(0, Members.Count - VisibleMemberRows(height));
    public void ScrollMembers(int rows, float height) => MemberScroll = Math.Clamp(MemberScroll + rows, 0, MaxMemberScroll(height));
    public void DragMembers(Hit hit, float y) => MemberScroll = (int)MathF.Round(Math.Clamp((y - hit.Bounds.Top) / hit.Bounds.Height, 0, 1) * hit.Max);
    public readonly HashSet<string> JoinedChannels = ["公共频道"];
    public bool Listening => JoinedChannels.Contains(Selected);
    public bool Transmitting => Listening && Target == Selected;
    public string SelfStatus => Emergency ? "已禁言" : Talking && Target.Length > 0 ? "发射中" : JoinedChannels.Count > 0 ? "收听" : "空闲";
    public string Playback = "播放中", Toast = "", Focus = "", Pressed = "", Hover = "", SelectedTrack = "开场进行曲";
    public DateTime ToastUntil;
    public readonly List<string> Modals = [];
    public string Modal => Modals.LastOrDefault() ?? "";
    public string MenuKey = "";
    public PointF MenuAt;
    public List<(string Text, string Action, string Value, bool Enabled)> MenuItems = [];
    public readonly Dictionary<string, string> Fields = new()
    {
        ["address"] = "https://radio.example.test", ["callsign"] = "指挥官", ["token"] = "", ["username"] = "", ["password"] = "",
        ["channel-name"] = "公共频道", ["description"] = "任务协调与公共通话", ["capacity"] = "80", ["file"] = "开场进行曲.wav", ["file-size"] = "8.4 MB",
    };
    public readonly Dictionary<string, string> Choices = new()
    {
        ["input"] = "系统默认麦克风", ["output"] = "系统默认扬声器", ["auth"] = "匿名", ["kind"] = "voice", ["access"] = "public", ["announce"] = "简称",
        ["left-0"] = "无", ["left-1"] = "PTT", ["left-2"] = "上一", ["left-3"] = "下一",
        ["right-0"] = "无", ["right-1"] = "PTT", ["right-2"] = "下一", ["right-3"] = "无",
    };
    public readonly Dictionary<string, bool> Switches = new() { ["listen"] = true, ["transmit"] = true, ["remember"] = true, ["auto"] = false, ["startup"] = false };
    public readonly Dictionary<string, float> Sliders = new() { ["volume"] = 65, ["cache"] = 200, ["enter"] = .20f, ["exit"] = .28f, ["debounce"] = 80 };
    public string ErrorText = "连接测试失败：示例服务器不可用。", Punishment = "移出服务器";
    public string Member = "秋风";
    public static PrototypeState Fixture(string screen)
    {
        if (!Screens.Contains(screen)) throw new ArgumentException("Unknown screen: " + screen);
        var s = new PrototypeState();
        if (screen is "lobby" or "broadcast" or "vr" or "admin" or "settings") s.Page = screen;
        else s.Modals.Add(screen);
        return s;
    }
    public void Notify(string label)
    {
        Toast = "已点击：" + label;
        ToastUntil = DateTime.UtcNow.AddSeconds(2);
    }
    public void Open(string modal) { CloseMenu(); Focus = ""; Talking = false; Modals.Add(modal); }
    public void CloseModal() { if (Modals.Count > 0) Modals.RemoveAt(Modals.Count - 1); CloseMenu(); Focus = ""; }
    public void CloseMenu() { MenuKey = ""; MenuItems.Clear(); }
    public void Escape() { if (Modal.Length > 0) CloseModal(); }
    public void Activate(Hit h)
    {
        if (!h.Enabled) return;
        Notify(h.Label);
        if (h.Action != "dropdown") CloseMenu();
        string value = h.Value;
        switch (h.Action)
        {
            case "page": if (value != "admin" || Admin) { Page = value; Focus = ""; } break;
            case "channel": Selected = value; break;
            case "admin-channel": AdminChannel = value; break;
            case "member": Member = value; break;
            case "track": SelectedTrack = value; break;
            case "modal": Open(value); break;
            case "close": CloseModal(); break;
            case "connect": Modals.Clear(); Page = "lobby"; break;
            case "test": ErrorText = "连接测试失败：示例服务器不可用。"; break;
            case "reconnect": CloseModal(); break;
            case "logout": Modals.Clear(); Open("login"); break;
            case "join-tx": JoinedChannels.Add(Selected); Target = Selected; break;
            case "join-listen": JoinedChannels.Add(Selected); if (Target == Selected) { Target = ""; Talking = false; } break;
            case "leave": JoinedChannels.Remove(Selected); if (Target == Selected) { Target = ""; Talking = false; } break;
            case "switch-channel":
                string[] channels = ["全体广播", "公共频道", "指挥频道"];
                int i = Array.IndexOf(channels, Target); Target = channels[(i + (value == "next" ? 1 : 2) + 3) % 3]; break;
            case "ptt": Talking = !Emergency && Target.Length > 0; break;
            case "emergency": Emergency = !Emergency; Talking = false; break;
            case "toggle":
                Switches[value] = !Switches.GetValueOrDefault(value);
                if (value.EndsWith("-tx") && Switches[value]) Switches[value[..^3] + "-listen"] = true;
                if (value.EndsWith("-listen") && !Switches[value]) Switches[value[..^7] + "-tx"] = false;
                break;
            case "radio": var pair = value.Split('|'); Choices[pair[0]] = pair[1]; break;
            case "dropdown": OpenDropdown(value, h.Bounds); break;
            case "choose": var choice = value.Split('|'); Choices[choice[0]] = choice[1]; CloseMenu(); break;
            case "punish": Punishment = value; Open("confirm"); break;
            case "move":
                CloseMenu(); MenuKey = "move"; MenuAt = new PointF(h.Bounds.X, h.Bounds.Y);
                foreach (var channel in new[] { "全体广播", "公共频道", "指挥频道" }) MenuItems.Add((channel, "menu-action", channel, true)); break;
            case "menu-action": CloseMenu(); break;
            case "new-channel": Fields["channel-name"] = ""; Fields["description"] = ""; Open("edit"); break;
            case "edit-channel": Fields["channel-name"] = AdminChannel; Choices["kind"] = AdminChannel == "全体广播" ? "broadcast" : "voice"; Open("edit"); break;
            case "playback": Playback = value; break;
            case "upload": Sliders["upload"] = 100; break;
        }
    }
    public void OpenDropdown(string key, RectangleF bounds)
    {
        CloseMenu(); MenuKey = key; MenuAt = new PointF(bounds.X, bounds.Bottom + 2);
        string[] options = key switch
        {
            "input" => ["系统默认麦克风", "头戴麦克风", "USB 麦克风"],
            "output" => ["系统默认扬声器", "头戴耳机", "USB 扬声器"],
            _ => ["无", "PTT", "上一", "下一"]
        };
        foreach (string option in options) MenuItems.Add((option, "choose", key + "|" + option, true));
    }
    public void ContextMenu(Hit h, PointF at)
    {
        if (h.Action is not ("member" or "channel")) return;
        CloseMenu(); MenuAt = at; MenuKey = h.Action;
        if (h.Action == "member")
        {
            Member = h.Value;
            MenuItems.AddRange(new[] { ("禁言", "menu-action", "mute", Admin), ("解除禁言", "menu-action", "unmute", Admin),
                ("移出服务器", "punish", "移出服务器", Admin), ("封禁 24 小时", "punish", "封禁 24 小时", Admin), ("强制移动到…", "move", "", Admin) });
        }
        else
        {
            Selected = h.Value;
            MenuItems.AddRange(new[] { ("加入并发射", "join-tx", "", !Listening), ("加入收听", "join-listen", "", !Listening), ("退出", "leave", "", Listening), ("编辑频道", "edit-channel", "", Admin) });
            AdminChannel = h.Value;
        }
    }
    public void Drag(Hit h, float x)
    {
        float ratio = Math.Clamp((x - h.Bounds.X - 5) / (h.Bounds.Width - 10), 0, 1);
        Sliders[h.Value] = h.Min + ratio * (h.Max - h.Min);
    }
    public string Number(string key) => key switch
    {
        "enter" or "exit" => Sliders[key].ToString("0.00", CultureInfo.InvariantCulture) + "m",
        "debounce" => MathF.Round(Sliders[key]) + "ms",
        "cache" => MathF.Round(Sliders[key]) + "MB",
        _ => MathF.Round(Sliders[key]) + "%"
    };
}
