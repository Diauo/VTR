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
    private readonly ConcurrentDictionary<string, BufferedWaveProvider> _remote = new();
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
    }

    /// <summary>为某个远端参与者建立播放缓冲。</summary>
    public void AddRemote(string id)
    {
        if (_mixer is null) return;
        _remote.GetOrAdd(id, key =>
        {
            var buf = new BufferedWaveProvider(new WaveFormat(SampleRate, 16, 1))
            {
                BufferDuration = TimeSpan.FromMilliseconds(400),
                DiscardOnBufferOverflow = true,
                ReadFully = true,
            };
            _mixer.AddMixerInput(buf.ToSampleProvider());
            UI.Log.Info($"开始播放远端音频: {key}");
            return buf;
        });
    }

    public void RemoveRemote(string id)
    {
        if (_remote.TryRemove(id, out var buf))
        {
            try { _mixer?.RemoveMixerInput(buf.ToSampleProvider()); } catch { }
        }
    }

    public void PushRemote(string id, short[] samples)
    {
        if (samples.Length == 0) return;
        if (!_remote.TryGetValue(id, out var buf)) return;
        var bytes = new byte[samples.Length * 2];
        Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
        try { buf.AddSamples(bytes, 0, bytes.Length); } catch { }
    }

    private void OnData(object? sender, WaveInEventArgs e)
    {
        float peak = 0f;
        lock (_pendingGate)
        {
            for (int i = 0; i + 1 < e.BytesRecorded; i += 2)
            {
                short s = (short)(e.Buffer[i] | (e.Buffer[i + 1] << 8));
                _pending.Add(s);
                float a = Math.Abs(s) / 32768f;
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
