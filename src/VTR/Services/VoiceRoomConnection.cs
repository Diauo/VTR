using LiveKit.Rtc;

namespace VTR.Services;

// The transport boundary also lets the recipe/retry policy run without native devices.
public interface IVoiceRoomConnection : IDisposable
{
    event Action? Disconnected;
    event Action<string, string>? RemoteStarted;
    event Action<string>? RemoteEnded;
    event Action<string, short[]>? RemoteAudio;
    event Action<string, byte[]>? DataReceived;
    Task ConnectAsync(string url, string token, bool publish, CancellationToken ct);
    void SetTalking(bool on);
    Task PushAsync(short[] frame, CancellationToken ct);
}

internal sealed class VoiceRoomConnection : IVoiceRoomConnection
{
    readonly Room room = new();
    readonly object gate = new();
    sealed class Subscription(AudioStream stream, RemoteAudioTrack track)
    {
        int _disposed;
        public AudioStream Stream { get; } = stream;
        public RemoteAudioTrack Track { get; } = track;
        public void DisposeOnce()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                try { Stream.Dispose(); } catch { }
        }
    }
    readonly Dictionary<string, Subscription> streams = new();
    AudioSource? source;
    LocalAudioTrack? track;
    Task? connectTask;
    int roomReleased;
    bool disposed, talking;
    CancellationTokenSource transmit = new();
    public event Action? Disconnected;
    public event Action<string, string>? RemoteStarted;
    public event Action<string>? RemoteEnded;
    public event Action<string, short[]>? RemoteAudio;
    public event Action<string, byte[]>? DataReceived;

    public VoiceRoomConnection()
    {
        room.Disconnected += (_, _) => { if (!IsDisposed) Disconnected?.Invoke(); };
        // Use our per-room retry policy instead of retaining SDK reconnect references.
        room.Reconnecting += (_, _) => { if (!IsDisposed) Disconnected?.Invoke(); };
        room.DataReceived += (_, e) =>
        {
            if (!IsDisposed && e.Participant == null && (e.Topic == "vtr.bgm.state" || e.Topic == "vtr.stt.subtitle"))
                DataReceived?.Invoke(e.Topic, e.Data.ToArray());
        };
        room.TrackSubscribed += (_, e) =>
        {
            if (IsDisposed || e.Track is not RemoteAudioTrack audio) return;
            var identity = e.Participant.Identity;
            AudioStream stream;
            try { stream = new AudioStream(audio, MicFrames.SampleRate, 1); }
            catch { return; }
            var sub = new Subscription(stream, audio);
            Subscription? previous;
            lock (gate)
            {
                if (disposed) { sub.DisposeOnce(); return; }
                streams.Remove(identity, out previous);
                streams[identity] = sub;
            }
            previous?.DisposeOnce();
            if (!audio.IsMuted && !IsDisposed) RemoteStarted?.Invoke(identity, identity);
            _ = ReadAsync(identity, sub);
        };
        room.TrackUnsubscribed += (_, e) =>
        {
            if (!IsDisposed && e.Track is RemoteAudioTrack) End(e.Participant.Identity, e.Track.Sid);
        };
        room.TrackMuted += (_, e) =>
        {
            bool active;
            lock (gate) active = !disposed && streams.GetValueOrDefault(e.Participant.Identity)?.Track.Sid == e.Publication.Sid;
            if (active) RemoteEnded?.Invoke(e.Participant.Identity);
        };
        room.TrackUnmuted += (_, e) =>
        {
            bool active;
            lock (gate) active = !disposed && streams.GetValueOrDefault(e.Participant.Identity)?.Track.Sid == e.Publication.Sid;
            if (active) RemoteStarted?.Invoke(e.Participant.Identity, e.Participant.Identity);
        };
        room.ParticipantDisconnected += (_, participant) => { if (!IsDisposed) End(participant.Identity); };
    }

    bool IsDisposed { get { lock (gate) return disposed; } }

    void End(string identity, string? sid = null)
    {
        Subscription? subscription;
        lock (gate)
        {
            if (sid != null && streams.GetValueOrDefault(identity)?.Track.Sid != sid) return;
            streams.Remove(identity, out subscription);
        }
        if (subscription != null) { subscription.DisposeOnce(); RemoteEnded?.Invoke(identity); }
    }
    async Task ReadAsync(string identity, Subscription sub)
    {
        try
        {
            await foreach (var e in sub.Stream)
            {
                bool active;
                lock (gate) active = !disposed && ReferenceEquals(streams.GetValueOrDefault(identity), sub) && !sub.Track.IsMuted;
                if (active && e.Frame.DataArray is { Length: > 0 } pcm) RemoteAudio?.Invoke(identity, pcm);
            }
        }
        catch (Exception) { /* Unsubscribe/disconnect disposes the stream. */ }
        finally
        {
            bool removed;
            lock (gate) { removed = ReferenceEquals(streams.GetValueOrDefault(identity), sub); if (removed) streams.Remove(identity); }
            if (removed) RemoteEnded?.Invoke(identity);
            sub.DisposeOnce();
        }
    }
    public async Task ConnectAsync(string url, string token, bool publish, CancellationToken ct)
    {
        Task pendingConnect;
        lock (gate)
        {
            ct.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(disposed, this);
            pendingConnect = room.ConnectAsync(url, token, new RoomOptions { AutoSubscribe = true });
            connectTask = pendingConnect;
        }
        try
        {
            await pendingConnect.WaitAsync(ct);
        }
        finally
        {
            if (pendingConnect.IsCompleted)
            {
                lock (gate) { if (ReferenceEquals(connectTask, pendingConnect)) connectTask = null; }
            }
        }
        lock (gate) { ct.ThrowIfCancellationRequested(); ObjectDisposedException.ThrowIf(disposed, this); }
        if (!publish) return;
        // Every room owns its own source and track, muted before publication.
        var input = new AudioSource(MicFrames.SampleRate, 1, 40);
        LocalAudioTrack mic;
        try { mic = LocalAudioTrack.Create("mic", input); }
        catch { input.Dispose(); throw; }
        lock (gate)
        {
            if (disposed) { mic.Dispose(); input.Dispose(); throw new OperationCanceledException(ct); }
            source = input; track = mic; mic.Mute();
        }
        await room.LocalParticipant!.PublishTrackAsync(mic).WaitAsync(ct);
    }
    public void SetTalking(bool on)
    {
        try
        {
            lock (gate)
            {
                if (disposed || track == null) return;
                if (on && !talking) { transmit.Dispose(); transmit = new(); }
                talking = on;
                if (on) track.Unmute();
                else { transmit.Cancel(); track.Mute(); source?.ClearQueue(); }
            }
        }
        catch { Dispose(); throw; } // A failed mute must close the room, never leave an open track.
    }
    public Task PushAsync(short[] frame, CancellationToken ct)
    {
        lock (gate)
        {
            if (disposed || !talking || ct.IsCancellationRequested || source == null) return Task.CompletedTask;
            // Enqueue under the mute lock, await outside it. Release cancels the pending
            // write and clears the native queue without waiting for a stalled source.
            try
            {
                return source.CaptureFrameAsync(new AudioFrame(frame, MicFrames.SampleRate, 1, frame.Length), transmit.Token);
            }
            catch (ObjectDisposedException)
            {
                return Task.CompletedTask;
            }
        }
    }
    void ReleaseRoomOnce()
    {
        if (Interlocked.Exchange(ref roomReleased, 1) != 0) return;
        try { room.Disconnect(); } catch { }
        try { room.Dispose(); } catch { }
    }
    public void Dispose()
    {
        Subscription[] subscriptions;
        LocalAudioTrack? mic;
        AudioSource? input;
        Task? pendingConnect;
        lock (gate)
        {
            if (disposed) return;
            disposed = true; talking = false;
            try { transmit.Cancel(); } catch { }
            try { transmit.Dispose(); } catch { }
            mic = track; input = source; track = null; source = null;
            subscriptions = streams.Values.ToArray(); streams.Clear();
            pendingConnect = connectTask;
        }
        try { mic?.Mute(); input?.ClearQueue(); } catch { }
        foreach (var subscription in subscriptions) subscription.DisposeOnce();
        try { mic?.Dispose(); } catch { }
        try { input?.Dispose(); } catch { }
        // 若原生 room.ConnectAsync 仍在飞行中（例如 8s 连接超时取消），等待其落定后再释放 Room 句柄，
        // 避免在 livekit_ffi.dll 仍在处理异步建连回调时并发销毁底层句柄。
        if (pendingConnect is { IsCompleted: false })
            _ = pendingConnect.ContinueWith(_ => ReleaseRoomOnce(), TaskScheduler.Default);
        else
            ReleaseRoomOnce();
    }
}
