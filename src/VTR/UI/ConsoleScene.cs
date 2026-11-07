using System;
using System.Linq;
using System.Drawing;
namespace VTR.UI;
// App shell: authentication gates every workspace. Only the active workspace is composed.
public static class ConsoleScene
{
    static readonly string[] Pages={"lobby","vr","members","bgm","settings","admin"};
    static readonly string[] Titles={"通信大厅","VR 控制","在线成员","BGM 曲库","设备设置","频道管理"};
    public static string TxName(ViewState s)=>s.Channels.FirstOrDefault(a=>a.Id==s.Tx)?.Name??"未选择";
    public static void Draw(Scene c,ViewState s)
    {
        float w=c.Width,h=c.Height;
        c.Label("VTR",20,14,70,36,28,Scene.Accent); c.Label("虚拟战术无线电",100,14,280,30,17);
        c.Label("TACTICAL RADIO / OPERATIONS",100,43,300,16,9,Scene.Muted);
        if(!s.Connected) { Login(c,s); return; }
        c.Label(s.Callsign+(s.Admin?" · 管理员":" · 成员"),w-290,15,270,28,12,Scene.Accent);
        c.Button("断开连接",w-130,48,110,"disconnect",h:26);
        for(int i=0;i<Pages.Length;i++) if(i!=5||s.Admin) c.Button(Titles[i],20+i*121,86,113,"page",Pages[i],!s.Busy,s.Page==Pages[i]||(i==0&&s.Page=="broadcast"));
        c.Label(s.Busy?"正在处理…":s.Message,20,126,w-40,24,11,Scene.Secondary);
        float y=162,b=h-52;
        Channels(c,s,16,y,206,b-y);
        float x=240,m=w-494;
        c.Box(x,y,m,b-y,Scene.Panel);
        string page=s.Page=="manage"?"admin":s.Page;
        int index=Array.IndexOf(Pages,page);
        c.Label(s.Exclusive&&page is "lobby" or "broadcast"?"广播中 · 独占":index>=0?Titles[index]:"通信大厅",x+18,y+12,m-36,36,22,s.Exclusive?Scene.Accent:Scene.Text);
        c.Line(x+18,y+58,x+m-18,y+58,Scene.Border);
        float cy=y+78;
        switch(page)
        {
            case "vr": Vr(c,s,x+18,cy,m-36); break;
            case "members": Members(c,s,x+18,cy,m-36,b-cy); break;
            case "bgm": Bgm(c,s,x+18,cy,m-36); break;
            case "settings": Settings(c,s,x+18,cy,m-36); break;
            case "admin" when s.Admin: Admin(c,s,x+18,cy,m-36); break;
            default: Lobby(c,s,x+18,cy,m-36); break;
        }
        float rx=w-236;
        c.Box(rx,y,220,b-y,Scene.Panel); c.Label("现场成员",rx+14,y+14,192,30,15);
        int n=0; foreach(var member in s.Members.Take(4)) { float my=y+62+n++*46; c.Button(member.Name,rx+12,my,196,"member",member.Id,primary:s.SelectedMember==member.Id,h:36); c.Dot(rx+192,my+18,3,member.Muted?Scene.Danger:member.Speaking?Scene.Accent:Scene.Muted); }
        c.Line(rx+14,y+267,rx+206,y+267,Scene.Border);
        c.Label("广播音轨",rx+14,y+282,192,28,15); c.Label(s.Tracks.FirstOrDefault(t=>t.Id==s.Track)?.Name??"尚未选择音轨",rx+14,y+322,192,30,11);
        c.Label(s.Playback+" · "+s.Progress,rx+14,y+359,192,24,10,Scene.Secondary);
        c.Box(rx+14,y+396,192,4,Scene.Border); c.Box(rx+14,y+396,192*s.Position,4,Scene.Accent);
        c.Button("打开 BGM",rx+14,b-47,192,"page","bgm");
        c.Box(0,h-34,w,34,Scene.Panel); c.Dot(20,h-17,3,Scene.Accent);
        c.Label(s.Status+"  /  "+TxName(s),32,h-33,285,32,11); c.Label("延迟 "+s.Latency+"    PTT "+s.PttSource,325,h-33,370,32,11,Scene.Secondary);
        c.Label(s.Emergency?"紧急静音":s.Demo?"演示数据 · 未连接服务":"LIVE",w-230,h-33,210,32,11,s.Emergency?Scene.Danger:Scene.Muted);
    }
    static void Login(Scene c,ViewState s)
    {
        float x=(c.Width-500)/2,y=112,w=500;
        c.Label("连接你的行动现场",x,y,w,44,27); c.Label("SERVER CONNECTION",x,y+48,w,24,10,Scene.Accent);
        c.Field("控制服务器地址",s.Server,x,y+90,360,"server"); c.Button("检测认证",x+372,y+113,128,"test",enabled:!s.Busy);
        c.Field("呼号",s.Callsign,x,y+157,w,"callsign");
        for(int i=0;i<3;i++) c.Button(new[]{"匿名","令牌","账号"}[i],x+i*170,y+229,160,"auth",i.ToString(),s.AuthKnown&&s.Auth[i]&&!s.Busy,s.AuthMode==i);
        if(s.AuthMode==2) { c.Field("用户名",s.Username,x,y+283,240,"username"); c.Field("密码",s.Secret,x+260,y+283,240,"secret",true); }
        else if(s.AuthMode==1) c.Field("身份令牌",s.Secret,x,y+283,w,"secret",true);
        else c.Label("匿名加入 · 广播仅可被动收听",x,y+294,w,32,12,Scene.Secondary);
        c.Button((s.Remember?"● ":"□ ")+"记住凭据",x,y+357,240,"remember"); c.Button((s.AutoLogin?"● ":"□ ")+"自动登录",x+260,y+357,240,"auto",enabled:s.Remember);
        c.Label(s.Message,x,y+404,w,32,11,Scene.Danger);
        c.Button(s.Busy?"连接中…":"连接并进入大厅 →",x,y+452,w,"connect",enabled:!s.Busy&&s.AuthKnown&&s.Auth[s.AuthMode],primary:true,h:42);
    }
    static void Channels(Scene c,ViewState s,float x,float y,float w,float h)
    {
        c.Label("频道 / CHANNELS",x+10,y+10,w-20,30,12,Scene.Secondary);
        int count=Math.Max(1,(int)((h-95)/69)),i=0;
        foreach(var a in s.Channels.Skip(s.ChannelOffset).Take(count)) { float ry=y+52+i++*69; c.Button("",x,ry,w,"channel",a.Id,primary:a.Id==s.Selected,h:61); c.Label(a.Name,x+10,ry+5,w-20,25,13); c.Label((a.Kind=="broadcast"?"广播":"通话")+" · "+a.Count+"人 · "+(a.Id==s.Tx?"发射":a.Joined?"收听":"未加入"),x+10,ry+33,w-20,20,10,a.Id==s.Tx?Scene.Accent:Scene.Muted); }
        c.Button("↑",x,y+h-32,32,"channels-up",enabled:s.ChannelOffset>0,h:26); c.Label("双击加入 / 右键操作",x+39,y+h-32,w-78,26,9,Scene.Muted); c.Button("↓",x+w-32,y+h-32,32,"channels-down",enabled:s.ChannelOffset+count<s.Channels.Count,h:26);
    }
    static void Lobby(Scene c,ViewState s,float x,float y,float w)
    {
        var ch=s.Channels.FirstOrDefault(a=>a.Id==s.Selected);
        c.Label("当前发射目标",x,y,w,24,11,Scene.Secondary); c.Label(TxName(s),x,y+36,w,48,30,Scene.Accent);
        c.Meter(x,y+107,w,s.MicLevel); c.Label(s.Exclusive?"广播独占中，其他频道加入收听已禁用":"多频道收听 · 单一发射目标",x,y+133,w,30,12,Scene.Secondary);
        c.Label("已选频道 / "+(ch?.Name??"无"),x,y+189,w,30,15); c.Label(ch?.Detail??"请选择左侧频道",x,y+226,w,30,12,Scene.Secondary);
        c.Button("加入并设为主频道",x,y+275,w,"join-selected",enabled:ch?.Transmit==true&&!s.Busy,primary:true);
        c.Button(s.Talking?"● 发射中 · 松开结束":"按住发射 · SPACE",x,y+324,w,"ptt",enabled:!s.Emergency&&s.Tx.Length>0&& !s.Channels.Any(a=>a.Id==s.Tx&&a.Muted),primary:true,h:52,hold:true);
        c.Button(s.Emergency?"解除紧急静音":"紧急静音 · F12",x,y+395,w,"emergency");
    }
    static void Vr(Scene c,ViewState s,float x,float y,float w)
    {
        c.Controller(x,y+6,170,145,s); c.Label(s.VrStatus,x+185,y,w-185,40,11,Scene.Accent);
        c.Label("左 "+s.LeftDistance+" / 右 "+s.RightDistance,x+185,y+50,w-185,30,11);
        c.Button((s.Left?"● ":"□ ")+"左手",x+185,y+95,80,"left"); c.Button((s.Right?"● ":"□ ")+"右手",x+275,y+95,80,"right");
        c.Button((s.MappingEnabled?"● ":"□ ")+"四槽映射（即时生效）",x,y+166,w,"mapping-enabled");
        string[] slots={"无键","扳机","握持","组合"},actions={"无","PTT","下一频道","上一频道"};
        for(int i=0;i<4;i++) c.Button(slots[i]+" → "+actions[s.Mapping[i]],x+(i%2)*(w+12)/2,y+211+(i/2)*43,(w-12)/2,"mapping",i.ToString());
        c.Field("进入 / m",s.Enter.ToString("0.00"),x,y+305,(w-24)/3,"enter"); c.Field("退出 / m",s.Exit.ToString("0.00"),x+(w+12)/3,y+305,(w-24)/3,"exit"); c.Field("去抖 / ms",s.Debounce.ToString(),x+2*(w+12)/3,y+305,(w-24)/3,"debounce");
        c.Button("反馈："+new[]{"关闭","提示音","简称","全名","提示音 + 简称"}[s.Feedback],x,y+390,w,"feedback");
    }
    static void Members(Scene c,ViewState s,float x,float y,float w,float h)
    {
        c.Label("呼号 / 语音电平 / 状态",x,y,w,25,11,Scene.Secondary); int count=Math.Max(1,(int)((h-85)/65)),i=0;
        foreach(var a in s.Members.Skip(s.MemberOffset).Take(count)) { float ry=y+40+i++*65; c.Button(a.Name,x,ry,w,"member",a.Id,primary:s.SelectedMember==a.Id,h:55); c.Meter(x+w*.49f,ry+12,w*.23f,a.Speaking?.7f:0); c.Label(a.Muted?"已禁言":a.Speaking?"说话中":"在线",x+w*.76f,ry+9,w*.22f,30,11,a.Muted?Scene.Danger:Scene.Accent); }
        c.Button("↑",x,y+h-33,40,"members-up",enabled:s.MemberOffset>0,h:26); c.Button("↓",x+50,y+h-33,40,"members-down",enabled:s.MemberOffset+count<s.Members.Count,h:26); c.Label(s.Admin?"右键成员管理":"成员语音状态",x+105,y+h-33,w-105,26,11,Scene.Muted);
    }
    static void Bgm(Scene c,ViewState s,float x,float y,float w)
    {
        c.Button("广播源："+(s.Channels.FirstOrDefault(a=>a.Id==s.BgmChannel)?.Name??"选择"),x,y,w,"bgm-channel");
        int i=0; foreach(var t in s.Tracks.Skip(s.TrackOffset).Take(3)) c.Button(t.Name,x,y+57+i++*43,w,"track",t.Id,primary:t.Id==s.Track);
        c.Button("↑",x+w-82,y+193,36,"tracks-up",enabled:s.TrackOffset>0,h:24); c.Button("↓",x+w-36,y+193,36,"tracks-down",enabled:s.TrackOffset+3<s.Tracks.Count,h:24);
        c.Label(s.Playback+" · "+s.Progress,x,y+230,w,26,12); c.Box(x,y+269,w,5,Scene.Border); c.Box(x,y+269,w*s.Position,5,Scene.Accent);
        string[] labels={"播放","暂停","继续","停止"},acts={"play","pause","resume","stop"}; bool[] enabled={s.Track.Length>0&&s.Playback=="stopped",s.Playback=="playing",s.Playback=="paused",s.Playback!="stopped"};
        for(i=0;i<4;i++) c.Button(labels[i],x+i*(w+8)/4,y+295,(w-24)/4,acts[i],enabled:s.BgmControl&&enabled[i],primary:enabled[i]);
        c.Button((s.Loop?"● ":"□ ")+"循环",x,y+341,100,"loop",enabled:s.BgmControl); c.Button("音量 "+(int)(s.Volume*100)+"%",x+112,y+341,120,"volume");
        if(s.Admin) { c.Button("上传音频",x,y+395,(w-12)/2,"upload"); c.Button("删除音频",x+(w+12)/2,y+395,(w-12)/2,"delete-track",enabled:s.Track.Length>0); }
    }
    static void Settings(Scene c,ViewState s,float x,float y,float w)
    {
        c.Button("输入："+s.Input,x,y,w,"input"); c.Meter(x,y+48,w,s.MicLevel); c.Button("输出："+s.Output,x,y+80,w,"output"); c.Button("播放测试音",x,y+126,w,"tone");
        c.Label("本地缓存  "+s.Cache,x,y+192,w,30,15); c.Button("清理未使用缓存",x,y+240,w,"clear-cache");
        c.Label("快捷键",x,y+299,w,25,15); c.Label("SPACE  按住发射     F12  紧急静音",x,y+336,w,30,12,Scene.Secondary); c.Button(s.Emergency?"解除紧急静音":"紧急静音 · F12",x,y+395,w,"emergency");
    }
    static void Admin(Scene c,ViewState s,float x,float y,float w)
    {
        c.Field("频道名称",s.EditName,x,y,w-110,"edit-name"); c.Button("新建",x+w-98,y+23,98,"new-channel");
        c.Button("类型："+s.EditKind,x,y+77,(w-12)/2,"edit-kind",enabled:s.EditId.Length==0); c.Button("访问："+s.EditAccess,x+(w+12)/2,y+77,(w-12)/2,"edit-access");
        c.Field("描述",s.EditDescription,x,y+130,w,"edit-description"); c.Field("标签（逗号分隔）",s.EditTags,x,y+204,w,"edit-tags");
        c.Button("绑定广播："+s.EditBindings,x,y+286,w,"bindings",enabled:s.EditKind=="voice"); c.Label("右键左侧频道 → 管理此频道，载入编辑",x,y+337,w,30,11,Scene.Muted);
        c.Button("保存频道",x,y+395,(w-12)/2,"save-channel",primary:true); c.Button("删除频道",x+(w+12)/2,y+395,(w-12)/2,"delete-channel",enabled:s.EditId.Length>0);
    }
}
