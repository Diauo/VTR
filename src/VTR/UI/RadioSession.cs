using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using VTR.Config;
using VTR.Services;
namespace VTR.UI;

// UI coordinator: service callbacks are marshalled by the form; actions never mutate authority optimistically.
internal sealed class RadioSession : IAsyncDisposable
{
    public ViewState View { get; } = new();
    public AppConfig Config { get; } = AppConfig.Load();
    public ControlClient Control { get; } = new();
    public AudioService Audio { get; } = new();
    public RoomVoice Voice { get; } = new();
    public VrInputService Vr { get; } = new();
    public PttController Ptt { get; } = new();
    public InputMapping Mapping { get; } = new();
    readonly ChannelFeedback feedback = new();
    readonly Dictionary<string,BgmService> music = new();
    readonly ConcurrentDictionary<string,DateTime> activity = new();
    readonly object inputGate = new();
    VrSnapshot raw = new(false,float.NaN,float.NaN,false,false,false,false,0,0,"等待 SteamVR");
    bool keyboard, mouse, disposed;
    DateTime playbackReceived;
    long playbackRevision=-1;
    string playbackChannel="";
    long version = -1;
    public Action<Action> Dispatch = a => a();
    public event Action? Changed;
    public IEnumerable<string> MusicIds => music.Keys;
    public BgmService? CurrentMusic => music.GetValueOrDefault(View.BgmChannel);
    public RadioSession()
    {
        View.Server=Config.ServerApi; View.Callsign=Config.Callsign; View.AuthMode=Math.Clamp(Config.AuthMode,0,2);
        View.Remember=Config.RememberLogin; View.AutoLogin=Config.AutoLogin;
        var secret=Config.AuthSecret;
        if(View.AuthMode==2) { var split=secret.IndexOf(':'); if(split>=0) { View.Username=secret[..split]; View.Secret=secret[(split+1)..]; } }
        else View.Secret=secret;
        LoadPreferences();
        Audio.FrameReady += Voice.PushMicFrame;
        Audio.MicLevel += v => View.MicLevel=v;
        Voice.RemoteStarted += (key,_)=>Audio.AddRemote(key);
        Voice.RemoteEnded += key=> { Audio.RemoveRemote(key); activity.TryRemove(key,out _); };
        Voice.RemoteAudio += (key,pcm)=> { Audio.PushRemote(key,pcm); if(pcm.Any(v=>Math.Abs((int)v)>350)) activity[key]=DateTime.UtcNow; };
        Voice.ConnectionLost += ()=> { Safety("媒体断线"); Dispatch(()=> { View.Status="重连中"; Notify(); }); };
        Voice.Log += message=>Dispatch(()=> { View.Message=message; Notify(); });
        Ptt.Changed += on=> { Voice.SetTalking(on); View.Talking=on; };
        Vr.Updated += snapshot=> { lock(inputGate) raw=snapshot; };
        Mapping.Switch += direction=>Dispatch(()=> { if(!View.Busy) _=Guard(()=>SwitchAsync(direction)); });
    }
    public void Notify() => Changed?.Invoke();
    public void LoadPreferences()
    {
        View.Mode=Math.Clamp(Config.PttMode,0,3); View.Enter=Config.OnM; View.Exit=Config.OffM; View.Debounce=Config.DebounceMs;
        View.Left=Config.LeftHand; View.Right=Config.RightHand; View.MappingEnabled=Config.MappingEnabled;
        View.Mapping=Config.Mapping.ToArray(); View.Feedback=Math.Clamp(Config.Feedback,0,4);
        ConfigurePtt();
    }
    void ConfigurePtt()
    {
        Ptt.OnThresholdM=View.Enter; Ptt.OffThresholdM=View.Exit; Ptt.DebounceMs=View.Debounce;
        Ptt.TriggerMode=View.MappingEnabled?PttTrigger.Distance:(PttTrigger)View.Mode; Mapping.LeftEnabled=View.Left; Mapping.RightEnabled=View.Right;
        Mapping.Actions=View.Mapping.Select(x=>(InputAction)x).ToArray();
    }
    public void Tick()
    {
        VrSnapshot r; lock(inputGate) r=raw;
        View.VrStatus=r.Status; View.LeftDistance=float.IsFinite(r.LeftDist)?$"{r.LeftDist*100:0} cm":"未追踪"; View.RightDistance=float.IsFinite(r.RightDist)?$"{r.RightDist*100:0} cm":"未追踪";
        View.Trigger=r.LeftTrigger||r.RightTrigger; View.Grip=r.LeftGrip||r.RightGrip;
        bool manual=keyboard||mouse;
        Ptt.ObserveSafety(r,manual);
        var tx=View.Channels.FirstOrDefault(c=>c.Id==View.Tx);
        Ptt.Enabled=View.Connected&&!View.Emergency&&tx is { Transmit:true, Muted:false }&&Voice.PublisherReady;
        Ptt.ManualPtt=manual;
        var enabled=r with { LeftDist=View.Left?r.LeftDist:float.NaN, RightDist=View.Right?r.RightDist:float.NaN };
        var mapped=View.MappingEnabled?Mapping.Evaluate(enabled,View.Enter,View.Exit,Ptt.IsOn):enabled;
        // Mapped PTT respects the same distance debounce; legacy trigger modes remain independently selectable.
        var sample=View.MappingEnabled?mapped with { LeftTrigger=float.IsFinite(mapped.LeftDist), RightTrigger=float.IsFinite(mapped.RightDist), LeftGrip=float.IsFinite(mapped.LeftDist), RightGrip=float.IsFinite(mapped.RightDist) }:enabled;
        Ptt.Update(sample);
        View.PttSource=View.Talking?(mouse?"鼠标":keyboard?"键盘":"VR"):Ptt.State==PttState.SAFE_OFF?"SAFE_OFF · 松开重按":"无";
        View.Memory=$"{Environment.WorkingSet/1048576} MB";
        foreach(var m in View.Members) m.Speaking=activity.TryGetValue(m.ChannelId+"|"+m.Id,out var last)&&DateTime.UtcNow-last<TimeSpan.FromMilliseconds(400);
        foreach(var pair in music) { pair.Value.SetDucked(BgmDucking.ShouldDuck(pair.Key,View.Talking,View.Tx,activity,DateTime.UtcNow)); pair.Value.UpdateVolume(); }
        UpdateMusic();
        Notify();
    }
    public void Hold(bool held,bool isMouse) { if(isMouse) mouse=held; else keyboard=held; }
    public void ReleaseFocus() { keyboard=mouse=false; Ptt.ManualPtt=false; }
    public void Safety(string reason) { Ptt.ForceOff(reason); Voice.SetTalking(false); Mapping.Reset(); }
    public void Emergency() { View.Emergency=!View.Emergency; Safety("紧急静音切换"); Notify(); }
    public async Task Guard(Func<Task> task)
    {
        if(View.Busy||disposed) return;
        View.Busy=true; Notify();
        try { await task(); }
        catch(Exception ex)
        {
            View.Message=ex is HttpRequestException?"网络失败："+ex.Message:ex.Message;
            Safety("操作失败");
            if(ex is ControlClient.ApiException { StatusCode:401 }||ex.Message.Contains("会话已失效")) await DisconnectAsync();
            else if(ex.Message.Contains("需要服务器管理员")) { View.Admin=false; if(View.Page is "manage" or "admin") View.Page="lobby"; }
            else if(View.Connected) View.Status="操作失败 / 请检查连接";
        }
        finally { View.Busy=false; Notify(); }
    }
    public async Task TestAsync()
    {
        if(!Uri.TryCreate(View.Server,UriKind.Absolute,out var uri)||uri.Scheme is not ("http" or "https")) throw new ArgumentException("请输入有效的 HTTP / HTTPS 服务器地址");
        if(View.Connected&&Control.BaseUrl!=View.Server.TrimEnd('/')) await DisconnectAsync();
        Control.BaseUrl=View.Server.TrimEnd('/'); View.AuthKnown=false;
        var sw=Stopwatch.StartNew(); var info=await Control.ServerInfoAsync(); View.Latency=$"{sw.ElapsedMilliseconds} ms";
        View.Auth=new[]{info.AuthModes.Anon,info.AuthModes.Token,info.AuthModes.Account}; View.AuthKnown=true;
        if(!View.Auth[View.AuthMode]) View.AuthMode=Array.FindIndex(View.Auth,x=>x);
        if(View.AuthMode<0) { View.AuthMode=0; throw new InvalidOperationException("服务器已关闭全部认证方式"); }
        View.Message=$"服务器可达：{info.Name} · 请选择开放的认证方式";
    }
    public async Task ConnectAsync()
    {
        if(View.Connected) await DisconnectAsync();
        await TestAsync();
        if(string.IsNullOrWhiteSpace(View.Callsign)) throw new ArgumentException("请输入呼号");
        View.Status="连接中";
        var joined=View.AuthMode switch { 1=>await Control.JoinTokenAsync(View.Secret,View.Callsign), 2=>await Control.JoinAccountAsync(View.Username,View.Secret,View.Callsign), _=>await Control.JoinAnonAsync(View.Callsign) };
        View.Connected=true; View.Admin=Control.IsAdmin; View.Status="已连接"; View.Callsign=joined.Callsign; View.Page="lobby";
        Config.ServerApi=Control.BaseUrl; Config.Callsign=View.Callsign; Config.AuthMode=View.AuthMode; Config.RememberLogin=View.Remember; Config.AutoLogin=View.AutoLogin;
        Config.AuthSecret=View.AuthMode==2?View.Username+":"+View.Secret:View.AuthMode==1?View.Secret:""; Config.Save();
        try { ConfigureAudio(); Vr.Start(); await RefreshAsync(); }
        catch { await DisconnectAsync(); throw; }
        View.Message="单击查看 · 双击加入并发射 · 右键管理收听";
    }
    public void ConfigureAudio()
    {
        Safety("音频设备切换"); Audio.StopCapture(); Audio.StopPlayback();
        Audio.InputDeviceNumber=Config.Input; Audio.OutputDeviceNumber=Config.Output;
        Audio.StartPlayback(); Audio.StartCapture();
        View.Input=DeviceName(AudioService.InputDevices(),Config.Input); View.Output=DeviceName(AudioService.OutputDevices(),Config.Output);
        foreach(var bgm in music.Values) bgm.ConfigureOutput(Config.Output);
    }
    static string DeviceName(string[] names,int number)=>number>=0&&number<names.Length?names[number]:"系统默认";
    public async Task RefreshAsync()
    {
        if(!View.Connected) return;
        var sw=Stopwatch.StartNew();
        var state=await Control.SessionChannelsAsync();
        var channels=await Control.RefreshChannelsAsync();
        View.Latency=$"{sw.ElapsedMilliseconds} ms";
        var prior=View.Tx; bool wasMuted=View.Channels.Any(c=>c.Id==View.Tx&&c.Muted);
        View.Tx=state.TxChannelId??""; View.Exclusive=state.Channels.Any(c=>c.Kind=="broadcast");
        View.Channels=channels.Select(c=>new ChannelRow {Id=c.Id,Name=c.Name,Kind=c.Kind,Access=c.Access,Listen=c.CanListen,Transmit=c.CanTransmit,Joined=state.Channels.Any(a=>a.Id==c.Id),Muted=state.Channels.Any(a=>a.Id==c.Id&&a.Muted)}).ToList();
        if(prior!=View.Tx||wasMuted!=View.Channels.Any(c=>c.Id==View.Tx&&c.Muted)) Safety("目标或禁言状态改变");
        if(View.Selected.Length==0) View.Selected=View.Tx.Length>0?View.Tx:channels.FirstOrDefault()?.Id??"";
        var anchor=state.Channels.FirstOrDefault(c=>c.Id==View.Tx)??state.Channels.FirstOrDefault();
        if(anchor!=null) await ApplyAsync(await Control.JoinChannelAsync(anchor.Id));
        else { await Voice.LeaveAllAsync(); await SetMusicAsync(Array.Empty<string>()); }
        var members=await Control.MembersAsync();
        View.Members=members.Select(m=>new MemberRow {Id=m.Identity,Name=m.Name,Channel=m.ChannelName,ChannelId=m.ChannelId,Muted=m.Identity==Control.Identity&&state.Channels.Any(c=>c.Muted)}).ToList();
        foreach(var ch in View.Channels) ch.Count=View.Members.Count(m=>m.ChannelId==ch.Id);
        if(View.Admin)
        {
            try
            {
                var admin=await Control.AdminStateAsync();
                foreach(var row in admin.GetProperty("online").EnumerateArray())
                {
                    string id=row.GetProperty("identity").GetString()??"";
                    foreach(var m in View.Members.Where(m=>m.Id==id)) m.Muted=row.TryGetProperty("muted",out var muted)&&muted.GetBoolean();
                }
                View.Records=$"服务器记录：禁言 {admin.GetProperty("mutes").GetArrayLength()} · 封禁 {admin.GetProperty("bans").GetArrayLength()}";
                var edit=admin.GetProperty("channels").EnumerateArray().FirstOrDefault(c=>c.GetProperty("id").GetString()==View.EditId);
                if(edit.ValueKind==JsonValueKind.Object) View.EditKind=edit.GetProperty("kind").GetString()??"voice";
            }
            catch(ControlClient.ApiException) { View.Admin=false; View.Page="lobby"; View.Message="管理员资格已失效，管理入口已移除"; }
        }
        foreach(var b in music.Values) await b.LoadAsync(b.ChannelId);
        UpdateMusic();
        View.Status=Voice.RoomCount>0&&Voice.ConnectedNames.Count<Voice.RoomCount?"媒体降级 / 重连中":"已连接";
    }
    async Task ApplyAsync(Recipe recipe)
    {
        if(recipe.Version<version) return;
        bool changed=recipe.Version!=version; version=recipe.Version;
        if(changed) Safety("配方变化，松开重按");
        if(changed) await Voice.ApplyRecipeAsync(recipe.Rooms(),Control.Identity??"",Control.ServerWs??"");
        await SetMusicAsync(recipe.Rooms().Where(r=>View.Channels.Any(c=>c.Id==r.ChannelId&&c.Kind=="broadcast")).Select(r=>r.ChannelId));
    }
    async Task SetMusicAsync(IEnumerable<string> ids)
    {
        var wanted=ids.ToHashSet();
        foreach(var id in music.Keys.Where(id=>!wanted.Contains(id)).ToList())
        {
            if(View.Admin&&View.Page=="bgm"&&id==View.BgmChannel) music[id].SetLocalPlaybackEnabled(false);
            else { music[id].Dispose(); music.Remove(id); }
        }
        foreach(var id in wanted)
        {
            await EnsureMusicAsync(id);
            music[id].SetLocalPlaybackEnabled(true);
        }
        if(!music.ContainsKey(View.BgmChannel)) View.BgmChannel=music.Keys.FirstOrDefault()??"";
    }
    public async Task EnsureMusicAsync(string id)
    {
        if(music.ContainsKey(id)) return;
        var bgm=new BgmService {ApiBase=Control.BaseUrl,Sid=Control.Sid??"",ChannelId=id,OutputDeviceNumber=Config.Output};
        bgm.SetLocalPlaybackEnabled(false); bgm.Subscribe(Voice); bgm.Log+=m=>Dispatch(()=>{ View.Message=m; Notify(); }); music[id]=bgm;
        await bgm.LoadAsync(id);
    }
    public async Task SelectAsync(string id)
    {
        var ch=View.Channels.First(c=>c.Id==id);
        if(!ch.Transmit&&ch.Kind=="voice") throw new InvalidOperationException("无发射权限，当前状态保持不变");
        Safety("切换频道"); var recipe=await Control.SelectChannelAsync(id); await ApplyAsync(recipe); await RefreshAsync();
        View.Selected=id; View.ShortName=Config.ShortNames.GetValueOrDefault(id,ch.Name); feedback.Play(View.Feedback,View.ShortName,ch.Name);
        View.Message=View.Exclusive?"广播中，独占":"已切换至 "+ch.Name+"；松开重按可发射";
    }
    public Task SwitchAsync(int direction)
    {
        if(View.Exclusive||Ptt.IsOn) return Task.CompletedTask;
        var choices=View.Channels.Where(c=>c.Joined&&c.Transmit&&c.Kind=="voice").ToList();
        if(choices.Count==0) return Task.CompletedTask;
        int index=choices.FindIndex(c=>c.Id==View.Tx); return SelectAsync(choices[(index+direction+choices.Count)%choices.Count].Id);
    }
    public async Task ListenAsync(string id,bool join)
    {
        if(join&&View.Exclusive&&id!=View.Tx) throw new InvalidOperationException("广播独占期间不能追加收听");
        Safety("收听关系改变"); await ApplyAsync(join?await Control.JoinChannelAsync(id):await Control.LeaveChannelAsync(id)); await RefreshAsync();
    }
    public void UpdateMusic()
    {
        var b=CurrentMusic; View.BgmControl=View.AuthMode!=0&&View.Channels.Any(c=>c.Id==View.BgmChannel&&c.Joined&&c.Kind=="broadcast");
        if(b==null) { View.Tracks.Clear(); View.Playback="stopped"; View.Progress="00:00 / --:--"; View.Position=0; return; }
        View.Tracks=b.Assets.Select(a=>new TrackRow {Id=a.Id,Name=a.Name,Bytes=a.Size}).ToList();
        var p=b.Playback; View.Playback=p?.Status??"stopped"; View.Loop=p?.Loop??false;
        if(p!=null)
        {
            if(playbackRevision!=p.Revision||playbackChannel!=b.ChannelId) { playbackRevision=p.Revision; playbackChannel=b.ChannelId; playbackReceived=DateTime.UtcNow; }
            double now=p.ServerTime+(DateTime.UtcNow-playbackReceived).TotalSeconds;
            var pos=BgmTiming.Position(now,p.StartedAt,p.OffsetMs,p.Status=="playing",p.Loop,p.DurationMs);
            View.Progress=$"{TimeSpan.FromSeconds(pos):mm\\:ss} / "+(p.DurationMs.HasValue?$"{TimeSpan.FromMilliseconds(p.DurationMs.Value):mm\\:ss}":"--:--");
            View.Position=p.DurationMs>0?(float)Math.Clamp(pos*1000/p.DurationMs.Value,0,1):0;
        }

        View.Cache=$"{b.CacheBytes/1048576.0:0.0} MB / {b.CacheLimitMb} MB"; View.CacheReason=b.CacheLimitReason??"播放文件受保护，其余按 LRU 回收";
    }
    public void SavePreferences()
    {
        if(!double.IsFinite(View.Enter)||!double.IsFinite(View.Exit)||View.Enter<=0||View.Exit<=View.Enter||View.Exit>2||View.Debounce<0||View.Debounce>2000) throw new ArgumentException("距离必须为 0 < 进入 < 退出 ≤ 2 m；去抖 0–2000 ms");
        Safety("设置改变"); Config.PttMode=View.Mode; Config.OnM=View.Enter; Config.OffM=View.Exit; Config.DebounceMs=View.Debounce;
        Config.LeftHand=View.Left; Config.RightHand=View.Right; Config.MappingEnabled=View.MappingEnabled; Config.Mapping=View.Mapping.ToArray(); Config.Feedback=View.Feedback;
        if(View.Selected.Length>0) Config.ShortNames[View.Selected]=View.ShortName; Config.Save(); ConfigurePtt(); View.Message="本机设置已保存";
    }
    public async Task DisconnectAsync()
    {
        Safety("断开连接"); View.Connected=false; View.Admin=false; View.Status="未连接"; View.Page="login"; View.Tx=""; version=-1;
        Vr.Stop(); await Voice.LeaveAllAsync(); foreach(var b in music.Values) b.Dispose(); music.Clear(); Audio.StopCapture(); Audio.StopPlayback(); await Control.LeaveAsync(); View.Channels.Clear(); View.Members.Clear();
    }
    public async ValueTask DisposeAsync()
    {
        if(disposed) return; disposed=true; await DisconnectAsync(); Vr.Dispose(); Audio.Dispose(); await Voice.DisposeAsync(); Control.Dispose(); feedback.Dispose();
    }
}
