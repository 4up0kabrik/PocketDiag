using System.Runtime.InteropServices;
using PocketDiag.Core;

namespace PocketDiag;

internal sealed unsafe partial class WindowsProbes
{
    internal static Counters? Times()
    {
        using var api=new WindowsApi();
        var times=(delegate* unmanaged<ulong*,ulong*,ulong*,int>)api.Kernel("GetSystemTimes");
        ulong idle,kernel,user;
        return times!=null && times(&idle,&kernel,&user)!=0 ? new(idle,kernel,user) : null;
    }

    internal static Sample Snapshot(Counters? before,Counters? after)
    {
        using var api=new WindowsApi();
        var memory=(delegate* unmanaged<ulong*,int>)api.Kernel("GlobalMemoryStatusEx");
        ulong* status=stackalloc ulong[8];
        status[0]=64;
        bool ok=memory!=null && memory(status)!=0 && status[1]>0 && status[1]>=status[2];
        return new(DateTimeOffset.Now,Sample.Usage(before,after),ok?status[1]:null,ok?status[2]:null);
    }

    public Sample Measure(CancellationToken stop)
    {
        var start=Times();
        if (stop.WaitHandle.WaitOne(1000)) stop.ThrowIfCancellationRequested();
        return Snapshot(start,Times());
    }

    private static string Clean(string text) => new string(text.Where(c=>!char.IsControl(c)).ToArray()).Trim();

    public List<Finding> ReadHardware(CancellationToken stop)
    {
        using var api=new WindowsApi();
        var rows=new List<Finding>();
        const string bios=@"HARDWARE\DESCRIPTION\System\BIOS";
        const string cpu=@"HARDWARE\DESCRIPTION\System\CentralProcessor\0";
        var get=(delegate* unmanaged<nint,char*,char*,uint,uint*,char*,uint*,int>)api.Registry("RegGetValueW");
        string Value(string key,string name)
        {
            if (get==null) return "";
            char* buf=stackalloc char[512];
            uint bytes=1024;
            fixed(char* k=key,n=name)
                if (get(unchecked((int)0x80000002),k,n,2,null,buf,&bytes)!=0 || bytes is <2 or >1024) return "";
            return Clean(new string(buf,0,(int)bytes/2));
        }
        void Add(string name,string text,string source) =>
            rows.Add(new(text.Length==0 ? State.Unknown : State.Info,name,text.Length==0 ? "Источник недоступен или не вернул значение." : text,source));
        string Join(params string[] fields)=>string.Join(" · ",fields.Where(s=>s.Length>0));
        Add("Компьютер",Join(Value(bios,"SystemManufacturer"),Value(bios,"SystemProductName")),"HKLM / HARDWARE / BIOS");
        var count=(delegate* unmanaged<ushort,uint>)api.Kernel("GetActiveProcessorCount");
        uint threads=count==null ? 0 : count(0xffff);
        Add("Процессор",Join(Value(cpu,"ProcessorNameString"),threads==0 ? "" : $"Логических процессоров — {threads}"),"CentralProcessor / GetActiveProcessorCount");
        if (threads>64) rows.Add(new(State.Info,"Группы CPU","Мониторинг показывает основную группу процессоров потока.","GetSystemTimes"));
        var ram=Snapshot(null,null);
        Add("Оперативная память",ram.Total==null ? "" : $"Доступно ОС всего {Rules.Size(ram.Total)}, свободно {Rules.Size(ram.Available)}.","GlobalMemoryStatusEx");
        Add("BIOS",Join(Value(bios,"BIOSVendor"),Value(bios,"BIOSVersion"),Value(bios,"BIOSReleaseDate")),"HKLM / HARDWARE / BIOS");
        Add("Текущая среда",host.Name+" · "+host.Version,"Environment.OSVersion");
        stop.ThrowIfCancellationRequested();
        var adapters=new HashSet<string>();
        if (NativeLibrary.TryLoad(Path.Combine(Environment.SystemDirectory,"user32.dll"),out var lib))
        {
            try
            {
                if (NativeLibrary.TryGetExport(lib,"EnumDisplayDevicesW",out var ptr))
                {
                    var next=(delegate* unmanaged<nint,uint,byte*,uint,int>)ptr;
                    byte* d=stackalloc byte[840]; // DISPLAY_DEVICEW
                    for(uint i=0;i<64;i++)
                    {
                        *(uint*)d=840;
                        if (next(0,i,d,0)==0) break;
                        if ((*(uint*)(d+324)&8)!=0) continue;
                        string name=Clean(new string((char*)(d+68),0,128).Split('\0')[0]);
                        if (name.Length>0) adapters.Add(name);
                    }
                }
            }
            finally { NativeLibrary.Free(lib); }
        }
        if (adapters.Count==0) Add("Видеоадаптер","","EnumDisplayDevicesW");
        foreach(string name in adapters) Add("Видеоадаптер",name,"EnumDisplayDevicesW");
        return rows;
    }
}
