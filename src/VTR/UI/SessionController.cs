using VTR.Services;

namespace VTR.UI;

// All state changes run on the caller's synchronization context (the WinForms UI thread).
// Polling and user commands share one gate so recipes and snapshots cannot overtake each other.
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
    public event Action? Changed;
    public event Action<string>? Toast;
    sealed record Login(string Address, string Mode, string Callsign, string Token, string Username, string Password);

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
            if (state.Session.DeviceToken is string deviceToken && login.Mode != "令牌")
                Config.CredentialStore.Save(login.Address, 1, deviceToken, true);
            await RefreshAsync(true, lifetime.Token);
            await ReconcileRecipeAsync(true, lifetime.Token);
            state.Connected = true; state.Status = "已连接";
            polling = PollAsync(lifetime.Token);
            return true;
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { return false; }
        catch (Exception ex)
        {
            if (state.Session != null) await client.LeaveAsync();
            state.Session = null; state.Channels.Clear(); state.Members.Clear(); state.Roles.Clear();
            state.Error = ErrorMessage(ex); state.Status = "离线"; login = null;
            return false;
        }
        finally { state.Busy = false; Changed?.Invoke(); }
    }

    Task<JoinResult> JoinAsync(CancellationToken ct) => login!.Mode switch
    {
        "令牌" => client.JoinTokenAsync(login.Token, login.Callsign, ct),
        "账号" => client.JoinAccountAsync(login.Username, login.Password, login.Callsign, ct),
        _ => JoinAnonAsync(ct)
    };

    // 匿名模式优先用上次领到的临时 token（30 天滚动）；失效再按指纹重新领。
    async Task<JoinResult> JoinAnonAsync(CancellationToken ct)
    {
        var saved = Config.CredentialStore.Load(login!.Address, 1);
        if (!string.IsNullOrWhiteSpace(saved))
        {
            try { return await client.JoinTokenAsync(saved, login.Callsign, ct); }
            catch (ControlClient.ApiException) { /* 过期 / 已转正 / 被撤销 → 回落到指纹 */ }
        }
        return await client.JoinAnonAsync(login.Callsign, ct);
    }

    async Task RefreshAsync(bool members, CancellationToken ct)
    {
        state.Channels = await client.ChannelsAsync(ct);
        var relations = await client.SessionChannelsAsync();
        state.SelfMuted = relations.Channels.Any(c => c.Muted);
        state.TxChannelId = relations.TxChannelId;
        state.Listening = relations.Channels.Select(c => c.Id).ToHashSet();
        if (!members) return;
        state.Members = await client.MembersAsync(ct);
        var roles = await client.SessionRolesAsync(ct);
        if (state.Session?.User is { } user)
            state.Session = state.Session with { User = user with { Roles = roles, IsAdmin = roles.Any(r => r.IsAdmin) } };
        if (state.Session?.User?.IsAdmin == true)
        {
            state.Roles = (await client.RolesAsync()).ToList();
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
                await gate.WaitAsync(ct);
                try
                {
                    if (state.Reconnecting)
                    {
                        await RestoreAsync(ct);
                        state.Connected = true; state.Reconnecting = false; state.Error = ""; state.Status = "已连接";
                        attempt = 0;
                    }
                    else if (state.Connected)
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
        state.Connected = false; state.Reconnecting = true; state.Status = "重连中";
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
        recipeCheckedAt = clock();
        state.TxChannelId = recipe.TxChannelId;
        state.Listening = (recipe.Channels ?? []).ToHashSet();
        if (!force && recipeVersion == recipe.Version) return;
        if (applyRecipe != null) await applyRecipe(recipe, state.Session!);
        recipeVersion = recipe.Version;
    }

    public async Task ChangeChannelAsync(string operation, string id)
    {
        // This guard also covers stale hit regions, Enter, double-click and context menus.
        var channel = state.Channels.FirstOrDefault(c => c.Id == id);
        if (channel?.CanEnter != true) { Toast?.Invoke("无权进入该频道"); return; }
        if (!state.Connected || state.Busy || disposed) return;
        if (operation == "select" && channel.Kind != "broadcast" && !channel.CanTransmit)
        { Toast?.Invoke("无发射权限"); return; }
        if (operation == "join" && state.Channels.Any(c => c.Kind == "broadcast" && state.Listening.Contains(c.Id) && c.Id != id))
        { Toast?.Invoke("广播进行中，独占"); return; }
        state.Busy = true; Changed?.Invoke();
        try
        {
            await gate.WaitAsync(lifetime.Token);
            try
            {
                if (!state.Connected) return;
                var recipe = operation switch
                {
                    "select" => await client.SelectChannelAsync(id, lifetime.Token),
                    "join" => await client.JoinChannelAsync(id, lifetime.Token),
                    "leave" => await client.LeaveChannelAsync(id, lifetime.Token),
                    _ => throw new ArgumentException("Unknown channel operation")
                };
                // Save the accepted recipe before media or refresh can fail.
                state.TxChannelId = recipe.TxChannelId;
                state.Listening = (recipe.Channels ?? []).ToHashSet();
                await ReconcileRecipeAsync(true, lifetime.Token);
                await RefreshAsync(true, lifetime.Token);
            }
            finally { gate.Release(); }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (ControlClient.ApiException ex) when (ex.StatusCode is 400 or 403 or 404 or 409)
        { Toast?.Invoke(ex.StatusCode == 403 ? "无权进入该频道" : ex.Message); }
        catch (Exception ex) { Disconnect(ex); }
        finally { state.Busy = false; Changed?.Invoke(); }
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
        if (!state.Connected || state.Busy) return;
        await gate.WaitAsync(lifetime.Token);
        try { await RefreshAsync(true, lifetime.Token); }
        catch (Exception ex) { Disconnect(ex); }
        finally { gate.Release(); Changed?.Invoke(); }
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
        lifetime.Cancel(); await polling;
        await gate.WaitAsync();
        try
        {
            await client.LeaveAsync(); login = null; recipeVersion = null;
            state.Session = null; state.Channels.Clear(); state.Members.Clear(); state.Roles.Clear();
            state.Administration = null;
            state.Listening.Clear(); state.TxChannelId = null; state.Connected = state.Reconnecting = false;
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
