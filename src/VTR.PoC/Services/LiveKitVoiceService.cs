using System.Collections.Concurrent;
using System.Threading.Channels;
using LiveKit.Rtc;

namespace VTR.Services;

/// <summary>
/// LiveKit 语音链路：连接房间、发布本地麦克风轨道、订阅远端音频。
///
/// PTT 采用「PCM 静音门控」而不是发布/取消发布轨道：
///   · 音频轨一直在线，PTT 关闭时持续推送等长静音帧（不是停止推送），
///     这样对端的抖动缓冲不会饿死，恢复说话时不会出现咔哒或重建延迟；
///   · 采集设备也从不停止，避免反复开关设备带来的几十~几百毫秒延迟。
/// </summary>
public sealed class LiveKitVoiceService : IAsyncDisposable
{
    private Room? _room;
    private AudioSource? _source;
    private LocalAudioTrack? _track;
    private CancellationTokenSource? _cts;

    private readonly Channel<short[]> _micQueue =
        Channel.CreateBounded<short[]>(new BoundedChannelOptions(50)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        });

    private readonly ConcurrentDictionary<string, byte> _pumping = new();
    private Task? _micPump;

    private volatile bool _muted = true;
    public bool Muted { get => _muted; set => _muted = value; }
    public bool Connected => _room is not null;
    public long FramesSent => Interlocked.Read(ref _framesSent);
    private long _framesSent;

    // 诊断：真正带声音的帧有多少（Muted 时推的是静音帧，那条链路照样在跑）
    private long _framesVoice;
    public long VoiceFramesSent => Interlocked.Read(ref _framesVoice);
    private float _txPeak;
    public float TxPeak => _txPeak;

    public event Action<string>? Log;
    public event Action<string, short[]>? RemoteAudio;
    public event Action<string>? RemoteTrackStarted;
    public event Action<string>? RemoteTrackEnded;
    public event Action? ParticipantsChanged;

    /// <summary>被动断开（被踢/超时/服务端关闭），供界面标记异常。</summary>
    public event Action? Disconnected;

    /// <summary>当前房间里其他参与者（不含自己）。</summary>
    public IReadOnlyList<string> RemoteIdentities()
    {
        var room = _room;
        if (room is null) return Array.Empty<string>();
        try { return room.RemoteParticipants.Keys.ToList(); }
        catch { return Array.Empty<string>(); }
    }

    public int ParticipantCount =>
        _room is null ? 0 : 1 + _room.RemoteParticipants.Count;

    public async Task ConnectAsync(string url, string token)
    {
        await DisconnectAsync();

        var room = new Room();
        _room = room;
        _cts = new CancellationTokenSource();

        room.ParticipantConnected += (_, p) =>
        {
            Log?.Invoke($"参与者加入: {p.Identity}");
            ParticipantsChanged?.Invoke();
        };
        room.ParticipantDisconnected += (_, p) =>
        {
            Log?.Invoke($"参与者离开: {p.Identity}");
            RemoteTrackEnded?.Invoke(p.Identity);
            ParticipantsChanged?.Invoke();
        };
        room.TrackSubscribed += (_, e) =>
        {
            if (e.Track is RemoteAudioTrack audio)
            {
                Log?.Invoke($"订阅到远端音频: {e.Participant.Identity}");
                RemoteTrackStarted?.Invoke(e.Participant.Identity);
                _ = PumpRemoteAsync(e.Participant.Identity, audio);
            }
        };
        room.TrackUnsubscribed += (_, e) =>
        {
            if (e.Track is RemoteAudioTrack)
            {
                Log?.Invoke($"取消订阅: {e.Participant.Identity}");
                RemoteTrackEnded?.Invoke(e.Participant.Identity);
            }
        };
        room.Disconnected += (_, _) =>
        {
            Log?.Invoke("房间连接已断开");
            ParticipantsChanged?.Invoke();
            Disconnected?.Invoke();
        };

        Log?.Invoke($"正在连接 {url} …");
        await room.ConnectAsync(url, token, new RoomOptions { AutoSubscribe = true });

        // 丢掉上一次连接残留在队列里的旧音频，避免重连时先播一段"过去的声音"
        while (_micQueue.Reader.TryRead(out _)) { }

        _source = new AudioSource(AudioService.SampleRate, 1);
        _track = LocalAudioTrack.Create("mic", _source);
        await room.LocalParticipant!.PublishTrackAsync(_track);

        _micPump = Task.Run(MicPumpAsync);
        Log?.Invoke($"已连接房间 {room.Name}，麦克风轨道已发布");
        ParticipantsChanged?.Invoke();
    }

    public async Task DisconnectAsync()
    {
        try { _cts?.Cancel(); } catch { }
        while (_micQueue.Reader.TryRead(out _)) { }
        var room = _room;
        _room = null;
        _source = null;
        _track = null;
        _pumping.Clear();

        if (room is not null)
        {
            try { await room.DisconnectAsync(); } catch (Exception ex) { Log?.Invoke("断开异常: " + ex.Message); }
        }
        _cts?.Dispose();
        _cts = null;
        ParticipantsChanged?.Invoke();
    }

    /// <summary>由 AudioService 的 10ms 帧驱动；PTT 关闭时替换为等长静音帧。</summary>
    public void PushMicFrame(short[] frame)
    {
        if (_room is null || _source is null) return;

        short[] payload;
        if (Muted)
        {
            payload = new short[frame.Length];
        }
        else
        {
            payload = frame;
            float peak = 0f;
            for (int i = 0; i < frame.Length; i++)
            {
                float a = Math.Abs((int)frame[i]) / 32768f;   // short.MinValue 会溢出
                if (a > peak) peak = a;
            }
            if (peak > 0.005f) Interlocked.Increment(ref _framesVoice);
            if (peak > _txPeak) _txPeak = peak;
        }

        _micQueue.Writer.TryWrite(payload);
    }

    private async Task MicPumpAsync()
    {
        var ct = _cts?.Token ?? CancellationToken.None;
        try
        {
            await foreach (var frame in _micQueue.Reader.ReadAllAsync(ct))
            {
                var src = _source;
                if (src is null) continue;
                var audioFrame = new AudioFrame(frame, AudioService.SampleRate, 1, frame.Length);
                await src.CaptureFrameAsync(audioFrame);
                Interlocked.Increment(ref _framesSent);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log?.Invoke("麦克风推流结束: " + ex.Message); }
    }

    private async Task PumpRemoteAsync(string identity, RemoteAudioTrack track)
    {
        if (!_pumping.TryAdd(identity, 0)) return;
        var ct = _cts?.Token ?? CancellationToken.None;
        try
        {
            using var stream = new AudioStream(track, AudioService.SampleRate, 1);
            await foreach (var frameEvent in stream.WithCancellation(ct))
            {
                var data = frameEvent.Frame.DataArray;
                if (data is { Length: > 0 })
                {
                    // 订阅者（界面/播放）抛异常不能把这条音频流带走
                    try { RemoteAudio?.Invoke(identity, data.ToArray()); }
                    catch (Exception ex) { Log?.Invoke($"远端音频处理异常({identity}): {ex.Message}"); }
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log?.Invoke($"远端音频流结束({identity}): {ex.Message}");
        }
        finally
        {
            _pumping.TryRemove(identity, out _);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await DisconnectAsync();
    }
}
