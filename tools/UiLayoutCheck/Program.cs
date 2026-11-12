using System.Drawing;
using VTR.UI;
int checks = 0;
void Require(bool condition, string message) { checks++; if (!condition) throw new InvalidOperationException(message); }
List<Hit> Draw(PrototypeState state, int width = 960, int height = 700, float scale = 1)
{
    using var scene = new Scene(new CheckingCanvas(), new Size(width, height), scale, state);
    PrototypeScene.Draw(scene, state);
    foreach (var h in scene.Hits) Require(h.Bounds.Width > 0 && h.Bounds.Height > 0 && h.Bounds.Left >= 0 && h.Bounds.Top >= 0 && h.Bounds.Right <= scene.Width && h.Bounds.Bottom <= scene.Height - 28, $"Out of bounds: {state.Page}/{state.Modal} {h.Label}");
    for (int i = 0; i < scene.Hits.Count; i++) for (int j = i + 1; j < scene.Hits.Count; j++) Require(!scene.Hits[i].Bounds.IntersectsWith(scene.Hits[j].Bounds), $"Overlap: {state.Page}/{state.Modal}: {scene.Hits[i].Label}/{scene.Hits[j].Label}");
    return scene.Hits;
}
Hit Find(PrototypeState s, string action, string value = "") => Draw(s).First(h => h.Action == action && (value.Length == 0 || h.Value == value));
void Click(PrototypeState s, string action, string value = "")
{
    var hit = Find(s, action, value); s.Activate(hit);
    Require(s.Toast == "已点击：" + hit.Label && s.ToastUntil > DateTime.UtcNow, "Missing click toast: " + action);
}
foreach (var (width, height, scale) in new[] { (1120, 760, 1f), (1680, 1140, 1.5f), (960, 700, 1f), (1440, 1050, 1.5f) })
foreach (string screen in PrototypeState.Screens.Concat(new[] { "edit" }))
foreach (bool admin in new[] { true, false })
{
    var s = screen == "edit" ? PrototypeState.Fixture("lobby") : PrototypeState.Fixture(screen); s.Admin = admin;
    if (screen == "edit") s.Open("edit");
    var hits = Draw(s, width, height, scale);
    if (!admin) Require(!hits.Any(h => h.Action == "page" && h.Value == "admin"), "Admin tab leaked");
    if (s.Modal.Length > 0) Require(!hits.Any(h => h.Action is "page" or "channel" or "member"), "Modal leaked background interaction");
    foreach (var hit in hits.Where(h => h.Enabled && h.Action is not ("field" or "slider")))
    {
        var copy = screen == "edit" ? PrototypeState.Fixture("lobby") : PrototypeState.Fixture(screen);
        if (screen == "edit") copy.Open("edit");
        copy.Activate(hit); Require(copy.Toast == "已点击：" + hit.Label, "Unresponsive button: " + hit.Label);
    }
}
// Regression coverage for the second prototype correction pass.
var relationship = PrototypeState.Fixture("lobby");
Require(relationship.Members.Count == 12 && relationship.ChannelCount("全体广播") == 3 && relationship.ChannelCount("公共频道") == 6 && relationship.ChannelCount("指挥频道") == 0 && relationship.ChannelCount("—") == 3, "Member and channel totals disagree");
Require(relationship.Occupancy == 6 && Draw(relationship).Count(h => h.Action == "member") == 12, "Capacity or visible roster count disagrees");
Require(Enumerable.Range(0, 12).All(i => new[] { "发射中", "收听", "空闲", "已禁言" }.Contains(relationship.MemberStatus(i))), "Missing/invalid member status");
Require(Enumerable.Range(9, 3).All(i => relationship.MemberChannel(i) == "—" && relationship.MemberStatus(i) == "空闲"), "Unjoined member fixture disagrees");
var overflowing = PrototypeState.Fixture("lobby");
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
var vrFixture = PrototypeState.Fixture("vr");
Require(vrFixture.Choices["left-1"] == "PTT" && vrFixture.Choices["left-2"] == "上一" && vrFixture.Choices["left-3"] == "下一" && vrFixture.Choices["right-1"] == "PTT" && vrFixture.Choices["right-2"] == "下一" && vrFixture.Choices["right-3"] == "无", "Hand mapping fixture is incorrect");
foreach (string option in new[] { "关", "提示音", "简称", "全名", "提示音+简称" })
{
    Click(vrFixture, "radio", "announce|" + option);
    Require(vrFixture.Choices["announce"] == option, "Announcement choice did not replace previous choice");
}
var state = PrototypeState.Fixture("login");
foreach (string auth in new[] { "令牌", "账号", "匿名" }) { Click(state, "radio", "auth|" + auth); Require(state.Choices["auth"] == auth, "Auth tab failed"); Draw(state); }
Click(state, "test"); Click(state, "modal", "error"); Require(state.Modals.Count == 2, "Error must stack over login"); state.Escape(); Require(state.Modal == "login", "ESC did not close top modal");
Click(state, "connect"); Require(state.Modal == "", "Connect did not close login"); state.Escape(); Require(state.Page == "lobby", "ESC changed main view");
foreach (string page in new[] { "broadcast", "vr", "admin", "settings", "lobby" }) { Click(state, "page", page); Require(state.Page == page, "Page did not switch"); }
Click(state, "dropdown", "input"); Require(state.MenuItems.Count == 3, "Device menu needs three options"); Click(state, "choose", "input|USB 麦克风"); Require(state.Choices["input"] == "USB 麦克风" && state.MenuKey == "", "Dropdown selection failed");
Click(state, "page", "vr"); Require(Draw(state).Count(h => h.Action == "dropdown") == 8, "Need four mapping rows for each hand");
Click(state, "dropdown", "right-3"); Click(state, "choose", "right-3|PTT"); Require(state.Choices["right-3"] == "PTT", "Mapping selection failed");
Click(state, "emergency"); Click(state, "emergency"); Require(!state.Emergency, "Emergency toggle failed");
state.Target = "全体广播"; Require(Draw(state).Where(h => h.Action == "switch-channel").All(h => !h.Enabled), "Broadcast switching not disabled");
foreach (var slider in Draw(state).Where(h => h.Action == "slider"))
{
    state.Drag(slider, slider.Bounds.Left - 100); Require(state.Sliders[slider.Value] == slider.Min, "Slider minimum failed");
    state.Drag(slider, slider.Bounds.Right + 100); Require(state.Sliders[slider.Value] == slider.Max, "Slider maximum failed");
}
Click(state, "page", "admin"); Click(state, "toggle", "grant-0-tx"); Require(state.Switches["grant-0-listen"], "Transmit must enable listen");
Click(state, "toggle", "grant-0-listen"); Require(!state.Switches["grant-0-tx"], "Disabling listen must disable transmit");
Click(state, "admin-channel", "全体广播"); Require(Draw(state).Where(h => h.Value.StartsWith("binding-")).All(h => !h.Enabled), "Broadcast bindings enabled");
Click(state, "new-channel"); Require(state.Modal == "edit", "Missing editor modal"); Click(state, "close");
state.ContextMenu(Find(state, "member", "秋风"), new PointF(950, 690)); Draw(state); Click(state, "punish", "移出服务器"); Require(state.Modal == "confirm", "Missing punishment confirmation"); state.Escape();
state.ContextMenu(Find(state, "member", "秋风"), new PointF(950, 690)); Click(state, "move"); Require(Draw(state).Count == 3, "Move submenu missing"); Click(state, "menu-action", "公共频道"); Require(state.MenuKey == "", "Move menu did not close");
state.ContextMenu(Find(state, "channel", "公共频道"), new PointF(10, 100)); Click(state, "leave");
state.ContextMenu(Find(state, "channel", "公共频道"), new PointF(10, 100)); Click(state, "join-listen"); Require(state.MenuKey == "", "Channel menu did not close");
Click(state, "page", "broadcast"); Click(state, "modal", "upload"); Click(state, "upload"); Require(state.Sliders["upload"] == 100, "Upload must show local progress"); Click(state, "close");
Click(state, "modal", "disconnect"); Click(state, "reconnect"); Require(state.Modal == "", "Reconnect did not close modal");
Click(state, "page", "settings"); Click(state, "toggle", "auto"); Require(state.Switches["auto"], "Settings switch failed"); Click(state, "logout"); Require(state.Modal == "login", "Logout must show login"); Click(state, "connect");
state.Admin = false; state.ContextMenu(Find(state, "member", "秋风"), new PointF(950, 690)); Require(Draw(state).All(h => !h.Enabled), "Disabled context entries enabled");
var disabled = Draw(state).First(); string before = state.Toast; state.Activate(disabled); Require(state.Toast == before, "Disabled entry activated"); state.CloseMenu();
foreach (string screen in PrototypeState.Screens)
{
    var request = RenderRequest.Parse(["--render", "test.png", "960x700", "1", "demo", "--screen", screen]); Require(request.Screen == screen, "Render CLI screen failed");
}
foreach (string[] invalid in new[] { new[] { "--render", "test.png", "960x699", "1", "demo", "--screen", "vr" }, new[] { "--render", "test.png", "1120x760", "1", "api", "--screen", "lobby" } })
{
    bool rejected = false; try { RenderRequest.Parse(invalid); } catch (ArgumentException) { rejected = true; } Require(rejected, "Unsafe/undersized render request accepted");
}
Console.WriteLine($"PASS {checks} layout and interaction assertions");
sealed class CheckingCanvas : ICanvas
{
    float width, height;
    public void Begin(Size size, float scale, Color color) { width = size.Width / scale; height = size.Height / scale; }
    void Check(RectangleF b)
    {
        if (b.Width < 0 || b.Height < 0 || b.Left < 0 || b.Top < 0 || b.Right > width + .01 || b.Bottom > height + .01) throw new InvalidOperationException("Drawing outside canvas: " + b);
    }
    public void Rectangle(RectangleF bounds, Color? fill, Color? stroke) => Check(bounds);
    public void Ellipse(RectangleF bounds, Color? fill, Color? stroke) => Check(bounds);
    public void Line(PointF start, PointF end, Color color) { }
    public void Text(string text, RectangleF bounds, float size, Color color) { Check(bounds); if (size is not (12 or 14 or 20)) throw new InvalidOperationException("Invalid font size"); }
}
