using System.Runtime.InteropServices;
using System.Text;
using PocketDiag.Core;

namespace PocketDiag;

internal sealed unsafe partial class WindowsProbes
{
    // Optional, read-only driver API. Never load from the working directory or USB.
    private static void ReadNvidia(List<Adapter> adapters,List<string> notes,CancellationToken stop)
    {
        var lib=SystemLibrary("nvml.dll");
        if (lib==0) return;
        try
        {
            var init=(delegate* unmanaged<int>)Function(lib,"nvmlInit_v2");
            var shutdown=(delegate* unmanaged<int>)Function(lib,"nvmlShutdown");
            var count=(delegate* unmanaged<uint*,int>)Function(lib,"nvmlDeviceGetCount_v2");
            var device=(delegate* unmanaged<uint,nint*,int>)Function(lib,"nvmlDeviceGetHandleByIndex_v2");
            var pci=(delegate* unmanaged<nint,byte*,int>)Function(lib,"nvmlDeviceGetPciInfo_v3");
            var name=(delegate* unmanaged<nint,byte*,uint,int>)Function(lib,"nvmlDeviceGetName");
            var utilization=(delegate* unmanaged<nint,uint*,int>)Function(lib,"nvmlDeviceGetUtilizationRates");
            var temperature=(delegate* unmanaged<nint,uint,uint*,int>)Function(lib,"nvmlDeviceGetTemperature");
            var clock=(delegate* unmanaged<nint,uint,uint*,int>)Function(lib,"nvmlDeviceGetClockInfo");
            var limits=(delegate* unmanaged<nint,ulong*,int>)Function(lib,"nvmlDeviceGetCurrentClocksEventReasons");
            if (limits==null) limits=(delegate* unmanaged<nint,ulong*,int>)Function(lib,"nvmlDeviceGetCurrentClocksThrottleReasons");
            if (init==null || shutdown==null || count==null || device==null)
            { notes.Add("NVML не предоставляет обязательные функции."); return; }
            int code=init();
            if (code!=0) { notes.Add($"NVML недоступна, код {code}."); return; }
            try
            {
                uint n=0;
                code=count(&n);
                if (code!=0) { notes.Add($"NVML не перечислила устройства, код {code}."); return; }
                byte* buffer=stackalloc byte[256];
                uint* rates=stackalloc uint[2];
                for(uint i=0;i<Math.Min(n,32u);i++)
                {
                    stop.ThrowIfCancellationRequested();
                    nint handle=0;
                    code=device(i,&handle);
                    if (code!=0 || handle==0) { notes.Add($"NVML · устройство {i}, код {code}."); continue; }
                    string title=$"NVIDIA GPU {i+1}";
                    var bytes=new Span<byte>(buffer,256);
                    bytes.Clear();
                    if (name!=null && name(handle,buffer,256)==0 && bytes.IndexOf((byte)0) is int end && end>0)
                        title=Clean(Encoding.UTF8.GetString(bytes[..end]));
                    int index=-1;
                    bytes.Clear();
                    if (pci!=null && pci(handle,buffer)==0 && *(uint*)(buffer+16)==0)
                    {
                        uint bus=*(uint*)(buffer+20),slot=*(uint*)(buffer+24);
                        var matches=adapters.FindAll(a=>a.Bus==bus && a.Device==slot);
                        if (matches.Count==1) index=adapters.IndexOf(matches[0]);
                    }
                    Gpu? previous=index<0 ? null : adapters[index].Data;
                    uint u=0;
                    ulong mask=0;
                    double? load=utilization!=null && utilization(handle,rates)==0 && rates[0]<=100 ? rates[0] : null;
                    double? temp=temperature!=null && temperature(handle,0,&u)==0 && u is >0 and <200 ? u : null;
                    double? mhz=clock!=null && clock(handle,0,&u)==0 && u is >0 and <20000 ? u : null;
                    ulong? reasons=limits!=null && limits(handle,&mask)==0 ? mask : null;
                    string source="NVIDIA NVML";
                    if (previous!=null && (load==null && previous.Load!=null || temp==null && previous.Temp!=null || mhz==null && previous.Clock!=null))
                        source+=" / "+previous.Source;
                    var row=new Gpu(title,load??previous?.Load,temp??previous?.Temp,mhz??previous?.Clock,reasons,source);
                    if (index>=0) adapters[index]=adapters[index] with {Data=row};
                    else adapters.Add(new(row,null,null));
                }
            }
            finally { shutdown(); }
        }
        finally { NativeLibrary.Free(lib); }
    }
}
