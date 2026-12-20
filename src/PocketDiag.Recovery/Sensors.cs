using System.Runtime.InteropServices;
using PocketDiag.Core;

namespace PocketDiag;

internal sealed unsafe partial class WindowsProbes
{
    private static readonly SemaphoreSlim SensorSlot=new(1);
    private static nint SystemLibrary(string name)
    {
        string dir=Environment.SystemDirectory;
        return Path.IsPathFullyQualified(dir) && NativeLibrary.TryLoad(Path.Combine(dir,name),out var module) ? module : 0;
    }
    private static nint Function(nint lib,string name) =>
        lib!=0 && NativeLibrary.TryGetExport(lib,name,out var addr) ? addr : 0;

    public SensorFrame ReadSensors(CancellationToken stop)
    {
        if (!SensorSlot.Wait(0)) return new(DateTimeOffset.Now,null,null,[],"Драйвер ещё выполняет предыдущий запрос.");
        try
        {
            using var api=new WindowsApi();
            var (min,max)=CpuFrequency(api);
            var list=new List<Adapter>();
            var notes=new List<string>();
            if (host.Detected && !host.Recovery)
            {
                var engine=ReadEngines(stop);
                stop.ThrowIfCancellationRequested();
                ReadAdapters(list,engine);
                stop.ThrowIfCancellationRequested();
                ReadNvidia(list,notes,stop);
                if (engine==null && list.Any(a=>a.Data.Load==null))
                    notes.Add("Счётчик GPU Engine недоступен.");
            }
            else notes.Add("В среде восстановления опрос драйверов GPU отключён. Доступны только показания ОС.");
            return new(DateTimeOffset.Now,min,max,list.Select(a=>a.Data).ToList(),
                notes.Count==0 ? null : string.Join(" ",notes));
        }
        finally { SensorSlot.Release(); }
    }

    private static (uint?,uint?) CpuFrequency(WindowsApi api)
    {
        var count=(delegate* unmanaged<ushort,uint>)api.Kernel("GetActiveProcessorCount");
        uint n=count==null ? 0 : count(0xffff);
        if (n is 0 or >64) return (null,null);
        var lib=SystemLibrary("powrprof.dll");
        if (lib==0) return (null,null);
        try
        {
            var call=(delegate* unmanaged<int,nint,uint,uint*,uint,int>)Function(lib,"CallNtPowerInformation");
            uint[] info=new uint[6*n];
            fixed(uint* p=info)
                if (call==null || call(11,0,0,p,(uint)info.Length*4)!=0) return (null,null);
            // PROCESSOR_POWER_INFORMATION.CurrentMhz, not a die temperature or a throttle flag.
            uint min=uint.MaxValue,max=0;
            for(int i=2;i<info.Length;i+=6)
            {
                uint mhz=info[i];
                if (mhz is 0 or >20000) continue;
                min=Math.Min(min,mhz); max=Math.Max(max,mhz);
            }
            return max==0 ? (null,null) : (min,max);
        }
        finally { NativeLibrary.Free(lib); }
    }

    private static EngineLoads? ReadEngines(CancellationToken stop)
    {
        var lib=SystemLibrary("pdh.dll");
        if (lib==0) return null;
        try
        {
            var open=(delegate* unmanaged<nint,nuint,nint*,uint>)Function(lib,"PdhOpenQueryW");
            var add=(delegate* unmanaged<nint,char*,nuint,nint*,uint>)Function(lib,"PdhAddEnglishCounterW");
            var collect=(delegate* unmanaged<nint,uint>)Function(lib,"PdhCollectQueryData");
            var read=(delegate* unmanaged<nint,uint,uint*,uint*,byte*,uint>)Function(lib,"PdhGetFormattedCounterArrayW");
            var close=(delegate* unmanaged<nint,uint>)Function(lib,"PdhCloseQuery");
            nint query=0,counter=0;
            if (open==null || add==null || collect==null || read==null || close==null || open(0,0,&query)!=0) return null;
            try
            {
                fixed(char* path=@"\GPU Engine(*)\Utilization Percentage")
                    if (add(query,path,0,&counter)!=0 || collect(query)!=0) return null;
                if (stop.WaitHandle.WaitOne(750)) stop.ThrowIfCancellationRequested();
                if (collect(query)!=0) return null;
                const uint format=0x200; // PDH_FMT_DOUBLE
                for (int attempt=0;attempt<3;attempt++)
                {
                    uint bytes=0,n=0;
                    if (read(counter,format,&bytes,&n,null)!=0x800007D2 || bytes is 0 or >4194304) return null;
                    byte[] data=new byte[bytes];
                    fixed(byte* p=data)
                    {
                        uint code=read(counter,format,&bytes,&n,p);
                        if (code==0x800007D2) continue;
                        if (code!=0 || n>data.Length/24) return null;
                        var loads=new EngineLoads();
                        for(int i=0;i<n;i++)
                        {
                            byte* entry=p+i*24; // PDH_FMT_COUNTERVALUE_ITEM_W, Windows x64
                            byte* name=*(byte**)entry;
                            if (*(uint*)(entry+8)>1 || name<p || name>=p+data.Length) continue;
                            var text=new ReadOnlySpan<char>(name,Math.Min(256,(int)(p+data.Length-name)/2));
                            int end=text.IndexOf('\0');
                            if (end>0) loads.Add(new string(text[..end]),*(double*)(entry+16));
                        }
                        return loads;
                    }
                }
                return null;
            }
            finally { close(query); }
        }
        finally { NativeLibrary.Free(lib); }
    }

    private sealed record Adapter(Gpu Data,uint? Bus,uint? Device);
    [StructLayout(LayoutKind.Sequential)]
    private struct EnumAdapters { public uint Count; public uint* Entries; }
    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterQuery { public uint Handle,Type; public byte* Data; public uint Size; }

    private static void ReadAdapters(List<Adapter> list,EngineLoads? loads)
    {
        var lib=SystemLibrary("gdi32.dll");
        if (lib==0) return;
        try
        {
            var enumerate=(delegate* unmanaged<EnumAdapters*,int>)Function(lib,"D3DKMTEnumAdapters2");
            var query=(delegate* unmanaged<AdapterQuery*,int>)Function(lib,"D3DKMTQueryAdapterInfo");
            var close=(delegate* unmanaged<uint*,int>)Function(lib,"D3DKMTCloseAdapter");
            if (enumerate==null || query==null || close==null) return;
            uint* entries=stackalloc uint[5*32];
            var adapters=new EnumAdapters{Count=32,Entries=entries};
            if (enumerate(&adapters)!=0) return;
            int count=(int)Math.Min(adapters.Count,32u);
            try
            {
                byte* data=stackalloc byte[2080];
                for(int i=0;i<count;i++)
                {
                    uint* a=entries+5*i;
                    var q=new AdapterQuery{Handle=a[0],Data=data};
                    // KMTQUERYADAPTERINFOTYPE and sizes from Windows SDK d3dkmthk.h.
                    static bool Read(delegate* unmanaged<AdapterQuery*,int> fn,AdapterQuery q,uint type,uint size)
                    {
                        q.Type=type; q.Size=size;
                        new Span<byte>(q.Data,(int)size).Clear();
                        return fn(&q)==0;
                    }
                    if (Read(query,q,15,4) && (*(uint*)data&4)!=0) continue; // software adapter
                    string name="";
                    if (Read(query,q,8,2080) || Read(query,q,54,2080))
                        name=Clean(new string((char*)data,0,260).Split('\0')[0]);
                    if (name.Length==0) name=$"GPU {i+1}";
                    uint? bus=null,device=null;
                    if (Read(query,q,6,12) || Read(query,q,53,12))
                    {
                        bus=*(uint*)data;
                        device=*(uint*)(data+4);
                    }
                    double? temp=null,clock=null;
                    if (Read(query,q,62,64) && *(uint*)(data+56) is >0 and <2000)
                        temp=*(uint*)(data+56)/10.0;
                    if (Read(query,q,61,56) && *(ulong*)(data+8) is >0 and <20000000000UL)
                        clock=*(ulong*)(data+8)/1000000.0;
                    var id=((ulong)a[2]<<32)|a[1];
                    var load=loads?.Peak(id);
                    list.Add(new(new(name,load,temp,clock,null,load==null ? "WDDM · узел 0" : "WDDM · узел 0 / GPU Engine · максимум"),bus,device));
                }
            }
            finally { for(int i=0;i<count;i++) close(entries+5*i); }
        }
        finally { NativeLibrary.Free(lib); }
    }
}
