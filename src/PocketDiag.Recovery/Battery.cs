using System.Runtime.InteropServices;
using PocketDiag.Core;

namespace PocketDiag;

// Reuse the scoped device handles and bounded IOCTL helper from Storage.
internal static unsafe partial class Storage
{
    internal static List<Finding> Batteries(CancellationToken stop)
    {
        using var api=new WindowsApi();
        var rows=new List<Finding>();
        var power=(delegate* unmanaged<byte*,int>)api.Kernel("GetSystemPowerStatus");
        byte* status=stackalloc byte[12];
        if (power!=null && power(status)!=0)
        {
            rows.Add(Hardware.Power(status[0],status[1],status[2]));
            if (status[1]!=255 && (status[1]&128)!=0) return rows;
        }
        else rows.Add(new(State.Unknown,"Питание",power==null ? "API отсутствует." : VolumeProbe.Reason(Marshal.GetLastSystemError()),"GetSystemPowerStatus"));

        void Missing(string why) => rows.Add(new(State.Unknown,"Ёмкость батареи",why,"CfgMgr32"));
        if (!NativeLibrary.TryLoad(Path.Combine(Environment.SystemDirectory,"cfgmgr32.dll"),out nint lib))
        {
            Missing("Библиотека cfgmgr32.dll недоступна.");
            return rows;
        }
        try
        {
            if (!NativeLibrary.TryGetExport(lib,"CM_Get_Device_Interface_ListW",out var proc))
            {
                Missing("Нет функции перечисления батарей.");
                return rows;
            }
            var list=(delegate* unmanaged<Guid*,nint,char*,uint,uint,uint>)proc;
            Guid battery=new("72631e54-78a4-11d0-bcf7-00aa00b7b32a");
            char[] paths=new char[32768];
            uint result;
            fixed (char* buffer=paths) result=list(&battery,0,buffer,(uint)paths.Length,0);
            if (result!=0) { Missing($"Ошибка перечисления CONFIGRET 0x{result:X}."); return rows; }
            int index=0;
            foreach (var path in new string(paths).Split('\0',StringSplitOptions.RemoveEmptyEntries))
            {
                stop.ThrowIfCancellationRequested();
                if (index==16) { Missing("Достигнут предел в 16 устройств."); break; }
                string title=$"Батарея {++index}";
                if (!path.StartsWith(@"\\?\",StringComparison.Ordinal)) { Missing("Неизвестный путь устройства."); continue; }
                using var handle=CreateFileW(path,0x80000000,3,0,3,0,0); // GENERIC_READ only
                if (handle.IsInvalid)
                {
                    rows.Add(new(State.Unknown,title,VolumeProbe.Reason(Marshal.GetLastPInvokeError()),"CreateFileW"));
                    continue;
                }
                // poclass.h: QUERY_TAG (zero wait), QUERY_INFORMATION (BatteryInformation).
                byte[] tag=Query(handle,0x294040,new byte[4],4,out string error);
                if (tag.Length!=4 || BitConverter.ToUInt32(tag)==0)
                {
                    rows.Add(new(State.Unknown,title,tag.Length==4 ? "Батарея отсутствует или заменена." : error,"IOCTL_BATTERY_QUERY_TAG"));
                    continue;
                }
                byte[] request=new byte[12];
                tag.CopyTo(request,0);
                byte[] info=Query(handle,0x294044,request,36,out error);
                rows.Add(info.Length==36 ? Hardware.Battery(title,info) :
                    new(State.Unknown,title,error,"IOCTL_BATTERY_QUERY_INFORMATION"));
            }
            if (index==0) Missing("Драйвер не предоставил интерфейсы батарей.");
        }
        finally { NativeLibrary.Free(lib); }
        return rows;
    }
}
