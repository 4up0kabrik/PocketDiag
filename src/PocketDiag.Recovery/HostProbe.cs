using static PocketDiag.Terminal;

namespace PocketDiag;

internal readonly record struct HostProbe(string Root, int MiniNt, bool PeTools, bool RecEnv)
{
    private bool Pe => MiniNt == 0 || PeTools;
    internal Core.Host Model => new(Root, Pe, Detected,
        !Detected ? "Среда не определена" : !Pe ? "Windows" : RecEnv ? "WinRE (WinPE)" : "WinPE / возможна WinRE",
        Environment.OSVersion.Version + " " + System.Runtime.InteropServices.RuntimeInformation.OSArchitecture);
    internal bool Detected => Root.Length != 0 && (Pe || (MiniNt is 2 or 3 && !RecEnv));

    internal static HostProbe Read(WindowsApi api)
    {
        string system = Environment.SystemDirectory;
        string root = Path.GetPathRoot(system) ?? "";
        bool peTools = root.Length != 0 &&
                       File.Exists(Path.Combine(system, "winpeshl.exe")) &&
                       File.Exists(Path.Combine(system, "wpeutil.exe"));
        // Only examine the running OS. A recovery image on another disk is irrelevant.
        bool recEnv = root.Length != 0 && (
            File.Exists(Path.Combine(root, @"Sources\Recovery\RecEnv.exe")) ||
            File.Exists(Path.Combine(root, @"WinRE\RecEnv.exe")) ||
            File.Exists(Path.Combine(system, @"Recovery\RecEnv.exe")) ||
            File.Exists(Path.Combine(system, "RecEnv.exe")));
        return new HostProbe(root, api.MiniNtStatus(), peTools, recEnv);
    }

    internal void Print()
    {
        string mode = !Detected ? T("не определена", "unknown")
            : !Pe ? T("обычная Windows", "Windows")
            : RecEnv ? T("аварийная, признаки WinRE (WinPE)", "recovery, WinRE markers (WinPE)")
            : T("аварийная, WinPE / возможна WinRE", "recovery, WinPE / possible WinRE");
        Line(T("Среда", "Environment") + $"  {mode}  [{(Root.Length == 0 ? "?" : Root)}]");
        string key = MiniNt switch { 0 => "+", 2 or 3 => "-", _ => $"? (Win32 {MiniNt})" };
        Line($"MiniNT={key}  winpeshl+wpeutil={(PeTools ? "+" : "-")}  RecEnv={(RecEnv ? "+" : "-")}");
    }
}
