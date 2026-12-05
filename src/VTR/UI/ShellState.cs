using System.Drawing;
using System.Globalization;

namespace VTR.UI;

// Shared shell interaction state; demo fixtures live only in DemoState.

public sealed record BgmTrackRow(string Id, string Name, string Duration, string Size, bool Cached);

/// <summary>右栏一行：全体用户，离线也列出。</summary>
public sealed record RosterRow(string UserId, string Name, string RoleTag, string Line, bool Online, string[] RoleIds,
    string[] Identities, bool Muted);

public class ShellState
{
    public AppState? Live;
    public readonly Dictionary<string, string> ChannelPans = new();
    public string RadioEffect = "off";
    public readonly Dictionary<string, string> RadioEffectChannels = new();
    /// <summary>单用户本地音量（userId -> 0..300%，未记录则默认 100%）。</summary>
    public readonly Dictionary<string, int> UserVolumes = new();
    public bool MultiSelectUsers;
    /// <summary>全局接收音量（0..300%，与单用户本地音量叠加生效）。</summary>
    public int GlobalVolume
    {
        get => Math.Clamp((int)MathF.Round(Sliders.GetValueOrDefault("global-volume", 100f)), 0, 300);
        set => Sliders["global-volume"] = Math.Clamp(value, 0, 300);
    }
    /// <summary>本机麦克风输出音量（0..300%，0 为闭麦，100 为原音量）。</summary>
    public int MicVolume
    {
        get => Math.Clamp((int)MathF.Round(Sliders.GetValueOrDefault("mic-volume", 100f)), 0, 300);
        set => Sliders["mic-volume"] = Math.Clamp(value, 0, 300);
    }
    /// <summary>判断 userId 是否为当前登录的本机用户。</summary>
    public bool IsSelfUser(string userId)
    {
        if (string.IsNullOrEmpty(userId)) return false;
        if (Live != null)
        {
            if (Live.Session?.User?.Id is { Length: > 0 } selfUid && selfUid == userId) return true;
            if (Live.Session?.Identity is { Length: > 0 } selfId)
            {
                if (selfId == userId) return true;
                var row = Roster.FirstOrDefault(r => r.UserId == userId);
                if (row != null && row.Identities.Contains(selfId)) return true;
            }
            return false;
        }
        return Members.Count > 0 && Members[0].Name == userId;
    }
    public bool IsSelfOnlySelected => SelectedUsers.Count == 1 && IsSelfUser(SelectedUsers.First());
    public int UserVolume(string userId) => Math.Clamp(UserVolumes.GetValueOrDefault(userId, 100), 0, 300);
    public int SelectedUsersVolume()
    {
        if (SelectedUsers.Count == 0) return 100;
        int sum = 0, count = 0;
        foreach (string uid in SelectedUsers)
        {
            if (IsSelfUser(uid)) continue;
            sum += UserVolume(uid);
            count++;
        }
        if (count == 0) return 100;
        return Math.Clamp((int)MathF.Round((float)sum / count), 0, 300);
    }
    public void SetUserVolume(string userId, int percent)
    {
        if (string.IsNullOrEmpty(userId)) return;
        int clamped = Math.Clamp(percent, 0, 300);
        if (clamped == 100) UserVolumes.Remove(userId);
        else UserVolumes[userId] = clamped;
    }
    public void SetSelectedUsersVolume(int percent)
    {
        foreach (string uid in SelectedUsers)
        {
            if (IsSelfUser(uid)) continue;
            SetUserVolume(uid, percent);
        }
    }
    public void OpenUserMenu(PointF at)
    {
        CloseMenu();
        MenuKey = "user-menu";
        MenuAt = at;
        UserMenuRolesScrollPx = 0f;
    }
    public static string EffectLabel(string preset) => preset switch { "walkie" => "对讲机", "combine" => "联合军", _ => "关" };
    public string ChannelEffect(string id)
    {
        var preset = RadioEffectChannels.GetValueOrDefault(id, RadioEffect);
        return preset is "walkie" or "combine" ? preset : "off";
    }
    public bool CanPan(string id) => Live != null
        ? Live.Listening.Contains(id) && Live.Channels.Any(c => c.Id == id && c.Kind != "broadcast")
        : JoinedChannels.Contains(id) && id != "全体广播";
    public string ChannelPan(string id) => ChannelPans.GetValueOrDefault(id) is "left" or "right" ? ChannelPans[id] : "center";
    void AddPanMenu(string id)
    {
        if (!CanPan(id)) return;
        foreach (var (pan, label) in new[] { ("left", "左"), ("center", "中"), ("right", "右") })
            MenuItems.Add(((ChannelPan(id) == pan ? "✓ " : "") + "声道：" + label, "channel-pan", id + "|" + pan, true));
        foreach (var preset in new[] { "off", "walkie", "combine" })
            MenuItems.Add(((ChannelEffect(id) == preset ? "✓ " : "") + "音效：" + EffectLabel(preset), "channel-effect", id + "|" + preset, true));
    }
    public List<BgmTrackRow> BgmTracks = [];
    public int BgmScroll;
    public string BgmChannel = "", BgmTrackName = "—", BgmBy = "—", BgmStatus = "无曲目", BgmCacheStatus = "缓存占用 —";
    public long BgmRevision;
    public float BgmProgress;
    public string BgmClock = "00:00 / 00:00";
    public bool BgmPlaying => BgmStatus.Contains("播放中", StringComparison.Ordinal);
    public bool BgmBusy, BgmUploading, BgmOffline;
    public int BgmUploadPercent;
    public bool BgmControlsVisible => Live != null && IsBroadcast && Listening;
    public bool CanControlBgm => BgmControlsVisible && CanEnter && Live!.Connected && !Live.Busy && !BgmBusy;
    public bool CanManageBgm => Live?.Session?.User?.IsAdmin == true && IsBroadcast && Live.Connected && !BgmBusy;

    public int MenuScroll;
    public int ChannelScroll, AdminChannelScroll, RoleScroll, RoleChannelScroll, RoleMemberScroll, EditRoleScroll;

    // ── 新版现代科技游戏风 UI 专属交互状态 ─────────────────────────────────────
    public string VrSubTab = "gesture";          // gesture | overlay | calib | debug
    public bool RosterOpen = true;
    public bool VrRosterOpen;
    public bool WindowMaximized;
    public string RosterFilter = "online";       // online | all
    public bool AudioExpanded;
    public string ExpandedUserId = "";
    public string ExpandedAdminChannelId = "";
    public string TempAddChannelId = "";
    public string AboutUpdateStatus = "";
    public (string Code, string Name)[] LanguageOptions = [("zh-CN", "简体中文")];
    public float CommsScrollPx, BroadcastScrollPx, VrScrollPx, SettingsScrollPx, AboutScrollPx, RosterScrollPx, AdminRoleScrollPx, AdminChannelScrollPx, AdminMemberScrollPx, EditRolesScrollPx, EditBcastsScrollPx, UserMenuRolesScrollPx;
    public int? PingMs;
    public readonly Dictionary<string, float> ScrollMax = new();
    public float GetScrollPx(string key) => key switch
    {
        "comms" => CommsScrollPx,
        "broadcast" => BroadcastScrollPx,
        "vr" => VrScrollPx,
        "settings" => SettingsScrollPx,
        "about" => AboutScrollPx,
        "roster" => RosterScrollPx,
        "admin-roles" => AdminRoleScrollPx,
        "admin-channels" => AdminChannelScrollPx,
        "admin-members" => AdminMemberScrollPx,
        "edit-roles" => EditRolesScrollPx,
        "edit-bcasts" => EditBcastsScrollPx,
        "user-menu-roles" => UserMenuRolesScrollPx,
        _ => 0f,
    };
    public void SetScrollPx(string key, float value)
    {
        float max = ScrollMax.GetValueOrDefault(key, 0f);
        float clamped = Math.Clamp(value, 0f, Math.Max(0f, max));
        switch (key)
        {
            case "comms": CommsScrollPx = clamped; break;
            case "broadcast": BroadcastScrollPx = clamped; break;
            case "vr": VrScrollPx = clamped; break;
            case "settings": SettingsScrollPx = clamped; break;
            case "about": AboutScrollPx = clamped; break;
            case "roster": RosterScrollPx = clamped; break;
            case "admin-roles": AdminRoleScrollPx = clamped; break;
            case "admin-channels": AdminChannelScrollPx = clamped; break;
            case "admin-members": AdminMemberScrollPx = clamped; break;
            case "edit-roles": EditRolesScrollPx = clamped; break;
            case "edit-bcasts": EditBcastsScrollPx = clamped; break;
            case "user-menu-roles": UserMenuRolesScrollPx = clamped; break;
        }
    }
    // v1.5 三栏：左树折叠、右栏全体用户、编辑窗口的绑定草稿
    public readonly List<RosterRow> Roster = [];
    public readonly HashSet<string> Collapsed = [];
    public int RosterScroll;
    public readonly HashSet<string> EditBindings = [];
    // 右栏选择按 user_id（呼号允许重名），离线用户也能选，便于授予身份。
    // 频道拖拽排序（仅管理员）：行矩形由 LiveTree 每帧写入，插入位由指针 Y 计算。
    public readonly List<(string Id, string Kind, float Top, float Bottom)> ChannelRects = [];
    public bool ChannelDragging;
    public string DragChannel = "", DragKind = "";
    public int DragIndex = -1;
    public readonly HashSet<string> SelectedUsers = [];
    public int UserAnchor = -1;
    public IEnumerable<RosterRow> SelectedUserRows => Roster.Where(r => SelectedUsers.Contains(r.UserId));
    public bool SelectedAllOnline => SelectedUsers.Count > 0 && SelectedUserRows.All(r => r.Online && r.Identities.Length > 0);
    public void SelectUser(string userId, bool shift = false, bool control = false)
    {
        if (string.IsNullOrEmpty(userId)) return;
        List<string> ordered = Roster.Count > 0
            ? Roster.Select(r => r.UserId).ToList()
            : Members.Select(m => m.Name).ToList();
        int index = ordered.IndexOf(userId);
        if (index < 0)
        {
            if (!control) SelectedUsers.Clear();
            if (!SelectedUsers.Add(userId) && control) SelectedUsers.Remove(userId);
            return;
        }
        if (shift && UserAnchor >= 0 && UserAnchor < ordered.Count)
        {
            if (!control) SelectedUsers.Clear();
            for (int i = Math.Min(UserAnchor, index); i <= Math.Max(UserAnchor, index); i++) SelectedUsers.Add(ordered[i]);
        }
        else if (control)
        {
            if (!SelectedUsers.Add(userId)) SelectedUsers.Remove(userId);
            UserAnchor = index;
        }
        else
        {
            SelectedUsers.Clear(); SelectedUsers.Add(userId); UserAnchor = index;
        }
    }
    public string BindPanel = "";
    public bool TreeMode => Live != null && Roster.Count > 0;
    public void ToggleCollapsed(string channelId) { if (!Collapsed.Remove(channelId)) Collapsed.Add(channelId); }
    public bool CollapsedChannel(string channelId) => Collapsed.Contains(channelId);
    public float BgmDurationMs;
    public bool Seeking;
    public bool NewRoleDraft;
    public string PendingDeleteChannel = "";
    public readonly Dictionary<string, string> MemberLabels = new();
    public readonly Dictionary<string, string> MemberUserIds = new();
    public readonly Dictionary<string, string[]> DeviceOptions = new();
    public string MemberLabel(string key) => MemberLabels.GetValueOrDefault(key, key);
    public IEnumerable<string> RealChannelIds => Live?.Channels.Select(c => c.Id) ?? ChannelNames;
    public float? MicLevel;
    public string PttStatus = "IDLE", RoomStatus = "talk 0 / listen 0 / bindings 0", VrStatus = "等待 SteamVR";
    public bool PttSafeOff, MediaReconnecting, VrReady, VrUnavailable;
    public bool IsTempBorrowed, IsTempConnecting;
    public string TempTargetChannel = "";
    /// <summary>SteamVR 提权而 VTR 没有：此时 VR 页给「以管理员重启 VTR」按钮。</summary>
    public bool VrNeedsElevation;
    public string VrHint = "", VrDebug = "L — R — · 命中：无 · PTT 待机", VrDebugTarget = "→ 无命中";
    public float? LeftDistance, RightDistance;
    // VR 覆层校准设置与管理员位姿调试面板状态
    public string OverlayTab = "basic";
    public string OverlayDebugHmd = "HMD   未追踪";
    public string OverlayDebugLeft = "左手  未追踪";
    public string OverlayDebugRight = "右手  未追踪";
    public string OverlayDebugWristStatus = "状态：等待 SteamVR · 绑定：— · 挂载面：手背(back) · Alpha 0.00";
    public string OverlayDebugWristAngles = "面板法线夹角：—（<35°显示 / >50°隐藏） · 头显注视角：—（≤60°）";
    public string OverlayDebugWristConfig = "偏移 (0.000, 0.045, 0.080)m · 旋转 P 12.0° Y -96.0° R -158.0° · 宽 0.48m";
    public string OverlayDebugRay = "短距射线：未命中（上限 0.38m，仅手背可见时生效）";
    public string OverlayDebugRecommended = "推荐值：请戴头显并保持手柄可见，摆出自然看表姿势…";
    public string OverlayWristHandLabel = "auto";
    public string OverlayWristSideLabel = "手背";
    public string OverlayActiveAvatarLayout = "horizontal";
    public bool OverlayWristAlwaysShow, OverlayHudAlwaysShow;
    public VTR.Services.ServerFeatures Features = VTR.Services.ServerFeatures.Default;
    public string SelfAvatarHash = "";
    public int OverlayAutoCalSeconds;
    public int OverlayAutoRayCalSeconds;
    public string OverlayConfigPathHint = "配置：data\\vr_overlay.json（修改即热重载）";
    public readonly Dictionary<string, float> MemberLevels = new();
    public VTR.Services.ChannelRow? CurrentChannel => Live?.Channels.FirstOrDefault(c => c.Id == Selected);
    public string ChannelName(string id) => Live?.Channels.FirstOrDefault(c => c.Id == id)?.Name ?? id;
    public bool IsBroadcast => Live == null ? Selected == "全体广播" : CurrentChannel?.Kind == "broadcast";
    public bool CanEnter => Live == null || CurrentChannel?.CanEnter == true;
    public bool CanSelect => CanEnter && (Live == null || IsBroadcast || CurrentChannel?.CanTransmit == true);
    public static readonly string[] Screens = ["login", "lobby", "broadcast", "vr", "admin", "roles", "roles-delete", "settings", "account", "confirm", "upload", "error", "disconnect", "about", "lobby2", "lobby2b", "edit2", "roles2"];
    public string Page = "lobby", Selected = "", Target = "", AdminChannel = "";
    public bool Admin, Talking, Emergency, OpenMic, BroadcastBusy;
    public bool HasTxTarget => Live != null
        ? Live.Connected && !string.IsNullOrEmpty(Live.TxChannelId)
        : !string.IsNullOrEmpty(Target) || BroadcastBusy;
    public static readonly string[] RoleNames = ["战争铁匠", "凡人辅助军", "后勤辎重队", "前线督导"];
    public static readonly string[] ChannelNames = ["全体广播", "公共频道", "指挥频道"];
    public readonly Dictionary<string, string> RoleLabels = new();
    public readonly Dictionary<string, string> LastGrantedRole = new();
    public string RoleLabel(string role) => RoleLabels.GetValueOrDefault(role, role);
    public readonly Dictionary<string, bool> RoleAdmins = new();
    public string PendingDeleteRole = "";
    public bool MappingCanTrigger(string key) => Switches.GetValueOrDefault(key + ":left") != Switches.GetValueOrDefault(key + ":right");
    public string SelectedRole = "", RoleMember = "";
    public int MemberAnchor = -1, TemporaryScroll;
    public readonly HashSet<int> SelectedMembers = [];
    public readonly Dictionary<string, HashSet<string>> MemberRoles = new();
    public readonly Dictionary<string, string> RoleDescriptions = new();
    public readonly Dictionary<string, HashSet<string>> RoleChannels = new();
    public readonly Dictionary<string, HashSet<string>> ChannelRoles = new();
    public string EditingChannel = "";
    public readonly HashSet<string> EditRoles = [];
    public readonly List<string> TemporaryChannels = [];
    public bool RoleCanSave => !string.IsNullOrWhiteSpace(Fields["role-name"]);
    public bool EditorCanSave => true;
    public IEnumerable<string> AvailableRoles => RoleLabels.Keys;
    public IEnumerable<string> CatalogRoles => Live?.Roles.Select(r => r.Id) ?? AvailableRoles;
    public bool LastAdminRole(string role) => RoleAdmins.GetValueOrDefault(role) && RoleAdmins.Values.Count(admin => admin) == 1;
    public string OwnRole => Live != null ? Live.OwnRole : MemberRoles.GetValueOrDefault("指挥官")?.FirstOrDefault() is string role ? RoleLabel(role) : "无身份";
    public IEnumerable<string> MembersInRole => Live != null ? Live.Roles.FirstOrDefault(r => r.Id == SelectedRole)?.Members ?? [] : Members.Where(m => MemberRoles.GetValueOrDefault(m.Name)?.Contains(SelectedRole) == true).Select(m => m.Name);
    public void SelectMember(string name, bool shift = false, bool control = false)
    {
        int index = Members.FindIndex(m => m.Name == name);
        if (index < 0) return;
        Member = name;
        if (shift && MemberAnchor >= 0)
        {
            if (!control) SelectedMembers.Clear();
            for (int i = Math.Min(MemberAnchor, index); i <= Math.Max(MemberAnchor, index); i++) SelectedMembers.Add(i);
        }
        else
        {
            if (!control) SelectedMembers.Clear();
            if (!SelectedMembers.Add(index) && control) SelectedMembers.Remove(index);
            MemberAnchor = index;
        }
    }
    public void SelectRole(string role)
    {
        NewRoleDraft = false; RoleMemberScroll = 0; SelectedRole = role; Switches["role-admin"] = RoleAdmins[role]; Fields["role-name"] = RoleLabel(role); Fields["role-description"] = RoleDescriptions[role];
        foreach (string ch in RealChannelIds) Switches["role-channel:" + ch] = RoleChannels[role].Contains(ch);
        RoleMember = MembersInRole.FirstOrDefault() ?? "";
    }
    public int SoftCapacity = 80, MemberScroll;
    public readonly List<(string Name, string Channel, string Status)> Members = [];
    public string MemberChannel(int index) => Live == null && index == 0 ? (Target.Length > 0 ? Target : JoinedChannels.FirstOrDefault() ?? "—") : Members[index].Channel;
    public string MemberStatus(int index) => Live == null && index == 0 ? SelfStatus : Members[index].Status;
    public int ChannelCount(string channel) => Live?.Channels.FirstOrDefault(c => c.Name == channel)?.Online ?? Enumerable.Range(0, Members.Count).Count(i => MemberChannel(i) == channel);
    public int Occupancy => CurrentChannel?.Online ?? ChannelCount(Selected);
    public int VisibleMemberRows(float height) => Math.Max(1, (int)((height - 28 - 134) / 32));
    public int MaxMemberScroll(float height) => Math.Max(0, Members.Count - VisibleMemberRows(height));
    public void ScrollMembers(int rows, float height) => MemberScroll = Math.Clamp(MemberScroll + rows, 0, MaxMemberScroll(height));
    public void DragMembers(Hit hit, float y) => MemberScroll = (int)MathF.Round(Math.Clamp((y - hit.Bounds.Top) / hit.Bounds.Height, 0, 1) * hit.Max);
    public readonly HashSet<string> JoinedChannels = [];
    public bool Listening => Live?.Listening.Contains(Selected) ?? JoinedChannels.Contains(Selected);
    public bool Transmitting => Listening && (Live?.TxChannelId ?? Target) == Selected;
    public string SelfStatus => Emergency ? Live == null ? "已禁言" : "已静音" : Talking && Target.Length > 0 ? "发射中" : (Live?.Listening.Count ?? JoinedChannels.Count) > 0 ? "收听" : "空闲";
    public string Playback = "—", Toast = "", Focus = "", Pressed = "", Hover = "", SelectedTrack = "";
    public DateTime ToastUntil;
    public readonly List<string> Modals = [];
    public string Modal => Modals.LastOrDefault() ?? "";
    public string MenuKey = "";
    public PointF MenuAt;
    public List<(string Text, string Action, string Value, bool Enabled)> MenuItems = [];
    public List<(string Text, string Action, string Value, bool Enabled)> ParentMenuItems = [];
    public PointF ParentMenuAt;
    public readonly Dictionary<string, string> Fields = new()
    {
        ["address"] = "http://127.0.0.1:49061", ["callsign"] = "", ["token"] = "", ["username"] = "", ["password"] = "",
        ["password2"] = "", ["old_password"] = "", ["new_password"] = "", ["new_password2"] = "",
        ["role-name"] = "", ["role-description"] = "", ["channel-name"] = "", ["description"] = "", ["capacity"] = "80", ["file"] = "", ["file-size"] = "",
    };
    public readonly Dictionary<string, string> Choices = new()
    {
        ["input"] = "系统默认麦克风", ["output"] = "系统默认扬声器", ["auth"] = "匿名", ["kind"] = "voice", ["access"] = "public",
    };
    public readonly Dictionary<string, bool> Switches = new()
    {
        ["bgm-local"] = true, ["listen"] = true, ["transmit"] = true, ["remember"] = true, ["auto"] = false, ["startup"] = false,
        ["disable-right-hand"] = false,
        ["ovl-enabled"] = true, ["ovl-hud-enabled"] = true, ["ovl-wrist-enabled"] = true, ["ovl-haptics-enabled"] = true,
        ["ovl-laser-enabled"] = true, ["ovl-hud-flip"] = false, ["ovl-wrist-flip"] = false,
        ["ovl-hud-ambient"] = true, ["ovl-hud-avatars"] = true, ["ovl-hud-subtitles"] = true,
    };
    public readonly Dictionary<string, float> Sliders = new()
    {
        ["volume"] = 65, ["global-volume"] = 100f, ["mic-volume"] = 100f, ["cache"] = 200, ["enter"] = .20f, ["exit"] = .28f, ["debounce"] = 80,
        ["ovl-hud-width"] = 0.40f, ["ovl-hud-dist"] = 0.75f, ["ovl-hud-curve"] = 0.18f, ["ovl-hud-alpha"] = 92f,
        ["ovl-hud-ox"] = -0.15f, ["ovl-hud-oy"] = 0.00f,
        ["ovl-wrist-width"] = 0.35f, ["ovl-wrist-alpha"] = 95f, ["ovl-wrist-ray"] = 0.38f, ["ovl-ray-oz"] = 0.02f,
        ["ovl-wrist-maxdist"] = 0.40f, ["ovl-ray-pitch"] = -24.6f, ["ovl-ray-yaw"] = 4.7f,
        ["ovl-wrist-ox"] = -0.027f, ["ovl-wrist-oy"] = -0.028f, ["ovl-wrist-oz"] = 0.017f,
        ["ovl-wrist-show"] = 40f, ["ovl-wrist-hide"] = 55f,
    };
    public string ErrorText = "", Punishment = "移出服务器";
    public string Member = "";
    public void Notify(string label)
    {
        // 原型期的“已点击：X”调试提示已移除；真实动作各自弹结果提示。
    }
    public void Open(string modal) { CloseMenu(); Focus = ""; Talking = false; Modals.Add(modal); }
    public void CloseModal() { if (Modals.Count > 0) Modals.RemoveAt(Modals.Count - 1); CloseMenu(); Focus = ""; }
    public void CloseMenu() { MenuScroll = 0; MenuKey = ""; MenuItems.Clear(); ParentMenuItems.Clear(); }
    public void Escape()
    {
        if (Modal.Length > 0) CloseModal();
        else if (MenuKey.Length > 0) CloseMenu();
        else SelectedUsers.Clear();
    }
    public string LastAction = "";
    public void Activate(Hit h, bool shift = false, bool control = false)
    {
        if (!h.Enabled) return;
        LastAction = h.Action + "|" + h.Value;
        if (h.Action is not ("dropdown" or "grant-menu" or "inline-grant-user" or "user-item" or "vr-user-item" or "open-user-menu" or "set-user-vol" or "set-mic-vol" or "set-global-vol" or "grant-user")) CloseMenu();
        string value = h.Value;
        switch (h.Action)
        {
            case "page": if (value is not ("admin" or "roles") || Admin) { Page = value; Focus = ""; SelectedUsers.Clear(); } break;
            case "toggle-roster": RosterOpen = !RosterOpen; break;
            case "toggle-vr-roster": VrRosterOpen = !VrRosterOpen; break;
            case "clear-user-selection":
                SelectedUsers.Clear();
                if (MenuKey == "user-menu") CloseMenu();
                break;
            case "user-item":
                // 桌面端标准选择：左键单选、Ctrl 逐个多选、Shift 区间连选（右键由 MainForm.PointerDown 展开菜单）
                CloseMenu();
                SelectUser(value, shift: shift, control: control);
                break;
            case "vr-user-item":
                // VR 手背端：激光单击单人直接展开用户操作菜单，不保留多选状态
                SelectUser(value, shift: false, control: false);
                OpenUserMenu(new PointF(h.Bounds.X, h.Bounds.Bottom + 4f));
                break;
            case "open-user-menu":
                if (SelectedUsers.Count > 0)
                    OpenUserMenu(new PointF(h.Bounds.X, h.Bounds.Bottom + 4f));
                break;
            case "set-user-vol":
                if (int.TryParse(value, out int volPct)) SetSelectedUsersVolume(volPct);
                break;
            case "set-mic-vol":
                if (int.TryParse(value, out int micPct)) MicVolume = micPct;
                break;
            case "set-global-vol":
                if (int.TryParse(value, out int globalPct)) GlobalVolume = globalPct;
                break;
            case "grant-user":
                if (Admin && Live == null && SelectedUsers.Count > 0)
                {
                    bool allHave = SelectedUsers.All(uid => MemberRoles.GetValueOrDefault(uid)?.Contains(value) == true);
                    foreach (string uid in SelectedUsers)
                    {
                        if (!MemberRoles.TryGetValue(uid, out var set)) { set = []; MemberRoles[uid] = set; }
                        if (allHave) set.Remove(value); else set.Add(value);
                    }
                }
                break;
            case "roster-filter": RosterFilter = value is "online" or "all" ? value : "online"; RosterScrollPx = 0f; break;
            case "toggle-user-admin": ExpandedUserId = ExpandedUserId == value ? "" : value; break;
            case "toggle-channel-admin": ExpandedAdminChannelId = ExpandedAdminChannelId == value ? "" : value; break;
            case "toggle-audio-drawer": AudioExpanded = !AudioExpanded; break;
            case "toggle-channel-expand": ToggleCollapsed(value); break;
            case "expand-all-channels": Collapsed.Clear(); break;
            case "collapse-all-channels":
                foreach (string cid in RealChannelIds) Collapsed.Add(cid);
                break;
            case "select-channel": Selected = value; break;
            case "close-menu": CloseMenu(); break;
            case "vr-subtab": if (value != "debug" || Admin) VrSubTab = value; VrScrollPx = 0f; break;
            case "inline-grant-user":
                SelectUser(value);
                CloseMenu();
                MenuKey = "grant-inline";
                MenuAt = new PointF(h.Bounds.X, h.Bounds.Bottom + 2f);
                foreach (string role in CatalogRoles)
                    MenuItems.Add(((SelectedUserRows.All(r => r.RoleIds.Contains(role)) ? "✓ " : "") + RoleLabel(role), "grant-user", role, Admin));
                break;
            case "channel": Selected = value; if (value == "全体广播") Page = "broadcast"; break;
            case "admin-channel": AdminChannel = value; break;
            case "member": SelectMember(value, shift, control); break;
            case "roster": SelectUser(value, shift, control); break;
            case "new-role":
                string created = "role-" + Guid.NewGuid().ToString("N");
                RoleLabels[created] = "新角色"; RoleDescriptions[created] = ""; RoleAdmins[created] = false; RoleChannels[created] = [];
                SelectRole(created); NewRoleDraft = Live != null; break;
            case "role": SelectRole(value); break;
            case "role-member": RoleMember = value; break;
            case "remove-role-member": if (MemberRoles.TryGetValue(RoleMember, out var roles)) roles.Remove(SelectedRole); RoleMember = MembersInRole.FirstOrDefault() ?? ""; break;
            case "save-role":
                if (!RoleCanSave) break;
                RoleAdmins[SelectedRole] = Switches.GetValueOrDefault("role-admin");
                RoleLabels[SelectedRole] = Fields["role-name"];
                RoleDescriptions[SelectedRole] = Fields["role-description"];
                RoleChannels[SelectedRole] = ChannelNames.Where(ch => Switches.GetValueOrDefault("role-channel:" + ch)).ToHashSet();
                foreach (string ch in ChannelNames) { if (RoleChannels[SelectedRole].Contains(ch)) ChannelRoles[ch].Add(SelectedRole); else ChannelRoles[ch].Remove(SelectedRole); }
                break;
            case "delete-role":
                PendingDeleteRole = SelectedRole; Open("roles-delete"); break;
            case "confirm-delete-role":
                string deleted = PendingDeleteRole;
                if (!RoleDescriptions.ContainsKey(deleted) || LastAdminRole(deleted) || RoleDescriptions.Count <= 1) break;
                foreach (var roleSet in MemberRoles.Values) roleSet.Remove(deleted);
                foreach (var roleSet in ChannelRoles.Values) roleSet.Remove(deleted);
                RoleDescriptions.Remove(deleted); RoleChannels.Remove(deleted); RoleAdmins.Remove(deleted); RoleLabels.Remove(deleted); EditRoles.Remove(deleted);
                CloseModal(); PendingDeleteRole = ""; SelectRole(AvailableRoles.First()); break;
            case "edit-role": if (!EditRoles.Add(value)) EditRoles.Remove(value); break;
            case "bind-panel": BindPanel = BindPanel == value ? "" : value; break;
            case "bind-role": if (!EditRoles.Add(value)) EditRoles.Remove(value); break;
            case "bind-broadcast": if (!EditBindings.Add(value)) EditBindings.Remove(value); break;
            case "bind-ok": BindPanel = ""; break;
            case "save-channel":
                if (!EditorCanSave) break;
                if (EditingChannel.Length > 0)
                {
                    ChannelRoles[EditingChannel] = new(EditRoles);
                    foreach (string role in RoleChannels.Keys) { if (EditRoles.Contains(role)) RoleChannels[role].Add(EditingChannel); else RoleChannels[role].Remove(EditingChannel); }
                }
                CloseModal(); break;
            case "grant-menu":
                if (MenuKey == "grant") break;
                ParentMenuItems = new(MenuItems); ParentMenuAt = MenuAt; MenuItems.Clear();
                MenuKey = "grant";
                if (SelectedUsers.Count > 0)
                {
                    foreach (string role in CatalogRoles)
                        MenuItems.Add(((SelectedUserRows.All(r => r.RoleIds.Contains(role)) ? "✓ " : "") + RoleLabel(role), "grant-user", role, Admin));
                }
                else foreach (string role in CatalogRoles) MenuItems.Add(((SelectedMembers.Count > 0 && SelectedMembers.All(i => MemberRoles.GetValueOrDefault(Members[i].Name)?.Contains(role) == true) ? "✓ " : "") + RoleLabel(role), "grant-role", role, Admin)); break;
            case "grant-role":
                if (!Admin) break;
                foreach (int index in SelectedMembers) { string name = Members[index].Name; if (!MemberRoles.ContainsKey(name)) MemberRoles[name] = []; MemberRoles[name].Add(value); LastGrantedRole[name] = value; }
                break;
            case "channel-pan":
                var panParts = value.Split('|', 2);
                if (panParts.Length == 2 && CanPan(panParts[0]) && panParts[1] is "left" or "center" or "right")
                    ChannelPans[panParts[0]] = panParts[1];
                break;
            case "radio-effect":
                RadioEffect = RadioEffect switch { "off" => "walkie", "walkie" => "combine", _ => "off" };
                break;
            case "channel-effect":
                var effectParts = value.Split('|', 2);
                if (effectParts.Length == 2 && CanPan(effectParts[0]) && effectParts[1] is "off" or "walkie" or "combine")
                    RadioEffectChannels[effectParts[0]] = effectParts[1];
                break;
            case "temporary-menu":
                MenuKey = "temporary"; MenuAt = new(h.Bounds.X, h.Bounds.Bottom);
                // 支持任意可进入且有发射权限的语音频道（未加入的频道按住时临时加入，松开自动退出）。
                var live = Live;
                foreach (string ch in (live != null
                    ? live.Channels.Where(c => c.Kind == "voice" && c.CanEnter && c.CanTransmit).Select(c => c.Id)
                    : new[] { "公共频道", "指挥频道", "后勤频道", "保障频道", "医疗频道" }).Where(ch => !TemporaryChannels.Contains(ch))) MenuItems.Add((ChannelName(ch), "add-temporary", ch, true)); break;
            case "add-temporary": TemporaryChannels.Add(value); TemporaryScroll = Math.Max(0, TemporaryChannels.Count - 2); break;
            case "delete-temporary": TemporaryChannels.Remove(value); TemporaryScroll = Math.Min(TemporaryScroll, Math.Max(0, TemporaryChannels.Count - 2)); break;
            case "temporary-scroll": TemporaryScroll = Math.Clamp(TemporaryScroll + int.Parse(value), 0, Math.Max(0, TemporaryChannels.Count - 2)); break;
            case "track": SelectedTrack = value; break;
            case "modal": Open(value); break;
            case "close": CloseModal(); break;
            case "connect": Modals.Clear(); Page = "lobby"; break;
            case "test": ErrorText = "连接测试失败：示例服务器不可用。"; break;
            case "reconnect": CloseModal(); break;
            case "logout": Modals.Clear(); OpenMic = false; Talking = false; Open("login"); break;
            case "join-tx": if (Selected != "全体广播" && !BroadcastBusy) { JoinedChannels.Add(Selected); Target = Selected; } break;
            case "join-listen": if (BroadcastBusy && Selected != "全体广播") break; JoinedChannels.Add(Selected); if (Target == Selected) { Target = ""; OpenMic = false; Talking = false; } break;
            case "leave": JoinedChannels.Remove(Selected); if (Target == Selected) { Target = ""; OpenMic = false; Talking = false; } break;
            case "switch-channel":
                string[] channels = ChannelNames.Where(ch => ch != "全体广播" && JoinedChannels.Contains(ch)).ToArray();
                if (channels.Length > 0) { int i = Array.IndexOf(channels, Target); Target = channels[(i + (value == "next" ? 1 : channels.Length - 1) + channels.Length) % channels.Length]; } break;
            case "ptt": Talking = !Emergency && Target.Length > 0; break;
            case "open-mic":
                if (OpenMic)
                {
                    OpenMic = false;
                    Talking = false;
                }
                else if (HasTxTarget)
                {
                    if (Emergency) Emergency = false;
                    OpenMic = true;
                    Talking = true;
                }
                break;
            case "emergency":
                Emergency = !Emergency;
                if (Emergency) OpenMic = false;
                Talking = false;
                break;
            case "toggle":
                // 输入来源可组合：扳机/握持/摇杆各自独立勾选，
                // Match 要求所有已选的来源同时按下 —— 这就是组合键能力
                // （例如「扳机+握持」才触发，防误触）。不要改成互斥。
                Switches[value] = !Switches.GetValueOrDefault(value);
                break;
            case "hand":
                string mapping = value[..value.LastIndexOf(':')];
                Switches[mapping + ":left"] = value.EndsWith(":left");
                Switches[mapping + ":right"] = value.EndsWith(":right");
                break;
            case "radio": var pair = value.Split('|'); Choices[pair[0]] = pair[1]; break;
            case "dropdown": OpenDropdown(value, h.Bounds); break;
            case "choose":
                var choice = value.Split('|', 2);
                if (choice.Length == 2)
                {
                    if (choice[0] == "temp-add-channel") TempAddChannelId = choice[1];
                    else Choices[choice[0]] = choice[1];
                }
                CloseMenu(); break;
            case "punish": Punishment = value; Open("confirm"); break;
            case "move":
                CloseMenu(); MenuKey = "move"; MenuAt = new PointF(h.Bounds.X, h.Bounds.Y);
                foreach (var channel in new[] { "全体广播", "公共频道", "指挥频道" }) MenuItems.Add((channel, "menu-action", channel, true)); break;
            case "menu-action": CloseMenu(); break;
            case "new-channel": EditRoleScroll = 0; EditRolesScrollPx = 0f; EditBcastsScrollPx = 0f; Fields["capacity"] = "80"; EditingChannel = ""; Fields["channel-name"] = ""; Fields["description"] = "";                Choices["kind"] = "voice"; EditRoles.Clear(); EditBindings.Clear(); BindPanel = ""; Open("edit"); break;
            case "edit-channel":
                if (value.Length > 0) AdminChannel = value;
                EditRoleScroll = 0; EditRolesScrollPx = 0f; EditBcastsScrollPx = 0f;
                var channelDraft = Live?.Channels.FirstOrDefault(c => c.Id == AdminChannel);
                if (Live != null && channelDraft == null) break;
                EditingChannel = AdminChannel; Fields["channel-name"] = ChannelName(AdminChannel);
                if (Live != null) Fields["description"] = channelDraft?.Description ?? "";
                Fields["capacity"] = (channelDraft?.SoftLimit ?? 80).ToString(CultureInfo.InvariantCulture);
                Choices["kind"] = channelDraft?.Kind ?? (AdminChannel == "全体广播" ? "broadcast" : "voice"); EditRoles.Clear(); EditRoles.UnionWith(ChannelRoles.GetValueOrDefault(AdminChannel) ?? new HashSet<string>());
                EditBindings.Clear(); if (channelDraft != null) EditBindings.UnionWith(channelDraft.Bindings); BindPanel = ""; Open("edit"); break;
            case "playback": Playback = value; break;
            case "broadcast-busy": BroadcastBusy = !BroadcastBusy; break;
            case "upload": Sliders["upload"] = 100; break;
            case "ovl-tab":
                if (value != "debug" || Admin) OverlayTab = value;
                break;
            case "ovl-wrist-hand":
                OverlayWristHandLabel = OverlayWristHandLabel switch { "auto" => "左手", "左手" => "右手", _ => "auto" };
                break;
            case "ovl-wrist-side":
                OverlayWristSideLabel = OverlayWristSideLabel == "手背" ? "内侧" : "手背";
                break;
            case "ovl-wrist-always": OverlayWristAlwaysShow = !OverlayWristAlwaysShow; break;
            case "ovl-hud-always": OverlayHudAlwaysShow = !OverlayHudAlwaysShow; break;
            case "ovl-avatar-layout":
                OverlayActiveAvatarLayout = value == "vertical" ? "vertical" : "horizontal";
                break;
            case "admin-feat-avatar":
                Features = Features with { AvatarEnabled = !Features.AvatarEnabled };
                break;
            case "admin-feat-stt":
                Features = Features with { SttEnabled = !Features.SttEnabled, SttActive = Features.SttReady && !Features.SttEnabled };
                break;
            case "admin-stt-ch-step":
                if (int.TryParse(value, out int chDelta))
                    Features = Features with { SttMaxChannel = Math.Clamp(Features.SttMaxChannel + chDelta, 1, 16) };
                break;
            case "admin-stt-gl-step":
                if (int.TryParse(value, out int glDelta))
                    Features = Features with { SttMaxGlobal = Math.Clamp(Features.SttMaxGlobal + glDelta, 1, 32) };
                break;
            case "upload-avatar":
            case "clear-avatar":
                break;
            case "ovl-auto-cal": OverlayAutoCalSeconds = OverlayAutoCalSeconds > 0 ? 0 : 5; OverlayAutoRayCalSeconds = 0; break;
            case "ovl-auto-ray-cal": OverlayAutoRayCalSeconds = OverlayAutoRayCalSeconds > 0 ? 0 : 5; OverlayAutoCalSeconds = 0; break;
            case "ovl-apply-rec":
            case "ovl-copy-debug":
            case "ovl-wrist-reset":
            case "ovl-reset-all":
                break;
        }
    }
    public void OpenDropdown(string key, RectangleF bounds)
    {
        CloseMenu(); MenuKey = key; MenuAt = new PointF(bounds.X, bounds.Bottom + 2);
        if (key == "language")
        {
            foreach (var (code, name) in LanguageOptions)
                MenuItems.Add((name, "choose", "language|" + code, true));
            return;
        }
        if (key == "temp-add-channel")
        {
            var voiceIds = Live != null
                ? Live.Channels.Where(c => c.Kind == "voice" && c.CanEnter && c.CanTransmit).Select(c => c.Id)
                : new[] { "公共频道", "指挥频道", "后勤频道", "保障频道", "医疗频道" };
            foreach (string id in voiceIds.Where(id => !TemporaryChannels.Contains(id)))
                MenuItems.Add((ChannelName(id), "choose", "temp-add-channel|" + id, true));
            return;
        }
        string[] options = DeviceOptions.GetValueOrDefault(key) ?? (key switch
        {
            "input" => ["系统默认麦克风", "头戴麦克风", "USB 麦克风"],
            "output" => ["系统默认扬声器", "头戴耳机", "USB 扬声器"],
            _ => []
        });
        foreach (string option in options) MenuItems.Add((option, "choose", key + "|" + option, true));
    }
    public void ContextMenu(Hit h, PointF at)
    {
        if (h.Action == "roster")
        {
            CloseMenu(); MenuAt = at; MenuKey = "roster";
            if (!SelectedUsers.Contains(h.Value)) SelectUser(h.Value);
            var row = Roster.FirstOrDefault(r => r.UserId == h.Value);
            Member = row?.Name ?? h.Label;
            if (Admin)
            {
                MenuItems.Add(("授予身份 ▸", "grant-menu", "", true));
                MenuItems.Add(("禁言", "mute-user", "", SelectedAllOnline));
                MenuItems.Add(("解除禁言", "unmute-user", "", SelectedAllOnline));
                MenuItems.Add(("移出服务器（24 小时）", "kick-user", "", SelectedAllOnline));
            }
            return;
        }
        if (h.Action is not ("member" or "channel")) return;
        CloseMenu(); MenuAt = at; MenuKey = h.Action;
        if (Live != null)
        {
            if (h.Action == "member")
            {
                int index = Members.FindIndex(m => m.Name == h.Value);
                if (!SelectedMembers.Contains(index)) SelectMember(h.Value);
                Member = h.Value;
                if (Admin) MenuItems.Add(("授予身份 ▸", "grant-menu", "", true));
                return;
            }
            Selected = h.Value;
            var channel = CurrentChannel;
            bool allowed = channel?.CanEnter == true;
            bool broadcast = channel?.Kind == "broadcast";
            bool exclusive = BroadcastBusy && !broadcast;
            string reason = !allowed ? " · 无权进入该频道" : exclusive ? " · 广播进行中，独占" : "";
            MenuItems.Add(("加入并发射" + reason, "join-tx", h.Value, allowed && !broadcast && !exclusive && !Listening));
            MenuItems.Add(("加入收听" + reason, "join-listen", h.Value, allowed && !exclusive && !Listening));
            MenuItems.Add(("退出" + (allowed ? "" : " · 无权进入该频道"), "leave", h.Value, allowed && Listening));
            if (Admin && channel != null)
            {
                MenuItems.Add(("上移", "channel-up", h.Value, true));
                MenuItems.Add(("下移", "channel-down", h.Value, true));
                MenuItems.Add(("编辑频道", "edit-channel", h.Value, true));
                MenuItems.Add(("删除频道", "delete-channel", h.Value, true));
            }
            AddPanMenu(h.Value);
            AdminChannel = h.Value;
            return;
        }
        if (h.Action == "member")
        {
            int index = Members.FindIndex(m => m.Name == h.Value);
            if (!SelectedMembers.Contains(index)) SelectMember(h.Value);
            Member = h.Value;
            if (Admin) MenuItems.Add(("授予身份 ▸", "grant-menu", "", true));
            MenuItems.AddRange(new[] { ("禁言", "menu-action", "mute", Admin), ("解除禁言", "menu-action", "unmute", Admin),
                ("移出服务器", "punish", "移出服务器", Admin), ("封禁 24 小时", "punish", "封禁 24 小时", Admin), ("强制移动到…", "move", "", Admin) });
        }
        else
        {
            Selected = h.Value;
            if (Selected == "全体广播") Page = "broadcast";
            MenuItems.AddRange(new[] { ("加入并发射", "join-tx", "", !Listening && Selected != "全体广播" && !BroadcastBusy), (BroadcastBusy && Selected != "全体广播" ? "加入收听 · 广播进行中，独占" : "加入收听", "join-listen", "", !Listening && (!BroadcastBusy || Selected == "全体广播")), ("退出", "leave", "", Listening), ("编辑频道", "edit-channel", "", Admin) });
            AddPanMenu(h.Value);
            AdminChannel = h.Value;
        }
    }
    public void Drag(Hit h, float x)
    {
        float ratio = Math.Clamp((x - h.Bounds.X - 5) / (h.Bounds.Width - 10), 0, 1);
        Sliders[h.Value] = h.Min + ratio * (h.Max - h.Min);
    }
    public string Number(string key) => key switch
    {
        "enter" or "exit" or "ovl-hud-width" or "ovl-hud-dist" or "ovl-hud-ox" or "ovl-hud-oy"
            or "ovl-wrist-width" or "ovl-wrist-ray" or "ovl-ray-oz" or "ovl-wrist-maxdist" or "ovl-wrist-ox" or "ovl-wrist-oy" or "ovl-wrist-oz"
            => Sliders[key].ToString("0.00", CultureInfo.InvariantCulture) + "m",
        "ovl-hud-curve" => Sliders[key].ToString("0.00", CultureInfo.InvariantCulture),
        "ovl-wrist-show" or "ovl-wrist-hide" or "ovl-ray-pitch" or "ovl-ray-yaw" => MathF.Round(Sliders[key]) + "°",
        "debounce" => MathF.Round(Sliders[key]) + "ms",
        "cache" => MathF.Round(Sliders[key]) + "MB",
        _ => MathF.Round(Sliders[key]) + "%"
    };
}
