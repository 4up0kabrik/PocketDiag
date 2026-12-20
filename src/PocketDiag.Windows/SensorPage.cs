using PocketDiag.Core;
using static PocketDiag.Win;
namespace PocketDiag;

internal static unsafe partial class Desktop
{
    private static bool sensors;
    private static int gpuIndex;
    private static Task<SensorFrame>? sampling;
    private static CancellationTokenSource? sensorStop;
    private static long nextSample;

    private static void StopSensors()
    {
        if (sensorStop!=null)
        {
            sensorStop.Cancel();
            var old=sensorStop;
            if (sampling is {} pending)
                _=pending.ContinueWith(t=>{ _=t.Exception; old.Dispose(); },TaskScheduler.Default);
            else old.Dispose();
        }
        sampling=null;
        sensorStop=null;
        KillTimer(window,3);
    }

    private static void SensorTick()
    {
        if (sensorStop==null || !watching || !sensors) return;
        if (sampling?.IsCompleted==true)
        {
            var frame=sampling.GetAwaiter().GetResult();
            sampling=null;
            session.RecordSensors(frame);
            if (frame.Devices.Count<=gpuIndex) gpuIndex=0;
            if (frame.Devices.Count==0 || frame.Issue!=null && frame.MaxMHz==null)
            {
                StopSensors();
                watching=false;
            }
            Redraw();
        }
        if (sampling==null && watching && Environment.TickCount64>=nextSample)
        {
            nextSample=Environment.TickCount64+2000;
            var token=sensorStop!.Token;
            sampling=Task.Run(()=>session.ReadSensors(token));
        }
    }

    private static void StartSensors()
    {
        StopSensors();
        sensorStop=new();
        nextSample=0;
        watching=SetTimer(window,3,120,0)!=0;
        if (watching) SensorTick();
        else { StopSensors(); MessageBoxW(window,"Таймер недоступен.","PocketDiag",48); }
        Redraw();
    }

    private static void SwitchSensors()
    {
        bool enabled=!sensors;
        StopMonitor();
        sensors=enabled;
        if (enabled)
        {
            gpuIndex=0;
            SetWindowTextW(window,"Датчики    •    PocketDiag");
            StartSensors();
        }
        else
        {
            Reset();
            BeginMonitor();
        }
        Redraw();
    }

    private static void DrawSensors(Canvas c,int x,int w,int h)
    {
        Button(c,21,"CPU и RAM",x,102,120,34);
        Button(c,16,watching ? "Пауза" : "Продолжить",x+w-138,102,138,34);
        var history=session.Sensors;
        string status=watching ? history.Count==0 ? "Чтение датчиков…" : "Опрос каждые 2 с" : "Опрос остановлен";
        c.Text(status,x+130,102,w-278,34,15,Muted,500,1);
        if (history.Count==0) return;

        SensorFrame last=history[^1];
        var rows=last.Describe();
        var cpu=rows[last.Devices.Count];
        int bottom=h-54;
        c.Box(x,bottom-75,w,75,White,9,Line);
        c.Text(cpu.Title,x+16,bottom-71,w-132,27,15,Ink,600);
        c.Text($"{last.At:HH:mm:ss}",x+w-116,bottom-71,100,27,13,Muted,400,2);
        c.Text(cpu.Detail,x+16,bottom-44,w-32,41,13,Muted,wrap:true);
        if (last.Devices.Count==0)
        {
            c.Text(rows[^1].Detail,x+12,166,w-25,h-320,16,Muted,wrap:true);
            return;
        }
        var gpu=last.Devices[gpuIndex];
        var description=rows[gpuIndex];
        c.Box(x,149,w,bottom-233,White,10,Line);
        c.Text(gpu.Name,x+17,156,w-163,28,17,Ink,600);
        if (last.Devices.Count>1) Button(c,22,$"GPU {gpuIndex+1} / {last.Devices.Count}  ›",x+w-128,156,113,30);
        c.Text(gpu.Source,x+17,183,w-153,22,13,Muted);
        int chartTop=241,chartBottom=bottom-150;
        int left=x+20,right=x+w-20;
        c.Text("Загрузка   "+Sample.Percent(gpu.Load),left,207,w/3-8,26,15,Accent,600);
        c.Text(gpu.Temp is {} degrees ? $"{degrees:F1} °C" : "Нет температуры",x+w/3,207,w/3,26,15,0xA25414,600,1);
        c.Text(gpu.Clock is {} mhz ? $"{mhz:F0} МГц" : "Нет частоты",x+2*w/3,207,w/3-20,26,15,Ink,600,2);
        for(int a=0;a<=2;a++)
        {
            int y=chartTop+(chartBottom-chartTop)*a/2;
            c.Stroke(left,y,right,y,Line);
        }
        int px=-1,py=0;
        for(int k=0;k<history.Count;k++)
        {
            var devices=history[k].Devices;
            if (gpuIndex>=devices.Count || devices[gpuIndex].Name!=gpu.Name || devices[gpuIndex].Load is not {} load)
            { px=-1; continue; }
            int xx=right-(history.Count-1-k)*(right-left)/59,yy=chartBottom-(int)Math.Round((chartBottom-chartTop)*load/100);
            if (px>=0) c.Stroke(px,py,xx,yy,Accent,2);
            if (px<0 || k==history.Count-1) c.Box(xx-3,yy-3,6,6,Accent,3);
            px=xx; py=yy;
        }
        string note=gpu.Thermal switch
        {
            true=>"Активно тепловое ограничение частоты. Проверьте охлаждение.",
            false=>"Драйвер не сообщает о тепловом ограничении.",
            _=>"Данных о тепловом ограничении нет."
        };
        if ((gpu.Reasons.GetValueOrDefault()&4)!=0) note+=" Лимит мощности активен.";
        c.Text(note,left,chartBottom+9,w-40,52,14,gpu.Thermal==true ? Tone(State.Attention) : Muted,wrap:true);
        c.Text(last.Issue??"G — сменить вид    ·    Пробел — пауза    ·    Tab — следующая видеокарта",x,h-46,w,34,13,Muted,wrap:true);
    }
}
