using static System.Buffers.Binary.BinaryPrimitives;

namespace PocketDiag.Core;

public static class Hardware
{
    public static Finding Battery(string title, ReadOnlySpan<byte> data)
    {
        const string source = "IOCTL_BATTERY_QUERY_INFORMATION";
        if (data.Length < 36)
            return new(State.Unknown,title,"Драйвер вернул неполные сведения.",source);
        uint flags = ReadUInt32LittleEndian(data);
        if ((flags & 0xA0000000) != 0x80000000)
            return new(State.Info,title,"Источник не относится к системным батареям длительного питания.",source);
        uint design = ReadUInt32LittleEndian(data[12..]);
        uint full = ReadUInt32LittleEndian(data[16..]);
        uint cycles = ReadUInt32LittleEndian(data[32..]);
        string unit = (flags & 0x40000000) != 0 ? "отн. ед." : "мВт·ч";
        static bool Known(uint n) => n is > 0 and < uint.MaxValue;
        string Capacity(uint n) => Known(n) ? $"{n} {unit}" : "нет данных";
        bool valid = Known(design) && Known(full);
        string detail = $"Проектная ёмкость — {Capacity(design)}. При полном заряде — {Capacity(full)}. ";
        if (valid) detail += $"От проектной — {100.0 * full / design:F1}%. ";
        detail += Known(cycles) ? $"Циклов — {cycles}." : "Число циклов недоступно.";
        return new(valid ? State.Info : State.Partial,title,detail,source);
    }

    public static Finding Power(byte ac, byte flags, byte percent)
    {
        const string src="GetSystemPowerStatus";
        string supply=ac switch { 0=>"Внешнее питание отключено", 1=>"Внешнее питание подключено", _=>"Источник питания неизвестен" };
        if (flags != 255 && (flags & 128) != 0)
            return new(State.Info,"Питание",supply+". Windows не обнаружила батарею.",src);
        string text=percent<=100 ? $"Заряд — {percent}%." : "Заряд неизвестен.";
        if (flags!=255 && (flags & 8)!=0) text+=" Идёт зарядка.";
        return new(percent<=100 ? State.Info : State.Unknown,"Питание компьютера",supply+". "+text,src);
    }

    public static List<Finding> NvmeDetails(string disk, ReadOnlySpan<byte> page)
    {
        const string src="NVMe SMART / Health · 02h";
        var summary=Rules.Nvme(disk,page);
        List<Finding> rows=[summary];
        if (summary.State==State.Unknown) return rows;
        int kelvin=ReadUInt16LittleEndian(page[1..]);
        rows.Add(kelvin is 0 or 65535
            ? new(State.Unknown,disk+" · температура","Нет показаний датчика.",src)
            : new(State.Info,disk+" · температура",$"Сводная температура {kelvin-273.15:F1} °C ({kelvin} К) на момент запроса.",src));

        // SMART log 02h uses unsigned 128-bit little-endian counters.
        var cycles=ReadUInt128LittleEndian(page[112..]);
        var hours=ReadUInt128LittleEndian(page[128..]);
        var unsafeStops=ReadUInt128LittleEndian(page[144..]);
        var errors=ReadUInt128LittleEndian(page[160..]);
        var entries=ReadUInt128LittleEndian(page[176..]);
        rows.Add(new(State.Info,disk+" · наработка",$"Под питанием — {hours} ч. Включений — {cycles}. Небезопасных отключений — {unsafeStops}. По одному счётчику причину установить нельзя.",src));
        rows.Add(new(errors>0 ? State.Attention : State.Info,disk+" · целостность данных",
            $"Ошибок носителя и целостности данных — {errors}. Записей в журнале ошибок — {entries}."+
            (errors>0 ? " Проверьте резервную копию и изменение счётчика со временем." : ""),src));
        rows[0]=summary with { Title=disk+" · ресурс и предупреждения NVMe",
            State=errors>0 && summary.State==State.Normal ? State.Info : summary.State,
            Smart=new("NVMe",kelvin is 0 or 65535 ? null : Math.Round(kelvin-273.15,2),
            hours,unsafeStops,errors) };
        return rows;
    }
}
