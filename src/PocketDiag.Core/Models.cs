using System.Globalization;

namespace PocketDiag.Core;

public enum State { Info, Normal, Attention, Critical, Unknown, Partial }
public enum Section { Overview, Storage, Systems, Events, Boot, Report, Battery, Hardware, Monitor, Network }

public sealed record Finding(State State, string Title, string Detail, string Source, bool EventRecord = false, string? ExportDetail = null, bool Configured = false)
{
    public int? DiskNumber { get; init; }
    public int? PartitionNumber { get; init; }
    public int? VolumeIndex { get; init; }
    public bool GroupHeader { get; init; }
    public SmartReading? Smart { get; init; }
    public LogEvent? EventMetadata { get; init; }
    public DiskLink? DiskLink { get; init; }
    public string Status => State switch
    {
        State.Normal => "Норма по доступным данным",
        State.Attention => "Требует внимания",
        State.Critical => "Критично",
        State.Unknown => "Нет данных",
        State.Partial => "Проверка не завершена",
        _ => "Сведения"
    };
}

public sealed record Host(string Root, bool Recovery, bool Detected, string Name, string Version);
public sealed record Volume(string Root, string Label, bool Current, ulong? Size, ulong? Free,
    string Format, string? Problem, bool Local = true)
{
    public string Display(int index) => Label.StartsWith(@"\\?\", StringComparison.Ordinal)
        ? $"Том без буквы №{index + 1}" : Label;
}
public sealed record Inventory(List<Volume> Volumes, List<Finding> Issues, bool Enumerated);
public sealed record Installation(string Root, string Name, bool Live);
public sealed record Search(List<Installation> Targets, List<Finding> Notes);
public sealed record LogEvent(string Provider, int Id, int Level, DateTime? Utc, string Log);
public sealed record ScanContext(Host Host, Inventory Inventory, Installation? Selected);

public interface IProbes
{
    List<Finding> ReadBattery(CancellationToken stop);
    List<Finding> ReadHardware(CancellationToken stop);
    List<Finding> ReadNetwork(CancellationToken stop);
    Finding Ping(uint ip,string address,CancellationToken stop);
    SensorFrame ReadSensors(CancellationToken stop);
    Sample Measure(CancellationToken stop);
    Inventory ReadVolumes(CancellationToken stop);
    Search FindSystems(Inventory inventory, CancellationToken stop);
    List<Finding> ReadDisks(Inventory inventory, CancellationToken stop);
    List<Finding> ReadDiskEvents(Installation target,CancellationToken stop);
    List<Finding> ReadLog(Installation target, string channel, CancellationToken stop);
    List<Finding> ReadBoot(ScanContext context, CancellationToken stop);
}

public static class Rules
{
    public static string Size(ulong? bytes) => bytes is null ? "нет данных" :
        bytes.Value < 1048576 ? $"{bytes} Б" :
        bytes.Value < 1073741824 ? $"{bytes / 1048576.0:F1} МиБ" : $"{bytes / 1073741824.0:F2} ГиБ";

    public static bool MaySearch(Host host, Volume v) =>
        v.Local && v.Size != null && (!v.Current || (host.Detected && !host.Recovery));

    public static Installation? Default(Host host, List<Installation> choices) =>
        host.Detected && !host.Recovery ? choices.Find(s => s.Live) : null;

    public static Finding Capacity(Volume v, int index)
    {
        string name = v.Display(index) + (v.Current ? "  ·  текущая ОС" : "") + (v.Format.Length > 0 ? $"  ·  {v.Format}" : "");
        const string source = "GetDiskFreeSpaceExW";
        if (v.Size == null || v.Free == null)
            return new(State.Unknown, name, v.Problem ?? "Ёмкость недоступна.", source);
        bool low = v.Size > 1073741824 && v.Free < v.Size / 20 && v.Free < 10737418240;
        return new(low ? State.Attention : State.Info, name,
            $"Свободно {Size(v.Free)} из {Size(v.Size)}." +
            (low ? " Осталось меньше 5% и 10 ГиБ. Проверьте доступное место." : ""), source);
    }

    public static Finding Prediction(string disk, bool? failed, string reason)
    {
        const string source = "IOCTL_STORAGE_PREDICT_FAILURE";
        return failed switch
        {
            true => new(State.Critical, disk + " · прогноз отказа", "Драйвер сообщил о риске отказа. Сохраните важные данные на другом носителе. Избегайте нагрузочных тестов.", source),
            false => new(State.Normal, disk + " · прогноз отказа", "Драйвер не сообщает о близком отказе. Прогноз не охватывает все показатели SMART.", source),
            null => new(State.Unknown, disk + " · прогноз отказа", reason + ". Статус SMART неизвестен.", source)
        };
    }

    public static Finding Nvme(string disk, ReadOnlySpan<byte> page)
    {
        const string source = "NVMe SMART / Health · 02h";
        if (page.Length < 512 || page[3] > 100 || page[4] > 100 ||
            !page.ContainsAnyExcept((byte)0))
            return new(State.Unknown, disk + " · NVMe", "Неполная или некорректная страница состояния.", source);
        byte mask = page[0];
        var flags = new List<string>();
        string[] names = ["запас ниже порога", "температура вне допуска", "снижение надёжности",
                          "носитель только для чтения", "сбой резервного питания", "проблема постоянной памяти"];
        for (int i = 0; i < names.Length; ++i)
            if ((mask & (1 << i)) != 0) flags.Add(names[i]);
        if ((mask & 0xC0) != 0) flags.Add("неизвестные биты предупреждения");
        string detail = $"Critical Warning 0x{mask:X2}. Запас {page[3]}%, порог {page[4]}%. Оценка износа {page[5]}%. ";
        detail += mask == 0 ? "Активных предупреждений нет." :
            string.Join(", ", flags) + ". Сохраните данные и проверьте накопитель.";
        if (page[5] >= 100) detail += " Расчётный ресурс исчерпан. Проверьте резервную копию.";
        return new((mask & 12) != 0 ? State.Critical :
            mask != 0 || page[5] >= 100 ? State.Attention : State.Normal, disk + " · NVMe", detail, source);
    }

    public static bool Priority(LogEvent e) => e.Level==1 || e.Provider.ToLowerInvariant() is
        "disk" or "stornvme" or "storahci" or "storport" or "microsoft-windows-whea-logger" or
        "microsoft-windows-kernel-power" or "microsoft-windows-wer-systemerrorreporting" or "bugcheck"
        || (e.Id==6008 && e.Provider.Equals("EventLog",StringComparison.OrdinalIgnoreCase));

    public static Finding Event(LogEvent e)
    {
        var provider = e.Provider.ToLowerInvariant();
        string? reason = (provider, e.Id) switch
        {
            ("microsoft-windows-kernel-power", 41) => "Нештатный перезапуск. Сопоставьте время с BugCheck и отключениями питания. Причина не установлена.",
            ("eventlog", 6008) => "Предыдущее завершение работы было неожиданным. Сверьте время с другими событиями.",
            ("disk", 7) => "Сообщение о повреждённом блоке. Проверьте резервные копии и исходную запись.",
            ("disk", 11) => "Драйвер сообщил об ошибке контроллера. Проверьте повторяемость события и подключение накопителя. Причина не установлена.",
            ("disk", 51 or 153 or 157) => "Событие ввода-вывода. Проверьте повторяемость и подключение устройства.",
            ("stornvme" or "storahci" or "storport", 129) => "Сброс устройства хранения. Сопоставьте с журналом Disk и данными драйвера.",
            ("microsoft-windows-whea-logger", _) => "Аппаратное событие WHEA. Проверьте сведения об источнике ошибки.",
            ("microsoft-windows-wer-systemerrorreporting" or "bugcheck", 1001) => "Зарегистрирован системный сбой. Уточните код остановки в журнале.",
            _ => null
        };
        bool attention = reason != null || e.Level is 1 or 2;
        string time = e.Utc?.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture) ?? "время неизвестно";
        string level = e.Level switch { 1 => "критическое", 2 => "ошибка", 3 => "предупреждение", _ => "уровень неизвестен" };
        return new(attention ? State.Attention : State.Info, $"ID {e.Id} · {e.Provider}",
            $"{time} · {level}. " + (reason ?? "Подробности доступны в исходном журнале."), e.Log,true) {EventMetadata=e};
    }
}
