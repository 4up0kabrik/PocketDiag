using System.Runtime.InteropServices;
using PocketDiag.Core;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
namespace PocketDiag;

internal sealed partial class WindowsProbes(Host host) : IProbes
{
    public List<Finding> ReadBattery(CancellationToken stop) => Storage.Batteries(stop);

    public Inventory ReadVolumes(CancellationToken stop)
    {
        using var api = new WindowsApi();
        return VolumeProbe.Read(api,host.Root);
    }

    // Validate each component. A junction on an offline or removable volume must
    // not redirect a fixed Windows filename to a network or unrelated file.
    internal static int Check(string root, string relative, bool directory = false)
    {
        try
        {
            if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) return 4390;
            string path = root;
            string[] names = relative.Split('\\');
            for (int i = 0; i < names.Length; i++)
            {
                path = Path.Combine(path, names[i]);
                var attr = File.GetAttributes(path);
                if ((attr & FileAttributes.ReparsePoint) != 0) return 4390;
                if (((attr & FileAttributes.Directory) != 0) != (i < names.Length - 1 || directory)) return 3;
            }
            return 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return e.HResult & 65535; }
    }

    public Search FindSystems(Inventory inventory, CancellationToken stop)
    {
        using var api = new WindowsApi();
        Search result = new([],[]);
        for (int i = 0; i < inventory.Volumes.Count; ++i)
        {
            stop.ThrowIfCancellationRequested();
            var v = inventory.Volumes[i];
            if (!v.Local) continue;
            string label = v.Display(i);
            if (v.Current && (host.Recovery || !host.Detected))
            {
                result.Notes.Add(new(State.Info,label,"Текущая среда исключена из кандидатов.","SystemDirectory"));
                continue;
            }
            if (!Rules.MaySearch(host, v))
            {
                result.Notes.Add(new(State.Unknown,label,v.Problem ?? "Том недоступен.","Win32"));
                continue;
            }

            if (v.Current && Path.GetDirectoryName(Environment.SystemDirectory) is { } live)
            {
                result.Targets.Add(new(live,live,true));
                result.Notes.Add(new(State.Info,$"{result.Targets.Count}. {live}",
                    "Запущенная Windows. Каталог определён по текущей ОС.","SystemDirectory"));
                continue;
            }
            const string folder = "Windows";
            string root = Path.Combine(v.Root,folder);
            int status = Check(v.Root,folder,true);
            if (status is 2 or 3) continue;
            if (status == 0) status = Check(root,@"System32\ntoskrnl.exe");
            if (status == 0) status = Check(root,@"System32\kernel32.dll");
            bool binaries = status == 0;
            if (status == 0) status = Check(root,@"System32\config\SYSTEM");
            if (status == 0) status = Check(root,@"System32\config\SOFTWARE");
            bool restricted = binaries && status == 5 && Check(root,@"System32\winload.efi") == 0;
            if (status != 0 && !restricted)
            {
                result.Notes.Add(new(State.Unknown,label,"Установка не подтверждена. " + VolumeProbe.Reason(status),"Атрибуты файлов"));
                continue;
            }
            string name = label.EndsWith('\\') ? label + folder : label + @" · \" + folder;
            var candidate = new Installation(root,name,false);
            result.Targets.Add(candidate);
            result.Notes.Add(new(restricted ? State.Partial : State.Info,$"{result.Targets.Count}. {name}",
                restricted ? "Офлайн-кандидат по ядру и загрузчику. Нет доступа к реестру." :
                "Офлайн-кандидат. Найдены ядро, SYSTEM и SOFTWARE.","Атрибуты файлов"));
        }
        if (result.Targets.Count == 0)
            result.Notes.Add(new(State.Unknown,"Windows не найдена","Проверены доступные тома и стандартный каталог Windows. Возможны блокировка или нестандартная установка.","Поиск Windows"));
        return result;
    }

    public List<Finding> ReadDisks(Inventory inventory, CancellationToken stop)
    {
        using var api = new WindowsApi();
        return Storage.Read(inventory,stop);
    }

    public List<Finding> ReadLog(Installation target, string channel, CancellationToken stop)
    {
        using var api = new WindowsApi();
        return EventLogs.Read(target,channel,stop);
    }

    public List<Finding> ReadDiskEvents(Installation target,CancellationToken stop)
    {
        using var api=new WindowsApi();
        return EventLogs.Read(target,"System",stop,true);
    }

    public List<Finding> ReadBoot(ScanContext context, CancellationToken stop)
    {
        using var api = new WindowsApi();
        return Boot.Read(context,stop);
    }
}
