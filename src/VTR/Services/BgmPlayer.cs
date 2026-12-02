using NAudio.Wave;

namespace VTR.Services;

// The service owns one output at a time; separating it also permits clock/race checks without a sound device.
public interface IBgmPlayer : IDisposable
{
    double Position { get; set; }
    double Duration { get; }
    float Volume { get; set; }
    bool Playing { get; }
    void Play();
    void Pause();
}

internal sealed class BgmPlayer : IBgmPlayer
{
    readonly AudioFileReader reader;
    readonly WaveOutEvent output;
    public BgmPlayer(string path, int device)
    {
        reader = new AudioFileReader(path);
        try
        {
            output = new WaveOutEvent { DesiredLatency = 100, DeviceNumber = device };
            try { output.Init(reader); }
            catch { output.Dispose(); throw; }
        }
        catch { reader.Dispose(); throw; }
    }
    public double Position { get => reader.CurrentTime.TotalSeconds; set => reader.CurrentTime = TimeSpan.FromSeconds(value); }
    public double Duration => reader.TotalTime.TotalSeconds;
    public float Volume { get => reader.Volume; set => reader.Volume = value; }
    public bool Playing => output.PlaybackState == PlaybackState.Playing;
    public void Play() => output.Play();
    public void Pause() => output.Pause();
    public void Dispose()
    {
        try { output.Stop(); } catch { }
        try { output.Dispose(); } catch { }
        try { reader.Dispose(); } catch { }
    }
}
