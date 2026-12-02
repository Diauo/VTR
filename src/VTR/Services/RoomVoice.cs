namespace VTR.Services;

/// <summary>Recipe-owned rooms, independent retry loops, and one selected stream per identity.</summary>
public sealed class RoomVoice : IAsyncDisposable
{
    sealed class Entry
    {
        public required string ChannelId, Name, Token;
        public int Priority;
        public bool CanPublish, IsActiveTx, Ready;
        public IVoiceRoomConnection? Connection;
        public readonly CancellationTokenSource Stop = new();
        public Task Worker = Task.CompletedTask;
        public int Sending;
    }
    sealed record Remote(Entry Entry, string Identity, string Display);
    readonly object gate = new();
    readonly SemaphoreSlim recipes = new(1, 1);
    readonly Dictionary<string, Entry> rooms = new();
    readonly Dictionary<string, Remote> remotes = new();
    readonly Dictionary<string, string> selected = new();
    readonly List<Task> backgroundStops = new();
    readonly Func<IVoiceRoomConnection> factory;
    readonly Func<TimeSpan, CancellationToken, Task> delay;
    readonly TimeSpan timeout;
    string url = "", identity = "";
    bool talking, disposed;
    long framesSent, voiceFrames;
    float txPeak;
    public RoomVoice(Func<IVoiceRoomConnection>? factory = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null, TimeSpan? connectTimeout = null)
    {
        this.factory = factory ?? (() => new VoiceRoomConnection());
        this.delay = delay ?? Task.Delay;
        timeout = connectTimeout ?? TimeSpan.FromSeconds(8);
    }
    public event Action<string, short[]>? RemoteAudio;
    public event Action<string, string>? RemoteStarted;
    public event Action<string>? RemoteEnded;
    public event Action<string, string, byte[]>? DataReceived;
    public event Action<string>? Log;
    public event Action? Changed;
    public event Action? ConnectionLost;
    public event Action<string>? Connected;
    public event Action<string>? CaptureFailed;
    public bool PublisherReady { get { lock (gate) return rooms.Values.Any(e => e.Ready && e.CanPublish && e.IsActiveTx); } }
    public string? ReadyTxChannelId { get { lock (gate) return rooms.Values.FirstOrDefault(e => e.Ready && e.CanPublish && e.IsActiveTx)?.ChannelId; } }
    public bool IsChannelPublisherReady(string? channelId)
    {
        if (string.IsNullOrEmpty(channelId)) return false;
        lock (gate) return rooms.TryGetValue(channelId, out var e) && e.Ready && e.CanPublish && e.IsActiveTx;
    }
    public bool IsChannelConnected(string? channelId)
    {
        if (string.IsNullOrEmpty(channelId)) return false;
        lock (gate) return rooms.TryGetValue(channelId, out var e) && e.Ready;
    }
    public int RoomCount { get { lock (gate) return rooms.Count; } }
    public int ConnectedRoomCount { get { lock (gate) return rooms.Values.Count(e => e.Ready); } }
    public IReadOnlySet<string> ConnectedIds { get { lock (gate) return rooms.Values.Where(e => e.Ready).Select(e => e.ChannelId).ToHashSet(); } }
    public int SubscriptionCount { get { lock (gate) return remotes.Count; } }
    public IReadOnlyList<string> RoomNames { get { lock (gate) return rooms.Values.Select(e => e.Name).ToList(); } }
    public IReadOnlyList<string> ConnectedNames { get { lock (gate) return rooms.Values.Where(e => e.Ready).Select(e => e.Name).ToList(); } }
    public long FramesSent => Interlocked.Read(ref framesSent);
    public long VoiceFramesSent => Interlocked.Read(ref voiceFrames);
    public float TxPeak => txPeak;

    public Task ApplyRecipeAsync(IEnumerable<(string ChannelId, string Name, int Priority, string Token, bool CanPublish)> specs,
        string identity, string url)
        => ApplyRecipeAsync(specs.Select(s => (s.ChannelId, s.Name, s.Priority, s.Token, s.CanPublish, s.CanPublish)), identity, url);

    public async Task ApplyRecipeAsync(IEnumerable<(string ChannelId, string Name, int Priority, string Token, bool CanPublish, bool IsActiveTx)> specs,
        string identity, string url)
    {
        await recipes.WaitAsync();
        try
        {
            if (disposed) return;
            var wanted = specs.DistinctBy(s => s.ChannelId).ToDictionary(s => s.ChannelId);
            List<Entry> rebuilt;
            List<Entry> leaving;
            lock (gate)
            {
                bool reset = this.url != url || this.identity != identity;
                this.url = url; this.identity = identity;
                var removed = rooms.Values.Where(e => reset || !wanted.TryGetValue(e.ChannelId, out var s) || s.CanPublish != e.CanPublish).ToList();
                rebuilt = removed.Where(e => wanted.ContainsKey(e.ChannelId)).ToList();
                leaving = removed.Where(e => !wanted.ContainsKey(e.ChannelId)).ToList();

                // 仅当活跃发射路由发生变化时中断当前推流，避免收听频道变更或配方刷新打断正在说话的语音。
                bool txChanged = reset || removed.Any(e => e.IsActiveTx) ||
                    wanted.Values.Any(s => s.IsActiveTx != (rooms.TryGetValue(s.ChannelId, out var cur) && cur.IsActiveTx));
                if (txChanged) SetTalking(false);

                foreach (var e in removed) Detach(e);
                var rebuiltIds = rebuilt.Select(e => e.ChannelId).ToHashSet();

                // 未重建的保留房间（含 prewarm 预发布房间）原位更新活跃发射标记，零重连切换；
                // 新增房间立即并行启动连接，不被离开房间的销毁阻塞。
                foreach (var s in wanted.Values)
                {
                    if (rebuiltIds.Contains(s.ChannelId)) continue;
                    if (rooms.TryGetValue(s.ChannelId, out var existing))
                    {
                        existing.Name = s.Name; existing.Priority = s.Priority; existing.Token = s.Token;
                        existing.IsActiveTx = s.IsActiveTx;
                        continue;
                    }
                    var e = new Entry
                    {
                        ChannelId = s.ChannelId, Name = s.Name, Token = s.Token,
                        Priority = s.Priority, CanPublish = s.CanPublish, IsActiveTx = s.IsActiveTx
                    };
                    rooms[e.ChannelId] = e;
                    e.Worker = Task.Run(() => RunAsync(e));
                }
                if (leaving.Count > 0) TrackBackgroundStop(StopAsync(leaving));
                foreach (var person in remotes.Values.Select(r => r.Identity).Distinct().ToArray()) Choose(person);
            }
            // 同房间 CanPublish 角色变化（如旧服务端切台或禁言变更）必须先等旧连接断开再重连，避免 LiveKit DUPLICATE_IDENTITY。
            if (rebuilt.Count > 0)
            {
                await StopAsync(rebuilt);
                lock (gate)
                {
                    if (disposed) return;
                    foreach (var old in rebuilt)
                    {
                        if (!wanted.TryGetValue(old.ChannelId, out var s) || rooms.ContainsKey(s.ChannelId)) continue;
                        var e = new Entry
                        {
                            ChannelId = s.ChannelId, Name = s.Name, Token = s.Token,
                            Priority = s.Priority, CanPublish = s.CanPublish, IsActiveTx = s.IsActiveTx
                        };
                        rooms[e.ChannelId] = e;
                        e.Worker = Task.Run(() => RunAsync(e));
                    }
                    foreach (var person in remotes.Values.Select(r => r.Identity).Distinct().ToArray()) Choose(person);
                }
            }
            Changed?.Invoke();
        }
        finally { recipes.Release(); }
    }
    bool Current(Entry e) => !disposed && rooms.GetValueOrDefault(e.ChannelId) == e && !e.Stop.IsCancellationRequested;
    async Task RunAsync(Entry e)
    {
        int attempt = 0;
        while (!e.Stop.IsCancellationRequested)
        {
            IVoiceRoomConnection? connection = null;
            var lost = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                connection = factory();
                var active = connection;
                lock (gate)
                {
                    if (!Current(e)) return;
                    e.Connection = connection;
                }
                connection.Disconnected += () =>
                {
                    lock (gate)
                    {
                        if (e.Connection != active) return;
                        // Invalidate references before allowing either a retry or another mic frame.
                        e.Connection = null; e.Ready = false;
                        if (e.CanPublish && e.IsActiveTx) talking = false;
                        ClearRemotes(e); lost.TrySetResult();
                    }
                    ConnectionLost?.Invoke(); Changed?.Invoke();
                };
                connection.RemoteStarted += (person, display) =>
                {
                    lock (gate)
                    {
                        if (!Current(e) || e.Connection != active || person == identity) return;
                        remotes[e.ChannelId + "|" + person] = new(e, person, display); Choose(person);
                    }
                    Changed?.Invoke();
                };
                connection.RemoteEnded += person =>
                {
                    lock (gate)
                    {
                        if (e.Connection != active) return;
                        remotes.Remove(e.ChannelId + "|" + person); Choose(person);
                    }
                    Changed?.Invoke();
                };
                connection.RemoteAudio += (person, pcm) =>
                {
                    lock (gate)
                    {
                        var key = e.ChannelId + "|" + person;
                        if (Current(e) && e.Connection == active && selected.GetValueOrDefault(person) == key) RemoteAudio?.Invoke(key, pcm);
                    }
                };
                connection.DataReceived += (topic, data) => { lock (gate) if (Current(e) && e.Connection == active) DataReceived?.Invoke(e.ChannelId, topic, data); };
                string token, address;
                lock (gate) { token = e.Token; address = url; }
                using (var connect = CancellationTokenSource.CreateLinkedTokenSource(e.Stop.Token))
                {
                    connect.CancelAfter(timeout);
                    await connection.ConnectAsync(address, token, e.CanPublish, connect.Token).WaitAsync(connect.Token);
                }
                lock (gate)
                {
                    if (!Current(e) || e.Connection != connection) throw new IOException("Room disconnected during connection");
                    e.Ready = true;
                    connection.SetTalking(talking && e.CanPublish && e.IsActiveTx);
                }
                attempt = 0;
                Log?.Invoke($"[{e.Name}] 已连接"); Connected?.Invoke(e.ChannelId); Changed?.Invoke();
                await lost.Task.WaitAsync(e.Stop.Token);
            }
            catch (OperationCanceledException) when (e.Stop.IsCancellationRequested) { break; }
            catch (Exception ex) { Log?.Invoke($"[{e.Name}] 连接失败或超时：{ex.Message}"); }
            finally
            {
                lock (gate)
                {
                    if (e.Connection == connection) { e.Connection = null; e.Ready = false; ClearRemotes(e); }
                }
                try { connection?.Dispose(); } catch { }
                Changed?.Invoke();
            }
            if (e.Stop.IsCancellationRequested) break;
            try
            {
                var seconds = new[] { 1, 2, 4, 8, 15 }[Math.Min(attempt++, 4)];
                Log?.Invoke($"[{e.Name}] {seconds}s 后重连");
                await delay(TimeSpan.FromSeconds(seconds), e.Stop.Token);
            }
            catch (OperationCanceledException) { break; }
        }
    }
    // Stable tie breaking avoids alternating buffers when equal-priority subscriptions arrive.
    void Choose(string person)
    {
        var winner = remotes.Where(r => r.Value.Identity == person).OrderByDescending(r => r.Value.Entry.Priority)
            .ThenBy(r => r.Key, StringComparer.Ordinal).FirstOrDefault();
        selected.TryGetValue(person, out var previous);
        if (previous == winner.Key) return;
        if (previous != null) { selected.Remove(person); RemoteEnded?.Invoke(previous); }
        if (winner.Value != null) { selected[person] = winner.Key; RemoteStarted?.Invoke(winner.Key, winner.Value.Display); }
    }
    void ClearRemotes(Entry e)
    {
        var people = remotes.Where(r => r.Value.Entry == e).Select(r => r.Value.Identity).Distinct().ToArray();
        foreach (var key in remotes.Where(r => r.Value.Entry == e).Select(r => r.Key).ToArray()) remotes.Remove(key);
        foreach (var person in people) Choose(person);
    }
    void Detach(Entry e)
    {
        rooms.Remove(e.ChannelId); e.Stop.Cancel(); e.Ready = false;
        try { e.Connection?.SetTalking(false); } catch { }
        e.Connection = null; ClearRemotes(e);
    }
    void TrackBackgroundStop(Task task)
    {
        backgroundStops.Add(task);
        _ = task.ContinueWith(t => { lock (gate) backgroundStops.Remove(t); }, TaskScheduler.Default);
    }
    static Task StopAsync(IEnumerable<Entry> removed)
        => Task.WhenAll(removed.Select(async e => { try { await e.Worker; } finally { e.Stop.Dispose(); } }));
    public void SetTalking(bool on)
    {
        string? failure = null;
        lock (gate)
        {
            if (talking == on) return;
            talking = on;
            var targets = rooms.Values.Where(e => e.Ready).Select(e => (e.Connection, Publish: e.CanPublish && e.IsActiveTx)).ToArray();
            foreach (var (connection, publish) in targets)
            {
                try { connection?.SetTalking(on && publish); }
                catch (Exception ex) { failure = "麦克风静音切换失败：" + ex.Message; break; }
            }
            if (failure != null)
            {
                talking = false;
                foreach (var (connection, _) in targets)
                    try { connection?.SetTalking(false); } catch { try { connection?.Dispose(); } catch { } }
            }
        }
        if (failure != null) CaptureFailed?.Invoke(failure);
    }
    public void PushMicFrame(short[] frame)
    {
        float peak = 0;
        foreach (short sample in frame) peak = Math.Max(peak, Math.Abs((int)sample) / 32768f);
        txPeak = peak;
        lock (gate)
        {
            if (!talking || disposed) return;
            foreach (var e in rooms.Values.Where(e => e.Ready && e.CanPublish && e.IsActiveTx && e.Connection != null))
            {
                // At most one frame per room in flight. A stalled room cannot queue stale speech.
                if (Interlocked.CompareExchange(ref e.Sending, 1, 0) != 0) continue;
                _ = PushOneAsync(e, e.Connection!, frame);
            }
            Interlocked.Increment(ref framesSent);
            if (peak > .01f) Interlocked.Increment(ref voiceFrames);
        }
    }
    async Task PushOneAsync(Entry e, IVoiceRoomConnection connection, short[] frame)
    {
        try { await connection.PushAsync(frame, e.Stop.Token); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { CaptureFailed?.Invoke("麦克风推帧失败：" + ex.Message); }
        finally { Interlocked.Exchange(ref e.Sending, 0); }
    }
    public async Task LeaveAllAsync()
    {
        await recipes.WaitAsync();
        try
        {
            List<Entry> removed;
            Task[] pending;
            lock (gate)
            {
                SetTalking(false);
                removed = rooms.Values.ToList();
                foreach (var e in removed) Detach(e);
                pending = backgroundStops.ToArray();
            }
            await StopAsync(removed);
            if (pending.Length > 0) await Task.WhenAll(pending);
            Changed?.Invoke();
        }
        finally { recipes.Release(); }
    }
    public async ValueTask DisposeAsync() { lock (gate) disposed = true; await LeaveAllAsync(); }
}
