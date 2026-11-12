namespace VTR.Services;

/// <summary>48 kHz mono PCM16 capture framing, independent of device callback size.</summary>
public sealed class MicFrames
{
    public const int SampleRate = 48000, FrameSamples = 960, FrameBytes = FrameSamples * 2;
    readonly object gate = new();
    short[] pending = new short[FrameSamples];
    int count;
    int? lowByte;
    public IReadOnlyList<short[]> Append(ReadOnlySpan<byte> bytes)
    {
        var frames = new List<short[]>();
        lock (gate)
            foreach (byte value in bytes)
            {
                if (lowByte == null) { lowByte = value; continue; }
                pending[count++] = (short)(lowByte.Value | value << 8); lowByte = null;
                if (count != FrameSamples) continue;
                frames.Add(pending); pending = new short[FrameSamples]; count = 0;
            }
        return frames;
    }
    public void Reset() { lock (gate) { count = 0; lowByte = null; } }
    // RMS mapped from -60..0 dB to 0..1 for the meter.
    public static float Level(ReadOnlySpan<short> samples)
    {
        if (samples.Length == 0) return 0;
        double sum = 0;
        foreach (short sample in samples) { double value = sample / 32768.0; sum += value * value; }
        return (float)Math.Clamp((20 * Math.Log10(Math.Max(1e-9, Math.Sqrt(sum / samples.Length))) + 60) / 60, 0, 1);
    }
}
