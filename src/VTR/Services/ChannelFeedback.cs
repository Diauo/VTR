namespace VTR.Services;

// SAPI speaks only to the local Windows output; it never touches microphone frames.
public sealed class ChannelFeedback : IDisposable
{
    private dynamic? _voice;

    /// <summary>
    /// 提前把语音对象建好。
    ///
    /// 首次 <c>Activator.CreateInstance("SAPI.SpVoice")</c> 要现场创建 COM 对象、
    /// 枚举已安装语音、加载引擎，实测 100–300ms。以前它发生在第一次播报里，
    /// 于是"第一次换台特别慢"——播报已经提前到网络请求之前了，这一下仍然躲不掉。
    /// 启动时在后台线程调用一次，把它移出用户的换台路径。
    /// 失败必须静默：机器没装语音时播报会走 SystemSounds 回退，不能因此启动报错。
    /// </summary>
    public void WarmUp()
    {
        if (_voice != null) return;
        try { _voice = Activator.CreateInstance(Type.GetTypeFromProgID("SAPI.SpVoice")!); }
        catch { }
    }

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
