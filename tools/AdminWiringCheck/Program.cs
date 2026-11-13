using System.Diagnostics;
using System.Drawing;
using System.Net;
using System.Text;
using System.Text.Json;
using VTR.Config;
using VTR.Services;
using VTR.UI;

int checks = 0;
void Check(bool ok, string message) { checks++; if (!ok) throw new Exception(message); }
using var bridge = new Bridge();
using var client = new ControlClient(new Transport(bridge)) { BaseUrl = "http://asgi.test" };
var app = new AppState(); var shell = new ShellState { Live = app };
await using var session = new SessionController(client, app, delay: (_, ct) => Task.Delay(Timeout.Infinite, ct));
string toast = ""; session.Toast += text => toast = text;
session.Changed += () => LiveShell.Sync(shell, app);
var actions = new AdminActions(shell, app, session, text => toast = text);
async Task Click(string action, string value = "") => Check(await actions.ActivateAsync(new Hit { Action = action, Value = value }), "Unwired action: " + action);
Check(await session.ConnectAsync(client.BaseUrl, "账号", "管理员", "", "admin", "password"), "Admin login failed: " + app.Error + " requests=" + string.Join(",", bridge.Requests.Select(r => r.Path)));
Check(app.Administration != null && app.Roles.Any(r => r.IsAdmin), "Full role/directory snapshot missing");
// 同一账号多开合并成一行；不同账号即使同名也各占一行
Check(shell.Members.Count(m => shell.MemberLabel(m.Name) == "同名成员") == 2,
      "Presence roster should merge multi-open sessions per account");
string originalAdmin = app.Roles.Single(r => r.IsAdmin).Id;
string channelId = app.Channels.First(c => c.Kind == "voice").Id;
await Click("new-role");
shell.Fields["role-name"] = "新角色"; shell.Fields["role-description"] = "来自实际控件";
shell.Switches["role-channel:" + channelId] = true;
await session.RefreshNowAsync();
Check(shell.NewRoleDraft && shell.Fields["role-name"] == "新角色" && shell.Switches["role-channel:" + channelId], "Polling discarded draft");
await Click("save-role");
string rid = shell.SelectedRole;
Check(!shell.NewRoleDraft && app.Roles.Single(r => r.Id == rid).Channels.Contains(channelId), "Create lost channel checkbox");
shell.Fields["role-name"] = "重命名"; shell.Fields["role-description"] = "保存描述";
await Click("save-role"); await session.RefreshNowAsync(); await Click("role", rid);
Check(shell.Fields["role-name"] == "重命名" && shell.Fields["role-description"] == "保存描述" && shell.Switches["role-channel:" + channelId], "Role update did not persist");
// 同名但不同账号：名单按账号一行（同一账号的多开已合并）
// 频道编辑窗口的绑定按钮必须是真动作（曾经被 command 名单吞掉，看起来像假按钮）。
shell.AdminChannel = channelId;
await Click("edit-channel"); Check(shell.Modal == "edit", "Edit channel did not open the editor");
await Click("bind-panel", "roles"); Check(shell.BindPanel == "roles", "Role binding panel did not open");
string bindRole = app.Roles.First(r => r.Id != shell.SelectedRole).Id;
await Click("bind-role", bindRole); Check(shell.EditRoles.Contains(bindRole), "Role binding checkbox did not stick");
await Click("bind-ok"); Check(shell.BindPanel == "", "Role binding panel did not close");
shell.Activate(new Hit { Action = "close", Enabled = true }); Check(shell.Modal == "", "Editor did not close");
var identities = shell.Members.Where(m => shell.MemberLabel(m.Name) == "同名成员").Select(m => m.Name).ToArray();
Check(identities.Length == 2, "Presence roster should keep distinct accounts, not sessions");
shell.SelectMember(identities[0]); shell.SelectMember(identities[1], control: true);
shell.ContextMenu(new Hit { Action = "member", Value = identities[1] }, new(10, 10));
Check(shell.SelectedMembers.Count == 2 && shell.MenuItems.Any(m => m.Action == "grant-menu"), "Context menu destroyed batch selection");
await Click("grant-menu"); Check(shell.MenuItems.Count == app.Roles.Count, "Grant menu omitted roles");
int before = bridge.Requests.Count;
await Click("grant-role", rid);
var grantRequests = bridge.Requests.Skip(before).Where(r => r.Path.StartsWith("/api/roles/") && r.Path.EndsWith("/members") && r.Method == "POST").ToArray();
Check(grantRequests.Length == 1 && grantRequests[0].Body.GetProperty("user_ids").GetArrayLength() == 2, "Batch grant did not deduplicate user IDs in one request: " + toast + " selected=" + shell.SelectedMembers.Count + " requests=" + string.Join(",", bridge.Requests.Skip(before).Select(r => r.Method + " " + r.Path)));
Check(app.Roles.Single(r => r.Id == rid).Members.Order().SequenceEqual(new[] { "user", "user2" }), "Grant hit wrong accounts");
shell.ContextMenu(new Hit { Action = "member", Value = identities[0] }, new(10, 10)); await Click("grant-menu");
Check(shell.MenuItems.Single(m => m.Value == rid).Text.StartsWith("✓ "), "Held role isn't checked");
await Click("grant-role", rid);
Check(app.Roles.Single(r => r.Id == rid).Members.Length == 0, "Unchecking did not revoke batch");
await Click("grant-role", rid); await Click("role", rid);
Check(shell.MembersInRole.Count() == 2 && shell.MembersInRole.All(m => shell.MemberLabel(m) == "同名成员"), "Role members aren't resolved to callsigns");
shell.RoleMember = "user2"; await Click("remove-role-member");
Check(app.Roles.Single(r => r.Id == rid).Members.SequenceEqual(new[] { "user" }), "Role panel removal failed");
await Click("role", originalAdmin); await Click("delete-role"); await Click("confirm-delete-role");
Check(toast == "这是最后一个管理角色，删除或取消管理权限后将无人能管理系统" && app.Connected && shell.Modal == "roles-delete", "409 reason wasn't preserved");
shell.CloseModal();
shell.Switches["role-admin"] = false; await Click("save-role");
Check(toast.Contains("最后一个管理角色") && app.Roles.Single(r => r.Id == originalAdmin).IsAdmin, "Last admin demotion succeeded");
await Click("new-channel");
shell.Fields["channel-name"] = "指挥"; shell.Fields["description"] = "限定角色"; shell.Fields["capacity"] = "17";
await Click("edit-role", rid); await Click("save-channel");
string cid = shell.AdminChannel;
Check(app.Channels.Single(c => c.Id == cid) is { Name: "指挥", Description: "限定角色", SoftLimit: 17 } && app.Channels.Single(c => c.Id == cid).RoleIds.SequenceEqual(new[] { rid }), "Channel creation lost fields/roles");
using var guest = new ControlClient(new Transport(bridge)) { BaseUrl = client.BaseUrl };
await guest.JoinAnonAsync("匿名");
Check((await guest.ChannelsAsync()).Single(c => c.Id == cid).CanEnter == false, "Guest didn't see denied channel");
Check(app.Channels.Single(c => c.Id == cid).CanEnter, "Admin bypass missing");
await session.RefreshNowAsync();
string anonymous = shell.Members.Single(m => shell.MemberLabel(m.Name) == "匿名").Name;
shell.SelectMember(anonymous); before = bridge.Requests.Count; await Click("grant-role", rid);
// 临时用户也可以被授予普通角色（客串），转正后才允许管理角色
Check(bridge.Requests.Count > before, "Temporary user grant should reach the server with its account id");
shell.SelectMember(identities[0]); shell.SelectMember(identities[1], shift: true);
Check(shell.SelectedMembers.Count >= 2, "Live Shift selection failed after refresh");
using var granted = new ControlClient(new Transport(bridge)) { BaseUrl = client.BaseUrl };
await granted.JoinAccountAsync("user", "password", "已获角色");
Check((await granted.ChannelsAsync()).Single(c => c.Id == cid).CanEnter, "Granted account cannot enter after reconnect");
await Click("edit-channel");
Check(shell.Fields["channel-name"] == "指挥" && shell.Fields["description"] == "限定角色" && shell.Fields["capacity"] == "17" && shell.EditRoles.SetEquals(new[] { rid }), "Editor didn't hydrate actual channel");
await Click("edit-role", rid); shell.Choices["kind"] = "broadcast";
await Click("save-channel");
var saved = app.Channels.Single(c => c.Id == cid);
Check(saved.Kind == "broadcast" && saved.RoleIds.Length >= 1,
      $"Broadcast must keep an admission role (kind={saved.Kind} roles=[{string.Join(",", saved.RoleIds)}] toast={toast})");
Check((await guest.ChannelsAsync()).Single(c => c.Id == cid).CanEnter == false, "Broadcast without the role must stay closed");
await Click("click", "delete-channel");
Check(shell.Modal == "channel-delete" && app.Channels.Any(c => c.Id == cid), "Delete didn't wait for confirmation");
shell.CloseModal(); Check(app.Channels.Any(c => c.Id == cid), "Cancel deleted channel");
await Click("click", "delete-channel"); await Click("confirm-delete-channel");
Check(app.Channels.All(c => c.Id != cid), "Delete didn't refresh list");
await Click("role", rid); await Click("delete-role"); await Click("confirm-delete-role");
Check(app.Roles.All(r => r.Id != rid), "Role deletion didn't refresh catalog");
// Service errors preserve local edits.
await Click("new-role"); shell.Fields["role-name"] = app.Roles.Single(r => r.Id == originalAdmin).Name;
string draftId = shell.SelectedRole; await Click("save-role");
Check(shell.NewRoleDraft && shell.SelectedRole == draftId && toast == "角色名已存在" && app.Connected, "409 lost role draft or disconnected session");
await Click("role", originalAdmin);
await Click("new-channel"); shell.Fields["channel-name"] = "Draft"; shell.Fields["capacity"] = "invalid";
before = bridge.Requests.Count; await Click("save-channel");
Check(bridge.Requests.Count == before && shell.Modal == "edit" && toast.Contains("正整数"), "Invalid capacity sent a request or lost draft");
shell.CloseModal();
// Exercise live-only list windows with more entries than fit the frozen layout.
for (int i = 0; i < 25; i++) app.Roles.Add(new() { Id = "overflow" + i, Name = "角色" + i });
for (int i = 0; i < 8; i++) app.Channels.Add(new() { Id = "channel" + i, Name = "频道" + i });
LiveShell.Sync(shell, app);
foreach (var page in new[] { "roles", "admin" })
{
    shell.Page = page;
    using var scene = new Scene(new Canvas(), new Size(960, 700), 1, shell);
    PrototypeScene.Draw(scene, shell);
    var footerMute = scene.Hits.Single(h => h.Action == "emergency" && h.Bounds.Top == 672);
    Check(footerMute.Bounds == new RectangleF(960 * .72f, 672, 960 * .16f, 28), "Emergency mute moved outside its footer slot");
    Check(scene.Hits.Where(h => h != footerMute).All(h => h.Bounds.Bottom <= 672), "Live list overflowed frozen layout");
    Check(!scene.Hits.SelectMany((a, i) => scene.Hits.Skip(i + 1).Where(b => a.Bounds.IntersectsWith(b.Bounds))).Any(), "Live list controls overlap");
}

shell.Page = "lobby";
shell.ContextMenu(new Hit { Action = "member", Value = identities[0] }, new(10, 600));
await Click("grant-menu"); shell.MenuScroll = 15;
using (var scene = new Scene(new Canvas(), new Size(960, 700), 1, shell))
{
    PrototypeScene.Draw(scene, shell);
    Check(scene.Hits.All(h => h.Bounds.Top >= 44 && h.Bounds.Bottom <= 672), "Grant menu overflowed viewport");
    Check(scene.Hits.Any(h => h.Value == "overflow24"), "Scrolled grant menu omitted final role");
}
shell.CloseMenu();

string directory = Path.Combine(Path.GetTempPath(), "vtr-admin-check-" + Guid.NewGuid());
Directory.CreateDirectory(directory);
try
{
    string cfgPath = Path.Combine(directory, "vtr.cfg");
    var config = new AppConfig { RememberLogin = false };
    var localShell = new ShellState(); var preferences = new LocalPreferences(config, localShell);
    preferences.Load(); preferences.LoadDevices(["Mic A", "Mic B"], ["Speaker"]);
    localShell.TemporaryChannels.Add("temporary-id");
    string warning = preferences.SaveMappings(cfgPath);
    Check(warning.Contains("未选择手柄") && !File.ReadAllText(cfgPath).Contains("temporary-id"), "Missing-hand row was persisted");
    localShell.Activate(new Hit { Action = "hand", Value = "temp:temporary-id:right" });
    localShell.Activate(new Hit { Action = "toggle", Value = "temp:temporary-id:trigger" });
    localShell.Activate(new Hit { Action = "toggle", Value = "temp:temporary-id:grip" });
    var oldMapping = preferences.Mapping; preferences.SaveMappings(cfgPath);
    Check(ReferenceEquals(oldMapping, preferences.Mapping), "Saving replaced the live InputMapping instance");
    localShell.Choices["input"] = "Mic B"; localShell.Choices["output"] = "Speaker";
    localShell.Sliders["cache"] = 777; localShell.Switches["auto"] = true;
    preferences.SaveSettings(cfgPath);
    var loaded = AppConfig.Load(cfgPath);
    Check(loaded.Input == 1 && loaded.Output == 0 && loaded.CacheLimitMb == 777 && loaded.AutoLogin, "Settings didn't round-trip");
    Check(loaded.Bindings.Select(b => b.Func).Distinct().Count() == 4 && loaded.TemporaryChannels.SequenceEqual(new[] { "temporary-id" }), "Four-function mapping/list didn't round-trip");
    Check(loaded.Bindings.Single(b => b.Func == "temporary") is { Hand: "right", Trigger: true, Grip: true, ChannelId: "temporary-id" }, "Temporary row lost exact hand/combination");
    var restoredShell = new ShellState(); var restored = new LocalPreferences(loaded, restoredShell); restored.Load();
    Check(restoredShell.TemporaryChannels.Contains("temporary-id") && restoredShell.Switches["temp:temporary-id:right"], "Restart didn't restore mappings");
    long now = 1000;
    var input = new InputMapping(() => now) { Bindings = loaded.Bindings };
    VrSnapshot Sample(bool trigger = false, bool grip = false) => new(true, float.NaN, .1f, false, trigger, false, grip, 0, 0, "test");
    void Step(bool trigger, bool grip) { input.Update(Sample(trigger, grip)); now += 100; }
    Step(false, false); Step(true, true); Step(true, true);
    Check(input.TemporaryChannel == "temporary-id", "Temporary binding didn't activate");
    Step(false, false);
    Check(input.TemporaryChannel == null, "Temporary binding didn't release");
    localShell.TemporaryChannels.Clear(); preferences.SaveMappings(cfgPath);
    Check(AppConfig.Load(cfgPath).TemporaryChannels.Length == 0, "Deleting temporary row didn't persist");
    Check(!File.ReadAllText(cfgPath).Contains("auth_secret="), "Config contains cleartext credentials");
}
finally { Directory.Delete(directory, true); }
await guest.LeaveAsync(); await granted.LeaveAsync();
Console.WriteLine($"PASS {checks} admin wiring checks (real ASGI routes / isolated SQLite / mocked media)");

sealed class Bridge : IDisposable
{
    readonly Process process;
    readonly SemaphoreSlim gate = new(1, 1);
    public record Request(string Method, string Path, JsonElement Body);
    public List<Request> Requests = [];
    public Bridge()
    {
        var start = new ProcessStartInfo("python3") { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false };
        start.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
        start.ArgumentList.Add("-u"); start.ArgumentList.Add("tools/AdminWiringCheck/bridge.py");
        process = Process.Start(start)!;
    }
    public async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            string? body = request.Content == null ? null : await request.Content.ReadAsStringAsync(ct);
            Requests.Add(new(request.Method.Method, request.RequestUri!.AbsolutePath, body == null ? default : JsonSerializer.Deserialize<JsonElement>(body)));
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { method = request.Method.Method, path = request.RequestUri.PathAndQuery, body, headers = request.Headers.ToDictionary(h => h.Key, h => h.Value.Single()) }));
            string line = await process.StandardOutput.ReadLineAsync(ct) ?? throw new Exception("ASGI bridge exited");
            using var response = JsonDocument.Parse(line);
            return new((HttpStatusCode)response.RootElement.GetProperty("status").GetInt32()) { Content = new StringContent(response.RootElement.GetProperty("body").GetString()!, Encoding.UTF8, "application/json") };
        }
        finally { gate.Release(); }
    }
    public void Dispose() { process.StandardInput.Close(); if (!process.WaitForExit(5000)) process.Kill(true); process.Dispose(); gate.Dispose(); }
}
sealed class Transport(Bridge bridge) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => bridge.Send(request, ct);
}
sealed class Canvas : ICanvas
{
    public void Begin(Size size, float scale, Color background) { }
    public void Rectangle(RectangleF bounds, Color? fill, Color? stroke) { }
    public void Ellipse(RectangleF bounds, Color? fill, Color? stroke) { }
    public void Line(PointF start, PointF end, Color color) { }
    public void Text(string text, RectangleF bounds, float size, Color color) { }
}
