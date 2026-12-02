using System.Net;
using System.Text;
using System.Text.Json;
using VTR.Services;
using VTR.UI;

static class SelectionChecks
{
    public static async Task Run(Action<bool, string> check)
    {
        var server = new SelectionServer();
        var client = new ControlClient(server) { BaseUrl = "http://selection.test" };
        var app = new AppState
        {
            Session = await client.JoinTokenAsync("fake-token", "test"),
            Connected = true, TxChannelId = "home", Listening = ["home"],
            Channels = SelectionServer.Rows.ToList()
        };
        int recipeApplied = 0;
        await using var controller = new SessionController(client, app, (_, _) => { recipeApplied++; return Task.CompletedTask; });
        var toasts = new List<string>();
        controller.Toast += toasts.Add;

        // 1. 正常切换：直接消费 select-channel 返回的配方，不发冗余 GET /api/session/recipe，也不触发阻塞全量刷新。
        int recipeGetsBefore = server.RecipeGets;
        bool ok = await controller.ChangeChannelAsync("select", "red");
        check(ok && app.TxChannelId == "red" && app.Listening.Contains("red") && recipeApplied == 1,
            "Select must apply returned recipe directly");
        check(server.RecipeGets == recipeGetsBefore && server.RefreshGets == 0,
            "Select hot path must not make redundant GET /recipe or blocking refresh calls");
        check(app.PendingChannelId == null && app.PendingOperation == null,
            "Pending markers must clear once selection completes");

        // 2. 服务端拒绝：保留当前频道并弹出提示。
        server.Reject = true;
        bool rejected = await controller.ChangeChannelAsync("select", "blue");
        check(!rejected && app.TxChannelId == "red" && toasts.Last() == "无权进入该频道",
            "Server rejection must keep current tx and report denial");
        server.Reject = false;

        // 3. 连续快速切台（blue 在途时连点 green -> home）：绝不能静默丢弃或弹 Busy 失败，
        //    必须立即反映 PendingChannelId 并合并中间过时的 green，最终落到 home。
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        server.Pending = gate.Task;
        int selectsBefore = server.Selects;
        var first = controller.ChangeChannelAsync("select", "blue");
        check(app.PendingOperation == "select" && app.PendingChannelId == "blue" && !app.TxMediaReady,
            "In-flight select must immediately expose pending switching state and clear TxMediaReady");
        var middle = controller.ChangeChannelAsync("select", "green");
        var latest = controller.ChangeChannelAsync("select", "home");
        check(middle.IsCompleted && !await middle,
            "Superseded intermediate select must complete cleanly without hitting the network");
        check(app.PendingChannelId == "home",
            "Latest intent must immediately update PendingChannelId");
        gate.SetResult();
        server.Pending = null;
        bool firstOk = await first;
        bool latestOk = await latest;
        check(firstOk && latestOk && app.TxChannelId == "home",
            "Coalesced rapid selections must converge on the latest channel");
        check(server.Selects == selectsBefore + 2,
            "Coalescing must skip superseded green request (only blue + home sent)");
        check(!toasts.Contains("操作进行中，请稍后重试"),
            "Rapid channel switches must never be dropped with a busy toast");

        // 4. 本地权限与离线兜底。
        foreach (var denied in new[] { "locked", "receive" })
        {
            int requests = server.Selects;
            bool allowed = await controller.ChangeChannelAsync("select", denied);
            check(!allowed && server.Selects == requests
                && toasts.Last() == (denied == "locked" ? "无权进入该频道" : "无发射权限"),
                "Local guard must block ineligible channel " + denied);
        }
        app.Connected = false;
        int offlineRequests = server.Selects;
        check(!await controller.ChangeChannelAsync("select", "green")
            && server.Selects == offlineRequests && toasts.Last() == "未连接，无法切换频道",
            "Offline selection must fail immediately without sending a request");

        app.Connected = true;
        server.Fail = true;
        check(!await controller.ChangeChannelAsync("select", "green")
            && !app.Connected && toasts.Last() == "网络错误",
            "Network failure must disconnect and report error toast");
    }

    sealed class SelectionServer : HttpMessageHandler
    {
        public static readonly ChannelRow[] Rows = [.. new[] { "home", "red", "blue", "green", "locked", "receive" }
            .Select(id => new ChannelRow { Id = id, Name = id, CanEnter = id != "locked", CanTransmit = id != "receive" })];
        public int Selects, RecipeGets, RefreshGets;
        public bool Reject, Fail;
        public Task? Pending;
        string tx = "home";
        readonly HashSet<string> listening = ["home"];
        object Recipe() => new { version = Selects, bindings = Array.Empty<object>(), channels = listening.ToArray(), txChannelId = tx };
        static HttpResponseMessage Reply(object payload, HttpStatusCode code = HttpStatusCode.OK) => new(code)
        { Content = new StringContent(JsonSerializer.Serialize(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web)), Encoding.UTF8, "application/json") };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            switch (request.RequestUri!.AbsolutePath)
            {
                case "/api/session/join":
                    return Reply(new { sid = "fake-session", identity = "self", callsign = "test", channels = Rows,
                        server = new { ws = "ws://selection.test", audioCacheLimitMB = 200 } });
                case "/api/session/select-channel":
                    using (var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct)))
                    {
                        string id = body.RootElement.GetProperty("channel_id").GetString()!;
                        Selects++;
                        if (Pending != null) await Pending.WaitAsync(ct);
                        if (Fail) throw new HttpRequestException("offline");
                        if (Reject) return Reply(new { error = "denied" }, HttpStatusCode.Forbidden);
                        tx = id; listening.Add(id);
                        return Reply(Recipe());
                    }
                case "/api/session/recipe": RecipeGets++; return Reply(Recipe());
                case "/api/channels": RefreshGets++; return Reply(new { channels = Rows });
                case "/api/session/channels": RefreshGets++; return Reply(new { txChannelId = tx, channels = listening.Select(id => new { id }) });
                case "/api/presence": RefreshGets++; return Reply(new { users = Array.Empty<object>() });
                case "/api/session/roles": RefreshGets++; return Reply(Array.Empty<object>());
                case "/api/session/leave": return Reply(new { ok = true });
                default: throw new InvalidOperationException("Unexpected request: " + request.RequestUri);
            }
        }
    }
}
