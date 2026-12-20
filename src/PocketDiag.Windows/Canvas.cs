using static PocketDiag.Win;
namespace PocketDiag;

internal sealed class Canvas : IDisposable
{
    private readonly nint dc, image, previous;
    private readonly double scale;
    private readonly Dictionary<(int,int,string),nint> fonts = [];
    private static int Color(int rgb) => (rgb & 255) << 16 | (rgb & 65280) | (rgb>>16);
    private int P(int v) => (int)Math.Round(v*scale);
    public Canvas(nint target,int width,int height,double zoom)
    {
        dc = CreateCompatibleDC(target);
        image = CreateCompatibleBitmap(target,width,height);
        previous = SelectObject(dc,image);
        scale = zoom;
        SetBkMode(dc,1);
    }

    internal void Box(int x,int y,int w,int h,int fill,int radius=0,int stroke=-1)
    {
        if (w<=0 || h<=0) return;
        nint pen=CreatePen(0,1,Color(stroke<0 ? fill : stroke)), brush=CreateSolidBrush(Color(fill));
        nint savePen=SelectObject(dc,pen),saveBrush=SelectObject(dc,brush);
        RoundRect(dc,P(x),P(y),P(x+w),P(y+h),P(radius*2),P(radius*2));
        SelectObject(dc,saveBrush); SelectObject(dc,savePen);
        DeleteObject(brush); DeleteObject(pen);
    }

    internal void Stroke(int x,int y,int x2,int y2,int color,int thickness=1)
    {
        nint pen=CreatePen(0,Math.Max(1,P(thickness)),Color(color));
        nint old=SelectObject(dc,pen);
        MoveToEx(dc,P(x),P(y),0); LineTo(dc,P(x2),P(y2));
        SelectObject(dc,old); DeleteObject(pen);
    }

    internal int Text(string text,int x,int y,int width,int height,int size,int color,int weight=400,
        uint align=0,string family="Segoe UI", bool wrap=false,bool measure=false)
    {
        if (width<=0) return 0;
        var key=(size,weight,family);
        if (!fonts.TryGetValue(key,out nint font))
        {
            font = CreateFontW(-P(size),0,0,0,weight,0,0,0,1,0,0,5,0,family);
            fonts[key]=font;
        }
        nint old=SelectObject(dc,font);
        SetTextColor(dc,Color(color));
        var r=new Rect{L=P(x),T=P(y),R=P(x+width),B=P(y+height)};
        uint flags = 0x800u | align | (wrap ? 0x10u : 0x8024u) | (measure ? 0x400u : 0u);
        int h=DrawTextW(dc,text,text.Length,ref r,flags);
        SelectObject(dc,old);
        return (int)Math.Ceiling(h/scale);
    }

    internal void Clip(int x,int y,int w,int h) => IntersectClipRect(dc,P(x),P(y),P(x+w),P(y+h));
    internal void Unclip() => SelectClipRgn(dc,0);
    internal void Present(nint target,int width,int height) => BitBlt(target,0,0,width,height,dc,0,0,0x00CC0020);
    public void Dispose()
    {
        SelectObject(dc,previous); DeleteObject(image); DeleteDC(dc);
        foreach (var f in fonts.Values) DeleteObject(f);
    }
}
