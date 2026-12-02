using System.Buffers;
using System.Collections.Concurrent;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace VTR.Services;

/// <summary>
/// Windows 音频：48kHz / 单声道 / 16bit 采集，立体声播放。
/// 采集持续运行（PTT 关闭时不推帧），避免反复开关设备带来的延迟与独占协商。
/// 固定 20ms 一帧（960 样本），与 Opus 帧长对齐。
/// </summary>
public sealed class AudioService : IDisposable
{
    public const int SampleRate = MicFrames.SampleRate;
    public const int FrameSamples = MicFrames.FrameSamples;      // 20ms
    public const int FrameBytes = FrameSamples * 2;

    private volatile WaveInEvent? _capture;
    private WaveOutEvent? _output;
    private readonly object _outputGate = new();
    private MixingSampleProvider? _mixer;
    private readonly ConcurrentDictionary<string, RemoteChannel> _remote = new();
    private readonly HashSet<string> _known = new();
    private readonly object _mixGate = new();
    private readonly Dictionary<string, string> _channelPans = new();
    private readonly HashSet<string> _voiceChannels = new();
    private readonly HashSet<string> _broadcastChannels = new();
    private readonly Dictionary<string, string> _radioEffects = new();
    private readonly Dictionary<string, float> _identityGains = new();
    private float _globalReceiveGain = 1f;
    private volatile float _micOutputGain = 1f;
    private string _radioFallback = "off";

    // 广播必须显式识别：未出现在语音列表的未知频道仍应使用全局音效。
    public void SetBroadcastChannels(IEnumerable<string> channelIds)
    {
        lock (_mixGate)
        {
            var ids = channelIds.ToHashSet();
            if (_broadcastChannels.SetEquals(ids)) return;
            _broadcastChannels.Clear(); _broadcastChannels.UnionWith(ids);
            UpdateRemoteEffects();
        }
    }

    public void SetRadioEffect(string channelId, string preset)
    {
        lock (_mixGate)
        {
            if (!string.IsNullOrEmpty(channelId)) _radioEffects[channelId] = preset;
            UpdateRemoteEffects();
        }
    }

    public void ApplyRadioEffects(IReadOnlyDictionary<string, string> perChannel, string fallback)
    {
        lock (_mixGate)
        {
            _radioEffects.Clear();
            foreach (var pair in perChannel) _radioEffects[pair.Key] = pair.Value;
            _radioFallback = fallback;
            UpdateRemoteEffects();
        }
    }

    string EffectForRemote(string id)
    {
        var separator = id.IndexOf('|');
        var channelId = separator > 0 ? id[..separator] : "";
        if (_broadcastChannels.Contains(channelId)) return "off";
        if (!_voiceChannels.Contains(channelId)) return _radioFallback;
        return _radioEffects.GetValueOrDefault(channelId, _radioFallback);
    }

    void UpdateRemoteEffects()
    {
        foreach (var pair in _remote) pair.Value.Effect.SetPreset(EffectForRemote(pair.Key));
        _monitorEffect?.SetPreset(_radioFallback);
    }

    // 频道类型来自控制层，不能仅凭本地配置让广播或已删除频道偏向一侧。
    public void SetVoiceChannels(IEnumerable<string> channelIds)
    {
        lock (_mixGate)
        {
            var ids = channelIds.ToHashSet();
            if (_voiceChannels.SetEquals(ids)) return;
            _voiceChannels.Clear(); _voiceChannels.UnionWith(ids);
            UpdateRemotePans();
            UpdateRemoteEffects();
        }
    }

    /// <summary>设置某频道的声像。channelId 为空或未知 → 居中。</summary>
    public void SetChannelPan(string channelId, string pan)
    {
        lock (_mixGate)
        {
            if (!string.IsNullOrEmpty(channelId)) _channelPans[channelId] = pan;
            UpdateRemotePans();
        }
    }

    public void ApplyChannelPans(IReadOnlyDictionary<string, string> pans)
    {
        lock (_mixGate)
        {
            _channelPans.Clear();
            foreach (var pair in pans) _channelPans[pair.Key] = pair.Value;
            UpdateRemotePans();
        }
    }

    float PanForRemote(string id)
    {
        var separator = id.IndexOf('|');
        var channelId = separator > 0 ? id[..separator] : "";
        if (!_voiceChannels.Contains(channelId)) return 0;
        return _channelPans.GetValueOrDefault(channelId) switch { "left" => -1, "right" => 1, _ => 0 };
    }

    void UpdateRemotePans()
    {
        foreach (var pair in _remote) pair.Value.Provider.Pan = PanForRemote(pair.Key);
    }

    /// <summary>全局接收音量倍率（0.0 = 0%，1.0 = 100%，最高 3.0 = 300%），与单用户音量叠加生效。</summary>
    public float GlobalReceiveGain { get { lock (_mixGate) return _globalReceiveGain; } }

    public void SetGlobalReceiveGain(float gain)
    {
        lock (_mixGate)
        {
            _globalReceiveGain = Math.Clamp(gain, 0f, 3f);
            UpdateRemoteGains();
        }
    }

    /// <summary>本机麦克风输出音量倍率（0.0 = 闭麦，1.0 = 100%，最高 3.0 = 300%）。</summary>
    public float MicOutputGain
    {
        get => _micOutputGain;
        set => _micOutputGain = Math.Clamp(value, 0f, 3f);
    }

    /// <summary>按增益倍率原地缩放 16-bit PCM 样本（0..3.0，带饱和限幅防溢出破音）。</summary>
    public static void ApplyPcmGain(short[] pcm, float gain)
    {
        float g = Math.Clamp(gain, 0f, 3f);
        if (g <= 0.0001f)
        {
            Array.Clear(pcm, 0, pcm.Length);
            return;
        }
        if (MathF.Abs(g - 1f) < 0.001f) return;
        for (int i = 0; i < pcm.Length; i++)
        {
            int scaled = (int)MathF.Round(pcm[i] * g);
            pcm[i] = (short)Math.Clamp(scaled, short.MinValue, short.MaxValue);
        }
    }

    /// <summary>按远端 identity 应用个人本地音量倍率（0.0 = 本地静音，1.0 = 100%，最高 3.0 = 300%）。</summary>
    public void ApplyIdentityVolumes(IReadOnlyDictionary<string, float> identityGains)
    {
        lock (_mixGate)
        {
            _identityGains.Clear();
            foreach (var pair in identityGains)
            {
                if (!string.IsNullOrEmpty(pair.Key))
                    _identityGains[pair.Key] = Math.Clamp(pair.Value, 0f, 3f);
            }
            UpdateRemoteGains();
        }
    }

    float GainForRemote(string id)
    {
        int sep = id.IndexOf('|');
        string identity = sep >= 0 && sep + 1 < id.Length ? id[(sep + 1)..] : id;
        float userGain = _identityGains.GetValueOrDefault(identity, 1f);
        return Math.Clamp(_globalReceiveGain * userGain, 0f, 9f);
    }

    void UpdateRemoteGains()
    {
        foreach (var pair in _remote) pair.Value.Gain.Gain = GainForRemote(pair.Key);
    }

    private sealed class GainSampleProvider(ISampleProvider source) : ISampleProvider
    {
        private volatile float _gain = 1f;
        public float Gain { get => _gain; set => _gain = Math.Clamp(value, 0f, 9f); }
        public WaveFormat WaveFormat => source.WaveFormat;
        public int Read(float[] buffer, int offset, int count)
        {
            int read = source.Read(buffer, offset, count);
            float g = _gain;
            if (g <= 0.0001f)
            {
                Array.Clear(buffer, offset, read);
                return read;
            }
            if (MathF.Abs(g - 1f) < 0.001f) return read;
            int end = offset + read;
            for (int i = offset; i < end; i++)
                buffer[i] = Math.Clamp(buffer[i] * g, -1f, 1f);
            return read;
        }
    }

    private sealed class RemoteChannel
    {
        public required BufferedWaveProvider Buffer;
        public required PanningSampleProvider Provider;
        public required MutableRadioEffect Effect;
        public required GainSampleProvider Gain;
    }

    /// <summary>每 20ms 一帧的麦克风 PCM（无论 PTT 状态都会持续产生）。</summary>
    public event Action<short[]>? FrameReady;

    /// <summary>麦克风电平 0..1，用于界面音量条。</summary>
    public event Action<float>? MicLevel;

    public event Action<string>? CaptureFailed;
    public event Action? CaptureRecovered;
    public event Action<string>? DeviceNotice;
    readonly object _captureGate = new();
    bool _disposed, _captureWanted;
    int _captureGeneration;

    public static float RmsLevel(ReadOnlySpan<short> samples) => MicFrames.Level(samples);

    public int InputDeviceNumber { get; set; } = -1;   // -1 = 系统默认
    public int OutputDeviceNumber { get; set; } = -1;

    /// <summary>按住“测试麦克风”时通过全局无线电音效送到本机扬声器。</summary>
    public bool MonitorMic
    {
        get => _monitorMic;
        set
        {
            lock (_mixGate)
            {
                if (_monitorMic == value) return;
                _monitorBuf?.ClearBuffer();
                _monitorMic = value;
            }
        }
    }
    volatile bool _monitorMic;
    BufferedWaveProvider? _monitorBuf;
    MutableRadioEffect? _monitorEffect;

    // Gate after the effect so its generated noise/tails are also silent on release.
    // Keep the graph alive across presses; clearing the PCM buffer drops stale capture.
    sealed class MonitorOutput(AudioService owner, ISampleProvider source) : ISampleProvider
    {
        public WaveFormat WaveFormat => source.WaveFormat;
        public int Read(float[] buffer, int offset, int count)
        {
            if (owner.MonitorMic)
            {
                int read = source.Read(buffer, offset, count);
                if (!owner.MonitorMic) Array.Clear(buffer, offset, read);
                return read;
            }
            Array.Clear(buffer, offset, count);
            return count;
        }
    }
    public bool Capturing => _capture is not null;

    public static string[] InputDevices()
    {
        var list = new List<string>();
        try
        {
            for (int i = 0; i < WaveIn.DeviceCount; i++)
                list.Add(WaveIn.GetCapabilities(i).ProductName);
        }
        catch { }
        return list.ToArray();
    }

    public static string[] OutputDevices()
    {
        var list = new List<string>();
        try
        {
            for (int i = 0; i < WaveOut.DeviceCount; i++)
                list.Add(WaveOut.GetCapabilities(i).ProductName);
        }
        catch { }
        return list.ToArray();
    }

    public void SetInputDevice(int index)
    {
        lock (_captureGate)
        {
            // 设备未变更且正在采集时不做无意义的拆建，避免保存无关设置触发「切换麦克风，请释放 PTT」。
            if (InputDeviceNumber == index && _capture != null) return;
        }
        CaptureFailed?.Invoke("切换麦克风，请释放 PTT");
        bool restart;
        lock (_captureGate) restart = _captureWanted;
        StopCapture(); InputDeviceNumber = index;
        if (restart) StartCapture();
    }
    public void StartCapture()
    {
        string? notice = null;
        string? error = null;
        bool recovered = false;
        lock (_captureGate)
        {
            if (_disposed || _capture != null) return;
            _captureWanted = true;
            try
            {
                StartCaptureCore(InputDeviceNumber);
                recovered = true;
            }
            catch (Exception ex)
            {
                error = "麦克风启动失败：" + ex.Message;
                if (InputDeviceNumber != -1)
                {
                    InputDeviceNumber = -1;
                    notice = "麦克风不可用，已回退系统默认设备";
                    try
                    {
                        StartCaptureCore(-1);
                        recovered = true;
                        error = null;
                    }
                    catch (Exception fallback) { error = "默认麦克风启动失败：" + fallback.Message; }
                }
            }
        }
        // 在锁外触发回调，避免与 RoomVoice.gate 等上层锁发生死锁。
        if (notice != null) DeviceNotice?.Invoke(notice);
        if (recovered) CaptureRecovered?.Invoke();
        else if (error != null) CaptureFailed?.Invoke(error);
    }
    private void StartCaptureCore(int deviceNumber)
    {
        var wi = new WaveInEvent
        {
            WaveFormat = new WaveFormat(SampleRate, 16, 1),
            BufferMilliseconds = 20, NumberOfBuffers = 3, DeviceNumber = deviceNumber,
        };
        int generation = ++_captureGeneration;
        var frames = new MicFrames();
        wi.DataAvailable += (sender, args) => OnData(sender, args, frames);
        wi.RecordingStopped += (_, e) =>
        {
            bool owned;
            lock (_captureGate)
            {
                owned = ReferenceEquals(_capture, wi);
                if (owned) { _capture = null; frames.Reset(); }
            }
            if (!owned) return;
            MicLevel?.Invoke(0);
            CaptureFailed?.Invoke("麦克风采集停止/设备丢失" + (e.Exception == null ? "" : "：" + e.Exception.Message));
            _ = Task.Run(async () =>
            {
                try { wi.Dispose(); } catch { }
                // 有界退避重试恢复：应对 USB/VR 耳机重枚举慢于 500ms 的情况，直到恢复或停止。
                int[] delaysMs = [500, 1000, 2000, 4000, 5000];
                for (int attempt = 0; ; attempt++)
                {
                    await Task.Delay(delaysMs[Math.Min(attempt, delaysMs.Length - 1)]);
                    bool shouldRetry;
                    lock (_captureGate)
                        shouldRetry = !_disposed && _captureWanted && generation == _captureGeneration && _capture == null;
                    if (!shouldRetry) break;
                    StartCapture();
                    if (_capture != null) break;
                }
            });
        };
        _capture = wi;
        try { wi.StartRecording(); }
        catch { _capture = null; wi.Dispose(); throw; }
        UI.Log.Info($"麦克风已启动: {Name(WaveIn.DeviceCount, deviceNumber, n => WaveIn.GetCapabilities(n).ProductName)}");
    }
    public void StopCapture()
    {
        WaveInEvent? capture;
        lock (_captureGate)
        {
            _captureWanted = false; ++_captureGeneration;
            capture = _capture; _capture = null;
        }
        // Never wait for a callback while holding the device lock.
        try { capture?.StopRecording(); } catch { }
        try { capture?.Dispose(); } catch { }
        MicLevel?.Invoke(0);
    }

    public void StartPlayback()
    {
        lock (_outputGate)
        {
            if (_output is not null || _disposed) return;

            try
            {
                StartPlaybackCore(OutputDeviceNumber);
            }
            catch (Exception ex)
            {
                if (OutputDeviceNumber == -1)
                {
                    UI.Log.Error("默认扬声器启动失败: " + ex.Message);
                    return;
                }
                UI.Log.Warn($"扬声器({OutputDeviceNumber})启动失败({ex.Message})，回退系统默认(-1)");
                try { StartPlaybackCore(-1); }
                catch (Exception ex2) { UI.Log.Error("回退默认扬声器启动失败: " + ex2.Message); }
            }
        }
    }

    private void StartPlaybackCore(int deviceNumber)
    {
        var mixer = CreatePlaybackMixer();
        var wo = new WaveOutEvent
        {
            DesiredLatency = 80,
            NumberOfBuffers = 3,
            DeviceNumber = deviceNumber,
        };
        try { wo.Init(mixer); wo.Play(); _output = wo; }
        catch
        {
            try { wo.Dispose(); } catch { }
            lock (_mixGate) { _remote.Clear(); _mixer = null; }
            throw;
        }
        UI.Log.Info($"扬声器已启动: {Name(WaveOut.DeviceCount, deviceNumber, n => WaveOut.GetCapabilities(n).ProductName)}");
    }

    // 将采样链与声卡分开，验收可以注入 PCM 并直接读取真实 mixer。
    internal MixingSampleProvider CreatePlaybackMixer()
    {
        lock (_mixGate)
        {
            _mixer = new MixingSampleProvider(WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, 2)) { ReadFully = true };
            _remote.Clear();
            _monitorBuf ??= new BufferedWaveProvider(new WaveFormat(SampleRate, 16, 1))
            {
                BufferDuration = TimeSpan.FromMilliseconds(150), DiscardOnBufferOverflow = true, ReadFully = true,
            };
            _monitorBuf.ClearBuffer();
            _monitorEffect ??= new MutableRadioEffect(_monitorBuf.ToSampleProvider(), _radioFallback);
            _monitorEffect.SetPreset(_radioFallback);
            _mixer.AddMixerInput(new MonoToStereoSampleProvider(new MonitorOutput(this, _monitorEffect)));
            foreach (var id in _known) EnsureRemote(id);
            return _mixer;
        }
    }

    public void StopPlayback()
    {
        WaveOutEvent? o;
        lock (_outputGate) { o = _output; _output = null; }
        if (o is not null)
        {
            try { o.Stop(); } catch { }
            try { o.Dispose(); } catch { }
        }
        lock (_mixGate) { _remote.Clear(); _mixer = null; }
    }

    /// <summary>
    /// 为某个远端参与者建立播放缓冲。
    /// 记住这个 id —— 换输出设备会重建 mixer，重建时必须把它们接回去，
    /// 否则"换了个扬声器就再也听不到"（TrackSubscribed 不会再触发一次）。
    /// </summary>
    public void AddRemote(string id)
    {
        lock (_mixGate) { _known.Add(id); EnsureRemoteLocked(id); }
    }

    public void RemoveRemote(string id)
    {
        lock (_mixGate)
        {
            _known.Remove(id);
            if (_remote.TryRemove(id, out var channel))
                try { _mixer?.RemoveMixerInput(channel.Provider); } catch { }
        }
    }

    private RemoteChannel? EnsureRemote(string id)
    {
        lock (_mixGate) return EnsureRemoteLocked(id);
    }

    private RemoteChannel? EnsureRemoteLocked(string id)
    {
        if (_mixer == null) return null;
        if (_remote.TryGetValue(id, out var existing)) return existing;
        var buffer = new BufferedWaveProvider(new WaveFormat(SampleRate, 16, 1))
        {
            BufferDuration = TimeSpan.FromMilliseconds(200),
            DiscardOnBufferOverflow = true, ReadFully = true,
        };
        var effect = new MutableRadioEffect(buffer.ToSampleProvider(), EffectForRemote(id));
        var gain = new GainSampleProvider(effect) { Gain = GainForRemote(id) };
        var provider = new PanningSampleProvider(gain) { Pan = PanForRemote(id) };
        _mixer.AddMixerInput(provider);
        var channel = new RemoteChannel { Buffer = buffer, Provider = provider, Effect = effect, Gain = gain };
        _remote[id] = channel;
        return channel;
    }

    public void PushRemote(string id, short[] samples)
    {
        if (samples.Length == 0) return;

        // 快路径无锁命中；未命中时单次持锁复查 _known 再创建，彻底消除 TOCTOU 复活孤儿流。
        if (!_remote.TryGetValue(id, out var ch))
        {
            lock (_mixGate)
            {
                if (!_known.Contains(id)) return;
                ch = EnsureRemoteLocked(id);
            }
        }
        if (ch is null) return;

        int byteCount = samples.Length * 2;
        byte[] rented = ArrayPool<byte>.Shared.Rent(byteCount);
        try
        {
            Buffer.BlockCopy(samples, 0, rented, 0, byteCount);
            ch.Buffer.AddSamples(rented, 0, byteCount);
        }
        catch { }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    /// <summary>用当前输出链路放一段测试音：确认"设备选对了、音量开了"。</summary>
    public bool PlayTestTone(int ms = 800)
    {
        var mixer = _mixer;
        if (mixer is null) return false;

        var provider = new BufferedWaveProvider(new WaveFormat(SampleRate, 16, 1))
        {
            ReadFully = true,
            DiscardOnBufferOverflow = true,
        };
        int samples = SampleRate * ms / 1000;
        var bytes = new byte[samples * 2];
        for (int i = 0; i < samples; i++)
        {
            short v = (short)(Math.Sin(2 * Math.PI * 440 * i / SampleRate) * 6000);
            bytes[i * 2] = (byte)(v & 0xFF);
            bytes[i * 2 + 1] = (byte)((v >> 8) & 0xFF);
        }
        provider.AddSamples(bytes, 0, bytes.Length);

        var sampleProvider = new MonoToStereoSampleProvider(provider.ToSampleProvider());
        lock (_mixGate) mixer.AddMixerInput(sampleProvider);

        _ = Task.Run(async () =>
        {
            await Task.Delay(ms + 400);
            lock (_mixGate) { try { mixer.RemoveMixerInput(sampleProvider); } catch { } }
        });
        return true;
    }

    private void OnData(object? sender, WaveInEventArgs e, MicFrames framing)
    {
        // 采集回调里绝不能抛异常：一次未捕获的异常会让 NAudio 停掉录音，
        // 之后就是"人还在说话但再也发不出声音"，而且只有重新选设备才会恢复。
        try
        {
            if (!ReferenceEquals(sender, _capture)) return;
            var frames = framing.Append(e.Buffer.AsSpan(0, e.BytesRecorded));
            foreach (var pcm in frames)
            {
                if (!ReferenceEquals(sender, _capture)) return;
                ApplyPcmGain(pcm, _micOutputGain);
                MicLevel?.Invoke(RmsLevel(pcm));
                if (MonitorMic && _monitorBuf is { } monBuf)
                {
                    int byteCount = pcm.Length * 2;
                    byte[] rented = ArrayPool<byte>.Shared.Rent(byteCount);
                    try
                    {
                        Buffer.BlockCopy(pcm, 0, rented, 0, byteCount);
                        monBuf.AddSamples(rented, 0, byteCount);
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(rented);
                    }
                }
                FrameReady?.Invoke(pcm);
            }
        }
        catch (Exception ex)
        {
            CaptureFailed?.Invoke("麦克风采集异常：" + ex.Message);
        }
    }

    private static string Name(int count, int index, Func<int, string> get)
    {
        try
        {
            int i = index < 0 ? 0 : index;
            return i < count ? get(i) : "默认设备";
        }
        catch { return "默认设备"; }
    }

    public void Dispose()
    {
        lock (_captureGate) _disposed = true;
        StopCapture(); StopPlayback();
    }
}
