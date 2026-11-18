namespace VTR.Services;

// SAPI speaks only to the local Windows output; it never touches microphone frames.
public sealed class ChannelFeedback : IDisposable
{
    private dynamic? _voice;
    public void Stop()
    {
        try { _voice?.Speak("", 3); } catch { }
    }
    public void Play(int mode, string shortName, string fullName)
    {
        if (mode == ChannelAnnouncement.Off) return;
        try
        {
            if (ChannelAnnouncement.Beeps(mode)) System.Media.SystemSounds.Asterisk.Play();
            if (ChannelAnnouncement.Speaks(mode))
            {
                _voice ??= Activator.CreateInstance(Type.GetTypeFromProgID("SAPI.SpVoice")!);
                // 3 = async + purge：连切两次台时后一句顶掉前一句，不会排队念旧台名。
                _voice?.Speak(mode == ChannelAnnouncement.Full ? fullName : shortName, 3);
            }
        }
        catch { System.Media.SystemSounds.Asterisk.Play(); }
    }
    public void Dispose()
    {
        if (_voice == null) return;
        try { _voice.Speak("", 3); System.Runtime.InteropServices.Marshal.FinalReleaseComObject(_voice); } catch { }
        _voice = null;
    }
}
