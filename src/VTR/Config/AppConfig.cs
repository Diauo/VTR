using System.Globalization;
using System.Text;
using System.Text.Json;
using VTR.Services;

namespace VTR.Config;

/// <summary>vtr.cfg：极简 key=value，放在 exe 同目录。所有权限/频道都由服务器决定，这里只存本地偏好。</summary>
public sealed class AppConfig
{
    /// <summary>控制服务地址（REST）。媒体地址由服务器在 join 时下发。</summary>
    public string ServerApi { get; set; } = "http://127.0.0.1:49061";

    /// <summary>呼号：首次使用自动生成，允许中文与符号，仅用于显示。</summary>
    public string Callsign { get; set; } = "";

    /// <summary>0=匿名 1=固定 Token 2=账号密码</summary>
    public int AuthMode { get; set; } = 0;

    /// <summary>Token 或 "用户名:密码"（本地保存，生产环境建议只在必要时保留）</summary>
    public string AuthSecret { get; set; } = "";

    public string PttKey { get; set; } = "Space";
    // 0 = off, 1/2 = mouse side button.
    public int MousePttButton { get; set; }
    public float DuckGain { get; set; } = .25118864f;
    public bool DuckingEnabled { get; set; } = true;
    /// <summary>0=靠近头显 1=靠近+扳机 2=按住扳机 3=按住握持</summary>
    public int PttMode { get; set; } = 1;
    public bool MappingEnabled { get; set; } = true;
    public bool DisableRightHand { get; set; }
    public InputBinding[] Bindings { get; set; } =
    [new() { Func = "ptt", Hand = "left", Trigger = true },
     new() { Func = "next", Hand = "left", Grip = true },
     new() { Func = "previous", Hand = "left", Stick = true }];
    public string[] TemporaryChannels { get; set; } = [];
    public int CacheLimitMb { get; set; } = 200;
    public bool RememberLogin { get; set; } = true;
    public bool AutoLogin { get; set; }
    public bool CloseToTray { get; set; }
    public string Language { get; set; } = "zh-CN";
    public Dictionary<string, string> ChannelPans { get; set; } = new();
    public string RadioEffect { get; set; } = "off";
    public Dictionary<string, string> RadioEffectChannels { get; set; } = new();
    /// <summary>全局接收音量增益（0..300%，100 为原音量，与单用户音量叠加生效）。</summary>
    public int GlobalVolume { get; set; } = 100;
    /// <summary>本机麦克风输出音量增益（0..300%，0 为闭麦，100 为原音量）。</summary>
    public int MicVolume { get; set; } = 100;
    /// <summary>单用户本地音量（userId -> 0..300%，0 表示本地静音，100 为原音量）。</summary>
    public Dictionary<string, int> UserVolumes { get; set; } = new();

    public int BgmVolume { get; set; } = 65;
    public bool BgmLocal { get; set; } = true;
    public int WindowWidth { get; set; } = 1120;
    public int WindowHeight { get; set; } = 760;

    public double OnM { get; set; } = 0.20;
    public double OffM { get; set; } = 0.28;
    public int DebounceMs { get; set; } = 80;

    /// <summary>-1 = 系统默认</summary>
    public int Input { get; set; } = -1;
    public int Output { get; set; } = -1;

    // 分发目录只留 VTR.exe：配置进 data/，首次运行自动创建；老版本的 vtr.cfg 会被迁移进来。
    private static string DataDir
    {
        get
        {
            string dir = Path.Combine(AppContext.BaseDirectory, "data");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }
    private static string FilePath
    {
        get
        {
            try { return Path.Combine(DataDir, "vtr.cfg"); }
            catch (Exception)
            {
                string fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VTR", "data");
                Directory.CreateDirectory(fallback);
                return Path.Combine(fallback, "vtr.cfg");
            }
        }
    }

    public static AppConfig Load(string? path = null)
    {
        var cfg = new AppConfig();
        try
        {
            path ??= FilePath;
            // 1.5.2 及以前把 vtr.cfg 放在 exe 同目录：首次按新布局启动时顺手搬进 data/。
            if (path == FilePath && !File.Exists(path))
            {
                string legacy = Path.Combine(AppContext.BaseDirectory, "vtr.cfg");
                if (File.Exists(legacy)) { try { File.Move(legacy, path, true); } catch (Exception) { } }
            }
            if (!File.Exists(path)) return cfg;
            foreach (var raw in File.ReadAllLines(path, Encoding.UTF8))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                int i = line.IndexOf('=');
                if (i <= 0) continue;
                var k = line[..i].Trim();
                var v = line[(i + 1)..].Trim();
                switch (k)
                {
                    case "bindings":
                        try { cfg.Bindings = (JsonSerializer.Deserialize<InputBinding[]>(v) ?? []).Where(b => b.Valid).ToArray(); }
                        catch (JsonException) { }
                        break;
                    case "temporary_channels":
                        try { cfg.TemporaryChannels = JsonSerializer.Deserialize<string[]>(v) ?? []; }
                        catch (JsonException) { cfg.TemporaryChannels = []; }
                        break;
                    case "cache_limit_mb": if (int.TryParse(v, out var cache)) cfg.CacheLimitMb = Math.Max(1, cache); break;
                    case "remember_login": cfg.RememberLogin = v == "1"; break;
                    case "auto_login": cfg.AutoLogin = v == "1"; break;
                    case "close_to_tray": cfg.CloseToTray = v == "1"; break;
                    case "language": if (v.Length > 0) cfg.Language = v; break;
                    case "mapping_enabled": cfg.MappingEnabled = v == "1"; break;
                    case "disable_right_hand": cfg.DisableRightHand = v == "1"; break;
                    case "channel_pans":
                        try { cfg.ChannelPans = JsonSerializer.Deserialize<Dictionary<string, string>>(v) ?? new(); }
                        catch (JsonException) { cfg.ChannelPans = new(); }
                        break;
                    case "radio_effect": cfg.RadioEffect = v is "walkie" or "combine" ? v : "off"; break;
                    case "radio_effect_channels":
                        try { cfg.RadioEffectChannels = JsonSerializer.Deserialize<Dictionary<string, string>>(v) ?? new(); }
                        catch (JsonException) { cfg.RadioEffectChannels = new(); }
                        break;
                    case "global_volume": if (int.TryParse(v, out var gv)) cfg.GlobalVolume = Math.Clamp(gv, 0, 300); break;
                    case "mic_volume": if (int.TryParse(v, out var mv)) cfg.MicVolume = Math.Clamp(mv, 0, 300); break;
                    case "user_volumes":
                        try
                        {
                            var rawVol = JsonSerializer.Deserialize<Dictionary<string, int>>(v) ?? new();
                            cfg.UserVolumes = new();
                            foreach (var pair in rawVol)
                                if (!string.IsNullOrEmpty(pair.Key) && pair.Value != 100)
                                    cfg.UserVolumes[pair.Key] = Math.Clamp(pair.Value, 0, 300);
                        }
                        catch (JsonException) { cfg.UserVolumes = new(); }
                        break;
                    case "api": cfg.ServerApi = v; break;
                    case "callsign": cfg.Callsign = v; break;
                    case "auth_mode": if (int.TryParse(v, out var am)) cfg.AuthMode = am; break;
                    case "ptt_key": cfg.PttKey = v; break;
                    case "mouse_ptt_button": if (int.TryParse(v, out var mouse)) cfg.MousePttButton = Math.Clamp(mouse, 0, 2); break;
                    case "duck_gain": if (float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var duck) && float.IsFinite(duck)) cfg.DuckGain = Math.Clamp(duck, 0, 1); break;
                    case "ducking_enabled": cfg.DuckingEnabled = v == "1"; break;
                    case "ptt_mode": if (int.TryParse(v, out var pm)) cfg.PttMode = pm; break;
                    case "on_m": if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var on)) cfg.OnM = on; break;
                    case "off_m": if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var off)) cfg.OffM = off; break;
                    case "debounce_ms": if (int.TryParse(v, out var db)) cfg.DebounceMs = db; break;
                    case "input": if (int.TryParse(v, out var inp)) cfg.Input = inp; break;
                    case "output": if (int.TryParse(v, out var outp)) cfg.Output = outp; break;
                    case "bgm_volume": if (int.TryParse(v, out var bv)) cfg.BgmVolume = Math.Clamp(bv, 0, 100); break;
                    case "bgm_local": cfg.BgmLocal = v == "1"; break;
                    case "window_w": if (int.TryParse(v, out var ww)) cfg.WindowWidth = Math.Max(960, ww); break;
                    case "window_h": if (int.TryParse(v, out var wh)) cfg.WindowHeight = Math.Max(700, wh); break;
                }
            }
        }
        catch { /* 配置损坏时用默认值，不阻塞启动 */ }
        cfg.AuthSecret = cfg.RememberLogin ? CredentialStore.Load(cfg.ServerApi, cfg.AuthMode) : "";
        return cfg;
    }

    public void Save(string? path = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# VTR 本地配置（权限与频道由服务器决定）");
        sb.AppendLine("api=" + ServerApi);
        sb.AppendLine("callsign=" + Callsign);
        sb.AppendLine("auth_mode=" + AuthMode);
        // Credentials use current-user Windows DPAPI; never persist cleartext credentials.
        // Only touch the real user credential store when saving to the default config path.
        if (path == null) CredentialStore.Save(ServerApi, AuthMode, AuthSecret, RememberLogin);
        sb.AppendLine("remember_login=" + (RememberLogin ? "1" : "0"));
        sb.AppendLine("auto_login=" + (AutoLogin ? "1" : "0"));
        sb.AppendLine("close_to_tray=" + (CloseToTray ? "1" : "0"));
        sb.AppendLine("language=" + Language);
        sb.AppendLine("mapping_enabled=" + (MappingEnabled ? "1" : "0"));
        sb.AppendLine("disable_right_hand=" + (DisableRightHand ? "1" : "0"));
        sb.AppendLine("bindings=" + JsonSerializer.Serialize(Bindings.Where(b => b.Valid)));
        sb.AppendLine("temporary_channels=" + JsonSerializer.Serialize(TemporaryChannels));
        sb.AppendLine("channel_pans=" + JsonSerializer.Serialize(ChannelPans));
        sb.AppendLine("radio_effect=" + RadioEffect);
        sb.AppendLine("radio_effect_channels=" + JsonSerializer.Serialize(RadioEffectChannels));
        sb.AppendLine("global_volume=" + Math.Clamp(GlobalVolume, 0, 300));
        sb.AppendLine("mic_volume=" + Math.Clamp(MicVolume, 0, 300));
        sb.AppendLine("user_volumes=" + JsonSerializer.Serialize(UserVolumes));
        sb.AppendLine("cache_limit_mb=" + CacheLimitMb);
        sb.AppendLine("ptt_key=" + PttKey);
        sb.AppendLine("mouse_ptt_button=" + MousePttButton);
        sb.AppendLine("duck_gain=" + DuckGain.ToString(CultureInfo.InvariantCulture));
        sb.AppendLine("ducking_enabled=" + (DuckingEnabled ? "1" : "0"));
        sb.AppendLine("ptt_mode=" + PttMode);
        sb.AppendLine("on_m=" + OnM.ToString("0.00", CultureInfo.InvariantCulture));
        sb.AppendLine("off_m=" + OffM.ToString("0.00", CultureInfo.InvariantCulture));
        sb.AppendLine("debounce_ms=" + DebounceMs);
        sb.AppendLine("input=" + Input);
        sb.AppendLine("output=" + Output);
        sb.AppendLine("bgm_volume=" + BgmVolume);
        sb.AppendLine("bgm_local=" + (BgmLocal ? "1" : "0"));
        sb.AppendLine("window_w=" + WindowWidth);
        sb.AppendLine("window_h=" + WindowHeight);
        string target = path ?? FilePath;
        if (Path.GetDirectoryName(Path.GetFullPath(target)) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
        string temporary = target + ".tmp";
        File.WriteAllText(temporary, sb.ToString(), Encoding.UTF8);
        File.Move(temporary, target, true);
    }
}
