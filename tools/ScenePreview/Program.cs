using System.Drawing;
using System.Text.Json;
using VTR.UI;

// Linux uses this exact production scene, then rasterize.py turns its primitives into PNGs.
string directory;
IEnumerable<(int Width, int Height, float Scale, string Screen, string Name)> jobs;
if (args.Length > 0 && args[0] == "--render")
{
    var r = RenderRequest.Parse(args);
    if (r.Source != "demo") throw new ArgumentException("Use VTR.exe for api rendering; ScenePreview is offline only.");
    directory = Path.GetDirectoryName(Path.GetFullPath(r.Output))!;
    jobs = [(r.Width, r.Height, r.Scale, r.Screen, Path.GetFileNameWithoutExtension(r.Output))];
}
else
{
    directory = args.Length > 0 ? args[0] : "docs/prototype-renders";
    var all = new List<(int, int, float, string, string)>();
    foreach (string page in DemoState.Screens) all.Add((1120, 760, 1, page, page + "-1120x760@1"));
    foreach (string page in new[] { "lobby", "vr", "roles", "broadcast" }) all.Add((1680, 1140, 1.5f, page, page + "-1680x1140@1.5"));
    foreach (string page in new[] { "lobby", "vr" }) all.Add((960, 700, 1, page, page + "-960x700@1"));
    jobs = all;
}
Directory.CreateDirectory(directory);
int count = 0;
foreach (var (width, height, scale, page, name) in jobs)
{
    var state = DemoState.Fixture(page); var canvas = new RecordingCanvas();
    using var scene = new Scene(canvas, new Size(width, height), scale, state);
    PrototypeScene.Draw(scene, state);
    foreach (var hit in scene.Hits)
        if (hit.Bounds.Left < 0 || hit.Bounds.Top < 0 || hit.Bounds.Right > scene.Width || hit.Bounds.Bottom > scene.Height - 28)
            throw new InvalidOperationException($"OUTSIDE {page} {width} {hit.Label} {hit.Bounds}");
    for (int i = 0; i < scene.Hits.Count; i++) for (int j = i + 1; j < scene.Hits.Count; j++)
        if (scene.Hits[i].Bounds.IntersectsWith(scene.Hits[j].Bounds)) throw new InvalidOperationException($"OVERLAP {page}: {scene.Hits[i].Label} / {scene.Hits[j].Label}");
    File.WriteAllText(Path.Combine(directory, name + ".json"), JsonSerializer.Serialize(new { width, height, scale, backend = "Production prototype scene / portable rasterization", commands = canvas.Commands }));
    count++;
}
Console.WriteLine($"SCENE_CHECK renders={count} failures=0");
sealed class RecordingCanvas : ICanvas
{
    public List<object> Commands { get; } = [];
    static string? Hex(Color? c) => c.HasValue ? $"#{c.Value.R:X2}{c.Value.G:X2}{c.Value.B:X2}" : null;
    static float[] Rect(RectangleF r) => [r.X, r.Y, r.Width, r.Height];
    public void Begin(Size size, float scale, Color background) => Commands.Add(new { kind = "background", fill = Hex(background) });
    public void Rectangle(RectangleF bounds, Color? fill, Color? stroke) => Commands.Add(new { kind = "rect", rect = Rect(bounds), fill = Hex(fill), stroke = Hex(stroke) });
    public void Ellipse(RectangleF bounds, Color? fill, Color? stroke) => Commands.Add(new { kind = "ellipse", rect = Rect(bounds), fill = Hex(fill), stroke = Hex(stroke) });
    public void Line(PointF start, PointF end, Color color) => Commands.Add(new { kind = "line", points = new[] { start.X, start.Y, end.X, end.Y }, stroke = Hex(color) });
    public void Text(string text, RectangleF bounds, float size, Color color) => Commands.Add(new { kind = "text", text, rect = Rect(bounds), size, fill = Hex(color) });
}
