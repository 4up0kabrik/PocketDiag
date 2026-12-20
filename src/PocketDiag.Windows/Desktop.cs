using System.Runtime.InteropServices;
using PocketDiag.Core;
using static PocketDiag.Win;
namespace PocketDiag;

internal static unsafe partial class Desktop
{
    private const string ClassName = "PocketDiag.Monitor.100.ru";
    private static Session session = null!;
    private static nint window;
    private static double zoom;
    private static Section page;
    private static int hover=-1, scroll, limit, viewport, trackX, trackY, thumbY, thumbH, dragY, wheel;
    private static bool dragging;
    private static void ScrollTo(int y)
    {
        scroll=Math.Clamp(y,0,limit);
        hover=-1;
        Redraw();
    }
    private static readonly List<(int x,int y,int w,int h,int id)> hits=[];
    private static CancellationTokenSource? cts;
    private static Task? job;
    private static volatile string progress="";
    private static bool verifying,focused,closeAfterStop;
    private static bool Busy => job != null;

    internal static int Run(Session model)
    {
        session = model;
        SetProcessDPIAware();
        var dc = GetDC(0);
        int dpi = GetDeviceCaps(dc,88);
        ReleaseDC(0,dc);
        if (SystemParametersInfoW(48,0,out var work,0)==0) work=new Rect{R=1024,B=700};
        int width=work.R-work.L,height=work.B-work.T;
        zoom=Math.Max(.65,Math.Min(Math.Max(1,dpi/96.0),Math.Min(width/850.0,height/600.0)));
        var module=GetModuleHandleW(0);
        fixed (char* name=ClassName)
        {
            var wc=new Class{Size=(uint)sizeof(Class),Instance=module,Icon=LoadImageW(module,32512,1,32,32,0x8000),
                SmallIcon=LoadImageW(module,32512,1,16,16,0x8000),Name=(nint)name,
                Cursor=LoadCursorW(0,32512),Proc=(nint)(delegate* unmanaged<nint,uint,nuint,nint,nint>)&WindowProc};
            if (RegisterClassExW(ref wc)==0) throw new InvalidOperationException();
        }
        int w=Math.Min(width,(int)(1100*zoom)),h=Math.Min(height,(int)(740*zoom));
        window=CreateWindowExW(0,ClassName,"PocketDiag    •    Диагностика компьютера",0x00CF0000,
            work.L+(width-w)/2,work.T+(height-h)/2,w,h,0,0,module,0);
        if (window==0) throw new InvalidOperationException();
        uint pid;
        if (GetConsoleProcessList(&pid,1)==1) FreeConsole();
        ShowWindow(window,5);
        Start(() => {
            session.Discover(cts!.Token,Progress);
            session.Scan(Section.Hardware,cts.Token,Progress);
        });
        int result;
        Msg message;
        while ((result=GetMessageW(out message,0,0,0))>0)
        {
            TranslateMessage(ref message);
            DispatchMessageW(ref message);
        }
        return result < 0 ? 3 : (int)message.W;
    }

    private static void Progress(string text) => progress=text;
    private static void Redraw() { if (window != 0) InvalidateRect(window,0,0); }
    private static void Reset()
    {
        hover=-1; scroll=limit=wheel=0;
        if (dragging) { dragging=false; ReleaseCapture(); }
        string title=(page,focused) switch
        {
            (Section.Storage,true)=>"SMART",
            (Section.Events,true)=>"Ошибки дисков",
            _=>Session.Names[(int)page]
        };
        SetWindowTextW(window,title+"    •    PocketDiag");
        Redraw();
    }

    private static void Start(Action read)
    {
        if (Busy) return;
        Reset();
        cts=new();
        progress="Подготовка";
        job=Task.Run(read);
        SetWindowTextW(window,"Проверка    •    PocketDiag");
        SetTimer(window,1,100,0);
        Redraw();
    }

    private static void Finish()
    {
        if (job?.IsCompleted == true)
        {
            KillTimer(window,1);
            var error=job.Exception;
            job=null;
            verifying=false;
            cts!.Dispose(); cts=null;
            if (closeAfterStop) { DestroyWindow(window); return; }
            if (error!=null) MessageBoxW(window,"Не все данные доступны. Обновите список томов.","PocketDiag",48);
            Reset();
        }
        Redraw();
    }

    private static void ActionFor(int action)
    {
        if (Busy) { if (action==10)  cts?.Cancel(); return; }
        if (action is >=0 and <=10) StopMonitor();
        if (action is >=0 and <=9)
        {
            page=(Section)action;
            showAll=false;
            focused=false;
            Reset();
            if (page==Section.Monitor) BeginMonitor();
            if (page is Section.Storage or Section.Events or Section.Boot or Section.Battery or Section.Hardware or Section.Network)
                Start(() => session.Scan(page,cts!.Token,Progress));
        }
        else if (action==10)
        {
            page=Section.Overview;
            Start(() => session.RefreshQuick(cts!.Token,Progress));
        }
        else if (action==11) Start(() => session.Discover(cts!.Token,Progress));
        else if (action is 14 or 15) SaveReport(action==15);
        else if (action==16)
        {
            if (sensors)
            {
                if (watching) { StopSensors(); watching=false; }
                else StartSensors();
            }
            else if (watching) StopMonitor();
            else BeginMonitor();
            Redraw();
        }
        else if (action==21 && page==Section.Monitor) SwitchSensors();
        else if (action==22 && sensors && session.Sensors.LastOrDefault()?.Devices.Count is >0)
        {
            gpuIndex=(gpuIndex+1)%session.Sensors[^1].Devices.Count;
            Redraw();
        }
        else if (action==17) { editing=true; destination=""; Redraw(); }
        else if (action==18) SendPing();
        else if (action==19) { editing=false; Redraw(); }
        else if (action==20) { showAll=!showAll; Reset(); }
        else if (action==23 && page==Section.Systems) VerifyFiles();
        else if (action==24 && page is Section.Storage or Section.Events) { focused=!focused; Reset(); }
        else if (action>=100 && session.Select(action-100)) Reset();
    }

    private static void VerifyFiles()
    {
        var plans=SystemFiles.Plans(session);
        if (plans.Count==0) { MessageBoxW(window,SystemFiles.NoTarget,"SFC",48); return; }
        foreach(var plan in plans)
        {
            if (!plan.Target.Live)
            {
                string msg=$"Выбранная Windows — {plan.Target.Name}.\r\nИспользовать {plan.BootVolume!.Label} как её загрузочный том?\r\n\r\n"+
                    "«Нет» покажет следующий вариант, «Отмена» завершит выбор. Если не уверены, отмените проверку.";
                int choice=MessageBoxW(window,msg,"Загрузочный том",0x233);
                if (choice==7) continue;
                if (choice!=6) return;
            }
            if (MessageBoxW(window,plan.Description,"Проверка целостности Windows",0x134)!=6) return;
            verifying=true;
            Start(()=>session.RecordIntegrity(plan.Target,SystemFiles.Run(session,plan,cts!.Token,Progress)));
            return;
        }
        MessageBoxW(window,"Загрузочный том не выбран. Проверка отменена.","SFC",64);
    }

    private static void SaveReport(bool json)
    {
        try
        {
            char* file=stackalloc char[512];
            var span=new Span<char>(file,512);
            span.Clear();
            string suffix=json ? "json" : "txt";
            string choices=json ? "JSON (*.json)\0*.json\0\0" : "Текстовый отчёт (*.txt)\0*.txt\0\0";
            $"PocketDiag-{DateTime.Now:yyyyMMdd-HHmmss}.{suffix}".AsSpan().CopyTo(span);
            fixed (char* filter=choices, ext=suffix, title="Выберите папку для нового отчёта")
            {
                // OFN_NOTESTFILECREATE, NOCHANGEDIR, DONTADDTORECENT, NO_DEREFERENCE_LINKS.
                var save=new Save{Size=sizeof(Save), Owner=window, Filter=(nint)filter,Index=1,
                    File=(nint)file,MaxFile=512,Title=(nint)title,Default=(nint)ext,Flags=0x02000000|0x00100000|0x80000|0x10000|0x800|0x8|0x4};
                if (GetSaveFileNameW(ref save)==0)
                {
                    if (CommDlgExtendedError()!=0) MessageBoxW(window,"Диалог сохранения недоступен.","PocketDiag",48);
                    return;
                }
            }
            string path=new(file);
            string msg=$"Создать новый отчёт для «{session.TargetName}»?\r\n\r\n{path}\r\n\r\nУбедитесь, что выбран надёжный носитель. Существующий файл не будет заменён.";
            if (MessageBoxW(window,msg,"Сохранение отчёта",0x124)!=6) return;
            Export.SaveNew(path,json ? session.Json() : session.Report(),session.Host,json);
            MessageBoxW(window,"Отчёт сохранён.\r\n"+path,"PocketDiag",64);
        }
        catch (ArgumentException e) { MessageBoxW(window,e.Message,"PocketDiag",48); }
        catch (Exception e) { MessageBoxW(window,$"Не удалось создать отчёт (0x{e.HResult:X8}). Проверьте права и выберите новое имя.","PocketDiag",48); }
    }

    private static int Hit(nint point)
    {
        int x=(int)((short)((long)point & 65535)/zoom),y=(int)((short)((long)point>>16)/zoom);
        foreach (var r in hits)
            if ((r.id<100 || y>=trackY && y<trackY+viewport) && x>=r.x && x<r.x+r.w && y>=r.y && y<r.y+r.h) return r.id;
        return -1;
    }

    [UnmanagedCallersOnly]
    private static nint WindowProc(nint w,uint msg,nuint wp,nint lp)
    {
        try
        {
            switch (msg)
            {
                case 0x24: // MINMAXINFO
                    ((int*)lp)[6]=(int)(825*zoom); ((int*)lp)[7]=(int)(570*zoom); return 0;
                case 0x14: return 1;
                case 0x05: Redraw(); return 0;
                case 0x317: // WM_PRINT
                case 0x318: // WM_PRINTCLIENT, including window previews
                    GetClientRect(w,out var client);
                    if (wp != 0 && client.R>0 && client.B>0) Paint((nint)wp,client.R,client.B);
                    return 0;
                case 0x0F:
                    byte* ps=stackalloc byte[96];
                    var dc=BeginPaint(w,ps);
                    try
                    {
                        GetClientRect(w,out var r);
                        if (r.R>0 && r.B>0) Paint(dc,r.R,r.B);
                    }
                    finally { EndPaint(w,ps); }
                    return 0;
                case 0x113:
                    if (wp==3 && sensors && watching) SensorTick();
                    else if (wp==2 && watching && !sensors) Tick();
                    else if (wp==1) Finish();
                    return 0;
                case 0x102:
                    if (editing && destination.Length<15 && (wp==46 || wp is >=48 and <=57))
                    { destination+=(char)wp; Redraw(); }
                    return 0;
                case 0x200:
                    if (dragging)
                    {
                        int mouseY=(int)((short)((long)lp>>16)/zoom);
                        ScrollTo((int)Math.Round((mouseY-dragY-trackY)*(double)limit/Math.Max(1,viewport-thumbH)));
                        return 0;
                    }
                    int hit=Hit(lp);
                    if (hover!=hit) { hover=hit; Redraw(); }
                    SetCursor(LoadCursorW(0,hit>=0 ? 32649 : 32512));
                    return 0;
                case 0x201:
                    int px=(int)((short)((long)lp&65535)/zoom), py=(int)((short)((long)lp>>16)/zoom);
                    if (!Busy && limit>0 && px>=trackX-5 && px<trackX+12 && py>=trackY && py<trackY+viewport)
                    {
                        if (py>=thumbY && py<thumbY+thumbH) { dragging=true; dragY=py-thumbY; SetCapture(w); }
                        else ScrollTo(scroll+(py<thumbY?-viewport:viewport));
                    }
                    else ActionFor(Hit(lp));
                    return 0;
                case 0x202: if (dragging) { dragging=false; ReleaseCapture(); } return 0;
                case 0x215: dragging=false; return 0;
                case 0x20A:
                    wheel+=(short)(wp>>16)*72;
                    ScrollTo(scroll-wheel/120);
                    wheel%=120;
                    return 0;
                case 0x100:
                    int key=(int)wp;
                    if (editing)
                    {
                        if (key==8 && destination.Length>0) destination=destination[..^1];
                        if (key==27) editing=false;
                        if (key==13) ActionFor(18);
                        Redraw();
                        return 0;
                    }
                    if (key is >=49 and <=57) ActionFor(key-49);
                    else if (key==48) ActionFor(9);
                    else if (key==73 && page==Section.Systems) ActionFor(23);
                    else if (key==68 && page is Section.Storage or Section.Events) ActionFor(24);
                    else if (key==71 && page==Section.Monitor) ActionFor(21);
                    else if (key==9 && sensors) ActionFor(22);
                    else if (key==32 && page==Section.Monitor) ActionFor(16);
                    else if (key==80 && page==Section.Network) ActionFor(17);
                    else if (key==116 || (key==27 && Busy)) ActionFor(10);
                    else if (key is 40 or 39) ScrollTo(scroll+36);
                    else if (key is 38 or 37) ScrollTo(scroll-36);
                    else if (key==34) ScrollTo(scroll+viewport-20);
                    else if (key==33) ScrollTo(scroll-viewport+20);
                    else if (key==36) ScrollTo(0);
                    else if (key==35) ScrollTo(limit);
                    else if (key==27) ActionFor(0);
                    else if (key==13 && page==Section.Report) ActionFor(14);
                    return 0;
                case 0x10:
                    if (verifying) closeAfterStop=true;
                    StopMonitor();
                    cts?.Cancel();
                    if (!verifying) DestroyWindow(w);
                    return 0;
                case 0x02: PostQuitMessage(0); return 0;
            }
        }
        catch (Exception) { PostQuitMessage(3); return 0; }
        return DefWindowProcW(w,msg,wp,lp);
    }
}
