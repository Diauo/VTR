using VTR.UI;

namespace VTR.Services;

/// <summary>临时频道反馈只交给本机播放器，不接入采集或 LiveKit 推帧。</summary>
public sealed class ChannelSounds : IDisposable
{
    readonly ChannelFeedback feedback;
    readonly System.Media.SoundPlayer player = new();
    readonly Dictionary<string, long> playedAt = new();
    readonly Func<long> clock;

    public ChannelSounds(ChannelFeedback feedback, Func<long>? clock = null)
    {
        this.feedback = feedback;
        this.clock = clock ?? (() => Environment.TickCount64);
    }
    public bool Enabled { get; set; } = true;

    /// <summary>按频道去重，避免同一落地被紧接着的刷新重复播报。</summary>
    public void PlayChannel(string id, string? sound, int feedbackMode, string shortName, string fullName)
    {
        if (!Enabled) return;
        long now = clock();
        if (playedAt.TryGetValue(id, out var last) && now - last < 300) return;
        playedAt[id] = now;
        Play(sound, feedbackMode, shortName, fullName);
    }

    public void Play(string? sound, int feedbackMode, string shortName, string fullName)
    {
        if (!Enabled) return;
        Stop();
        if (!string.IsNullOrWhiteSpace(sound))
        {
            try
            {
                string? path = ResolvePath(sound);
                if (path != null)
                {
                    player.SoundLocation = path;
                    // 先同步加载，坏文件的异常才能在这里回退，而非异步吞掉反馈。
                    player.Load();
                    player.Play();
                    return;
                }
            }
            catch (Exception ex) { Log.Warn("临时频道提示音失败：" + ex.GetType().Name); }
        }
        feedback.Play(feedbackMode, shortName, fullName);
    }

    static string? ResolvePath(string sound)
    {
        if (Path.IsPathFullyQualified(sound) && File.Exists(sound)) return sound;
        string root = Path.Combine(AppContext.BaseDirectory, "data", "sounds");
        string wav = Path.Combine(root, sound + ".wav");
        if (File.Exists(wav)) return wav;
        string exact = Path.Combine(root, sound);
        return File.Exists(exact) ? exact : null;
    }

    public void Stop()
    {
        try { player.Stop(); } catch { }
        feedback.Stop();
    }

    public void Dispose() { Stop(); player.Dispose(); }
}
