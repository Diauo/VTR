using System.Net;
using System.Text;
using System.Text.Json;
using VTR.Services;
using VTR.UI;

static class SelectionChecks
{
    public static async Task Run(Action<bool, string> check)
    {
        var order = new List<string>();
        var feedback = new ChannelFeedback();
        using var sounds = new ChannelSounds(feedback);
        var server = new SelectionServer(order, feedback);
        var client = new ControlClient(server) { BaseUrl = "http://selection.test" };
        var app = new AppState
        {
            Session = await client.JoinTokenAsync("fake-token", "test"),
            Connected = true, TxChannelId = "home", Listening = ["home"],
            Channels = SelectionServer.Rows.ToList()
        };
        await using var controller = new SessionController(client, app);
        var toasts = new List<string>();
        controller.Toast += toasts.Add;
        void Announce(string id)
        {
            order.Add("announce:" + id);
            sounds.Stop();
            feedback.Play(ChannelAnnouncement.Full, id, id);
        }
        Task Prepare() { order.Add("prepare"); return Task.CompletedTask; }
        Task Select(string id) => controller.SelectWithFeedbackAsync(id, Announce, Prepare);

        var borrowIdle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var selection = controller.SelectWithFeedbackAsync("red", Announce, () =>
        {
            order.Add("prepare"); return borrowIdle.Task;
        });
        check(feedback.Calls.Count == 1 && server.Selects == 0 && !selection.IsCompleted,
            "New target must announce exactly once before waiting for borrowed-channel cleanup");
        borrowIdle.SetResult();
        await selection;
        check(order.SequenceEqual(["announce:red", "prepare", "select:red"])
            && server.FeedbackCounts.SequenceEqual([1]),
            "Feedback must already be recorded before ControlClient sends SelectChannelAsync");
        check(app.TxChannelId == "red" && app.Listening.Contains("red") && feedback.Calls.Count == 1,
            "Successful selection must not announce again after media and refresh complete");
        await Select("red");
        check(feedback.Calls.Count == 1 && server.Selects == 2,
            "Clicking the selected and listening channel must suppress feedback while preserving selection");
        app.Listening.Remove("red");
        await Select("red");
        check(feedback.Calls.Count == 2, "A selected target that is no longer being heard must announce again");

        int before = feedback.Calls.Count;
        server.Reject = true;
        await Select("blue");
        check(feedback.Calls.Count == before + 1 && feedback.Calls.Last().Full == "blue"
            && app.TxChannelId == "red" && toasts.Last() == "无权进入该频道",
            "Server rejection must keep one intent announcement, toast the denial, and never announce a rollback");
        server.Reject = false;

        // Suspend the first request so the second intent arrives while it is still in flight.
        before = feedback.Calls.Count;
        var response = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        server.Pending = response.Task;
        System.Media.SoundPlayer.Calls.Clear();
        var first = Select("blue");
        var second = Select("green");
        check(!first.IsCompleted && second.IsCompleted && feedback.Calls.Count == before + 2
            && feedback.Calls.TakeLast(2).Select(c => c.Full).SequenceEqual(["blue", "green"]),
            "Two different rapid targets must announce immediately even with a pending request");
        check(System.Media.SoundPlayer.Calls.SequenceEqual(["stop", "speech-stop", "stop", "speech-stop"]),
            "Each rapid announcement must purge previous local output before playing the next target");
        check(toasts.Last() == "操作进行中，请稍后重试", "Busy selection must explain the rejected intent in a toast");
        response.SetResult();
        await Task.WhenAll(first, second);
        server.Pending = null;
        check(feedback.Calls.Count == before + 2, "Late completion must not replay or roll back rapid announcements");

        foreach (var denied in new[] { "locked", "receive" })
        {
            int requests = server.Selects;
            before = feedback.Calls.Count;
            await Select(denied);
            check(server.Selects == requests && feedback.Calls.Count == before + 1
                && toasts.Last() == (denied == "locked" ? "无权进入该频道" : "无发射权限"),
                "Local guard must retain intent feedback and explain refusal for " + denied);
        }
        app.Connected = false;
        int offlineRequests = server.Selects;
        await Select("green");
        check(server.Selects == offlineRequests && toasts.Last() == "未连接，无法切换频道",
            "Offline selection must produce a failure toast without a request");
        app.Connected = true;
        server.Fail = true;
        before = feedback.Calls.Count;
        await Select("green");
        check(!app.Connected && toasts.Last() == "网络错误" && feedback.Calls.Count == before + 1,
            "Network failure must report a toast and never announce a fallback channel");
    }

    sealed class SelectionServer(List<string> order, ChannelFeedback feedback) : HttpMessageHandler
    {
        public static readonly ChannelRow[] Rows = [.. new[] { "home", "red", "blue", "green", "locked", "receive" }
            .Select(id => new ChannelRow { Id = id, Name = id, CanEnter = id != "locked", CanTransmit = id != "receive" })];
        public int Selects;
        public bool Reject, Fail;
        public Task? Pending;
        public readonly List<int> FeedbackCounts = [];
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
                        order.Add("select:" + id); Selects++; FeedbackCounts.Add(feedback.Calls.Count);
                        if (Pending != null) await Pending.WaitAsync(ct);
                        if (Fail) throw new HttpRequestException("offline");
                        if (Reject) return Reply(new { error = "denied" }, HttpStatusCode.Forbidden);
                        tx = id; listening.Add(id);
                        return Reply(Recipe());
                    }
                case "/api/session/recipe": return Reply(Recipe());
                case "/api/channels": return Reply(new { channels = Rows });
                case "/api/session/channels": return Reply(new { txChannelId = tx, channels = listening.Select(id => new { id }) });
                case "/api/presence": return Reply(new { users = Array.Empty<object>() });
                case "/api/session/roles": return Reply(Array.Empty<object>());
                case "/api/session/leave": return Reply(new { ok = true });
                default: throw new InvalidOperationException("Unexpected request: " + request.RequestUri);
            }
        }
    }
}
