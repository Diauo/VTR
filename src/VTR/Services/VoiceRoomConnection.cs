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
    sealed record Subscription(AudioStream Stream, RemoteAudioTrack Track);
    readonly Dictionary<string, Subscription> streams = new();
    AudioSource? source;
    LocalAudioTrack? track;
    bool disposed, talking;
    CancellationTokenSource transmit = new();
    public event Action? Disconnected;
    public event Action<string, string>? RemoteStarted;
    public event Action<string>? RemoteEnded;
    public event Action<string, short[]>? RemoteAudio;
    public event Action<string, byte[]>? DataReceived;

    public VoiceRoomConnection()
    {
        room.Disconnected += (_, _) => Disconnected?.Invoke();
        // Use our per-room retry policy instead of retaining SDK reconnect references.
        room.Reconnecting += (_, _) => Disconnected?.Invoke();
        room.DataReceived += (_, e) =>
        {
            if (e.Participant == null && e.Topic == "vtr.bgm.state") DataReceived?.Invoke(e.Topic, e.Data.ToArray());
        };
        room.TrackSubscribed += (_, e) =>
        {
            if (e.Track is not RemoteAudioTrack audio) return;
            var identity = e.Participant.Identity;
            var stream = new AudioStream(audio, MicFrames.SampleRate, 1);
            Subscription? previous;
            lock (gate)
            {
                if (disposed) { stream.Dispose(); return; }
                streams.Remove(identity, out previous);
                streams[identity] = new(stream, audio);
            }
            previous?.Stream.Dispose();
            if (!audio.IsMuted) RemoteStarted?.Invoke(identity, identity);
            _ = ReadAsync(identity, stream);
        };
        room.TrackUnsubscribed += (_, e) =>
        {
            if (e.Track is RemoteAudioTrack) End(e.Participant.Identity, e.Track.Sid);
        };
        room.TrackMuted += (_, e) =>
        {
            bool active;
            lock (gate) active = streams.GetValueOrDefault(e.Participant.Identity)?.Track.Sid == e.Publication.Sid;
            if (active) RemoteEnded?.Invoke(e.Participant.Identity);
        };
        room.TrackUnmuted += (_, e) =>
        {
            bool active;
            lock (gate) active = !disposed && streams.GetValueOrDefault(e.Participant.Identity)?.Track.Sid == e.Publication.Sid;
            if (active) RemoteStarted?.Invoke(e.Participant.Identity, e.Participant.Identity);
        };
        room.ParticipantDisconnected += (_, participant) => End(participant.Identity);
    }

    void End(string identity, string? sid = null)
    {
        Subscription? subscription;
        lock (gate)
        {
            if (sid != null && streams.GetValueOrDefault(identity)?.Track.Sid != sid) return;
            streams.Remove(identity, out subscription);
        }
        if (subscription != null) { subscription.Stream.Dispose(); RemoteEnded?.Invoke(identity); }
    }
    async Task ReadAsync(string identity, AudioStream stream)
    {
        try
        {
            await foreach (var e in stream)
            {
                bool active;
                lock (gate) active = !disposed && streams.GetValueOrDefault(identity) is { } subscription && subscription.Stream == stream && !subscription.Track.IsMuted;
                if (active && e.Frame.DataArray is { Length: > 0 } pcm) RemoteAudio?.Invoke(identity, pcm);
            }
        }
        catch (Exception) { /* Unsubscribe/disconnect disposes the stream. */ }
        finally
        {
            bool removed;
            lock (gate) { removed = streams.GetValueOrDefault(identity)?.Stream == stream; if (removed) streams.Remove(identity); }
            if (removed) RemoteEnded?.Invoke(identity);
            stream.Dispose();
        }
    }
    public async Task ConnectAsync(string url, string token, bool publish, CancellationToken ct)
    {
        await room.ConnectAsync(url, token, new RoomOptions { AutoSubscribe = true }).WaitAsync(ct);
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
            return source.CaptureFrameAsync(new AudioFrame(frame, MicFrames.SampleRate, 1, frame.Length), transmit.Token);
        }
    }
    public void Dispose()
    {
        Subscription[] subscriptions;
        LocalAudioTrack? mic;
        AudioSource? input;
        lock (gate)
        {
            if (disposed) return;
            disposed = true; talking = false; transmit.Cancel(); transmit.Dispose();
            mic = track; input = source; track = null; source = null;
            subscriptions = streams.Values.ToArray(); streams.Clear();
        }
        try { mic?.Mute(); input?.ClearQueue(); } catch { }
        foreach (var subscription in subscriptions) { try { subscription.Stream.Dispose(); } catch { } }
        try { mic?.Dispose(); } catch { }
        try { input?.Dispose(); } catch { }
        try { room.Disconnect(); } catch { }
        try { room.Dispose(); } catch { }
    }
}
