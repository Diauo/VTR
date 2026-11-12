namespace VTR.UI;

public static class PrototypeScene
{
    static readonly string[] Channels = ["全体广播", "公共频道", "指挥频道"];
    public static void Draw(Scene c, PrototypeState s)
    {
        Shell(c, s);
        float x = 256, y = 56, w = c.Width - 532;
        switch (s.Page)
        {
            case "broadcast": Broadcast(c, s, x, y, w); break;
            case "vr": Vr(c, s, x, y, w); break;
            case "admin" when s.Admin: Admin(c, s, x, y, w); break;
            case "settings": Settings(c, s, x, y, w); break;
            default: Lobby(c, s, x, y, w); break;
        }
        if (s.Modal.Length > 0) Modal(c, s);
        if (s.MenuKey.Length > 0) Menu(c, s);
        if (s.Toast.Length > 0 && DateTime.UtcNow < s.ToastUntil)
        {
            float width = Math.Min(520, c.Width - 40);
            c.Box((c.Width - width) / 2, c.Height - 68, width, 32, Scene.Background, Scene.Border);
            c.Label(s.Toast, (c.Width - width) / 2 + 12, c.Height - 68, width - 24, 32);
        }
    }
    static void Shell(Scene c, PrototypeState s)
    {
        c.Box(0, 0, c.Width, 40, Scene.Panel);
        string[] pages = ["lobby", "broadcast", "vr", "admin", "settings"], names = ["大厅", "广播", "VR", "频道管理", "设置"];
        float tx = 8;
        for (int i = 0; i < pages.Length; i++)
        {
            if (pages[i] == "admin" && !s.Admin) continue;
            float width = pages[i] == "admin" ? 92 : 62;
            c.Button(names[i], tx, 5, width, "page", pages[i], 30, selected: s.Page == pages[i]); tx += width + 6;
        }
        c.Button(s.Fields["callsign"], c.Width - 276, 5, 84, "modal", "login");
        c.Dot(c.Width - 177, 20, s.SelfStatus == "发射中", s.SelfStatus != "已禁言");
        c.Button("已连接", c.Width - 165, 5, 76, "modal", "disconnect");
        c.Label("23ms", c.Width - 78, 6, 65, 28, 12);
        c.Line(0, 40, c.Width, 40);
        c.Line(240, 40, 240, c.Height - 28); c.Line(c.Width - 260, 40, c.Width - 260, c.Height - 28);
        c.Label("频道 (3)", 16, 52, 208);
        for (int i = 0; i < 3; i++)
        {
            float yy = 88 + i * 32;
            var hit = c.Button("", 8, yy, 224, "channel", Channels[i], 32, selected: s.Selected == Channels[i]); hit.Label = Channels[i];
            c.Dot(23, yy + 16, s.Selected == Channels[i]); c.Label(Channels[i], 35, yy, 108, 32);
            c.Label(s.ChannelCount(Channels[i]) + "人", 145, yy, 32, 32, 12);
            c.Label(i == 0 ? "[独占]" : s.Target == Channels[i] ? "[发]" : "", 180, yy, 49, 32, 12);
        }
        c.Button("刷新", 16, c.Height - 74, 208, "click", "refresh");
        float rx = c.Width - 244;
        c.Label($"成员 ({s.Members.Count})", rx, 52, 228);
        c.Label("呼号", rx + 12, 82, 75, 24, 12); c.Label("频道", rx + 90, 82, 75, 24, 12); c.Label("状态", rx + 168, 82, 60, 24, 12);
        c.Label("● 发声  ○ 在线未说话  × 禁言", rx, 106, 228, 24, 12);
        int visible = s.VisibleMemberRows(c.Height), maxScroll = s.MaxMemberScroll(c.Height);
        s.MemberScroll = Math.Clamp(s.MemberScroll, 0, maxScroll);
        for (int i = s.MemberScroll; i < Math.Min(s.Members.Count, s.MemberScroll + visible); i++)
        {
            float yy = 134 + (i - s.MemberScroll) * 32;
            var hit = c.Button("", rx, yy, 228, "member", s.Members[i].Name, 32); hit.Label = s.Members[i].Name;
            string status = s.MemberStatus(i);
            c.Dot(rx + 10, yy + 16, status == "发射中", status != "已禁言");
            c.Label(s.Members[i].Name, rx + 22, yy, 66, 32);
            c.Label(s.MemberChannel(i), rx + 90, yy, 78, 32, 12);
            c.Label(status, rx + 172, yy, 54, 32, 12);
        }
        if (maxScroll > 0)
        {
            float trackHeight = visible * 32, thumbHeight = trackHeight * visible / s.Members.Count;
            c.Box(rx + 232, 134, 8, trackHeight, Scene.Panel, Scene.Border);
            c.Box(rx + 232, 134 + (trackHeight - thumbHeight) * s.MemberScroll / maxScroll, 8, thumbHeight, Scene.Text);
            c.Hits.Add(new Hit { Bounds = new(rx + 232, 134, 8, trackHeight), Action = "member-scroll", Label = "成员滚动", Max = maxScroll });
        }
        c.Box(0, c.Height - 28, c.Width, 28, Scene.Panel); c.Line(0, c.Height - 28, c.Width, c.Height - 28);
        float bw = c.Width;
        c.Label("PTT：空格 " + (s.SelfStatus == "发射中" ? "↓ 发射中" : "↑ 待机") + (s.Emergency ? " · 静音" : ""), 10, c.Height - 28, bw * .22f - 10, 28, 12);
        float mic = bw * .22f;
        c.Label("麦克风", mic, c.Height - 28, 44, 28, 12);
        for (int i = 0; i < 5; i++) c.Box(mic + 48 + i * 8, c.Height - 19, 5, 10, i < 3 ? Scene.Text : null, Scene.Border);
        c.Label("-18dB", mic + 96, c.Height - 28, 64, 28, 12);
        c.Label("BGM " + s.Playback + " 01:23/03:40", bw * .45f, c.Height - 28, bw * .27f, 28, 12);
        c.Label("缓存 42/200MB", bw * .72f, c.Height - 28, bw * .16f, 28, 12);
        c.Dot(bw * .89f, c.Height - 14); c.Label("SteamVR", bw * .89f + 10, c.Height - 28, bw * .11f - 12, 28, 12);
    }
    static void Heading(Scene c, string title, float x, float y, float w)
    {
        c.Label(title, x, y, w, 30, 20); c.Line(x, y + 36, x + w, y + 36);
    }
    static void Lobby(Scene c, PrototypeState s, float x, float y, float w)
    {
        Heading(c, s.Selected, x, y, w);
        bool broadcast = s.Selected == "全体广播";
        c.Label("类型 " + (broadcast ? "broadcast" : "voice") + "    访问 " + (s.Selected == "指挥频道" ? "restricted" : "public"), x, y + 48, w, 28, 12);
        c.Label("描述：" + (broadcast ? "全体成员广播与背景音乐" : "任务协调与公共通话"), x, y + 86, w);
        c.Label($"软容量 {s.Occupancy} / {s.SoftCapacity}（超出仅提示，不阻止加入）", x, y + 120, w, color: s.Occupancy > s.SoftCapacity ? Scene.Danger : Scene.Text);
        c.Line(x, y + 162, x + w, y + 162);
        c.Label("我的关系", x, y + 178, w);
        c.Label("监听", x, y + 211, 36); c.Tick(x + 43, y + 216, s.Listening);
        c.Label("/", x + 75, y + 211, 16); c.Label("发射", x + 105, y + 211, 36); c.Tick(x + 148, y + 216, s.Transmitting);
        float part = (w - 16) / 3;
        c.Button("加入并发射", x, y + 250, part, "join-tx", enabled: !s.Listening, active: s.Transmitting);
        c.Button("加入收听", x + part + 8, y + 250, part, "join-listen", enabled: !s.Listening, active: s.Listening && !s.Transmitting);
        c.Button("退出", x + (part + 8) * 2, y + 250, part, "leave", enabled: s.Listening);
        c.Line(x, y + 308, x + w, y + 308);
        c.Label("本机设备", x, y + 324, w, 30, 20);
        c.Label("输入设备", x, y + 372, 80, 30, 12); c.Dropdown("input", x + 90, y + 372, w - 90);
        c.Label("输出设备", x, y + 414, 80, 30, 12); c.Dropdown("output", x + 90, y + 414, w - 90);
        c.Button("测试音", x, y + 462, 92, "click", "tone"); c.Meter(x + 108, y + 473, w - 108, .6f);
        c.Dot(x + 6, y + 528); c.Label("SteamVR 已连接", x + 20, y + 514, w - 20, 28);
    }
    static void Broadcast(Scene c, PrototypeState s, float x, float y, float w)
    {
        Heading(c, "广播", x, y, w);
        float left = w * .35f, right = x + left + 16, rw = w - left - 16;
        var broadcasters = Enumerable.Range(0, s.Members.Count).Where(i => s.MemberChannel(i) == "全体广播").ToArray();
        c.Label("主动成员 (" + broadcasters.Length + ")", x, y + 48, left);
        for (int row = 0; row < Math.Min(3, broadcasters.Length); row++)
        {
            int i = broadcasters[row]; string status = s.MemberStatus(i);
            c.Dot(x + 5, y + 96 + row * 34, status == "发射中", status != "已禁言");
            c.Label(s.Members[i].Name, x + 20, y + 80 + row * 34, left - 20, 32);
        }
        c.Label("当前曲目", right, y + 48, rw, 24, 12);
        c.Label("开场进行曲 03:40", right, y + 80, rw);
        c.Meter(right, y + 116, rw, .38f); c.Label(s.Playback + " 01:23/03:40", right, y + 132, rw, 24, 12);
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
        string[] tracks = ["开场进行曲", "集结信号", "待命音乐"];
        for (int i = 0; i < 3; i++)
        {
            float yy = y + 362 + i * 34;
            var hit = c.Button("", x, yy, table, "track", tracks[i], 32, selected: s.SelectedTrack == tracks[i]); hit.Label = tracks[i];
            c.Label(tracks[i], x + 8, yy, table * .43f - 8, 32, 12); c.Label(i == 0 ? "03:40" : "02:10", x + table * .43f, yy, table * .18f, 32, 12);
            c.Label(i == 0 ? "8.4MB" : "4.2MB", x + table * .61f, yy, table * .18f, 32, 12); c.Label(i == 2 ? "未缓存" : "已缓存", x + table * .79f, yy, table * .21f, 32, 12);
        }
        c.Button("上传", x + w - 72, y + 362, 72, "modal", "upload"); c.Button("删除", x + w - 72, y + 404, 72, "click", "delete-track");
        c.Slider("音量", "volume", x, y + 486, w, 0, 100);
        c.Label("缓存占用 42/200MB", x, y + 532, w - 142, 30, 12); c.Button("清理未使用", x + w - 136, y + 532, 136, "click", "clear-unused");
    }
    static void Vr(Scene c, PrototypeState s, float x, float y, float w)
    {
        Heading(c, s.Target.Length > 0 ? "发射目标：" + s.Target : "无发射目标", x, y, w);
        bool switching = s.Target != "全体广播";
        c.Button("上一频道", x, y + 48, 76, "switch-channel", "prev", enabled: switching);
        c.Button("下一频道", x + 82, y + 48, 76, "switch-channel", "next", enabled: switching);
        c.Button("手动 PTT（按住）", x + 164, y + 48, w - 262, "ptt", enabled: !s.Emergency && s.Target.Length > 0, hold: true);
        c.Button("紧急静音", x + w - 92, y + 48, 92, "emergency", danger: true);
        float yy = y + 92;
        c.Box(x, yy, w, 126, null, Scene.Border);
        float cx = x + w * .5f, lx = x + w * .23f, rx = x + w * .77f;
        c.Line(cx, yy + 37, lx, yy + 88); c.Line(cx, yy + 37, rx, yy + 88);
        c.Circle(cx, yy + 32, 15); c.Circle(lx, yy + 90, 12); c.Circle(rx, yy + 90, 12);
        c.Label("HMD 有效", cx + 22, yy + 15, 104, 24, 12);
        c.Label("左手 有效", lx - 58, yy + 94, 100, 24, 12); c.Label("右手 无效", rx - 20, yy + 94, 100, 24, 12, Scene.Muted);
        c.Dot(lx - 74, yy + 106); c.Dot(rx - 32, yy + 106, false, false);
        c.Label("0.22m", lx - 24, yy + 43, 72, 24, 12);
        float top = y + 230, label = 58, cell = (w - label - 8) / 2;
        c.Label("四槽映射", x, top, label, 28, 12); c.Label("左手", x + label + 8, top, cell, 28, 12); c.Label("右手", x + label + cell + 16, top, cell - 8, 28, 12);
        for (int i = 0; i < 4; i++)
        {
            float row = top + 30 + i * 30;
            c.Label(new[] { "无键", "扳机", "握持", "组合" }[i], x, row, label, 28, 12);
            c.Dropdown("left-" + i, x + label, row, cell, 28); c.Dropdown("right-" + i, x + label + cell + 8, row, cell, 28);
        }
        c.Slider("进入距离", "enter", x, y + 390, w, .05f, .5f); c.Slider("退出距离", "exit", x, y + 422, w, .05f, .6f); c.Slider("去抖", "debounce", x, y + 454, w, 0, 300);
        c.Label("切台播报", x, y + 494, w, 24, 12);
        string[] options = ["关", "提示音", "简称", "全名", "提示音+简称"];
        float[] parts = [0, .12f, .30f, .46f, .62f, 1];
        for (int i = 0; i < 5; i++) c.Toggle(options[i], "", x + parts[i] * w, y + 522, (parts[i + 1] - parts[i]) * w - 2, selected: s.Choices["announce"] == options[i], action: "radio", value: "announce|" + options[i], round: true);
        c.Label("右手：追踪无效，麦克风已关闭", x, y + 568, w, 24, 12);
    }
    static void Admin(Scene c, PrototypeState s, float x, float y, float w)
    {
        Heading(c, "频道管理", x, y, w);
        float[] cols = [0, .28f, .49f, .70f, .84f];
        string[] titles = ["名称", "类型", "访问", "人数", "绑定数"];
        for (int i = 0; i < titles.Length; i++) c.Label(titles[i], x + cols[i] * w + 7, y + 46, (i == 4 ? .16f : cols[i + 1] - cols[i]) * w - 8, 24, 12);
        for (int i = 0; i < 3; i++)
        {
            float yy = y + 76 + i * 32;
            var hit = c.Button("", x, yy, w, "admin-channel", Channels[i], 32, selected: s.AdminChannel == Channels[i]); hit.Label = Channels[i];
            string[] cells = [Channels[i], i == 0 ? "broadcast" : "voice", i == 2 ? "restricted" : "public", s.ChannelCount(Channels[i]).ToString(), i == 0 ? "0" : "1"];
            for (int j = 0; j < 5; j++) c.Label(cells[j], x + cols[j] * w + 7, yy, (j == 4 ? .16f : cols[j + 1] - cols[j]) * w - 8, 32, 12);
        }
        c.Button("新建", x, y + 186, 84, "new-channel"); c.Button("编辑", x + 92, y + 186, 84, "edit-channel"); c.Button("删除", x + 184, y + 186, 84, "click", "delete-channel");
        c.Line(x, y + 232, x + w, y + 232);
        c.Label("绑定广播源", x, y + 244, w, 28);
        bool voice = s.AdminChannel != "全体广播";
        c.Toggle("全体广播", "binding-main", x, y + 280, w, voice); c.Toggle("训练广播", "binding-training", x, y + 312, w, voice);
        if (!voice) c.Label("广播频道不能绑定其它频道", x, y + 344, w, 24, 12, Scene.Muted);
        c.Line(x, y + 378, x + w, y + 378);
        c.Label("授权成员", x, y + 390, w * .45f, 28); c.Label("监听", x + w * .5f, y + 390, w * .22f, 28, 12); c.Label("发射", x + w * .75f, y + 390, w * .22f, 28, 12);
        for (int i = 0; i < Math.Min(6, s.Members.Count); i++)
        {
            float yy = y + 426 + i * 32;
            c.Label(s.Members[i].Name, x, yy, w * .45f, 28);
            c.Toggle("监听", "grant-" + i + "-listen", x + w * .5f, yy, w * .22f);
            c.Toggle("发射", "grant-" + i + "-tx", x + w * .75f, yy, w * .22f);
        }
    }
    static void Settings(Scene c, PrototypeState s, float x, float y, float w)
    {
        Heading(c, "设置", x, y, w);
        c.Label("音频输入", x, y + 48, 80, 30, 12); c.Dropdown("input", x + 90, y + 48, w - 90);
        c.Label("音频输出", x, y + 90, 80, 30, 12); c.Dropdown("output", x + 90, y + 90, w - 90);
        c.Button("测试音", x, y + 134, 92, "click", "tone"); c.Slider("音量", "volume", x, y + 180, w, 0, 100);
        c.Slider("缓存上限", "cache", x, y + 230, w, 50, 1000);
        c.Button("立即清理", x, y + 270, 112, "click", "clear-cache");
        c.Toggle("记住密码", "remember", x, y + 328, w / 3); c.Toggle("自动登录", "auto", x + w / 3, y + 328, w / 3); c.Toggle("开机自启", "startup", x + w * 2 / 3, y + 328, w / 3);
        c.Line(x, y + 372, x + w, y + 372);
        c.Label("快捷键", x, y + 388, w, 28);
        string[] keys = ["PTT", "紧急静音", "上一台", "下一台"], values = ["空格", "F12", "[", "]"];
        for (int i = 0; i < 4; i++) { c.Label(keys[i], x, y + 426 + i * 28, w / 2, 28, 12); c.Label(values[i], x + w / 2, y + 426 + i * 28, w / 2, 28, 12); }
        c.Button("保存", x, y + 560, 84, "click", "save-settings"); c.Button("取消", x + 92, y + 560, 84, "click", "cancel-settings"); c.Button("退出登录", x + w - 112, y + 560, 112, "logout");
    }
    static void Modal(Scene c, PrototypeState s)
    {
        // Only the top modal receives input; the mask blocks every background control.
        c.Hits.Clear(); c.Box(0, 0, c.Width, c.Height - 28, System.Drawing.Color.FromArgb(225, 225, 225));
        float w = Math.Min(560, c.Width - 64), h = s.Modal is "login" or "edit" ? 520 : s.Modal == "upload" ? 340 : 260;
        float x = (c.Width - w) / 2, y = (c.Height - 28 - h) / 2;
        c.Box(x, y, w, h, Scene.Background, Scene.Border);
        string title = s.Modal switch { "login" => "登录", "edit" => "频道编辑", "confirm" => "处罚确认", "upload" => "BGM 上传", "error" => "错误详情", _ => "连接已断开" };
        c.Label(title, x + 20, y + 16, w - 120, 32, 20);
        c.Button("关闭", x + w - 80, y + 16, 60, "close"); c.Line(x + 20, y + 60, x + w - 20, y + 60);
        float xx = x + 20, ww = w - 40;
        switch (s.Modal)
        {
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
                c.Button("连接测试", xx, y + h - 54, 112, "test"); c.Button("连接", xx + ww - 100, y + h - 54, 100, "connect");
                break;
            case "edit":
                c.Field("名称", "channel-name", xx, y + 76, ww);
                c.Label("类型", xx, y + 154, 60, 28, 12);
                c.Toggle("voice", "", xx + 76, y + 154, 160, selected: s.Choices["kind"] == "voice", action: "radio", value: "kind|voice");
                c.Toggle("broadcast", "", xx + 260, y + 154, 200, selected: s.Choices["kind"] == "broadcast", action: "radio", value: "kind|broadcast");
                c.Label("访问", xx, y + 198, 60, 28, 12);
                c.Toggle("public", "", xx + 76, y + 198, 160, selected: s.Choices["access"] == "public", action: "radio", value: "access|public");
                c.Toggle("restricted", "", xx + 260, y + 198, 200, selected: s.Choices["access"] == "restricted", action: "radio", value: "access|restricted");
                c.Field("描述", "description", xx, y + 250, ww); c.Field("软容量（数字）", "capacity", xx, y + 328, ww);
                c.Button("保存", xx + ww - 184, y + h - 54, 84, "close"); c.Button("取消", xx + ww - 92, y + h - 54, 92, "close");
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
                c.Label("原因：示例服务器不可用。", xx, y + 128, ww);
                c.Button("复制", xx + ww - 184, y + h - 54, 84, "click", "copy"); c.Button("关闭", xx + ww - 92, y + h - 54, 92, "close");
                break;
            case "disconnect":
                c.Label("连接已断开", xx, y + 84, ww, 36, 20);
                c.Label("请选择重连或退出。", xx, y + 132, ww, 28, 12);
                c.Button("重连", xx + ww - 184, y + h - 54, 84, "reconnect"); c.Button("退出", xx + ww - 92, y + h - 54, 92, "logout");
                break;
        }
    }
    static void Menu(Scene c, PrototypeState s)
    {
        c.Hits.Clear();
        float w = 208, h = s.MenuItems.Count * 32;
        float x = Math.Clamp(s.MenuAt.X, 4, c.Width - w - 4), y = Math.Clamp(s.MenuAt.Y, 44, c.Height - 32 - h);
        c.Box(x - 2, y - 2, w + 4, h + 4, Scene.Background, Scene.Border);
        for (int i = 0; i < s.MenuItems.Count; i++)
        {
            var item = s.MenuItems[i]; c.Button(item.Text, x, y + i * 32, w, item.Action, item.Value, 32, item.Enabled);
        }
    }
}
