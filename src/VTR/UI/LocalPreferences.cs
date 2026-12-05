using VTR.Config;
using VTR.Services;

namespace VTR.UI;

public sealed class LocalPreferences(AppConfig config, ShellState state)
{
    public static readonly string[] Functions = ["发射", "向前循环切换", "向后循环切换"];
    static readonly string[] Codes = ["ptt", "next", "previous"];
    public InputMapping Mapping { get; private set; } = new() { Bindings = config.Bindings };

    public void Load()
    {
        state.Fields["address"] = config.ServerApi; state.Fields["callsign"] = config.Callsign;
        state.Choices["auth"] = new[] { "匿名", "令牌", "账号" }[Math.Clamp(config.AuthMode, 0, 2)];
        if (config.AuthMode == 1) state.Fields["token"] = config.AuthSecret;
        if (config.AuthMode == 2)
        {
            var credentials = config.AuthSecret.Split(':', 2);
            state.Fields["username"] = credentials[0]; state.Fields["password"] = credentials.ElementAtOrDefault(1) ?? "";
        }
        state.Switches["duck"] = config.DuckingEnabled;
        state.Switches["remember"] = config.RememberLogin; state.Switches["auto"] = config.AutoLogin;
        state.Switches["close-to-tray"] = config.CloseToTray;
        state.Choices["language"] = config.Language;
        state.Sliders["cache"] = config.CacheLimitMb; state.Sliders["enter"] = (float)config.OnM;
        state.Sliders["exit"] = (float)config.OffM; state.Sliders["debounce"] = config.DebounceMs;
        state.Sliders["volume"] = config.BgmVolume; state.Switches["bgm-local"] = config.BgmLocal;
        state.GlobalVolume = config.GlobalVolume;
        state.MicVolume = config.MicVolume;
        state.Switches["disable-right-hand"] = config.DisableRightHand;
        state.ChannelPans.Clear(); foreach (var pair in config.ChannelPans) state.ChannelPans[pair.Key] = pair.Value;
        state.RadioEffect = config.RadioEffect;
        state.RadioEffectChannels.Clear(); foreach (var pair in config.RadioEffectChannels) state.RadioEffectChannels[pair.Key] = pair.Value;
        state.UserVolumes.Clear(); foreach (var pair in config.UserVolumes) state.UserVolumes[pair.Key] = Math.Clamp(pair.Value, 0, 300);
        state.TemporaryChannels.Clear(); state.TemporaryChannels.AddRange(config.TemporaryChannels.Distinct());
        foreach (var key in state.Switches.Keys.Where(k => k.StartsWith("map:") || k.StartsWith("temp:")).ToArray()) state.Switches.Remove(key);
        foreach (var binding in config.Bindings.Where(b => b.Valid))
        {
            int index = Array.IndexOf(Codes, binding.Func);
            string key = binding.Func == "temporary" ? "temp:" + binding.ChannelId : index >= 0 ? "map:" + Functions[index] : "";
            if (key.Length == 0) continue;
            state.Switches[key + ":left"] = binding.Hand == "left";
            state.Switches[key + ":right"] = binding.Hand == "right";
            state.Switches[key + ":trigger"] = binding.Trigger; state.Switches[key + ":grip"] = binding.Grip;
            state.Switches[key + ":stick"] = binding.Stick;
        }
        Rebuild();
    }

    public string SaveMappings(string? path = null)
    {
        var bindings = new List<InputBinding>();
        bool missing = false;
        void Add(string key, string func, string? channel = null)
        {
            if (!state.MappingCanTrigger(key)) { missing = true; return; }
            bindings.Add(new() { Func = func, Hand = state.Switches.GetValueOrDefault(key + ":left") ? "left" : "right",
                Trigger = state.Switches.GetValueOrDefault(key + ":trigger"), Grip = state.Switches.GetValueOrDefault(key + ":grip"),
                Stick = state.Switches.GetValueOrDefault(key + ":stick"), ChannelId = channel });
        }
        for (int i = 0; i < Functions.Length; i++) Add("map:" + Functions[i], Codes[i]);
        foreach (string channel in state.TemporaryChannels) Add("temp:" + channel, "temporary", channel);
        config.Bindings = bindings.ToArray(); config.TemporaryChannels = bindings.Where(b => b.Func == "temporary").Select(b => b.ChannelId!).ToArray();
        config.DisableRightHand = state.Switches.GetValueOrDefault("disable-right-hand");
        config.OnM = state.Sliders["enter"]; config.OffM = Math.Max(config.OnM, state.Sliders["exit"]);
        config.DebounceMs = (int)state.Sliders["debounce"];
        config.Save(path); Rebuild();
        return missing ? "未选择手柄的行未保存" : "映射已保存";
    }

    public void SaveAudioPreferences(string? path = null)
    {
        config.ChannelPans = new(state.ChannelPans);
        config.RadioEffect = state.RadioEffect;
        config.RadioEffectChannels = new(state.RadioEffectChannels);
        config.GlobalVolume = state.GlobalVolume;
        config.MicVolume = state.MicVolume;
        config.UserVolumes = state.UserVolumes
            .Where(kv => !string.IsNullOrEmpty(kv.Key) && kv.Value != 100)
            .ToDictionary(kv => kv.Key, kv => Math.Clamp(kv.Value, 0, 300));
        config.Save(path);
    }

    public void SaveSettings(string? path = null)
    {
        config.Input = DeviceNumber("input"); config.Output = DeviceNumber("output");
        config.CacheLimitMb = Math.Max(1, (int)state.Sliders["cache"]);
        config.DuckingEnabled = state.Switches.GetValueOrDefault("duck");
        config.RememberLogin = state.Switches["remember"]; config.AutoLogin = state.Switches["auto"];
        config.CloseToTray = state.Switches.GetValueOrDefault("close-to-tray");
        if (state.Choices.TryGetValue("language", out var lang) && lang.Length > 0) config.Language = lang;
        config.BgmVolume = Math.Clamp((int)state.Sliders["volume"], 0, 100);
        config.BgmLocal = state.Switches.GetValueOrDefault("bgm-local");
        config.GlobalVolume = state.GlobalVolume;
        config.MicVolume = state.MicVolume;
        config.DisableRightHand = state.Switches.GetValueOrDefault("disable-right-hand");
        config.RadioEffect = state.RadioEffect;
        SaveLogin(); config.Save(path);
    }
    public void SaveLogin()
    {
        config.ServerApi = state.Fields["address"]; config.Callsign = state.Fields["callsign"];
        config.AuthMode = Math.Max(0, Array.IndexOf(new[] { "匿名", "令牌", "账号" }, state.Choices["auth"]));
        config.AuthSecret = config.AuthMode switch { 1 => state.Fields["token"], 2 => state.Fields["username"] + ":" + state.Fields["password"], _ => "" };
    }
    public int DeviceNumber(string key) => Math.Max(-1, Array.IndexOf(state.DeviceOptions.GetValueOrDefault(key) ?? [], state.Choices[key]) - 1);
    public void LoadDevices(string[] input, string[] output)
    {
        state.DeviceOptions["input"] = new[] { "系统默认麦克风" }.Concat(input).ToArray();
        state.DeviceOptions["output"] = new[] { "系统默认扬声器" }.Concat(output).ToArray();
        state.Choices["input"] = state.DeviceOptions["input"].ElementAtOrDefault(config.Input + 1) ?? state.DeviceOptions["input"][0];
        state.Choices["output"] = state.DeviceOptions["output"].ElementAtOrDefault(config.Output + 1) ?? state.DeviceOptions["output"][0];
    }
    // 保持实例不变：保存即生效时 MainForm 上的事件订阅（Switch / TemporaryChanged）不丢。
    void Rebuild() { Mapping.Reset(); Mapping.Bindings = config.Bindings; Mapping.DisableRightHand = config.DisableRightHand; }
}
