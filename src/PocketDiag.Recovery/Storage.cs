using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using PocketDiag.Core;
using static System.Buffers.Binary.BinaryPrimitives;

namespace PocketDiag;

internal static unsafe partial class Storage
{
    // All controls below use FILE_ANY_ACCESS. No data read/write access to raw disks.
    private const uint QueryProperty = 0x2D1400, Predict = 0x2D1100, Geometry = 0x700A0,
        Layout = 0x70050, Number = 0x2D1080;
    [LibraryImport("kernel32.dll", SetLastError=true)]
    private static partial uint QueryDosDeviceW(nint name, char* output, int length);
    [LibraryImport("kernel32.dll", SetLastError=true, StringMarshalling=StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFileW(string path,uint access,uint share,nint security,uint disposition,uint flags,nint template);
    [LibraryImport("kernel32.dll", SetLastError=true)]
    private static partial int DeviceIoControl(SafeFileHandle handle,uint code,byte* input,int size,byte* result,int capacity,out int length,nint ov);

    private static SafeFileHandle Open(string path) => CreateFileW(path,0,3,0,3,0,0);

    private static byte[] Query(SafeFileHandle h, uint code, byte[] input, int capacity, out string issue)
    {
        var data = new byte[capacity];
        fixed (byte* src = input, dst = data)
        {
            if (DeviceIoControl(h,code,src,input.Length,dst,capacity,out int length,0) == 0)
            {
                issue = VolumeProbe.Reason(Marshal.GetLastPInvokeError());
                return [];
            }
            issue = "неполный ответ драйвера";
            return length > 0 && length <= capacity ? data[..length] : [];
        }
    }

    internal static List<Finding> Read(Inventory inventory,CancellationToken stop)
    {
        var rows = new List<Finding>();
        var ids = DeviceNumbers(rows);
        var names = new Dictionary<(int,int),List<int>>();
        for (int i = 0; i < inventory.Volumes.Count; i++)
        {
            var v = inventory.Volumes[i];
            if (!v.Local || v.Size == null) continue;
            stop.ThrowIfCancellationRequested();
            string path = v.Root.StartsWith(@"\\?\",StringComparison.Ordinal) ? v.Root : @"\\.\" + v.Root;
            using var vol = Open(path.TrimEnd('\\'));
            if (vol.IsInvalid) continue;
            byte[] number = Query(vol,Number,[],12,out _);
            if (number.Length != 12 || BitConverter.ToInt32(number,0) != 7) continue;
            int disk = BitConverter.ToInt32(number,4), part = BitConverter.ToInt32(number,8);
            if (disk < 0) continue;
            ids.Add(disk);
            if (part>=0)
            {
                if (!names.TryGetValue((disk,part),out var indexes)) names[(disk,part)]=indexes=[];
                indexes.Add(i);
            }
        }

        if (ids.Count == 0)
            rows.Add(new(State.Unknown,"Физические диски","Нет доступных устройств. Проверьте наличие драйвера контроллера.","QueryDosDeviceW"));
        foreach (int id in ids)
        {
            stop.ThrowIfCancellationRequested();
            string title = $"Диск {id}";
            int start=rows.Count;
            try
            {
                using var h = Open($@"\\.\PhysicalDrive{id}");
                if (h.IsInvalid)
                {
                    rows.Add(new(State.Unknown,title,VolumeProbe.Reason(Marshal.GetLastPInvokeError()),"CreateFileW"));
                    continue;
                }
                var descriptor = Query(h,QueryProperty,new byte[12],4096,out var err);
                int bus = descriptor.Length >= 36 ? BitConverter.ToInt32(descriptor,28) : -1;
                string model = bus >= 0 ? (Text(descriptor,12) + " " + Text(descriptor,16)).Trim() : "";
                string busName = bus switch
                {
                    0 => "неизвестный интерфейс", 1 => "SCSI", 3 => "ATA", 7 => "USB", 8 => "RAID",
                    10 => "SAS", 11 => "SATA", 12 => "SD", 13 => "MMC", 14 => "Virtual", 15 => "VHD",
                    16 => "Storage Spaces", 17 => "NVMe", 19 => "UFS", -1 => err, _ => $"тип шины {bus}"
                };
                byte[] g = Query(h,Geometry,[],1024,out var ge);
                string capacity = g.Length >= 32 ? Rules.Size(BitConverter.ToUInt64(g,24)) : "размер недоступен, " + ge;
                rows.Add(new(g.Length < 32 || bus < 0 ? State.Partial : State.Info,
                    title + " · " + (model.Length == 0 ? "модель неизвестна" : model),
                    $"{busName} · {capacity}", "StorageDeviceProperty / DISK_GEOMETRY_EX"));
                var layout = Query(h,Layout,[],256*1024,out var le);
                AddPartitions(layout,id,rows,le);
                AddHealth(h,id,title,bus,busName,model,rows);
            }
            catch (Exception e) { rows.Add(Guard.Failure(title,e)); }
            finally
            {
                for (int n=start;n<rows.Count;n++)
                    rows[n]=rows[n] with { DiskNumber=id,GroupHeader=n==start };
                foreach (var entry in names.Where(p=>p.Key.Item1==id).OrderBy(p=>p.Key.Item2))
                {
                    int part=entry.Key.Item2;
                    int after=part>0 ? rows.FindLastIndex(f=>f.DiskNumber==id && f.PartitionNumber==part) : -1;
                    foreach(int i in entry.Value)
                    {
                        var volume=Rules.Capacity(inventory.Volumes[i],i);
                        string label=volume.Title.StartsWith("Том ",StringComparison.Ordinal)?volume.Title:"Том "+volume.Title;
                        rows.Insert(after<0?rows.Count:++after,volume with {
                            Title=part>0 ? $"{label} · раздел {part}" : label,
                            DiskNumber=id,PartitionNumber=part>0?part:null,VolumeIndex=i });
                    }
                }
            }
        }
        return rows;
    }

    private static SortedSet<int> DeviceNumbers(List<Finding> rows)
    {
        var ids = new SortedSet<int>();
        var buffer = new char[65536];
        fixed (char* p = buffer)
        {
            uint n = QueryDosDeviceW(0,p,buffer.Length);
            if (n == 0)
                rows.Add(new(State.Partial,"Список устройств",VolumeProbe.Reason(Marshal.GetLastPInvokeError()),"QueryDosDeviceW"));
            else foreach (var name in new string(buffer,0,(int)n).Split('\0'))
                if (name.StartsWith("PhysicalDrive",StringComparison.OrdinalIgnoreCase) &&
                    int.TryParse(name.AsSpan(13),out int id) && id >= 0) ids.Add(id);
        }
        return ids;
    }

    internal static List<DiskIdentity> Identities(CancellationToken stop)
    {
        List<DiskIdentity> result=[];
        var buffer=new char[1024];
        foreach(int id in DeviceNumbers([]))
        {
            stop.ThrowIfCancellationRequested();
            string name=$"PhysicalDrive{id}";
            using var h=Open(@"\\.\"+name);
            if (h.IsInvalid) continue;
            var number=Query(h,Number,[],12,out _);
            if (number.Length!=12 || ReadInt32LittleEndian(number)!=7 || ReadInt32LittleEndian(number.AsSpan(4))!=id) continue;
            string? device=null;
            fixed (char* p=buffer, key=name)
                if (QueryDosDeviceW((nint)key,p,buffer.Length)>0) device=new string(p);
            var layout=Query(h,Layout,[],256*1024,out _);
            Guid? gpt=layout.Length>=48 && ReadInt32LittleEndian(layout)==1 ? new Guid(layout.AsSpan(8,16)) : null;
            var desc=Query(h,QueryProperty,new byte[12],4096,out _);
            string model=desc.Length>=36 ? (Text(desc,12)+" "+Text(desc,16)).Trim() : "";
            result.Add(new(id,model,gpt,device));
        }
        return result;
    }

    private static void AddHealth(SafeFileHandle h,int id,string title,int bus,string busName,string model,List<Finding> rows)
    {
        List<Finding> health=bus==17 ? Nvme(h,title) : [];
        SmartReading reading=health.FirstOrDefault()?.Smart ?? new(busName);
        string tempSource="NVMe SMART / Health · 02h";
        if (reading.TemperatureC==null)
        {
            byte[] input=new byte[12];
            WriteUInt32LittleEndian(input,52); // StorageDeviceTemperatureProperty
            var temp=SmartReading.Temperature(Query(h,QueryProperty,input,4096,out var issue));
            tempSource="StorageDeviceTemperatureProperty";
            reading=reading with {TemperatureC=temp};
            var sensor=new Finding(temp==null ? State.Unknown : State.Info,title+" · температура",
                temp is null ? "Нет показаний. "+issue+"." : $"Температура по данным драйвера — {temp} °C.",tempSource);
            if (health.Count>1) health[1]=sensor;
            else health.Add(sensor);
        }
        if (bus!=17)
        {
            byte[] f=Query(h,Predict,[],516,out var pe);
            health.Add(Rules.Prediction(title,f.Length==516 ? BitConverter.ToUInt32(f)!=0 : null,pe));
            if (bus is 3 or 11 && f.Length==516)
                reading=reading with { AtaRaw=SmartReading.AtaAttributes(f.AsSpan(4)) };
        }
        if (reading.Hours==null)
        {
            string note="Часы работы, небезопасные отключения и ошибки носителя недоступны в стандартных единицах.";
            if (reading.AtaRaw is {} raw)
                note+=" ATA RAW — "+string.Join(", ",raw.Select(p=>$"ID {p.Key} = {p.Value}"))+". Значения зависят от модели.";
            health.Add(new(State.Unknown,title+" · счётчики SMART",note,
                reading.AtaRaw!=null ? "IOCTL_STORAGE_PREDICT_FAILURE" : "IOCTL_STORAGE_QUERY_PROPERTY"));
        }
        health[0]=health[0] with {Smart=reading with {DiskNumber=id,Model=model==""?"модель неизвестна":model,TemperatureSource=tempSource}};
        rows.AddRange(health);
    }

    private static string Text(byte[] descriptor,int offset)
    {
        int start = BitConverter.ToInt32(descriptor,offset);
        if (start < 36 || start >= descriptor.Length) return "";
        int end = Array.IndexOf(descriptor,(byte)0,start);
        if (end < 0 || end-start > 128) return "";
        string value=Encoding.ASCII.GetString(descriptor,start,end-start).Trim();
        return value.Any(char.IsControl) ? "" : value;
    }

    private static List<Finding> Nvme(SafeFileHandle h,string title)
    {
        // STORAGE_PROPERTY_QUERY + STORAGE_PROTOCOL_SPECIFIC_DATA + NVME_HEALTH_INFO_LOG.
        byte[] input = new byte[48+512];
        WriteUInt32LittleEndian(input,49); // StorageAdapterProtocolSpecificProperty
        WriteUInt32LittleEndian(input.AsSpan(8),3); // ProtocolTypeNvme
        WriteUInt32LittleEndian(input.AsSpan(12),2); // NVMeDataTypeLogPage
        WriteUInt32LittleEndian(input.AsSpan(16),2); // SMART / health
        WriteUInt32LittleEndian(input.AsSpan(24),40);
        WriteUInt32LittleEndian(input.AsSpan(28),512);
        byte[] page = Query(h,QueryProperty,input,input.Length,out var error);
        if (page.Length >= 560 && BitConverter.ToUInt32(page,0) == 48 && BitConverter.ToUInt32(page,4) == 48 &&
            BitConverter.ToUInt32(page,8) == 3 && BitConverter.ToUInt32(page,12) == 2 &&
            BitConverter.ToUInt32(page,24) == 40 && BitConverter.ToUInt32(page,28) == 512)
            return Hardware.NvmeDetails(title,page.AsSpan(48));
        return [new(State.Unknown,title + " · NVMe SMART","Страница состояния недоступна. " + error + ".","IOCTL_STORAGE_QUERY_PROPERTY")];
    }

    private static void AddPartitions(byte[] layout,int id,List<Finding> rows,string error)
    {
        // Win64 DRIVE_LAYOUT_INFORMATION_EX header = 48, PARTITION_INFORMATION_EX = 144.
        const string source = "IOCTL_DISK_GET_DRIVE_LAYOUT_EX";
        int count = layout.Length < 48 ? -1 : BitConverter.ToInt32(layout,4);
        if (count < 0 || count > (layout.Length - 48) / 144)
        {
            rows.Add(new(State.Unknown,$"Разделы диска {id}",error,source));
            return;
        }
        if (count == 0) rows.Add(new(State.Info,$"Диск {id}","Таблица разделов пуста.",source));
        for (int i = 0; i < count; ++i)
        {
            var p = layout.AsSpan(48+i*144,144);
            int index = ReadInt32LittleEndian(p[24..]);
            ulong bytes = ReadUInt64LittleEndian(p[16..]);
            if (bytes == 0) continue;
            string type = ReadInt32LittleEndian(p) switch
            {
                0 => p[32] switch { 0x27 => "MBR · Recovery", 0xef => "MBR · EFI", _ => $"MBR · 0x{p[32]:X2}" },
                1 => new Guid(p.Slice(32,16)).ToString() switch
                {
                    "c12a7328-f81f-11d2-ba4b-00a0c93ec93b" => "GPT · EFI",
                    "de94bba4-06d1-4d40-a16a-bfd50179d6ac" => "GPT · Recovery",
                    "e3c9e316-0b5c-4db8-817d-f92df00215ae" => "GPT · MSR",
                    "ebd0a0a2-b9e5-4433-87c0-68b6b72699c7" => "GPT · данные",
                    _ => "GPT · другой тип"
                },
                _ => "RAW"
            };
            rows.Add(new Finding(State.Info,$"Диск {id} / раздел {index}",$"{type} · {Rules.Size(bytes)}",source)
                {PartitionNumber=index});
        }
    }
}
