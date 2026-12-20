using System.Diagnostics;
using System.Runtime.InteropServices;
using PocketDiag.Core;

namespace PocketDiag;

internal static partial class SystemFiles
{
    [LibraryImport("kernel32.dll",StringMarshalling=StringMarshalling.Utf16)]
    private static unsafe partial int GetVolumeNameForVolumeMountPointW(string root,char* name,uint capacity);
    [LibraryImport("kernel32.dll",StringMarshalling=StringMarshalling.Utf16)]
    private static partial uint GetDriveTypeW(string root);

    private static unsafe bool SameVolume(Volume volume)
    {
        char* name=stackalloc char[128];
        return GetDriveTypeW(volume.Label)==3 && GetVolumeNameForVolumeMountPointW(volume.Label,name,128)!=0 &&
            volume.Root.Equals(new string(name),StringComparison.OrdinalIgnoreCase);
    }

    private static unsafe bool Elevated(WindowsApi api)
    {
        var check=(delegate* unmanaged<nint,byte*,int*,int>)api.Registry("CheckTokenMembership");
        // Well-known built-in Administrators SID, S-1-5-32-544. Filtered tokens fail.
        byte* sid=stackalloc byte[16]{1,2,0,0,0,0,0,5,32,0,0,0,32,2,0,0};
        int member=0;
        return check!=null && check(0,sid,&member)!=0 && member!=0;
    }

    internal static string? Validate(SfcPlan plan)
    {
        using var api=new WindowsApi();
        string? live=Path.GetDirectoryName(Environment.SystemDirectory);
        if (live==null || !Path.IsPathFullyQualified(live) || WindowsProbes.Check(live,@"System32\sfc.exe")!=0)
            return "Системная утилита SFC недоступна в текущей среде.";
        if (!Elevated(api)) return "Для проверки запустите PocketDiag от имени администратора.";
        if (plan.Target.Live) return plan.Target.Root.Equals(live,StringComparison.OrdinalIgnoreCase) &&
            HostProbe.Read(api).Model is { Detected:true,Recovery:false } ? null : "Текущая Windows не подтверждена.";
        if (plan.WindowsVolume is not {} win || plan.BootVolume is not {} boot ||
            !SameVolume(win) || !SameVolume(boot)) return "Томы недоступны, не являются фиксированными или изменили буквы. Повторите поиск.";
        foreach(var file in new[]{@"Windows\System32\ntoskrnl.exe",@"Windows\System32\kernel32.dll",
            @"Windows\System32\config\SYSTEM",@"Windows\System32\config\SOFTWARE"})
            if (WindowsProbes.Check(win.Label,file)!=0) return "Не подтверждены файлы выбранной установки. Проверьте доступность тома.";
        if (boot!=win && WindowsProbes.Check(boot.Label,@"EFI\Microsoft\Boot\BCD")!=0 &&
            WindowsProbes.Check(boot.Label,@"Boot\BCD")!=0)
            return "На отдельном загрузочном томе не найден доступный BCD.";
        return null;
    }

    internal const string NoTarget="Выберите установку Windows. Для офлайн-проверки нужны доступные локальные тома с однозначными буквами.";
    internal static List<SfcPlan> Plans(Session session)=>SfcPlan.Options(session.Host,session.Selected,session.Inventory);

    // Called only after an explicit interactive confirmation. Recheck the plan and
    // the actual mounts immediately before creating the child. No shell or UAC.
    internal static Finding Run(Session session,SfcPlan plan,CancellationToken stop,Action<string> progress)
    {
        try
        {
            if (!Plans(session).Contains(plan)) return Integrity.Unavailable(NoTarget);
            progress("Проверка прав и путей");
            var issue=Guard.Run(_=>Validate(plan),8000,stop);
            if (issue!=null) return Integrity.Unavailable(issue);
            var start=new ProcessStartInfo{
                FileName=Path.Combine(Environment.SystemDirectory,"sfc.exe"),
                WorkingDirectory=Environment.SystemDirectory,UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardOutput=true,RedirectStandardError=true,RedirectStandardInput=true
            };
            foreach(var arg in plan.Arguments) start.ArgumentList.Add(arg);
            stop.ThrowIfCancellationRequested();
            return SfcProcess.Verify(start,plan.Target.Name,TimeSpan.FromMinutes(30),stop,progress);
        }
        catch(OperationCanceledException) { return Incomplete("Проверка отменена."); }
        catch(TimeoutException) { return Incomplete("Истекло время проверки путей. SFC не запускалась."); }
        catch(Exception e) { return Incomplete($"Не удалось выполнить проверку (0x{e.HResult:X8})."); }
    }

    private static Finding Incomplete(string message)=>new(State.Partial,Integrity.Title,message,Integrity.Source);
}
