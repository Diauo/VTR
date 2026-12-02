using System.Drawing;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using VTR.Services;
using VTR.UI;

int checks = 0;
void Check(bool value, string message) { checks++; if (!value) throw new Exception(message); }

// Cold startup and all live pages must draw before any service/device is available.
var cold = new ShellState { Live = new AppState() };
LiveShell.Sync(cold, cold.Live);
foreach (string page in new[] { "lobby", "broadcast", "vr", "settings", "admin", "roles" })
{
    cold.Page = page;
    using var scene = new Scene(new Canvas(), new Size(1120, 760), 1, cold);
    PrototypeScene.Draw(scene, cold);
    checks++;
}
cold.Open("login");
using (var scene = new Scene(new Canvas(), new Size(1120, 760), 1, cold)) PrototypeScene.Draw(scene, cold);
Check(cold.Members.Count == 0 && cold.RoleLabels.Count == 0 && cold.Live.OwnRole == "无身份", "Cold shell contains fixture people/roles");

foreach (var mode in new[] { "匿名", "令牌", "账号" })
{
    var server = new Server();
    var clock = new ManualClock();
    var app = new AppState();
    int recipes = 0;
    await using var controller = new SessionController(new ControlClient(server), app, (_, _) => { recipes++; return Task.CompletedTask; }, clock.DelayAsync, () => clock.ElapsedMs);
    Check(await controller.ConnectAsync("http://unit.test", mode, "真实呼号", "token-secret", "account", "password-secret"), "Login failed: " + mode);
    var pending = await clock.NextAsync();
    Check(server.Logins.Single().GetProperty("mode").GetString() == (mode == "匿名" ? "anon" : mode == "令牌" ? "token" : "account"), "Wrong login method");
    if (mode == "令牌") Check(server.Logins.Single().GetProperty("token").GetString() == "token-secret", "Token missing");
    if (mode == "账号") Check(server.Logins.Single().GetProperty("username").GetString() == "account" && server.Logins.Single().GetProperty("password").GetString() == "password-secret", "Account payload missing");
    Check(recipes == 1 && server.Requests.Contains("/api/session/recipe"), "Login must fetch and apply a recipe");
    Check(app.Connected && app.Session?.User?.IsAdmin == true && app.OwnRole == "值班管理员", "Join identity/roles missing");
    Check(app.Channels.Count == 4 && app.Channels.Single(c => c.Id == "locked").CanEnter == false, "Denied row was filtered out");
    var row = app.Channels.Single(c => c.Id == "voice");
    Check(row.Kind == "voice" && row.Online == 3 && row.SoftLimit == 80 && row.CanTransmit && row.Permissions.Listen && row.Permissions.Transmit && row.Permissions.Manage && row.RoleIds.SequenceEqual(new[] { "r" }), "DTO fields lost");
    Check(app.Members.Single().Name == "真实成员" && app.Members.Single().RoleIds.SequenceEqual(new[] { "r" }), "Roster fields lost");

    var shell = new ShellState { Live = app };
    LiveShell.Sync(shell, app, _ => .6f);
    var canvas = new Canvas();
    using (var scene = new Scene(canvas, new Size(1120, 760), 1, shell))
    {
        PrototypeScene.Draw(scene, shell);
        Check(scene.Hits.Count(h => h.Action == "channel") == 4 && scene.Hits.Single(h => h.Action == "channel" && h.Value == "locked").Enabled, "Denied row must remain hit-testable for toast");
        Check(canvas.Labels.Contains(("受限频道", Scene.Muted)) && canvas.Labels.Contains(("锁", Scene.Muted)), "Denied row isn't grey/locked");
        Check(canvas.Labels.Any(l => l.Text == "真实呼号 · 值班管理员"), "Top identity does not use join result");
    }
    shell.PttSafeOff = true; shell.PttStatus = "SAFE_OFF · 设备丢失";
    shell.BgmStatus = "曲目 · revision 7";
    var safetyCanvas = new Canvas();
    using (var scene = new Scene(safetyCanvas, new Size(1120, 760), 1, shell)) PrototypeScene.Draw(scene, shell);
    Check(safetyCanvas.Labels.Contains((shell.PttStatus, Scene.Danger)) && safetyCanvas.Labels.Any(l => l.Text == shell.BgmStatus), "Safety reason or BGM status missing");
    shell.Emergency = true; LiveShell.Sync(shell, app);
    Check(shell.Members.Single(m => m.Name == "self").Status == "已静音", "Emergency mute not visible on self row");
    shell.Emergency = false; LiveShell.Sync(shell, app, _ => .6f);
    Check(shell.MemberStatus(0) == "发射中" && shell.MemberChannel(0) == "语音频道", "First roster member was replaced by fake self state");
    shell.ContextMenu(new Hit { Action = "channel", Value = "locked" }, new PointF(20, 80));
    Check(shell.MenuItems.Where(m => m.Action is "join-tx" or "join-listen" or "leave")
              .All(m => !m.Enabled && m.Text.Contains("无权进入该频道")), "Denied context actions aren't disabled with a reason");
    Check(shell.MenuItems.Any(m => m.Action == "edit-channel") && shell.MenuItems.Any(m => m.Action == "delete-channel"),
          "Admin channel actions missing from the flat context menu");
    // 右栏全体用户：Ctrl 多选 + 右键菜单（禁言/踢出/授予身份）
    shell.Roster.Clear();
    shell.Roster.Add(new RosterRow("u1", "甲", "[荣誉卫队]", "在线", true, [], ["id1"], false));
    shell.Roster.Add(new RosterRow("u2", "乙", "无身份", "离线", false, [], [], false));
    shell.SelectUser("u1");
    shell.SelectUser("u2", control: true);
    Check(shell.SelectedUsers.Count == 2, "Ctrl multi-select on the roster failed");
    shell.ContextMenu(new Hit { Action = "roster", Value = "u2" }, new(10, 10));
    Check(shell.MenuItems.Any(m => m.Action == "grant-menu"), "Roster context menu lost the grant submenu");
    Check(shell.MenuItems.Where(m => m.Action is "mute-user" or "kick-user").All(m => !m.Enabled),
          "Offline users must not be mutable or kickable");
    shell.CloseMenu(); shell.SelectedUsers.Clear(); shell.Roster.Clear();
    string toast = ""; controller.Toast += text => toast = text;
    int before = server.Requests.Count;
    foreach (string operation in new[] { "select", "join", "leave" }) await controller.ChangeChannelAsync(operation, "locked");
    Check(server.Requests.Count == before && toast == "无权进入该频道", "Restricted activation sent a request");
    await controller.ChangeChannelAsync("select", "receive");
    Check(server.Requests.Count == before && toast == "无发射权限", "Listen-only voice channel sent select request");

    int recipeBeforeChange = server.Requests.Count(r => r == "/api/session/recipe");
    await controller.ChangeChannelAsync("join", "receive");
    await controller.ChangeChannelAsync("select", "voice");
    Check(app.Listening.SetEquals(new[] { "voice", "receive" }) && app.TxChannelId == "voice" && recipes == 3, "Join/select lost relationships or media recipe");
    await controller.ChangeChannelAsync("leave", "receive");
    Check(app.Listening.SetEquals(new[] { "voice" }) && app.TxChannelId == "voice", "Leave changed transmitter");
    await controller.ChangeChannelAsync("join", "receive");
    Check(server.Requests.Count(r => r == "/api/session/recipe") == recipeBeforeChange, "Channel changes must apply returned recipe directly without redundant GET /recipe");

    // Exactly 500 ms channel / 1000 ms member cadence, with no overlapping requests.
    int membersBefore = server.Requests.Count(r => r == "/api/presence");
    Check(pending.Duration.TotalMilliseconds == 500, "Channel timer interval");
    pending.Complete(); pending = await clock.NextAsync();
    Check(server.Requests.Count(r => r == "/api/presence") == membersBefore, "Members polled faster than 1000 ms");
    pending.Complete(); pending = await clock.NextAsync();
    Check(server.Requests.Count(r => r == "/api/presence") == membersBefore + 1, "Members not polled at 1000 ms");

    int appliedBefore = recipes;
    int periodicBefore = server.Requests.Count(r => r == "/api/session/recipe");
    for (int i = 0; i < 58; i++) { pending.Complete(); pending = await clock.NextAsync(); }
    Check(recipes == appliedBefore, "Unchanged 30s recipe reconnected media");
    Check(server.Requests.Count(r => r == "/api/session/recipe") >= periodicBefore + 1, "Missing periodic recipe read");
    server.RecipeVersion++;
    for (int i = 0; i < 60; i++) { pending.Complete(); pending = await clock.NextAsync(); }
    Check(recipes == appliedBefore + 1, "Changed 30s recipe was not applied exactly once");

    appliedBefore = recipes; server.RecipeVersion++;
    await controller.RefreshRecipeAsync();
    Check(recipes == appliedBefore + 1, "Media recovery must reconcile a changed recipe");
    await controller.RefreshRecipeAsync();
    Check(recipes == appliedBefore + 1, "Media recovery with unchanged version must preserve rooms");

    // Drop the network, retain desired relationships through every failed restore,
    // expire the session, then recover with a new SID and the same listening/tx set.
    server.Online = false;
    pending.Complete(); pending = await clock.NextAsync();
    Check(!app.Connected && app.Reconnecting && app.Listening.SetEquals(new[] { "voice", "receive" }), "Disconnect cleared desired relationships");
    for (int i = 0; i < 6; i++)
    {
        Check(pending.Duration.TotalSeconds == new[] { 1, 2, 4, 8, 15, 15 }[i], "Reconnect backoff mismatch");
        int memberRequests = server.Requests.Count(r => r == "/api/session/members");
        pending.Complete(); pending = await clock.NextAsync();
        Check(server.Requests.Count(r => r == "/api/session/members") == memberRequests, "Member polling continued offline");
    }
    app.Session = app.Session! with { Sid = "old" };
    server.Online = true; server.Expired = true;
    pending.Complete(); pending = await clock.NextAsync();
    Check(app.Connected && !app.Reconnecting && server.Logins.Count == 2, "Expired session wasn't rejoined");
    Check(app.Listening.SetEquals(new[] { "voice", "receive" }) && app.TxChannelId == "voice", "Reconnect did not restore all relationships");
    Check(pending.Duration.TotalMilliseconds == 500, "Polling did not resume");

    // Permission changes take effect on the next snapshot, including role revocation.
    server.AllowVoice = false; server.Admin = false;
    pending.Complete(); pending = await clock.NextAsync();
    pending.Complete(); pending = await clock.NextAsync();
    LiveShell.Sync(shell, app);
    Check(!app.Channels.Single(c => c.Id == "voice").CanEnter && !shell.Admin && app.OwnRole == "无身份", "Permissions/identity weren't refreshed");
    int loginCount = server.Logins.Count;
    await controller.LogoutAsync();
    Check(!app.Connected && !app.Reconnecting && app.Session == null && app.Listening.Count == 0 && app.Members.Count == 0 && app.Roles.Count == 0, "Logout did not clear session state");
    Check(server.Logins.Count == loginCount, "Logout triggered reconnect");
}

// Anonymous identity, broadcast exclusivity, and a media-only outage with a valid SID.
{
    var server = new Server { Guest = true };
    var app = new AppState(); var clock = new ManualClock();
    await using var controller = new SessionController(new ControlClient(server), app, delay: clock.DelayAsync);
    Check(await controller.ConnectAsync("http://unit.test", "匿名", "guest", "", "", ""), "Anonymous join failed");
    Check(app.Session?.User == null && app.OwnRole == "无身份", "Anonymous was assigned a fixture role");
    var pending = await clock.NextAsync();
    await controller.ChangeChannelAsync("select", "voice");
    Check(app.TxChannelId == "voice", "Server-authorized restricted channel was blocked by local access filtering");
    await controller.ChangeChannelAsync("join", "broadcast");
    Check(app.Listening.SetEquals(new[] { "broadcast" }) && app.TxChannelId == null, "Broadcast did not replace relationships");
    int before = server.Requests.Count;
    await controller.ChangeChannelAsync("join", "voice");
    Check(server.Requests.Count == before, "Exclusive broadcast allowed join-listen request");
    controller.Disconnect();
    var shell = new ShellState { Live = app };
    LiveShell.Sync(shell, app);
    var canvas = new Canvas();
    using (var scene = new Scene(canvas, new Size(1120, 760), 1, shell))
    {
        PrototypeScene.Draw(scene, shell);
        Check(canvas.Labels.Any(l => l.Text == "连接中断，正在重连") && scene.Hits.Where(h => h.Enabled).All(h => h.Action == "logout"), "Reconnect mask didn't block underlying actions");
    }
    pending.Complete(); pending = await clock.NextAsync();
    Check(pending.Duration.TotalSeconds == 1 && server.Requests.Count == before, "Media loss didn't start full initial backoff");
    pending.Complete(); pending = await clock.NextAsync();
    Check(app.Connected && !app.Reconnecting && server.Logins.Count == 1 && app.Listening.SetEquals(new[] { "broadcast" }), "Valid session/broadcast wasn't restored");
    await controller.ChangeChannelAsync("select", "voice");
    Check(app.Listening.SetEquals(new[] { "voice" }) && app.TxChannelId == "voice", "Select voice didn't exit broadcast");
    await controller.LogoutAsync();
}

foreach (var (code, message) in new[] { (401, "凭据错误"), (403, "被封禁/无权限"), (500, "网络错误") })
{
    var server = new Server { LoginStatus = code };
    var app = new AppState();
    await using var controller = new SessionController(new ControlClient(server), app);
    Check(!await controller.ConnectAsync("http://unit.test", "匿名", "callsign", "", "", "") && app.Error == message, "Wrong login error class");
    Check(!app.Connected && app.Session == null, "Failed login kept session");
}
using (var client = new ControlClient(new Server()) { BaseUrl = "http://unit.test" })
{
    await client.JoinAnonAsync("caller");
    var roles = await client.RolesAsync();
    Check(roles.Single().IsAdmin && roles.Single().Channels.Contains("voice"), "Roles endpoint/underscore field missing");
    Check((await client.RefreshChannelsAsync()).Single(c => c.Id == "voice").CanEnter, "Legacy channel API lost new fields");
}
Console.WriteLine($"PASS {checks} session wiring checks");

sealed class ManualClock
{
    public sealed record Step(TimeSpan Duration, TaskCompletionSource Done) { public void Complete() => Done.TrySetResult(); }
    public long ElapsedMs;
    readonly Channel<Step> steps = Channel.CreateUnbounded<Step>();
    public async Task DelayAsync(TimeSpan time, CancellationToken ct)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        steps.Writer.TryWrite(new(time, done));
        await done.Task.WaitAsync(ct);
        ElapsedMs += (long)time.TotalMilliseconds;
    }
    public async Task<Step> NextAsync() => await steps.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
}

sealed class Server : HttpMessageHandler
{
    public bool Online = true, Expired, AllowVoice = true, Admin = true, Guest;
    public int LoginStatus;
    public long RecipeVersion = 1;
    public List<string> Requests = [];
    public List<JsonElement> Logins = [];
    readonly HashSet<string> listening = [];
    string? tx;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string path = request.RequestUri!.AbsolutePath;
        Requests.Add(path);
        if (!Online) throw new HttpRequestException("offline");
        var body = request.Content == null ? default : JsonSerializer.Deserialize<JsonElement>(await request.Content.ReadAsStringAsync(cancellationToken));
        if (path == "/api/session/join")
        {
            if (LoginStatus != 0) return Reply(new { detail = "failure" }, LoginStatus);
            Logins.Add(body); Expired = false; listening.Clear(); tx = null;
            return Reply(new { sid = "sid-" + Logins.Count, identity = "self", callsign = "真实呼号", channels = Rows(), server = new { ws = "ws://unit.test", audioCacheLimitMB = 200 }, user = Guest ? null : new { id = "u", name = "account", isAdmin = Admin, roles = Roles() } });
        }
        if (Expired) return Reply(new { detail = "expired" }, 401);
        if (path == "/api/admin/state") return Reply(new { users = new[] { new { id = "u", name = "account", status = "active" } }, online = Array.Empty<object>() });
        if (path == "/api/channels") return Reply(new { channels = Rows() });
        if (path == "/api/roles" || path == "/api/session/roles") return Reply(Roles());
        if (path == "/api/session/recipe") return Reply(RecipePayload());
        if (path == "/api/session/channels") return Reply(new { txChannelId = tx, channels = listening.Select(id => new { id, name = id, kind = "voice", role = "listen", muted = false, talkAllowed = true }) });
        if (path == "/api/session/members") return Reply(new { rooms = new Dictionary<string, object> { ["voice"] = new { name = "语音频道", members = new[] { new { identity = "remote", name = "真实成员", muted = false, online = true, roleIds = new[] { "r" } } } } } });
        if (path == "/api/presence") return Reply(new { users = new object[] {
            new { userId = "remote-user", name = "真实成员", kind = "temp", online = true, sessions = 1,
                  channels = new[] { "voice" }, txChannelId = (string?)null, identities = new[] { "remote" },
                  state = "listening", roles = new[] { new { id = "r", name = "成员", is_admin = false } } } } });
        if (path == "/api/session/leave") { listening.Clear(); tx = null; return Reply(new { ok = true }); }
        if (path is "/api/session/select-channel" or "/api/session/join-channel" or "/api/session/leave-channel")
        {
            string id = body.GetProperty("channel_id").GetString()!;
            if (id == "locked" || id == "voice" && !AllowVoice) return Reply(new { detail = "denied" }, 403);
            if (path.EndsWith("leave-channel")) { listening.Remove(id); if (tx == id) tx = null; }
            else
            {
                if (id == "broadcast") { listening.Clear(); tx = null; }
                else if (listening.Contains("broadcast"))
                {
                    if (path.EndsWith("join-channel")) return Reply(new { detail = "exclusive" }, 403);
                    listening.Clear(); tx = null;
                }
                listening.Add(id);
                if (path.EndsWith("select-channel")) tx = id;
            }
            RecipeVersion++;
            return Reply(RecipePayload());
        }
        throw new Exception("Unexpected request: " + path);
    }
    object RecipePayload() => new { version = RecipeVersion, talk = tx == null ? null : new { channelId = tx, name = tx, talkAllowed = true, token = "media" }, bindings = Array.Empty<object>(), listen = listening.Where(c => c != tx).Select(c => new { channelId = c, name = c, priority = 50, token = "media" }), channels = listening.ToArray(), txChannelId = tx };
    object[] Roles() => Admin && !Guest ? [new { id = "r", name = "值班管理员", is_admin = true, channels = new[] { "voice" } }] : [];
    object[] Rows() => new[] { ("broadcast", "广播", true, false, "broadcast"), ("voice", "语音频道", AllowVoice, true, "voice"), ("locked", "受限频道", false, false, "voice"), ("receive", "只收频道", true, false, "voice") }
        .Select(c => (object)new { id = c.Item1, name = c.Item2, kind = c.Item5, access = "restricted", priority = 50, description = "真实描述", canEnter = c.Item3, canTransmit = c.Item4, roleIds = new[] { "r" }, online = 3, softLimit = 80, permissions = new { listen = c.Item3, transmit = c.Item4, manage = true } }).ToArray();
    static HttpResponseMessage Reply(object body, int code = 200) => new((HttpStatusCode)code) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
}

sealed class Canvas : ICanvas
{
    public List<(string Text, Color Color)> Labels = [];
    public void Begin(Size size, float scale, Color background) { }
    public void Rectangle(RectangleF bounds, Color? fill, Color? stroke) { }
    public void Ellipse(RectangleF bounds, Color? fill, Color? stroke) { }
    public void Line(PointF start, PointF end, Color color) { }
    public void Text(string text, RectangleF bounds, float size, Color color) => Labels.Add((text, color));
}
