using System.Buffers;
using System.Text;
using System.Text.Json;

namespace PocketDiag.Core;

public readonly record struct Counters(ulong Idle, ulong Kernel, ulong User);
public sealed record Sample(DateTimeOffset At,double? Cpu,ulong? Total,ulong? Available)
{
    public double? Ram => Total is >0 && Available<=Total ? 100.0*(Total-Available)/Total : null;
    public static double? Usage(Counters? start, Counters? end)
    {
        if (start is not {} a || end is not {} b || b.Idle<a.Idle || b.Kernel<a.Kernel || b.User<a.User) return null;
        double elapsed=(double)(b.Kernel-a.Kernel)+(b.User-a.User);
        return elapsed>0 && b.Idle-a.Idle<=elapsed ? 100*(1-(b.Idle-a.Idle)/elapsed) : null;
    }
    public static string Percent(double? n) => n.HasValue ? $"{n:F1}%" : "нет данных";
    public string Summary => $"{At:HH:mm:ss}   CPU {Percent(Cpu)}   RAM {Percent(Ram)}   доступно {Rules.Size(Available)} из {Rules.Size(Total)}";
}

public static class Echo
{
    public static bool Address(string text,out uint address)
    {
        address=0;
        var parts=text.Split('.');
        if (parts.Length!=4) return false;
        for (int i=0;i<4;i++)
        {
            string p=parts[i];
            if (p.Length is 0 or >3 || p.Length>1 && p[0]=='0' || !p.All(char.IsAsciiDigit) ||
                !byte.TryParse(p,out byte n) || i==0 && (n==0 || n>=224)) return false;
            address|=(uint)n<<(8*i);
        }
        return true;
    }
    public static Finding Result(string address,List<uint> replies,int sent,string? error)
    {
        string result=$"Запросов — {sent}, ответов — {replies.Count}.";
        if (sent>0) result+=$" Потери — {100.0*(sent-replies.Count)/sent:F0}%.";
        if (replies.Count>0) result+=$" Задержка мин / сред / макс — {replies.Min()} / {replies.Average(x=>(double)x):F1} / {replies.Max()} мс.";
        if (error!=null) result+=" "+error;
        if (sent>replies.Count) result+=" ICMP может фильтроваться.";
        return new(error!=null ? State.Partial : sent==replies.Count ? State.Normal : State.Attention,
            "Ping IPv4",address+" · "+result,"IcmpSendEcho",ExportDetail:result);
    }
}

public sealed partial class Session
{
    public const string Language="ru";
    public const string Version="1.0.0";
    public static readonly Section[] ReportPages=[Section.Hardware,Section.Monitor,Section.Network,Section.Storage,Section.Systems,Section.Events,Section.Boot,Section.Battery];
    public List<Sample> History { get; }=[];
    public void Record(Sample sample)
    {
        if (History.Count==60) History.RemoveAt(0);
        History.Add(sample);
        data[Section.Monitor]=[new(sample.Cpu==null || sample.Ram==null ? State.Partial : State.Info,
            "Последний замер",sample.Summary,"GetSystemTimes / GlobalMemoryStatusEx")];
    }
    public void Ping(string address,CancellationToken stop)
    {
        if (!Echo.Address(address,out uint ip)) throw new ArgumentException("Укажите IPv4.");
        if (!data.TryGetValue(Section.Network,out var rows)) rows=data[Section.Network]=[];
        rows.RemoveAll(f=>f.Title=="Ping IPv4");
        try { rows.Insert(0,Guard.Run(t=>probes.Ping(ip,address,t),8000,stop)); }
        catch (Exception ex) { rows.Insert(0,Guard.Failure("Ping IPv4",ex)); }
    }
    public string Json()
    {
        var output=new ArrayBufferWriter<byte>();
        using var j=new Utf8JsonWriter(output,new JsonWriterOptions{Indented=true});
        j.WriteStartObject();
        j.WriteNumber("schemaVersion",1);
        j.WriteString("version",Version);
        j.WriteString("language",Language);
        if (Started is {} time) j.WriteString("started",time); else j.WriteNull("started");
        j.WriteString("host",Host.Name);
        j.WriteString("osVersion",Host.Version);
        j.WriteString("hostRoot",Host.Root);
        j.WriteString("windows",Selected?.Name);
        if (Selected==null) j.WriteNull("live"); else j.WriteBoolean("live",Selected.Live);
        j.WriteBoolean("quickCompleted",QuickRan);
        var totals=Totals();
        j.WriteNumber("issueCount",totals.Issues);
        j.WriteNumber("gapCount",totals.Gaps);
        j.WriteStartArray("sections");
        foreach (var page in ReportPages)
        {
            j.WriteStartObject();
            j.WriteString("id",page.ToString());
            j.WriteString("name",Names[(int)page]);
            j.WriteBoolean("hasResults",ReportRows(page).Count>0);
            j.WriteStartArray("findings");
            foreach(var row in ReportRows(page))
            {
                j.WriteStartObject();
                j.WriteString("state",row.State.ToString());
                j.WriteString("title",row.Title);
                j.WriteString("detail",row.ExportDetail??row.Detail);
                j.WriteString("source",row.Source);
                if(row.DiskNumber is int disk) j.WriteNumber("diskNumber",disk);
                if(row.PartitionNumber is int part) j.WriteNumber("partitionNumber",part);
                if(row.VolumeIndex!=null) j.WriteBoolean("volume",true);
                row.Smart?.Write(j);
                row.DiskLink?.Write(j);
                if (row.EventMetadata is {} evt)
                {
                    j.WriteNumber("eventId",evt.Id);
                    j.WriteString("provider",evt.Provider);
                    j.WriteNumber("level",evt.Level);
                    if (evt.Utc is {} utc) j.WriteString("utc",utc); else j.WriteNull("utc");
                }
                j.WriteEndObject();
            }
            j.WriteEndArray();
            j.WriteEndObject();
        }
        j.WriteEndArray();
        j.WriteStartArray("samples");
        foreach(var s in History)
        {
            j.WriteStartObject();
            j.WriteString("at",s.At);
            if (s.Cpu is {} cpu) j.WriteNumber("cpuPercent",cpu); else j.WriteNull("cpuPercent");
            if (s.Ram is {} ram) j.WriteNumber("ramPercent",ram); else j.WriteNull("ramPercent");
            if (s.Total is {} total) j.WriteNumber("totalBytes",total); else j.WriteNull("totalBytes");
            if (s.Available is {} free) j.WriteNumber("availableBytes",free); else j.WriteNull("availableBytes");
            j.WriteEndObject();
        }
        j.WriteEndArray();
        j.WriteStartArray("sensorSamples");
        foreach(var frame in Sensors) frame.Write(j);
        j.WriteEndArray();
        j.WriteEndObject();
        j.Flush();
        return Encoding.UTF8.GetString(output.WrittenSpan);
    }
}
