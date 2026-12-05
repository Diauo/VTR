namespace VTR.UI;

public static class PrototypeScene
{
    static readonly string[] Channels = ["全体广播", "公共频道", "指挥频道"];
    public static void Draw(Scene c, ShellState s)
    {
        if (IsMockPage(s.Page)) { Mock(c, s); return; }
        Shell(c, s);
        float x = 296, y = 56, w = c.Width - 572;
        switch (s.Page)
        {
            case "broadcast": Broadcast(c, s, x, y, w); break;
            case "vr": Vr(c, s, x, y, w); break;
            case "admin" when s.Admin: Admin(c, s, x, y, w); break;
            case "roles" when s.Admin: Roles(c, s, 16, y, c.Width - 32); break;
            case "settings": Settings(c, s, x, y, w); break;
            default: if (s.Live == null) Lobby(c, s, x, y, w); else LobbyLive(c, s, x, y, w); break;
        }
        if (s.Modal.Length > 0 || s.Live?.Reconnecting == true) Modal(c, s);
        if (s.Live?.Reconnecting == true && s.BgmOffline) c.Label("离线继续播放", c.Width - 163, 6, 74, 28, 12, Scene.Danger);
        if (s.MenuKey.Length > 0 && s.Live?.Reconnecting != true) Menu(c, s);
        if (s.Toast.Length > 0 && DateTime.UtcNow < s.ToastUntil)
        {
            float width = Math.Min(520, c.Width - 40);
            c.Box((c.Width - width) / 2, c.Height - 68, width, 32, Scene.Background, Scene.Border);
            c.Label(s.Toast, (c.Width - width) / 2 + 12, c.Height - 68, width - 24, 32);
        }
    }
    static void Shell(Scene c, ShellState s)
    {
        c.Box(0, 0, c.Width, 40, Scene.Panel);
        // v1.5：广播页与频道管理不再占顶栏；广播只能从广播频道卡片进入。
        string[] pages = ["lobby", "vr", "settings", "roles"], names = ["大厅", "VR", "设置", "权限管理"];
        float tx = 8;
        for (int i = 0; i < pages.Length; i++)
        {
            if (pages[i] == "roles" && !s.Admin) continue;
            float width = pages[i] == "roles" ? 92 : 62;
            c.Button(names[i], tx, 5, width, "page", pages[i], 30, selected: s.Page == pages[i]); tx += width + 6;
        }
        c.Button((s.Live?.Session?.Callsign ?? s.Fields["callsign"]) + " · " + s.OwnRole, c.Width - 428, 5, 236, "modal", "login");
        if (s.Live == null) c.Dot(c.Width - 177, 20, s.SelfStatus == "发射中", s.SelfStatus != "已禁言");
        else c.Dot(c.Width - 177, 20, color: s.Live.Connected && !s.MediaReconnecting ? System.Drawing.Color.ForestGreen : Scene.Danger);
        c.Button(s.Live == null ? "已连接" : s.BgmOffline ? "" : s.Live.Reconnecting || s.MediaReconnecting ? "重连中" : s.Live.Connected ? "已连接" : "离线", c.Width - 165, 5, 76, "modal", "disconnect");
        if (s.Live != null && s.BgmOffline) c.Label("离线继续播放", c.Width - 163, 6, 74, 28, 12, Scene.Danger);
        else c.Label(s.Live == null ? "23ms" : "—", c.Width - 78, 6, 65, 28, 12);
        c.Line(0, 40, c.Width, 40);
        if (s.Page != "roles" || !s.Admin)
        {
            c.Line(280, 40, 280, c.Height - 28); c.Line(c.Width - 260, 40, c.Width - 260, c.Height - 28);
            if (s.Live != null && s.TreeMode) { LiveTree(c, s); LiveRoster(c, s); }
            else if (s.Live != null) LiveChannels(c, s);
            else
            {
                c.Label("广播频道", 16, 52, 180, 24, 12);
                c.Button("+", 244, 50, 24, "new-channel", "", 24, enabled: s.Admin);
                c.Label("语音频道", 16, 126, 180, 24, 12);
                c.Button("+", 244, 124, 24, "new-channel", "", 24, enabled: s.Admin);
                for (int i = 0; i < 3; i++)
                {
                    float yy = i == 0 ? 82 : 156 + (i - 1) * 36;
                    bool broadcast = i == 0;
                    var hit = c.Button("", 8, yy, 224, "channel", Channels[i], 32, active: broadcast); hit.Label = Channels[i];
                    var color = broadcast ? Scene.Background : Scene.Text;
                    c.Box(13, yy + 5, s.Selected == Channels[i] && !broadcast ? 4 : 2, 22, color);
                    if (broadcast) c.Box(18, yy + 5, 2, 22, color);
                    c.Label(Channels[i], 29, yy, 108, 32, color: color);
                    c.Label(s.ChannelCount(Channels[i]) + "人", 137, yy, 30, 32, 12, color);
                    c.Label(broadcast ? s.BroadcastBusy ? "[广播中]" : "[独占]" : s.Target == Channels[i] ? "[发]" : "", 168, yy, 62, 32, 12, color);
                }
            }
            if (!(s.Live != null && s.TreeMode))
            {
            c.Button("刷新", 16, c.Height - 74, 208, "click", "refresh");
            float rx = c.Width - 244;
            c.Label($"成员 ({s.Members.Count})", rx, 52, 228);
            c.Label("呼号 / 身份 · 频道 / 状态", rx, 82, 228, 24, 12);
            c.Label(s.SelectedMembers.Count > 0 ? $"已选 {s.SelectedMembers.Count} · Shift 连选 / Ctrl 点选" : "Shift 连选 / Ctrl 点选", rx, 106, 228, 24, 12);
            int visible = s.VisibleMemberRows(c.Height), maxScroll = s.MaxMemberScroll(c.Height);
            s.MemberScroll = Math.Clamp(s.MemberScroll, 0, maxScroll);
            for (int i = s.MemberScroll; i < Math.Min(s.Members.Count, s.MemberScroll + visible); i++)
            {
                float yy = 134 + (i - s.MemberScroll) * 32;
                bool selected = s.SelectedMembers.Contains(i);
                var hit = c.Button("", rx, yy, 228, "member", s.Members[i].Name, 32, active: selected); hit.Label = s.MemberLabel(s.Members[i].Name);
                var color = selected ? Scene.Background : Scene.Text;
                if (selected) c.Box(rx + 2, yy + 3, 3, 26, color);
                string status = s.MemberStatus(i);
                c.Circle(rx + 13, yy + 16, 4, s.Live != null && s.Members[i].Name == s.Live.Session?.Identity && s.Talking ? Scene.Accent : color);
                if (status == "发射中")
                {
                    float levelHeight = s.Live == null ? 6 : Math.Max(2, s.MemberLevels.GetValueOrDefault(s.Members[i].Name) * 20);
                    c.Box(rx + 10, yy + 19 - levelHeight, 6, levelHeight, s.Live == null ? color : Scene.Accent);
                }
                if (status is "已禁言" or "已静音") { c.Line(rx + 9, yy + 12, rx + 17, yy + 20, color); c.Line(rx + 9, yy + 20, rx + 17, yy + 12, color); }
                c.Label(s.MemberLabel(s.Members[i].Name), rx + 24, yy, 66, 16, 12, color);
                var roles = s.MemberRoles.GetValueOrDefault(s.Members[i].Name);
                string lastRole = s.LastGrantedRole.GetValueOrDefault(s.Members[i].Name, roles?.LastOrDefault() ?? "");
                if (roles?.Contains(lastRole) != true) lastRole = roles?.LastOrDefault() ?? "";
                string tag = roles?.Count > 0 ? "[" + s.RoleLabel(lastRole) + "]" + (roles.Count > 1 ? " +" + (roles.Count - 1) : "") : "无身份";
                c.Label(tag, rx + 94, yy, 132, 16, 12, roles?.Count > 0 || selected ? color : Scene.Muted);
                c.Label(s.MemberChannel(i), rx + 24, yy + 16, 118, 16, 12, color);
                c.Label(status, rx + 158, yy + 16, 68, 16, 12, color);
            }
            if (maxScroll > 0)
            {
                float trackHeight = visible * 32, thumbHeight = trackHeight * visible / s.Members.Count;
                c.Box(rx + 232, 134, 8, trackHeight, Scene.Panel, Scene.Border);
                c.Box(rx + 232, 134 + (trackHeight - thumbHeight) * s.MemberScroll / maxScroll, 8, thumbHeight, Scene.Text);
                c.Hits.Add(new Hit { Bounds = new(rx + 232, 134, 8, trackHeight), Action = "member-scroll", Label = "成员滚动", Max = maxScroll });
            }
            }
        }
        c.Box(0, c.Height - 28, c.Width, 28, Scene.Panel); c.Line(0, c.Height - 28, c.Width, c.Height - 28);
        float bw = c.Width;
        c.Label(s.Live == null ? "PTT：空格 " + (s.SelfStatus == "发射中" ? "↓ 发射中" : "↑ 待机") + (s.Emergency ? " · 静音" : "") : s.PttStatus, 10, c.Height - 28, bw * .22f - 10, 28, 12, s.Live != null && s.PttSafeOff ? Scene.Danger : Scene.Text);
        float mic = bw * .22f;
        c.Label("麦克风", mic, c.Height - 28, 44, 28, 12);
        for (int i = 0; i < 5; i++) c.Box(mic + 48 + i * 8, c.Height - 19, 5, 10, s.Live == null ? i < 3 ? Scene.Text : null : s.MicLevel is float level && i < level * 5 ? Scene.Text : null, Scene.Border);
        c.Label(s.Live == null ? "-18dB" : s.MicLevel is float peak ? (Math.Clamp(peak, 0, 1) * 60 - 60).ToString("0") + "dB" : "—", mic + 96, c.Height - 28, 64, 28, 12);
        c.Label(s.Live == null ? "BGM " + s.Playback + " 01:23/03:40" : s.BgmStatus, bw * .45f, c.Height - 28, bw * .27f, 28, 12);
        if (s.Live == null) c.Label("缓存 42/200MB", bw * .72f, c.Height - 28, bw * .16f, 28, 12);
        else
        {
            // Reuse the footer's existing readout slot; keep all scene geometry unchanged.
            c.Label(s.Emergency ? "恢复发射 (F12)" : "紧急静音 (F12)", bw * .72f, c.Height - 28, bw * .16f, 28, 12, Scene.Danger);
            c.Hits.Add(new Hit { Bounds = new(bw * .72f, c.Height - 28, bw * .16f, 28), Action = "emergency", Label = s.Emergency ? "恢复发射" : "紧急静音" });
        }
        c.Dot(bw * .89f, c.Height - 14, valid: s.Live == null || s.VrReady); c.Label(s.Live == null ? "SteamVR" : s.VrReady ? "SteamVR ✓" : "SteamVR —", bw * .89f + 10, c.Height - 28, bw * .11f - 12, 28, 12);
    }
    static void LiveChannels(Scene c, ShellState s)
    {
        var channels = s.Live!.Channels.OrderBy(ch => ch.Kind == "broadcast" ? 0 : 1).ToArray();
        int broadcasts = channels.Count(ch => ch.Kind == "broadcast");
        float voiceHeader = Math.Max(126, 82 + broadcasts * 36 + 8);
        float bottom = voiceHeader + 30 + (channels.Length - broadcasts) * 36;
        s.ChannelScroll = Math.Clamp(s.ChannelScroll, 0, Math.Max(0, (int)Math.Ceiling((bottom - (c.Height - 82)) / 36)));
        float offset = s.ChannelScroll * 36;
        c.Label("广播频道", 16, 52, 208, 24, 12);
        if (voiceHeader - offset >= 78) c.Label("语音频道", 16, voiceHeader - offset, 208, 24, 12);
        for (int i = 0; i < channels.Length; i++)
        {
            var ch = channels[i]; bool broadcast = ch.Kind == "broadcast";
            float yy = (broadcast ? 82 + i * 36 : voiceHeader + 30 + (i - broadcasts) * 36) - offset;
            if (yy < 78 || yy + 32 > c.Height - 82) continue;
            var hit = c.Button("", 8, yy, 224, "channel", ch.Id, 32, active: broadcast && ch.CanEnter); hit.Label = ch.Name;
            var color = !ch.CanEnter ? Scene.Muted : broadcast ? Scene.Background : Scene.Text;
            c.Box(13, yy + 5, s.Selected == ch.Id && !broadcast ? 4 : 2, 22, color);
            if (broadcast) c.Box(18, yy + 5, 2, 22, color);
            c.Label(ch.Name, 29, yy, 108, 32, color: color);
            c.Label(ch.Online + "人", 137, yy, 30, 32, 12, color);
            bool isPending = s.Live.PendingChannelId == ch.Id;
            string chStatus = !ch.CanEnter ? "[锁]"
                : isPending ? (s.Live.PendingOperation switch { "join" => "[加入中]", "leave" => "[退出中]", _ => "[切换中]" })
                : broadcast ? s.Live.Listening.Contains(ch.Id) ? "[广播中]" : "[独占]"
                : s.Live.TxChannelId == ch.Id ? (s.Live.TxMediaReady ? "[发]" : "[连接中]")
                : s.Live.Listening.Contains(ch.Id) ? "[听]" : "";
            c.Label(chStatus, 168, yy, 62, 32, 12, color);
        }
    }

    // ---------------- v1.5 实时三栏（左树 / 中卡片 / 右全体用户） ----------------
    // 只有真正进入频道的才算成员；通过绑定频道被动收听的人单列成「听 N」，不占席位、不出现在成员行。
    static List<(string Name, string Role, string Identity)> Audience(ShellState s, VTR.Services.ChannelRow ch)
    {
        var rows = new List<(string Name, string Role, string Identity)>();
        var seen = new HashSet<string>();
        foreach (var u in (s.Live?.Presence ?? []).Where(u => u.Online && u.Channels.Contains(ch.Id)))
        {
            if (!seen.Add(u.UserId)) continue;
            rows.Add((u.Name, u.Roles.Length > 0 ? u.Roles[0].Name : "无身份", u.Identities.FirstOrDefault() ?? ""));
        }
        return rows;
    }

    static int Listeners(ShellState s, VTR.Services.ChannelRow ch)
    {
        if (ch.Kind != "broadcast" || s.Live == null) return 0;
        var joined = s.Live.Presence.Where(u => u.Online && u.Channels.Contains(ch.Id)).Select(u => u.UserId).ToHashSet();
        return s.Live.Presence.Count(u => u.Online && !joined.Contains(u.UserId) && u.Channels.Any(cid =>
            s.Live.Channels.FirstOrDefault(x => x.Id == cid)?.Bindings.Contains(ch.Id) == true));
    }

    static void LiveTree(Scene c, ShellState s)
    {
        float top = 52, bottom = c.Height - 28;
        s.ChannelRects.Clear();
        var broadcasts = s.Live!.Channels.Where(ch => ch.Kind == "broadcast").ToArray();
        var voices = s.Live.Channels.Where(ch => ch.Kind != "broadcast").ToArray();
        float total = 30 + 30;
        foreach (var ch in broadcasts.Concat(voices))
            total += 36 + (s.CollapsedChannel(ch.Id) ? 0 : Audience(s, ch).Count * 26);
        int max = Math.Max(0, (int)Math.Ceiling((total - (bottom - top - 26)) / 24));
        s.ChannelScroll = Math.Clamp(s.ChannelScroll, 0, max);
        float y = top - s.ChannelScroll * 24;
        void Header(string title)
        {
            if (y + 24 >= 44 && y <= bottom)
            {
                c.Label(title, 16, y, 150, 24, 12);
                c.Button("+", 244, y - 2, 24, "new-channel", "", 24, enabled: s.Admin);
            }
            y += 30;
        }
        foreach (var group in broadcasts.Concat(voices).GroupBy(ch => ch.Kind == "broadcast"))
        {
            Header(group.Key ? "广播频道" : "语音频道");
            foreach (var ch in group)
            {
                var aud = Audience(s, ch);
                int listeners = Listeners(s, ch);
                bool selected = s.Selected == ch.Id;
                if (y + 32 >= 44 && y <= bottom)
                {
                    s.ChannelRects.Add((ch.Id, ch.Kind, y, y + 32));
                    var hit = c.Button("", 8, y, 264, "channel", ch.Id, 32, active: selected); hit.Label = ch.Name;
                    var color = !ch.CanEnter ? Scene.Muted : selected ? Scene.Background : Scene.Text;
                    c.Label(s.CollapsedChannel(ch.Id) ? "▸" : "▾", 14, y, 14, 32, 12, color);
                    c.Label(ch.Name, 30, y, 132, 32, 14, color);
                    c.Label(aud.Count + " 人", 148, y, 34, 32, 12, color);
                    bool isPending = s.Live.PendingChannelId == ch.Id;
                    string status = !ch.CanEnter ? "锁"
                        : isPending ? (s.Live.PendingOperation switch { "join" => "加入中", "leave" => "退出中", _ => "切换中" })
                        : ch.Kind == "broadcast" ? (s.Live.Listening.Contains(ch.Id) ? "广播中" : "独占")
                        : s.Live.TxChannelId == ch.Id ? (s.Live.TxMediaReady ? "发" : "连接中")
                        : s.Live.Listening.Contains(ch.Id) ? "听" : "";
                    if (status.Length > 0) c.Label(status, 184, y, 46, 32, 12, color);
                    if (listeners > 0) c.Label("听 " + listeners, 232, y, 36, 32, 12, Scene.Muted);
                }
                y += 36;
                if (s.CollapsedChannel(ch.Id)) continue;
                foreach (var member in aud)
                {
                    if (y + 26 >= 44 && y <= bottom)
                    {
                        bool self = s.Live.Session is { } me && me.Identity == member.Identity;
                        float level = s.MemberLevels.GetValueOrDefault(member.Identity);
                        c.Dot(34, y + 13, level > .01f || self && s.Talking, true, self && s.Emergency ? Scene.Danger : Scene.Muted);
                        c.Label(member.Name, 44, y, 84, 24, 12, Scene.Secondary);
                        c.Label("[" + member.Role + "]", 128, y, 102, 24, 12, Scene.Muted);
                    }
                    y += 26;
                }
            }
            y += 8;
        }
        if (max > 0)
        {
            float track = bottom - top - 26, thumb = Math.Max(24, track * (bottom - top - 26) / total);
            c.Box(270, top, 8, track, Scene.Panel, Scene.Border);
            c.Box(270, top + (track - thumb) * s.ChannelScroll / max, 8, thumb, Scene.Text, null);
        }
        if (s.ChannelDragging)
        {
            var rects = s.ChannelRects.Where(r => r.Kind == s.DragKind).ToArray();
            if (rects.Length > 0)
            {
                float line = s.DragIndex <= 0 ? rects[0].Top
                    : s.DragIndex >= rects.Length ? rects[^1].Bottom
                    : rects[s.DragIndex].Top;
                c.Box(12, line - 1, 252, 2, Scene.Text, null);
            }
        }
        c.Label("听 N = 通过绑定频道收听，不算加入该频道", 16, c.Height - 96, 260, 18, 12, Scene.Muted);
        c.Button("刷新", 16, c.Height - 70, 248, "click", "refresh");
    }

    static void LiveRoster(Scene c, ShellState s)
    {
        float rx = c.Width - 252;
        int online = s.Roster.Count(r => r.Online);
        c.Label($"用户 ({s.Roster.Count})", rx, 52, 228, 24);
        c.Label($"在线 {online} · 离线 {s.Roster.Count - online}" + (s.SelectedUsers.Count > 1 ? $" · 已选 {s.SelectedUsers.Count}" : ""),
            rx, 78, 228, 20, 12, Scene.Muted);
        int visible = Math.Max(1, (int)((c.Height - 28 - 108) / 40));
        int max = Math.Max(0, s.Roster.Count - visible);
        s.RosterScroll = Math.Clamp(s.RosterScroll, 0, max);
        for (int i = s.RosterScroll; i < Math.Min(s.Roster.Count, s.RosterScroll + visible); i++)
        {
            var u = s.Roster[i]; float yy = 106 + (i - s.RosterScroll) * 40;
            bool picked = s.SelectedUsers.Contains(u.UserId);
            if (picked) c.Box(rx, yy, 228, 40, Scene.Panel, null);
            // 离线也可选：授予身份不需要在线；禁言/踢出由菜单按在线状态置灰。
            c.Hits.Add(new Hit { Bounds = new(rx, yy, 228, 40), Action = "roster", Value = u.UserId, Label = u.Name, Enabled = true });
            c.Dot(rx + 8, yy + 12, u.Online, true, u.Online ? Scene.Text : Scene.Muted);
            c.Label(u.Name, rx + 20, yy, 112, 20, 14, u.Online ? Scene.Text : Scene.Secondary);
            c.Label(u.RoleTag, rx + 134, yy, 94, 20, 12, Scene.Muted);
            c.Label(u.Line, rx + 20, yy + 18, 208, 20, 12, u.Online ? Scene.Secondary : Scene.Muted);
        }
        if (max > 0)
        {
            float track = visible * 40, thumb = track * visible / s.Roster.Count;
            c.Box(rx + 232, 106, 8, track, Scene.Panel, Scene.Border);
            c.Box(rx + 232, 106 + (track - thumb) * s.RosterScroll / max, 8, thumb, Scene.Text, null);
            c.Hits.Add(new Hit { Bounds = new(rx + 232, 106, 8, track), Action = "roster-scroll", Label = "用户滚动", Max = max });
        }
    }

    static void MiniPlayer(Scene c, ShellState s, float x, float y, float w)
    {
        c.Label(s.BgmTrackName, x + 16, y, w - 220, 24);
        c.Label(s.BgmClock, x + w - 200, y, 184, 24, 12, Scene.Muted);
        c.Box(x + 16, y + 28, w - 32, 4, Scene.Border, null);
        c.Box(x + 16, y + 28, (w - 32) * s.BgmProgress, 4, Scene.Text, null);
        c.Box(x + 16 + (w - 32) * s.BgmProgress - 4, y + 23, 8, 14, Scene.Text, null);
        c.Hits.Add(new Hit { Bounds = new(x + 16, y + 18, w - 32, 24), Action = "bgm-seek", Label = "播放进度", Min = 0, Max = s.BgmDurationMs });
        c.Button("上一首", x + 16, y + 42, 84, "click", "previous-track", 32, enabled: s.CanControlBgm);
        c.Button(s.BgmPlaying ? "暂停" : "播放", x + 108, y + 42, 68, "bgm", s.BgmPlaying ? "pause" : "play", 32, enabled: s.CanControlBgm);
        c.Button("下一首", x + 184, y + 42, 84, "click", "next-track", 32, enabled: s.CanControlBgm);
        c.Button("打开广播页", x + 16, y + 80, 140, "page", "broadcast", 32);
        c.Button("退出", x + 164, y + 80, 84, "broadcast-busy", "", 32, danger: true, enabled: s.Live!.Connected && !s.Live.Busy);
        c.Label("双击频道进入 · 播放列表在广播页", x + 16, y + 118, w - 32, 18, 12, Scene.Muted);
    }

    static void LobbyLive(Scene c, ShellState s, float x, float y, float w)
    {
        bool broadcast = s.IsBroadcast, entered = s.Listening;
        var ch = s.CurrentChannel;
        float h1 = broadcast ? (entered ? 250 : 176) : 168;
        c.Box(x, y, w, h1, null, Scene.Border);
        c.Label(s.ChannelName(s.Selected), x + 16, y + 10, w - 200, 28, 20);
        string meta = (ch?.Kind ?? "voice") + " · " + (ch?.Access ?? "public") + " · " + s.Occupancy + " / " + (ch?.SoftLimit ?? s.SoftCapacity);
        c.Label(meta, x + 16, y + 40, w - 32, 18, 12, Scene.Muted);
        c.Label("描述：" + (ch?.Description ?? "—"), x + 16, y + 60, w - 32, 18, 12, Scene.Secondary);
        if (!broadcast)
        {
            float bw = (w - 48) / 3;
            bool pendingThis = s.Live!.PendingChannelId == s.Selected;
            string txLabel = pendingThis && s.Live.PendingOperation == "select" ? "切换中…"
                : s.Transmitting && !s.Live.TxMediaReady ? "连接中…" : "加入并发射";
            string joinLabel = pendingThis && s.Live.PendingOperation == "join" ? "加入中…" : "加入收听";
            string leaveLabel = pendingThis && s.Live.PendingOperation == "leave" ? "退出中…" : "退出";
            c.Button(txLabel, x + 16, y + h1 - 46, bw, "join-tx", "", 32,
                enabled: s.CanSelect && !s.Transmitting && s.Live.Connected && !s.Live.Busy && !(pendingThis && s.Live.PendingOperation == "select"), active: s.Transmitting);
            c.Button(joinLabel, x + 24 + bw, y + h1 - 46, bw, "join-listen", "", 32,
                enabled: s.CanEnter && !s.Listening && s.Live.Connected && !s.Live.Busy && !(pendingThis && s.Live.PendingOperation == "join"), active: s.Listening && !s.Transmitting);
            c.Button(leaveLabel, x + 32 + bw * 2, y + h1 - 46, bw, "leave", "", 32,
                danger: true, enabled: s.Listening && s.Live.Connected && !s.Live.Busy && !(pendingThis && s.Live.PendingOperation == "leave"));
        }
        else if (!entered)
        {
            c.Label("双击左侧频道进入广播；进入后可控制播放列表", x + 16, y + 92, w - 32, 20, 12, Scene.Muted);
            c.Button("进入广播", x + 16, y + h1 - 46, 120, "broadcast-busy", "", 32,
                enabled: s.CanEnter && s.Live!.Connected && !s.Live.Busy);
            c.Button("打开广播页", x + 144, y + h1 - 46, 120, "page", "broadcast", 32, enabled: false);
        }
        else MiniPlayer(c, s, x, y + 88, w);
        float y2 = y + h1 + 12;
        c.Box(x, y2, w, 126, null, Scene.Border);
        c.Label("VR 状态", x + 16, y2 + 10, w - 32, 24);
        string vr = s.VrReady ? "SteamVR 已连接 · HMD 有效" : s.VrUnavailable ? "SteamVR 未运行" : "等待 SteamVR";
        string left = s.LeftDistance is float l ? l.ToString("0.00") + "m" : "—";
        string right = s.RightDistance is float r ? r.ToString("0.00") + "m" : "—";
        c.Label(vr + " · 左手 " + left + " · 右手 " + right, x + 16, y2 + 38, w - 32, 18, 12, Scene.Secondary);
        c.Label("按键（只读）：发射=" + Hand(s, "map:发射") + " · 前切=" + Hand(s, "map:向前循环切换") + " · 后切=" + Hand(s, "map:向后循环切换"),
            x + 16, y2 + 60, w - 32, 18, 12, Scene.Muted);
        c.Button("VR 设置", x + w - 116, y2 + 86, 100, "page", "vr", 30);
        float y3 = y2 + 126 + 12;
        c.Box(x, y3, w, c.Height - 28 - y3 - 8, null, Scene.Border);
        c.Label("音频", x + 16, y3 + 10, w - 32, 24);
        c.Label("输入设备", x + 16, y3 + 44, 64, 22, 12, Scene.Secondary); c.Dropdown("input", x + 92, y3 + 40, w - 108);
        c.Label("输出设备", x + 16, y3 + 82, 64, 22, 12, Scene.Secondary); c.Dropdown("output", x + 92, y3 + 78, w - 108);
        c.Button("测试音", x + 16, y3 + 122, 88, "click", "tone", 30);
        c.Button("按住测试麦克风", x + 112, y3 + 122, 128, "mic-test", "", 30, hold: true);
        c.Meter(x + 252, y3 + 133, Math.Max(24, w - 384), s.MicLevel ?? 0);
        c.Label("回放 · 监听", x + w - 124, y3 + 122, 108, 30, 12, Scene.Muted);
        c.Line(x + 16, y3 + 166, x + w - 16, y3 + 166);
        c.Button("完整设置", x + w - 116, y3 + 172, 100, "page", "settings", 30);
    }

    static string Hand(ShellState s, string key)
    {
        if (!s.MappingCanTrigger(key)) return "未绑定";
        return (s.Switches.GetValueOrDefault(key + ":left") ? "左手" : "右手")
            + (s.Switches.GetValueOrDefault(key + ":trigger") ? "扳机"
             : s.Switches.GetValueOrDefault(key + ":grip") ? "握持"
             : s.Switches.GetValueOrDefault(key + ":stick") ? "摇杆"
             : "");
    }

    static void Heading(Scene c, string title, float x, float y, float w)
    {
        c.Label(title, x, y, w, 30, 20); c.Line(x, y + 36, x + w, y + 36);
    }
    static void Lobby(Scene c, ShellState s, float x, float y, float w)
    {
        Heading(c, s.ChannelName(s.Selected), x, y, w);
        bool broadcast = s.IsBroadcast;
        c.Label("类型 " + (s.CurrentChannel?.Kind ?? (broadcast ? "broadcast" : "voice")) + "    访问 " + (s.CurrentChannel?.Access ?? (s.Selected == "指挥频道" ? "restricted" : "public")), x, y + 48, w, 28, 12);
        c.Label("描述：" + (s.Live == null ? broadcast ? "全体成员广播与背景音乐" : "任务协调与公共通话" : s.CurrentChannel?.Description ?? "—"), x, y + 86, w);
        c.Label($"软容量 {s.Occupancy} / {s.CurrentChannel?.SoftLimit ?? s.SoftCapacity}（超出仅提示，不阻止加入）", x, y + 120, w, color: s.Occupancy > s.SoftCapacity ? Scene.Danger : Scene.Text);
        c.Line(x, y + 162, x + w, y + 162);
        c.Label("我的关系", x, y + 178, w);
        c.Label("监听", x, y + 211, 36); c.Tick(x + 43, y + 216, s.Listening);
        c.Label("/", x + 75, y + 211, 16); c.Label("发射", x + 105, y + 211, 36); c.Tick(x + 148, y + 216, s.Transmitting);
        float part = (w - 16) / 3;
        c.Button("加入并发射", x, y + 250, part, "join-tx", enabled: s.Live == null ? !s.Listening && !broadcast && !s.BroadcastBusy : s.CanSelect && !s.Transmitting && s.Live.Connected && !s.Live.Busy, active: s.Transmitting);
        c.Button("加入收听", x + part + 8, y + 250, part, "join-listen", enabled: s.CanEnter && !s.Listening && (!s.BroadcastBusy || broadcast) && (s.Live == null || s.Live.Connected && !s.Live.Busy), active: s.Listening && !s.Transmitting);
        c.Button("退出", x + (part + 8) * 2, y + 250, part, "leave", enabled: s.Listening && (s.Live == null || s.Live.Connected && !s.Live.Busy));
        c.Line(x, y + 308, x + w, y + 308);
        c.Label("本机设备", x, y + 324, w, 30, 20);
        c.Label("输入设备", x, y + 372, 80, 30, 12); c.Dropdown("input", x + 90, y + 372, w - 90);
        c.Label("输出设备", x, y + 414, 80, 30, 12); c.Dropdown("output", x + 90, y + 414, w - 90);
        c.Button("测试音", x, y + 462, 92, "click", "tone"); c.Meter(x + 108, y + 473, w - 108, s.Live == null ? .6f : s.MicLevel ?? 0);
        c.Dot(x + 6, y + 528, valid: s.Live == null || s.VrReady); c.Label(s.Live == null ? "SteamVR 已连接" : s.VrStatus, x + 20, y + 514, w - 20, 28);
    }
    static void Broadcast(Scene c, ShellState s, float x, float y, float w)
    {
        if (s.Live != null) { LiveBroadcast(c, s, x, y, w); return; }
        Heading(c, "广播", x, y, w);
        c.Button(s.BroadcastBusy ? "停止广播" : "开始广播", x + w - 100, y, 100, "broadcast-busy");
        float left = w * .35f, right = x + left + 16, rw = w - left - 16;
        var broadcasters = Enumerable.Range(0, s.Members.Count).Where(i => s.MemberChannel(i).Split(" / ").Contains(s.Live == null ? "全体广播" : s.ChannelName(s.Selected))).ToArray();
        c.Label("主动成员 (" + broadcasters.Length + ")", x, y + 48, left);
        for (int row = 0; row < Math.Min(3, broadcasters.Length); row++)
        {
            int i = broadcasters[row]; string status = s.MemberStatus(i);
            c.Dot(x + 5, y + 96 + row * 34, status == "发射中", status != "已禁言");
            c.Label(s.MemberLabel(s.Members[i].Name), x + 20, y + 80 + row * 34, left - 20, 32);
        }
        c.Label("当前曲目", right, y + 48, rw, 24, 12);
        c.Label(s.Live == null ? "开场进行曲 03:40" : "—", right, y + 80, rw);
        c.Meter(right, y + 116, rw, s.Live == null ? .38f : 0); c.Label(s.Live == null ? s.Playback + " 01:23/03:40" : "—", right, y + 132, rw, 24, 12);
        string[] labels = ["播放", "暂停", "继续", "停止"], states = ["播放中", "已暂停", "播放中", "已停止"];
        float btn = (rw - 12) / 4;
        for (int i = 0; i < 4; i++) c.Button(labels[i], right + i * (btn + 4), y + 164, btn, "playback", states[i]);
        c.Button("上一首", right, y + 206, (rw - 8) / 2, "click", "previous-track"); c.Button("下一首", right + (rw + 8) / 2, y + 206, (rw - 8) / 2, "click", "next-track");
        c.Toggle("循环", "loop", right, y + 246, rw);
        c.Line(x, y + 284, x + w, y + 284);
        c.Label("曲库", x, y + 294, w, 30, 20);
        float table = w - 80;
        c.Label("名称", x + 8, y + 334, table * .43f, 24, 12); c.Label("时长", x + table * .43f, y + 334, table * .18f, 24, 12);
        c.Label("大小", x + table * .61f, y + 334, table * .18f, 24, 12); c.Label("缓存状态", x + table * .79f, y + 334, table * .21f, 24, 12);
        string[] tracks = s.Live == null ? ["开场进行曲", "集结信号", "待命音乐"] : [];
        for (int i = 0; i < tracks.Length; i++)
        {
            float yy = y + 362 + i * 34;
            var hit = c.Button("", x, yy, table, "track", tracks[i], 32, selected: s.SelectedTrack == tracks[i]); hit.Label = tracks[i];
            c.Label(tracks[i], x + 8, yy, table * .43f - 8, 32, 12); c.Label(i == 0 ? "03:40" : "02:10", x + table * .43f, yy, table * .18f, 32, 12);
            c.Label(i == 0 ? "8.4MB" : "4.2MB", x + table * .61f, yy, table * .18f, 32, 12); c.Label(i == 2 ? "未缓存" : "已缓存", x + table * .79f, yy, table * .21f, 32, 12);
        }
        c.Button("上传", x + w - 72, y + 362, 72, "modal", "upload"); c.Button("删除", x + w - 72, y + 404, 72, "click", "delete-track");
        c.Slider("音量", "volume", x, y + 486, w, 0, 100);
        c.Label(s.Live == null ? "缓存占用 42/200MB" : "缓存占用 —", x, y + 532, w - 142, 30, 12); c.Button("清理未使用", x + w - 136, y + 532, 136, "click", "clear-unused");
    }
    static void LiveBroadcast(Scene c, ShellState s, float x, float y, float w)
    {
        Heading(c, "广播", x, y, w);
        c.Button(s.Listening ? "停止广播" : "开始广播", x + w - 100, y, 100, "broadcast-busy",
            enabled: s.IsBroadcast && s.CanEnter && s.Live!.Connected && !s.Live.Busy);
        float left = w * .35f, right = x + left + 16, rw = w - left - 16;
        var members = s.Live!.Members.Where(m => m.Online && m.ChannelId == s.Selected).DistinctBy(m => m.Identity).ToArray();
        c.Label("主动成员 (" + members.Length + ")", x, y + 48, left);
        for (int i = 0; i < Math.Min(3, members.Length); i++)
        {
            c.Dot(x + 5, y + 96 + i * 34, s.MemberLevels.GetValueOrDefault(members[i].Identity) > .01f);
            c.Label(members[i].Name, x + 20, y + 80 + i * 34, left - 20, 32);
        }
        c.Label("当前曲目 · revision " + s.BgmRevision, right, y + 48, rw, 24, 12);
        c.Label(s.BgmTrackName, right, y + 80, rw);
        c.Label("播放者 " + s.BgmBy, right, y + 104, rw, 12, 12);
        c.Meter(right, y + 116, rw, s.BgmProgress);
        c.Label(s.BgmStatus, right, y + 132, rw, 24, 12);
        if (s.BgmControlsVisible)
        {
            string[] labels = ["播放", "暂停", "继续", "停止"], actions = ["play", "pause", "resume", "stop"];
            float btn = (rw - 12) / 4;
            for (int i = 0; i < 4; i++) c.Button(labels[i], right + i * (btn + 4), y + 164, btn, "bgm", actions[i], enabled: s.CanControlBgm);
            c.Button("上一首", right, y + 206, (rw - 8) / 2, "click", "previous-track", enabled: s.CanControlBgm && s.BgmTracks.Count > 0);
            c.Button("下一首", right + (rw + 8) / 2, y + 206, (rw - 8) / 2, "click", "next-track", enabled: s.CanControlBgm && s.BgmTracks.Count > 0);
            c.Toggle("循环", "loop", right, y + 246, rw / 2, enabled: s.CanControlBgm);
        }
        else c.Label("需先进入广播频道", right, y + 164, rw, 30, 12);
        c.Toggle("本地收听", "bgm-local", right + rw / 2, y + 246, rw / 2);
        c.Line(x, y + 284, x + w, y + 284);
        c.Label(s.BgmUploading ? $"曲库 · 上传 {s.BgmUploadPercent}%" : "曲库", x, y + 294, w, 30, 20);
        float table = w - 80;
        c.Label("名称", x + 8, y + 334, table * .43f, 24, 12); c.Label("时长", x + table * .43f, y + 334, table * .18f, 24, 12);
        c.Label("大小", x + table * .61f, y + 334, table * .18f, 24, 12); c.Label("缓存状态", x + table * .79f, y + 334, table * .21f, 24, 12);
        s.BgmScroll = Math.Clamp(s.BgmScroll, 0, Math.Max(0, s.BgmTracks.Count - 3));
        if (s.BgmTracks.Count == 0) c.Label("曲库为空，管理员可上传音频文件", x, y + 362, table, 32, 12);
        for (int row = 0; row < Math.Min(3, s.BgmTracks.Count - s.BgmScroll); row++)
        {
            var track = s.BgmTracks[s.BgmScroll + row]; float yy = y + 362 + row * 34;
            var hit = c.Button("", x, yy, table, "track", track.Id, 32, selected: s.SelectedTrack == track.Id); hit.Label = track.Name;
            c.Label(track.Name, x + 8, yy, table * .43f - 8, 32, 12); c.Label(track.Duration, x + table * .43f, yy, table * .18f, 32, 12);
            c.Label(track.Size, x + table * .61f, yy, table * .18f, 32, 12); c.Label(track.Cached ? "已缓存" : "未缓存", x + table * .79f, yy, table * .21f, 32, 12);
        }
        if (s.Live.Session?.User?.IsAdmin == true)
        {
            c.Button("上传", x + w - 72, y + 362, 72, "modal", "upload", enabled: s.CanManageBgm);
            c.Button("删除", x + w - 72, y + 404, 72, "click", "delete-track", enabled: s.CanManageBgm && s.SelectedTrack.Length > 0);
        }
        c.Slider("音量", "volume", x, y + 486, w, 0, 100);
        c.Label(s.BgmCacheStatus, x, y + 532, w - 142, 30, 12);
        c.Button("清理未使用", x + w - 136, y + 532, 136, "click", "clear-unused");
    }
    static void Vr(Scene c, ShellState s, float x, float y, float w)
    {
        string vrTargetTitle = s.IsTempConnecting && s.TempTargetChannel.Length > 0
            ? "临时连接中：" + s.ChannelName(s.TempTargetChannel)
            : s.Live?.IsSwitchingTx == true && s.Live.PendingChannelId is string pendingTx
                ? "切换中：" + s.ChannelName(pendingTx)
                : s.Target.Length > 0
                    ? "发射目标：" + s.ChannelName(s.Target) + (s.Live != null && !s.Live.TxMediaReady ? "（连接中…）" : "")
                    : "无发射目标";
        c.Label(vrTargetTitle, x, y, w - 134, 30, 20);
        c.Button("覆层设置/校准", x + w - 128, y, 128, "modal", "vr-overlay", h: 30);
        c.Line(x, y + 36, x + w, y + 36);
        bool switching = s.Live == null ? s.Target != "全体广播" : !s.BroadcastBusy;
        c.Button("上一台", x, y + 48, 76, "switch-channel", "prev", enabled: switching);
        c.Button("下一台", x + 82, y + 48, 76, "switch-channel", "next", enabled: switching);
        c.Button("手动 PTT（按住）", x + 164, y + 48, w - 262, "ptt", enabled: !s.Emergency && s.Target.Length > 0, hold: true);
        c.Button("紧急静音", x + w - 92, y + 48, 92, "emergency", danger: true);
        float yy = y + 82;
        c.Box(x, yy, w, 82, null, Scene.Border);
        float cx = x + w * .5f, lx = x + w * .23f, rx = x + w * .77f;
        c.Line(cx, yy + 23, lx, yy + 59); c.Line(cx, yy + 23, rx, yy + 59);
        c.Circle(cx, yy + 20, 13); c.Circle(lx, yy + 60, 10); c.Circle(rx, yy + 60, 10);
        c.Label(s.Live == null ? "HMD 有效" : s.VrReady ? "HMD 有效" : "HMD 无效", cx + 20, yy + 4, 104, 24, 12);
        bool leftValid = s.Live == null || s.LeftDistance.HasValue;
        bool rightValid = s.Live != null && s.RightDistance.HasValue;
        c.Label(s.Live == null ? "左手 有效" : leftValid ? "左手 有效" : "左手 无效", lx - 44, yy + 64, 100, 18, 12, leftValid ? Scene.Text : Scene.Muted);
        c.Label(s.Live == null ? "右手 无效" : rightValid ? "右手 有效" : "右手 无效", rx - 20, yy + 64, 100, 18, 12, rightValid ? Scene.Text : Scene.Muted);
        c.Dot(lx - 56, yy + 73, leftValid, leftValid); c.Dot(rx - 32, yy + 73, rightValid, rightValid);
        c.Label(s.Live == null ? "0.18m" : s.LeftDistance is float left ? left.ToString("0.00") + "m" : "—", lx - 24, yy + 24, 72, 24, 12); c.Label(s.Live == null ? "0.34m" : s.RightDistance is float right ? right.ToString("0.00") + "m" : "—", rx - 24, yy + 24, 72, 24, 12);
        c.Label("每项功能只能绑定一只手；近距离为前提", x, y + 166, w, 18, 12);
        c.Label($"（进入 {s.Number("enter")} / 退出 {s.Number("exit")}）", x, y + 184, w, 18, 12);
        MappingHeader(c, x, y + 202, w, "功能");
        string[] functions = ["发射", "向前循环切换", "向后循环切换"];
        for (int i = 0; i < functions.Length; i++) MappingRow(c, s, x, y + 226 + i * 24, w, functions[i], "map:" + functions[i]);
        bool temporaryHover = s.Hover == "temporary-function";
        if (temporaryHover) c.Box(x, y + 298, w, 24, Scene.Text);
        c.Label("切换到临时频道", x + 4, y + 298, 132, 24, 12, temporaryHover ? Scene.Background : Scene.Text);
        c.Label("见下 · 按住临时切入并自动 PTT，松开恢复", x + 140, y + 298, w - 140, 24, 12, temporaryHover ? Scene.Background : Scene.Text);
        MappingHeader(c, x, y + 326, w, "临时频道");
        if (s.TemporaryChannels.Count > 2)
        {
            c.Button("↑", x + w - 62, y + 326, 28, "temporary-scroll", "-1", 24, s.TemporaryScroll > 0);
            c.Button("↓", x + w - 30, y + 326, 28, "temporary-scroll", "1", 24, s.TemporaryScroll < s.TemporaryChannels.Count - 2);
        }
        for (int i = s.TemporaryScroll; i < Math.Min(s.TemporaryChannels.Count, s.TemporaryScroll + 2); i++)
        {
            string channel = s.TemporaryChannels[i]; float row = y + 350 + (i - s.TemporaryScroll) * 28;
            MappingRow(c, s, x, row, w, s.ChannelName(channel), "temp:" + channel, true, channel);
        }
        c.Button("＋ 添加临时频道", x + w - 152, y + 406, 152, "temporary-menu", h: 24);
        c.Slider("进入距离", "enter", x, y + 432, w, .05f, .5f); c.Slider("退出距离", "exit", x, y + 462, w, .05f, .6f); c.Slider("去抖", "debounce", x, y + 492, w, 0, 300);
        c.Button("无线电音效: " + ShellState.EffectLabel(s.RadioEffect), x, y + 530, 192, "radio-effect", h: 28);
        c.Label(s.Live == null ? "当前识别：左手靠近 0.18m + 扳机" : s.VrDebug, x, y + 568, w, 18, 12);
        c.Label(s.Live == null ? "→ 发射（" + s.Target + "）" : s.VrDebugTarget, x, y + 588, w, 18, 12);
        if (s.VrUnavailable)
        {
            // 只盖灰字提示，不清空命中区域：其余配置仍可编辑。
            c.Box(x, y + 82, w, 82, System.Drawing.Color.FromArgb(230, 235, 235, 235));
            c.Label("SteamVR 未运行，VR 输入不可用", x, y + 82, w, 24, 12, Scene.Muted);
            c.Label(s.VrHint, x, y + 106, w, 22, 12, Scene.Muted);
            // 提权不匹配时给一个自己解决的入口：VTR 提权重启，绝不去动 SteamVR。
            // 点一下 = UAC 确认后以管理员重开 VTR；用户取消就什么也不发生。
            if (s.VrNeedsElevation)
                c.Button("以管理员重启 VTR", x + w * .5f - 90, y + 130, 180, "vr-elevate", h: 30);
        }
    }
    // 五列的共享几何：标题列 + 列区 + 右侧提示区三段分配。
    // 直接用 (w-292)/5 在 960 最小窗口下只剩 18px/列，圆点会挤成一团；
    // 窄窗口把标题列收到 96px，同时右侧固定留 150px 给「未选择手柄」/「删除」。
    // 列宽取 floor 且最后 -1px 留缝：相邻列边界若数学上相等，
    // RectangleF.IntersectsWith 会把「相切」判成相交。
    static float TitleW(float w) => w < 1100 ? 96 : 140;
    static float ColSpan(float w) => w - TitleW(w) - 150;
    static float ColW(float w) => (float)Math.Floor(ColSpan(w) / 5.0);
    static float ColX(float x, float w, int i) => x + TitleW(w) + i * ColW(w);

    static void MappingHeader(Scene c, float x, float y, float w, string title)
    {
        c.Label(title, x + 4, y, TitleW(w) - 4, 24, 12);
        for (int i = 0; i < 5; i++)
        {
            float cx0 = ColX(x, w, i), cw0 = ColW(w) - 1;
            c.Label(new[] { "左手", "右手", "扳机", "握持", "摇杆" }[i], cx0, y, cw0, 24, 12);
        }
    }
    static void MappingRow(Scene c, ShellState s, float x, float y, float w, string title, string key, bool temporary = false, string? channelId = null)
    {
        bool hover = s.Hover.StartsWith(key + ":") || s.Hover == key;
        if (hover) c.Box(x, y, w, temporary ? 28 : 24, Scene.Text);
        var color = hover ? Scene.Background : Scene.Text;
        bool configured = s.MappingCanTrigger(key);
        // 临时行右侧留给选音；未配置时保留频道名，悬停再说明缺少手柄。
        c.Label(temporary && !configured && hover ? "未选择手柄" : title, x + 4, y, TitleW(w) - 4, 24, 12, temporary && !configured ? Scene.Danger : color);
        string[] parts = ["left", "right", "trigger", "grip", "stick"];
        // 列区宽度已由 ColSpan 扣掉标题列与右侧 150px，
        // 所以「未选择手柄」固定在 w-150 不会再压到最后一列。
        for (int i = 0; i < 5; i++)
            c.Toggle("", key + ":" + parts[i], ColX(x, w, i), y, ColW(w) - 1, inverse: hover, h: 24, round: i < 2, action: i < 2 ? "hand" : "toggle", value: key + ":" + parts[i]);
        if (!configured) c.Label("未选择手柄", x + w - 150, y, 86, 24, 12, Scene.Danger);
        if (temporary)
        {
            var id = channelId ?? title;
            c.Button("删除", x + w - 60, y, 60, "delete-temporary", id, 26, active: hover);
        }
    }
    static void Admin(Scene c, ShellState s, float x, float y, float w)
    {
        Heading(c, "频道管理", x, y, w);
        float[] cols = [0, .28f, .49f, .70f, .84f];
        string[] titles = ["名称", "类型", "访问", "人数", "绑定数"];
        for (int i = 0; i < titles.Length; i++) c.Label(titles[i], x + cols[i] * w + 7, y + 46, (i == 4 ? .16f : cols[i + 1] - cols[i]) * w - 8, 24, 12);
        var adminChannels = s.Live?.Channels.Select(ch => ch.Id).ToArray() ?? Channels;
        int adminStart = s.Live == null ? 0 : Math.Clamp(s.AdminChannelScroll, 0, Math.Max(0, adminChannels.Length - 3));
        for (int i = adminStart; i < Math.Min(adminStart + 3, adminChannels.Length); i++)
        {
            float yy = y + 76 + (i - adminStart) * 32;
            var hit = c.Button("", x, yy, w, "admin-channel", adminChannels[i], 32, selected: s.AdminChannel == adminChannels[i]); hit.Label = s.ChannelName(adminChannels[i]);
            var ch = s.Live?.Channels.FirstOrDefault(ch => ch.Id == adminChannels[i]);
            string[] cells = [s.ChannelName(adminChannels[i]), ch?.Kind ?? (i == 0 ? "broadcast" : "voice"), ch?.Access ?? (i == 2 ? "restricted" : "public"), s.ChannelCount(s.ChannelName(adminChannels[i])).ToString(), s.Live == null ? i == 0 ? "0" : "1" : "—"];
            for (int j = 0; j < 5; j++) c.Label(cells[j], x + cols[j] * w + 7, yy, (j == 4 ? .16f : cols[j + 1] - cols[j]) * w - 8, 32, 12);
        }
        c.Button("新建", x, y + 186, 84, "new-channel"); c.Button("编辑", x + 92, y + 186, 84, "edit-channel"); c.Button("删除", x + 184, y + 186, 84, "click", "delete-channel");
        c.Line(x, y + 232, x + w, y + 232);
        c.Label("绑定广播源", x, y + 244, w, 28);
        bool voice = s.Live == null ? s.AdminChannel != "全体广播" : s.Live.Channels.FirstOrDefault(ch => ch.Id == s.AdminChannel)?.Kind == "voice";
        c.Toggle("全体广播", "binding-main", x, y + 280, w, voice); c.Toggle("训练广播", "binding-training", x, y + 312, w, voice);
        if (!voice) c.Label("广播频道不能绑定其它频道", x, y + 344, w, 24, 12, Scene.Muted);
        c.Line(x, y + 378, x + w, y + 378);
        c.Label("可进入的角色", x, y + 390, w, 28);
        c.Label(s.ChannelRoles.GetValueOrDefault(s.AdminChannel)?.Count is null or 0 ? "访问：所有人" : string.Join(" / ", (s.ChannelRoles.GetValueOrDefault(s.AdminChannel) ?? []).Select(s.RoleLabel)), x, y + 426, w, 28, 12);
        c.Label("频道访问由成员所属角色决定", x, y + 466, w, 28, 12);
        c.Button("权限管理", x, y + 510, 112, "page", "roles");
    }
    static void Roles(Scene c, ShellState s, float x, float y, float w)
    {
        float center = x + 216, right = x + w - 260, cw = right - center - 16;
        c.Line(x + 200, y, x + 200, c.Height - 44); c.Line(right - 12, y, right - 12, c.Height - 44);
        Heading(c, "角色", x, y, 184);
        int row = 0;
        if (s.Live != null)
        {
            s.RoleScroll = Math.Clamp(s.RoleScroll, 0, Math.Max(0, s.AvailableRoles.Count() - Math.Max(1, (int)((c.Height - 44 - y - 100) / 40))));
            s.RoleChannelScroll = Math.Clamp(s.RoleChannelScroll, 0, Math.Max(0, s.Live.Channels.Count - 3));
            s.RoleMemberScroll = Math.Clamp(s.RoleMemberScroll, 0, Math.Max(0, s.MembersInRole.Count() - Math.Max(1, (int)((c.Height - 44 - y - 110) / 36))));
        }
        foreach (string role in (s.Live == null ? s.AvailableRoles : s.AvailableRoles.Skip(s.RoleScroll).Take(Math.Max(1, (int)((c.Height - 44 - y - 100) / 40)))))
        {
            c.Toggle(s.RoleLabel(role) + (s.RoleAdmins[role] ? " [管理]" : ""), "", x + 8, y + 52 + row++ * 40, 176, selected: s.SelectedRole == role, action: "role", value: role, round: true);
        }
        c.Button("＋ 新建角色", x + 8, y + 52 + row * 40, 176, "new-role");
        Heading(c, "角色配置", center, y, cw);
        if (s.RoleAdmins.GetValueOrDefault(s.SelectedRole)) c.Label("该角色拥有管理功能", center, y + 36, cw, 28, 12);
        c.Field("角色名", "role-name", center, y + 66, cw); c.Field("描述", "role-description", center, y + 140, cw);
        c.Toggle("管理权限（is_admin）", "role-admin", center, y + 218, cw);
        var allChannels = s.Live?.Channels.Select(ch => ch.Id).ToArray() ?? new[] { "公共频道", "指挥频道", "全体广播" };
        c.Label("可进入频道 · " + allChannels.Length + " 个", center, y + 290, cw - 20, 22, 12, Scene.Secondary);
        c.Box(center, y + 316, cw, 158, null, Scene.Border);
        int visibleChannels = Math.Max(1, (int)((158 - 8) / 30));
        int maxChannelScroll = Math.Max(0, allChannels.Length - visibleChannels);
        s.RoleChannelScroll = Math.Clamp(s.RoleChannelScroll, 0, maxChannelScroll);
        var channels = allChannels.Skip(s.RoleChannelScroll).Take(visibleChannels).ToArray();
        for (int i = 0; i < channels.Length; i++)
            c.Toggle(s.ChannelName(channels[i]), "role-channel:" + channels[i], center + 8, y + 322 + i * 30, cw - 28);
        if (maxChannelScroll > 0)
        {
            float track = 158 - 8, thumb = Math.Max(20, track * visibleChannels / allChannels.Length);
            c.Box(center + cw - 10, y + 320, 8, track, Scene.Panel, Scene.Border);
            c.Box(center + cw - 10, y + 320 + (track - thumb) * s.RoleChannelScroll / maxChannelScroll, 8, thumb, Scene.Text, null);
            c.Hits.Add(new Hit { Bounds = new(center + cw - 10, y + 320, 8, track), Action = "roles-channel-scroll", Label = "频道滚动", Max = maxChannelScroll });
        }
        c.Label(maxChannelScroll > 0 ? "滚动查看全部频道" : "", center, y + 478, cw, 18, 12, Scene.Muted);
        if (!s.RoleCanSave) c.Label("请输入角色名", center, y + 500, cw, 24, 12, Scene.Danger);
        c.Button("保存", center, y + 530, 84, "save-role", enabled: s.RoleCanSave);
        c.Button("删除角色", center + 96, y + 530, 112, "delete-role", enabled: true);
        var allMembers = s.MembersInRole.ToArray();
        var members = s.Live == null ? allMembers : allMembers.Skip(s.RoleMemberScroll).Take(Math.Max(1, (int)((c.Height - 44 - y - 110) / 36))).ToArray();
        Heading(c, $"所属本角色（{allMembers.Length}）", right, y, 260);
        for (int i = 0; i < members.Length; i++) c.Toggle(s.MemberLabel(members[i]), "", right + 8, y + 52 + i * 36, 236, selected: s.RoleMember == members[i], action: "role-member", value: members[i], round: true);
        c.Button("移除", right + 8, y + 52 + Math.Max(1, members.Length) * 36 + 12, 84, "remove-role-member", enabled: s.RoleMember.Length > 0);
    }
    static void Settings(Scene c, ShellState s, float x, float y, float w)
    {
        Heading(c, "设置", x, y, w);
        c.Label("音频输入", x, y + 48, 80, 30, 12); c.Dropdown("input", x + 90, y + 48, w - 90);
        c.Label("音频输出", x, y + 90, 80, 30, 12); c.Dropdown("output", x + 90, y + 90, w - 90);
        c.Button("测试音", x, y + 134, 92, "click", "tone"); c.Slider("音量", "volume", x, y + 180, w, 0, 100);
        c.Button("无线电音效: " + ShellState.EffectLabel(s.RadioEffect), x + 100, y + 134, w - 100, "radio-effect");
        c.Slider("缓存上限", "cache", x, y + 230, w, 50, 1000);
        c.Button("立即清理", x, y + 270, 112, "click", "clear-cache");
        if (s.Live != null) c.Toggle("说话时降低 BGM 音量", "duck", x + 128, y + 270, w - 128);
        c.Toggle("记住密码", "remember", x, y + 328, w / 3); c.Toggle("自动登录", "auto", x + w / 3, y + 328, w / 3); c.Toggle("开机自启", "startup", x + w * 2 / 3, y + 328, w / 3);
        c.Line(x, y + 372, x + w, y + 372);
        c.Label("快捷键", x, y + 388, w, 28);
        string[] keys = ["PTT", "紧急静音", "上一台", "下一台"], values = ["空格", "F12", "[", "]"];
        for (int i = 0; i < 4; i++) { c.Label(keys[i], x, y + 426 + i * 28, w / 2, 28, 12); c.Label(values[i], x + w / 2, y + 426 + i * 28, w / 2, 28, 12); }
        float sb = (w - 24) / 4;
        c.Button("保存", x, y + 560, sb, "click", "save-settings");
        c.Button("取消", x + sb + 8, y + 560, sb, "click", "cancel-settings");
        c.Button("账号", x + (sb + 8) * 2, y + 560, sb, "modal", "account");
        c.Button("退出登录", x + (sb + 8) * 3, y + 560, sb, "logout");
    }

    static void DrawBindPanel(Scene c, ShellState s, float x, float y, float w, float h)
    {
        c.Box(x, y, w, h, Scene.Background, Scene.Border);
        bool roles = s.BindPanel == "roles";
        c.Label(roles ? "角色绑定" : "广播绑定", x + 16, y + 12, w - 32, 26, 14);
        c.Label(roles ? "勾选可进入该频道的角色" : "勾选该频道要收听的广播", x + 16, y + 40, w - 32, 18, 12, Scene.Muted);
        int rows = Math.Max(1, (int)((h - 130) / 32));
        if (roles)
        {
            var list = s.CatalogRoles.ToArray();
            int shown = Math.Min(rows, list.Length);
            for (int i = 0; i < shown; i++)
                c.Toggle(s.RoleLabel(list[i]), "", x + 12, y + 70 + i * 32, w - 24,
                    selected: s.EditRoles.Contains(list[i]), action: "bind-role", value: list[i]);
            if (list.Length == 0) c.Label("服务器还没有角色", x + 16, y + 70, w - 32, 20, 12, Scene.Muted);
        }
        else
        {
            var list = (s.Live?.Channels ?? []).Where(ch => ch.Kind == "broadcast").ToArray();
            int shown = Math.Min(rows, list.Length);
            for (int i = 0; i < shown; i++)
                c.Toggle(list[i].Name, "", x + 12, y + 70 + i * 32, w - 24,
                    selected: s.EditBindings.Contains(list[i].Id), action: "bind-broadcast", value: list[i].Id);
            if (list.Length == 0) c.Label("服务器还没有广播频道", x + 16, y + 70, w - 32, 20, 12, Scene.Muted);
        }
        c.Line(x + 16, y + h - 88, x + w - 16, y + h - 88);
        c.Label("暂存，保存频道后生效", x + 16, y + h - 80, w - 32, 18, 12, Scene.Muted);
        c.Button("确定", x + w - 100, y + h - 48, 84, "bind-ok", "", 30);
    }

    static void Modal(Scene c, ShellState s)
    {
        // Only the top modal receives input; the mask blocks every background control.
        c.Hits.Clear(); c.Box(0, 0, c.Width, c.Height - 28, s.Live?.Reconnecting == true ? System.Drawing.Color.FromArgb(180, 225, 225, 225) : System.Drawing.Color.FromArgb(225, 225, 225));
        float editWidth = s.BindPanel.Length > 0 ? 860 : 620;
        float w = Math.Min(s.Modal == "edit" ? editWidth : s.Modal == "vr-overlay" ? 640 : 560, c.Width - 64);
        float h = s.Modal == "vr-overlay" ? 560 : s.Modal == "edit" ? 520 : s.Modal == "login" ? 520 : s.Modal == "account" ? 470 : s.Modal == "upload" ? 340 : s.Modal == "callsign" ? 300 : 260;
        float x = (c.Width - w) / 2, y = (c.Height - 28 - h) / 2;
        c.Box(x, y, w, h, Scene.Background, Scene.Border);
        string title = s.Modal switch { "login" => "登录", "account" => "账号", "callsign" => "设置呼号", "edit" => "频道编辑", "confirm" => "处罚确认", "roles-delete" => "删除角色", "channel-delete" => "删除频道", "upload" => "BGM 上传", "error" => "错误详情", "vr-overlay" => "VR 覆层设置与校准", _ => "连接已断开" };
        c.Label(title, x + 20, y + 16, w - 120, 32, 20);
        if (s.Modal != "roles-delete") c.Button("关闭", x + w - 80, y + 16, 60, "close", enabled: s.Live?.Reconnecting != true); c.Line(x + 20, y + 60, x + w - 20, y + 60);
        float xx = x + 20, ww = w - 40;
        switch (s.Live?.Reconnecting == true ? "disconnect" : s.Modal)
        {
            case "account":
                if (s.Live?.Session?.User?.Kind != "permanent")
                {
                    c.Label("当前是临时账号：连续 30 天不登录会被自动注销，角色与记录一并清除。", xx, y + 76, ww, 44, 12, Scene.Muted);
                    c.Field("用户名", "username", xx, y + 130, ww);
                    c.Field("密码（至少 6 位）", "password", xx, y + 200, ww, true);
                    c.Field("确认密码", "password2", xx, y + 270, ww, true);
                    c.Label("转正后保留当前账号 ID 与全部角色，之后可用账号密码登录。", xx, y + 340, ww, 28, 12, Scene.Muted);
                    c.Label(s.ErrorText, xx, y + 372, ww, 24, 12, Scene.Danger);
                    c.Button("转正", xx + ww - 184, y + h - 54, 84, "promote");
                    c.Button("取消", xx + ww - 92, y + h - 54, 92, "close");
                }
                else
                {
                    c.Label("修改密码：旧密码立即失效，已登录的设备不受影响。", xx, y + 76, ww, 44, 12, Scene.Muted);
                    c.Field("当前密码", "old_password", xx, y + 130, ww, true);
                    c.Field("新密码（至少 6 位）", "new_password", xx, y + 200, ww, true);
                    c.Field("确认新密码", "new_password2", xx, y + 270, ww, true);
                    c.Label(s.ErrorText, xx, y + 340, ww, 24, 12, Scene.Danger);
                    c.Button("保存", xx + ww - 184, y + h - 54, 84, "change-password");
                    c.Button("取消", xx + ww - 92, y + h - 54, 92, "close");
                }
                break;
            case "callsign":
                c.Field("呼号", "callsign", xx, y + 76, ww);
                c.Label("中文、符号与空格允许，长度 2–16；重名由服务端自动区分。", xx, y + 146, ww, 28, 12, Scene.Muted);
                c.Label(s.ErrorText, xx, y + 180, ww, 28, 12, Scene.Danger);
                c.Button("保存", xx + ww - 184, y + h - 54, 84, "save-callsign"); c.Button("取消", xx + ww - 92, y + h - 54, 92, "close");
                break;
            case "login":
                c.Field("地址", "address", xx, y + 76, ww); c.Field("呼号", "callsign", xx, y + 146, ww);
                for (int i = 0; i < 3; i++)
                {
                    string name = new[] { "匿名", "令牌", "账号" }[i];
                    c.Button(name, xx + i * (ww + 8) / 3, y + 220, (ww - 16) / 3, "radio", "auth|" + name, selected: s.Choices["auth"] == name);
                }
                if (s.Choices["auth"] == "账号") { c.Field("账号", "username", xx, y + 268, (ww - 16) / 2); c.Field("密码", "password", xx + (ww + 16) / 2, y + 268, (ww - 16) / 2, true); }
                else if (s.Choices["auth"] == "令牌") c.Field("令牌", "token", xx, y + 268, ww, true);
                else c.Label("匿名认证", xx, y + 280, ww);
                c.Label(s.ErrorText, xx, y + 348, ww, 28, 12, Scene.Danger);
                c.Button("错误详情", xx, y + 388, 100, "modal", "error");
                c.Button("连接测试", xx, y + h - 54, 112, "test"); c.Button("连接", xx + ww - 100, y + h - 54, 100, "connect", enabled: s.Live == null || !s.Live.Busy && !s.Live.Connected);
                break;
            case "edit":
                float formW = s.BindPanel.Length > 0 ? 580 : ww;
                c.Field("名称", "channel-name", xx, y + 76, formW);
                c.Label("类型", xx, y + 154, 60, 28, 12);
                c.Toggle("语音", "", xx + 76, y + 154, 160, selected: s.Choices["kind"] == "voice", action: "radio", value: "kind|voice");
                c.Toggle("广播", "", xx + 260, y + 154, 200, selected: s.Choices["kind"] == "broadcast", action: "radio", value: "kind|broadcast");
                c.Field("描述", "description", xx, y + 198, formW);
                c.Field("软容量（数字）", "capacity", xx, y + 276, formW);
                c.Line(xx, y + 356, xx + formW, y + 356);
                c.Label("准入与收听", xx, y + 366, formW - 20, 22, 12, Scene.Secondary);
                c.Button("角色绑定", xx, y + 394, 132, "bind-panel", "roles", 32, active: s.BindPanel == "roles");
                c.Button("广播绑定", xx + 140, y + 394, 132, "bind-panel", "broadcasts", 32,
                    enabled: s.Choices["kind"] == "voice", active: s.BindPanel == "broadcasts");
                string access = s.EditRoles.Count == 0 ? "准入：所有人" : "准入：" + s.EditRoles.Count + " 个角色";
                string bound = s.EditBindings.Count == 0 ? "未绑定广播" : "绑定 " + s.EditBindings.Count + " 个广播";
                c.Label(access + " · " + (s.Choices["kind"] == "voice" ? bound : "广播频道不能绑定"), xx, y + 436, formW, 22, 12, Scene.Muted);
                c.Button("保存", xx + formW - 184, y + h - 54, 84, "save-channel", enabled: s.EditorCanSave);
                c.Button("取消", xx + formW - 92, y + h - 54, 92, "close");
                if (s.BindPanel.Length > 0) DrawBindPanel(c, s, x + w - 240, y + 72, 216, h - 96);
                break;
            case "roles-delete":
                if (s.Live == null && s.LastAdminRole(s.PendingDeleteRole))
                {
                    c.Label("这是最后一个管理角色，删除后将无人能管理系统。", xx, y + 84, ww, 28, 12);
                    c.Button("知道了", xx + ww - 92, y + h - 54, 92, "close");
                    break;
                }
                int count = s.Live?.Roles.FirstOrDefault(r => r.Id == s.PendingDeleteRole)?.Members.Length ?? s.MemberRoles.Values.Count(roles => roles.Contains(s.PendingDeleteRole));
                c.Label($"该角色下有 {count} 名成员，删除后他们将失去此角色带来的权限。", xx, y + 84, ww, 28, 12);
                c.Button("删除", xx + ww - 184, y + h - 54, 84, "confirm-delete-role", danger: true, enabled: true);
                c.Button("取消", xx + ww - 92, y + h - 54, 92, "close");
                break;
            case "channel-delete":
                bool deletingBroadcast = s.Live?.Channels.FirstOrDefault(ch => ch.Id == s.PendingDeleteChannel)?.Kind == "broadcast"
                    || s.Live == null && s.PendingDeleteChannel == "全体广播";
                c.Label("删除频道「" + s.ChannelName(s.PendingDeleteChannel) + "」？", xx, y + 84, ww);
                c.Label(deletingBroadcast ? "广播频道：曲库与已上传音频会一并删除，且不可恢复。" : "频道内成员将退出该频道。",
                    xx, y + 118, ww, 28, 12, deletingBroadcast ? Scene.Danger : Scene.Text);
                if (deletingBroadcast) c.Label("所有绑定该广播的频道会自动解除绑定。", xx, y + 150, ww, 22, 12, Scene.Muted);
                c.Button("删除", xx + ww - 184, y + h - 54, 84, "confirm-delete-channel", danger: true);
                c.Button("取消", xx + ww - 92, y + h - 54, 92, "close");
                break;
            case "confirm":
                c.Label("将 " + s.Member + " " + s.Punishment + "，", xx, y + 84, ww);
                c.Label("24 小时内不可重新加入。", xx, y + 118, ww);
                c.Label("作用范围：服务器全部频道。", xx, y + 152, ww);
                c.Button("确认", xx + ww - 184, y + h - 54, 84, "close"); c.Button("取消", xx + ww - 92, y + h - 54, 92, "close");
                break;
            case "upload":
                c.Field("文件名", "file", xx, y + 80, ww); c.Field("大小", "file-size", xx, y + 150, ww);
                c.Meter(xx, y + 226, ww, s.Sliders.GetValueOrDefault("upload") / 100); c.Label(s.Sliders.GetValueOrDefault("upload") + "%", xx, y + 240, ww, 24, 12);
                c.Button("开始上传", xx, y + h - 54, 112, "upload"); c.Button("取消", xx + ww - 92, y + h - 54, 92, "close");
                break;
            case "error":
                c.Label("连接测试失败", xx, y + 80, ww, 30, 20, Scene.Danger);
                c.Label(s.Live == null ? "原因：示例服务器不可用。" : s.ErrorText, xx, y + 128, ww);
                c.Button("复制", xx + ww - 184, y + h - 54, 84, "click", "copy"); c.Button("关闭", xx + ww - 92, y + h - 54, 92, "close");
                break;
            case "vr-overlay":
                DrawVrOverlayModal(c, s, xx, y, ww, h);
                break;
            case "disconnect":
                c.Label(s.Live?.Reconnecting == true ? "连接中断，正在重连" : "连接已断开", xx, y + 84, ww, 36, 20);
                c.Label(s.Live?.Reconnecting == true ? "恢复连接后将自动恢复频道关系。" : "请选择重连或退出。", xx, y + 132, ww, 28, 12);
                c.Button("重连", xx + ww - 184, y + h - 54, 84, "reconnect", enabled: s.Live?.Reconnecting != true); c.Button("退出", xx + ww - 92, y + h - 54, 92, "logout");
                break;
        }
    }
    static void DrawVrOverlayModal(Scene c, ShellState s, float xx, float y, float ww, float h)
    {
        string tab = s.OverlayTab == "debug" && !s.Admin ? "basic" : s.OverlayTab;

        // 顶部分栏：普通用户仅见「覆层设置 / 手背校准」，管理员额外可见「位姿调试」
        c.Button("覆层设置", xx, y + 68, 108, "ovl-tab", "basic", 28, selected: tab == "basic", active: tab == "basic");
        c.Button("手背校准", xx + 116, y + 68, 108, "ovl-tab", "wrist", 28, selected: tab == "wrist", active: tab == "wrist");
        if (s.Admin)
            c.Button("位姿调试(管理)", xx + 232, y + 68, 132, "ovl-tab", "debug", 28, selected: tab == "debug", active: tab == "debug");
        c.Line(xx, y + 102, xx + ww, y + 102);

        if (tab == "basic")
        {
            float tw = (ww - 18) / 4;
            c.Toggle("启用覆层", "ovl-enabled", xx, y + 108, tw);
            c.Toggle("头显 HUD", "ovl-hud-enabled", xx + tw + 6, y + 108, tw);
            c.Toggle("手背 UI", "ovl-wrist-enabled", xx + (tw + 6) * 2, y + 108, tw);
            c.Toggle("手柄震动", "ovl-haptics-enabled", xx + (tw + 6) * 3, y + 108, tw);

            c.Label("头显战术 HUD（手柄靠近 20cm 时显示）", xx, y + 142, ww, 20, 12, Scene.Secondary);
            c.Slider("HUD 大小", "ovl-hud-width", xx, y + 164, ww, 0.25f, 0.80f);
            c.Slider("HUD 距离", "ovl-hud-dist", xx, y + 196, ww, 0.45f, 1.20f);
            c.Slider("HUD 弧度", "ovl-hud-curve", xx, y + 228, ww, 0.00f, 0.50f);
            c.Slider("HUD 透明", "ovl-hud-alpha", xx, y + 260, ww, 20f, 100f);
            c.Slider("HUD 左右", "ovl-hud-ox", xx, y + 292, ww, -0.30f, 0.30f);
            c.Slider("HUD 上下", "ovl-hud-oy", xx, y + 324, ww, -0.25f, 0.25f);

            c.Label("手背桌面 UI（翻手可见，另一只手激光对准并扳机点击 / 握持右键）", xx, y + 360, ww - 116, 22, 12, Scene.Secondary);
            c.Toggle("辅助激光", "ovl-laser-enabled", xx + ww - 108, y + 356, 108);
            c.Slider("手背大小", "ovl-wrist-width", xx, y + 386, ww, 0.15f, 0.90f);
            c.Slider("手背透明", "ovl-wrist-alpha", xx, y + 418, ww, 20f, 100f);
            c.Slider("射线距离", "ovl-wrist-ray", xx, y + 450, ww, 0.20f, 0.55f);

            c.Label("所有改动立即热生效并保存至 data\\vr_overlay.json", xx, y + h - 48, ww - 220, 30, 12, Scene.Muted);
            c.Button("恢复全部默认", xx + ww - 204, y + h - 48, 120, "ovl-reset-all", h: 30);
            c.Button("关闭", xx + ww - 76, y + h - 48, 76, "close", h: 30);
            return;
        }

        if (tab == "wrist")
        {
            c.Box(xx, y + 108, ww, 62, Scene.Panel, Scene.Border);
            c.Label("1. 手背校准：点左侧按钮后戴头显自然抬手看表，5 秒后自动对齐角度；", xx + 12, y + 114, ww - 24, 22, 12, Scene.Secondary);
            c.Label("2. 激光校准：翻手看面板并用另一只手自然指向面板中央，5 秒后自动对齐激光。", xx + 12, y + 140, ww - 24, 22, 12, Scene.Secondary);

            float bw3 = (ww - 16) / 3;
            c.Button("绑定手柄：" + s.OverlayWristHandLabel, xx, y + 178, bw3, "ovl-wrist-hand", h: 28);
            c.Button("挂载面：" + s.OverlayWristSideLabel, xx + bw3 + 8, y + 178, bw3, "ovl-wrist-side", h: 28);
            c.Button("常驻预览：" + (s.OverlayWristAlwaysShow ? "开" : "关"), xx + (bw3 + 8) * 2, y + 178, bw3, "ovl-wrist-always", h: 28, active: s.OverlayWristAlwaysShow);

            float cb1 = 232, cb2 = 232, cb3 = ww - cb1 - cb2 - 16;
            string calLabel = s.OverlayAutoCalSeconds > 0
                ? $"手背校准 {s.OverlayAutoCalSeconds}s（点此取消）"
                : "5 秒自动校准手背姿势";
            string rayCalLabel = s.OverlayAutoRayCalSeconds > 0
                ? $"激光校准 {s.OverlayAutoRayCalSeconds}s（点此取消）"
                : "5 秒自动校准激光指向";
            c.Button(calLabel, xx, y + 214, cb1, "ovl-auto-cal", h: 32, active: s.OverlayAutoCalSeconds > 0);
            c.Button(rayCalLabel, xx + cb1 + 8, y + 214, cb2, "ovl-auto-ray-cal", h: 32, active: s.OverlayAutoRayCalSeconds > 0);
            c.Button("恢复默认", xx + cb1 + cb2 + 16, y + 214, cb3, "ovl-wrist-reset", h: 32);

            c.Label("眼前距离保险（防放腿上误显）、激光角度与位置微调", xx, y + 254, ww, 20, 12, Scene.Secondary);
            c.Slider("显示距离", "ovl-wrist-maxdist", xx, y + 276, ww, 0.30f, 0.85f);
            c.Slider("激光俯仰", "ovl-ray-pitch", xx, y + 306, ww, -60f, 30f);
            c.Slider("激光偏航", "ovl-ray-yaw", xx, y + 336, ww, -45f, 45f);
            c.Slider("左右偏移", "ovl-wrist-ox", xx, y + 366, ww, -0.25f, 0.25f);
            c.Slider("上下偏移", "ovl-wrist-oy", xx, y + 396, ww, -0.25f, 0.25f);
            c.Slider("前后偏移", "ovl-wrist-oz", xx, y + 426, ww, -0.25f, 0.25f);
            c.Slider("翻手夹角", "ovl-wrist-show", xx, y + 456, ww, 15f, 65f);

            c.Label("手背离头显超过「显示距离」时自动隐藏；激光刷新率可在配置调整（默认 60Hz）", xx, y + h - 48, ww - 90, 30, 12, Scene.Muted);
            c.Button("关闭", xx + ww - 76, y + h - 48, 76, "close", h: 30);
            return;
        }

        // 管理员位姿与射线调试页
        c.Label("实时设备位姿（世界坐标 · 单位：米 / 度）", xx, y + 108, ww, 20, 12, Scene.Secondary);
        c.Box(xx, y + 130, ww, 88, Scene.Panel, Scene.Border);
        c.Label(s.OverlayDebugHmd, xx + 10, y + 136, ww - 20, 22, 12);
        c.Label(s.OverlayDebugLeft, xx + 10, y + 162, ww - 20, 22, 12);
        c.Label(s.OverlayDebugRight, xx + 10, y + 188, ww - 20, 22, 12);

        c.Label("手背判定、短距射线与反算推荐角", xx, y + 226, ww, 20, 12, Scene.Secondary);
        c.Box(xx, y + 248, ww, 134, Scene.Panel, Scene.Border);
        c.Label(s.OverlayDebugWristStatus, xx + 10, y + 254, ww - 20, 22, 12);
        c.Label(s.OverlayDebugWristAngles, xx + 10, y + 278, ww - 20, 22, 12);
        c.Label(s.OverlayDebugWristConfig, xx + 10, y + 302, ww - 20, 22, 12);
        c.Label(s.OverlayDebugRay, xx + 10, y + 326, ww - 20, 22, 12);
        c.Label(s.OverlayDebugRecommended, xx + 10, y + 352, ww - 20, 24, 12);

        float dw3 = (ww - 16) / 3;
        c.Button("HUD常驻:" + (s.OverlayHudAlwaysShow ? "开" : "关"), xx, y + 394, dw3, "ovl-hud-always", h: 30, active: s.OverlayHudAlwaysShow);
        c.Toggle("HUD 垂直翻转", "ovl-hud-flip", xx + dw3 + 8, y + 394, dw3);
        c.Toggle("手背垂直翻转", "ovl-wrist-flip", xx + (dw3 + 8) * 2, y + 394, dw3);

        float db1 = 196, db2 = 196, db3 = ww - db1 - db2 - 16;
        c.Button("立即采用推荐角度", xx, y + 434, db1, "ovl-apply-rec", h: 30);
        c.Button("复制调试与推荐数据", xx + db1 + 8, y + 434, db2, "ovl-copy-debug", h: 30);
        c.Button("恢复默认手背", xx + db1 + db2 + 16, y + 434, db3, "ovl-wrist-reset", h: 30);

        c.Label(s.OverlayConfigPathHint, xx, y + h - 48, ww - 90, 30, 12, Scene.Muted);
        c.Button("关闭", xx + ww - 76, y + h - 48, 76, "close", h: 30);
    }
    // Shared geometry keeps hover treatment aligned with the production mapping rows.
    public static string MappingHover(ShellState s, float x, float y, float width)
    {
        if (s.Page != "vr" || s.Modal.Length > 0 || s.MenuKey.Length > 0 || x < 296 || x >= width - 276) return "";
        if (y >= 282 && y < 378) return new[] { "map:发射", "map:向前循环切换", "map:向后循环切换", "temporary-function" }[(int)((y - 282) / 24)];
        int row = (int)((y - 406) / 28);
        if (y >= 406 && row < 2 && row + s.TemporaryScroll < s.TemporaryChannels.Count) return "temp:" + s.TemporaryChannels[row + s.TemporaryScroll];
        return "";
    }
    static void Menu(Scene c, ShellState s)
    {
        c.Hits.Clear();
        int visible = Math.Max(1, (int)((c.Height - 76) / 32));
        s.MenuScroll = Math.Clamp(s.MenuScroll, 0, Math.Max(0, s.MenuItems.Count - visible));
        var items = s.Live == null ? s.MenuItems : s.MenuItems.Skip(s.MenuScroll).Take(visible).ToList();
        float w = s.MenuKey == "channel" ? 300 : 208, h = items.Count * 32;
        float x = Math.Clamp(s.MenuAt.X, 4, c.Width - w - 4), y = Math.Clamp(s.MenuAt.Y, 44, c.Height - 32 - h);
        if (s.MenuKey == "grant")
        {
            // Keep the parent anchored; open to its left when the right edge has no room.
            float px = Math.Clamp(s.ParentMenuAt.X, 4, c.Width - w - 4);
            float py = Math.Clamp(s.ParentMenuAt.Y, 44, c.Height - 32 - s.ParentMenuItems.Count * 32);
            MenuPanel(c, s.ParentMenuItems, px, py, w);
            x = px + 2 * w + 8 <= c.Width - 4 ? px + w + 8 : px - w - 8; y = py;
        }
        if (s.Live != null) y = Math.Clamp(y, 44, c.Height - 32 - h);
        MenuPanel(c, items, x, y, w);
    }
    static void MenuPanel(Scene c, List<(string Text, string Action, string Value, bool Enabled)> items, float x, float y, float w)
    {
        c.Box(x - 2, y - 2, w + 4, items.Count * 32 + 4, Scene.Background, Scene.Border);
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i]; c.Button(item.Text, x, y + i * 32, w, item.Action, item.Value, 32, item.Enabled);
        }
    }

    // ---------------- v1.5 大厅布局样张（仅渲染，不接交互） ----------------
    public static bool IsMockPage(string page) => page is "lobby2" or "lobby2b" or "edit2" or "roles2";

    static void Mock(Scene c, ShellState s)
    {
        MockShell(c, s);
        if (s.Page == "roles2") { MockRoles(c, s); return; }
        MockLobby(c, s, s.Page == "lobby2b");
        if (s.Page == "edit2") MockEdit(c, s);
    }

    static void MockShell(Scene c, ShellState s)
    {
        c.Box(0, 0, c.Width, 44, Scene.Panel);
        (string page, string name, float w)[] tabs = [("lobby2", "大厅", 62), ("vr", "VR", 62), ("settings", "设置", 62), ("roles", "权限管理", 92)];
        float tx = 8;
        foreach (var t in tabs)
        {
            c.Button(t.name, tx, 7, t.w, "click", "", 30, selected: t.page == "lobby2" ? s.Page.StartsWith("lobby", StringComparison.Ordinal) : s.Page == t.page);
            tx += t.w + 6;
        }
        c.Button("指挥官 · 战帮领主", c.Width - 400, 7, 236, "click", "", 30);
        c.Dot(c.Width - 148, 22, color: System.Drawing.Color.ForestGreen);
        c.Label("已连接", c.Width - 136, 7, 72, 30, 12);
        c.Label("—ms", c.Width - 60, 7, 46, 30, 12);
        c.Line(0, 44, c.Width, 44);
    }

    static void MockLobby(Scene c, ShellState s, bool inBroadcast)
    {
        c.Line(280, 44, 280, c.Height - 28);
        c.Line(c.Width - 260, 44, c.Width - 260, c.Height - 28);
        MockChannels(c, s, inBroadcast);
        MockRoster(c, s);
        float x = 296, w = c.Width - 276 - x, y = 56;
        float h1 = inBroadcast ? 250 : 152;
        c.Box(x, y, w, h1, null, Scene.Border);
        if (inBroadcast) MockBroadcastCard(c, x, y, w, h1); else MockVoiceCard(c, x, y, w, h1);
        float y2 = y + h1 + 12;
        c.Box(x, y2, w, 126, null, Scene.Border);
        c.Label("VR 状态", x + 16, y2 + 10, w - 32, 24);
        c.Label("SteamVR 已连接 · HMD 有效 · 左手 0.18m · 右手 0.34m", x + 16, y2 + 38, w - 32, 20, 12, Scene.Secondary);
        c.Label("按键（只读）：发射=左手扳机 · 前切=右手握持 · 后切=未绑定", x + 16, y2 + 60, w - 32, 20, 12, Scene.Muted);
        c.Button("VR 设置", x + w - 116, y2 + 86, 100, "click", "", 30);
        float y3 = y2 + 126 + 12;
        c.Box(x, y3, w, c.Height - 28 - y3 - 8, null, Scene.Border);
        c.Label("音频", x + 16, y3 + 10, w - 32, 24);
        c.Label("输入设备", x + 16, y3 + 44, 64, 22, 12, Scene.Secondary); c.Button("系统默认麦克风", x + 92, y3 + 40, w - 108, "click", "", 30);
        c.Label("输出设备", x + 16, y3 + 82, 64, 22, 12, Scene.Secondary); c.Button("系统默认扬声器", x + 92, y3 + 78, w - 108, "click", "", 30);
        c.Button("测试音", x + 16, y3 + 122, 88, "click", "", 30);
        c.Button("按住测试麦克风", x + 112, y3 + 122, 128, "click", "", 30);
        c.Meter(x + 252, y3 + 133, w - 384, .42f);
        c.Label("回放 · 监听", x + w - 124, y3 + 122, 108, 30, 12, Scene.Muted);
        c.Line(x + 16, y3 + 166, x + w - 16, y3 + 166);
        c.Label("当前麦克风：系统默认（48kHz）", x + 16, y3 + 176, w - 180, 22, 12, Scene.Secondary);
        c.Button("完整设置", x + w - 116, y3 + 172, 100, "click", "", 30);
    }

    static void MockVoiceCard(Scene c, float x, float y, float w, float h)
    {
        c.Label("红队", x + 16, y + 12, 220, 28, 20);
        c.Label("voice · restricted · 2 / 80", x + 16, y + 44, w - 32, 20, 12, Scene.Muted);
        c.Label("描述：任务协调与公共通话", x + 16, y + 68, w - 32, 20, 12, Scene.Secondary);
        float bw = (w - 32 - 16) / 3;
        c.Button("加入并发射", x + 16, y + h - 48, bw, "click", "", 32, active: true);
        c.Button("加入收听", x + 24 + bw, y + h - 48, bw, "click", "", 32);
        c.Button("退出", x + 32 + bw * 2, y + h - 48, bw, "click", "", 32, danger: true);
    }

    static void MockBroadcastCard(Scene c, float x, float y, float w, float h)
    {
        c.Label("全体广播", x + 16, y + 12, 220, 28, 20);
        c.Label("broadcast · 独占 · 4 人（含订阅）", x + 16, y + 44, w - 32, 20, 12, Scene.Muted);
        c.Label("红队 / 蓝队 绑定收听", x + 16, y + 68, w - 32, 20, 12, Scene.Secondary);
        c.Label("开场进行曲", x + 16, y + 96, w - 200, 24);
        c.Label("01:23 / 03:40", x + w - 132, y + 96, 116, 24, 12, Scene.Muted);
        c.Box(x + 16, y + 126, w - 32, 4, Scene.Border, null);
        c.Box(x + 16, y + 126, (w - 32) * .38f, 4, Scene.Text, null);
        c.Box(x + 16 + (w - 32) * .38f - 4, y + 121, 8, 14, Scene.Text, null);
        c.Button("上一首", x + 16, y + 150, 84, "click", "", 32);
        c.Button("暂停", x + 108, y + 150, 68, "click", "", 32, active: true);
        c.Button("下一首", x + 184, y + 150, 84, "click", "", 32);
        c.Button("打开广播页", x + 16, y + 188, 140, "click", "", 32);
        c.Button("退出", x + 164, y + 188, 84, "click", "", 32, danger: true);
        c.Label("双击频道进入 · 播放列表在广播页", x + 16, y + 226, w - 32, 20, 12, Scene.Muted);
    }

    static void MockChannels(Scene c, ShellState s, bool inBroadcast)
    {
        float y = 56;
        c.Label("广播频道", 16, y, 150, 24, 12);
        c.Button("+", 244, y - 2, 24, "click", "", 24);
        y += 30;
        MockChannelRow(c, y, "全体广播", 4, true, inBroadcast, true, "[广播中]");
        y += 36;
        MockMemberRow(c, y, "栗子", "战帮领主", ""); y += 26;
        MockMemberRow(c, y, "小黄", "荣誉卫队", ""); y += 26;
        MockMemberRow(c, y, "小红", "荣誉卫队", ""); y += 26;
        MockMemberRow(c, y, "小白", "荣誉卫队", "听"); y += 30;
        c.Label("语音频道", 16, y, 150, 24, 12);
        c.Button("+", 244, y - 2, 24, "click", "", 24);
        y += 30;
        MockChannelRow(c, y, "红队", 2, true, !inBroadcast, false, "[听/发]"); y += 36;
        MockMemberRow(c, y, "小白", "荣誉卫队", "听"); y += 26;
        MockMemberRow(c, y, "老李", "凡人辅助军", ""); y += 30;
        MockChannelRow(c, y, "指挥", 1, false, false, false, ""); y += 36;
        MockChannelRow(c, y, "蓝队", 0, false, false, false, ""); y += 44;
        c.Label("听 = 通过绑定订阅收听（不进频道）", 16, c.Height - 100, 250, 20, 12, Scene.Muted);
        c.Button("刷新", 16, c.Height - 70, 248, "click", "", 30);
    }

    static void MockChannelRow(Scene c, float y, string name, int count, bool expanded, bool selected, bool broadcast, string status)
    {
        var hit = c.Button("", 8, y, 264, "channel", name, 32, active: selected); hit.Label = name;
        var color = selected ? Scene.Background : Scene.Text;
        c.Label((expanded ? "▾ " : "▸ ") + name, 16, y, 150, 32, 14, color);
        c.Label(count + " 人", 174, y, 40, 32, 12, color);
        if (status.Length > 0) c.Label(status, 212, y, 56, 32, 12, color);
    }

    static void MockMemberRow(Scene c, float y, string name, string role, string suffix)
    {
        c.Dot(34, y + 13, true, true, Scene.Muted);
        c.Label(name, 44, y, 74, 24, 12);
        c.Label("[" + role + "]", 120, y, 108, 24, 12, Scene.Muted);
        if (suffix.Length > 0) c.Label(suffix, 238, y, 30, 24, 12, Scene.Muted);
    }

    static void MockRoster(Scene c, ShellState s)
    {
        float rx = c.Width - 252;
        c.Label("用户 (9)", rx, 56, 228, 24);
        c.Label("在线 6 · 离线 3", rx, 80, 228, 20, 12, Scene.Muted);
        (string name, string role, string line, bool online)[] rows =
        [
            ("指挥官", "战帮领主", "指挥", true), ("栗子", "荣誉卫队", "全体广播", true), ("小黄", "荣誉卫队", "全体广播", true),
            ("小红", "荣誉卫队", "全体广播", true), ("小白", "荣誉卫队", "红队 · 收听广播", true), ("老李", "凡人辅助军", "红队", true),
            ("阿强", "后勤辎重队", "离线", false), ("路人甲", "无身份", "离线", false), ("新兵", "无身份", "离线", false),
        ];
        for (int i = 0; i < rows.Length; i++)
        {
            float yy = 108 + i * 40;
            c.Dot(rx + 8, yy + 12, rows[i].online, true, rows[i].online ? Scene.Text : Scene.Muted);
            c.Label(rows[i].name, rx + 20, yy, 92, 20, 14, rows[i].online ? Scene.Text : Scene.Secondary);
            c.Label("[" + rows[i].role + "]", rx + 116, yy, 112, 20, 12, Scene.Muted);
            c.Label(rows[i].line, rx + 20, yy + 18, 200, 20, 12, rows[i].online ? Scene.Secondary : Scene.Muted);
        }
    }

    static void MockEdit(Scene c, ShellState s)
    {
        c.Hits.Clear();
        c.Box(0, 0, c.Width, c.Height - 28, System.Drawing.Color.FromArgb(225, 225, 225));
        float w = 620, h = 460, x = (c.Width - w - 246) / 2, y = (c.Height - 28 - h) / 2;
        c.Box(x, y, w, h, Scene.Background, Scene.Border);
        c.Label("频道编辑", x + 20, y + 14, w - 40, 30, 20);
        c.Button("关闭", x + w - 80, y + 14, 60, "click", "", 28);
        c.Line(x + 20, y + 56, x + w - 20, y + 56);
        c.Label("名称", x + 20, y + 70, 60, 22, 12, Scene.Secondary);
        c.Box(x + 20, y + 94, w - 40, 32, Scene.Background, Scene.Border); c.Label("红队", x + 28, y + 94, w - 56, 32);
        c.Label("类型", x + 20, y + 140, 60, 22, 12, Scene.Secondary);
        c.Toggle("语音", "", x + 92, y + 138, 88, selected: true);
        c.Toggle("广播", "", x + 186, y + 138, 88);
        c.Label("描述", x + 20, y + 176, 60, 22, 12, Scene.Secondary);
        c.Box(x + 20, y + 200, w - 40, 32, Scene.Background, Scene.Border); c.Label("任务协调与公共通话", x + 28, y + 200, w - 56, 32);
        c.Label("软容量", x + 20, y + 246, 60, 22, 12, Scene.Secondary);
        c.Box(x + 92, y + 242, 90, 32, Scene.Background, Scene.Border); c.Label("80", x + 100, y + 242, 74, 32);
        c.Line(x + 20, y + 292, x + w - 20, y + 292);
        c.Label("准入与收听", x + 20, y + 304, w - 40, 24, 12, Scene.Secondary);
        c.Button("角色绑定", x + 20, y + 336, 132, "click", "", 32, active: true);
        c.Button("广播绑定", x + 160, y + 336, 132, "click", "", 32);
        c.Label("绑定结果在右侧面板勾选，确定后暂存，保存时提交", x + 20, y + 380, w - 40, 20, 12, Scene.Muted);
        c.Button("保存", x + w - 196, y + h - 52, 84, "click", "", 32);
        c.Button("取消", x + w - 104, y + h - 52, 84, "click", "", 32);
        MockBindFlyout(c, x + w + 10, y, 236, h);
    }

    static void MockBindFlyout(Scene c, float x, float y, float w, float h)
    {
        c.Box(x, y, w, h, Scene.Background, Scene.Border);
        c.Label("角色绑定", x + 16, y + 12, w - 32, 26, 14);
        c.Label("勾选可进入该频道的角色", x + 16, y + 40, w - 32, 20, 12, Scene.Muted);
        string[] roles = ["战帮领主", "荣誉卫队", "凡人辅助军", "后勤辎重队", "前线督导", "战地医护"];
        for (int i = 0; i < roles.Length; i++)
            c.Toggle(roles[i], "", x + 12, y + 72 + i * 34, w - 24, selected: i is 0 or 1);
        c.Line(x + 16, y + h - 92, x + w - 16, y + h - 92);
        c.Label("暂存，保存频道后生效", x + 16, y + h - 84, w - 32, 20, 12, Scene.Muted);
        c.Button("确定", x + w - 100, y + h - 52, 84, "click", "", 32);
    }

    static void MockRoles(Scene c, ShellState s)
    {
        float x = 16, y = 56, w = c.Width - 32;
        float center = x + 216, right = x + w - 260, cw = right - center - 16;
        c.Line(x + 200, y, x + 200, c.Height - 44); c.Line(right - 12, y, right - 12, c.Height - 44);
        c.Label("角色", x, y, 184, 30, 20);
        string[] roles = ["战帮领主", "荣誉卫队", "凡人辅助军", "后勤辎重队", "前线督导", "战地医护"];
        for (int i = 0; i < roles.Length; i++) c.Toggle(roles[i], "", x + 8, y + 52 + i * 40, 176, selected: i == 1, round: true);
        c.Button("＋ 新建角色", x + 8, y + 52 + roles.Length * 40, 176, "click", "", 30);
        c.Label("角色配置", center, y, cw, 30, 20);
        c.Label("角色名", center, y + 44, cw, 22, 12, Scene.Secondary);
        c.Box(center, y + 68, cw, 32, Scene.Background, Scene.Border); c.Label("荣誉卫队", center + 8, y + 68, cw - 16, 32);
        c.Label("描述", center, y + 112, cw, 22, 12, Scene.Secondary);
        c.Box(center, y + 136, cw, 32, Scene.Background, Scene.Border); c.Label("现场秩序与护送", center + 8, y + 136, cw - 16, 32);
        c.Toggle("管理员权限", "", center, y + 182, cw);
        c.Label("可进入频道 · 8 个 · 已显示 5", center, y + 222, cw - 20, 24, 12, Scene.Secondary);
        c.Box(center, y + 250, cw, 176, null, Scene.Border);
        string[] chans = ["全体广播", "红队", "蓝队", "指挥", "NPC调度", "荣誉卫队", "后勤保障", "训练场"];
        for (int i = 0; i < 5; i++) c.Toggle(chans[i], "", center + 8, y + 258 + i * 32, cw - 20);
        c.Box(center + cw - 10, y + 254, 8, 168, Scene.Panel, Scene.Border);
        c.Box(center + cw - 10, y + 254, 8, 74, Scene.Text, null);
        c.Label("↓ 滚动查看剩余 3 个", center, y + 434, cw, 20, 12, Scene.Secondary);
        c.Button("保存", center, y + 466, 84, "click", "", 30);
        c.Button("删除角色", center + 96, y + 466, 112, "click", "", 30, danger: true);
        c.Label("所属本角色（3）", right, y, 240, 30, 20);
        string[] members = ["栗子", "小黄", "小白"];
        for (int i = 0; i < members.Length; i++) c.Toggle(members[i], "", right + 8, y + 52 + i * 36, 220, selected: i == 0, round: true);
        c.Button("移除", right + 8, y + 176, 84, "click", "", 30);
    }
}
