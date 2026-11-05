using System.Drawing;
using VTR.UI;

int checks = 0;
void Require(bool condition, string message)
{
    checks++;
    if (!condition) throw new InvalidOperationException(message);
}
foreach (var (width, height, scale) in new[] { (1120, 760, 1f), (1400, 950, 1.25f), (1680, 1140, 1.5f), (960, 700, 1f) })
{
    var viewport = new RectangleF(0, 0, width / scale, height / scale);
    var layout = new ConsoleLayout(viewport.Width, viewport.Height);
    foreach (var region in new[] { layout.Sidebar, layout.Dock, layout.Ptt, layout.Meter, layout.Bgm, layout.Members })
    {
        Require(region.Width > 0 && region.Height > 0, "Nonpositive region");
        Require(viewport.Contains(region), "Region escapes viewport");
    }
    Require(layout.Dock.Contains(layout.Ptt) && layout.Dock.Contains(layout.Meter) && layout.Dock.Contains(layout.Bgm), "Dock escapes");
    Require(!layout.Ptt.IntersectsWith(layout.Meter) && !layout.Meter.IntersectsWith(layout.Bgm), "Dock overlaps");
    Require(!layout.Members.IntersectsWith(layout.Dock), "Members overlap dock");
    foreach (int count in new[] { 0, 1, 8, 9, 80 })
    foreach (float desiredWidth in new[] { 80f, 143f, 5000f })
    {
        var arranged = layout.ArrangeMembers(Enumerable.Repeat(desiredWidth, Math.Min(count, 8)).ToArray(), count);
        Require(arranged.Visible.Length == Math.Min(count, 8), "Incorrect visible member count");
        Require(arranged.Overflow.HasValue == (count > 8), "Incorrect collapse behavior");
        var regions = arranged.Visible.Concat(arranged.Overflow.HasValue ? new[] { arranged.Overflow.Value } : Array.Empty<RectangleF>()).ToArray();
        foreach (var region in regions) Require(layout.Members.Contains(region), "Member escapes available space");
        for (int i = 0; i < regions.Length; i++)
        for (int j = i + 1; j < regions.Length; j++) Require(!regions[i].IntersectsWith(regions[j]), "Members overlap");
    }
    Console.WriteLine($"PASS {width}x{height}@{scale}: dock, wrapping, long callsigns, collapse");
}
Console.WriteLine($"PASS {checks} geometry assertions");
