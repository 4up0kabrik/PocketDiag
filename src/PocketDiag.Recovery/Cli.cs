using PocketDiag.Core;
using static PocketDiag.Terminal;

namespace PocketDiag;

internal static class Cli
{
    internal static int Json(Session session,string? target)
    {
        session.Discover(default);
        if (target!=null && !session.Select(target))
        {
            Line("{\"error\":\"invalid_target\"}");
            return 2;
        }
        session.Scan(Section.Overview,default);
        Line(session.Json());
        return session.Rows(Section.Overview).Any(f=>f.State is State.Unknown or State.Partial) ? 1 : 0;
    }

    internal static int Sensors(Session session,bool json=false)
    {
        var frame=session.ReadSensors(default);
        session.RecordSensors(frame);
        var rows=frame.Describe();
        if (json) Line(session.Json());
        else
        {
            Line($"Датчики   {session.Host.Name} · {frame.At:HH:mm:ss}");
            Print(rows);
        }
        return rows.Any(f=>f.State is State.Unknown or State.Partial) ? 1 : 0;
    }

    private static int Watch(Session session)
    {
        Line("10 замеров с шагом 1 с. Esc — остановить.");
        bool partial=false;
        bool finished=Run(stop=>{
            for(int i=0;i<10 && !stop.IsCancellationRequested;i++)
            {
                session.Scan(Section.Monitor,stop);
                var row=session.Rows(Section.Monitor)[0];
                Line(row.Detail);
                if (row.State!=State.Info) { partial=true; if (row.Title=="Мониторинг") break; }
            }
        });
        return finished && !partial ? 0 : 1;
    }

    internal static int Run(Session session,string? command,string? target,bool forced,string? ping)
    {
        if (forced && !session.Host.Recovery)
            Line("Аварийный интерфейс запущен вручную в обычной Windows.");
        if (!Run(s => session.Discover(s,Line))) return 1;
        if (target != null && !session.Select(target))
        {
            Line("Цель не найдена. Проверьте список --windows. Журналы не открывались.");
            return 2;
        }
        if (command=="--integrity") return Verify(session);
        if (command=="--monitor") return Watch(session);
        if (ping!=null)
        {
            if (!Run(t=>session.Ping(ping,t))) return 1;
            Print(session.Rows(Section.Network));
            return session.Rows(Section.Network)[0].State==State.Normal ? 0 : 1;
        }
        if (command != null)
        {
            Section page = command switch
            {
                "--hardware" => Section.Hardware, "--network" => Section.Network,
                "--battery" => Section.Battery, "--smart" or "--disks" => Section.Storage, "--windows" => Section.Systems,
                "--disk-events" or "--logs" => Section.Events, "--boot" => Section.Boot, _ => Section.Overview
            };
            Line("Выбранная система   " + session.TargetName);
            if (page != Section.Systems && !Run(s => session.Scan(page,s,Line,command=="--disk-events"))) return 1;
            var selected=command switch { "--smart"=>session.SmartRows(), "--disk-events"=>session.DiskEventRows(), _=>session.Rows(page) };
            if (page == Section.Overview)
            {
                foreach (var line in session.Report().Split(Environment.NewLine)) Line(line);
            }
            else Print(selected);
            return selected.Any(f => f.State is State.Partial or State.Unknown) ? 1 : 0;
        }

        while (true)
        {
            Line("");
            Line($"  PocketDiag    {session.Host.Name} {session.Host.Root}    Без автоматического ремонта");
            Line("  Выбор    " + session.TargetName);
            Line("  1  Быстрая диагностика      4  Журналы событий");
            Line("  2  Накопители и разделы     5  Загрузка и BCD");
            Line("  3  Выбрать Windows          6  Отчёт TXT или JSON");
            Line("  7  Обновить список томов    8  Батарея");
            Line("  9  Оборудование             10 Мониторинг CPU и RAM");
            Line("  11 Сеть                     12 Ping IPv4");
            Line("  13 Датчики CPU и GPU        14 SMART");
            Line("  15 Ошибки накопителей       16 Целостность Windows (SFC)");
            Line("   0 Выход");
            Line("Введите номер и нажмите Enter. Во время проверки Esc отменяет ожидание.");
            string? input = Read();
            if (input is null or "0" or "q") return 0;
            if (input == "7") { Run(t => session.Discover(t,Line)); continue; }
            if (input == "3")
            {
                Print(session.Rows(Section.Systems));
                if (session.Targets.Count == 0) continue;
                Line("Укажите номер установки или букву с двоеточием. Enter оставляет выбор.");
                string? value = Read();
                if (!string.IsNullOrWhiteSpace(value) && !session.Select(value)) Line("Такой установки нет.");
                continue;
            }
            if (input=="16") { Verify(session); continue; }
            if (input is "14" or "15")
            {
                if (Run(t=>session.Scan(input=="14"?Section.Storage:Section.Events,t,Line,input=="15")))
                    Print(input=="14"?session.SmartRows():session.DiskEventRows(),true);
                continue;
            }
            if (input=="13")
            {
                if (Run(t=>session.RecordSensors(session.ReadSensors(t)))) Print(session.Sensors[^1].Describe(),true);
                continue;
            }
            if (input=="10") { Watch(session); continue; }
            if (input=="12")
            {
                Line("Для отправки 4 запросов ICMP введите IPv4. Enter — отмена.");
                string? address=Read();
                if (string.IsNullOrEmpty(address)) continue;
                if (!Echo.Address(address,out _)) { Line("Некорректный IPv4."); continue; }
                if (Run(t=>session.Ping(address,t))) Print([session.Rows(Section.Network)[0]]);
                continue;
            }
            if (input == "6") { Save(session); continue; }
            var page = input switch { "1" => Section.Overview, "2" => Section.Storage,
                "4" => Section.Events, "5" => Section.Boot, "8" => Section.Battery, "9" => Section.Hardware, "11" => Section.Network, _ => Section.Report };
            if (page == Section.Report) { Line("Неизвестная команда."); continue; }
            if (Run(t => { if (page == Section.Overview) session.RefreshQuick(t,Line); else session.Scan(page,t,Line); }))
            {
                var list = session.Rows(page);
                if (page == Section.Overview)
                {
                    var totals=session.Totals();
                    Line($"Замечания — {totals.Issues}. Пробелы — {totals.Gaps}.");
                    Line("Сводка относится только к доступным данным. Подробности в разделах 2–5.");
                }
                Print(list, true);
            }
        }
    }

    private static int Verify(Session session)
    {
        Line("SFC /verifyonly · "+session.TargetName);
        if (Console.IsInputRedirected || Console.IsOutputRedirected)
        {
            Line("Требуется подтверждение в интерактивной консоли. SFC не запущена.");
            if (SystemFiles.Plans(session) is [{Target.Live:true} current])
            {
                try { Line(Guard.Run(_=>SystemFiles.Validate(current),8000,default)??"Путь SFC и права администратора подтверждены."); }
                catch (Exception e) { Line(Guard.Failure("SFC",e).Detail); }
            }
            return 1;
        }
        var plans=SystemFiles.Plans(session);
        if (plans.Count==0) { Line(SystemFiles.NoTarget); return 1; }
        SfcPlan plan=plans[0];
        if (!plan.Target.Live)
        {
            Line("Укажите букву загрузочного тома этой Windows с двоеточием. Если не уверены, нажмите Enter для отмены.");
            Line(string.Join("  ",plans.Select(p=>p.BootVolume!.Label[..2])));
            string? boot=Read();
            if (plans.Find(p=>p.BootVolume!.Label[..2].Equals(boot,StringComparison.OrdinalIgnoreCase)) is not {} selected)
            { Line("Проверка отменена."); return 1; }
            plan=selected;
        }
        Line(plan.Description);
        Line("Для запуска введите SFC. Enter — отмена.");
        if (Read()!="SFC") { Line("Проверка отменена."); return 1; }
        Finding result=Integrity.Unavailable("Проверка не выполнялась.");
        int count=0;
        Run(t=>result=SystemFiles.Run(session,plan,t,s=>{ if (count++%5==0) Line(s); }),catchBreak:true);
        session.RecordIntegrity(plan.Target,result);
        Print([result]);
        return result.State==State.Normal ? 0 : 1;
    }

    private static bool Run(Action<CancellationToken> action,bool catchBreak=false)
    {
        using var cts = new CancellationTokenSource();
        void OnBreak(object? sender,ConsoleCancelEventArgs e) { e.Cancel=true; cts.Cancel(); }
        if (catchBreak) Console.CancelKeyPress+=OnBreak;
        try
        {
            var task = Task.Run(() => action(cts.Token));
            while (!task.Wait(100))
            {
                try
                {
                    if (!Console.IsInputRedirected && Console.KeyAvailable && Console.ReadKey(true).Key == ConsoleKey.Escape)
                        cts.Cancel();
                }
                catch (InvalidOperationException) { }
                catch (IOException) { }
            }
            if (cts.IsCancellationRequested && !catchBreak) Line("Проверка остановлена.");
            return !cts.IsCancellationRequested;
        }
        finally { if (catchBreak) Console.CancelKeyPress-=OnBreak; }
    }

    private static void Print(List<Finding> rows,bool paginate = false)
    {
        for (int i=0; i<rows.Count; i++)
        {
            if (paginate && i > 0 && i % 4 == 0 && !Console.IsInputRedirected)
            {
                Line("Enter — дальше, 0 — в меню.");
                if (Read() is null or "0") break;
            }
            var r = rows[i];
            Line($"\r\n[{r.Status}] {r.Title}\r\n  {r.Detail}\r\n  {r.Source}");
        }
    }

    private static void Save(Session session)
    {
        Line("Введите полный путь нового TXT или JSON на выбранном носителе. Enter — отмена.");
        if (session.Host.Recovery) Line("RAM-диск среды восстановления недоступен для сохранения.");
        string? path = Read();
        if (string.IsNullOrEmpty(path)) return;
        bool json=path.EndsWith(".json",StringComparison.OrdinalIgnoreCase);
        if (!Export.ValidPath(path,json)) { Line("Нужен путь с буквой диска и расширением .txt или .json."); return; }
        Line($"Записать отчёт для «{session.TargetName}» в {path}?");
        Line("Выберите надёжный носитель. Введите 1 для создания файла, Enter для отмены.");
        if (Read() != "1") return;
        try { Export.SaveNew(path,json ? session.Json() : session.Report(),session.Host,json); Line("Отчёт сохранён."); }
        catch (ArgumentException e) { Line(e.Message); }
        catch (Exception e) { Line($"Не удалось создать файл (0x{e.HResult:X8}). Проверьте путь, доступ и имя файла."); }
    }
}
