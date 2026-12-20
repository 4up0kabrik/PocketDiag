using System.Text.Json;
using static System.Buffers.Binary.BinaryPrimitives;

namespace PocketDiag.Core;

public sealed record SmartReading(string Protocol,double? TemperatureC=null,UInt128? Hours=null,
    UInt128? UnsafeShutdowns=null,UInt128? MediaErrors=null)
{
    public int DiskNumber { get; init; }
    public string Model { get; init; }="";
    public string TemperatureSource { get; init; }="";
    public Dictionary<byte,ulong>? AtaRaw { get; init; }

    public Finding Card(Finding primary)
    {
        string temperature=TemperatureC is {} t ? $"{t:F1} °C" : "нет данных";
        static string Count(UInt128? n)=>n?.ToString()??"нет данных";
        State state=primary.State is State.Critical or State.Attention ? primary.State : MediaErrors>0 ? State.Attention :
            Hours==null || TemperatureC==null ? State.Partial : State.Info;
        string note=primary.Source=="StorageDeviceTemperatureProperty" && TemperatureC!=null ? "" : " "+primary.Detail;
        if (MediaErrors>0) note+=" Проверьте резервную копию и следите за ростом счётчика.";
        string source=primary.Source;
        if (TemperatureC!=null && TemperatureSource.Length!=0 && source!=TemperatureSource) source+=" + "+TemperatureSource;
        return new(state,
            $"Диск {DiskNumber} · {Model}"+(Model.Contains(Protocol,StringComparison.OrdinalIgnoreCase)?"":" · "+Protocol),
            $"Температура — {temperature}. Часы работы — {Count(Hours)}. Небезопасные отключения — {Count(UnsafeShutdowns)}. Ошибки носителя — {Count(MediaErrors)}."+note,source);
    }

    internal void Write(Utf8JsonWriter j)
    {
        j.WriteStartObject("smart");
        j.WriteNumber("diskNumber",DiskNumber);
        j.WriteString("model",Model);
        j.WriteString("protocol",Protocol);
        if (TemperatureC is {} temp) j.WriteNumber("temperatureC",temp); else j.WriteNull("temperatureC");
        j.WriteString("temperatureSource",TemperatureC.HasValue ? TemperatureSource : null);
        // Decimal strings preserve all 128 bits even in JavaScript clients.
        j.WriteString("powerOnHours",Hours?.ToString());
        j.WriteString("unsafeShutdowns",UnsafeShutdowns?.ToString());
        j.WriteString("mediaErrors",MediaErrors?.ToString());
        if (AtaRaw is { Count:>0 })
        {
            j.WriteStartObject("ataRaw");
            foreach(var pair in AtaRaw) j.WriteNumber(pair.Key.ToString(),pair.Value);
            j.WriteEndObject();
        }
        j.WriteEndObject();
    }

    // Windows SDK, STORAGE_TEMPERATURE_DATA_DESCRIPTOR. Prefer the composite sensor.
    public static short? Temperature(ReadOnlySpan<byte> data)
    {
        if (data.Length<40 || ReadUInt32LittleEndian(data)<40) return null;
        uint size=ReadUInt32LittleEndian(data[4..]);
        int count=ReadUInt16LittleEndian(data[12..]);
        if (count==0 || size>data.Length || size<24+16*count) return null;
        short? first=null;
        for(int i=0;i<count;i++)
        {
            var sensor=data[(24+i*16)..];
            short value=ReadInt16LittleEndian(sensor[2..]);
            if (value==short.MinValue) continue;
            if (ReadUInt16LittleEndian(sensor)==0) return value;
            first??=value;
        }
        return first;
    }

    // The prediction buffer is vendor-defined. Keep only whitelisted raw attributes
    // from a plausible ATA SMART READ DATA page, never infer units from an ID.
    public static Dictionary<byte,ulong>? AtaAttributes(ReadOnlySpan<byte> page)
    {
        if (page.Length!=512 || ReadUInt16LittleEndian(page) is 0 or 65535) return null;
        int sum=0;
        foreach(byte b in page) sum+=b;
        if ((sum&255)!=0) return null;
        Dictionary<byte,ulong> result=[];
        for(int i=0;i<30;i++)
        {
            var entry=page.Slice(2+i*12,12);
            if (entry[0] is not (5 or 9 or 192 or 194 or 197 or 198)) continue;
            ulong raw=0;
            for (int n=10;n>=5;n--) raw=raw*256+entry[n];
            if (!result.TryAdd(entry[0],raw)) return null;
        }
        return result.Count==0 ? null : result;
    }
}

public sealed partial class Session
{
    public List<Finding> SmartRows()
    {
        List<Finding> list=[];
        foreach(var row in Rows(Section.Storage))
        {
            if (row.Smart is {} smart) list.Add(smart.Card(row));
            else if (row.Source is "IOCTL_STORAGE_PREDICT_FAILURE" or
                "CreateFileW" or "QueryDosDeviceW" or "IOCTL_STORAGE_QUERY_PROPERTY" or "PocketDiag" ||
                row.Source=="StorageDeviceTemperatureProperty" && row.State==State.Unknown) list.Add(row);
        }
        if (list.Count==0) list.Add(new(State.Unknown,"SMART","Доступные показатели не найдены.","Windows Storage"));
        return list;
    }
}
