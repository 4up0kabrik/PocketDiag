using System.Runtime.InteropServices;
namespace PocketDiag;

internal static unsafe class Win
{
    private const string U = "user32.dll", G = "gdi32.dll";
    [StructLayout(LayoutKind.Sequential)]
    internal struct Rect { internal int L,T,R,B; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct Class
    {
        internal uint Size,Style;
        internal nint Proc;
        internal int ClassExtra,WindowExtra;
        internal nint Instance,Icon,Cursor,Brush,Menu,Name,SmallIcon;
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct Msg { internal nint Window; internal uint Code; internal nuint W; internal nint L; internal uint Time; internal int X,Y; internal uint Private; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct Save
    {
        internal int Size;
        internal nint Owner,Instance,Filter,CustomFilter;
        internal int MaxFilter,Index;
        internal nint File;
        internal int MaxFile;
        internal nint TitleFile;
        internal int MaxTitle;
        internal nint Directory,Title;
        internal uint Flags;
        internal short Offset,Ext;
        internal nint Default,Data,Hook,Template,Reserved;
        internal uint Extra,FlagsEx;
    }

    [DllImport("kernel32.dll")] internal static extern nint GetModuleHandleW(nint name);
    [DllImport("kernel32.dll")] internal static extern uint GetConsoleProcessList(uint* ids,uint capacity);
    [DllImport("kernel32.dll")] internal static extern int FreeConsole();
    [DllImport(U)] internal static extern nint SetCapture(nint window);
    [DllImport(U)] internal static extern int ReleaseCapture();
    [DllImport(U)] internal static extern nint LoadImageW(nint module,nint name,uint type,int width,int height,uint flags);
    [DllImport(G)] internal static extern int IntersectClipRect(nint dc,int l,int t,int r,int b);
    [DllImport(G)] internal static extern int SelectClipRgn(nint dc,nint region);
    [DllImport(U)] internal static extern ushort RegisterClassExW(ref Class wc);
    [DllImport(U, CharSet=CharSet.Unicode, ExactSpelling=true)] internal static extern nint CreateWindowExW(uint ex,string cls,string caption,uint style,int x,int y,int w,int h,nint parent,nint menu,nint instance,nint param);
    [DllImport(U)] internal static extern nint DefWindowProcW(nint w,uint message,nuint wp,nint lp);
    [DllImport(U)] internal static extern int DestroyWindow(nint w);
    [DllImport(U,CharSet=CharSet.Unicode,ExactSpelling=true)] internal static extern int SetWindowTextW(nint w,string text);
    [DllImport(U)] internal static extern int GetMessageW(out Msg msg,nint w,uint first,uint last);
    [DllImport(U)] internal static extern int TranslateMessage(ref Msg msg);
    [DllImport(U)] internal static extern nint DispatchMessageW(ref Msg msg);
    [DllImport(U)] internal static extern int ShowWindow(nint w,int show);
    [DllImport(U)] internal static extern void PostQuitMessage(int code);
    [DllImport(U)] internal static extern nint LoadCursorW(nint instance,nint name);
    [DllImport(U)] internal static extern nint SetCursor(nint cursor);
    [DllImport(U)] internal static extern int SetProcessDPIAware();
    [DllImport(U)] internal static extern int SystemParametersInfoW(uint action,uint param,out Rect rect,uint update);
    [DllImport(U)] internal static extern int GetClientRect(nint w,out Rect rect);
    [DllImport(U)] internal static extern int InvalidateRect(nint w,nint rect,int erase);
    [DllImport(U)] internal static extern nint GetDC(nint w);
    [DllImport(U)] internal static extern int ReleaseDC(nint w,nint dc);
    [DllImport(U)] internal static extern nint BeginPaint(nint w,void* ps);
    [DllImport(U)] internal static extern int EndPaint(nint w,void* ps);
    [DllImport(U)] internal static extern nuint SetTimer(nint w,nuint id,uint delay,nint callback);
    [DllImport(U)] internal static extern int KillTimer(nint w,nuint id);
    [DllImport(U,CharSet=CharSet.Unicode,ExactSpelling=true)] internal static extern int MessageBoxW(nint w,string message,string title,uint flags);
    [DllImport("comdlg32.dll")] internal static extern int GetSaveFileNameW(ref Save save);
    [DllImport("comdlg32.dll")] internal static extern uint CommDlgExtendedError();
    [DllImport(G)] internal static extern int GetDeviceCaps(nint dc,int index);
    [DllImport(G)] internal static extern nint CreateCompatibleDC(nint dc);
    [DllImport(G)] internal static extern nint CreateCompatibleBitmap(nint dc,int width,int height);
    [DllImport(G)] internal static extern int BitBlt(nint dest,int x,int y,int w,int h,nint src,int sx,int sy,uint op);
    [DllImport(G)] internal static extern int DeleteDC(nint dc);
    [DllImport(G)] internal static extern nint SelectObject(nint dc,nint item);
    [DllImport(G)] internal static extern int DeleteObject(nint item);
    [DllImport(G)] internal static extern int SetBkMode(nint dc,int mode);
    [DllImport(G)] internal static extern int SetTextColor(nint dc,int color);
    [DllImport(G)] internal static extern nint CreateSolidBrush(int color);
    [DllImport(G)] internal static extern nint CreatePen(int style,int width,int color);
    [DllImport(G)] internal static extern int RoundRect(nint dc,int x,int y,int right,int bottom,int rx,int ry);
    [DllImport(G)] internal static extern int MoveToEx(nint dc,int x,int y,nint previous);
    [DllImport(G)] internal static extern int LineTo(nint dc,int x,int y);
    [DllImport(G,CharSet=CharSet.Unicode,ExactSpelling=true)]
    internal static extern nint CreateFontW(int h,int w,int esc,int orientation,int weight,uint italic,uint underline,uint strike,uint charset,uint output,uint clip,uint quality,uint pitch,string name);
    [DllImport(U,CharSet=CharSet.Unicode,ExactSpelling=true)]
    internal static extern int DrawTextW(nint dc,string text,int length,ref Rect rect,uint format);
}
