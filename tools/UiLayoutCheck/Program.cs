using System.Drawing;
using VTR.UI;

int checks = 0;
void Require(bool condition, string message) { checks++; if (!condition) throw new InvalidOperationException(message); }
foreach (var (width, height) in new[] { (1120, 760), (1400, 950), (1680, 1140), (960, 700) })
foreach (float requested in new[] { 1f, 1.25f, 1.5f })
{
    float scale = ConsoleLayout.Scale(width, height, requested);
    var viewport = new RectangleF(0, 0, width / scale, height / scale);
    var layout = new ConsoleLayout(viewport.Width, viewport.Height);
    foreach (var region in new[] { layout.Sidebar, layout.Content, layout.Devices, layout.Details, layout.Bindings, layout.Members, layout.Join, layout.Leave, layout.Select, layout.Ptt, layout.Emergency })
    {
        Require(region.Width > 0 && region.Height > 0, "Nonpositive region");
        Require(viewport.Contains(region), "Region escapes viewport");
    }
    Require(!layout.Content.IntersectsWith(layout.Sidebar) && !layout.Content.IntersectsWith(layout.Devices), "Columns overlap");
    Require(Math.Abs(layout.Content.Left - layout.Sidebar.Right - (layout.Devices.Left - layout.Content.Right)) < .01f, "Unequal column gutters");
    Require(layout.Join.Width == layout.Leave.Width, "Unequal membership button widths");
    Require(layout.Devices.Width - 32 > 0 && 686 <= viewport.Height, "Device groups escape viewport");
    var lobby = new[] { layout.Details, layout.Bindings, layout.Members, layout.Join, layout.Leave, layout.Select };
    for (int i = 0; i < lobby.Length; i++)
    for (int j = i + 1; j < lobby.Length; j++) Require(!lobby[i].IntersectsWith(lobby[j]), "Lobby actions overlap");
    Require(!layout.Ptt.IntersectsWith(layout.Emergency), "PTT overlaps emergency mute");
    Console.WriteLine($"PASS {width}x{height}@{requested}: lobby, VR, action bounds (effective {scale:0.00})");
}
Console.WriteLine($"PASS {checks} geometry assertions");

var current = new ChannelActions(true, false, false, true, true, true, true);
Require(!current.Enabled("join") && !current.Enabled("select") && current.Enabled("leave"), "Current channel exposes redundant actions");
var listening = current with { Current = false };
Require(!listening.Enabled("join") && listening.Enabled("select"), "Listening channel actions incorrect");
var unjoined = listening with { Joined = false };
Require(unjoined.Enabled("join") && !unjoined.Enabled("leave") && unjoined.Enabled("select"), "Unjoined channel actions incorrect");
Require(!(unjoined with { CanListen = false }).Enabled("join"), "Listen permission ignored");
Require(!(unjoined with { CanTransmit = false }).Enabled("select"), "Transmit permission ignored");
Require((current with { CanListen = false, CanTransmit = false }).Enabled("leave"), "Revoked permissions prevent leaving");
foreach (var blocked in new[] { current with { Connected = false }, current with { Busy = true }, current with { Speaking = true } })
foreach (var action in new[] { "join", "leave", "select" })
    Require(!blocked.Enabled(action), "Unavailable session exposes channel action");
Console.WriteLine($"PASS {checks} geometry and channel action assertions");
