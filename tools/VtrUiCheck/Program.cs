using System.Drawing;
using System.Drawing.Imaging;
using VTR.Services;
using VTR.UI;

int passed = 0;
int failed = 0;

void Check(bool cond, string msg)
{
    if (cond) passed++;
    else { failed++; Console.Error.WriteLine("FAIL: " + msg); }
}

using var pool = new VtrGdiPool();

List<Hit> RenderAndInspect(ShellState state, int pxW, int pxH, float scale, string tag, bool vrMode = false)
{
    using var bmp = new Bitmap(pxW, pxH, PixelFormat.Format32bppArgb);
    using var g = Graphics.FromImage(bmp);
    var draw = new VtrDraw(g, pool, new Size(pxW, pxH), scale, state, vrMode);
    VtrShellRenderer.Draw(draw);

    float logW = pxW / scale;
    float logH = pxH / scale;
    Check(draw.Hits.Count > 0, $"{tag}: emitted zero hits");

    foreach (var h in draw.Hits)
    {
        Check(h.Bounds.Width > 0 && h.Bounds.Height > 0,
            $"{tag}: hit '{h.Action}:{h.Value}' has non-positive size {h.Bounds}");
        // 允许滚动列表裁剪区边缘出现轻微裁剪，但命中中心必须在可视画布内
        float cx = h.Bounds.X + h.Bounds.Width * 0.5f;
        float cy = h.Bounds.Y + h.Bounds.Height * 0.5f;
        Check(cx >= -1f && cx <= logW + 1f && cy >= -1f && cy <= logH + 1f,
            $"{tag}: hit '{h.Action}:{h.Value}' center ({cx:0.1},{cy:0.1}) outside viewport ({logW:0.1}x{logH:0.1})");
    }

    return draw.Hits;
}

var viewports = new (string Name, int W, int H, float Scale)[]
{
    ("1680x1140@1.5", 1680, 1140, 1.5f),
    ("1120x760@1.0",  1120, 760,  1.0f),
    ("960x700@1.0",   960,  700,  1.0f),
};

// ── 1. 全页面 × 全视口覆盖 ────────────────────────────────────────────────────
string[] pages = ["lobby", "broadcast", "vr", "settings", "about", "roles"];
foreach (var vp in viewports)
{
    foreach (string page in pages)
    {
        var st = DemoState.Fixture(page);
        if (page == "vr")
        {
            foreach (string sub in new[] { "gesture", "overlay", "calib", "debug" })
            {
                st.VrSubTab = sub;
                var hits = RenderAndInspect(st, vp.W, vp.H, vp.Scale, $"{vp.Name}/vr/{sub}");
                Check(hits.Any(h => h.Action == "vr-subtab" && h.Value == sub),
                    $"{vp.Name}/vr/{sub}: missing active subtab hit");
            }
        }
        else
        {
            var hits = RenderAndInspect(st, vp.W, vp.H, vp.Scale, $"{vp.Name}/{page}");
            Check(hits.Any(h => h.Action == "page" && h.Value == "about"), $"{vp.Name}/{page}: missing topbar VTR about hit");
            Check(hits.Any(h => h.Action == "open-mic"), $"{vp.Name}/{page}: missing dock open-mic hit");
            Check(hits.Any(h => h.Action == "emergency"), $"{vp.Name}/{page}: missing dock emergency hit");
            var openMicHit = hits.First(h => h.Action == "open-mic");
            var emerHit = hits.First(h => h.Action == "emergency");
            Check(openMicHit.Bounds.Right <= emerHit.Bounds.Left - 2f,
                $"{vp.Name}/{page}: open-mic button overlaps emergency mute ({openMicHit.Bounds.Right:0.1} vs {emerHit.Bounds.Left:0.1})");
            Check(MathF.Abs(openMicHit.Bounds.Width - emerHit.Bounds.Width) < 0.5f && MathF.Abs(openMicHit.Bounds.Height - emerHit.Bounds.Height) < 0.5f,
                $"{vp.Name}/{page}: open-mic and emergency buttons must share the same size");
            Check(openMicHit.Label.Contains("(F11)") && emerHit.Label.Contains("(F12)"),
                $"{vp.Name}/{page}: open-mic and emergency buttons must both show hotkey suffix");
            Check(hits.Any(h => h.Action == "ptt"), $"{vp.Name}/{page}: missing dock ptt hit");
            Check(hits.Any(h => h.Action == "switch-channel" && h.Value == "prev"), $"{vp.Name}/{page}: missing prev channel hit");
            Check(hits.Any(h => h.Action == "switch-channel" && h.Value == "next"), $"{vp.Name}/{page}: missing next channel hit");
        }
    }
}

// ── 2. 全弹窗 × 全视口覆盖 ────────────────────────────────────────────────────
string[] modals = ["login", "callsign", "account", "edit", "channel-delete", "roles-delete", "confirm", "upload", "error", "disconnect"];
foreach (var vp in viewports)
{
    foreach (string modal in modals)
    {
        string baseFixture = modal switch
        {
            "login" or "account" or "disconnect" => modal,
            "edit" => "admin",
            _ => "lobby",
        };
        var st = DemoState.Fixture(baseFixture);
        if (st.Modal != modal)
        {
            st.Modals.Clear();
            st.Modals.Add(modal);
        }
        if (modal == "channel-delete") st.PendingDeleteChannel = "公共频道";
        if (modal == "roles-delete") st.PendingDeleteRole = "普通成员";
        if (modal == "confirm") { st.Member = "老猫"; st.Punishment = "移出服务器"; }
        if (modal == "error") st.ErrorText = "网络连接超时：示例服务器不可达。";

        var hits = RenderAndInspect(st, vp.W, vp.H, vp.Scale, $"{vp.Name}/modal:{modal}");
        // 模态弹窗必须清空底层命中区，严禁点击穿透到通讯台/底部总控条
        Check(!hits.Any(h => h.Action == "emergency" || h.Action == "ptt" || h.Action == "page"),
            $"{vp.Name}/modal:{modal}: modal leaked underlying shell hit!");
    }
}

// ── 3. 角色权限可见性矩阵（非管理员绝不能泄露任何管理入口）────────────────────
{
    var player = DemoState.Fixture("lobby");
    player.Admin = false;
    var lobbyHits = RenderAndInspect(player, 1680, 1140, 1.5f, "player/lobby");
    Check(!lobbyHits.Any(h => h.Action == "page" && h.Value == "roles"), "player/lobby: must NOT expose roles nav tab");
    Check(!lobbyHits.Any(h => h.Action == "new-channel"), "player/lobby: must NOT expose new-channel");
    Check(!lobbyHits.Any(h => h.Action == "toggle-channel-admin"), "player/lobby: must NOT expose inline channel admin");
    Check(!lobbyHits.Any(h => h.Action == "toggle-user-admin"), "player/lobby: must NOT expose inline roster user admin");

    player.Page = "vr";
    var vrHits = RenderAndInspect(player, 1680, 1140, 1.5f, "player/vr");
    Check(!vrHits.Any(h => h.Action == "vr-subtab" && h.Value == "debug"), "player/vr: must NOT expose pose debug subtab");

    player.Page = "broadcast";
    var bgmHits = RenderAndInspect(player, 1680, 1140, 1.5f, "player/broadcast");
    Check(!bgmHits.Any(h => h.Action == "delete-track-id"), "player/broadcast: must NOT expose delete-track-id");
    Check(!bgmHits.Any(h => h.Action == "open-upload"), "player/broadcast: must NOT expose open-upload");
}

// ── 4. 通讯台等宽对齐 + 统一用户多选/用户菜单（音量0-300% + 管理员）+ 双击直切 ──
{
    var st = DemoState.Fixture("lobby");
    st.Admin = true;
    st.JoinedChannels.Add("指挥频道");
    st.ChannelPans["指挥频道"] = "left";
    st.ExpandedAdminChannelId = "公共频道";
    st.AudioExpanded = true;

    var hits = RenderAndInspect(st, 1680, 1140, 1.5f, "admin/lobby-expanded");

    // 频道内成员与右侧名册均必须支持桌面标准选中（user-item）
    var userHits = hits.Where(h => h.Action == "user-item").ToList();
    Check(userHits.Count >= 10, $"lobby: expected >=10 clickable user-item hits across channels and roster, got {userHits.Count}");

    // TX/RX 发射状态槽必须等宽（104px）且 X 严格对齐
    var txHits = hits.Where(h =>
        (h.Action == "noop" && h.Label.Contains("发射"))
        || (h.Action == "activate-channel" && h.Label.Contains("发射"))).ToList();
    Check(txHits.Count >= 2, $"lobby: expected >=2 TX/RX status slot buttons, got {txHits.Count}");
    if (txHits.Count >= 2)
    {
        float refX = txHits[0].Bounds.X;
        float refW = txHits[0].Bounds.Width;
        Check(MathF.Abs(refW - 104f) <= 0.5f, $"lobby: TX slot width should be 104px, got {refW:0.1}");
        foreach (var th in txHits)
        {
            Check(MathF.Abs(th.Bounds.X - refX) <= 0.5f, $"lobby: TX slot X mismatch ({th.Bounds.X:0.1} vs {refX:0.1})");
            Check(MathF.Abs(th.Bounds.Width - refW) <= 0.5f, $"lobby: TX slot W mismatch ({th.Bounds.Width:0.1} vs {refW:0.1})");
        }
    }

    // L/C/R 声像按钮严格位于 TX 槽左侧且无重叠
    var panHits = hits.Where(h => h.Action == "channel-pan").ToList();
    Check(panHits.Count >= 6, $"lobby: expected >=6 channel-pan hits, got {panHits.Count}");
    if (txHits.Count > 0)
    {
        float txLeft = txHits[0].Bounds.X;
        foreach (var ph in panHits)
            Check(ph.Bounds.Right <= txLeft + 0.5f, $"lobby: pan button '{ph.Value}' overlaps TX slot ({ph.Bounds.Right:0.1} > {txLeft:0.1})");
    }

    // 语音频道卡必须注册双击激活（activate-channel）
    Check(hits.Any(h => h.Action == "select-channel" && h.DoubleClickAction == "activate-channel"),
        "lobby: voice channel card must bind DoubleClickAction=activate-channel");

    // 零右键内联频道管理
    Check(hits.Any(h => h.Action == "edit-channel" && h.Value == "公共频道"), "lobby: expanded channel admin missing edit-channel");
    Check(hits.Any(h => h.Action == "channel-up" && h.Value == "公共频道"), "lobby: expanded channel admin missing channel-up");
    Check(hits.Any(h => h.Action == "channel-down" && h.Value == "公共频道"), "lobby: expanded channel admin missing channel-down");
    Check(hits.Any(h => h.Action == "delete-channel" && h.Value == "公共频道"), "lobby: expanded channel admin missing delete-channel");
    Check(hits.Any(h => h.Action == "mic-test"), "lobby: expanded audio drawer missing mic-test");
    Check(hits.Any(h => h.Action == "slider" && h.Value == "global-volume"), "lobby: audio drawer missing global-volume slider");
    Check(hits.Any(h => h.Action == "slider" && h.Value == "mic-volume"), "lobby: audio drawer missing mic-volume slider");
    Check(hits.Any(h => h.Action == "dropdown" && h.Value == "input"), "lobby: expanded audio drawer missing input device dropdown");
    Check(hits.Any(h => h.Action == "dropdown" && h.Value == "output"), "lobby: expanded audio drawer missing output device dropdown");

    // 桌面端标准选择：左键单选不弹菜单、Ctrl 多选、右键展开菜单、Esc 取消选择（测试远端用户）
    var remoteUsers = userHits.Where(h => !st.IsSelfUser(h.Value)).ToList();
    var u1 = remoteUsers[0];
    var u2 = remoteUsers.First(h => h.Value != u1.Value);
    st.Activate(u1, shift: false, control: false);
    Check(st.SelectedUsers.Count == 1 && st.MenuKey == "", "desktop left-click: must single-select without popping menu");
    st.Activate(u2, shift: false, control: true);
    Check(st.SelectedUsers.Count == 2 && st.MenuKey == "", $"desktop Ctrl+click: expected 2 selected users without menu, got {st.SelectedUsers.Count}");
    // 模拟桌面右键展开批量菜单
    st.OpenUserMenu(new PointF(u2.Bounds.X, u2.Bounds.Bottom + 4f));
    Check(st.MenuKey == "user-menu" && st.SelectedUsers.Count == 2, "desktop right-click: must preserve multi-selection and open user-menu");

    var adminMenuHits = RenderAndInspect(st, 1680, 1140, 1.5f, "admin/user-menu");
    Check(adminMenuHits.Any(h => h.Action == "user-vol-slider"), "user-menu: missing 0-300% volume slider");
    Check(adminMenuHits.Any(h => h.Action == "set-user-vol" && h.Value == "0"), "user-menu: missing 0% mute preset");
    Check(adminMenuHits.Any(h => h.Action == "set-user-vol" && h.Value == "300"), "user-menu: missing 300% boost preset");
    Check(adminMenuHits.Any(h => h.Action == "grant-user"), "admin user-menu: missing grant-user role toggles");
    Check(adminMenuHits.Any(h => h.Action == "mute-user"), "admin user-menu: missing mute-user");
    Check(adminMenuHits.Any(h => h.Action == "unmute-user"), "admin user-menu: missing unmute-user");
    Check(adminMenuHits.Any(h => h.Action == "kick-user"), "admin user-menu: missing kick-user");

    // 批量调节音量至 0%（本地静音）与 250%，再恢复 100%
    st.SetSelectedUsersVolume(0);
    Check(st.UserVolume(u1.Value) == 0 && st.UserVolume(u2.Value) == 0, "user-vol: batch local mute (0%) failed");
    st.SetSelectedUsersVolume(250);
    Check(st.UserVolume(u1.Value) == 250 && st.UserVolume(u2.Value) == 250, "user-vol: batch boost (250%) failed");
    st.SetSelectedUsersVolume(100);
    Check(!st.UserVolumes.ContainsKey(u1.Value) && !st.UserVolumes.ContainsKey(u2.Value), "user-vol: 100% should clear override");

    // 点击自己打开用户菜单：音量滑条切换为「麦克风输出音量」(mic-vol-slider / set-mic-vol)
    var selfHit = userHits.First(h => st.IsSelfUser(h.Value));
    st.Activate(selfHit, shift: false, control: false);
    st.OpenUserMenu(new PointF(selfHit.Bounds.X, selfHit.Bounds.Bottom + 4f));
    var selfMenuHits = RenderAndInspect(st, 1680, 1140, 1.5f, "self/user-menu");
    Check(selfMenuHits.Any(h => h.Action == "mic-vol-slider"), "self user-menu: must expose mic-vol-slider instead of local receive slider");
    Check(!selfMenuHits.Any(h => h.Action == "user-vol-slider"), "self user-menu: must NOT expose user-vol-slider for self");
    Check(selfMenuHits.Any(h => h.Action == "set-mic-vol" && h.Value == "200"), "self user-menu: missing set-mic-vol presets");
    st.Activate(new Hit { Action = "set-mic-vol", Value = "180", Enabled = true });
    Check(st.MicVolume == 180, "self user-menu: set-mic-vol must update MicVolume");
    st.MicVolume = 100;

    // 切回远端单人验证普通玩家视角
    st.Activate(u1, shift: false, control: false);
    st.OpenUserMenu(new PointF(u1.Bounds.X, u1.Bounds.Bottom + 4f));

    // 普通玩家视角打开用户菜单：有 0-300% 音量调节，绝无任何管理按钮
    st.Admin = false;
    var playerMenuHits = RenderAndInspect(st, 1680, 1140, 1.5f, "player/user-menu");
    Check(playerMenuHits.Any(h => h.Action == "user-vol-slider"), "player user-menu: must expose volume slider");
    Check(!playerMenuHits.Any(h => h.Action is "grant-user" or "mute-user" or "unmute-user" or "kick-user"),
        "player user-menu: must NOT expose admin controls");

    // Esc 依次关闭菜单、清除选中
    st.Escape();
    Check(st.MenuKey == "", "Escape: must close user-menu first");
    st.Escape();
    Check(st.SelectedUsers.Count == 0, "Escape: must clear SelectedUsers");

    // VR 手背模式：单击用户（vr-user-item）直接单选并展开菜单
    var vrSt = DemoState.Fixture("lobby");
    vrSt.Admin = true;
    var vrHits = RenderAndInspect(vrSt, 1120, 760, 1.0f, "vr/user-tap", vrMode: true);
    var vrUser = vrHits.FirstOrDefault(h => h.Action == "vr-user-item");
    Check(vrUser != null, "vrMode: channel member pills must emit vr-user-item");
    if (vrUser != null)
    {
        vrSt.Activate(vrUser);
        Check(vrSt.SelectedUsers.Count == 1 && vrSt.MenuKey == "user-menu", "vrMode: single tap must select 1 user and open user-menu");
    }

    // 角色权限语义（授权 / -）与开发者信息校验
    Check(VTR.Localization.Loc.T("roles.allow") == "授权", "roles.allow must be '授权'");
    Check(VTR.Localization.Loc.T("roles.deny") == "-", "roles.deny must be '-'");
    Check(VtrAboutPage.DeveloperName == "多用途歼击坦克-炎黄", "about: DeveloperName mismatch");
    Check(VtrAboutPage.RepoUrl == "https://github.com/Diauo/vtr", "about: RepoUrl mismatch");

    // 编辑频道弹窗：超过 4 个角色时必须支持滚动并可授权末尾角色
    var many = DemoState.Fixture("admin");
    for (int i = 1; i <= 10; i++)
    {
        string rid = $"extra_role_{i}";
        many.RoleLabels[rid] = $"扩展角色{i}";
        many.RoleDescriptions[rid] = "";
        many.RoleAdmins[rid] = false;
        many.RoleChannels[rid] = [];
    }
    var editHitsTop = RenderAndInspect(many, 1680, 1140, 1.5f, "edit-modal/many-roles-top");
    Check(many.ScrollMax.GetValueOrDefault("edit-roles") > 0f, "edit-modal: >4 roles must produce scrollable edit-roles region");
    Check(editHitsTop.Any(h => h.Action == "scroll-bar" && h.Value == "edit-roles"), "edit-modal: missing edit-roles scrollbar");
    many.SetScrollPx("edit-roles", many.ScrollMax["edit-roles"]);
    var editHitsBot = RenderAndInspect(many, 1680, 1140, 1.5f, "edit-modal/many-roles-bottom");
    Check(editHitsBot.Any(h => h.Action == "bind-role" && h.Value == "extra_role_10"), "edit-modal: scrolling to bottom must expose last role 'extra_role_10'");
}

// ── 5. 底部总控条状态矩阵（SAFE_OFF / MUTE / TEMP / TX）──────────────────────
{
    var safe = DemoState.Fixture("lobby");
    safe.Target = "";
    safe.Emergency = false;
    var safeHits = RenderAndInspect(safe, 1120, 760, 1.0f, "dock/SAFE_OFF");
    var pttSafe = safeHits.First(h => h.Action == "ptt");
    Check(!pttSafe.Enabled, "dock/SAFE_OFF: PTT must be disabled when Target is empty");

    var muted = DemoState.Fixture("lobby");
    muted.Emergency = true;
    var muteHits = RenderAndInspect(muted, 1120, 760, 1.0f, "dock/MUTE");
    Check(!muteHits.First(h => h.Action == "ptt").Enabled, "dock/MUTE: PTT must be disabled during Emergency mute");

    var tx = DemoState.Fixture("lobby");
    tx.Emergency = false;
    tx.Talking = true;
    var txHits = RenderAndInspect(tx, 1120, 760, 1.0f, "dock/TX");
    Check(txHits.First(h => h.Action == "ptt").Enabled, "dock/TX: PTT must be enabled in active TX state");

    // 自由麦状态机边界：无发射频道阻止开启、开启/关闭切换、与紧急静音双向互斥、退出频道自动关闭
    var om = DemoState.Fixture("lobby");
    om.Target = "";
    om.BroadcastBusy = false;
    om.Activate(new Hit { Action = "open-mic", Enabled = true });
    Check(!om.OpenMic && !om.Talking, "open-mic: must NOT enable when no TX target is selected");

    om.Target = "公共频道";
    om.Activate(new Hit { Action = "open-mic", Enabled = true });
    Check(om.OpenMic && om.Talking && !om.Emergency, "open-mic: must enable and transmit when TX target exists");
    var omHits = RenderAndInspect(om, 1120, 760, 1.0f, "dock/OPEN_MIC");
    Check(omHits.Any(h => h.Action == "open-mic" && h.Label.Contains("自由麦")), "dock/OPEN_MIC: missing highlighted open-mic button");

    // 紧急静音必须立刻关闭自由麦
    om.Activate(new Hit { Action = "emergency", Enabled = true });
    Check(om.Emergency && !om.OpenMic && !om.Talking, "open-mic: emergency mute must immediately turn off open-mic");

    // 紧急静音期间点开启自由麦必须自动解除静音并进入自由麦，绝不出现互斥矛盾态
    om.Activate(new Hit { Action = "open-mic", Enabled = true });
    Check(!om.Emergency && om.OpenMic && om.Talking, "open-mic: enabling during emergency mute must clear mute cleanly");

    // 退出当前发射频道必须自动关闭自由麦
    om.Selected = "公共频道";
    om.Activate(new Hit { Action = "leave", Enabled = true });
    Check(!om.OpenMic && !om.Talking && om.Target == "", "open-mic: leaving TX channel must automatically turn off open-mic");
}

// ── 6. 权限管理 3 栏布局零右键验证 ───────────────────────────────────────────
{
    var roles = DemoState.Fixture("roles");
    roles.Admin = true;
    var rHits = RenderAndInspect(roles, 1680, 1140, 1.5f, "admin/roles");
    Check(rHits.Any(h => h.Action == "new-role"), "roles: missing new-role");
    Check(rHits.Any(h => h.Action == "save-role"), "roles: missing save-role");
    Check(rHits.Any(h => h.Action == "delete-role"), "roles: missing delete-role");
    Check(rHits.Any(h => h.Action == "remove-role-member-id"), "roles: missing inline remove-role-member-id");
    Check(rHits.Any(h => h.Action == "admin-feat-avatar"), "roles: missing server avatar feature toggle");
    Check(rHits.Any(h => h.Action == "admin-feat-stt"), "roles: missing server STT feature toggle");
    Check(rHits.Any(h => h.Action == "admin-stt-ch-step"), "roles: missing STT per-channel cap stepper");
    Check(rHits.Any(h => h.Action == "admin-stt-gl-step"), "roles: missing STT global cap stepper");
}

// ── 7. VR 手背投射适配器（IVrWristSurface + FNV-1a 去重 + 归一化射线映射）────
{
    var vrState = DemoState.Fixture("lobby");
    vrState.JoinedChannels.Add("指挥频道");
    vrState.ChannelPans["指挥频道"] = "left";
    vrState.RosterOpen = true;   // 桌面停靠开启
    vrState.VrRosterOpen = false; // 手背默认收起抽屉
    using var surface = new VtrWristSurface(vrState);
    IVrWristSurface iface = surface;

    Check(iface.Width == 1120 && iface.Height == 760, $"wrist: expected 1120x760, got {iface.Width}x{iface.Height}");

    bool changed1 = iface.CaptureRgba(force: false, out byte[] rgba1);
    Check(changed1, "wrist: first CaptureRgba must return true");
    Check(rgba1.Length == 1120 * 760 * 4, $"wrist: RGBA length mismatch ({rgba1.Length})");
    int nonZeroAlpha = 0;
    for (int i = 3; i < rgba1.Length; i += 400) if (rgba1[i] > 0) nonZeroAlpha++;
    Check(nonZeroAlpha > 1000, $"wrist: rendered RGBA appears blank (nonZeroAlpha samples={nonZeroAlpha})");

    // 无变化时第二帧 FNV-1a 去重必须返回 false
    bool changed2 = iface.CaptureRgba(force: false, out _);
    Check(!changed2, "wrist: second identical CaptureRgba must deduplicate (return false)");

    // VR 手背默认不应展开名册抽屉（不遮挡频道卡片）
    Check(!surface.LastHits.Any(h => h.Action == "roster-filter"), "wrist: roster drawer should default closed in vrMode");
    Check(surface.LastHits.Any(h => h.Action == "toggle-vr-roster"), "wrist: topbar must emit toggle-vr-roster in vrMode");

    // 归一化 UV → 像素坐标 → LastHits 精准回环命中测试
    string[] mustHitActions = ["emergency", "open-mic", "switch-channel", "page", "toggle-vr-roster", "channel-pan", "activate-channel"];
    foreach (string act in mustHitActions)
    {
        var target = surface.LastHits.FirstOrDefault(h => h.Action == act);
        Check(target != null, $"wrist: missing expected hit '{act}'");
        if (target == null) continue;
        float u = (target.Bounds.X + target.Bounds.Width * 0.5f) / surface.Width;
        float v = (target.Bounds.Y + target.Bounds.Height * 0.5f) / surface.Height;
        var ev = new VrWristPointerEvent(true, u, v, false, false, "right");
        var (px, py) = ev.ToPixel(surface.Width, surface.Height);
        var pt = new PointF(px, py);
        var matched = surface.LastHits.LastOrDefault(h => h.Bounds.Contains(pt));
        Check(matched != null && matched.Action == act,
            $"wrist: UV ({u:0.000},{v:0.000}) -> px ({pt.X:0.1},{pt.Y:0.1}) expected '{act}', got '{matched?.Action}'");
    }

    // 状态变化（展开手背名册抽屉）必须触发脏帧重绘
    vrState.VrRosterOpen = true;
    bool changed3 = iface.CaptureRgba(force: false, out _);
    Check(changed3, "wrist: CaptureRgba after VrRosterOpen=true must return true");
    Check(surface.LastHits.Any(h => h.Action == "roster-filter"), "wrist: VrRosterOpen=true should render roster drawer");
    Check(vrState.RosterOpen, "wrist: desktop RosterOpen must remain untouched");
}

// ── 8. InputMapping 同步重入防 StackOverflow 回归 + 手背/激光默认参数验证 ──
{
    long now = 1000;
    var mapping = new InputMapping(() => now)
    {
        Bindings =
        [
            new InputBinding { Func = "next", Hand = "left", Trigger = true },
            new InputBinding { Func = "temporary", Hand = "right", Grip = true, ChannelId = "temp-ch" },
        ]
    };

    var nearSwitch = new VrSnapshot(true, 0.12f, 0.50f, true, false, false, false, 1f, 0f, "OK");
    int switchCount = 0;
    mapping.Switch += _ =>
    {
        switchCount++;
        // 复现真实崩溃场景：Switch 触发 SessionController.Changed → OnUi → UpdatePtt → 同步重入 Mapping.Update(sameSnapshot)
        if (switchCount < 10) mapping.Update(nearSwitch);
    };

    mapping.Update(nearSwitch); // armStart
    now += 100;
    mapping.Update(nearSwitch); // 触发上升沿 + 同步重入
    Check(switchCount == 1, $"InputMapping.Switch re-entrancy must fire exactly once, got {switchCount}");

    var nearTemp = new VrSnapshot(true, 0.50f, 0.12f, false, false, false, true, 0f, 0f, "OK");
    int tempCount = 0;
    mapping.TemporaryChanged += _ =>
    {
        tempCount++;
        if (tempCount < 10) mapping.Update(nearTemp);
    };
    mapping.Update(nearTemp);
    now += 100;
    mapping.Update(nearTemp);
    Check(tempCount == 1, $"InputMapping.TemporaryChanged re-entrancy must fire exactly once, got {tempCount}");

    var def = new VTR.Config.VrOverlayConfig();
    Check(MathF.Abs(def.Hud.OffsetXM - (-0.15f)) < 1e-4f, "default Hud.OffsetXM");
    Check(MathF.Abs(def.Hud.OffsetYM - 0.0f) < 1e-4f, "default Hud.OffsetYM");
    Check(MathF.Abs(def.Hud.WidthM - 0.40f) < 1e-4f, "default Hud.WidthM");
    Check(MathF.Abs(def.Wrist.OffsetXM - (-0.027f)) < 1e-4f, "default Wrist.OffsetXM");
    Check(MathF.Abs(def.Wrist.OffsetYM - (-0.028f)) < 1e-4f, "default Wrist.OffsetYM");
    Check(MathF.Abs(def.Wrist.OffsetZM - 0.017f) < 1e-4f, "default Wrist.OffsetZM");
    Check(MathF.Abs(def.Wrist.WidthM - 0.35f) < 1e-4f, "default Wrist.WidthM");
    Check(MathF.Abs(def.Wrist.ShowAngleDeg - 40f) < 1e-4f, "default Wrist.ShowAngleDeg");
    Check(MathF.Abs(def.Wrist.HideAngleDeg - 55f) < 1e-4f, "default Wrist.HideAngleDeg");
    Check(MathF.Abs(def.Wrist.MaxDistanceM - 0.40f) < 1e-4f, "default Wrist.MaxDistanceM");
    Check(MathF.Abs(def.Wrist.RayPitchDeg - (-24.6f)) < 1e-4f, "default Wrist.RayPitchDeg");
    Check(MathF.Abs(def.Wrist.RayYawDeg - 4.7f) < 1e-4f, "default Wrist.RayYawDeg");
}

// ── 9. 无边框窗口按钮 / 图标资源 / 五态托盘优先级 / 多语言包 / 自动登录开关 ──
{
    // 桌面端主页面与登录弹窗均需存在 最小化/最大化/关闭 按钮
    var deskLobby = RenderAndInspect(DemoState.Fixture("lobby"), 1680, 1140, 1.5f, "frameless/lobby");
    Check(deskLobby.Any(h => h.Action == "win-min"), "desktop lobby: missing win-min");
    Check(deskLobby.Any(h => h.Action == "win-max"), "desktop lobby: missing win-max");
    Check(deskLobby.Any(h => h.Action == "win-close"), "desktop lobby: missing win-close");

    var deskLogin = RenderAndInspect(DemoState.Fixture("login"), 1680, 1140, 1.5f, "frameless/login");
    Check(deskLogin.Any(h => h.Action == "win-min"), "login modal: missing win-min");
    Check(deskLogin.Any(h => h.Action == "win-close"), "login modal: missing win-close");
    Check(deskLogin.Any(h => h.Action == "toggle" && h.Value == "remember"), "login modal: missing remember toggle");
    Check(deskLogin.Any(h => h.Action == "toggle" && h.Value == "auto"), "login modal: missing auto-login toggle");

    var settingsSt = DemoState.Fixture("settings");
    var deskSettings = RenderAndInspect(settingsSt, 1680, 1140, 1.5f, "frameless/settings");
    Check(deskSettings.Any(h => h.Action == "dropdown" && h.Value == "language"), "settings: missing language dropdown");
    Check(deskSettings.Any(h => h.Action == "toggle" && h.Value == "close-to-tray"), "settings: missing close-to-tray toggle");
    Check(deskSettings.Any(h => h.Action == "slider" && h.Value == "global-volume"), "settings: missing global-volume slider");
    Check(deskSettings.Any(h => h.Action == "slider" && h.Value == "mic-volume"), "settings: missing mic-volume slider");
    // 滚动到底部校验头像上传与 VR 本地三开关
    settingsSt.SetScrollPx("settings", settingsSt.ScrollMax.GetValueOrDefault("settings"));
    var deskSettingsBottom = RenderAndInspect(settingsSt, 1680, 1140, 1.5f, "frameless/settings-bottom");
    Check(deskSettingsBottom.Any(h => h.Action == "upload-avatar"), "settings: missing upload-avatar button");
    Check(deskSettingsBottom.Any(h => h.Action == "toggle" && h.Value == "ovl-hud-ambient"), "settings: missing HUD ambient toggle");
    Check(deskSettingsBottom.Any(h => h.Action == "toggle" && h.Value == "ovl-hud-avatars"), "settings: missing VR avatars toggle");
    Check(deskSettingsBottom.Any(h => h.Action == "toggle" && h.Value == "ovl-hud-subtitles"), "settings: missing VR subtitles toggle");

    // VR 覆层与 HUD 页：双模式开关 + 激活态头像排布切换
    var vrOvl = DemoState.Fixture("vr");
    vrOvl.VrSubTab = "overlay";
    var vrOvlHits = RenderAndInspect(vrOvl, 1680, 1140, 1.5f, "vr/overlay-dual-mode");
    Check(vrOvlHits.Any(h => h.Action == "toggle" && h.Value == "ovl-hud-ambient"), "vr/overlay: missing ovl-hud-ambient toggle");
    Check(vrOvlHits.Any(h => h.Action == "toggle" && h.Value == "ovl-hud-avatars"), "vr/overlay: missing ovl-hud-avatars toggle");
    Check(vrOvlHits.Any(h => h.Action == "toggle" && h.Value == "ovl-hud-subtitles"), "vr/overlay: missing ovl-hud-subtitles toggle");
    Check(vrOvlHits.Any(h => h.Action == "ovl-avatar-layout" && h.Value == "horizontal"), "vr/overlay: missing horizontal avatar layout");
    Check(vrOvlHits.Any(h => h.Action == "ovl-avatar-layout" && h.Value == "vertical"), "vr/overlay: missing vertical avatar layout");

    // 头像缩放至 128x128 + 首字母占位图 + 本地缓存落盘往返
    string avTmpDir = Path.Combine(Path.GetTempPath(), "vtr-avatar-test-" + Guid.NewGuid());
    try
    {
        using var srcBmp = new Bitmap(300, 200, PixelFormat.Format32bppArgb);
        using (var sg = Graphics.FromImage(srcBmp)) sg.Clear(Color.CornflowerBlue);
        using var ms = new MemoryStream();
        srcBmp.Save(ms, ImageFormat.Png);
        byte[] resized = AvatarCacheService.ResizeTo128Png(ms.ToArray());
        using var checkMs = new MemoryStream(resized);
        using var checkImg = Image.FromStream(checkMs);
        Check(checkImg.Width == 128 && checkImg.Height == 128, $"avatar: expected 128x128 resized PNG, got {checkImg.Width}x{checkImg.Height}");

        Check(AvatarCacheService.ExtractInitials("Kestrel-1") == "K1", "avatar: Latin initials mismatch");
        Check(AvatarCacheService.ExtractInitials("炎黄") == "炎", "avatar: CJK initials mismatch");

        using var avCache = new AvatarCacheService(avTmpDir);
        string h = AvatarCacheService.ComputeHash(resized);
        Check(avCache.Put(h, resized) && avCache.HasInMemory(h), "avatar: Put must populate memory cache");
        Check(File.Exists(Path.Combine(avTmpDir, h + ".png")), "avatar: Put must persist to disk cache");
    }
    finally
    {
        if (Directory.Exists(avTmpDir)) Directory.Delete(avTmpDir, recursive: true);
    }

    // VR 手势页：禁用右手手柄开关存在，开启后右手选择项置灰禁用
    var vrGesture = DemoState.Fixture("vr");
    vrGesture.VrSubTab = "gesture";
    var vrGestureHits = RenderAndInspect(vrGesture, 1680, 1140, 1.5f, "vr/gesture-right-toggle");
    Check(vrGestureHits.Any(h => h.Action == "toggle" && h.Value == "disable-right-hand"), "vr/gesture: missing disable-right-hand toggle");
    vrGesture.Switches["disable-right-hand"] = true;
    var vrGestureDisabledHits = RenderAndInspect(vrGesture, 1680, 1140, 1.5f, "vr/gesture-right-disabled");
    var rightHandHits = vrGestureDisabledHits.Where(h => h.Action == "hand" && h.Value.EndsWith(":right")).ToList();
    Check(rightHandHits.Count >= 3 && rightHandHits.All(h => !h.Enabled), "vr/gesture: disable-right-hand must disable all ':right' hand buttons");

    // VR 手背模式绝不能出现桌面窗口控制按钮
    var vrLobby = RenderAndInspect(DemoState.Fixture("lobby"), 1120, 760, 1.0f, "vr/no-win-controls", vrMode: true);
    Check(!vrLobby.Any(h => h.Action is "win-min" or "win-max" or "win-close"), "vrMode: must NOT emit desktop window controls");

    // 图标包全部内嵌资源可加载
    Check(VtrAssets.AppLogo != null, "VtrAssets.AppLogo failed to load");
    Check(VtrAssets.IconApp != null, "VtrAssets.IconApp failed to load");
    Check(VtrAssets.IconTx != null, "VtrAssets.IconTx failed to load");
    Check(VtrAssets.IconBroadcast != null, "VtrAssets.IconBroadcast failed to load");
    Check(VtrAssets.IconMute != null, "VtrAssets.IconMute failed to load");
    Check(VtrAssets.IconOffline != null, "VtrAssets.IconOffline failed to load");

    // 五态托盘优先级：Mute > Offline > Tx > Broadcast > Idle
    var app = new AppState();
    var ts = new ShellState();
    Check(VtrTrayIcon.ResolveState(ts, app) == TrayVisualState.Offline, "tray: disconnected should be Offline");
    ts.Emergency = true;
    Check(VtrTrayIcon.ResolveState(ts, app) == TrayVisualState.Mute, "tray: Emergency must override Offline");
    ts.Emergency = false;
    app.Session = new JoinResult("sid", "u1", "指挥官", [], "ws://127.0.0.1", 200);
    app.Connected = true;
    Check(VtrTrayIcon.ResolveState(ts, app) == TrayVisualState.Idle, "tray: connected idle should be Idle");
    ts.BroadcastBusy = true;
    Check(VtrTrayIcon.ResolveState(ts, app) == TrayVisualState.Broadcast, "tray: broadcast should be Broadcast");
    ts.Talking = true;
    Check(VtrTrayIcon.ResolveState(ts, app) == TrayVisualState.Tx, "tray: talking must override Broadcast");
    ts.PttSafeOff = true;
    Check(VtrTrayIcon.ResolveState(ts, app) == TrayVisualState.Mute, "tray: SAFE_OFF must override Tx");

    // 多语言包加载与简洁文案检查
    var langs = VTR.Localization.Loc.AvailableLanguages();
    Check(langs.Any(l => l.Code == "zh-CN"), "Loc: missing zh-CN language pack");
    Check(VTR.Localization.Loc.T("comms.bcast.enter") == "进入广播", "Loc: concise broadcast enter label");
    Check(VTR.Localization.Loc.T("__missing_key__") == "__missing_key__", "Loc: missing key fallback");
}

Console.WriteLine($"VtrUiCheck: {passed} passed, {failed} failed.");
return failed == 0 ? 0 : 1;
