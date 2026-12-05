using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VTR.Config;

/// <summary>
/// SteamVR 覆层与触觉反馈外置配置（data/vr_overlay.json）。
/// 所有空间偏移、旋转、尺寸、弧度、阻尼、阈值、透明度与震动参数均在此配置，
/// 支持运行期修改文件自动热重载，禁止在渲染与状态机代码里写死。
/// </summary>
public sealed class VrOverlayConfig
{
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = true,
    };

    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;

    /// <summary>操作手柄选择：auto（跟随 PTT 绑定手） / left / right / any。</summary>
    [JsonPropertyName("dominant_hand")]
    public string DominantHand { get; set; } = "auto";

    /// <summary>进入沟通态的距离阈值（米），默认 0.20m。</summary>
    [JsonPropertyName("comms_enter_m")]
    public float CommsEnterM { get; set; } = 0.20f;

    /// <summary>退出沟通态的距离阈值（米），默认 0.24m（保留 4cm 迟滞防抖）。</summary>
    [JsonPropertyName("comms_exit_m")]
    public float CommsExitM { get; set; } = 0.24f;

    [JsonPropertyName("hud")]
    public HudOverlaySettings Hud { get; set; } = new();

    [JsonPropertyName("wrist")]
    public WristOverlaySettings Wrist { get; set; } = new();

    [JsonPropertyName("haptics")]
    public HapticSettings Haptics { get; set; } = new();

    /// <summary>可选按频道 ID 自定义战术色（#RRGGBB），未配置时自动分配高可读战术色板。</summary>
    [JsonPropertyName("channel_colors")]
    public Dictionary<string, string> ChannelColors { get; set; } = new();

    public sealed class HudOverlaySettings
    {
        [JsonPropertyName("enabled")]
        public bool Enabled { get; set; } = true;

        /// <summary>调试/校准开关：为 true 时不依赖 20cm 靠近条件，常驻显示以便佩戴头显调参。</summary>
        [JsonPropertyName("always_show")]
        public bool AlwaysShow { get; set; } = false;

        /// <summary>头显前方距离（米），默认 0.75m。</summary>
        [JsonPropertyName("distance_m")]
        public float DistanceM { get; set; } = 0.75f;

        /// <summary>相对头显中心的水平偏移（米，负=左，正=右），默认略偏左避开中心准星。</summary>
        [JsonPropertyName("offset_x_m")]
        public float OffsetXM { get; set; } = -0.15f;

        /// <summary>相对头显中心的垂直偏移（米，负=下，正=上）。</summary>
        [JsonPropertyName("offset_y_m")]
        public float OffsetYM { get; set; } = 0.0f;

        /// <summary>额外局部欧拉旋转偏移（度）：俯仰 / 偏航 / 翻滚。</summary>
        [JsonPropertyName("rot_pitch_deg")]
        public float RotPitchDeg { get; set; } = 0f;

        [JsonPropertyName("rot_yaw_deg")]
        public float RotYawDeg { get; set; } = 0f;

        [JsonPropertyName("rot_roll_deg")]
        public float RotRollDeg { get; set; } = 0f;

        /// <summary>覆层物理宽度（米）。</summary>
        [JsonPropertyName("width_m")]
        public float WidthM { get; set; } = 0.40f;

        /// <summary>目镜微弧面曲率（0 = 平面，0.18 = 轻弧面，范围 0..1）。</summary>
        [JsonPropertyName("curvature")]
        public float Curvature { get; set; } = 0.18f;

        /// <summary>位置指数阻尼系数（越大跟手越快）。</summary>
        [JsonPropertyName("pos_damping")]
        public float PosDamping { get; set; } = 14.0f;

        /// <summary>旋转指数阻尼系数（越大跟手越快）。</summary>
        [JsonPropertyName("rot_damping")]
        public float RotDamping { get; set; } = 11.0f;

        /// <summary>头部微小旋转角度死区（度），消除微抖造成的文字晃动感。</summary>
        [JsonPropertyName("angle_deadzone_deg")]
        public float AngleDeadzoneDeg { get; set; } = 1.6f;

        /// <summary>头部微小位移死区（米）。</summary>
        [JsonPropertyName("pos_deadzone_m")]
        public float PosDeadzoneM { get; set; } = 0.005f;

        /// <summary>完全显示时的整体不透明度（0..1）。</summary>
        [JsonPropertyName("alpha")]
        public float Alpha { get; set; } = 0.92f;

        /// <summary>局部信息块衬底透明度（0..1，约 0.70）。</summary>
        [JsonPropertyName("panel_backdrop_alpha")]
        public float PanelBackdropAlpha { get; set; } = 0.70f;

        /// <summary>淡入/淡出速度（每秒 Alpha 变化量）。</summary>
        [JsonPropertyName("fade_in_speed")]
        public float FadeInSpeed { get; set; } = 7.0f;

        [JsonPropertyName("fade_out_speed")]
        public float FadeOutSpeed { get; set; } = 5.0f;

        /// <summary>位图刷新率（FPS），用于实时波形与状态刷新（默认 15 FPS）。</summary>
        [JsonPropertyName("refresh_fps")]
        public int RefreshFps { get; set; } = 15;

        /// <summary>停止发言后的静噪尾迹保持与淡出时长（秒，建议 0.4–0.6s）。</summary>
        [JsonPropertyName("squelch_tail_sec")]
        public float SquelchTailSec { get; set; } = 0.50f;

        /// <summary>底部动态操作提示条平时透明度（0..1，建议 0.40–0.50）。</summary>
        [JsonPropertyName("hint_idle_alpha")]
        public float HintIdleAlpha { get; set; } = 0.45f;

        /// <summary>按键触发或切频时底部提示条高亮持续时间（秒）。</summary>
        [JsonPropertyName("hint_highlight_sec")]
        public float HintHighlightSec { get; set; } = 1.0f;

        /// <summary>HUD 渲染位图宽度与高度（像素）。</summary>
        [JsonPropertyName("texture_width")]
        public int TextureWidth { get; set; } = 768;

        [JsonPropertyName("texture_height")]
        public int TextureHeight { get; set; } = 448;

        /// <summary>Y 轴纹理上下翻转修正（SetOverlayRaw 默认无需翻转，异常运行时可切 true）。</summary>
        [JsonPropertyName("flip_vertical")]
        public bool FlipVertical { get; set; } = false;

        /// <summary>HUD 常驻模式总开关：关闭后退化为纯极简无线电（仅抬手 ≤20cm 时呼出完整电台 HUD）。</summary>
        [JsonPropertyName("ambient_mode_enabled")]
        public bool AmbientModeEnabled { get; set; } = true;

        /// <summary>VR 抢占式头像框显示开关（需服务端头像总开关同时开启）。</summary>
        [JsonPropertyName("avatars_enabled")]
        public bool AvatarsEnabled { get; set; } = true;

        /// <summary>VR 中下方 COD 滚动字幕显示开关（需服务端字幕总开关同时开启且模型就绪）。</summary>
        [JsonPropertyName("subtitles_enabled")]
        public bool SubtitlesEnabled { get; set; } = true;

        /// <summary>激活态下停靠在电台 HUD 右侧的头像排列方式：horizontal（横向） / vertical（竖向）。</summary>
        [JsonPropertyName("active_avatar_layout")]
        public string ActiveAvatarLayout { get; set; } = "horizontal";

        /// <summary>中下方滚动字幕相对头显中心的垂直偏移（米，负=下）。</summary>
        [JsonPropertyName("subtitle_offset_y_m")]
        public float SubtitleOffsetYM { get; set; } = -0.17f;

        /// <summary>中下方滚动字幕覆层物理宽度（米）。</summary>
        [JsonPropertyName("subtitle_width_m")]
        public float SubtitleWidthM { get; set; } = 0.56f;
    }

    public sealed class WristOverlaySettings
    {
        [JsonPropertyName("enabled")]
        public bool Enabled { get; set; } = true;

        /// <summary>调试/校准开关：为 true 时在非沟通态下常驻显示手背面板，便于调偏移与旋转。</summary>
        [JsonPropertyName("always_show")]
        public bool AlwaysShow { get; set; } = false;

        /// <summary>手背挂载点：auto（跟随操作手） / left / right。</summary>
        [JsonPropertyName("hand")]
        public string Hand { get; set; } = "auto";

        /// <summary>挂载面预设：back（手背） / inner（手腕内侧）。</summary>
        [JsonPropertyName("mount_side")]
        public string MountSide { get; set; } = "back";

        [JsonPropertyName("offset_x_m")]
        public float OffsetXM { get; set; } = -0.027f;

        [JsonPropertyName("offset_y_m")]
        public float OffsetYM { get; set; } = -0.028f;

        [JsonPropertyName("offset_z_m")]
        public float OffsetZM { get; set; } = 0.017f;

        [JsonPropertyName("rot_pitch_deg")]
        public float RotPitchDeg { get; set; } = 12f;

        [JsonPropertyName("rot_yaw_deg")]
        public float RotYawDeg { get; set; } = -96f;

        [JsonPropertyName("rot_roll_deg")]
        public float RotRollDeg { get; set; } = -158f;

        /// <summary>物理宽度（米），默认 0.35m。</summary>
        [JsonPropertyName("width_m")]
        public float WidthM { get; set; } = 0.35f;

        /// <summary>翻手判定：法线与指向头显夹角小于该值完全显示（度）。</summary>
        [JsonPropertyName("show_angle_deg")]
        public float ShowAngleDeg { get; set; } = 40f;

        /// <summary>翻手判定：夹角大于该值完全隐藏（度）。</summary>
        [JsonPropertyName("hide_angle_deg")]
        public float HideAngleDeg { get; set; } = 55f;

        /// <summary>头显视线与面板方向的最大允许夹角（度），防止余光外误触发。</summary>
        [JsonPropertyName("hmd_gaze_max_deg")]
        public float HmdGazeMaxDeg { get; set; } = 60f;

        /// <summary>手背距头显的最大显示距离（米），超过则隐藏，防止手放在腿上时误触发。</summary>
        [JsonPropertyName("max_distance_m")]
        public float MaxDistanceM { get; set; } = 0.40f;

        [JsonPropertyName("alpha")]
        public float Alpha { get; set; } = 0.95f;

        /// <summary>翻手淡入/淡出平滑速率（每秒 Alpha 变化量）。</summary>
        [JsonPropertyName("fade_speed")]
        public float FadeSpeed { get; set; } = 8.0f;

        [JsonPropertyName("refresh_fps")]
        public int RefreshFps { get; set; } = 12;

        /// <summary>手背打开时是否显示另一只手的 3D 辅助激光与独立落点光斑。</summary>
        [JsonPropertyName("laser_enabled")]
        public bool LaserEnabled { get; set; } = true;

        /// <summary>3D 激光与射线检测更新频率（Hz，默认 60Hz，可调 20–90Hz 平衡流畅度与开销）。</summary>
        [JsonPropertyName("laser_refresh_fps")]
        public int LaserRefreshFps { get; set; } = 60;

        /// <summary>激光起点相对射线手柄的局部偏移（米）。</summary>
        [JsonPropertyName("ray_offset_x_m")]
        public float RayOffsetXM { get; set; } = 0.0f;

        [JsonPropertyName("ray_offset_y_m")]
        public float RayOffsetYM { get; set; } = -0.005f;

        [JsonPropertyName("ray_offset_z_m")]
        public float RayOffsetZM { get; set; } = 0.02f;

        /// <summary>激光指向相对手柄前向 (-Z) 的俯仰/偏航校准角（度），适配自然食指指向习惯。</summary>
        [JsonPropertyName("ray_pitch_deg")]
        public float RayPitchDeg { get; set; } = -24.6f;

        [JsonPropertyName("ray_yaw_deg")]
        public float RayYawDeg { get; set; } = 4.7f;

        [JsonPropertyName("flip_vertical")]
        public bool FlipVertical { get; set; } = false;
    }

    public sealed class HapticSettings
    {
        [JsonPropertyName("enabled")]
        public bool Enabled { get; set; } = true;

        /// <summary>手柄进入 20cm 唤醒头显 HUD 时的极轻短震（微秒，最大 3999）。</summary>
        [JsonPropertyName("wake_us")]
        public ushort WakeUs { get; set; } = 900;

        /// <summary>切换频道时的清脆单次脉冲（微秒）。</summary>
        [JsonPropertyName("switch_us")]
        public ushort SwitchUs { get; set; } = 2200;

        /// <summary>按下 PTT 时的短震反馈（微秒，稍有力）。</summary>
        [JsonPropertyName("ptt_press_us")]
        public ushort PttPressUs { get; set; } = 2800;

        /// <summary>松开 PTT 时的短震反馈（微秒，轻于按下以区分手感）。</summary>
        [JsonPropertyName("ptt_release_us")]
        public ushort PttReleaseUs { get; set; } = 1200;
    }

    public void Clamp()
    {
        CommsEnterM = Math.Clamp(CommsEnterM, 0.08f, 0.50f);
        CommsExitM = Math.Clamp(Math.Max(CommsExitM, CommsEnterM + 0.01f), 0.10f, 0.65f);
        DominantHand = DominantHand is "left" or "right" or "any" ? DominantHand : "auto";

        Hud ??= new();
        Hud.DistanceM = Math.Clamp(Hud.DistanceM, 0.30f, 2.00f);
        Hud.OffsetXM = Math.Clamp(Hud.OffsetXM, -0.60f, 0.60f);
        Hud.OffsetYM = Math.Clamp(Hud.OffsetYM, -0.50f, 0.50f);
        Hud.WidthM = Math.Clamp(Hud.WidthM, 0.15f, 1.20f);
        Hud.Curvature = Math.Clamp(Hud.Curvature, 0f, 1f);
        Hud.PosDamping = Math.Clamp(Hud.PosDamping, 1f, 40f);
        Hud.RotDamping = Math.Clamp(Hud.RotDamping, 1f, 40f);
        Hud.AngleDeadzoneDeg = Math.Clamp(Hud.AngleDeadzoneDeg, 0f, 15f);
        Hud.PosDeadzoneM = Math.Clamp(Hud.PosDeadzoneM, 0f, 0.05f);
        Hud.Alpha = Math.Clamp(Hud.Alpha, 0.05f, 1f);
        Hud.PanelBackdropAlpha = Math.Clamp(Hud.PanelBackdropAlpha, 0f, 0.95f);
        Hud.FadeInSpeed = Math.Clamp(Hud.FadeInSpeed, 0.5f, 30f);
        Hud.FadeOutSpeed = Math.Clamp(Hud.FadeOutSpeed, 0.5f, 30f);
        Hud.RefreshFps = Math.Clamp(Hud.RefreshFps, 5, 30);
        Hud.SquelchTailSec = Math.Clamp(Hud.SquelchTailSec, 0.1f, 2.0f);
        Hud.HintIdleAlpha = Math.Clamp(Hud.HintIdleAlpha, 0.10f, 1f);
        Hud.HintHighlightSec = Math.Clamp(Hud.HintHighlightSec, 0.2f, 5.0f);
        Hud.TextureWidth = Math.Clamp(Hud.TextureWidth, 512, 1280);
        Hud.TextureHeight = Math.Clamp(Hud.TextureHeight, 320, 768);
        Hud.ActiveAvatarLayout = Hud.ActiveAvatarLayout == "vertical" ? "vertical" : "horizontal";
        Hud.SubtitleOffsetYM = Math.Clamp(Hud.SubtitleOffsetYM, -0.40f, 0.15f);
        Hud.SubtitleWidthM = Math.Clamp(Hud.SubtitleWidthM, 0.30f, 1.00f);

        Wrist ??= new();
        Wrist.Hand = Wrist.Hand is "left" or "right" ? Wrist.Hand : "auto";
        Wrist.MountSide = Wrist.MountSide is "inner" ? "inner" : "back";
        Wrist.WidthM = Math.Clamp(Wrist.WidthM, 0.15f, 0.90f);
        Wrist.ShowAngleDeg = Math.Clamp(Wrist.ShowAngleDeg, 5f, 75f);
        Wrist.HideAngleDeg = Math.Clamp(Math.Max(Wrist.HideAngleDeg, Wrist.ShowAngleDeg + 2f), 10f, 88f);
        Wrist.HmdGazeMaxDeg = Math.Clamp(Wrist.HmdGazeMaxDeg, 20f, 90f);
        Wrist.MaxDistanceM = Math.Clamp(Wrist.MaxDistanceM, 0.28f, 1.00f);
        Wrist.Alpha = Math.Clamp(Wrist.Alpha, 0.1f, 1f);
        Wrist.FadeSpeed = Math.Clamp(Wrist.FadeSpeed, 1f, 30f);
        Wrist.RefreshFps = Math.Clamp(Wrist.RefreshFps, 4, 24);
        Wrist.LaserRefreshFps = Math.Clamp(Wrist.LaserRefreshFps, 20, 90);
        Wrist.RayOffsetXM = Math.Clamp(Wrist.RayOffsetXM, -0.15f, 0.15f);
        Wrist.RayOffsetYM = Math.Clamp(Wrist.RayOffsetYM, -0.15f, 0.15f);
        Wrist.RayOffsetZM = Math.Clamp(Wrist.RayOffsetZM, -0.20f, 0.15f);
        Wrist.RayPitchDeg = Math.Clamp(Wrist.RayPitchDeg, -75f, 60f);
        Wrist.RayYawDeg = Math.Clamp(Wrist.RayYawDeg, -60f, 60f);

        Haptics ??= new();
        Haptics.WakeUs = Math.Min(Haptics.WakeUs, (ushort)3999);
        Haptics.SwitchUs = Math.Min(Haptics.SwitchUs, (ushort)3999);
        Haptics.PttPressUs = Math.Min(Haptics.PttPressUs, (ushort)3999);
        Haptics.PttReleaseUs = Math.Min(Haptics.PttReleaseUs, (ushort)3999);

        ChannelColors ??= new();
    }

    public static string DefaultFilePath
    {
        get
        {
            try
            {
                string dir = Path.Combine(AppContext.BaseDirectory, "data");
                Directory.CreateDirectory(dir);
                return Path.Combine(dir, "vr_overlay.json");
            }
            catch
            {
                string fallback = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VTR", "data");
                Directory.CreateDirectory(fallback);
                return Path.Combine(fallback, "vr_overlay.json");
            }
        }
    }

    public static VrOverlayConfig LoadOrCreate(string? path = null)
    {
        string target = path ?? DefaultFilePath;
        if (!File.Exists(target))
        {
            var fresh = new VrOverlayConfig();
            fresh.Clamp();
            try { fresh.Save(target); } catch { }
            return fresh;
        }
        return Load(target);
    }

    public static VrOverlayConfig Load(string? path = null)
    {
        string target = path ?? DefaultFilePath;
        try
        {
            if (!File.Exists(target))
            {
                var def = new VrOverlayConfig();
                def.Clamp();
                return def;
            }
            string json = File.ReadAllText(target, Encoding.UTF8);
            var cfg = JsonSerializer.Deserialize<VrOverlayConfig>(json, JsonOptions) ?? new VrOverlayConfig();
            cfg.Clamp();
            return cfg;
        }
        catch
        {
            var fallback = new VrOverlayConfig();
            fallback.Clamp();
            return fallback;
        }
    }

    public void Save(string? path = null)
    {
        Clamp();
        string target = path ?? DefaultFilePath;
        string? dir = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string tmp = target + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOptions), Encoding.UTF8);
        File.Move(tmp, target, true);
    }
}

/// <summary>
/// 轻量轮询热重载器：按 mtime 间隔检查 data/vr_overlay.json 是否被外部编辑器修改，
/// 避免 FileSystemWatcher 在编辑器原子替换保存时产生重复或锁文件异常。
/// </summary>
public sealed class VrOverlayConfigWatcher
{
    private readonly object _ioLock = new();
    private readonly string _path;
    private readonly long _pollIntervalMs;
    private long _lastPollTick;
    private long _version = 1;
    private DateTime _lastWriteUtc;
    private VrOverlayConfig _current;

    public string FilePath => _path;
    public VrOverlayConfig Current => Volatile.Read(ref _current);
    public long Version => Interlocked.Read(ref _version);

    public VrOverlayConfigWatcher(string? path = null, long pollIntervalMs = 500)
    {
        _path = path ?? VrOverlayConfig.DefaultFilePath;
        _pollIntervalMs = Math.Max(100, pollIntervalMs);
        _current = VrOverlayConfig.LoadOrCreate(_path);
        _lastWriteUtc = SafeWriteTimeUtc(_path);
        _lastPollTick = Environment.TickCount64;
    }

    /// <summary>克隆当前内存配置，供桌面 UI 修改而无需同步读盘。</summary>
    public VrOverlayConfig CloneCurrent()
    {
        try
        {
            string json = JsonSerializer.Serialize(Current, VrOverlayConfig.JsonOptions);
            var copy = JsonSerializer.Deserialize<VrOverlayConfig>(json, VrOverlayConfig.JsonOptions) ?? new VrOverlayConfig();
            copy.Clamp();
            return copy;
        }
        catch
        {
            var fallback = new VrOverlayConfig();
            fallback.Clamp();
            return fallback;
        }
    }

    /// <summary>定期调用；检测到外部文件更新时重载并返回 true。</summary>
    public bool PollReload()
    {
        long now = Environment.TickCount64;
        if (now - _lastPollTick < _pollIntervalMs) return false;
        _lastPollTick = now;

        lock (_ioLock)
        {
            DateTime mtime = SafeWriteTimeUtc(_path);
            if (mtime == DateTime.MinValue || mtime == _lastWriteUtc) return false;

            try
            {
                string json = File.ReadAllText(_path, Encoding.UTF8);
                var loaded = JsonSerializer.Deserialize<VrOverlayConfig>(json, VrOverlayConfig.JsonOptions);
                if (loaded is null) return false;
                loaded.Clamp();
                Volatile.Write(ref _current, loaded);
                _lastWriteUtc = mtime;
                Interlocked.Increment(ref _version);
                return true;
            }
            catch
            {
                // 文件可能正被编辑器写入一半，下个周期再试。
                return false;
            }
        }
    }

    /// <summary>仅更新内存配置（用于滑块实时拖动，不写盘、不卡 UI 线程）。</summary>
    public void ApplyInMemory(VrOverlayConfig updated)
    {
        updated.Clamp();
        Volatile.Write(ref _current, updated);
        Interlocked.Increment(ref _version);
    }

    /// <summary>由桌面设置面板主动应用并安全落盘。</summary>
    public bool ApplyAndSave(VrOverlayConfig updated, out string? error)
    {
        error = null;
        updated.Clamp();
        lock (_ioLock)
        {
            Volatile.Write(ref _current, updated);
            Interlocked.Increment(ref _version);
            try
            {
                updated.Save(_path);
                _lastWriteUtc = SafeWriteTimeUtc(_path);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }
    }

    public void ApplyAndSave(VrOverlayConfig updated) => ApplyAndSave(updated, out _);

    private static DateTime SafeWriteTimeUtc(string path)
    {
        try { return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue; }
        catch { return DateTime.MinValue; }
    }
}
