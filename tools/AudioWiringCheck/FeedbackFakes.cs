// 构建机只验证选音、回退与打断顺序，不声称验证了 Windows 扬声器。
namespace System.Media
{
    public sealed class SoundPlayer : IDisposable
    {
        public static readonly List<string> Calls = new();
        public static bool FailLoad, FailPlay;
        public string SoundLocation { get; set; } = "";
        public void Load() { Calls.Add("load:" + SoundLocation); if (FailLoad) throw new IOException("invalid wav"); }
        public void Play() { Calls.Add("play:" + SoundLocation); if (FailPlay) throw new IOException("output unavailable"); }
        public void Stop() => Calls.Add("stop");
        public void Dispose() { }
    }
}

namespace VTR.Services
{
    public sealed class ChannelFeedback
    {
        public readonly List<(int Mode, string Short, string Full)> Calls = new();
        public void Play(int mode, string shortName, string fullName) => Calls.Add((mode, shortName, fullName));
        public void Stop() => System.Media.SoundPlayer.Calls.Add("speech-stop");
    }
}
