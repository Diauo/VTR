namespace VTR.Services;

// SAPI speaks only to the local Windows output; it never touches microphone frames.
public sealed class ChannelFeedback : IDisposable
{
    private dynamic? _voice;
    public void Play(int mode, string shortName, string fullName)
    {
        if (mode == 0) return;
        try
        {
            if (mode is 1 or 4) System.Media.SystemSounds.Asterisk.Play();
            if (mode is 2 or 3 or 4)
            {
                _voice ??= Activator.CreateInstance(Type.GetTypeFromProgID("SAPI.SpVoice")!);
                _voice?.Speak(mode == 3 ? fullName : shortName, 3); // async + purge previous speech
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
