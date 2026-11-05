using System.Globalization;
using System.Text;

namespace VTR.Config;

/// <summary>vtr.cfg：极简 key=value，放在 exe 同目录。</summary>
public sealed class AppConfig
{
    public string ServerUrl { get; set; } = "ws://211.136.195.100:49031/livekit";
    public string Room { get; set; } = "vtr-poc";
    public string Token { get; set; } = "";
    public string Identity { get; set; } = "";
    public string RoomKey { get; set; } = "";
    public string ApiBase { get; set; } = "http://211.136.195.100:49033";
    public bool AutoConnect { get; set; } = true;
    public string InputDevice { get; set; } = "";
    public string OutputDevice { get; set; } = "";
    public double OnThresholdM { get; set; } = 0.20;
    public double OffThresholdM { get; set; } = 0.28;
    public int DebounceMs { get; set; } = 80;
    public bool PttEnabled { get; set; } = true;

    /// <summary>0=靠近头显 1=靠近+扳机 2=按住扳机 3=按住握持</summary>
    public int PttMode { get; set; } = 0;

    private static string Path_ => System.IO.Path.Combine(AppContext.BaseDirectory, "vtr.cfg");

    public static AppConfig Load()
    {
        var cfg = new AppConfig();
        try
        {
            if (!File.Exists(Path_)) return cfg;
            foreach (var raw in File.ReadAllLines(Path_, Encoding.UTF8))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                int i = line.IndexOf('=');
                if (i <= 0) continue;
                var k = line[..i].Trim();
                var v = line[(i + 1)..].Trim();
                switch (k)
                {
                    case "server": cfg.ServerUrl = v; break;
                    case "room": cfg.Room = v; break;
                    case "token": cfg.Token = v; break;
                    case "identity": cfg.Identity = v; break;
                    case "room_key": cfg.RoomKey = v; break;
                    case "api": cfg.ApiBase = v; break;
                    case "auto": cfg.AutoConnect = v == "1"; break;
                    case "input": cfg.InputDevice = v; break;
                    case "output": cfg.OutputDevice = v; break;
                    case "on_m":
                        if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var on)) cfg.OnThresholdM = on;
                        break;
                    case "off_m":
                        if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var off)) cfg.OffThresholdM = off;
                        break;
                    case "debounce_ms":
                        if (int.TryParse(v, out var db)) cfg.DebounceMs = db;
                        break;
                    case "ptt":
                        cfg.PttEnabled = v == "1";
                        break;
                    case "ptt_mode":
                        if (int.TryParse(v, out var pm) && pm >= 0 && pm <= 3) cfg.PttMode = pm;
                        break;
                }
            }
        }
        catch (Exception ex)
        {
            UI.Log.Warn("读取配置失败: " + ex.Message);
        }
        return cfg;
    }

    public void Save()
    {
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine("# VTR PoC 配置（自动生成，可手动编辑）");
            sb.AppendLine("server=" + ServerUrl);
            sb.AppendLine("room=" + Room);
            sb.AppendLine("identity=" + Identity);
            sb.AppendLine("room_key=" + RoomKey);
            sb.AppendLine("api=" + ApiBase);
            sb.AppendLine("auto=" + (AutoConnect ? "1" : "0"));
            sb.AppendLine("token=" + Token);
            sb.AppendLine("input=" + InputDevice);
            sb.AppendLine("output=" + OutputDevice);
            sb.AppendLine("on_m=" + OnThresholdM.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("off_m=" + OffThresholdM.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("debounce_ms=" + DebounceMs);
            sb.AppendLine("ptt=" + (PttEnabled ? "1" : "0"));
            sb.AppendLine("ptt_mode=" + PttMode);
            File.WriteAllText(Path_, sb.ToString(), Encoding.UTF8);
        }
        catch (Exception ex)
        {
            UI.Log.Warn("保存配置失败: " + ex.Message);
        }
    }
}
