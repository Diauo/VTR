using System;
using System.Collections.Generic;
using System.Drawing;

namespace VTR.UI
{
    public interface ICanvas
    {
        void Begin(Size size,float scale,Color background);
        void Rectangle(RectangleF bounds,Color? fill,Color? stroke);
        void Ellipse(RectangleF bounds,Color? fill,Color? stroke);
        void Line(PointF start,PointF end,Color color);
        void Polygon(PointF[] points,Color color);
        void Text(string text,RectangleF bounds,float size,Color color);
    }
    public sealed class Hit
    {
        public RectangleF Bounds; public string Action = "", Value = "", Label = ""; public bool Enabled = true, Hold;
    }
    // All coordinates are logical 96-DPI units. One transform serves drawing and hit testing.
    public sealed class Scene : IDisposable
    {
        public static readonly Color Background=ColorTranslator.FromHtml("#0B0C0E"), Panel=ColorTranslator.FromHtml("#14171B"), Border=ColorTranslator.FromHtml("#23272C"),
            Text=ColorTranslator.FromHtml("#F0F3F5"), Secondary=ColorTranslator.FromHtml("#B9BEC4"), Muted=ColorTranslator.FromHtml("#8A9098"), Accent=ColorTranslator.FromHtml("#5BE49B"), Danger=ColorTranslator.FromHtml("#FF8585");
        readonly ICanvas g;
        public readonly List<Hit> Hits=new List<Hit>();
        public float Scale; public float Width, Height; public string Focus="", Hover="";
        public Scene(ICanvas graphics, Size size, float scale)
        {
            g=graphics; Scale=scale; Width=size.Width/scale; Height=size.Height/scale;
            g.Begin(size,scale,Background);
        }
        public void Dispose() { }
        public void Box(float x,float y,float w,float h,Color color,bool outline=false)
        { g.Rectangle(new RectangleF(x,y,w,h),color,outline ? Border : (Color?)null); }
        public void Line(float x,float y,float x2,float y2,Color color) { g.Line(new PointF(x,y),new PointF(x2,y2),color); }
        public void Dot(float x,float y,float radius,Color color) { g.Ellipse(new RectangleF(x-radius,y-radius,radius*2,radius*2),color,null); }
        public void Label(string text,float x,float y,float w,float h=24,float size=12,Color? color=null)
        { g.Text(text,new RectangleF(x,y,w,h),size,color??Text); }
        public void Button(string title,float x,float y,float w,string action,string value="",bool enabled=true,bool primary=false,float h=32,bool hold=false)
        {
            Box(x,y,w,h,!enabled?Color.FromArgb(17,19,22):Hover==action+":"+value?Color.FromArgb(46,55,62):primary?Color.FromArgb(30,65,48):Color.FromArgb(27,31,36),true);
            if(primary) Box(x,y,3,h,Accent);
            Label(title,x+10,y,w-20,h,12,enabled?(primary?Accent:Text):Muted);
            if(Focus==action+":"+value) g.Rectangle(new RectangleF(x+2,y+2,w-4,h-4),null,Accent);
            Hits.Add(new Hit { Bounds=new RectangleF(x,y,w,h),Action=action,Value=value,Label=title,Enabled=enabled,Hold=hold });
        }
        public void Field(string caption,string value,float x,float y,float w,string key,bool password=false)
        {
            Label(caption,x,y,w,20,11,Secondary); Button(password&&value.Length>0?new string('●',Math.Min(16,value.Length)):value,x,y+23,w,"field",key,true,false,32);
        }
        public void Card(string title,string index,float x,float y,float w,float h)
        { Box(x,y,w,h,Panel,true); Label(index,x+14,y+10,38,24,10,Accent); Label(title,x+53,y+10,w-65,24,15); Line(x+14,y+44,x+w-14,y+44,Border); }
        public void Meter(float x,float y,float w,float level)
        { for(int i=0;i<24;i++) Box(x+i*w/24,y,w/24-3,9,i<level*24?Accent:Border); }
        public void Controller(float x,float y,float w,float h,ViewState s)
        {
            float cx=x+w*.44f, cy=y+h*.52f;
            g.Ellipse(new RectangleF(cx-42,cy-40,84,48),null,Secondary); g.Polygon(new[] { new PointF(cx-23,cy),new PointF(cx+23,cy),new PointF(cx+8,cy+65),new PointF(cx-14,cy+65) },Secondary);
            Dot(cx,cy-18,9,Border); Dot(cx,cy-18,3,Accent);
            Dot(cx+23,cy+4,4,s.Trigger?Accent:Secondary); Dot(cx-17,cy+27,4,s.Grip?Accent:Secondary);
            Line(cx,cy-18,x+14,y+10,Muted); Label("摇杆",x+4,y-10,65,20,11,Secondary);
            Line(cx+23,cy+4,x+w-60,y+38,Muted); Label("扳机",x+w-62,y+16,60,20,11,s.Trigger?Accent:Secondary);
            Line(cx-17,cy+27,x+12,y+h-18,Muted); Label("握持",x+4,y+h-14,60,20,11,s.Grip?Accent:Secondary);
        }
    }
}
