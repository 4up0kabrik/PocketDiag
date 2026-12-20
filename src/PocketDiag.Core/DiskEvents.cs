using System.Text.Json;
using System.Xml;

namespace PocketDiag.Core;

public sealed record DiskIdentity(int Number,string Model,Guid? GptId,string? Path);
public sealed record DiskLink(string Method,int? RecordedNumber,int? CurrentNumber,string? Model)
{
    internal void Write(Utf8JsonWriter j)
    {
        j.WriteStartObject("diskLink");
        j.WriteString("method",Method);
        if (RecordedNumber is int old) j.WriteNumber("recordedNumber",old); else j.WriteNull("recordedNumber");
        if (CurrentNumber is int n) j.WriteNumber("currentNumber",n); else j.WriteNull("currentNumber");
        j.WriteString("model",Model);
        j.WriteEndObject();
    }
}

public static class DiskEvents
{
    public static bool Supports(string provider)=>provider.ToLowerInvariant() is "disk" or "stornvme" or "storahci"
        or "storport" or "microsoft-windows-disk" or "microsoft-windows-storport" or "microsoft-windows-stornvme";

    private sealed class Evidence
    {
        public Guid? Id;
        public int? Number;
        public string? Device;
        public bool Conflict;

        private static bool Numeric(string s,out int number)
        {
            number=-1;
            return s.Length is >0 and <=10 && s.All(char.IsAsciiDigit) && int.TryParse(s,out number);
        }

        private void SetNumber(string s)
        {
            if (!Numeric(s,out int number) || Number!=null && Number!=number) Conflict=true;
            else Number=number;
        }

        public void Add(string field,string value)
        {
            if (field is "diskid" or "diskguid" or "gptdiskid")
            {
                if (Guid.TryParse(value,out Guid id) && id!=Guid.Empty)
                {
                    if (Id!=null && Id!=id) Conflict=true;
                    Id=id;
                }
                else if (value.Length>0) Conflict=true;
                return;
            }
            if (field is "disknumber" or "physicaldisknumber") { SetNumber(value); return; }
            if (field is not ("" or "devicename" or "devicepath" or "diskname" or "diskpath" or "device" or "physicaldrive")) return;
            foreach(string prefix in new[]{@"\\.\PhysicalDrive",@"\\?\PhysicalDrive","PhysicalDrive"})
                if (value.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)) { SetNumber(value[prefix.Length..]); return; }
            const string start=@"\Device\Harddisk";
            if (!value.StartsWith(start,StringComparison.OrdinalIgnoreCase)) return;
            string[] parts=value[start.Length..].Split('\\');
            if (!Numeric(parts[0],out _)) return; // HarddiskVolumeN is not a disk number.
            if (parts.Length==2 && parts[1].StartsWith("DR",StringComparison.OrdinalIgnoreCase) && Numeric(parts[1][2..],out _))
            {
                if (Device!=null && !Device.Equals(value,StringComparison.OrdinalIgnoreCase)) Conflict=true;
                Device=value;
            }
            else if (parts.Length!=1) return;
            SetNumber(parts[0]);
        }
    }

    private static Evidence? Read(string xml)
    {
        if (xml.Length is 0 or >32768) return null;
        try
        {
            using var reader=XmlReader.Create(new StringReader(xml),new XmlReaderSettings{
                DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=32768 });
            var info=new Evidence();
            bool inside=false;
            while (reader.Read())
            {
                if (reader.Depth>16) return null;
                if (reader.Depth==0 && reader.NodeType==XmlNodeType.Element && reader.LocalName!="Event") return null;
                if (reader.Depth==1) inside=reader.NodeType==XmlNodeType.Element && reader.LocalName=="EventData";
                if (!inside || reader.Depth!=2 || reader.NodeType!=XmlNodeType.Element || reader.LocalName!="Data" || reader.IsEmptyElement) continue;
                string field=(reader.GetAttribute("Name")??"").ToLowerInvariant();
                string value=reader.ReadString().Trim();
                if (reader.NodeType!=XmlNodeType.EndElement || reader.Depth!=2) return null;
                if (value.Length<=256) info.Add(field,value);
            }
            return info;
        }
        catch(XmlException) { return null; }
    }

    public static Finding Relate(LogEvent item,string xml,IReadOnlyList<DiskIdentity> disks,bool live,DateTime boot,DateTime now)
    {
        var row=Rules.Event(item);
        if (!Supports(item.Provider)) return row;
        var e=Read(xml);
        Finding Result(string method,string reason,DiskIdentity? disk=null)
        {
            string label=disk!=null ? $"Диск {disk.Number}" : e?.Number is {} old && !e.Conflict ? $"В журнале диск {old}" : "Диск не определён";
            string model=disk?.Model is { Length:>0 } ? disk.Model+". " : "";
            return row with { Title=label+" · "+row.Title, Detail=row.Detail+" "+model+reason,
                DiskLink=new(method,e?.Conflict==true ? null : e?.Number,disk?.Number,disk?.Model) };
        }
        if (e==null) return Result("unavailable","Данные устройства недоступны.");
        if (e.Conflict) return Result("conflict","Идентификаторы неоднозначны.");
        bool sameBoot=live && item.Utc is {} at && at>=boot && at<=now;
        bool SamePath(DiskIdentity d)=>e.Device==null || e.Device.Equals(d.Path,StringComparison.OrdinalIgnoreCase);
        if (e.Id!=null)
        {
            var matches=disks.Where(d=>d.GptId==e.Id).ToList();
            if (matches.Count!=1) return Result("unresolvedId","Нет единственного совпадения по GUID диска.");
            var match=matches[0];
            if (sameBoot && (e.Number!=null && e.Number!=match.Number || !SamePath(match)))
                return Result("conflict","Путь или номер не совпадает с данными GPT.");
            return Result("gpt","Совпал уникальный GUID диска GPT."+
                (e.Number!=null && e.Number!=match.Number ? $" Во время события номер был {e.Number}." : ""),match);
        }
        if (e.Number==null) return Result("unknown","В записи нет однозначного идентификатора накопителя.");
        if (!sameBoot || item.Id==157)
            return Result("historical","Указан номер на момент записи. Связь с текущим устройством не подтверждена.");
        var candidates=disks.Where(d=>d.Number==e.Number).ToList();
        if (candidates.Count!=1 || !SamePath(candidates[0])) return Result("unresolvedNumber","Текущее устройство не подтверждено.");
        return Result(e.Device==null?"number":"devicePath",
            "Вероятное совпадение по "+(e.Device==null?"номеру":"пути")+" в этой загрузке. После переподключения номер мог измениться.",candidates[0]);
    }
}

public sealed partial class Session
{
    public List<Finding> DiskEventRows()
    {
        var rows=Rows(Section.Events).Where(r=>r.DiskLink!=null || !r.EventRecord &&
            (r.Title.StartsWith("System · накопители",StringComparison.Ordinal) || r.Title=="Журналы Windows") &&
            r.State is State.Unknown or State.Partial).ToList();
        if (rows.Count==0) rows.Add(new(State.Info,"События накопителей","В проверенной выборке System нет записей поддерживаемых поставщиков.","Windows Event Log"));
        return rows;
    }
}
