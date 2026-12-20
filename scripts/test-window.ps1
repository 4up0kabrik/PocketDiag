# PowerShell 7. Operate only on the PocketDiag window belonging to this test process.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Exe,[switch]$Automatic)
$ErrorActionPreference='Stop'
if (-not ('PocketWindowTest' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Text;
using System.Runtime.InteropServices;
public static class PocketWindowTest {
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h,StringBuilder text,int length);
    [DllImport("user32.dll")] static extern bool PostMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
    static IntPtr Find(int pid) {
       IntPtr h=IntPtr.Zero;
       while ((h=FindWindowEx(IntPtr.Zero,h,"PocketDiag.Monitor.100.ru",null))!=IntPtr.Zero)
       { int id; if (GetWindowThreadProcessId(h,out id)!=0 && id==pid) return h; }
       return IntPtr.Zero;
    }
    public static string Caption(int pid) {
       IntPtr h=Find(pid);
       if (h==IntPtr.Zero) return "";
       var s=new StringBuilder(256); GetWindowText(h,s,256); return s.ToString();
    }
    public static bool Key(int pid, int key) {
       IntPtr h=Find(pid);
       return h!=IntPtr.Zero && PostMessageW(h,key==0?0x10u:0x100u,(IntPtr)key,IntPtr.Zero);
    }
}
'@
}
$options=@{FilePath=(Resolve-Path -LiteralPath $Exe).Path;PassThru=$true;WindowStyle='Hidden'}
if (-not $Automatic) { $options.ArgumentList='--normal' }
$child=Start-Process @options
try {
    $pages=@('Обзор','Накопители','SMART','Система','Журналы','Ошибки дисков','Загрузка','Отчёт','Батарея','Оборудование','Мониторинг','Датчики','Мониторинг','Сеть','Обзор')
    $keys=@(0,50,68,51,52,68,53,54,55,56,57,71,71,48,116)
    for($i=0;$i -lt $pages.Count;$i++){
        if($i -gt 0 -and ![PocketWindowTest]::Key($child.Id,$keys[$i])) { throw 'Window not available.' }
        $limit=(Get-Date).AddSeconds(55)
        do {
            if($child.HasExited){ throw "Unexpected GUI exit $($child.ExitCode)" }
            Start-Sleep -Milliseconds 100
            $title=[PocketWindowTest]::Caption($child.Id)
            if ((Get-Date) -gt $limit) { throw "Timeout at $i. Last title $title" }
        } while (!$title.StartsWith($pages[$i]))
        if ($pages[$i] -eq 'Датчики') {
            Start-Sleep -Milliseconds 3600
            $null=[PocketWindowTest]::Key($child.Id,9)
            $null=[PocketWindowTest]::Key($child.Id,32)
            Start-Sleep -Milliseconds 250
        }
        if ($keys[$i] -eq 50) {
            foreach ($key in 40,34,35,38,33,36) {
                if (![PocketWindowTest]::Key($child.Id,$key)) { throw 'Scroll key failed.' }
                Start-Sleep -Milliseconds 80
            }
        }
        if ($keys[$i] -eq 57) { Start-Sleep -Milliseconds 2300 }
        Write-Output "PASS $title"
    }
}
finally {
    if (!$child.HasExited) { $null=[PocketWindowTest]::Key($child.Id,0) }
    if (!$child.WaitForExit(5000)) { $child.Kill(); throw 'Window did not close.' }
}
if($child.ExitCode -ne 0){throw "Exit $($child.ExitCode)"}
Write-Output 'PASS GUI exit 0'
