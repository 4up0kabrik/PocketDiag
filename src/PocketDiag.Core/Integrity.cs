namespace PocketDiag.Core;

public sealed record SfcPlan(Installation Target,Volume? WindowsVolume,Volume? BootVolume)
{
    public string[] Arguments => Target.Live ? ["/verifyonly"] :
        ["/verifyonly","/offbootdir="+BootVolume!.Label,"/offwindir="+Target.Name];

    public string Description => $"Проверить защищённые файлы {Target.Name} "+
        (Target.Live?"(текущая система)":$"(офлайн, загрузочный том {BootVolume!.Label})")+"?\r\n\r\n"+
        "sfc.exe "+string.Join(' ',Arguments)+"\r\n\r\n"+
        "Без восстановления файлов. SFC может записать журналы Windows и создаёт нагрузку на диск. "+
        "Проверка может занять до 30 минут. При подозрении на отказ диска сначала сохраните важные данные. "+
        "Запускайте только для доверенной установки. Esc остановит ожидание и процесс SFC.";

    public static List<SfcPlan> Options(Host host,Installation? target,Inventory inventory)
    {
        if (!host.Detected || target==null) return [];
        if (target.Live)
            return !host.Recovery && target.Name==target.Root &&
                target.Root.StartsWith(host.Root,StringComparison.OrdinalIgnoreCase) ? [new(target,null,null)] : [];
        bool Eligible(Volume v)=>v.Local && !v.Current && v.Size is >0 && v.Problem==null &&
            v.Label.Length==3 && char.IsAsciiLetter(v.Label[0]) && v.Label[1..]==@":\" &&
            !v.Label.Equals(host.Root,StringComparison.OrdinalIgnoreCase) &&
            v.Root.StartsWith(@"\\?\Volume{",StringComparison.OrdinalIgnoreCase) && v.Root.EndsWith(@"}\",StringComparison.Ordinal) &&
            Guid.TryParseExact(v.Root[11..^2],"D",out var guid) && guid!=Guid.Empty;
        var volumes=inventory.Volumes.Where(Eligible)
            .GroupBy(v=>v.Label,StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()==1).Select(g=>g.Single()).ToList();
        var matched=volumes.Where(v=>target.Root.Equals(v.Root+"Windows",StringComparison.OrdinalIgnoreCase) &&
            target.Name.Equals(v.Label+"Windows",StringComparison.OrdinalIgnoreCase)).ToList();
        if (matched.Count!=1) return [];
        return volumes.OrderByDescending(v=>v==matched[0]).Select(v=>new SfcPlan(target,matched[0],v)).ToList();
    }
}

public static class Integrity
{
    public const string Title="Целостность системных файлов";
    public const string Source="SFC /verifyonly";
    public static Finding Unavailable(string detail)=>new(State.Unknown,Title,detail,Source);
    public static Finding Result(string output,int exitCode)
    {
        string text=string.Join(" ",output.Replace("\0","").Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));
        bool Has(string phrase)=>text.Contains(phrase,StringComparison.OrdinalIgnoreCase);
        bool clean=Has("Windows Resource Protection did not find any integrity violations") ||
            Has("Защита ресурсов Windows не обнаружила нарушений целостности");
        bool violations=Has("Windows Resource Protection found integrity violations") ||
            Has("Windows Resource Protection found corrupt files") || Has("Защита ресурсов Windows обнаружила нарушения целостности") ||
            Has("Защита ресурсов Windows обнаружила поврежденные файлы") || Has("Защита ресурсов Windows обнаружила повреждённые файлы");
        bool error=Has("could not perform") || Has("could not start") || Has("не удается выполнить") ||
            Has("не удаётся выполнить") || Has("не может выполнить") || Has("не удалось") || Has("pending");
        string end=$" Код завершения SFC — {exitCode}.";
        if (clean && !violations && !error && exitCode==0)
            return new(State.Normal,Title,"SFC не обнаружила нарушений целостности защищённых файлов."+end,Source);
        if (violations && !clean && !error)
            return new(State.Attention,Title,"SFC обнаружила нарушения целостности. Восстановление не запускалось. Проверьте журнал CBS."+end,Source);
        return new(State.Partial,Title,"Результат не подтверждён. Проверьте доступность SFC, выбранную установку и журнал CBS."+end,Source);
    }

    public static int? Progress(string text)
    {
        int end=text.LastIndexOf('%');
        if (end<1) return null;
        int i=end;
        while(i>0 && char.IsAsciiDigit(text[i-1])) i--;
        return end-i is >=1 and <=3 && int.TryParse(text.AsSpan(i,end-i),out int n) && n<=100 ? n : null;
    }
}

public sealed partial class Session
{
    private void DropIntegrity()
    {
        if (data.TryGetValue(Section.Systems,out var rows)) rows.RemoveAll(r=>r.Source==Integrity.Source);
    }

    public void RecordIntegrity(Installation target,Finding result)
    {
        if (Selected!=target || !data.TryGetValue(Section.Systems,out var rows)) return;
        DropIntegrity();
        rows.Insert(0,result with { Detail=$"{target.Name} · {DateTime.Now:HH:mm:ss} · "+result.Detail });
    }
}
