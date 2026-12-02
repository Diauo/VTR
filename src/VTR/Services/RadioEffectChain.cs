using NAudio.Dsp;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace VTR.Services;

/// <summary>
/// 把任意采样源串成一条无线电效果链。
///
/// 效果好坏的唯一标准是「听起来像从对讲机里出来的」：
/// 带宽必须窄（人声对讲机大约 300–3000 Hz），
/// 而且要有一点饱和与底噪，否则只是「变闷」而不是「无线电」。
/// </summary>
public static class RadioEffectChain
{
    /// <summary>串联：单声道进，立体声出（保持与混音器一致的声道数）。</summary>
    public static ISampleProvider Build(ISampleProvider mono, RadioTone tone)
        => new MonoToStereoSampleProvider(BuildMono(mono, tone));

    /// <summary>保持单声道，让接收链在效果之后统一分配声像。</summary>
    public static ISampleProvider BuildMono(ISampleProvider mono, RadioTone tone)
    {
        if (tone == RadioTone.Off) return mono;
        int sampleRate = mono.WaveFormat.SampleRate;
        // 1) 带通：先把电话频段以外的内容切掉，这是无线电味的主要来源。
        ISampleProvider signal = mono;
        signal = new BiQuadSampleFilter(signal, 1, () => BiQuadFilter.HighPassFilter(sampleRate, tone.HighPassHz, 0.7f));
        signal = new BiQuadSampleFilter(signal, 1, () => BiQuadFilter.LowPassFilter(sampleRate, tone.LowPassHz, 0.7f));
        // 2) 共振峰：2 kHz 附近提一点，对讲机人声的「穿透感」就在这里。
        signal = new BiQuadSampleFilter(signal, 1, () => BiQuadFilter.PeakingEQ(sampleRate, 2000f, 1.2f, tone.PeakDb));
        // 3) 饱和 + 位深压缩：把动态压扁，产生那种「被压过的」失真。
        if (tone.Drive > 1.0f) signal = new SaturationProvider(signal, tone.Drive, tone.CrushBits);
        // 4) 底噪：无线电不可能安静，静音时也要有嘶嘶声。
        if (tone.Noise > 0f) signal = new NoiseProvider(signal, tone.Noise);
        return signal;
    }
}

/// <summary>按需惰性构建效果预设，切换时不触碰 mixer，也不在音频线程分配滤波器。</summary>
public sealed class MutableRadioEffect : ISampleProvider
{
    readonly ISampleProvider source;
    readonly object gate = new();
    ISampleProvider? walkie;
    ISampleProvider? combine;
    volatile ISampleProvider selected;

    public MutableRadioEffect(ISampleProvider mono, string preset)
    {
        source = mono;
        selected = source;
        SetPreset(preset);
    }

    public void SetPreset(string preset)
    {
        if (preset == "walkie")
        {
            lock (gate) selected = walkie ??= RadioEffectChain.BuildMono(source, RadioTone.WalkieTalkie);
        }
        else if (preset == "combine")
        {
            lock (gate) selected = combine ??= RadioEffectChain.BuildMono(source, RadioTone.Combine);
        }
        else
        {
            selected = source;
        }
    }

    public WaveFormat WaveFormat => source.WaveFormat;
    // 每次 Read 只取一次引用，避免同一块 PCM 中途改变预设；off 直接读取原始源。
    public int Read(float[] buffer, int offset, int count) => selected.Read(buffer, offset, count);
}

/// <summary>一套无线电音色参数。不同预设只是这组数字不同。</summary>
public sealed record RadioTone(
    string Name,
    float HighPassHz,
    float LowPassHz,
    float PeakDb,
    float Drive,
    int CrushBits,
    float Noise)
{
    public static readonly RadioTone Off = new("off", 20f, 20000f, 0f, 1f, 16, 0f);
    // 常规对讲机：窄带、轻微饱和、可闻底噪。
    public static readonly RadioTone WalkieTalkie = new("walkie", 380f, 3000f, 4.5f, 2.2f, 8, 0.006f);
    // 联合军：更窄、更硬、带编码毛刺，金属感靠高位深的方波化。
    public static readonly RadioTone Combine = new("combine", 500f, 2600f, 6.5f, 5.0f, 5, 0.010f);
}

/// <summary>
/// 把一个 BiQuadFilter 包成 ISampleProvider。
///
/// NAudio 只提供滤波器本身，没有 provider 包装，所以这里自己做。
/// 多个滤波器串联时，每个实例必须持有自己的 filter（有状态）。
/// </summary>
public sealed class BiQuadSampleFilter : ISampleProvider
{
    readonly ISampleProvider source;
    readonly BiQuadFilter[] filters;

    public BiQuadSampleFilter(ISampleProvider source, int channels, Func<BiQuadFilter> build)
    {
        this.source = source;
        filters = new BiQuadFilter[channels];
        // 每个声道一份独立的滤波器实例：BiQuad 是有状态的，共用会把两个声道串在一起。
        for (int i = 0; i < channels; i++) filters[i] = build();
    }

    public WaveFormat WaveFormat => source.WaveFormat;

    public int Read(float[] buffer, int offset, int count)
    {
        int read = source.Read(buffer, offset, count);
        if (filters.Length == 1)
        {
            var f = filters[0];
            for (int i = 0; i < read; i++)
                buffer[offset + i] = f.Transform(buffer[offset + i]);
        }
        else
        {
            int channels = filters.Length;
            for (int i = 0; i < read; i++)
            {
                var f = filters[i % channels];
                buffer[offset + i] = f.Transform(buffer[offset + i]);
            }
        }
        return read;
    }
}

/// <summary>软饱和 + 位深压缩，模拟被压过的无线电发射链。</summary>
public sealed class SaturationProvider : ISampleProvider
{
    readonly ISampleProvider source;
    readonly float drive;
    readonly int bits;
    readonly float steps;
    readonly float invSteps;

    public SaturationProvider(ISampleProvider source, float drive, int bits)
    {
        this.source = source;
        this.drive = drive;
        this.bits = Math.Clamp(bits, 2, 16);
        steps = (1 << (this.bits - 1)) - 1;
        invSteps = 1f / steps;
    }

    public WaveFormat WaveFormat => source.WaveFormat;

    public int Read(float[] buffer, int offset, int count)
    {
        int read = source.Read(buffer, offset, count);
        bool crush = bits < 16;
        for (int i = 0; i < read; i++)
        {
            float v = MathF.Tanh(buffer[offset + i] * drive);
            if (crush) v = MathF.Round(v * steps) * invSteps;
            buffer[offset + i] = v;
        }
        return read;
    }
}

/// <summary>叠加恒定底噪。按源采样率推进，静音时也持续输出。</summary>
public sealed class NoiseProvider : ISampleProvider
{
    readonly ISampleProvider source;
    readonly float level;
    readonly Random rng = new(99);

    public NoiseProvider(ISampleProvider source, float level)
    {
        this.source = source;
        this.level = level;
    }

    public WaveFormat WaveFormat => source.WaveFormat;

    public int Read(float[] buffer, int offset, int count)
    {
        int read = source.Read(buffer, offset, count);
        for (int i = 0; i < read; i++)
            // 先为底噪留余量，饱和到 ±1 的信号也不会因叠加噪声超出满幅。
            buffer[offset + i] = buffer[offset + i] * (1 - level) + (float)((rng.NextDouble() * 2 - 1) * level);
        return read;
    }
}
