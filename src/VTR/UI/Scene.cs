using System.Drawing;
namespace VTR.UI;

public interface ICanvas
{
    void Begin(Size size, float scale, Color background);
    void Rectangle(RectangleF bounds, Color? fill, Color? stroke);
    void Ellipse(RectangleF bounds, Color? fill, Color? stroke);
    void Line(PointF start, PointF end, Color color);
    void Text(string text, RectangleF bounds, float size, Color color);
}
public sealed class Hit
{
    public RectangleF Bounds;
    public string Action = "", Value = "", Label = "";
    public string DoubleClickAction = "", DoubleClickValue = "";
    public bool Enabled = true, Hold;
    public float Min, Max;
    public string Key => Action + ":" + Value + ":" + Bounds.X + ":" + Bounds.Y;
}
// Logical coordinates and hit regions use the same DPI transform.
public sealed class Scene : IDisposable
{
    public static readonly Color Background = Color.White, Panel = Color.FromArgb(246, 246, 246), Border = Color.FromArgb(100, 100, 100),
        Text = Color.FromArgb(25, 25, 25), Secondary = Color.FromArgb(75, 75, 75), Muted = Color.FromArgb(160, 160, 160),
        Accent = Color.FromArgb(35, 35, 35), Danger = Color.FromArgb(185, 30, 30);
    readonly ICanvas canvas;
    readonly ShellState state;
    public readonly List<Hit> Hits = [];
    public readonly float Width, Height, Scale;
    public Scene(ICanvas graphics, Size size, float scale, ShellState state)
    {
        canvas = graphics; this.state = state; Scale = scale; Width = size.Width / scale; Height = size.Height / scale;
        canvas.Begin(size, scale, Background);
    }
    public void Dispose() { }
    public void Box(float x, float y, float w, float h, Color? fill = null, Color? stroke = null) => canvas.Rectangle(new(x, y, w, h), fill, stroke);
    public void Line(float x, float y, float xx, float yy, Color? color = null) => canvas.Line(new(x, y), new(xx, yy), color ?? Border);
    public void Dot(float x, float y, bool filled = true, bool valid = true, Color? color = null)
    {
        if (valid) canvas.Ellipse(new(x - 4, y - 4, 8, 8), filled ? color ?? Text : null, color ?? Text);
        else { Line(x - 4, y - 4, x + 4, y + 4); Line(x - 4, y + 4, x + 4, y - 4); }
    }
    public void Circle(float x, float y, float radius, Color? color = null) => canvas.Ellipse(new(x - radius, y - radius, radius * 2, radius * 2), null, color ?? Text);
    public void Label(string text, float x, float y, float w, float h = 24, float size = 14, Color? color = null) => canvas.Text(text, new(x, y, w, h), size, color ?? Text);
    public Hit Button(string title, float x, float y, float w, string action = "click", string value = "", float h = 30, bool enabled = true, bool selected = false, bool danger = false, bool hold = false, bool active = false)
    {
        var hit = new Hit { Bounds = new(x, y, w, h), Action = action, Value = value, Label = title, Enabled = enabled, Hold = hold };
        bool pressed = state.Pressed == hit.Key;
        Box(x, y, w, h, active ? Text : pressed ? Color.FromArgb(215, 215, 215) : Background, !enabled ? Muted : danger ? Danger : Border);
        if (selected) Box(x, y, 4, h, Text);
        Label(title, x + 8, y, w - 16, h, 14, active ? Background : enabled ? danger ? Danger : Text : Muted);
        if (state.Focus == hit.Key) Box(x + 2, y + 2, w - 4, h - 4, null, Text);
        Hits.Add(hit); return hit;
    }
    public void Row(string text, float x, float y, float w, string action, string value, bool selected = false, float h = 32)
    {
        var hit = Button("", x, y, w, action, value, h, selected: selected); hit.Label = text;
        Label(text, x + 12, y, w - 20, h);
    }
    public void Field(string title, string key, float x, float y, float w, bool secret = false)
    {
        Label(title, x, y, w, 22, 12, Secondary);
        var hit = Button("", x, y + 24, w, "field", key, 32); hit.Label = title;
        string text = state.Fields.GetValueOrDefault(key, "");
        Label(secret ? new string('●', text.Length) : text, x + 8, y + 24, w - 16, 32);
        if (state.Focus == hit.Key) Line(x + 8, y + 31, x + 8, y + 49, Text);
    }
    public void Dropdown(string key, float x, float y, float w, float h = 30)
    {
        Button(state.Choices[key], x, y, w, "dropdown", key, h);
        Line(x + w - 18, y + h / 2 - 2, x + w - 14, y + h / 2 + 2, Text);
        Line(x + w - 14, y + h / 2 + 2, x + w - 10, y + h / 2 - 2, Text);
    }
    public void Tick(float x, float y, bool on)
    {
        if (on) { Line(x, y + 7, x + 4, y + 11, Text); Line(x + 4, y + 11, x + 12, y + 1, Text); }
        else Line(x, y + 7, x + 12, y + 7, Muted);
    }
    public void Toggle(string title, string key, float x, float y, float w, bool enabled = true, bool? selected = null, string action = "toggle", string value = "", bool round = false, bool inverse = false, float h = 28)
    {
        bool on = selected ?? state.Switches.GetValueOrDefault(key);
        var hit = new Hit { Bounds = new(x, y, w, h), Action = action, Value = action == "toggle" ? key : value, Label = title, Enabled = enabled };
        if (state.Pressed == hit.Key) Box(x, y, w, h, Panel);
        if (round)
        {
            Circle(x + 10, y + 14, 8, inverse ? Background : Text);
            if (on) Dot(x + 10, y + 14, color: inverse ? Background : Text);
        }
        else
        {
            var ink = inverse ? Background : enabled ? Text : Muted;
            Box(x + 2, y + 6, 16, 16, on ? ink : inverse ? Text : Background, ink);
            if (on) { var tick = inverse ? Text : Background; Line(x + 5, y + 13, x + 9, y + 17, tick); Line(x + 9, y + 17, x + 15, y + 10, tick); }
        }
        Label(title, x + 25, y, Math.Max(0, w - 25), h, 12, inverse ? Background : enabled ? Text : Muted);
        if (state.Focus == hit.Key) Box(x, y, w, h, null, Border);
        Hits.Add(hit);
    }
    public void Slider(string title, string key, float x, float y, float w, float min, float max)
    {
        Label(title, x, y, 88, 30, 12);
        float start = x + 92, width = w - 174;
        float position = Math.Clamp((state.Sliders[key] - min) / (max - min), 0, 1);
        Line(start + 5, y + 15, start + width - 5, y + 15);
        Box(start + position * (width - 10), y + 9, 10, 12, Text);
        Label(state.Number(key), x + w - 76, y, 76, 30, 12);
        Hits.Add(new Hit { Bounds = new(start, y, width, 30), Action = "slider", Value = key, Label = title, Min = min, Max = max });
    }
    public void Meter(float x, float y, float w, float fraction)
    {
        Box(x, y, w, 10, null, Border); Box(x + 1, y + 1, (w - 2) * fraction, 8, Text);
    }
}
