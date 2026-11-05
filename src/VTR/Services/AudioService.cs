using System.Collections.Concurrent;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace VTR.Services;

/// <summary>
/// Windows 音频：48kHz / 单声道 / 16bit 采集与播放。
/// 采集永远不停（PTT 关闭时只是把帧清零），避免反复开关设备带来的延迟与独占协商。
/// 固定 10ms 一帧（480 样本），与 Opus 帧长对齐。
/// </summary>
public sealed class AudioService : IDisposable
{
    public const int SampleRate = 48000;
    public const int FrameSamples = 480;      // 10ms
    public const int FrameBytes = FrameSamples * 2;

    private WaveInEvent? _capture;
    private WaveOutEvent? _output;
    private MixingSampleProvider? _mixer;
    private readonly ConcurrentDictionary<string, RemoteChannel> _remote = new();
    private readonly HashSet<string> _known = new();
    private readonly object _mixGate = new();

    private sealed class RemoteChannel
    {
        public required BufferedWaveProvider Buffer;
        public required ISampleProvider Provider;
    }

    // 诊断计数：界面上直接看得到，省得每次靠猜
    private long _rxFrames;
    private long _rxVoice;
    private float _rxPeak;
    private long _rxDropped;

    public long RxFrames => Interlocked.Read(ref _rxFrames);
    public long RxVoiceFrames => Interlocked.Read(ref _rxVoice);
    public long RxDropped => Interlocked.Read(ref _rxDropped);
    public float RxPeak => _rxPeak;
    private readonly List<short> _pending = new(FrameSamples * 4);
    private readonly object _pendingGate = new();

    /// <summary>每 10ms 一帧的麦克风 PCM（无论 PTT 状态都会持续产生）。</summary>
    public event Action<short[]>? FrameReady;

    /// <summary>麦克风电平 0..1，用于界面音量条。</summary>
    public event Action<float>? MicLevel;

    public int InputDeviceNumber { get; set; } = -1;   // -1 = 系统默认
    public int OutputDeviceNumber { get; set; } = -1;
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

    public void StartCapture()
    {
        if (_capture is not null) return;

        try
        {
            StartCaptureCore(InputDeviceNumber);
        }
        catch (Exception ex)
        {
            UI.Log.Warn($"默认麦克风启动失败({ex.Message})，回退到设备 0");
            try { StartCaptureCore(0); }
            catch (Exception ex2) { UI.Log.Error("麦克风启动失败: " + ex2.Message); }
        }
    }

    private void StartCaptureCore(int deviceNumber)
    {
        var wi = new WaveInEvent
        {
            WaveFormat = new WaveFormat(SampleRate, 16, 1),
            BufferMilliseconds = 20,
            NumberOfBuffers = 3,
            DeviceNumber = deviceNumber,
        };
        wi.DataAvailable += OnData;
        wi.RecordingStopped += (_, e) =>
        {
            if (e.Exception is not null) UI.Log.Error("采集停止: " + e.Exception.Message);

            // 非主动停止（异常或设备被抢占）→ 500ms 后自动重开，别等人去手动改设备
            if (ReferenceEquals(_capture, wi))
            {
                _capture = null;
                UI.Log.Warn("麦克风意外停止，尝试自动恢复…");
                _ = Task.Run(async () =>
                {
                    await Task.Delay(500);
                    try { if (_capture is null) StartCapture(); } catch { }
                });
            }
        };
        wi.StartRecording();
        _capture = wi;
        UI.Log.Info($"麦克风已启动: {Name(WaveIn.DeviceCount, deviceNumber, n => WaveIn.GetCapabilities(n).ProductName)}");
    }

    public void StopCapture()
    {
        var c = _capture;
        _capture = null;
        if (c is null) return;
        try { c.StopRecording(); } catch { }
        try { c.Dispose(); } catch { }
    }

    public void StartPlayback()
    {
        if (_output is not null) return;

        try
        {
            StartPlaybackCore(OutputDeviceNumber);
        }
        catch (Exception ex)
        {
            UI.Log.Warn($"默认扬声器启动失败({ex.Message})，回退到设备 0");
            try { StartPlaybackCore(0); }
            catch (Exception ex2) { UI.Log.Error("扬声器启动失败: " + ex2.Message); }
        }
    }

    private void StartPlaybackCore(int deviceNumber)
    {
        _mixer = new MixingSampleProvider(WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, 1))
        {
            ReadFully = true,   // 没人说话时也持续输出静音，避免设备反复启停
        };
        var wo = new WaveOutEvent
        {
            DesiredLatency = 80,
            NumberOfBuffers = 3,
            DeviceNumber = deviceNumber,
        };
        wo.Init(_mixer);
        wo.Play();
        _output = wo;

        // 重建 mixer 后把已知的远端流接回来
        foreach (var id in _known.ToArray()) EnsureRemote(id);
        UI.Log.Info($"扬声器已启动: {Name(WaveOut.DeviceCount, deviceNumber, n => WaveOut.GetCapabilities(n).ProductName)}");
    }

    public void StopPlayback()
    {
        var o = _output;
        _output = null;
        if (o is not null)
        {
            try { o.Stop(); } catch { }
            try { o.Dispose(); } catch { }
        }
        _remote.Clear();
        _mixer = null;
        _rxPeak = 0f;
    }

    /// <summary>
    /// 为某个远端参与者建立播放缓冲。
    /// 记住这个 id —— 换输出设备会重建 mixer，重建时必须把它们接回去，
    /// 否则"换了个扬声器就再也听不到"（TrackSubscribed 不会再触发一次）。
    /// </summary>
    /// <summary>确保某路远端有播放缓冲（供多 Room 语音层使用）。</summary>
    public void TouchRemote(string id) => EnsureRemote(id);

    public void AddRemote(string id)
    {
        lock (_mixGate) _known.Add(id);
        EnsureRemote(id);
    }

    public void RemoveRemote(string id)
    {
        lock (_mixGate) _known.Remove(id);
        if (_remote.TryRemove(id, out var ch))
        {
            try { _mixer?.RemoveMixerInput(ch.Provider); } catch { }
        }
    }

    private RemoteChannel? EnsureRemote(string id)
    {
        var mixer = _mixer;
        if (mixer is null) return null;

        return _remote.GetOrAdd(id, key =>
        {
            var buf = new BufferedWaveProvider(new WaveFormat(SampleRate, 16, 1))
            {
                BufferDuration = TimeSpan.FromMilliseconds(400),
                DiscardOnBufferOverflow = true,
                ReadFully = true,
            };
            var prov = buf.ToSampleProvider();
            try
            {
                lock (_mixGate)
                {
                    if (_mixer is null) return new RemoteChannel { Buffer = buf, Provider = prov };
                    _mixer.AddMixerInput(prov);
                }
            }
            catch (Exception ex)
            {
                UI.Log.Warn("远端音频接入失败: " + ex.Message);
            }
            UI.Log.Info($"开始播放远端音频: {key}");
            return new RemoteChannel { Buffer = buf, Provider = prov };
        });
    }

    public void PushRemote(string id, short[] samples)
    {
        if (samples.Length == 0) return;

        // 已经离开的参与者不要再给他建缓冲（否则会"复活"一条空流）
        lock (_mixGate) { if (!_known.Contains(id)) return; }

        var ch = EnsureRemote(id);
        if (ch is null)
        {
            Interlocked.Increment(ref _rxDropped);
            return;
        }

        var bytes = new byte[samples.Length * 2];
        Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
        try { ch.Buffer.AddSamples(bytes, 0, bytes.Length); } catch { }

        float peak = 0f;
        for (int i = 0; i < samples.Length; i++)
        {
            float a = Math.Abs((int)samples[i]) / 32768f;
            if (a > peak) peak = a;
        }
        Interlocked.Increment(ref _rxFrames);
        if (peak > 0.005f) Interlocked.Increment(ref _rxVoice);
        if (peak > _rxPeak) _rxPeak = peak;
    }

    public void ResetStats()
    {
        Interlocked.Exchange(ref _rxFrames, 0);
        Interlocked.Exchange(ref _rxVoice, 0);
        Interlocked.Exchange(ref _rxDropped, 0);
        _rxPeak = 0f;
    }

    /// <summary>
    /// 播放测试音并做回环验证：同时用 WASAPI 抓系统默认输出的回环，
    /// 测到电平才算"真的放出来了"，而不是"我们以为放出来了"。
    /// 返回 Peak = -1 表示无法回环验证（选择的不是默认输出设备）。
    /// </summary>
    public async Task<(bool Ok, float Peak)> PlayTestToneVerifiedAsync(int ms = 900)
    {
        if (_mixer is null) return (false, 0f);

        WasapiLoopbackCapture? cap = null;
        var peak = 0f;
        WaveFormat? capFormat = null;

        try
        {
            cap = new WasapiLoopbackCapture();
            capFormat = cap.WaveFormat;
            cap.DataAvailable += (_, e) =>
            {
                float p = PeakOf(e.Buffer, e.BytesRecorded, capFormat);
                if (p > peak) peak = p;
            };
            cap.StartRecording();
        }
        catch (Exception ex)
        {
            UI.Log.Warn("回环采集启动失败（无法验证播放）: " + ex.Message);
            cap?.Dispose();
            cap = null;
        }

        await Task.Delay(200);
        PlayTestTone(ms);
        await Task.Delay(ms + 500);

        try { cap?.StopRecording(); } catch { }
        try { cap?.Dispose(); } catch { }

        // 设备不是默认输出时，回环抓不到，返回 -1 表示"无法验证"
        return (true, cap is null ? -1f : peak);
    }

    private static float PeakOf(byte[] buffer, int bytes, WaveFormat? format)
    {
        if (bytes <= 0) return 0f;

        if (format is not null && format.Encoding == WaveFormatEncoding.IeeeFloat && format.BitsPerSample == 32)
        {
            float peak = 0f;
            for (int i = 0; i + 3 < bytes; i += 4)
            {
                float v = Math.Abs(BitConverter.ToSingle(buffer, i));
                if (v > peak) peak = v;
            }
            return peak;
        }

        if (format is not null && format.BitsPerSample == 16)
        {
            float peak = 0f;
            for (int i = 0; i + 1 < bytes; i += 2)
            {
                short s = (short)(buffer[i] | (buffer[i + 1] << 8));
                float v = Math.Abs((int)s) / 32768f;
                if (v > peak) peak = v;
            }
            return peak;
        }

        return 0f;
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

        var sampleProvider = provider.ToSampleProvider();
        mixer.AddMixerInput(sampleProvider);

        _ = Task.Run(async () =>
        {
            await Task.Delay(ms + 400);
            try { mixer.RemoveMixerInput(sampleProvider); } catch { }
        });
        return true;
    }

    private void OnData(object? sender, WaveInEventArgs e)
    {
        // 采集回调里绝不能抛异常：一次未捕获的异常会让 NAudio 停掉录音，
        // 之后就是"人还在说话但再也发不出声音"，而且只有重新选设备才会恢复。
        try
        {
            float peak = 0f;
            lock (_pendingGate)
            {
                for (int i = 0; i + 1 < e.BytesRecorded; i += 2)
                {
                    short s = (short)(e.Buffer[i] | (e.Buffer[i + 1] << 8));
                    _pending.Add(s);
                    // 注意：Math.Abs((short)-32768) 会抛 OverflowException，
                    // 先转 int 再取绝对值，否则满量程负峰直接打死采集。
                    float a = Math.Abs((int)s) / 32768f;
                    if (a > peak) peak = a;

                    if (_pending.Count >= FrameSamples)
                    {
                        var frame = new short[FrameSamples];
                        for (int k = 0; k < FrameSamples; k++) frame[k] = _pending[k];
                        _pending.RemoveRange(0, FrameSamples);
                        FrameReady?.Invoke(frame);
                    }
                }
            }
            MicLevel?.Invoke(peak);
        }
        catch (Exception ex)
        {
            UI.Log.Error("采集回调异常（已忽略，采集继续）: " + ex.Message);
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
        StopCapture();
        StopPlayback();
    }
}
