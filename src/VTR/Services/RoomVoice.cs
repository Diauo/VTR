using LiveKit.Rtc;

namespace VTR.Services;

/// <summary>
/// 多 Room 语音层：通话频道 1 条 + 每个绑定的广播频道 1 条。
/// - 只发布"有 transmit 权限"的房间（服务端 token 里 canPublish 决定）
/// - PTT 用 Mute/Unmute 控制，不做重新协商
/// - 远端音频按 "频道ID|身份" 键送进 AudioService
/// </summary>
public sealed class RoomVoice : IAsyncDisposable
{
    private sealed class Entry
    {
        public required string ChannelId;
        public required string Name;
        public bool CanPublish;
        public Room? Room;
        public AudioSource? Source;
        public LocalAudioTrack? Track;
        public LocalTrackPublication? Publication;
        public int Subscriptions;
    }

    private readonly Dictionary<string, Entry> _rooms = new();
    private readonly Dictionary<string, CancellationTokenSource> _retry = new();
    private readonly object _gate = new();
    private Dictionary<string, (string ChannelId, string Name, int Priority, string Token, bool CanPublish)> _specs = new();
    private string _url = "";

    public event Action<string, short[]>? RemoteAudio;     // key, pcm
    public event Action<string, string>? RemoteStarted;    // key, display
    public event Action<string>? RemoteEnded;              // key
    public event Action<string, string, byte[]>? DataReceived; // channel, topic, payload
    public event Action<string>? Log;
    public event Action? Changed;
    public event Action? ConnectionLost;
    public event Action<string>? Connected;

    public bool PublisherReady { get { lock (_gate) return _rooms.Values.Any(r => r.CanPublish && r.Room != null && r.Source != null); } }
    public long FramesSent => Interlocked.Read(ref _framesSent);
    public long VoiceFramesSent => Interlocked.Read(ref _framesVoice);
    public float TxPeak => _txPeak;
    public int RoomCount { get { lock (_gate) return _rooms.Count; } }
    public int SubscriptionCount { get { lock (_gate) return _rooms.Values.Sum(r => r.Subscriptions); } }
    public IReadOnlyList<string> RoomNames { get { lock (_gate) return _rooms.Values.Select(r => r.Name).ToList(); } }
    public IReadOnlyList<string> ConnectedNames { get { lock (_gate) return _rooms.Values.Where(r => r.Room is not null).Select(r => r.Name).ToList(); } }

    private long _framesSent;
    private long _framesVoice;
    private float _txPeak;
    private volatile bool _talking;
    private string _identity = "";
    private volatile bool _disposed;

    private const int ConnectTimeoutMs = 8000;   // 单房超时：端口耗尽/网络异常时不得拖累其他频道

    public async Task ApplyRecipeAsync(IEnumerable<(string ChannelId, string Name, int Priority, string Token, bool CanPublish)> specs,
                                       string identity, string url)
    {
        SetTalking(false);
        _identity = identity;
        var wanted = specs.ToDictionary(s => s.ChannelId, s => s);
        _url = url;
        lock (_gate) _specs = wanted;

        // 1) 移除配方里没有的房间
        List<Entry> toRemove;
        lock (_gate) toRemove = _rooms.Values.Where(r => !wanted.TryGetValue(r.ChannelId, out var spec) || spec.CanPublish != r.CanPublish).ToList();
        foreach (var e in toRemove) await RemoveAsync(e);

        // 2) 并发加入新房间（每个独立超时）
        var adds = new List<Task>();
        foreach (var (cid, spec) in wanted)
        {
            bool exists;
            lock (_gate) exists = _rooms.ContainsKey(cid);
            if (exists) continue;
            var e = new Entry { ChannelId = cid, Name = spec.Name, CanPublish = spec.CanPublish };
            lock (_gate) _rooms[cid] = e;
            adds.Add(Task.Run(() => ConnectAsync(e, url, spec.Token)));
        }
        await Task.WhenAll(adds);
        Changed?.Invoke();
    }

    private async Task ConnectAsync(Entry e, string url, string token)
    {
        var room = new Room();
        try
        {
            room.DataReceived += (_, args) =>
            {
                // Server-originated packets have no remote participant. Ignore client packets.
                if (args.Participant == null && args.Topic == "vtr.bgm.state")
                    DataReceived?.Invoke(e.ChannelId, args.Topic, args.Data.ToArray());
            };
            room.TrackSubscribed += (_, args) => OnSubscribed(e, args);
            room.TrackUnsubscribed += (_, args) => Interlocked.Decrement(ref e.Subscriptions);
            room.ParticipantDisconnected += (_, _) => { e.Subscriptions = Math.Max(0, e.Subscriptions); Changed?.Invoke(); };
            room.Disconnected += (_, _) =>
            {
                lock (_gate) if (!_rooms.TryGetValue(e.ChannelId, out var current) || !ReferenceEquals(current, e)) return;
                SetTalking(false); ConnectionLost?.Invoke();
                Log?.Invoke($"[{e.Name}] 连接断开，准备重连");
                e.Room = null;
                e.Track = null;
                e.Source = null;
                ScheduleRetry(e.ChannelId);
                Changed?.Invoke();
            };

            var connect = room.ConnectAsync(url, token, new RoomOptions { AutoSubscribe = true });
            var done = await Task.WhenAny(connect, Task.Delay(ConnectTimeoutMs));
            if (done != connect)
            {
                Log?.Invoke($"[{e.Name}] 连接超时（{ConnectTimeoutMs} ms），进入重连");
                try { room.Disconnect(); } catch { }
                ScheduleRetry(e.ChannelId);
                Changed?.Invoke();
                return;
            }
            await connect;

            e.Room = room;
            Connected?.Invoke(e.ChannelId);
            Log?.Invoke($"[{e.Name}] 已连接（{room.RemoteParticipants.Count} 人）");

            if (e.CanPublish)
            {
                var src = new AudioSource(AudioService.SampleRate, 1);
                var track = LocalAudioTrack.Create("mic", src);
                e.Publication = await room.LocalParticipant!.PublishTrackAsync(track);
                e.Source = src;
                e.Track = track;
                try { track.Mute(); } catch { }   // 默认静音，PTT 才开
                Log?.Invoke($"[{e.Name}] 已发布麦克风（静音待发）");
            }
        }
        catch (Exception ex)
        {
            Log?.Invoke($"[{e.Name}] 连接失败：{ex.Message}");
            try { room.Disconnect(); } catch { }
            ScheduleRetry(e.ChannelId);
        }
        Changed?.Invoke();
    }

    private void OnSubscribed(Entry e, TrackSubscribedEventArgs args)
    {
        var identity = args.Participant.Identity;
        var key = e.ChannelId + "|" + identity;
        Interlocked.Increment(ref e.Subscriptions);
        if (args.Track is not RemoteAudioTrack audio)
        {
            Changed?.Invoke();
            return;
        }
        RemoteStarted?.Invoke(key, $"{e.Name} · {identity}");
        _ = Task.Run(async () =>
        {
            try
            {
                using var stream = new AudioStream(audio, AudioService.SampleRate, 1);
                await foreach (var ev in stream)
                {
                    if (_disposed) break;
                    var data = ev.Frame.DataArray;
                    if (data is { Length: > 0 }) RemoteAudio?.Invoke(key, data);
                }
            }
            catch { /* 房间销毁/退订时的正常中断 */ }
            finally { RemoteEnded?.Invoke(key); }
        });
        Changed?.Invoke();
    }

    /// <summary>单房失败后的指数退避重连（1/2/4/8/15 s），不影响其他频道。</summary>
    private void ScheduleRetry(string channelId)
    {
        CancellationTokenSource cts;
        lock (_gate)
        {
            if (_retry.ContainsKey(channelId)) return;
            cts = new CancellationTokenSource();
            _retry[channelId] = cts;
        }
        _ = Task.Run(async () =>
        {
            var delays = new[] { 1000, 2000, 4000, 8000, 15000 };
            try
            {
                for (int i = 0; i < delays.Length && !cts.IsCancellationRequested; i++)
                {
                    await Task.Delay(delays[i], cts.Token);
                    (string ChannelId, string Name, int Priority, string Token, bool CanPublish) spec;
                    Entry? entry;
                    lock (_gate)
                    {
                        if (!_specs.TryGetValue(channelId, out spec)) return;
                        if (!_rooms.TryGetValue(channelId, out entry)) return;
                        if (entry.Room is not null) return;
                    }
                    Log?.Invoke($"[{spec.Name}] 重连第 {i + 1} 次…");
                    await ConnectAsync(entry!, _url, spec.Token);
                    if (entry!.Room is not null) return;
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                lock (_gate) if (_retry.TryGetValue(channelId, out var current) && ReferenceEquals(current, cts)) _retry.Remove(channelId);
            }
        });
    }

    private async Task RemoveAsync(Entry e)
    {
        lock (_gate)
        {
            if (_retry.TryGetValue(e.ChannelId, out var cts)) { cts.Cancel(); _retry.Remove(e.ChannelId); }
            _rooms.Remove(e.ChannelId);
        }
        foreach (var v in new[] { e.ChannelId })
            RemoteEnded?.Invoke(v + "|*");
        try { if (e.Room is not null) await e.Room.DisconnectAsync(); } catch { }
        try { e.Room?.Disconnect(); } catch { }
        Log?.Invoke($"[{e.Name}] 已离开");
    }

    /// <summary>PTT 开关：对所有已发布轨道做 Mute/Unmute。</summary>
    public void SetTalking(bool on)
    {
        if (_talking == on) return;
        _talking = on;
        List<Entry> list;
        lock (_gate) list = _rooms.Values.Where(r => r.Track is not null).ToList();
        foreach (var e in list)
        {
            try { if (on && e.CanPublish) e.Track!.Unmute(); else e.Track!.Mute(); }
            catch (Exception ex) { Log?.Invoke($"[{e.Name}] 静音切换失败：{ex.Message}"); }
        }
    }

    /// <summary>把一帧麦克风音频推给所有已发布房间。</summary>
    public void PushMicFrame(short[] frame)
    {
        float peak = 0;
        for (int i = 0; i < frame.Length; i++) peak = Math.Max(peak, Math.Abs((int)frame[i]) / 32768f);
        Interlocked.Exchange(ref _txPeak, peak);
        if (!_talking) return;

        List<Entry> targets;
        lock (_gate) targets = _rooms.Values.Where(r => r.Room is not null && r.CanPublish).ToList();
        foreach (var e in targets)
        {
            if (e.Source is null) continue;
            _ = PushOne(e, frame, peak);
        }
        Interlocked.Increment(ref _framesSent);
        if (peak > 0.01f) Interlocked.Increment(ref _framesVoice);
    }

    private static async Task PushOne(Entry e, short[] frame, float peak)
    {
        try { await e.Source!.CaptureFrameAsync(new AudioFrame(frame, AudioService.SampleRate, 1, frame.Length)); }
        catch { }
    }

    public async Task LeaveAllAsync()
    {
        List<Entry> list;
        lock (_gate) list = _rooms.Values.ToList();
        foreach (var e in list) await RemoveAsync(e);
        Changed?.Invoke();
    }

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        await LeaveAllAsync();
    }
}
