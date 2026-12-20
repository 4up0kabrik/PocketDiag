using System.Globalization;
using System.Text.Json;

namespace PocketDiag.Core;

public sealed record Gpu(string Name, double? Load, double? Temp, double? Clock, ulong? Reasons, string Source)
{
    public bool? Thermal => Reasons is {} bits ? (bits & 0x60)!=0 : null;
    public Finding Describe()
    {
        string temp=Temp.HasValue ? $"{Temp:F1} °C" : "температура недоступна";
        string clock=Clock.HasValue ? $"{Clock:F0} МГц" : "частота недоступна";
        string load=Load.HasValue ? $"{Load:F1}%" : "нет данных";
        string text=$"Загрузка — {load} · {temp} · {clock}.";
        if (Thermal==true) text+=" Драйвер сообщает о тепловом ограничении частоты. Проверьте охлаждение.";
        else if (Thermal==false) text+=" Тепловое ограничение не заявлено.";
        else text+=" Нет данных о тепловом ограничении.";
        if ((Reasons.GetValueOrDefault() & 4)!=0) text+=" Активен лимит мощности.";
        if (Reasons is {} flags) text+=$" Флаги 0x{flags:X}.";
        return new(Thermal==true ? State.Attention : Load==null && Temp==null && Clock==null ?
            State.Unknown : State.Info,Name,text,Source);
    }
}

public sealed record SensorFrame(DateTimeOffset At,uint? MinMHz,uint? MaxMHz,List<Gpu> Devices,string? Issue)
{
    public List<Finding> Describe()
    {
        var rows=Devices.Select(d=>d.Describe()).ToList();
        string range=MinMHz==MaxMHz ? $"{MaxMHz}" : $"{MinMHz}–{MaxMHz}";
        rows.Add(new(MaxMHz.HasValue ? State.Info : State.Unknown,"CPU · частота по данным ОС",
            (MaxMHz.HasValue ? $"{range} МГц по логическим процессорам." : "Частота недоступна.")+
            " Температура ядер и тепловые ограничения CPU не определяются.","CallNtPowerInformation"));
        if (Issue!=null) rows.Add(new(State.Partial,"Показания датчиков",Issue,"PocketDiag"));
        if (Devices.Count==0 && Issue==null) rows.Add(new(State.Unknown,"Графические процессоры",
            "Драйверы не предоставили датчики GPU.","WDDM / NVML"));
        return rows;
    }

    internal void Write(Utf8JsonWriter j)
    {
        void Number(string name,double? value)
        {
            if (value.HasValue) j.WriteNumber(name,value.Value); else j.WriteNull(name);
        }
        j.WriteStartObject();
        j.WriteString("at",At);
        Number("cpuMinMHz",MinMHz); Number("cpuMaxMHz",MaxMHz);
        j.WriteNull("cpuTemperatureC");
        j.WriteString("issue",Issue);
        j.WriteStartArray("gpus");
        foreach(var d in Devices)
        {
            j.WriteStartObject();
            j.WriteString("name",d.Name);
            j.WriteString("source",d.Source);
            Number("loadPercent",d.Load); Number("temperatureC",d.Temp); Number("clockMHz",d.Clock);
            if (d.Thermal is {} t) j.WriteBoolean("thermalLimit",t); else j.WriteNull("thermalLimit");
            if (d.Reasons is {} flags) j.WriteString("clockEventMask",$"0x{flags:X}"); else j.WriteNull("clockEventMask");
            j.WriteEndObject();
        }
        j.WriteEndArray();
        j.WriteEndObject();
    }
}

// PDH reports one instance per process and GPU engine. Add only within an
// engine, then take the busiest engine of the adapter. Never retain process IDs.
public sealed class EngineLoads
{
    private readonly Dictionary<(ulong id,int node),double> sums=[];
    public void Add(string instance,double percent)
    {
        if (!double.IsFinite(percent) || percent<0 || percent>100.01) return;
        var parts=instance.Split('_');
        if (parts.Length<9 || parts[2]!="luid" || parts[5]!="phys" || parts[6]!="0" ||
            parts[7]!="eng" || !int.TryParse(parts[8],out int node) || node<0) return;
        static bool Parse(string str,out uint value)
        {
            value=0;
            return str.StartsWith("0x",StringComparison.OrdinalIgnoreCase) &&
                uint.TryParse(str.AsSpan(2),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out value);
        }
        if (!Parse(parts[3],out var hi) || !Parse(parts[4],out var lo)) return;
        var key=(((ulong)hi<<32)|lo,node);
        sums[key]=Math.Min(100,sums.GetValueOrDefault(key)+percent);
    }
    public double? Peak(ulong id) => sums.Where(kv=>kv.Key.id==id).Select(kv=>(double?)kv.Value).Max();
}

public sealed partial class Session
{
    public List<SensorFrame> Sensors { get; }=[];
    public void RecordSensors(SensorFrame frame)
    {
        Started??=frame.At.LocalDateTime;
        if (Sensors.Count==60) Sensors.RemoveAt(0);
        Sensors.Add(frame);
    }
    public SensorFrame ReadSensors(CancellationToken stop)
    {
        try { return Guard.Run(probes.ReadSensors,8000,stop); }
        catch(Exception e) { return new(DateTimeOffset.Now,null,null,[],Guard.Failure("Датчики",e).Detail); }
    }
}
