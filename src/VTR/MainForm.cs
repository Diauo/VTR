using System.Collections.Concurrent;
using VTR.UI;
using VTR.Services;
using VTR.Config;
namespace VTR;

internal sealed class MainForm : Form
{
    readonly ShellState state = new();
    readonly AppState app = new();
    readonly ControlClient client = new();
    readonly SessionController control;
    readonly AppConfig config = AppConfig.Load();
    readonly LocalPreferences preferences;
    readonly AdminActions adminActions;
    readonly RoomVoice voice = new();
    readonly AudioService audio = new();
    readonly ConcurrentDictionary<string, (float Peak, DateTime Until)> speakers = new();
    float micPeak;
    bool shuttingDown, cleanedUp;
    DateTime lastLevels;
    readonly System.Windows.Forms.Timer frame = new() { Interval = 40 };
    List<Hit> hits = [];
    Hit? pointer, dragging;
    TextBox? editor;
    Font? editorFont;
    bool releasing;
    float ScaleFactor => DeviceDpi / 96f;
    int S(float value) => (int)Math.Round(value * ScaleFactor);
    public MainForm()
    {
        Text = "VTR";
        state.Live = app;
        preferences = new LocalPreferences(config, state); preferences.Load();
        preferences.LoadDevices(AudioService.InputDevices(), AudioService.OutputDevices());
        state.Fields["address"] = Environment.GetEnvironmentVariable("VTR_CONTROL_URL") ?? config.ServerApi;
        audio.InputDeviceNumber = preferences.DeviceNumber("input"); audio.OutputDeviceNumber = preferences.DeviceNumber("output");
        state.ErrorText = ""; state.Playback = "—";
        state.SelectedRole = state.RoleMember = state.Member = "";
        state.Modals.Add("login");
        control = new SessionController(client, app, ApplyRecipeAsync);
        adminActions = new AdminActions(state, app, control, ShowToast);
        control.Changed += SyncState;
        control.Toast += ShowToast;
        voice.ConnectionLost += () => OnUi(() => { state.Talking = false; voice.SetTalking(false); control.Disconnect(); });
        voice.RemoteStarted += (key, _) => audio.AddRemote(key);
        voice.RemoteEnded += key => { audio.RemoveRemote(key); speakers.TryRemove(key, out _); };
        voice.RemoteAudio += (key, pcm) =>
        {
            audio.PushRemote(key, pcm);
            float peak = pcm.Length == 0 ? 0 : pcm.Max(sample => Math.Abs((int)sample)) / 32768f;
            speakers[key] = (peak, DateTime.UtcNow.AddMilliseconds(250));
        };
        audio.FrameReady += voice.PushMicFrame;
        audio.MicLevel += level => Volatile.Write(ref micPeak, level);
        AutoScaleMode = AutoScaleMode.None; DoubleBuffered = true; KeyPreview = true;
        ClientSize = new Size(S(1120), S(760));
        UpdateMinimum(); BackColor = Scene.Background; ForeColor = Scene.Text;
        frame.Tick += (_, _) =>
        {
            if (state.Toast.Length > 0 && DateTime.UtcNow >= state.ToastUntil) { state.Toast = ""; Invalidate(); }
            voice.SetTalking(state.Talking && app.Connected && !app.Reconnecting && !state.Emergency && voice.PublisherReady);
            if (DateTime.UtcNow - lastLevels >= TimeSpan.FromMilliseconds(200)) { lastLevels = DateTime.UtcNow; SyncState(); }
        };
        Shown += (_, _) =>
        {
            frame.Start();
            if (config.AutoLogin && (config.AuthMode == 0 || config.AuthSecret.Length > 0)) Activate(new Hit { Action = "connect" });
        };
        Resize += (_, _) => { FinishEdit(); Invalidate(); };
        FormClosing += ClosingAsync;
        DpiChanged += (_, _) => { FinishEdit(); UpdateMinimum(); Invalidate(); };
        MouseDown += PointerDown; MouseUp += PointerUp;
        MouseDoubleClick += async (_, e) => { var hit = At(e.Location); if (e.Button == MouseButtons.Left && hit?.Action == "channel") await SelectAsync(hit.Value); };
        MouseWheel += (_, e) =>
        {
            if (app.Reconnecting) return;
            float mx = e.X / ScaleFactor, my = e.Y / ScaleFactor, width = ClientSize.Width / ScaleFactor;
            int delta = -Math.Sign(e.Delta);
            if (state.MenuKey.Length > 0)
            { state.MenuScroll = Math.Clamp(state.MenuScroll + delta, 0, Math.Max(0, state.MenuItems.Count - Math.Max(1, (int)((ClientSize.Height / ScaleFactor - 76) / 32)))); Invalidate(); return; }
            if (state.MenuKey.Length == 0 && state.Modal == "edit")
            { state.EditRoleScroll = Math.Clamp(state.EditRoleScroll + delta, 0, Math.Max(0, (state.CatalogRoles.Count() + 3) / 4 - 2)); Invalidate(); return; }
            if (state.Modal.Length == 0 && state.MenuKey.Length == 0 && state.Page == "roles")
            {
                if (mx < 216) state.RoleScroll = Math.Clamp(state.RoleScroll + delta, 0, Math.Max(0, state.AvailableRoles.Count() - Math.Max(1, (int)((ClientSize.Height / ScaleFactor - 44 - 56 - 100) / 40))));
                else if (mx >= width - 276) state.RoleMemberScroll = Math.Clamp(state.RoleMemberScroll + delta, 0, Math.Max(0, state.MembersInRole.Count() - Math.Max(1, (int)((ClientSize.Height / ScaleFactor - 44 - 56 - 110) / 36))));
                else if (my >= 56 + 290 && my < 56 + 440) state.RoleChannelScroll = Math.Clamp(state.RoleChannelScroll + delta, 0, Math.Max(0, app.Channels.Count - 3));
                Invalidate(); return;
            }
            if (state.Modal.Length == 0 && state.MenuKey.Length == 0 && state.Page == "admin" && mx > 240 && mx < width - 260)
            { state.AdminChannelScroll = Math.Clamp(state.AdminChannelScroll + delta, 0, Math.Max(0, app.Channels.Count - 3)); Invalidate(); return; }
            if (!app.Reconnecting && state.Modal.Length == 0 && state.MenuKey.Length == 0 && e.X / ScaleFactor < 240)
            { state.ChannelScroll = Math.Max(0, state.ChannelScroll - Math.Sign(e.Delta) * 3); Invalidate(); }
            if (!app.Reconnecting && state.Modal.Length == 0 && state.MenuKey.Length == 0 && e.X / ScaleFactor >= ClientSize.Width / ScaleFactor - 260)
            { state.ScrollMembers(-Math.Sign(e.Delta) * 3, ClientSize.Height / ScaleFactor); Invalidate(); }
        };
        MouseMove += (_, e) =>
        {
            if (dragging is not null)
            {
                if (dragging.Action == "member-scroll") state.DragMembers(dragging, e.Y / ScaleFactor);
                else state.Drag(dragging, e.X / ScaleFactor);
                Invalidate(); return;
            }
            var hit = At(e.Location);
            string hover = PrototypeScene.MappingHover(state, e.X / ScaleFactor, e.Y / ScaleFactor, ClientSize.Width / ScaleFactor);
            if (state.Hover != hover) { state.Hover = hover; Invalidate(); }
            Cursor = hit?.Action == "channel" && app.Channels.FirstOrDefault(c => c.Id == hit.Value)?.CanEnter != true ? Cursors.No : hit?.Action == "field" ? Cursors.IBeam : hit is null ? Cursors.Default : Cursors.Hand;
        };
        MouseLeave += (_, _) => { state.Hover = ""; Invalidate(); };
        MouseCaptureChanged += (_, _) => { if (!Capture && !releasing) ReleasePointer(); };
        Deactivate += (_, _) => { ReleasePointer(); state.Talking = false; voice.SetTalking(false); Invalidate(); };
    }
    void OnUi(Action action)
    {
        if (shuttingDown || IsDisposed || !IsHandleCreated) return;
        if (InvokeRequired) { try { BeginInvoke(() => OnUi(action)); } catch (InvalidOperationException) { } }
        else action();
    }
    void ShowToast(string message) { state.Toast = message; state.ToastUntil = DateTime.UtcNow.AddSeconds(3); Invalidate(); }
    void SyncState()
    {
        if (shuttingDown) return;
        if (!app.Connected) { state.Talking = false; voice.SetTalking(false); }
        if (app.Reconnecting) { FinishEdit(); ReleasePointer(); state.CloseMenu(); }
        state.MicLevel = audio.Capturing ? Volatile.Read(ref micPeak) : null;
        LiveShell.Sync(state, app, m => speakers.TryGetValue(m.ChannelId + "|" + m.Identity, out var sample) && sample.Until > DateTime.UtcNow ? sample.Peak : 0);
        Invalidate();
    }
    async Task ApplyRecipeAsync(Recipe recipe, JoinResult session)
    {
        state.Talking = false; voice.SetTalking(false);
        if (app.Reconnecting) await voice.LeaveAllAsync();
        await voice.ApplyRecipeAsync(recipe.Rooms(), session.Identity, session.ServerWs);
    }
    async Task SelectAsync(string id)
    {
        await control.ChangeChannelAsync("select", id);
        SyncState();
    }
    async void Activate(Hit hit, bool shift = false, bool controlKey = false)
    {
        if (!hit.Enabled || shuttingDown) return;
        try
        {
            if (await adminActions.ActivateAsync(hit)) { SyncState(); return; }
            switch (hit.Action)
            {
                case "connect":
                    if (await control.ConnectAsync(state.Fields["address"], state.Choices["auth"], state.Fields["callsign"], state.Fields["token"], state.Fields["username"], state.Fields["password"]))
                    {
                        state.Modals.Clear(); state.Page = "lobby";
                        audio.StartPlayback(); audio.StartCapture();
                        preferences.SaveSettings();
                    }
                    state.ErrorText = app.Error; break;
                case "test":
                    if (Uri.TryCreate(state.Fields["address"], UriKind.Absolute, out var url) && url.Scheme is "http" or "https")
                    { using var probe = new ControlClient { BaseUrl = state.Fields["address"].TrimEnd('/') }; var info = await probe.ServerInfoAsync(); state.ErrorText = "已连接：" + info.Name; }
                    else state.ErrorText = "网络错误";
                    break;
                case "channel":
                    if (app.Channels.FirstOrDefault(c => c.Id == hit.Value)?.CanEnter != true) ShowToast("无权进入该频道");
                    else { state.Selected = hit.Value; if (state.IsBroadcast) state.Page = "broadcast"; }
                    break;
                case "join-tx": await SelectAsync(state.Selected); break;
                case "join-listen": state.CloseMenu(); await this.control.ChangeChannelAsync("join", state.Selected); break;
                case "leave": state.CloseMenu(); await this.control.ChangeChannelAsync("leave", state.Selected); break;
                case "switch-channel":
                    var channels = app.Channels.Where(c => c.Kind != "broadcast" && c.CanEnter && c.CanTransmit && app.Listening.Contains(c.Id)).ToArray();
                    if (channels.Length > 0) { int i = Array.FindIndex(channels, c => c.Id == app.TxChannelId); await SelectAsync(channels[(i + (hit.Value == "next" ? 1 : channels.Length - 1) + channels.Length) % channels.Length].Id); }
                    break;
                case "logout":
                    state.Talking = false; voice.SetTalking(false); await voice.LeaveAllAsync(); audio.StopCapture(); audio.StopPlayback();
                    await this.control.LogoutAsync(); state.Modals.Clear(); state.Open("login"); state.ErrorText = ""; speakers.Clear(); break;
                case "reconnect": this.control.Disconnect(); break;
                case "click" when hit.Value == "save-settings":
                    preferences.SaveSettings();
                    audio.StopCapture(); audio.StopPlayback();
                    audio.InputDeviceNumber = preferences.DeviceNumber("input"); audio.OutputDeviceNumber = preferences.DeviceNumber("output");
                    if (app.Connected) { audio.StartPlayback(); audio.StartCapture(); }
                    ShowToast("设置已保存"); break;
                case "click" when hit.Value == "cancel-settings":
                    preferences.Load(); preferences.LoadDevices(AudioService.InputDevices(), AudioService.OutputDevices()); ShowToast("已取消更改"); break;
                case "click" when hit.Value == "tone":
                    if (!audio.PlayTestTone()) ShowToast("音频输出未就绪"); break;
                case "temporary-menu": case "add-temporary": case "delete-temporary":
                    state.Activate(hit);
                    if (hit.Action != "temporary-menu") ShowToast(preferences.SaveMappings());
                    break;
                case "click" when hit.Value == "refresh": await this.control.RefreshNowAsync(); break;
                case "page": case "modal": case "close": case "radio": case "dropdown": case "choose": case "toggle": case "hand":
                case "member": case "admin-channel": case "temporary-scroll": case "ptt": case "emergency":
                    if (hit.Action == "close" && app.Session == null && state.Modal == "login") break;
                    state.Activate(hit, shift, controlKey);
                    if (hit.Action == "hand" || hit.Action == "toggle" && (hit.Value.StartsWith("map:") || hit.Value.StartsWith("temp:")) || hit.Action == "radio" && hit.Value.StartsWith("announce|"))
                        ShowToast(preferences.SaveMappings());
                    break;
                default: ShowToast("此功能将在后续接入"); break;
            }
            SyncState();
        }
        catch (Exception ex) { state.ErrorText = ex is ControlClient.ApiException || ex is IOException || ex is UnauthorizedAccessException ? ex.Message : SessionController.ErrorMessage(ex); ShowToast(state.ErrorText); }
    }
    async void ClosingAsync(object? sender, FormClosingEventArgs e)
    {
        if (cleanedUp) return;
        e.Cancel = true;
        if (shuttingDown) return;
        shuttingDown = true; frame.Stop(); state.Talking = false; voice.SetTalking(false);
        try { await control.DisposeAsync(); await voice.DisposeAsync(); audio.Dispose(); }
        catch (Exception ex) { Log.Error("关闭失败：" + ex.GetType().Name); }
        cleanedUp = true; Close();
    }
    void UpdateMinimum() => MinimumSize = new Size(S(960) + Width - ClientSize.Width, S(700) + Height - ClientSize.Height);
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var canvas = new GdiCanvas(e.Graphics);
        using var scene = new Scene(canvas, ClientSize, ScaleFactor, state);
        PrototypeScene.Draw(scene, state); hits = scene.Hits;
    }
    Hit? At(Point p) => hits.LastOrDefault(h => h.Enabled && h.Bounds.Contains(p.X / ScaleFactor, p.Y / ScaleFactor));
    void PointerDown(object? sender, MouseEventArgs e)
    {
        FinishEdit(); Focus();
        var hit = At(e.Location);
        if (e.Button == MouseButtons.Right)
        {
            if (hit is not null) state.ContextMenu(hit, new(e.X / ScaleFactor, e.Y / ScaleFactor));
            Invalidate(); return;
        }
        if (e.Button != MouseButtons.Left) return;
        if (state.MenuKey.Length > 0 && hit is null)
        {
            // A disabled menu entry consumes the click without selecting or dismissing it.
            if (hits.Any(h => !h.Enabled && h.Bounds.Contains(e.X / ScaleFactor, e.Y / ScaleFactor))) return;
            state.CloseMenu(); Invalidate(); return;
        }
        if (hit is null) { state.Focus = ""; Invalidate(); return; }
        pointer = hit; state.Focus = hit.Key; state.Pressed = hit.Key;
        if (hit.Action == "field") { state.Notify(hit.Label); Edit(hit); pointer = null; state.Pressed = ""; }
        else if (hit.Action is "slider" or "member-scroll")
        {
            dragging = hit; Capture = true; state.Notify(hit.Label);
            if (hit.Action == "member-scroll") state.DragMembers(hit, e.Y / ScaleFactor);
            else state.Drag(hit, e.X / ScaleFactor);
        }
        else { Capture = true; if (hit.Hold) Activate(hit); }
        Invalidate();
    }
    void PointerUp(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        var clicked = pointer;
        if (clicked is not null && !clicked.Hold && dragging is null && clicked.Bounds.Contains(e.X / ScaleFactor, e.Y / ScaleFactor)) Activate(clicked, (ModifierKeys & Keys.Shift) != 0, (ModifierKeys & Keys.Control) != 0);
        bool saveMapping = dragging?.Action == "slider" && dragging.Value is "enter" or "exit" or "debounce";
        ReleasePointer();
        if (saveMapping) SaveMappingPreferences();
        Invalidate();
    }
    void SaveMappingPreferences()
    {
        try { ShowToast(preferences.SaveMappings()); }
        catch (Exception ex) { ShowToast("保存失败：" + ex.Message); }
    }
    void ReleasePointer()
    {
        releasing = true; Capture = false; releasing = false;
        if (pointer?.Hold == true) state.Talking = false;
        pointer = dragging = null; state.Pressed = "";
    }
    void Edit(Hit hit)
    {
        editorFont = new Font("Microsoft YaHei UI", 14 * ScaleFactor, FontStyle.Regular, GraphicsUnit.Pixel);
        editor = new TextBox
        {
            Text = state.Fields.GetValueOrDefault(hit.Value, ""), Font = editorFont, BorderStyle = BorderStyle.None,
            BackColor = Scene.Background, ForeColor = Scene.Text, AccessibleName = hit.Label,
            Bounds = new Rectangle(S(hit.Bounds.X + 8), S(hit.Bounds.Y + 7), S(hit.Bounds.Width - 16), S(22)),
            UseSystemPasswordChar = hit.Value is "password" or "token", MaxLength = 32767,
        };
        editor.TextChanged += (_, _) => { if (editor is not null) state.Fields[hit.Value] = editor.Text; };
        editor.LostFocus += (_, _) => FinishEdit();
        Controls.Add(editor); editor.Focus(); editor.Select(editor.TextLength, 0);
    }
    void FinishEdit()
    {
        if (editor is null) return;
        var previous = editor; editor = null; Controls.Remove(previous); previous.Dispose(); editorFont?.Dispose(); editorFont = null;
    }
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape)
        {
            FinishEdit(); ReleasePointer(); state.Escape(); Invalidate(); return true;
        }
        if (editor is not null && keyData == Keys.Enter) { FinishEdit(); Focus(); Invalidate(); return true; }
        if (keyData is Keys.Tab or (Keys.Shift | Keys.Tab))
        {
            FinishEdit(); var enabled = hits.Where(h => h.Enabled).ToList();
            if (enabled.Count == 0) return true;
            int index = enabled.FindIndex(h => h.Key == state.Focus), direction = keyData == Keys.Tab ? 1 : -1;
            var next = enabled[(index + direction + enabled.Count) % enabled.Count]; state.Focus = next.Key;
            if (next.Action == "field") Edit(next);
            Invalidate(); return true;
        }
        if (editor is not null) return base.ProcessCmdKey(ref msg, keyData);
        var focused = hits.FirstOrDefault(h => h.Enabled && h.Key == state.Focus);
        if (focused?.Action == "member-scroll" && keyData is Keys.Up or Keys.Down or Keys.Home or Keys.End)
        {
            state.ScrollMembers(keyData switch { Keys.Up => -1, Keys.Down => 1, Keys.Home => -state.Members.Count, _ => state.Members.Count }, ClientSize.Height / ScaleFactor);
            Invalidate(); return true;
        }
        if (focused?.Action == "slider" && keyData is Keys.Left or Keys.Right)
        {
            float step = (focused.Max - focused.Min) / 100;
            state.Sliders[focused.Value] = Math.Clamp(state.Sliders[focused.Value] + (keyData == Keys.Left ? -step : step), focused.Min, focused.Max);
            state.Notify(focused.Label); if (focused.Value is "enter" or "exit" or "debounce") SaveMappingPreferences(); Invalidate(); return true;
        }
        if (keyData == Keys.Enter && focused is not null)
        {
            if (focused.Action == "field") Edit(focused);
            else { if (focused.Action == "channel") _ = SelectAsync(focused.Value); else Activate(focused); if (focused.Hold) state.Talking = false; }
            Invalidate(); return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (editor is not null || app.Reconnecting || state.Modal.Length > 0 || state.MenuKey.Length > 0) return;
        if (e.KeyCode == Keys.Space) { state.Talking = app.Connected && !state.Emergency && state.Target.Length > 0; state.Notify("手动 PTT（按住）"); e.SuppressKeyPress = true; }
        else if (e.KeyCode == Keys.F12) Activate(new Hit { Action = "emergency", Label = "紧急静音" });
        else if (e.KeyCode is Keys.OemOpenBrackets or Keys.OemCloseBrackets && !state.BroadcastBusy)
            Activate(new Hit { Action = "switch-channel", Value = e.KeyCode == Keys.OemOpenBrackets ? "prev" : "next", Label = e.KeyCode == Keys.OemOpenBrackets ? "上一频道" : "下一频道" });
        Invalidate();
    }
    protected override void OnKeyUp(KeyEventArgs e) { base.OnKeyUp(e); if (e.KeyCode == Keys.Space) { state.Talking = false; Invalidate(); } }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { frame.Stop(); frame.Dispose(); FinishEdit(); }
        base.Dispose(disposing);
    }
}
