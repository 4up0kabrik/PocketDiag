[CmdletBinding()]
param([Parameter(Mandatory)][string]$Exe, [string]$ImportsPath)

$ErrorActionPreference = 'Stop'
$exePath = (Resolve-Path -LiteralPath $Exe).Path
$bytes = [IO.File]::ReadAllBytes($exePath)
$pe = [BitConverter]::ToInt32($bytes, 0x3c)
$optional = $pe + 24
if ([BitConverter]::ToUInt16($bytes, 0) -ne 0x5a4d -or
    [BitConverter]::ToUInt32($bytes, $pe) -ne 0x4550 -or
    [BitConverter]::ToUInt16($bytes, $pe + 4) -ne 0x8664 -or
    [BitConverter]::ToUInt16($bytes, $optional) -ne 0x20b -or
    [BitConverter]::ToUInt16($bytes, $optional + 68) -ne 3 -or
    [BitConverter]::ToUInt64($bytes, $optional + 112 + 14 * 8) -ne 0) {
    throw 'Expected AMD64 PE32+ console executable with no CLR directory.'
}
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$dumpbin = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -find 'VC\Tools\MSVC\**\bin\Hostx64\x64\dumpbin.exe' |
    Sort-Object -Descending | Select-Object -First 1
if (-not $dumpbin) { throw 'MSVC x64 dumpbin.exe not found.' }
$imports = & $dumpbin /nologo /imports $exePath
if ($LASTEXITCODE -ne 0) { throw "DUMPBIN failed ($LASTEXITCODE)." }
$dlls = @($imports | ForEach-Object {
    if ($_ -match '^\s*([\w.-]+\.dll)\s*$') { $Matches[1] }
} | Sort-Object -Unique)
if (-not $dlls.Count -or $dlls -match '^(pdh|powrprof|nvml|iphlpapi|ws2_32|user32|gdi32|wevtapi|comdlg32|coreclr|mscoree|hostfxr|hostpolicy|clrjit|vcruntime\d+.*|msvcp\d+.*)\.dll$') {
    throw "Review PE dependencies: $dlls"
}
if ($ImportsPath) {
    $imports | ForEach-Object { $_.Replace($exePath, 'PocketDiag.exe') } |
        Set-Content -LiteralPath $ImportsPath -Encoding UTF8
}
Write-Output "AMD64 / PE32+ / console / no CLR directory / $($bytes.Length) bytes"
Write-Output "SHA256 $((Get-FileHash -LiteralPath $exePath -Algorithm SHA256).Hash)"
Write-Output "Imports: $dlls"
if ($bytes.Length -gt 10000000) { Write-Warning 'USB kit exceeds the 10 MB goal.' }

# No shell or user-provided command line. Tests run the actual published file.
function Test-PocketDiagCommand([string]$Options, [int[]]$Code, [string]$Pattern, [string]$InputLines='') {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $exePath
    $psi.WorkingDirectory = Split-Path -Parent $exePath
    $psi.Arguments = $Options
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardInput = $true
    $psi.StandardOutputEncoding = [Text.Encoding]::UTF8
    $child = [Diagnostics.Process]::Start($psi)
    try {
        $read = $child.StandardOutput.ReadToEndAsync()
        if ($InputLines) { $child.StandardInput.WriteLine($InputLines) }
        $child.StandardInput.Close()
        if (-not $child.WaitForExit(60000)) {
            $child.Kill()
            throw "Timeout: $Options"
        }
        $result = $read.GetAwaiter().GetResult()
        if ($child.ExitCode -notin $Code -or $result -notmatch $Pattern) {
            throw "$Options returned $($child.ExitCode) or unexpected output. $result"
        }
        if ($Options -eq '--json') {
            $doc = $result | ConvertFrom-Json
            if ($doc.schemaVersion -ne 1 -or $doc.sections.Count -ne 8) { throw 'Unexpected JSON schema.' }
            $allRows = @($doc.sections | ForEach-Object { $_.findings })
            if ($doc.issueCount -ne @($allRows | Where-Object state -in 'Attention','Critical').Count -or
                $doc.gapCount -ne @($allRows | Where-Object state -in 'Unknown','Partial').Count) { throw 'Summary mismatch.' }
            $storage = ($doc.sections | Where-Object id -eq 'Storage').findings
            $currentDisk = $null
            foreach ($row in $storage) {
                if ($row.source -like 'StorageDeviceProperty*' -or $row.source -eq 'CreateFileW') { $currentDisk=$row.diskNumber }
                if ($row.volume -and $null -ne $row.diskNumber -and $row.diskNumber -ne $currentDisk) { throw 'Wrong disk group.' }
            }
            $network = $doc.sections | Where-Object id -eq 'Network'
            if ($network.findings.detail -match '(\d+\.){3}\d+|::') { throw 'Address in network export.' }
        }
        if ($Options -like '*--ascii*' -and $result -match '[^\x00-\x7F]') { throw 'Non-ASCII output' }
        Write-Output "PASS [$Options] exit $($child.ExitCode)"
    }
    finally { $child.Dispose() }
}

Test-PocketDiagCommand '--version' 0 '^PocketDiag \d+\.\d+\.\d+ \| win-x64'
Test-PocketDiagCommand '--help' 0 '--self-test'
Test-PocketDiagCommand '/? --ascii' 0 '--ascii'
Test-PocketDiagCommand '--unknown' 2 'PocketDiag.exe'
Test-PocketDiagCommand '--version --self-test' 2 'PocketDiag.exe'
Test-PocketDiagCommand '--volumes' 0 '(?s)MiniNT=.*GiB.*\d+(?:\.\d+)? (?:GiB|B)'
Test-PocketDiagCommand '--self-test' 0 '[\u0400-\u04FF]+  OK .*x64=\+ OS=\+ vol=\+ size=[1-9]'
Test-PocketDiagCommand '--self-test --ascii' 0 '(?s)Current OS  [0-9.]+ X64 \| EXE X64.*Self-test  OK .*x64=\+ OS=\+ vol=\+ size=[1-9]'
Test-PocketDiagCommand '--normal --recovery' 2 'PocketDiag.exe'
Test-PocketDiagCommand '--logs --target INVALID' 2 '\-\-windows'
Test-PocketDiagCommand '--windows' @(0,1) 'SystemDirectory|Win32'
Test-PocketDiagCommand '--ping INVALID' 2 'PocketDiag.exe'
Test-PocketDiagCommand '--hardware' @(0,1) 'GlobalMemoryStatusEx'
Test-PocketDiagCommand '--network' @(0,1) 'GetAdaptersAddresses|Win32|\[.+\].*'
Test-PocketDiagCommand '--json' @(0,1) '(?s)^\{.*"schemaVersion".*"samples".*\}\s*$'
Test-PocketDiagCommand '--sensors --network' 2 'PocketDiag.exe'
Test-PocketDiagCommand '--sensors --target C:' 2 'PocketDiag.exe'
Test-PocketDiagCommand '--sensors' @(0,1) 'CallNtPowerInformation'
Test-PocketDiagCommand '--sensors --json' @(0,1) '(?s)^\{.*"sensorSamples".*"gpus".*\}\s*$'
Test-PocketDiagCommand '--monitor' @(0,1) 'CPU .*RAM'
Test-PocketDiagCommand '--battery' @(0,1) 'GetSystemPowerStatus|CfgMgr32|IOCTL_BATTERY'
Test-PocketDiagCommand '--disks' @(0,1) 'GetDiskFreeSpaceExW'
Test-PocketDiagCommand '--logs' @(0,1) '(?s)System.*Application'
Test-PocketDiagCommand '--smart' @(0,1) 'SMART|NVMe|IOCTL_STORAGE|QueryDosDevice|CreateFileW'
Test-PocketDiagCommand '--disk-events' @(0,1) 'System|Windows Event Log'
Test-PocketDiagCommand '--disk-events --target INVALID' 2 '\-\-windows'
Test-PocketDiagCommand '--integrity' 1 '(?s)SFC /verifyonly.*SFC [^\r\n]+\.'
Test-PocketDiagCommand '--integrity --target INVALID' 2 '\-\-windows'
Test-PocketDiagCommand '--integrity --json' 2 'PocketDiag.exe'
Test-PocketDiagCommand '--integrity --scannow' 2 'PocketDiag.exe'
Test-PocketDiagCommand '--boot' @(0,1) 'BCD'
Test-PocketDiagCommand '--quick' @(0,1) '(?s)=== .*GetDiskFreeSpaceExW.*Application.*BCD.*(GetSystemPowerStatus|CfgMgr32|IOCTL_BATTERY)'
Test-PocketDiagCommand '--recovery' 0 '(?s)GetDiskFreeSpaceExW.*SystemDirectory.*Application.*BCD.*(GetSystemPowerStatus|CfgMgr32|IOCTL_BATTERY).*TXT' "2`n3`n`n4`n5`n8`n9`n11`n13`n12`n`n6`n`n6`nE:\PocketDiag.json`n`n0"
