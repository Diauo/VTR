using VTR.UI;
namespace VTR;

internal sealed class MainForm : Form
{
    readonly PrototypeState state = PrototypeState.Fixture("login");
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
        Text = "VTR · 可点击原型";
        AutoScaleMode = AutoScaleMode.None; DoubleBuffered = true; KeyPreview = true;
        ClientSize = new Size(S(1120), S(760));
        UpdateMinimum(); BackColor = Scene.Background; ForeColor = Scene.Text;
        frame.Tick += (_, _) => { if (state.Toast.Length > 0 && DateTime.UtcNow >= state.ToastUntil) { state.Toast = ""; Invalidate(); } };
        Shown += (_, _) => frame.Start();
        Resize += (_, _) => { FinishEdit(); Invalidate(); };
        DpiChanged += (_, _) => { FinishEdit(); UpdateMinimum(); Invalidate(); };
        MouseDown += PointerDown; MouseUp += PointerUp;
        MouseWheel += (_, e) =>
        {
            if (state.Modal.Length == 0 && state.MenuKey.Length == 0 && e.X / ScaleFactor >= ClientSize.Width / ScaleFactor - 260)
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
            Cursor = hit?.Action == "field" ? Cursors.IBeam : hit is null ? Cursors.Default : Cursors.Hand;
        };
        MouseLeave += (_, _) => { state.Hover = ""; Invalidate(); };
        MouseCaptureChanged += (_, _) => { if (!Capture && !releasing) ReleasePointer(); };
        Deactivate += (_, _) => { ReleasePointer(); state.Talking = false; Invalidate(); };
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
        else { Capture = true; if (hit.Hold) state.Activate(hit); }
        Invalidate();
    }
    void PointerUp(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        var clicked = pointer;
        if (clicked is not null && !clicked.Hold && dragging is null && clicked.Bounds.Contains(e.X / ScaleFactor, e.Y / ScaleFactor)) state.Activate(clicked, (ModifierKeys & Keys.Shift) != 0, (ModifierKeys & Keys.Control) != 0);
        ReleasePointer(); Invalidate();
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
            state.Notify(focused.Label); Invalidate(); return true;
        }
        if (keyData == Keys.Enter && focused is not null)
        {
            if (focused.Action == "field") Edit(focused);
            else { state.Activate(focused); if (focused.Hold) state.Talking = false; }
            Invalidate(); return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (editor is not null || state.Modal.Length > 0 || state.MenuKey.Length > 0) return;
        if (e.KeyCode == Keys.Space) { state.Talking = !state.Emergency && state.Target.Length > 0; state.Notify("手动 PTT（按住）"); e.SuppressKeyPress = true; }
        else if (e.KeyCode == Keys.F12) state.Activate(new Hit { Action = "emergency", Label = "紧急静音" });
        else if (e.KeyCode is Keys.OemOpenBrackets or Keys.OemCloseBrackets && state.Target != "全体广播")
            state.Activate(new Hit { Action = "switch-channel", Value = e.KeyCode == Keys.OemOpenBrackets ? "prev" : "next", Label = e.KeyCode == Keys.OemOpenBrackets ? "上一频道" : "下一频道" });
        Invalidate();
    }
    protected override void OnKeyUp(KeyEventArgs e) { base.OnKeyUp(e); if (e.KeyCode == Keys.Space) { state.Talking = false; Invalidate(); } }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { frame.Stop(); frame.Dispose(); FinishEdit(); }
        base.Dispose(disposing);
    }
}
