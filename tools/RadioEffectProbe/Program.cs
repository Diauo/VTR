// 验证无线电效果链：用扫频正弦测频响，确认带通真的切掉了两端。
// 这是纯离线 DSP 验证，不碰声卡。
using NAudio.Wave;
using VTR.Services;

int checks = 0;
void Check(bool ok, string what)
{
    checks++;
    if (!ok) throw new Exception(what);
}

const int SR = 48000;

// 造一段单声道正弦，返回 float[]
float[] Sine(float hz, int samples)
{
    var buf = new float[samples];
    for (int i = 0; i < samples; i++) buf[i] = (float)Math.Sin(2 * Math.PI * hz * i / SR) * 0.5f;
    return buf;
}

// 让 provider 读满指定样本数，返回 RMS
float RmsOf(ISampleProvider sp, int samples)
{
    var buf = new float[samples * sp.WaveFormat.Channels];
    int got = 0;
    while (got < buf.Length)
    {
        int n = sp.Read(buf, got, buf.Length - got);
        if (n <= 0) break;
        got += n;
    }
    double sum = 0;
    for (int i = 0; i < got; i++) sum += buf[i] * buf[i];
    return got == 0 ? 0f : (float)Math.Sqrt(sum / got);
}

ISampleProvider Chain(float[] pcm, RadioTone tone)
{
    var src = new RawPcm(pcm, SR);
    return RadioEffectChain.Build(src, tone);
}

// ── 带通：通带内保留，两侧衰减 ──────────────────────────────
{
    int n = SR / 2;   // 500ms，足够滤波器稳定
    var tone = RadioTone.WalkieTalkie;

    float mid = RmsOf(Chain(Sine(1200, n), tone), n);       // 通带中间
    float low = RmsOf(Chain(Sine(80, n), tone), n);         // 远低于高通
    float high = RmsOf(Chain(Sine(12000, n), tone), n);     // 远高于低通

    Check(mid > 0.05f, $"midband must pass (got {mid:F4})");
    Check(low < mid * 0.15f, $"80Hz must be cut vs midband (low={low:F4} mid={mid:F4})");
    Check(high < mid * 0.15f, $"12kHz must be cut vs midband (high={high:F4} mid={mid:F4})");
    Console.WriteLine($"带通: 1200Hz={mid:F4}  80Hz={low:F4}  12kHz={high:F4}");
}

// ── 关闭档必须原样通过 ─────────────────────────────────────
{
    int n = SR / 4;
    var pcm = Sine(1000, n);
    float raw = RmsOf(new RawPcm(pcm, SR), n);
    float off = RmsOf(Chain(pcm, RadioTone.Off), n);
    Check(Math.Abs(raw - off) < 0.001f, $"off tone must be transparent (raw={raw:F4} off={off:F4})");
    Console.WriteLine($"关闭档: 原样={raw:F4} 效果后={off:F4}");
    var source = new RawPcm(pcm, SR);
    Check(ReferenceEquals(RadioEffectChain.BuildMono(source, RadioTone.Off), source), "off must not wrap the mono source");
    Check(RadioEffectChain.BuildMono(new RawPcm(pcm, SR), RadioTone.WalkieTalkie).WaveFormat.Channels == 1, "BuildMono must preserve mono for panning");
    var stereo = new float[n * 2];
    Check(Chain(pcm, RadioTone.Off).Read(stereo, 0, stereo.Length) == stereo.Length, "off must preserve sample count");
    Check(Enumerable.Range(0, n).All(i => stereo[2 * i] == pcm[i] && stereo[2 * i + 1] == pcm[i]), "off stereo output must be sample-exact");
}

// ── 饱和必须压住峰值，且不产生 NaN ─────────────────────────
{
    int n = SR / 4;
    var loud = Sine(1000, n).Select(x => x * 12f).ToArray();   // 故意过载
    var sp = Chain(loud, RadioTone.Combine);
    var buf = new float[n * sp.WaveFormat.Channels];
    int got = sp.Read(buf, 0, buf.Length);
    Check(got > 0, "saturation must produce output");
    for (int i = 0; i < got; i++)
        Check(!float.IsNaN(buf[i]) && !float.IsInfinity(buf[i]) && Math.Abs(buf[i]) <= 1.0f,
            "saturated samples must stay finite and bounded");
    Console.WriteLine($"饱和: 输入峰值6.0 输出峰值={buf.Take(got).Max(Math.Abs):F3}");
}

// ── 底噪必须真的加进来（静音输入也有输出）─────────────────
{
    int n = SR / 4;
    var silence = new float[n];
    float withNoise = RmsOf(Chain(silence, RadioTone.Combine), n);
    float noNoise = RmsOf(Chain(silence, RadioTone.Off), n);
    Check(withNoise > 0.001f, $"noise floor must be audible on silence (got {withNoise:F5})");
    Check(noNoise < 0.0001f, $"off must stay silent (got {noNoise:F5})");
    Console.WriteLine($"底噪: 联合军={withNoise:F5} 关闭={noNoise:F5}");
}

// ── 输出必须是立体声（要能直接进混音器）───────────────────
{
    var sp = Chain(Sine(1000, 480), RadioTone.WalkieTalkie);
    Check(sp.WaveFormat.Channels == 2, "effect chain must output stereo for the mixer");
    Console.WriteLine($"输出声道: {sp.WaveFormat.Channels}");
}

// ── 不同预设必须真的不同（否则预设是假的）─────────────────
{
    int n = SR / 4;
    var pcm = Sine(1200, n);
    float walkie = RmsOf(Chain(pcm, RadioTone.WalkieTalkie), n);
    float combine = RmsOf(Chain(pcm, RadioTone.Combine), n);
    Check(Math.Abs(walkie - combine) > 0.002f, $"presets must differ (walkie={walkie:F4} combine={combine:F4})");
    Console.WriteLine($"预设差异: 对讲机={walkie:F4} 联合军={combine:F4}");
}

Console.WriteLine($"PASS {checks} radio effect checks");

/// <summary>把一段 float PCM 当采样源，供离线验证。</summary>
sealed class RawPcm(float[] data, int rate) : NAudio.Wave.ISampleProvider
{
    int pos;
    public NAudio.Wave.WaveFormat WaveFormat { get; } = NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(rate, 1);
    public int Read(float[] buffer, int offset, int count)
    {
        int n = Math.Min(count, data.Length - pos);
        if (n <= 0) return 0;
        Array.Copy(data, pos, buffer, offset, n);
        pos += n;
        return n;
    }
}
