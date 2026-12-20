using System.Text;

namespace PocketDiag.Core;

// Publication is atomic per module. A late reply can never change the active target.
public static class Guard
{
    private static readonly SemaphoreSlim Slots = new(6);
    public static T Run<T>(Func<CancellationToken,T> action, int milliseconds, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        if (!Slots.Wait(0)) throw new TimeoutException();
        var token = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var task = Task.Run(() =>
        {
            try { return action(token.Token); }
            finally { Slots.Release(); }
        });
        try { return task.WaitAsync(TimeSpan.FromMilliseconds(milliseconds), stop).GetAwaiter().GetResult(); }
        finally
        {
            if (!task.IsCompleted) token.Cancel();
            _ = task.ContinueWith(t => { _ = t.Exception; token.Dispose(); }, TaskScheduler.Default);
        }
    }

    public static Finding Failure(string module, Exception e) =>
        new(e is NotSupportedException or DllNotFoundException or EntryPointNotFoundException or UnauthorizedAccessException
            ? State.Unknown : State.Partial, module, e switch
        {
            TimeoutException => "Превышено время ожидания. Дальнейшие ответы модуля пропущены.",
            OperationCanceledException => "Операция отменена пользователем.",
            UnauthorizedAccessException => "Недостаточно прав для чтения.",
            DllNotFoundException or EntryPointNotFoundException or NotSupportedException => "Необходимый компонент Windows недоступен.",
            _ => $"Сбой чтения, код 0x{e.HResult:X8}."
        }, "PocketDiag");
}

public sealed partial class Session(Host host, IProbes probes)
{
    public Host Host => host;
    public Inventory Inventory { get; private set; } = new([], [], false);
    public List<Installation> Targets { get; private set; } = [];
    public Installation? Selected { get; private set; }
    public string TargetName => Selected == null ? "Windows не выбрана" :
        Selected.Name + (Selected.Live ? " · текущая" : " · офлайн");
    public DateTime? Started { get; private set; }
    public bool QuickRan { get; private set; }
    private readonly Dictionary<Section,List<Finding>> data = [];
    public static readonly string[] Names = ["Обзор","Накопители","Система","Журналы","Загрузка","Отчёт","Батарея","Оборудование","Мониторинг","Сеть"];

    public static (int Issues,int Gaps) Counts(IEnumerable<Finding> rows)
    {
        int issues=0,gaps=0;
        foreach(var row in rows)
            if (row.State is State.Critical or State.Attention) issues++;
            else if (row.State is State.Unknown or State.Partial) gaps++;
        return (issues,gaps);
    }

    public (int Issues,int Gaps) Totals()=>Counts(ReportPages.SelectMany(ReportRows));

    public List<Finding> Rows(Section page)
    {
        if (page == Section.Overview)
        {
            var rows = new List<Finding>();
            foreach (var state in new[]{State.Critical,State.Attention,State.Partial,State.Unknown,State.Normal})
                foreach (var section in ReportPages.Select(ReportRows))
                {
                    var matches=section.Where(f=>f.State==state);
                    rows.AddRange(matches.Where(f=>!f.EventRecord));
                    foreach (var group in matches.Where(f=>f.EventRecord).GroupBy(f=>(f.Source,f.Title,f.DiskLink)))
                    {
                        var first=group.First();
                        rows.Add(group.Count()==1 ? first : first with {
                            Detail=$"Событий в выборке — {group.Count()}. Последнее — {first.Detail}" });
                    }
                }
            return rows;
        }
        return data.GetValueOrDefault(page) ?? [];
    }

    public void ClearSelection()
    {
        Selected = null;
        DropIntegrity();
        data.Remove(Section.Events);
        data.Remove(Section.Boot);
        QuickRan = false;
    }

    public bool Select(int index)
    {
        if (index < 0 || index >= Targets.Count) return false;
        if (Selected==Targets[index]) return true;
        Selected = Targets[index];
        DropIntegrity();
        data.Remove(Section.Events);
        data.Remove(Section.Boot);
        QuickRan = false;
        return true;
    }

    public bool Select(string value)
    {
        if (int.TryParse(value, out int n)) return Select(n - 1);
        if (value.Length != 2 || !char.IsAsciiLetter(value[0]) || value[1] != ':') return false;
        string letter = value.ToUpperInvariant() + @"\";
        var matches = Targets.FindAll(t => t.Name.StartsWith(letter, StringComparison.OrdinalIgnoreCase));
        return matches.Count == 1 && Select(Targets.IndexOf(matches[0]));
    }

    public void Discover(CancellationToken stop, Action<string>? progress = null)
    {
        Started = DateTime.Now;
        data.Clear();
        History.Clear();
        Sensors.Clear();
        Selected = null;
        Targets = [];
        QuickRan = false;
        progress?.Invoke("Перечисление томов");
        try { Inventory = Guard.Run(probes.ReadVolumes, 8000, stop); }
        catch (Exception e) { Inventory = new([], [Guard.Failure("Тома", e)], false); }
        data[Section.Storage] = [.. Inventory.Issues, .. Inventory.Volumes.Select(Rules.Capacity)];
        progress?.Invoke("Поиск Windows");
        Inventory snapshot = Inventory;
        try
        {
            var result = Guard.Run(t => probes.FindSystems(snapshot,t), 8000, stop);
            Targets = result.Targets;
            Selected = Rules.Default(host, Targets);
            data[Section.Systems] = result.Notes;
        }
        catch (Exception e) { data[Section.Systems] = [Guard.Failure("Поиск Windows",e)]; }
    }

    public void RefreshQuick(CancellationToken stop, Action<string>? progress = null)
    {
        var old=Selected;
        Discover(stop,progress);
        if (old != null && !old.Live)
        {
            int index=Targets.FindIndex(t => !t.Live && t.Root==old.Root);
            if (!Select(index)) ClearSelection();
        }
        Scan(Section.Overview,stop,progress);
    }

    public void Scan(Section page, CancellationToken stop, Action<string>? progress = null,bool disksOnly=false)
    {
        var context = new ScanContext(host, Inventory, Selected);
        if (page == Section.Overview)
        {
            QuickRan = false;
            foreach (var section in new[] { Section.Hardware, Section.Monitor, Section.Storage, Section.Events, Section.Boot, Section.Battery, Section.Network })
            {
                if ((section is Section.Battery or Section.Network) && (host.Recovery || !host.Detected)) continue;
                if (stop.IsCancellationRequested)
                {
                    data[section] = [Guard.Failure(Names[(int)section],new OperationCanceledException())];
                    continue;
                }
                Scan(section,stop,progress);
            }
            QuickRan = !stop.IsCancellationRequested;
            return;
        }
        if (page is Section.Report or Section.Systems) return;
        if (disksOnly && page==Section.Events) QuickRan=false;
        if (page==Section.Monitor)
        {
            progress?.Invoke("Загрузка CPU и RAM");
            try { Record(Guard.Run(probes.Measure,8000,stop)); }
            catch (Exception e) { data[page]=[Guard.Failure("Мониторинг",e)]; }
            return;
        }
        var target = context.Selected;
        List<Finding> rows = data[page] = [];
        void Read(string title, Func<CancellationToken,List<Finding>> read)
        {
            progress?.Invoke(title);
            try { rows.AddRange(Guard.Run(read, 8000, stop)); }
            catch (Exception e) { rows.Add(Guard.Failure(title,e)); }
        }
        if (page==Section.Hardware) Read("Оборудование",probes.ReadHardware);
        if (page==Section.Network) Read("Сетевые интерфейсы",probes.ReadNetwork);
        if (page == Section.Storage)
        {
            Read("Физические накопители", t => probes.ReadDisks(context.Inventory,t));
            rows.AddRange(Inventory.Issues);
            var mapped=rows.Where(row=>row.VolumeIndex.HasValue).Select(row=>row.VolumeIndex!.Value).ToHashSet();
            if (mapped.Count<Inventory.Volumes.Count)
            {
                rows.Add(new Finding(State.Info,"Тома без привязки","Физический диск не определён.","Windows Storage"){GroupHeader=true});
                for(int i=0;i<Inventory.Volumes.Count;i++)
                    if(!mapped.Contains(i)) rows.Add(Rules.Capacity(Inventory.Volumes[i],i) with {VolumeIndex=i});
            }
        }
        if (page == Section.Events)
        {
            if (target == null)
                rows.Add(new(State.Unknown,"Журналы Windows","Выберите установку в разделе «Система».","Windows Event Log"));
            else
            {
                Read("System · накопители",t=>probes.ReadDiskEvents(target,t));
                if (!disksOnly)
                    foreach (string channel in new[]{"System","Application"})
                        Read("Журнал " + channel, t => probes.ReadLog(target,channel,t));
            }
        }
        if (page == Section.Battery)
            Read("Батарея", probes.ReadBattery);
        if (page == Section.Boot)
            Read("Конфигурация загрузки", t => probes.ReadBoot(context,t));
        if (rows.Count == 0) rows.Add(new(State.Unknown,Names[(int)page],"Модуль не вернул данных.","PocketDiag"));
    }

    public List<Finding> ReportRows(Section section)
    {
        if (section!=Section.Monitor || Sensors.Count==0) return Rows(section);
        var frame=Sensors[^1];
        return [..Rows(section),new(State.Info,"Датчики",$"Последний запрос {frame.At:HH:mm:ss} по местному времени.","PocketDiag"),..frame.Describe()];
    }

    public string Report()
    {
        var b = new StringBuilder();
        b.AppendLine($"PocketDiag {Version}   |   Результаты диагностики");
        b.AppendLine($"Начало сеанса   {Started:yyyy-MM-dd HH:mm:ss} (местное время)");
        b.AppendLine($"Текущая среда   {host.Name}   {host.Version}   {host.Root}");
        b.AppendLine($"Цель журналов   {TargetName}");
        var totals=Totals();
        b.AppendLine($"Замечания — {totals.Issues}. Нет данных — {totals.Gaps}. Повторные события учитываются по отдельности.");
        b.AppendLine("Результаты ограничены доступными источниками. Используйте время и источник при сопоставлении событий.");
        foreach (var section in ReportPages)
        {
            b.AppendLine().AppendLine("=== " + Names[(int)section] + " ===");
            var rows=ReportRows(section);
            if (rows.Count == 0)
                b.AppendLine("Проверка не выполнялась.");
            else foreach (Finding row in rows)
                b.AppendLine($"[{row.Status}] {row.Title}").AppendLine("  " + (row.ExportDetail ?? row.Detail)).AppendLine("  Источник — " + row.Source);
        }
        return b.ToString();
    }
}
