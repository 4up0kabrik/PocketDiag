using System.Runtime.InteropServices;
using System.Text;
using PocketDiag.Core;

namespace PocketDiag;

internal static unsafe class Boot
{
    private const string Manager = @"Objects\{9dea862c-5cdd-4e70-acc1-f32b344d4795}\Elements\";
    private const string Loaded = @"BCD00000000\" + Manager;

    internal static List<Finding> Read(ScanContext context,CancellationToken stop)
    {
        var rows = new List<Finding>();
        using var api = new WindowsApi();
        var firmware = (delegate* unmanaged<uint*,int>)api.Kernel("GetFirmwareType");
        uint type = 0;
        if (firmware != null && firmware(&type) != 0 && type is 1 or 2)
            rows.Add(new(State.Info,"Загрузка текущей среды",type == 2 ? "UEFI" : "BIOS","GetFirmwareType"));
        else rows.Add(new(State.Unknown,"Режим прошивки","Определить режим загрузки не удалось.","GetFirmwareType"));

        if (context.Selected is { } chosen)
        {
            foreach (string loader in new[]{"winload.efi","winload.exe"})
            {
                int status = WindowsProbes.Check(chosen.Root,@"System32\"+loader);
                rows.Add(new(status == 0 ? State.Info : State.Unknown,chosen.Name + " · " + loader,
                    status == 0 ? "Файл найден. Целостность не проверялась." : VolumeProbe.Reason(status),"Атрибуты файлов"));
            }
        }

        try
        {
            Describe(rows,"BCD текущей среды",part => Active(api,part),"HKLM · BCD00000000");
        }
        catch (Exception e) { rows.Add(Guard.Failure("BCD текущей среды",e)); }

        int stores = 0, missed = 0;
        for (int i=0; i<context.Inventory.Volumes.Count; ++i)
        {
            var v = context.Inventory.Volumes[i];
            if (!v.Local || (v.Current && context.Host.Recovery)) continue;
            if (v.Size == null) { missed++; continue; }
            foreach (string relative in new[]{@"EFI\Microsoft\Boot\BCD",@"Boot\BCD"})
            {
                stop.ThrowIfCancellationRequested();
                int status = WindowsProbes.Check(v.Root,relative);
                if (status is 2 or 3) continue;
                string name = v.Display(i) + " · " + relative;
                if (status != 0)
                {
                    rows.Add(new(State.Unknown,name,VolumeProbe.Reason(status),"Атрибуты BCD"));
                    continue;
                }
                stores++;
                try
                {
                    using var file = new FileStream(Path.Combine(v.Root,relative),FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                    var hive = BcdReader.Open(file);
                    Describe(rows,name,part => hive.Element(Manager+part),"Файл BCD · только чтение");
                }
                catch (IOException e) { rows.Add(new(State.Unknown,name,VolumeProbe.Reason(e.HResult & 65535),"Файл BCD")); }
                catch (InvalidDataException) { rows.Add(new(State.Partial,name,"Формат, размер или состояние файла не позволяют разобрать BCD.","Файл BCD")); }
                catch (Exception e) { rows.Add(Guard.Failure(name,e)); }
            }
        }
        if (stores == 0 || missed != 0)
            rows.Add(new(State.Unknown,"Хранилища на дисках",$"Найдено файлов BCD — {stores}. Недоступно томов — {missed}. Буквы не назначались.","EFI и Boot"));
        rows.Add(new(State.Info,"Границы проверки","Хранилище может обслуживать несколько установок. Привязка к выбранной Windows не предполагается.","PocketDiag"));
        return rows;
    }

    private static byte[]? Active(WindowsApi api,string part)
    {
        var get = (delegate* unmanaged<nint,char*,char*,uint,uint*,byte*,uint*,int>)api.Registry("RegGetValueW");
        if (get == null) throw new EntryPointNotFoundException();
        byte[] bytes = new byte[4096];
        uint n = (uint)bytes.Length;
        fixed (char* key=Loaded+part, name="Element")
        fixed (byte* buffer=bytes)
        {
            int code = get(unchecked((int)0x80000002),key,name,0xffff | 0x10000000,null,buffer,&n);
            if (code == 5) throw new UnauthorizedAccessException();
            return code == 0 && n <= bytes.Length ? bytes[..(int)n] : null;
        }
    }

    private static void Describe(List<Finding> rows,string name,Func<string,byte[]?> element,string source)
    {
        var items = new List<string>();
        if (element("25000004") is {Length:8} time) items.Add($"Ожидание {BitConverter.ToUInt64(time)} с");
        if (element("24000001") is { } order)
        {
            string[] list = Encoding.Unicode.GetString(order).Split('\0',StringSplitOptions.RemoveEmptyEntries);
            if (list.Length > 0 && list.All(s => Guid.TryParse(s,out _))) items.Add($"Записей в меню — {list.Length}");
        }
        if (element("23000003") is { } def && Guid.TryParse(Encoding.Unicode.GetString(def).TrimEnd('\0'),out _))
            items.Add("задана запись по умолчанию");
        if (element("12000002") is { } path)
        {
            string app = Encoding.Unicode.GetString(path).TrimEnd('\0');
            if (app.EndsWith(@"\bootmgfw.efi",StringComparison.OrdinalIgnoreCase)) items.Add("bootmgfw.efi");
            else if (app.Length > 0) items.Add("задан путь диспетчера");
        }
        rows.Add(items.Count == 0 ? new(State.Unknown,name,"Элементы Boot Manager отсутствуют или чтение недоступно.",source)
            : new(State.Info,name,string.Join(" · ",items),source));
    }
}

