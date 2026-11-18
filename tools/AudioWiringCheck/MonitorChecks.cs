using System.Reflection;
using NAudio.Wave;
using VTR.Services;

static class MonitorChecks
{
    const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    static object Field(object owner, string name) => owner.GetType().GetField(name, Private)!.GetValue(owner)!;
    static short[] Pcm(int start) => Enumerable.Range(start, AudioService.FrameSamples)
        .Select(i => (short)(16000 * Math.Sin(2 * Math.PI * 80 * i / AudioService.SampleRate))).ToArray();
    static byte[] Bytes(short[] pcm)
    {
        var bytes = new byte[pcm.Length * 2];
        Buffer.BlockCopy(pcm, 0, bytes, 0, bytes.Length);
        return bytes;
    }
    static float[] Read(ISampleProvider mixer)
    {
        var output = new float[AudioService.FrameSamples * 2];
        mixer.Read(output, 0, output.Length);
        return output;
    }
    static void Inject(AudioService audio, short[] pcm)
    {
        var bytes = Bytes(pcm);
        ((BufferedWaveProvider)Field(audio, "_monitorBuf")).AddSamples(bytes, 0, bytes.Length);
    }
    static bool Transparent(float[] output, short[] pcm) => Enumerable.Range(0, pcm.Length)
        .All(i => output[2 * i] == pcm[i] / 32768f && output[2 * i + 1] == output[2 * i]);
    static double Rms(IEnumerable<float> samples) => Math.Sqrt(samples.Average(v => (double)v * v));

    public static void Run(Action<bool, string> check)
    {
        using var audio = new AudioService();
        audio.ApplyRadioEffects(new Dictionary<string, string>(), "walkie");
        var mixer = audio.CreatePlaybackMixer();
        var effect = (MutableRadioEffect)Field(audio, "_monitorEffect");
        var inputs = mixer.MixerInputs.ToArray();
        var pcm = Pcm(0);
        Inject(audio, pcm);
        check(Read(mixer).All(v => v == 0), "Disabled monitor must suppress injected PCM and generated effect noise");
        audio.MonitorMic = true;
        check(((BufferedWaveProvider)Field(audio, "_monitorBuf")).BufferedBytes == 0, "Press must discard stale monitor PCM");
        Inject(audio, pcm);
        var filtered = Read(mixer);
        check(!Transparent(filtered, pcm) && filtered.Any(v => v != 0)
            && Rms(filtered) < Rms(pcm.Select(v => v / 32768f)) * .2,
            "Walkie monitor must audibly process PCM and attenuate 80Hz");
        check(Enumerable.Range(0, pcm.Length).All(i => filtered[2 * i] == filtered[2 * i + 1]),
            "Filtered monitor must retain exact stereo duplication");
        audio.ApplyRadioEffects(new Dictionary<string, string>(), "off");
        Inject(audio, pcm);
        check(Transparent(Read(mixer), pcm), "Live walkie-to-off change must be transparent on the very next read");
        check(ReferenceEquals(Field(effect, "source"), Field(effect, "selected")),
            "Off monitor effect must select the original sample provider without wrapping it");
        audio.MonitorMic = false;
        Inject(audio, pcm);
        check(Read(mixer).All(v => v == 0), "Released monitor must immediately silence buffered PCM");
        audio.MonitorMic = true;
        check(Read(mixer).All(v => v == 0), "Repress must not replay buffered audio from the previous press");
        check(ReferenceEquals(effect, Field(audio, "_monitorEffect")) && inputs.SequenceEqual(mixer.MixerInputs),
            "Preset changes and button presses must reuse the effect and mixer input");

        // Run the actual capture callback with no device. The effect is downstream of FrameReady.
        var captured = new List<short[]>();
        audio.FrameReady += captured.Add;
        var onData = typeof(AudioService).GetMethod("OnData", Private)!;
        foreach (var preset in new[] { "off", "walkie", "combine" })
        {
            audio.ApplyRadioEffects(new Dictionary<string, string>(), preset);
            var bytes = Bytes(pcm);
            onData.Invoke(audio, [null, new WaveInEventArgs(bytes, bytes.Length), new MicFrames()]);
            Read(mixer);
            check(captured.Last().SequenceEqual(pcm), "Monitor " + preset + " must leave every FrameReady sample untouched");
        }
        check(captured.Count == 3, "Monitor playback must never generate extra microphone frames");

        // Hard-left remote audio lets the right output isolate the simultaneously active monitor.
        using var reference = new AudioService();
        using var mixed = new AudioService();
        reference.ApplyRadioEffects(new Dictionary<string, string>(), "walkie");
        mixed.ApplyRadioEffects(new Dictionary<string, string>(), "walkie");
        mixed.SetVoiceChannels(["red"]);
        mixed.SetChannelPan("red", "left");
        var referenceMixer = reference.CreatePlaybackMixer();
        var mixedMixer = mixed.CreatePlaybackMixer();
        reference.MonitorMic = mixed.MonitorMic = true;
        mixed.AddRemote("red|person");
        foreach (var preset in new[] { "off", "combine", "walkie" })
        {
            mixed.SetRadioEffect("red", preset);
            Inject(reference, pcm); Inject(mixed, pcm);
            mixed.PushRemote("red|person", pcm);
            var expected = Read(referenceMixer); var actual = Read(mixedMixer);
            // NAudio's hard-left panner leaves a sub-ULP trigonometric residual on the right.
            check(Enumerable.Range(0, pcm.Length).All(i => Math.Abs(actual[2 * i + 1] - expected[2 * i + 1]) < 1e-7f),
                "Changing a live remote channel to " + preset + " must not alter monitor samples or filter state");
            check(Enumerable.Range(0, pcm.Length).Any(i => actual[2 * i] != actual[2 * i + 1]),
                "Isolation check must exercise remote and monitor signals simultaneously");
        }
        mixed.MonitorMic = false;
        mixed.RemoveRemote("red|person");
        check(Read(mixedMixer).All(v => v == 0), "Release must also suppress filter tails and radio noise");
    }
}
