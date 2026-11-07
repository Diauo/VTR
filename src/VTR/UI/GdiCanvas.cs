using System.Drawing.Drawing2D;
namespace VTR.UI;
// Windows GDI+ backend, used by both the live form and --render.
internal sealed class GdiCanvas(Graphics graphics) : ICanvas, IDisposable
{
    readonly Dictionary<float,Font> fonts=new();
    public void Begin(Size size,float scale,Color background)
    { graphics.Clear(background); graphics.ScaleTransform(scale,scale); graphics.SmoothingMode=SmoothingMode.AntiAlias; graphics.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit; }
    public void Rectangle(RectangleF bounds,Color? fill,Color? stroke)
    { if(fill is {} f) { using var brush=new SolidBrush(f); graphics.FillRectangle(brush,bounds); } if(stroke is {} s) { using var pen=new Pen(s); graphics.DrawRectangle(pen,bounds.X,bounds.Y,bounds.Width,bounds.Height); } }
    public void Ellipse(RectangleF bounds,Color? fill,Color? stroke)
    { if(fill is {} f) { using var brush=new SolidBrush(f); graphics.FillEllipse(brush,bounds); } if(stroke is {} s) { using var pen=new Pen(s); graphics.DrawEllipse(pen,bounds); } }
    public void Line(PointF start,PointF end,Color color) { using var pen=new Pen(color); graphics.DrawLine(pen,start,end); }
    public void Polygon(PointF[] points,Color color) { using var pen=new Pen(color); graphics.DrawPolygon(pen,points); }
    public void Text(string text,RectangleF bounds,float size,Color color)
    {
        if(!fonts.TryGetValue(size,out var font)) fonts[size]=font=new Font("Microsoft YaHei UI",size,FontStyle.Regular,GraphicsUnit.Pixel);
        using var brush=new SolidBrush(color);
        using var format=new StringFormat { Trimming=StringTrimming.EllipsisCharacter, FormatFlags=StringFormatFlags.NoWrap, LineAlignment=StringAlignment.Center };
        graphics.DrawString(text,font,brush,bounds,format);
    }
    public void Dispose() { foreach(var font in fonts.Values) font.Dispose(); }
}
