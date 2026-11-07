using System.Globalization;
using VTR.Services;
using VTR.UI;
namespace VTR;

internal sealed class MainForm : Form
{
    readonly RadioSession session=new();
    readonly System.Windows.Forms.Timer frame=new() {Interval=40}, poll=new() {Interval=2500};
    List<Hit> hits=new();
    TextBox? editor;
    Hit? editing;
    int focus=-1;
    string hover="";
    bool closing;
    float ScaleFactor => DeviceDpi/96f;
    ViewState State => session.View;
    public MainForm()
    {
        Text="VTR · 虚拟战术无线电"; AutoScaleMode=AutoScaleMode.None;
        ClientSize=new Size(S(1120),S(760)); MinimumSize=new Size(S(960)+Width-ClientSize.Width,S(760)+Height-ClientSize.Height);
        BackColor=Scene.Background; ForeColor=Scene.Text; DoubleBuffered=true; KeyPreview=true;
        session.Dispatch=a=> { if(!IsDisposed&&IsHandleCreated) BeginInvoke(a); };
        session.Changed+=Invalidate;
        frame.Tick+=(_,_)=>session.Tick();
        poll.Tick+=async(_,_)=> { if(State.Connected&&!State.Busy) await session.Guard(session.RefreshAsync); };
        Shown+=async(_,_)=> { frame.Start(); poll.Start(); if(session.Config.AutoLogin) await session.Guard(session.ConnectAsync); };
        Deactivate+=(_,_)=>session.ReleaseFocus();
        Resize+=(_,_)=> { FinishEdit(); Invalidate(); };
        DpiChanged+=(_,_)=> { MinimumSize=new Size(S(960)+Width-ClientSize.Width,S(760)+Height-ClientSize.Height); Invalidate(); };
        MouseMove+=(_,e)=> { var hit=At(e.Location); string next=hit==null?"":hit.Action+":"+hit.Value; if(hover!=next) { hover=next; Cursor=hit==null?Cursors.Default:Cursors.Hand; Invalidate(); } };
        MouseLeave+=(_,_)=> { hover=""; Invalidate(); };
        MouseDown+=OnPointerDown; MouseUp+=(_,_)=> { session.Hold(false,true); Capture=false; };
        MouseCaptureChanged+=(_,_)=> { if(!Capture) session.Hold(false,true); };
        MouseDoubleClick+=async(_,e)=> { var hit=At(e.Location); if(e.Button==MouseButtons.Left&&hit?.Action=="channel"&&State.Connected) await session.Guard(()=>session.SelectAsync(hit.Value)); };
        MouseWheel+=(_,e)=> { if(State.Page=="lobby") State.ChannelOffset=Math.Clamp(State.ChannelOffset+(e.Delta<0?1:-1),0,Math.Max(0,State.Channels.Count-1)); if(State.Page=="members") State.MemberOffset=Math.Clamp(State.MemberOffset+(e.Delta<0?1:-1),0,Math.Max(0,State.Members.Count-1)); Invalidate(); };
        FormClosing+=async(_,e)=> { if(closing) return; e.Cancel=true; closing=true; frame.Stop(); poll.Stop(); await session.DisposeAsync(); Close(); };
    }
    int S(float n)=>(int)Math.Round(n*ScaleFactor);
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var canvas=new GdiCanvas(e.Graphics);
        using var scene=new Scene(canvas,ClientSize,ScaleFactor);
        if(focus>=0&&focus<hits.Count) scene.Focus=hits[focus].Action+":"+hits[focus].Value;
        scene.Hover=hover; ConsoleScene.Draw(scene,State); hits=scene.Hits;
    }
    Hit? At(Point p)=>hits.LastOrDefault(h=>h.Enabled&&h.Bounds.Contains(p.X/ScaleFactor,p.Y/ScaleFactor));
    async void OnPointerDown(object? sender,MouseEventArgs e)
    {
        if(editor!=null) FinishEdit();
        var h=At(e.Location); if(h==null) return;
        focus=hits.IndexOf(h);
        if(e.Button==MouseButtons.Right) { if(h.Action=="channel") ChannelMenu(h.Value,e.Location); if(h.Action=="member"&&State.Admin) MemberMenu(h.Value,e.Location); return; }
        if(e.Button!=MouseButtons.Left) return;
        if(h.Hold) { Capture=true; session.Hold(true,true); return; }
        if(h.Action=="field") { Edit(h); return; }
        await Execute(h.Action,h.Value);
    }
    protected override bool ProcessCmdKey(ref Message msg,Keys keyData)
    {
        if(editor!=null) return base.ProcessCmdKey(ref msg,keyData);
        if(keyData==Keys.Tab||keyData==(Keys.Shift|Keys.Tab))
        {
            if(hits.Count==0) return true;
            int direction=keyData==Keys.Tab?1:-1;
            for(int i=0;i<hits.Count;i++) { focus=(focus+direction+hits.Count)%hits.Count; if(hits[focus].Enabled) break; }
            Invalidate(); return true;
        }
        if(keyData==Keys.Enter&&focus>=0&&focus<hits.Count) { var h=hits[focus]; if(h.Action=="field") Edit(h); else _=Execute(h.Action,h.Value); return true; }
        return base.ProcessCmdKey(ref msg,keyData);
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e); if(editor!=null) return;
        if(e.KeyCode==Keys.Space) { session.Hold(true,false); e.SuppressKeyPress=true; }
        if(e.KeyCode==Keys.F12) { session.Emergency(); e.SuppressKeyPress=true; }
    }
    protected override void OnKeyUp(KeyEventArgs e) { base.OnKeyUp(e); if(e.KeyCode==Keys.Space) session.Hold(false,false); }
    void Edit(Hit h)
    {
        editing=h;
        editor=new TextBox { BorderStyle=BorderStyle.FixedSingle, BackColor=Scene.Panel, ForeColor=Scene.Text,
            Font=new Font("Microsoft YaHei UI",12*ScaleFactor,FontStyle.Regular,GraphicsUnit.Pixel), Text=FieldValue(h.Value),
            Bounds=new Rectangle(S(h.Bounds.X+5),S(h.Bounds.Y+3),S(h.Bounds.Width-10),S(h.Bounds.Height-6)),
            UseSystemPasswordChar=h.Value=="secret", AccessibleName=h.Label, MaxLength=h.Value=="secret"?4096:512 };
        editor.KeyDown+=(_,e)=> { if(e.KeyCode==Keys.Enter) { FinishEdit(); e.SuppressKeyPress=true; } else if(e.KeyCode==Keys.Escape) { FinishEdit(false); e.SuppressKeyPress=true; } };
        editor.LostFocus+=(_,_)=>FinishEdit(); Controls.Add(editor); editor.Focus(); editor.SelectAll();
    }
    string FieldValue(string key)=>key switch
    {
        "server"=>State.Server,"callsign"=>State.Callsign,"username"=>State.Username,"secret"=>State.Secret,
        "enter"=>State.Enter.ToString("0.00",CultureInfo.InvariantCulture),"exit"=>State.Exit.ToString("0.00",CultureInfo.InvariantCulture),"debounce"=>State.Debounce.ToString(),
        "short-name"=>State.ShortName,"edit-name"=>State.EditName,"edit-description"=>State.EditDescription,"edit-tags"=>State.EditTags,"grant-user"=>State.GrantUser,_=>""
    };
    void FinishEdit(bool save=true)
    {
        var box=editor; var field=editing; if(box==null||field==null) return; editor=null; editing=null;
        if(save)
        {
            string value=box.Text.Trim();
            try
            {
                switch(field.Value)
                {
                    case "server": if(State.Server!=value) { State.AuthKnown=false; State.Auth=new[]{false,false,false}; } State.Server=value; break;
                    case "callsign": State.Callsign=value; break; case "username": State.Username=value; break; case "secret": State.Secret=box.Text; break;
                    case "enter": State.Enter=double.Parse(value,CultureInfo.InvariantCulture); break; case "exit": State.Exit=double.Parse(value,CultureInfo.InvariantCulture); break;
                    case "debounce": State.Debounce=int.Parse(value); break; case "short-name": State.ShortName=value; break;
                    case "edit-name": State.EditName=value; break; case "edit-description": State.EditDescription=value; break; case "edit-tags": State.EditTags=value; break; case "grant-user": State.GrantUser=value; break;
                }
            }
            catch(FormatException) { State.Message="请输入有效数值"; }
            catch(OverflowException) { State.Message="数值超出有效范围"; }
        }
        if(save&&new[]{"enter","exit","debounce"}.Contains(field.Value)) _=session.Guard(()=> { session.SavePreferences(); return Task.CompletedTask; });
        Controls.Remove(box); box.Dispose(); Invalidate();
    }
    async Task Execute(string action,string value="")
    {
        if(State.Busy&&action!="emergency") return;
        switch(action)
        {
            case "disconnect": await session.Guard(session.DisconnectAsync); break;
            case "join-selected": await session.Guard(()=>session.SelectAsync(State.Selected)); break;
            case "page": if(!State.Connected || value=="admin"&&!State.Admin) break; session.ReleaseFocus(); State.Page=value; focus=-1; break;
            case "auth": State.AuthMode=int.Parse(value); State.Secret=""; break;
            case "remember": State.Remember=!State.Remember; if(!State.Remember) State.AutoLogin=false; break;
            case "auto": State.AutoLogin=!State.AutoLogin; break;
            case "test": await session.Guard(session.TestAsync); break;
            case "connect": await session.Guard(session.ConnectAsync); break;
            case "channel": State.Selected=value; State.ShortName=session.Config.ShortNames.GetValueOrDefault(value,State.Channels.First(c=>c.Id==value).Name); break;
            case "member": State.SelectedMember=value; break;
            case "channels-up": State.ChannelOffset=Math.Max(0,State.ChannelOffset-1); break;
            case "channels-down": State.ChannelOffset=Math.Min(State.Channels.Count-1,State.ChannelOffset+1); break;
            case "members-up": State.MemberOffset=Math.Max(0,State.MemberOffset-1); break;
            case "members-down": State.MemberOffset=Math.Min(State.Members.Count-1,State.MemberOffset+1); break;
            case "tracks-up": State.TrackOffset=Math.Max(0,State.TrackOffset-1); break;
            case "tracks-down": State.TrackOffset=Math.Min(State.Tracks.Count-1,State.TrackOffset+1); break;
            case "previous": await session.Guard(()=>session.SwitchAsync(-1)); break;
            case "next": await session.Guard(()=>session.SwitchAsync(1)); break;
            case "emergency": session.Emergency(); break;
            case "mode": await session.Guard(()=> { State.Mode=(State.Mode+1)%4; State.MappingEnabled=false; session.Safety("触发模式改变"); session.SavePreferences(); return Task.CompletedTask; }); break;
            case "feedback": State.Feedback=(State.Feedback+1)%5; break;
            case "left": State.Left=!State.Left; break; case "right": State.Right=!State.Right; break;
            case "mapping-enabled": State.MappingEnabled=!State.MappingEnabled; break;
            case "mapping": int i=int.Parse(value); State.Mapping[i]=(State.Mapping[i]+1)%4; break;
            case "save-settings": await session.Guard(()=> { session.SavePreferences(); return Task.CompletedTask; }); break;
            case "input": DeviceMenu(true); break; case "output": DeviceMenu(false); break;
            case "tone": await session.Guard(async()=> { var test=await session.Audio.PlayTestToneVerifiedAsync(); State.Message=test.Ok?$"测试音已检测到 · 峰值 {test.Peak:0.00}":"未检测到测试音，请检查输出设备"; }); break;
            case "clear-cache": await session.Guard(()=> { BgmService.ClearUnusedCache(); session.CurrentMusic?.TrimCache(); State.Message="已清理未使用的缓存，播放文件受保护"; return Task.CompletedTask; }); break;
            case "bgm-channel": BgmMenu(); break;
            case "track": State.Track=value; break;
            case "volume": State.Volume=State.Volume>=1?0:Math.Min(1,State.Volume+.1f); if(session.CurrentMusic is {} volume) { volume.Volume=State.Volume; volume.UpdateVolume(); } break;
            case "play": case "pause": case "resume": case "stop": case "loop": await session.Guard(async()=>
                {
                    if(!State.BgmControl) throw new InvalidOperationException("仅认证的主动广播成员可控制播放");
                    var b=session.CurrentMusic??throw new InvalidOperationException("请选择广播源");
                    if(action=="play") await b.PlayAsync(b.Assets.First(t=>t.Id==State.Track),State.Loop);
                    else if(action=="pause") await b.PauseAsync(); else if(action=="resume") await b.ResumeAsync(); else if(action=="stop") await b.StopPlaybackAsync(); else await b.SetLoopAsync(!State.Loop);
                    session.UpdateMusic();
                }); break;
            case "upload": if(State.Admin) await session.Guard(async()=> { using var dialog=new OpenFileDialog { Filter="音频|*.mp3;*.wav;*.ogg;*.flac|所有文件|*.*" }; if(dialog.ShowDialog(this)==DialogResult.OK) { var b=session.CurrentMusic??throw new InvalidOperationException("请选择广播源"); if(!await b.UploadAsync(dialog.FileName)) throw new InvalidOperationException("上传失败，请检查格式与服务器限制"); State.Message="上传完成"; } }); break;
            case "delete-track": if(State.Admin&&Confirm("删除该素材将影响所有广播成员，正在播放时会停止。")) await session.Guard(async()=> { await session.CurrentMusic!.DeleteAsync(State.Track); State.Track=""; }); break;
            case "new-channel": State.EditId=""; State.EditName=""; State.EditDescription=""; State.EditTags=""; State.EditBindings=""; State.EditKind="voice"; State.EditAccess="public"; break;
            case "edit-kind": State.EditKind=State.EditKind=="voice"?"broadcast":"voice"; State.EditAccess=State.EditKind=="voice"?"public":"restricted"; State.EditBindings=""; break;
            case "edit-access": if(State.EditAccess=="restricted"&&State.EditKind=="broadcast"&&!Confirm("所有合资格的认证主动成员均可发言并共同控制列表；匿名仍不能主动进入。设为公开？")) break; State.EditAccess=State.EditAccess=="public"?"restricted":"public"; break;
            case "bindings": BindingsMenu(); break;
            case "save-channel": if(State.Admin) await session.Guard(async()=> { if(string.IsNullOrWhiteSpace(State.EditName)) throw new ArgumentException("频道名称不能为空"); var body=new Dictionary<string,object> { ["name"]=State.EditName,["kind"]=State.EditKind,["access"]=State.EditAccess,["description"]=State.EditDescription,["tags"]=Split(State.EditTags) }; if(State.EditKind=="voice") body["bindings"]=Split(State.EditBindings); await session.Control.SaveChannelAsync(State.EditId.Length==0?null:State.EditId,body); await session.RefreshAsync(); State.Message="频道已保存"; }); break;
            case "delete-channel": if(State.Admin&&Confirm("删除频道会移除成员关系、发射目标、绑定和素材。确认删除？")) await session.Guard(async()=> { await session.Control.DeleteChannelAsync(State.EditId); State.EditId=""; await session.RefreshAsync(); }); break;
            case "grant-listen": State.GrantListen=!State.GrantListen; if(!State.GrantListen) State.GrantTransmit=false; break;
            case "grant-transmit": State.GrantTransmit=!State.GrantTransmit; if(State.GrantTransmit) State.GrantListen=true; break;
            case "grant": if(State.Admin) await session.Guard(async()=> { await session.Control.GrantAsync(State.EditId,State.GrantUser,State.GrantListen,State.GrantTransmit,false); State.Message="收听 / 发射授权已提交"; }); break;
        }
        if(new[]{"feedback","left","right","mapping-enabled","mapping"}.Contains(action)) await session.Guard(()=> { session.SavePreferences(); return Task.CompletedTask; });
        Invalidate();
    }
    static string[] Split(string value)=>value.Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
    bool Confirm(string text)=>MessageBox.Show(this,text,"VTR · 确认操作",MessageBoxButtons.OKCancel,MessageBoxIcon.Warning)==DialogResult.OK;
    ContextMenuStrip CreateMenu()=>new() {BackColor=Scene.Panel,ForeColor=Scene.Text,ShowImageMargin=false};
    void ShowMenu(ContextMenuStrip menu,Point at) { menu.Closed+=(_,_)=>menu.Dispose(); menu.Show(this,at); }
    void Item(ContextMenuStrip menu,string text,Func<Task> action,bool enabled=true)
    { var item=menu.Items.Add(text); item.Enabled=enabled; item.Click+=async(_,_)=>await session.Guard(action); }
    void ChannelMenu(string id,Point at)
    {
        var ch=State.Channels.First(c=>c.Id==id); var m=CreateMenu();
        Item(m,ch.Kind=="broadcast"?"双击进入广播（独占）":"加入收听",()=>session.ListenAsync(id,true),State.Connected&&ch.Kind=="voice"&&ch.Listen&&!ch.Joined&&!State.Exclusive);
        Item(m,ch.Kind=="broadcast"?"退出广播":"退出收听",()=>session.ListenAsync(id,false),State.Connected&&ch.Joined);
        if(State.Admin)
        {
            m.Items.Add(new ToolStripSeparator());
            Item(m,"管理此频道",async()=> { var data=await session.Control.AdminStateAsync(); var row=data.GetProperty("channels").EnumerateArray().First(c=>c.GetProperty("id").GetString()==id); State.EditId=id; State.EditName=ch.Name; State.EditKind=ch.Kind; State.EditAccess=ch.Access; State.EditDescription=row.GetProperty("description").GetString()??""; State.EditTags=JsonList(row.GetProperty("tags")); State.EditBindings=JsonList(row.GetProperty("bindings")); State.Page="admin"; });
        }
        ShowMenu(m,at);
    }
    static string JsonList(System.Text.Json.JsonElement value)
    {
        if(value.ValueKind==System.Text.Json.JsonValueKind.String) { try { return string.Join(',',System.Text.Json.JsonSerializer.Deserialize<string[]>(value.GetString()??"[]")??Array.Empty<string>()); } catch {return "";} }
        return value.ValueKind==System.Text.Json.JsonValueKind.Array?string.Join(',',value.EnumerateArray().Select(v=>v.GetString())):"";
    }
    void MemberMenu(string id,Point at)
    {
        if(!State.Admin) return; var row=State.Members.First(m=>m.Id==id); var m=CreateMenu();
        Item(m,"全局禁言",async()=> { await session.Control.MuteAsync(id,row.ChannelId,true); await session.RefreshAsync(); });
        Item(m,"解除禁言",async()=> { await session.Control.MuteAsync(id,row.ChannelId,false); await session.RefreshAsync(); });
        Item(m,"移出服务器（允许重新登录）",async()=> { if(Confirm("移除此会话的全部媒体连接，不封禁。")) { await session.Control.KickAsync(id,0); await session.RefreshAsync(); } });
        Item(m,"封禁 24 小时",async()=> { if(Confirm("服务器范围封禁 24 小时并立即断连。匿名指纹可变化；缺失指纹只能移出当前会话。")) { await session.Control.KickAsync(id,24); await session.RefreshAsync(); } });
        var move=new ToolStripMenuItem("强制移动"); foreach(var c in State.Channels) { var item=move.DropDownItems.Add(c.Name); item.Click+=async(_,_)=>await session.Guard(async()=> { await session.Control.MoveAsync(id,c.Id); await session.RefreshAsync(); }); } m.Items.Add(move);
        ShowMenu(m,at);
    }
    void DeviceMenu(bool input)
    {
        var m=CreateMenu(); var names=input?AudioService.InputDevices():AudioService.OutputDevices();
        for(int i=-1;i<names.Length;i++) { int number=i; Item(m,i<0?"系统默认":names[i],()=> { if(input) session.Config.Input=number; else session.Config.Output=number; session.ConfigureAudio(); session.Config.Save(); return Task.CompletedTask; }); }
        ShowMenu(m,PointToClient(Cursor.Position));
    }
    void BgmMenu()
    {
        var m=CreateMenu(); foreach(var ch in State.Channels.Where(c=>c.Kind=="broadcast"&&(State.Admin||c.Joined||session.MusicIds.Contains(c.Id)))) Item(m,ch.Name,async()=> { await session.EnsureMusicAsync(ch.Id); State.BgmChannel=ch.Id; State.Track=""; State.TrackOffset=0; session.UpdateMusic(); });
        if(m.Items.Count==0) m.Items.Add("暂无广播源").Enabled=false; ShowMenu(m,PointToClient(Cursor.Position));
    }
    void BindingsMenu()
    {
        var m=CreateMenu(); foreach(var ch in State.Channels.Where(c=>c.Kind=="broadcast"))
        { var item=new ToolStripMenuItem(ch.Name) {Checked=Split(State.EditBindings).Contains(ch.Id),CheckOnClick=true}; item.Click+=(_,_)=> { var ids=Split(State.EditBindings).ToHashSet(); if(item.Checked) ids.Add(ch.Id); else ids.Remove(ch.Id); State.EditBindings=string.Join(',',ids); Invalidate(); }; m.Items.Add(item); }
        ShowMenu(m,PointToClient(Cursor.Position));
    }
}
