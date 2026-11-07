using System.Drawing;
using VTR.UI;
int checks=0;
void Require(bool condition,string message) { checks++; if(!condition) throw new InvalidOperationException(message); }
foreach(var (width,height,scale) in new[]{(1120,760,1f),(1400,950,1.25f),(1680,1140,1.5f),(960,760,1f)})
foreach(var page in new[]{"login","lobby","broadcast","vr","members","bgm","settings","admin"})
foreach(bool admin in new[]{true,false})
{
    var state=ViewState.Fixture(page); state.Admin=admin;
    using var scene=new Scene(new NullCanvas(),new Size(width,height),scale); ConsoleScene.Draw(scene,state);
    foreach(var hit in scene.Hits) Require(hit.Bounds.Width>0&&hit.Bounds.Height>0&&hit.Bounds.Left>=0&&hit.Bounds.Top>=0&&hit.Bounds.Right<=scene.Width&&hit.Bounds.Bottom<=scene.Height-32,$"Control out of bounds {width} {page} {hit.Action}");
    for(int i=0;i<scene.Hits.Count;i++) for(int j=i+1;j<scene.Hits.Count;j++) Require(!scene.Hits[i].Bounds.IntersectsWith(scene.Hits[j].Bounds),$"Overlapping controls {width} {page}");
    if(!admin) Require(!scene.Hits.Any(h=>h.Action is "save-channel" or "grant" or "upload" or "delete-track"||h.Action=="page"&&h.Value=="admin"),"Non-admin management entry");
    if(page=="broadcast") Require(state.Exclusive&&state.Channels.Count(c=>c.Joined)==1,"Broadcast fixture is not exclusive");
    if(page=="login") { Require(scene.Hits.Count(h=>h.Action=="auth")==3,"Missing authentication modes"); Require(!scene.Hits.Any(h=>h.Action is "page" or "channel" or "member"),"Login leaked application shell"); }
    if(page=="vr") Require(scene.Hits.Count(h=>h.Action=="mapping")==4,"Missing VR slots");
    if(page=="bgm") foreach(var action in new[]{"play","pause","resume","stop","loop"}) Require(scene.Hits.Any(h=>h.Action==action),"Missing BGM action "+action);
}
// Server-disabled authentication and passive BGM must disable their actions.
var disabled=ViewState.Fixture("login"); disabled.Auth=new[]{false,true,false};
using(var scene=new Scene(new NullCanvas(),new Size(1120,760),1)) { ConsoleScene.Draw(scene,disabled); Require(scene.Hits.Where(h=>h.Action=="auth").Count(h=>h.Enabled)==1,"Auth capability ignored"); }
var passive=ViewState.Fixture("bgm"); passive.BgmControl=false;
using(var scene=new Scene(new NullCanvas(),new Size(1120,760),1)) { ConsoleScene.Draw(scene,passive); Require(scene.Hits.Where(h=>h.Action is "play" or "pause" or "resume" or "stop" or "loop").All(h=>!h.Enabled),"Passive listener controls enabled"); }
Console.WriteLine($"PASS {checks} layout, permission and input assertions");
sealed class NullCanvas : ICanvas
{
    public void Begin(Size size,float scale,Color color) { }
    public void Rectangle(RectangleF bounds,Color? fill,Color? stroke) { }
    public void Ellipse(RectangleF bounds,Color? fill,Color? stroke) { }
    public void Line(PointF start,PointF end,Color color) { }
    public void Polygon(PointF[] points,Color color) { }
    public void Text(string text,RectangleF bounds,float size,Color color) { }
}
