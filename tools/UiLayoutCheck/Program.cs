using System.Drawing;
using VTR.UI;
int checks = 0;
void Require(bool condition, string message) { checks++; if (!condition) throw new InvalidOperationException(message); }
List<Hit> Draw(DemoState state, int width = 960, int height = 700, float scale = 1)
{
    using var scene = new Scene(new CheckingCanvas(), new Size(width, height), scale, state);
    PrototypeScene.Draw(scene, state);
    foreach (var h in scene.Hits) Require(h.Bounds.Width > 0 && h.Bounds.Height > 0 && h.Bounds.Left >= 0 && h.Bounds.Top >= 0 && h.Bounds.Right <= scene.Width && h.Bounds.Bottom <= scene.Height - 28, $"Out of bounds: {state.Page}/{state.Modal} {h.Label}");
    for (int i = 0; i < scene.Hits.Count; i++) for (int j = i + 1; j < scene.Hits.Count; j++) Require(!scene.Hits[i].Bounds.IntersectsWith(scene.Hits[j].Bounds), $"Overlap: {state.Page}/{state.Modal}: {scene.Hits[i].Label}/{scene.Hits[j].Label}");
    return scene.Hits;
}
Hit Find(DemoState s, string action, string value = "") => Draw(s).First(h => h.Action == action && (value.Length == 0 || h.Value == value));
void Click(DemoState s, string action, string value = "")
{
    var hit = Find(s, action, value); s.Activate(hit);
    Require(s.LastAction.Length > 0, "Unresponsive click: " + action);
}
foreach (var (width, height, scale) in new[] { (1120, 760, 1f), (1680, 1140, 1.5f), (960, 700, 1f), (1440, 1050, 1.5f) })
foreach (string screen in DemoState.Screens.Concat(new[] { "edit" }))
foreach (bool admin in new[] { true, false })
{
    var s = screen == "edit" ? DemoState.Fixture("lobby") : DemoState.Fixture(screen); s.Admin = admin;
    if (screen == "edit") s.Open("edit");
    var hits = Draw(s, width, height, scale);
    if (!admin) Require(!hits.Any(h => h.Action == "page" && (h.Value is "admin" or "roles")), "Admin tab leaked");
    if (s.Modal.Length > 0) Require(!hits.Any(h => h.Action is "page" or "channel" or "member"), "Modal leaked background interaction");
    foreach (var hit in hits.Where(h => h.Enabled && h.Action is not ("field" or "slider")))
    {
        var copy = screen == "edit" ? DemoState.Fixture("lobby") : DemoState.Fixture(screen);
        if (screen == "edit") copy.Open("edit");
        copy.Activate(hit); Require(copy.LastAction.Length > 0, "Unresponsive button: " + hit.Label);
    }
}
// Regression coverage for the second prototype correction pass.
var relationship = DemoState.Fixture("lobby");
Require(relationship.Members.Count == 12 && relationship.ChannelCount("全体广播") == 3 && relationship.ChannelCount("公共频道") == 6 && relationship.ChannelCount("指挥频道") == 0 && relationship.ChannelCount("—") == 3, "Member and channel totals disagree");
Require(relationship.Occupancy == 6 && Draw(relationship).Count(h => h.Action == "member") == 12, "Capacity or visible roster count disagrees");
Require(Enumerable.Range(0, 12).All(i => new[] { "发射中", "收听", "空闲", "已禁言" }.Contains(relationship.MemberStatus(i))), "Missing/invalid member status");
Require(Enumerable.Range(9, 3).All(i => relationship.MemberChannel(i) == "—" && relationship.MemberStatus(i) == "空闲"), "Unjoined member fixture disagrees");
var overflowing = DemoState.Fixture("lobby");
for (int i = 0; i < 12; i++) overflowing.Members.Add(("后排" + i, "—", "空闲"));
var scrollHit = Find(overflowing, "member-scroll");
overflowing.DragMembers(scrollHit, scrollHit.Bounds.Bottom);
Require(overflowing.MemberScroll == overflowing.MaxMemberScroll(700) && Draw(overflowing).Any(h => h.Action == "member" && h.Value == "后排11"), "Scrollbar cannot reach final member");
Require(Draw(overflowing).Where(h => h.Action == "member").All(h => h.Bounds.Height == 32), "Scrolling compressed member rows");
overflowing.ScrollMembers(-100, 700); Require(overflowing.MemberScroll == 0, "Member wheel scroll not clamped");
Require(relationship.Transmitting && !Find(relationship, "join-tx").Enabled && !Find(relationship, "join-listen").Enabled && Find(relationship, "leave").Enabled, "Transmit relationship buttons disagree");
string previousToast = relationship.Toast;
relationship.Activate(Find(relationship, "join-tx"));
Require(relationship.Toast == previousToast, "Active relationship can be clicked again");
Click(relationship, "leave");
Require(relationship.ChannelCount("公共频道") == 5 && relationship.ChannelCount("—") == 4 && relationship.Occupancy == 5, "Leaving did not update counts");
Require(!relationship.Listening && Find(relationship, "join-tx").Enabled && Find(relationship, "join-listen").Enabled && !Find(relationship, "leave").Enabled, "Leave relationship buttons disagree");
Click(relationship, "join-listen");
Require(relationship.Listening && !relationship.Transmitting && !Find(relationship, "join-tx").Enabled && !Find(relationship, "join-listen").Enabled && Find(relationship, "leave").Enabled, "Listen relationship buttons disagree");
Click(relationship, "channel", "指挥频道");
Require(!relationship.Listening, "Relationship leaked between channels");
Click(relationship, "join-tx"); relationship.Talking = true;
Require(relationship.ChannelCount("指挥频道") == 1 && relationship.Occupancy == 1, "Joining did not update counts");
Require(relationship.SelfStatus == "发射中", "PTT and member status disagree");
Click(relationship, "page", "vr"); Click(relationship, "emergency");
Require(relationship.SelfStatus == "已禁言" && !relationship.Talking, "Emergency status disagrees");
var vrFixture = DemoState.Fixture("vr");
// 每行 5 个来源开关（左手/右手/扳机/握持/摇杆），3 个功能行 = 15。
Require(Draw(vrFixture).Count(h => h.Action is "toggle" or "hand" && h.Value.StartsWith("map:")) == 15, "Need three function mapping combinations");
Require(vrFixture.Switches["map:发射:left"] && vrFixture.Switches["map:发射:trigger"] && vrFixture.Switches["map:向前循环切换:right"] && vrFixture.Switches["map:向后循环切换:trigger"], "Function mapping fixture is incorrect");
Require(vrFixture.TemporaryChannels.SequenceEqual(new[] { "指挥频道", "后勤频道" }), "Temporary fixture missing");
Require(Draw(vrFixture).All(h => h.Action != "temporary-sound" && h.Value != "temp-feedback" && !h.Value.StartsWith("announce|")), "Legacy voice announcement and cue controls must be removed from VR page");
Require(PrototypeScene.MappingHover(vrFixture, 300, 290, 960) == "map:发射" && PrototypeScene.MappingHover(vrFixture, 680, 360, 960) == "temporary-function", "Function row hover misses blank space");
Require(PrototypeScene.MappingHover(vrFixture, 300, 410, 960) == "temp:指挥频道", "Temporary row hover missing");
vrFixture.Hover = "map:发射"; Draw(vrFixture); vrFixture.Hover = "temporary-function"; Draw(vrFixture);
foreach (string key in new[] { "map:发射", "map:向前循环切换", "map:向后循环切换", "temp:指挥频道", "temp:后勤频道" })
{
    foreach (string side in new[] { "right", "left", "left" })
    {
        Click(vrFixture, "hand", key + ":" + side);
        Require(vrFixture.MappingCanTrigger(key) && vrFixture.Switches[key + ":left"] == (side == "left") && vrFixture.Switches[key + ":right"] == (side == "right"), "Hand radios are not exclusive and required");
    }
}
var noHand = DemoState.Fixture("vr");
noHand.Switches["map:发射:left"] = false;
Require(!noHand.MappingCanTrigger("map:发射"), "Missing hand can trigger function");
var missingCanvas = new CheckingCanvas();
using (var scene = new Scene(missingCanvas, new Size(960, 700), 1, noHand)) PrototypeScene.Draw(scene, noHand);
Require(missingCanvas.Texts.Contains("未选择手柄"), "Missing hand warning not rendered");
var flags = DemoState.Fixture("roles");
Require(flags.RoleAdmins["战争铁匠"] && flags.RoleAdmins.Values.Count(admin => admin) == 1, "Initial management role incorrect");
Click(flags, "toggle", "role-admin"); Click(flags, "save-role");
Click(flags, "role", "战争铁匠"); Click(flags, "role", "前线督导");
Require(flags.Switches["role-admin"], "Management flag was not persisted");
var deletion = DemoState.Fixture("roles");
Require(deletion.MembersInRole.Count() == 6, "Delete fixture must show six members");
Click(deletion, "delete-role"); Click(deletion, "close");
Require(deletion.RoleDescriptions.ContainsKey("前线督导") && deletion.MembersInRole.Count() == 6, "Cancel deleted the role");
Click(deletion, "delete-role"); Click(deletion, "confirm-delete-role");
Require(deletion.Modal == "" && !deletion.RoleDescriptions.ContainsKey("前线督导") && deletion.MemberRoles.Values.All(roles => !roles.Contains("前线督导")) && deletion.ChannelRoles.Values.All(roles => !roles.Contains("前线督导")), "Confirmed role deletion left permissions behind");
var roleDraft = DemoState.Fixture("roles");
roleDraft.Fields["role-name"] = "现场指挥"; roleDraft.Fields["role-description"] = "现场协调"; Click(roleDraft, "save-role");
Click(roleDraft, "role", "战争铁匠"); Click(roleDraft, "role", "前线督导");
Require(roleDraft.Fields["role-name"] == "现场指挥" && roleDraft.Fields["role-description"] == "现场协调", "Role draft was not saved");
foreach (var member in roleDraft.Members) roleDraft.MemberRoles[member.Name].Add("前线督导");
Require(Draw(roleDraft).Count(h => h.Action == "role-member") == 12, "Full role member list does not fit");
var state = DemoState.Fixture("login");
foreach (string auth in new[] { "令牌", "账号", "匿名" }) { Click(state, "radio", "auth|" + auth); Require(state.Choices["auth"] == auth, "Auth tab failed"); Draw(state); }
Click(state, "test"); Click(state, "modal", "error"); Require(state.Modals.Count == 2, "Error must stack over login"); state.Escape(); Require(state.Modal == "login", "ESC did not close top modal");
Click(state, "connect"); Require(state.Modal == "", "Connect did not close login"); state.Escape(); Require(state.Page == "lobby", "ESC changed main view");
foreach (string page in new[] { "vr", "roles", "settings", "lobby" }) { Click(state, "page", page); Require(state.Page == page, "Page did not switch"); }
Click(state, "dropdown", "input"); Require(state.MenuItems.Count == 3, "Device menu needs three options"); Click(state, "choose", "input|USB 麦克风"); Require(state.Choices["input"] == "USB 麦克风" && state.MenuKey == "", "Dropdown selection failed");
Click(state, "page", "vr");
Click(state, "hand", "map:发射:left");
Require(state.Switches["map:发射:left"], "Selected hand must remain selected");
Click(state, "hand", "map:发射:right"); Click(state, "toggle", "map:发射:grip");
Require(state.Switches["map:发射:right"] && state.Switches["map:发射:grip"] && state.Switches["map:发射:trigger"], "Combination checkbox state lost");
Click(state, "temporary-menu"); Click(state, "add-temporary", "医疗频道");
Require(state.TemporaryChannels.Count == 3 && state.TemporaryScroll == 1, "Add temporary channel failed");
Click(state, "hand", "temp:医疗频道:right"); Click(state, "toggle", "temp:医疗频道:grip");
Click(state, "temporary-scroll", "-1"); Click(state, "temporary-scroll", "1");
Require(state.Switches["temp:医疗频道:grip"], "Temporary combination lost when scrolling");
Click(state, "delete-temporary", "医疗频道"); Require(state.TemporaryChannels.Count == 2, "Delete temporary channel failed");
Click(state, "emergency"); Click(state, "emergency"); Require(!state.Emergency, "Emergency toggle failed");
state.Target = "全体广播"; Require(Draw(state).Where(h => h.Action == "switch-channel").All(h => !h.Enabled), "Broadcast switching not disabled");
foreach (var slider in Draw(state).Where(h => h.Action == "slider"))
{
    state.Drag(slider, slider.Bounds.Left - 100); Require(state.Sliders[slider.Value] == slider.Min, "Slider minimum failed");
    state.Drag(slider, slider.Bounds.Right + 100); Require(state.Sliders[slider.Value] == slider.Max, "Slider maximum failed");
}
Click(state, "page", "roles");
foreach (string role in DemoState.RoleNames)
{
    Click(state, "role", role);
    Require(state.Fields["role-name"] == role && state.Fields["role-description"] == state.RoleDescriptions[role], "Role editor did not follow selection");
    Require(Draw(state).Count(h => h.Action == "role-member") == state.MembersInRole.Count(), "Role member list did not follow selection");
}
Click(state, "role", "战争铁匠"); Require(Find(state, "delete-role").Enabled, "Management role deletion must use confirmation");
Click(state, "delete-role"); Require(state.Modal == "roles-delete" && state.RoleDescriptions.ContainsKey("战争铁匠"), "Deletion happened before confirmation"); Click(state, "close");
Click(state, "role", "前线督导");
foreach (string channel in DemoState.ChannelNames.Where(ch => state.Switches.GetValueOrDefault("role-channel:" + ch))) Click(state, "toggle", "role-channel:" + channel);
Require(Find(state, "save-role").Enabled, "Role without channel restrictions cannot be saved");
Click(state, "toggle", "role-channel:全体广播"); Click(state, "save-role");
Require(state.RoleChannels["前线督导"].SetEquals(new[] { "全体广播" }) && state.ChannelRoles["全体广播"].Contains("前线督导") && !state.ChannelRoles["公共频道"].Contains("前线督导"), "Role/channel authorization did not synchronize");
Click(state, "role-member", "青山"); Click(state, "remove-role-member"); Require(!state.MemberRoles["青山"].Contains("前线督导"), "Removing member role failed");
Click(state, "role", "后勤辎重队"); Click(state, "delete-role"); Click(state, "confirm-delete-role"); Require(!state.RoleDescriptions.ContainsKey("后勤辎重队") && state.SelectedRole == "战争铁匠", "Delete role failed");
state.AdminChannel = "指挥频道"; state.Page = "lobby";
Click(state, "new-channel"); Require(state.Modal == "edit" && state.EditRoles.Count == 0 && Find(state, "save-channel").Enabled, "New channel must allow everyone");
Click(state, "bind-panel", "roles"); Click(state, "bind-role", "战争铁匠"); Click(state, "bind-ok");
Click(state, "save-channel"); Require(state.Modal == "", "New channel dialog did not close");
state.Activate(new Hit { Action = "edit-channel", Enabled = true });
Click(state, "bind-panel", "roles");
foreach (string role in state.EditRoles.ToArray()) Click(state, "bind-role", role);
Require(Find(state, "save-channel").Enabled, "Public channel cannot be saved");
Click(state, "save-channel");
Require(state.ChannelRoles[state.AdminChannel].Count == 0 && state.RoleChannels.Values.All(channels => !channels.Contains(state.AdminChannel)), "Public channel left role restrictions behind");
state.Activate(new Hit { Action = "edit-channel", Enabled = true }); Require(state.EditRoles.Count == 0, "Public channel restrictions did not persist");
Click(state, "bind-panel", "roles"); Click(state, "bind-role", "战争铁匠"); Click(state, "bind-ok"); Click(state, "save-channel");
Require(state.ChannelRoles[state.AdminChannel].SetEquals(new[] { "战争铁匠" }), "Channel role save failed");
state.Activate(new Hit { Action = "edit-channel", Enabled = true }); Require(state.EditRoles.SetEquals(new[] { "战争铁匠" }), "Channel role checkboxes did not reload"); Click(state, "close");
state.AdminChannel = "全体广播"; state.Activate(new Hit { Action = "edit-channel", Enabled = true }); Require(state.Choices["kind"] == "broadcast" && !Find(state, "bind-panel", "broadcasts").Enabled, "Broadcast channel must not bind broadcasts"); Click(state, "close");
// Plain, Shift, Ctrl, reverse range, and right-click preserve the intended selection.
var selection = DemoState.Fixture("lobby");
selection.Activate(Find(selection, "member", "秋风")); Require(selection.SelectedMembers.SetEquals(new[] { 1 }), "Plain click did not replace selection");
selection.Activate(Find(selection, "member", "白露"), shift: true); Require(selection.SelectedMembers.SetEquals(new[] { 1, 2, 3, 4 }), "Shift range failed");
selection.Activate(Find(selection, "member", "远航"), control: true); selection.Activate(Find(selection, "member", "栗子"), control: true);
Require(selection.SelectedMembers.SetEquals(new[] { 1, 3, 4, 5 }), "Ctrl add/remove failed");
selection.ContextMenu(Find(selection, "member", "秋风"), new PointF(950, 690));
Require(selection.SelectedMembers.SetEquals(new[] { 1, 3, 4, 5 }), "Right click lost multi-selection");
Require(selection.MenuItems.Select(i => i.Text).SequenceEqual(new[] { "授予身份 ▸", "禁言", "解除禁言", "移出服务器", "封禁 24 小时", "强制移动到…" }), "Member menu ordering incorrect");
Click(selection, "grant-menu"); Require(selection.MenuItems.Select(item => item.Value).SequenceEqual(DemoState.RoleNames), "Grant submenu role names incorrect"); Require(selection.MenuItems.Count == 4 && selection.ParentMenuItems.Count == 6 && Draw(selection).Count == 10, "Grant role submenu missing");
Click(selection, "grant-menu"); Require(selection.MenuItems.Count == 4 && selection.ParentMenuItems.Count == 6, "Reopening grant submenu lost parent");
Click(selection, "grant-role", "战争铁匠");
Require(selection.SelectedMembers.All(i => selection.MemberRoles[selection.Members[i].Name].Contains("战争铁匠")) && !selection.MemberRoles["栗子"].Contains("战争铁匠"), "Batch grant affected wrong members");
selection.Activate(Find(selection, "member", "秋风"), shift: true); Require(selection.SelectedMembers.SetEquals(new[] { 1, 2 }), "Reverse Shift range failed");
selection.ContextMenu(Find(selection, "member", "星河"), new PointF(950, 690)); Require(selection.SelectedMembers.SetEquals(new[] { 11 }), "Unselected right click must select member"); selection.CloseMenu();
Click(selection, "channel", "全体广播"); Require(selection.Page == "broadcast", "Broadcast selection must switch view");
selection.BroadcastBusy = true; selection.ContextMenu(Find(selection, "channel", "指挥频道"), new PointF(10, 100));
Require(selection.MenuItems.Any(i => i.Action == "join-listen" && !i.Enabled && i.Text.Contains("广播进行中，独占")), "Broadcast exclusivity not explained");
selection.CloseMenu();
state.ContextMenu(Find(state, "member", "秋风"), new PointF(950, 690)); Draw(state); Click(state, "punish", "移出服务器"); Require(state.Modal == "confirm", "Missing punishment confirmation"); state.Escape();
state.ContextMenu(Find(state, "member", "秋风"), new PointF(950, 690)); Click(state, "move"); Require(Draw(state).Count == 3, "Move submenu missing"); Click(state, "menu-action", "公共频道"); Require(state.MenuKey == "", "Move menu did not close");
state.ContextMenu(Find(state, "channel", "公共频道"), new PointF(10, 100)); Click(state, "leave");
state.ContextMenu(Find(state, "channel", "公共频道"), new PointF(10, 100)); Click(state, "join-listen"); Require(state.MenuKey == "", "Channel menu did not close");
state.Page = "broadcast"; state.Selected = "全体广播"; Draw(state); Click(state, "modal", "upload"); Click(state, "upload"); Require(state.Sliders["upload"] == 100, "Upload must show local progress"); Click(state, "close");
Click(state, "modal", "disconnect"); Click(state, "reconnect"); Require(state.Modal == "", "Reconnect did not close modal");
Click(state, "page", "settings"); Click(state, "toggle", "auto"); Require(state.Switches["auto"], "Settings switch failed"); Click(state, "logout"); Require(state.Modal == "login", "Logout must show login"); Click(state, "connect");
state.Admin = false; state.ContextMenu(Find(state, "member", "秋风"), new PointF(950, 690)); Require(Draw(state).All(h => !h.Enabled), "Disabled context entries enabled");
var disabled = Draw(state).First(); string before = state.Toast; state.Activate(disabled); Require(state.Toast == before, "Disabled entry activated"); state.CloseMenu();
foreach (string screen in DemoState.Screens)
{
    var request = RenderRequest.Parse(["--render", "test.png", "960x700", "1", "demo", "--screen", screen]); Require(request.Screen == screen, "Render CLI screen failed");
}
foreach (string[] invalid in new[] { new[] { "--render", "test.png", "960x699", "1", "demo", "--screen", "vr" }, new[] { "--render", "test.png", "1120x760", "1", "invalid", "--screen", "lobby" } })
{
    bool rejected = false; try { RenderRequest.Parse(invalid); } catch (ArgumentException) { rejected = true; } Require(rejected, "Unsafe/undersized render request accepted");
}
// V4: last-management deletion is blocked even if invoked without a button.
var protectedRole = DemoState.Fixture("roles");
Click(protectedRole, "role", "战争铁匠"); Click(protectedRole, "delete-role");
Require(Draw(protectedRole).Count == 1 && Find(protectedRole, "close").Label == "知道了", "Last management role dialog must have only acknowledgement");
protectedRole.Activate(new Hit { Action = "confirm-delete-role", Enabled = true });
Require(protectedRole.RoleAdmins.ContainsKey("战争铁匠"), "Last management role deleted through state handler");
Click(protectedRole, "close");
Click(protectedRole, "new-role"); string createdRole = protectedRole.SelectedRole;
Require(!protectedRole.RoleAdmins[createdRole] && protectedRole.RoleChannels[createdRole].Count == 0, "New role inherited permissions");
protectedRole.Fields["role-name"] = "增援队"; Click(protectedRole, "toggle", "role-admin"); Click(protectedRole, "save-role");
Click(protectedRole, "role", "战争铁匠"); Click(protectedRole, "delete-role"); Click(protectedRole, "confirm-delete-role");
Require(!protectedRole.RoleAdmins.ContainsKey("战争铁匠") && protectedRole.RoleAdmins[createdRole], "Management role deletion with successor failed");
protectedRole.Page = "lobby"; protectedRole.SelectMember("松涛");
protectedRole.ContextMenu(Find(protectedRole, "member", "松涛"), new PointF(950, 690)); Click(protectedRole, "grant-menu");
Require(protectedRole.MenuItems.Any(item => item.Value == createdRole), "Created role missing from grants");
Click(protectedRole, "grant-role", createdRole);
protectedRole.ContextMenu(Find(protectedRole, "member", "松涛"), new PointF(950, 690)); Click(protectedRole, "grant-menu");
Require(protectedRole.MenuItems.Single(item => item.Value == createdRole).Text.StartsWith("✓ "), "Granted role lacks check mark");
protectedRole.CloseMenu(); protectedRole.MemberRoles["指挥官"].Clear();
Require(protectedRole.OwnRole == "无身份", "Own role did not reflect removal");
var identityCanvas = new CheckingCanvas();
using (var scene = new Scene(identityCanvas, new Size(960, 700), 1, protectedRole)) PrototypeScene.Draw(scene, protectedRole);
Require(identityCanvas.Texts.Contains("无身份") && identityCanvas.Texts.Contains("指挥官 · 无身份"), "Role-less identities missing from roster/top bar");
var audioPrefsPath = Path.Combine(Path.GetTempPath(), "vtr-ui-audio-" + Guid.NewGuid() + ".cfg");
try
{
    var config = new VTR.Config.AppConfig { RememberLogin = false, TemporaryChannels = ["red", "blue"] };
    var cueState = DemoState.Fixture("vr");
    var preferences = new LocalPreferences(config, cueState); preferences.Load();
    foreach (var width in new[] { 960, 1120, 1680 })
    foreach (var height in new[] { 700, 760 })
    foreach (var unavailable in new[] { false, true })
    {
        cueState.VrUnavailable = unavailable; cueState.VrNeedsElevation = unavailable;
        var hits = Draw(cueState, width, height);
        Require(hits.All(h => h.Action != "temporary-sound" && h.Value != "temp-feedback"), "Legacy cue controls must not appear");
        Require(hits.Count(h => h.Action == "delete-temporary" && h.Enabled) == 2, "Both temporary delete buttons must remain clickable");
        var canvas = new CheckingCanvas();
        using var scene = new Scene(canvas, new Size(width, height), 1, cueState); PrototypeScene.Draw(scene, cueState);
        var recognition = canvas.TextBounds.Where(t => t.Text.StartsWith("当前识别") || t.Text.StartsWith("→ 发射")).ToArray();
        Require(recognition.Length == 2 && recognition.All(t => t.Bounds.Bottom <= height - 28), "Recognition must remain above footer");
        var radioEffect = hits.Single(h => h.Action == "radio-effect");
        Require(recognition.All(t => t.Bounds.Top > radioEffect.Bounds.Bottom), "Recognition overlaps radio effect button");
        Require(canvas.TextBounds.Where(t => t.Text.StartsWith("SteamVR 未运行")).All(t => recognition.All(r => !r.Bounds.IntersectsWith(t.Bounds))), "SteamVR notice overlaps recognition");
    }
    // 未加入但可进入且可发射的语音频道也必须能添加到临时频道菜单。
    var tempMenuLive = DemoState.Fixture("vr");
    tempMenuLive.TemporaryChannels.Clear();
    tempMenuLive.Live = new AppState
    {
        Connected = true,
        Channels =
        [
            new() { Id = "joined", Name = "指挥频道", Kind = "voice", CanEnter = true, CanTransmit = true },
            new() { Id = "unjoined", Name = "后勤频道", Kind = "voice", CanEnter = true, CanTransmit = true },
            new() { Id = "rxonly", Name = "只收频道", Kind = "voice", CanEnter = true, CanTransmit = false },
            new() { Id = "bcst", Name = "全体广播", Kind = "broadcast", CanEnter = true, CanTransmit = true },
        ],
        Listening = ["joined"],
        TxChannelId = "joined",
        PendingOperation = "select",
        PendingChannelId = "unjoined",
        TxMediaReady = false,
    };
    using (var liveVrScene = new Scene(new CheckingCanvas(), new Size(1120, 760), 1, tempMenuLive))
    {
        PrototypeScene.Draw(liveVrScene, tempMenuLive);
        var menuBtn = liveVrScene.Hits.Single(h => h.Action == "temporary-menu");
        tempMenuLive.Activate(menuBtn);
        Require(tempMenuLive.MenuItems.Select(m => m.Value).SequenceEqual(["joined", "unjoined"]),
            "Temporary menu must include both joined and unjoined transmittable voice channels");
    }
    tempMenuLive.CloseMenu();
    tempMenuLive.Page = "lobby";
    var liveLobbyCanvas = new CheckingCanvas();
    using (var liveLobbyScene = new Scene(liveLobbyCanvas, new Size(1120, 760), 1, tempMenuLive))
    {
        PrototypeScene.Draw(liveLobbyScene, tempMenuLive);
        Require(liveLobbyCanvas.Texts.Contains("[切换中]") && liveLobbyCanvas.Texts.Contains("[连接中]"),
            "Live lobby must render switching and connecting channel states");
    }
    var pans = DemoState.Fixture("lobby");
    pans.Live = new AppState();
    pans.Live.Channels.AddRange([new() { Id = "red", Name = "Red", Kind = "voice", CanEnter = true }, new() { Id = "blue", Kind = "voice" }, new() { Id = "broadcast", Kind = "broadcast" }]);
    pans.Live.Listening.UnionWith(["red", "blue", "broadcast"]);
    var panPreferences = new LocalPreferences(config, pans); panPreferences.Load();
    foreach (var pan in new[] { "left", "center", "right" })
    {
        pans.ContextMenu(new Hit { Action = "channel", Value = "red" }, new PointF(950, 690));
        Require(pans.MenuItems.Count(i => i.Action == "channel-pan") == 3 && pans.MenuItems.Count(i => i.Action == "channel-pan" && i.Text.StartsWith("✓ ")) == 1, "Pan menu must mark exactly one choice");
        Click(pans, "channel-pan", "red|" + pan); panPreferences.SaveAudioPreferences(audioPrefsPath);
        Require(VTR.Config.AppConfig.Load(audioPrefsPath).ChannelPans["red"] == pan, "Pan must persist locally");
        pans.ContextMenu(new Hit { Action = "channel", Value = "red" }, new PointF(950, 690));
        Require(pans.MenuItems.Single(i => i.Value == "red|" + pan).Text.StartsWith("✓ "), "Selected pan check mark incorrect"); pans.CloseMenu();
    }
    foreach (var id in new[] { "broadcast", "missing", "blue" })
    {
        if (id == "blue") pans.Live.Listening.Remove(id);
        pans.ContextMenu(new Hit { Action = "channel", Value = id }, new());
        Require(pans.MenuItems.All(i => i.Action != "channel-pan"), "Invalid channel must not offer pan");
        pans.Activate(new Hit { Action = "channel-pan", Value = id + "|left" });
        Require(!pans.ChannelPans.ContainsKey(id), "Stale/ineligible pan action must be rejected");
    }
    // Global default and per-channel overrides are local preferences, including explicit off.
    var effects = DemoState.Fixture("settings");
    var effectConfig = new VTR.Config.AppConfig { RememberLogin = false };
    var effectPreferences = new LocalPreferences(effectConfig, effects); effectPreferences.Load();
    Require(effects.RadioEffect == "off" && effectConfig.RadioEffectChannels.Count == 0, "Radio defaults must be off with no overrides");
    foreach (var preset in new[] { "walkie", "combine", "off" })
    {
        Click(effects, "radio-effect"); effectPreferences.SaveAudioPreferences(audioPrefsPath);
        Require(effects.RadioEffect == preset && VTR.Config.AppConfig.Load(audioPrefsPath).RadioEffect == preset, "Settings cycle must persist global radio preset");
    }
    effects.Page = "vr";
    Click(effects, "radio-effect"); effectPreferences.SaveAudioPreferences(audioPrefsPath);
    Require(effectConfig.RadioEffect == "walkie", "Radio cycle beside announcements must use the same global preference");
    effects.RadioEffect = "combine"; effectPreferences.Load();
    Require(effects.RadioEffect == "walkie", "Reload/cancel must restore saved radio default");
    effects.RadioEffect = "combine"; effectPreferences.SaveSettings(audioPrefsPath);
    Require(VTR.Config.AppConfig.Load(audioPrefsPath).RadioEffect == "combine", "Settings save must persist radio default");
    effects.Page = "lobby"; effects.Live = pans.Live;
    foreach (var preset in new[] { "off", "walkie", "combine" })
    {
        effects.ContextMenu(new Hit { Action = "channel", Value = "red" }, new PointF(950, 690));
        Click(effects, "channel-effect", "red|" + preset); effectPreferences.SaveAudioPreferences(audioPrefsPath);
        Require(VTR.Config.AppConfig.Load(audioPrefsPath).RadioEffectChannels["red"] == preset, "Channel effect must survive config round trip");
        effects.ContextMenu(new Hit { Action = "channel", Value = "red" }, new PointF(950, 690));
        Require(effects.MenuItems.Single(i => i.Action == "channel-effect" && i.Text.StartsWith("✓ ")).Value == "red|" + preset,
            "Exactly the effective channel preset must be checked");
        Draw(effects); effects.CloseMenu();
    }
    effects.RadioEffectChannels.Clear(); effectPreferences.Load();
    Require(effects.RadioEffectChannels["red"] == "combine", "Preference loading must restore channel overrides");
    foreach (var json in new[] { "broken", "[]", "null", "{\"red\":123}" })
    {
        File.WriteAllText(audioPrefsPath, "radio_effect_channels=" + json + "\nradio_effect=walkie\nchannel_pans={\"red\":\"left\"}\n");
        var loaded = VTR.Config.AppConfig.Load(audioPrefsPath);
        Require(loaded.RadioEffectChannels.Count == 0 && loaded.RadioEffect == "walkie" && loaded.ChannelPans["red"] == "left",
            "Bad override JSON must fall back without losing subsequent preferences");
    }
    File.WriteAllText(audioPrefsPath, "radio_effect=unknown\n");
    Require(VTR.Config.AppConfig.Load(audioPrefsPath).RadioEffect == "off", "Invalid global preset must fall back to off");
}
finally { File.Delete(audioPrefsPath); }
// VR 覆层设置与校准弹窗：覆盖四档分辨率、管理员/普通用户权限与全部三页签，确保零重叠与合法字号。
foreach (var (width, height, scale) in new[] { (1120, 760, 1f), (1680, 1140, 1.5f), (960, 700, 1f), (1440, 1050, 1.5f) })
foreach (bool admin in new[] { true, false })
foreach (string tab in new[] { "basic", "wrist", "debug" })
{
    var ovl = DemoState.Fixture("vr");
    ovl.Admin = admin;
    ovl.OverlayTab = tab;
    ovl.Open("vr-overlay");
    var ovlHits = Draw(ovl, width, height, scale);
    if (!admin) Require(!ovlHits.Any(h => h.Action == "ovl-tab" && h.Value == "debug"), "Non-admin must not see overlay debug tab");
    foreach (var hit in ovlHits.Where(h => h.Enabled && h.Action is not ("field" or "slider")))
    {
        var copy = DemoState.Fixture("vr");
        copy.Admin = admin;
        copy.OverlayTab = tab;
        copy.Open("vr-overlay");
        copy.Activate(hit);
        Require(copy.LastAction.Length > 0, "Unresponsive overlay calibration button: " + hit.Label);
    }
}
Console.WriteLine($"V4_CHECK assertions={checks} failures=0");

Console.WriteLine($"PASS {checks} layout and interaction assertions");
sealed class CheckingCanvas : ICanvas
{
    public readonly List<string> Texts = [];
    public readonly List<(string Text, RectangleF Bounds)> TextBounds = [];
    float width, height;
    public void Begin(Size size, float scale, Color color) { width = size.Width / scale; height = size.Height / scale; }
    void Check(RectangleF b)
    {
        if (b.Width < 0 || b.Height < 0 || b.Left < 0 || b.Top < 0 || b.Right > width + .01 || b.Bottom > height + .01) throw new InvalidOperationException("Drawing outside canvas: " + b);
    }
    public void Rectangle(RectangleF bounds, Color? fill, Color? stroke) => Check(bounds);
    public void Ellipse(RectangleF bounds, Color? fill, Color? stroke) => Check(bounds);
    public void Line(PointF start, PointF end, Color color) { }
    public void Text(string text, RectangleF bounds, float size, Color color) { Texts.Add(text); TextBounds.Add((text, bounds)); Check(bounds); if (size is not (12 or 14 or 20)) throw new InvalidOperationException("Invalid font size"); }
}
