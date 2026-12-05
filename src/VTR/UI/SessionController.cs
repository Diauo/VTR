using VTR.Services;

namespace VTR.UI;

// All state changes run on the caller's synchronization context (the WinForms UI thread).
// Channel intents flow through a single coalescing queue so rapid clicks / VR switches /
// temporary channel double-taps are never silently dropped by Busy or stalled behind polling.
public sealed class SessionController : IAsyncDisposable
{
    public static readonly int[] ReconnectSeconds = [1, 2, 4, 8, 15];
    readonly ControlClient client;
    readonly AppState state;
    readonly SemaphoreSlim gate = new(1, 1);
    readonly Func<Recipe, JoinResult, Task>? applyRecipe;
    readonly Func<TimeSpan, CancellationToken, Task> delay;
    readonly Func<long> clock;
    long recipeCheckedAt;
    CancellationTokenSource lifetime = new();
    Task polling = Task.CompletedTask;
    Login? login;
    bool disposed;
    long? recipeVersion;

    sealed record ChannelCommand(string Operation, string ChannelId, TaskCompletionSource<bool> Done);
    readonly object queueGate = new();
    readonly List<ChannelCommand> channelQueue = new();
    Task channelPump = Task.CompletedTask;
    bool channelPumpRunning;

    public event Action? Changed;
    public event Action<string>? Toast;
    sealed record Login(string Address, string Mode, string Callsign, string Token, string Username, string Password);

    public bool HasPendingChannelOps { get { lock (queueGate) return channelPumpRunning || channelQueue.Count > 0; } }

    public SessionController(ControlClient client, AppState state,
        Func<Recipe, JoinResult, Task>? applyRecipe = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null, Func<long>? clock = null)
    {
        this.client = client; this.state = state; this.applyRecipe = applyRecipe;
        this.delay = delay ?? ((time, ct) => Task.Delay(time, ct));
        this.clock = clock ?? (() => Environment.TickCount64);
    }

    public static string ErrorMessage(Exception error) => error is ControlClient.ApiException api ? api.StatusCode switch
    {
        401 => "凭据错误", 403 => "被封禁/无权限", _ => "网络错误"
    } : "网络错误";

    public async Task<bool> ConnectAsync(string address, string mode, string callsign, string token, string username, string password)
    {
        if (state.Busy || state.Connected || state.Reconnecting || disposed) return false;
        state.Busy = true; state.Error = ""; state.Status = "连接中"; Changed?.Invoke();
        try
        {
            if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                throw new ArgumentException("Invalid server address");
            login = new(address.Trim().TrimEnd('/'), mode, callsign, token, username, password);
            client.BaseUrl = login.Address;
            state.Session = await JoinAsync(lifetime.Token);
            if (state.Session.Features != null) state.Features = state.Session.Features;
            await RefreshAsync(true, lifetime.Token);
            await ReconcileRecipeAsync(true, lifetime.Token);
            state.Connected = true; state.Status = "已连接";
            polling = PollAsync(lifetime.Token);
            return true;
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { return false; }
        catch (Exception ex)
        {
            if (state.Session != null)
            {
                using var leaveTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await client.LeaveAsync(leaveTimeout.Token);
            }
            state.Session = null; state.Channels.Clear(); state.Members.Clear(); state.Presence.Clear();
            state.Roles.Clear(); state.Administration = null;
            state.Listening.Clear(); state.TxChannelId = null;
            state.Error = ErrorMessage(ex); state.Status = "离线"; login = null;
            return false;
        }
        finally { state.Busy = false; Changed?.Invoke(); }
    }

    // 三种入口严格按用户选择执行，互不借用凭据：
    //   匿名 = 设备指纹 → 服务端延续/新建临时用户；令牌 = 令牌；账号 = 账号密码。
    //   所以「记住的令牌」不会在匿名登录时被偷偷用上，反之亦然。
    Task<JoinResult> JoinAsync(CancellationToken ct) => login!.Mode switch
    {
        "令牌" => client.JoinTokenAsync(login.Token, login.Callsign, ct),
        "账号" => client.JoinAccountAsync(login.Username, login.Password, login.Callsign, ct),
        _ => client.JoinAnonAsync(login.Callsign, ct)
    };

    async Task RefreshAsync(bool members, CancellationToken ct)
    {
        state.Channels = await client.ChannelsAsync(ct);
        var relations = await client.SessionChannelsAsync(ct);
        if (relations.Features != null) state.Features = relations.Features;
        state.SelfMuted = relations.Muted || relations.Channels.Any(c => c.Muted);
        if (!HasPendingChannelOps)
        {
            state.TxChannelId = relations.TxChannelId;
            state.Listening = relations.Channels.Select(c => c.Id).ToHashSet();
            // 服务端 /api/session/channels 携带实时配方版本号：远端禁言/移动/权限变更时立刻同步，无需干等 30s。
            if (relations.Version > 0 && recipeVersion != null && relations.Version != recipeVersion)
                await ReconcileRecipeAsync(false, ct);
        }
        if (!members) return;
        state.Presence = await client.PresenceAsync(ct);
        state.Members = ControlClient.MembersFromPresence(state.Presence,
            id => state.Channels.FirstOrDefault(c => c.Id == id)?.Name ?? "");
        var roles = await client.SessionRolesAsync(ct);
        if (state.Session?.User is { } user)
            state.Session = state.Session with { User = user with { Roles = roles, IsAdmin = roles.Any(r => r.IsAdmin) } };
        if (state.Session?.User?.IsAdmin == true)
        {
            state.Roles = (await client.RolesAsync(ct)).ToList();
            state.Administration = await client.AdminSnapshotAsync(ct);
        }
        else { state.Roles = roles.ToList(); state.Administration = null; }
    }

    async Task PollAsync(CancellationToken ct)
    {
        int tick = 0, attempt = 0;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                bool reconnecting = state.Reconnecting;
                await delay(TimeSpan.FromMilliseconds(reconnecting ? ReconnectSeconds[Math.Min(attempt, 4)] * 1000 : 500), ct);
                // A media disconnect during a normal timer wait starts a full 1 s backoff.
                if (state.Reconnecting && !reconnecting) continue;
                // 用户正在主动切台/加入/退出时让出互斥锁，避免后台轮询阻塞交互路径。
                if (!state.Reconnecting && HasPendingChannelOps) continue;
                await gate.WaitAsync(ct);
                try
                {
                    if (state.Reconnecting)
                    {
                        await RestoreAsync(ct);
                        state.Connected = true; state.Reconnecting = false; state.Error = ""; state.Status = "已连接";
                        attempt = 0;
                    }
                    else if (state.Connected && !HasPendingChannelOps)
                    {
                        await RefreshAsync(++tick % 2 == 0, ct);
                        if (clock() - recipeCheckedAt >= 30_000) await ReconcileRecipeAsync(false, ct);
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
                catch (Exception ex)
                {
                    if (state.Reconnecting) attempt++;
                    Disconnect(ex);
                }
                finally { gate.Release(); Changed?.Invoke(); }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    public void Disconnect(Exception? error = null)
    {
        if (state.Session == null || disposed) return;
        CancelQueuedChannelCommands();
        state.Connected = false; state.Reconnecting = true; state.Status = "重连中";
        state.PendingOperation = null; state.PendingChannelId = null; state.TxMediaReady = false;
        state.Error = error == null ? "连接中断" : ErrorMessage(error);
        Changed?.Invoke();
    }

    async Task RestoreAsync(CancellationToken ct)
    {
        // Keep the desired relationships until every restore request has succeeded.
        var listening = state.Listening.ToArray();
        var tx = state.TxChannelId;
        List<ChannelRow> available;
        try { available = await client.ChannelsAsync(ct); }
        catch (ControlClient.ApiException ex) when (ex.StatusCode is 401 or 403 or 404)
        {
            state.Session = await JoinAsync(ct);
            available = await client.ChannelsAsync(ct);
        }
        foreach (var id in listening.Where(id => available.Any(c => c.Id == id && c.CanEnter)))
            await client.JoinChannelAsync(id, ct);
        if (tx != null && available.Any(c => c.Id == tx && c.CanEnter && c.CanTransmit))
            await client.SelectChannelAsync(tx, ct);
        await RefreshAsync(true, ct);
        await ReconcileRecipeAsync(true, ct);
    }

    async Task ReconcileRecipeAsync(bool force, CancellationToken ct)
    {
        var recipe = await client.RecipeAsync(ct);
        await ApplyFetchedRecipeAsync(recipe, force);
    }

    async Task ApplyFetchedRecipeAsync(Recipe recipe, bool force)
    {
        recipeCheckedAt = clock();
        state.TxChannelId = recipe.TxChannelId;
        state.Listening = (recipe.Channels ?? []).ToHashSet();
        if (!force && recipeVersion == recipe.Version) return;
        if (applyRecipe != null && state.Session != null) await applyRecipe(recipe, state.Session);
        recipeVersion = recipe.Version;
    }

    void CancelQueuedChannelCommands()
    {
        ChannelCommand[] cancelled;
        lock (queueGate)
        {
            cancelled = channelQueue.ToArray();
            channelQueue.Clear();
        }
        foreach (var cmd in cancelled) cmd.Done.TrySetResult(false);
    }

    public Task<bool> ChangeChannelAsync(string operation, string id)
    {
        // This guard also covers stale hit regions, Enter, double-click and context menus.
        var channel = state.Channels.FirstOrDefault(c => c.Id == id);
        if (channel?.CanEnter != true && !(operation == "leave" && state.Listening.Contains(id)))
        {
            Toast?.Invoke("无权进入该频道");
            return Task.FromResult(false);
        }
        if (!state.Connected || disposed)
        {
            Toast?.Invoke("未连接，无法切换频道");
            return Task.FromResult(false);
        }
        if (operation == "select" && channel!.Kind != "broadcast" && !channel.CanTransmit)
        {
            Toast?.Invoke("无发射权限");
            return Task.FromResult(false);
        }
        if (operation == "join" && state.Channels.Any(c => c.Kind == "broadcast" && state.Listening.Contains(c.Id) && c.Id != id))
        {
            Toast?.Invoke("广播进行中，独占");
            return Task.FromResult(false);
        }

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        List<ChannelCommand> dropped;
        bool startPump = false;
        lock (queueGate)
        {
            // 合并尚未执行的过时意图（Latest-Intent-Wins），避免快速切台或双击临时频道堆积或丢操作。
            dropped = CoalesceQueuedCommandsLocked(operation, id);
            channelQueue.Add(new ChannelCommand(operation, id, tcs));
            if (!channelPumpRunning)
            {
                channelPumpRunning = true;
                startPump = true;
            }
        }
        foreach (var d in dropped) d.Done.TrySetResult(false);

        // 立即更新界面可见的「切换中 / 连接中」状态，任何操作都有即时反馈。
        state.PendingOperation = operation;
        state.PendingChannelId = id;
        if (operation == "select" && state.TxChannelId != id) state.TxMediaReady = false;
        Changed?.Invoke();

        if (startPump) channelPump = PumpChannelCommandsAsync();
        return tcs.Task;
    }

    List<ChannelCommand> CoalesceQueuedCommandsLocked(string operation, string id)
    {
        var dropped = new List<ChannelCommand>();
        for (int i = channelQueue.Count - 1; i >= 0; i--)
        {
            var queued = channelQueue[i];
            bool drop = operation switch
            {
                // 新的切台意图覆盖之前排队的旧切台，并取消针对同一目标的待执行退出。
                "select" => queued.Operation == "select" || (queued.Operation == "leave" && queued.ChannelId == id),
                // 加入与同一频道的待执行加入/退出合并。
                "join" => queued.ChannelId == id && queued.Operation is "join" or "leave",
                // 退出取消同一频道尚未执行的加入或切台。
                "leave" => queued.ChannelId == id && queued.Operation is "join" or "select" or "leave",
                _ => false,
            };
            if (!drop) continue;
            dropped.Add(queued);
            channelQueue.RemoveAt(i);
        }
        return dropped;
    }

    async Task PumpChannelCommandsAsync()
    {
        try
        {
            while (!lifetime.IsCancellationRequested && !disposed)
            {
                ChannelCommand cmd;
                lock (queueGate)
                {
                    if (channelQueue.Count == 0)
                    {
                        channelPumpRunning = false;
                        break;
                    }
                    cmd = channelQueue[0];
                    channelQueue.RemoveAt(0);
                }

                state.PendingOperation = cmd.Operation;
                state.PendingChannelId = cmd.ChannelId;
                Changed?.Invoke();

                bool ok = false;
                try
                {
                    await gate.WaitAsync(lifetime.Token);
                    try
                    {
                        if (!state.Connected)
                        {
                            Toast?.Invoke("未连接，无法切换频道");
                            cmd.Done.TrySetResult(false);
                            continue;
                        }
                        var recipe = cmd.Operation switch
                        {
                            "select" => await client.SelectChannelAsync(cmd.ChannelId, lifetime.Token),
                            "join" => await client.JoinChannelAsync(cmd.ChannelId, lifetime.Token),
                            "leave" => await client.LeaveChannelAsync(cmd.ChannelId, lifetime.Token),
                            _ => throw new ArgumentException("Unknown channel operation")
                        };
                        // 服务端变更接口已经直接返回最新 Recipe，直接应用，不再发冗余 GET /recipe 或阻塞式全量 Refresh。
                        await ApplyFetchedRecipeAsync(recipe, force: true);
                        ok = true;
                    }
                    finally { gate.Release(); }
                }
                catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
                catch (ControlClient.ApiException ex) when (ex.StatusCode is 400 or 403 or 404 or 409)
                { Toast?.Invoke(ex.StatusCode == 403 ? "无权进入该频道" : ex.Message); }
                catch (Exception ex) { Toast?.Invoke(ErrorMessage(ex)); Disconnect(ex); }

                cmd.Done.TrySetResult(ok);
                Changed?.Invoke();
            }
        }
        finally
        {
            bool empty;
            lock (queueGate)
            {
                empty = channelQueue.Count == 0;
                if (empty || lifetime.IsCancellationRequested || disposed) channelPumpRunning = false;
            }
            if (empty)
            {
                state.PendingOperation = null;
                state.PendingChannelId = null;
            }
            Changed?.Invoke();
        }
    }

    public async Task RefreshRecipeAsync()
    {
        if (!state.Connected || disposed) return;
        var ct = lifetime.Token;
        try
        {
            await gate.WaitAsync(ct);
            try { if (state.Connected) await ReconcileRecipeAsync(false, ct); }
            finally { gate.Release(); }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { Disconnect(ex); }
        finally { Changed?.Invoke(); }
    }

    public async Task RefreshNowAsync()
    {
        if (!state.Connected || state.Busy || disposed) return;
        var ct = lifetime.Token;
        try
        {
            await gate.WaitAsync(ct);
            try { if (state.Connected) await RefreshAsync(true, ct); }
            finally { gate.Release(); }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { Disconnect(ex); }
        finally { Changed?.Invoke(); }
    }

    public async Task<bool> AdminAsync(Func<ControlClient, Task> command)
    {
        if (!state.Connected || state.Busy || disposed || state.Session?.User?.IsAdmin != true) return false;
        state.Busy = true; Changed?.Invoke();
        try
        {
            await gate.WaitAsync(lifetime.Token);
            try
            {
                if (!state.Connected) return false;
                await command(client);
                await RefreshAsync(true, lifetime.Token);
                return true;
            }
            finally { gate.Release(); }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { return false; }
        catch (Exception ex)
        {
            // A rejected edit must preserve the draft and display the service's reason.
            Toast?.Invoke(ex is ControlClient.ApiException ? ex.Message : ErrorMessage(ex));
            return false;
        }
        finally { state.Busy = false; Changed?.Invoke(); }
    }

    /// <summary>账号级操作（转正 / 改密码）：任意已登录用户可用，成功后刷新会话资料。</summary>
    public async Task<bool> AccountAsync(Func<ControlClient, Task> command)
    {
        if (!state.Connected || state.Busy || disposed || state.Session?.User == null) return false;
        state.Busy = true; Changed?.Invoke();
        try
        {
            await gate.WaitAsync(lifetime.Token);
            try
            {
                if (!state.Connected) return false;
                await command(client);
                await RefreshAsync(true, lifetime.Token);
                return true;
            }
            finally { gate.Release(); }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { return false; }
        catch (Exception ex)
        {
            Toast?.Invoke(ex is ControlClient.ApiException ? ex.Message : ErrorMessage(ex));
            return false;
        }
        finally { state.Busy = false; Changed?.Invoke(); }
    }

    public async Task LogoutAsync()
    {
        CancelQueuedChannelCommands();
        lifetime.Cancel();
        await polling;
        try { await channelPump; } catch { }
        await gate.WaitAsync();
        try
        {
            using var leaveTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await client.LeaveAsync(leaveTimeout.Token); login = null; recipeVersion = null;
            state.Session = null; state.Channels.Clear(); state.Members.Clear(); state.Roles.Clear();
            state.Administration = null;
            state.Features = ServerFeatures.Default;
            state.Listening.Clear(); state.TxChannelId = null;
            state.PendingOperation = null; state.PendingChannelId = null; state.TxMediaReady = false;
            state.Connected = state.Reconnecting = false;
            state.Status = "离线"; state.Error = "";
            lifetime.Dispose(); lifetime = new();
        }
        finally { gate.Release(); Changed?.Invoke(); }
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        disposed = true; await LogoutAsync(); lifetime.Dispose(); client.Dispose();
    }
}
