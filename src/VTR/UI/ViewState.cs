using System;
using System.Collections.Generic;
namespace VTR.UI
{
    // Plain view data: the renderer has no networking, hardware or service dependencies.
    public sealed class ChannelRow
    {
        public string Id = "", Name = "", Kind = "voice", Access = "public", Detail = "";
        public bool Listen, Transmit, Joined, Muted;
        public int Count;
    }
    public sealed class MemberRow
    {
        public string Id = "", Name = "", Channel = "", ChannelId = "";
        public bool Speaking, Muted;
    }
    public sealed class TrackRow { public string Id = "", Name = ""; public long Bytes; }
    public sealed class ViewState
    {
        public string SelectedMember = "";
        public string Page = "login", Status = "未连接", Message = "输入服务器地址后检测认证方式", Server = "", Callsign = "", Tx = "", Selected = "";
        public bool Connected, Admin, Exclusive, Emergency, Talking, Busy, Demo, AuthKnown;
        public bool[] Auth = { false, false, false };
        public int AuthMode, Mode = 1, Feedback = 3, Debounce = 80;
        public double Enter = .20, Exit = .28;
        public bool Left = true, Right = true, MappingEnabled = true;
        public int[] Mapping = { 0, 1, 2, 0 };
        public string VrStatus = "等待 SteamVR", LeftDistance = "--", RightDistance = "--", PttSource = "无", Latency = "--", Memory = "--";
        public bool Trigger, Grip;
        public float MicLevel;
        public List<ChannelRow> Channels = new List<ChannelRow>();
        public List<MemberRow> Members = new List<MemberRow>();
        public List<TrackRow> Tracks = new List<TrackRow>();
        public string BgmChannel = "", Track = "", Playback = "stopped", Progress = "00:00 / --:--", Cache = "0 MB / 200 MB", CacheReason = "", Input = "系统默认", Output = "系统默认";
        public bool Loop, BgmControl;
        public float Position, Volume = .8f;
        public bool Remember = true, AutoLogin;
        public string Username = "", Secret = "", EditId = "", EditName = "", EditKind = "voice", EditAccess = "public", EditDescription = "", EditTags = "", EditBindings = "", GrantUser = "";
        public bool GrantListen, GrantTransmit;
        public string ShortName = "", Records = "尚无处罚记录";
        public int ChannelOffset, MemberOffset, TrackOffset;
        public static ViewState Fixture(string page)
        {
            var s = new ViewState { Page = page, Demo = true, Connected = true, Admin = true, AuthKnown = true,
                Status = "已连接 · 演示", Server = "https://radio.example.com", Callsign = "猎鹰 01", Tx = "green", Selected = "green",
                Message = "演示数据 · 所有硬件与交互行为待实机验证", VrStatus = "HMD / 左右手追踪正常", LeftDistance = "24 cm", RightDistance = "18 cm",
                PttSource = "VR · 扳机", Latency = "34 ms", Memory = "128 MB", MicLevel = .62f,
                BgmChannel = "director", BgmControl = true, Track = "night", Playback = "paused", Progress = "02:14 / 06:20", Position = .35f,
                Cache = "48.2 MB / 200 MB", Input = "麦克风 · USB Audio", Output = "耳机 · USB Audio", ShortName = "绿队",
                EditName = "绿队", EditDescription = "小队战术通信与行动协调", EditTags = "战术,小队", EditBindings = "director", EditId = "green",
                GrantUser = "operator-02", Records = "禁言：白桦 · 服务器范围；封禁：无" };
            s.Auth = new[] { true, true, true };
            s.Channels.AddRange(new[] {
                new ChannelRow { Id="green", Name="绿队", Listen=true, Transmit=true, Joined=true, Count=4, Detail="小队战术通信与行动协调" },
                new ChannelRow { Id="command", Name="指挥频道", Listen=true, Transmit=true, Joined=true, Count=8 },
                new ChannelRow { Id="red", Name="红队", Listen=true, Count=5 },
                new ChannelRow { Id="director", Name="导演部广播", Kind="broadcast", Access="restricted", Listen=true, Transmit=true, Count=3 },
                new ChannelRow { Id="public", Name="玩家指挥广播", Kind="broadcast", Access="restricted", Listen=true, Transmit=true, Count=2 } });
            s.Members.AddRange(new[] {
                new MemberRow { Id="self", Name="猎鹰 01（我）", Channel="绿队", ChannelId="green", Speaking=true },
                new MemberRow { Id="eagle", Name="鹰眼", Channel="绿队", ChannelId="green", Speaking=true },
                new MemberRow { Id="cat", Name="老猫", Channel="指挥频道", ChannelId="command" },
                new MemberRow { Id="birch", Name="白桦", Channel="绿队", ChannelId="green", Muted=true } });
            s.Tracks.AddRange(new[] { new TrackRow {Id="night",Name="Night patrol · 夜间巡逻.wav",Bytes=12800000}, new TrackRow {Id="brief",Name="行动简报.mp3",Bytes=4200000}, new TrackRow {Id="ambient",Name="林地环境.mp3",Bytes=8600000} });
            if (page == "broadcast") { s.Exclusive=true; s.Tx="director"; s.Selected="director"; foreach(var c in s.Channels) c.Joined=c.Id==s.Tx; }
            if (page == "login") { s.Message="服务器已响应 · 请选择认证方式后连接"; s.Connected=false; s.Status="待连接"; s.AuthMode=2; s.Username="operator"; s.Secret="demo"; }
            return s;
        }
    }
}
