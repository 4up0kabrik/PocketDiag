using PocketDiag.Core;
using static PocketDiag.Win;
namespace PocketDiag;

internal static unsafe partial class Desktop
{
    private static bool watching,editing;
    private static string destination="";
    private static Counters? previous;

    private static void BeginMonitor()
    {
        session.History.Clear();
        previous=WindowsProbes.Times();
        session.Record(WindowsProbes.Snapshot(null,previous));
        watching=SetTimer(window,2,1000,0)!=0;
        if (!watching) MessageBoxW(window,"Таймер недоступен.","PocketDiag",48);
    }

    private static void StopMonitor()
    {
        editing=false;
        if (sensors) StopSensors();
        sensors=false;
        if (watching) KillTimer(window,2);
        watching=false;
    }

    private static void Tick()
    {
        var now=WindowsProbes.Times();
        session.Record(WindowsProbes.Snapshot(previous,now));
        previous=now;
        Redraw();
    }

    private static void SendPing()
    {
        if (!Echo.Address(destination,out _))
        {
            MessageBoxW(window,"Введите IPv4 из четырёх чисел через точку.","PocketDiag",48);
            return;
        }
        if (MessageBoxW(window,$"Отправить 4 запроса ICMP на {destination}?\r\nАдресат увидит исходный IP. Содержимое отчёта не передаётся.","Ping IPv4",0x124)!=6) return;
        editing=false;
        Start(()=>session.Ping(destination,cts!.Token));
    }

    private static void MonitorPage(Canvas c,int x,int w,int h)
    {
        if (sensors) { DrawSensors(c,x,w,h); return; }
        var history=session.History;
        c.Text(watching ? "Обновление каждую секунду" : "Обновление остановлено",x,102,w-307,34,16,Ink,600);
        Button(c,21,"Датчики GPU",x+w-295,102,136,34);
        Button(c,16,watching ? "Пауза" : "Начать заново",x+w-148,102,148,34);
        if (history.Count==0) return;
        int height=(h-225)/2;
        var last=history[^1];
        for (int i=0;i<2;i++)
        {
            int top=151+i*(height+14),color=i==0 ? Accent : 0x4369B3;
            double? Value(Sample s)=>i==0 ? s.Cpu : s.Ram;
            c.Box(x,top,w,height,White,10,Line);
            c.Text(i==0 ? "CPU" : "RAM",x+18,top+9,70,32,18,Ink,650);
            string label=i==0 ? "GetSystemTimes" : $"Доступно {Rules.Size(last.Available)} из {Rules.Size(last.Total)}";
            c.Text(label,x+90,top+10,w-270,30,13,Muted);
            string value=i==0 && history.Count==1 && watching ? "Замер…" : Sample.Percent(Value(last));
            c.Text(value,x+w-175,top+6,155,38,24,color,650,2);
            int l=x+57,r=x+w-22,b=top+height-19,t=top+55;
            for (int a=0;a<=2;a++)
            {
                int y=t+(b-t)*a/2;
                c.Stroke(l,y,r,y,Line);
                c.Text((100-a*50)+"%",x+3,y-10,45,20,11,Muted,400,2);
            }
            int px=-1,py=0;
            for(int k=0;k<history.Count;k++)
            {
                if (Value(history[k]) is not {} v) { px=-1; continue; }
                int xx=r-(history.Count-1-k)*(r-l)/59, yy=b-(int)Math.Round((b-t)*v/100);
                if (px>=0) c.Stroke(px,py,xx,yy,color,2);
                if (k==history.Count-1 || px<0) c.Box(xx-3,yy-3,6,6,color,3);
                px=xx; py=yy;
            }
        }
        c.Text($"{last.At:HH:mm:ss}   ·   До 60 замеров   ·   G — датчики GPU   ·   Пробел — пауза",x,h-46,w,26,13,Muted);
    }
}
