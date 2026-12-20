using System.Runtime.InteropServices;
using PocketDiag.Core;
using static PocketDiag.Terminal;

namespace PocketDiag;

internal static class Program
{
    private static readonly string Version = typeof(Program).Assembly.GetName().Version!.ToString(3);
    private static int Main(string[] args)
    {
        try
        {
            bool gui = false, recovery = false, sensors=false;
            string? ping = null, target = null, command = null;
            for (int i = 0; i < args.Length; ++i)
            {
                string arg = args[i];
                if (arg == "--sensors" && !sensors) { sensors=true; continue; }
                if (arg == "--ascii") { Ascii = true; continue; }
                if (arg == "--normal") { gui = true; continue; }
                if (arg == "--recovery") { recovery = true; continue; }
                if (arg == "--target" && target == null && i+1 < args.Length) { target = args[++i]; continue; }
                if (arg=="--ping" && command==null && i+1<args.Length)
                {
                    ping=args[++i];
                    if (!Echo.Address(ping,out _)) return Help(2);
                    command=arg;
                    continue;
                }
                if (command != null || arg is not ("--self-test" or "--version" or "--help" or "/?" or
                    "--integrity" or "--smart" or "--disk-events" or "--quick" or "--disks" or "--windows" or "--logs" or "--boot" or "--volumes" or "--battery" or "--hardware" or "--monitor" or "--network" or "--json"))
                    return Help(2);
                command = arg;
            }
            if (sensors && (gui || target!=null || Ascii || command is not (null or "--json")) ||
                gui && (recovery || command != null || target != null || Ascii) ||
                target != null && command is not ("--integrity" or "--disk-events" or "--quick" or "--json" or "--logs" or "--boot") ||
                Ascii && command is not ("--self-test" or "--version" or "--help" or "/?" or "--volumes"))
                return Help(2);

            if (command is "--help" or "/?") return Help(0);
            if (command == "--version") { Banner(); return 0; }
            using var api = new WindowsApi();
            var host = HostProbe.Read(api);
            var model = host.Model;
            var session = new Session(model,new WindowsProbes(model));
            if (sensors) return Cli.Sensors(session,command=="--json");
            if (command == null && !recovery && model.Detected && !model.Recovery)
            {
                try { return Desktop.Run(session); }
                catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
                {
                    Line("Графический режим недоступен. Открываем консольное меню.");
                    if (gui) return 1;
                }
            }
            if (command=="--json") return Cli.Json(session,target);
            Banner();
            host.Print();
            if (gui) { Line("В этой среде доступен только консольный режим."); return 1; }
            if (command is "--self-test" or "--volumes") return Check(host,command == "--self-test");
            return Cli.Run(session,command,target,recovery,ping);
        }
        catch (Exception ex)
        {
            try { Line($"PocketDiag | ERROR 0x{ex.HResult:X8} ({ex.GetType().Name})"); }
            catch (Exception) { }
            return 3;
        }
    }

    private static void Banner() => Line($"PocketDiag {Version} | win-x64 | " + Session.Language.ToUpperInvariant());

    private static int Check(HostProbe host, bool self)
    {
        var os = RuntimeInformation.OSArchitecture;
        var process = RuntimeInformation.ProcessArchitecture;
        bool x64 = os == Architecture.X64 && process == Architecture.X64;
        Line(T("Текущая ОС", "Current OS") + $"  {Environment.OSVersion.Version} {os} | EXE {process}");
        Inventory info;
        try { info = Guard.Run(new WindowsProbes(host.Model).ReadVolumes,8000,CancellationToken.None); }
        catch (Exception e) { Line(T("Тома недоступны", "Volume check failed") + $"  0x{e.HResult:X8}"); return 1; }
        Line(T("Тома | доступная пользователю ёмкость (GiB)", "Volumes | capacity available to caller (GiB)"));
        foreach (var v in info.Volumes)
            Line($"  {v.Label}  " + (v.Size != null ? $"{v.Size / 1073741824.0:F2} GiB" : v.Problem) +
                (v.Current ? T("  [текущая ОС]", "  [current OS]") : ""));
        foreach (var issue in info.Issues) Line(Ascii ? "  ! Win32 enumeration incomplete" : issue.Title+" "+issue.Detail);
        int count = info.Volumes.Count(v => v.Size.HasValue);
        Line(T("Записей", "Entries") + $"  {info.Volumes.Count} | " + T("размер получен","size read") + $"  {count}");
        bool passed = x64 && host.Detected && info.Enumerated && count > 0;
        if (self)
        {
            Line(T("Самопроверка", "Self-test") + "  " + (passed ? "OK" : "INCOMPLETE") +
                $" | x64={Flag(x64)} OS={Flag(host.Detected)} vol={Flag(info.Enumerated)} size={count}");
            Line(T("Проверяется запуск программы, не исправность ПК.", "Startup check only. No hardware health assessment."));
        }
        return passed ? 0 : 1;
    }

    private static string Flag(bool value) => value ? "+" : "?";
    private static int Help(int code)
    {
        Line("PocketDiag.exe [--normal | --recovery]");
        Line("PocketDiag.exe [--quick | --json | --logs | --boot] [--target D:]");
        Line("PocketDiag.exe [--disk-events | --integrity] [--target D:]");
        Line("PocketDiag.exe --smart");
        Line(T("--integrity  SFC /verifyonly с подтверждением. Возможна запись журналов.",
            "--integrity  Confirm SFC /verifyonly interactively. Windows may write logs."));
        Line("PocketDiag.exe [--disks | --windows | --volumes | --battery]");
        Line("PocketDiag.exe [--self-test | --version | --help] [--ascii]");
        Line(T("Без аргументов — окно Windows или аварийное меню в WinRE.",
            "Default: Windows desktop or recovery menu in WinRE."));
        Line(T("Для журналов офлайн укажите найденную букву или номер из --windows.",
            "For offline logs, specify a drive or number shown by --windows."));
        Line("PocketDiag.exe --sensors [--json]");
        Line(T("Разовый опрос датчиков может активировать дискретную видеокарту.",
            "Reading GPU sensors can wake a discrete graphics card."));
        Line("PocketDiag.exe [--hardware | --monitor | --network | --ping IPv4]");
        Line(T("--monitor  10 замеров с шагом 1 с. --ping  4 запроса ICMP на указанный IPv4.",
            "--monitor  10 samples, 1 second apart. --ping  4 ICMP requests to the given IPv4."));
        Line(T("--json  Быстрая проверка в JSON без записи файла.","--json  Quick scan as JSON on stdout."));
        Line("--ascii  English startup check, volume list and help.");
        return code;
    }
}
