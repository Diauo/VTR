using System.Drawing;
using System.Text.Json;
using VTR.UI;

// Portable preview of the production scene. Rasterization is deliberately separate from native Windows acceptance.
string directory=args.Length>0?args[0]:"docs/batch6-renders";
Directory.CreateDirectory(directory);
var pages=new[]{"login","lobby","broadcast","vr","members","bgm","settings","admin"};
var sizes=new[]{(1120,760,1f),(1680,1140,1.5f)};
int failures=0;
foreach(var (width,height,scale) in sizes) foreach(var page in pages)
{
    if(scale>1 && page is not ("login" or "lobby" or "vr")) continue;
    var state=ViewState.Fixture(page); var canvas=new RecordingCanvas();
    using var scene=new Scene(canvas,new Size(width,height),scale);
    ConsoleScene.Draw(scene,state);
    foreach(var hit in scene.Hits)
    {
        if(hit.Bounds.Left<0||hit.Bounds.Top<0||hit.Bounds.Right>scene.Width||hit.Bounds.Bottom>scene.Height-32)
        { Console.Error.WriteLine($"OUTSIDE {page} {width} {hit.Action} {hit.Bounds}"); failures++; }
    }
    for(int i=0;i<scene.Hits.Count;i++) for(int j=i+1;j<scene.Hits.Count;j++)
    {
        var a=scene.Hits[i]; var b=scene.Hits[j];
        if(a.Bounds.IntersectsWith(b.Bounds)) { Console.Error.WriteLine($"OVERLAP {page} {width} {a.Action} / {b.Action}"); failures++; }
    }
    var name=$"{page}-{width}x{height}@{scale.ToString("0.##",System.Globalization.CultureInfo.InvariantCulture)}";
    File.WriteAllText(Path.Combine(directory,name+".json"),JsonSerializer.Serialize(new {width,height,scale,backend="portable scene preview / native GDI pending",commands=canvas.Commands}));
}
Console.WriteLine($"SCENE_CHECK pages={pages.Length} sizes={sizes.Length} failures={failures}");
Environment.ExitCode=failures==0?0:1;
sealed class RecordingCanvas : ICanvas
{
    public List<object> Commands {get;}=new();
    static string? Hex(Color? c)=>c.HasValue?$"#{c.Value.R:X2}{c.Value.G:X2}{c.Value.B:X2}":null;
    static float[] Rect(RectangleF r)=>new[]{r.X,r.Y,r.Width,r.Height};
    public void Begin(Size size,float scale,Color background)=>Commands.Add(new {kind="background",fill=Hex(background)});
    public void Rectangle(RectangleF bounds,Color? fill,Color? stroke)=>Commands.Add(new {kind="rect",rect=Rect(bounds),fill=Hex(fill),stroke=Hex(stroke)});
    public void Ellipse(RectangleF bounds,Color? fill,Color? stroke)=>Commands.Add(new {kind="ellipse",rect=Rect(bounds),fill=Hex(fill),stroke=Hex(stroke)});
    public void Line(PointF start,PointF end,Color color)=>Commands.Add(new {kind="line",points=new[]{start.X,start.Y,end.X,end.Y},stroke=Hex(color)});
    public void Polygon(PointF[] points,Color color)=>Commands.Add(new {kind="polygon",points=points.SelectMany(p=>new[]{p.X,p.Y}).ToArray(),stroke=Hex(color)});
    public void Text(string text,RectangleF bounds,float size,Color color)=>Commands.Add(new {kind="text",text,rect=Rect(bounds),size,fill=Hex(color)});
}
