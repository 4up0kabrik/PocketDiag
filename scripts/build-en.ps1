#requires -Version 7.3
[CmdletBinding()]
param([string]$ArtifactsPath,[switch]$PrepareOnly)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
if (!$ArtifactsPath) {$ArtifactsPath=Join-Path $root 'artifacts-en'}
$base=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ArtifactsPath)
$stage=Join-Path $base 'english-source'
if ($stage.StartsWith((Join-Path $root 'src'),[StringComparison]::OrdinalIgnoreCase)) {throw 'Choose a build directory outside src.'}
$null=New-Item -ItemType Directory -Path $stage -Force
$map=Get-Content (Join-Path $root 'locales/en.json') -Encoding UTF8 -Raw | ConvertFrom-Json -AsHashtable
function Convert-PocketStrings([string]$code) {
    # Match whole string segments, never interpolate or translate device data.
    [regex]::Replace($code,'@"[^"\r\n]*"|"(?:\\.|[^"\\\r\n])*"',{
        param($match)
        if ($match.Value.StartsWith('@')) {return $match.Value}
        $key=$match.Value.Substring(1,$match.Length-2)
        if (!$map.ContainsKey($key)) {return $match.Value}
        $value=$map[$key]
        $tokens='\{[^{}]*\}|\\[rnt0]'
        if (([regex]::Matches($key,$tokens).Value -join '|') -cne ([regex]::Matches($value,$tokens).Value -join '|')) {throw "Changed placeholders in $key"}
        if ($value.Contains('"') -or $value.Contains([char]10)) {throw "Invalid catalog entry $key"}
        return '"'+$value+'"'
    })
}
foreach($file in Get-ChildItem -Path "$root/src/*/*","$root/tests/*/*" -File | Where-Object Extension -in '.cs','.csproj','.ico') {
    $dest=Join-Path $stage ([IO.Path]::GetRelativePath($root,$file.FullName))
    $null=[IO.Directory]::CreateDirectory((Split-Path -Parent $dest))
    if ($file.Extension -eq '.ico') {Copy-Item -LiteralPath $file.FullName -Destination $dest;continue}
    $code=[IO.File]::ReadAllText($file.FullName)
    if ($file.Extension -eq '.csproj') {
        $code=$code.Replace('PocketDiag · Диагностика компьютера',$map['PocketDiag · Диагностика компьютера'])
    } else {
        $code=Convert-PocketStrings $code
        # Russian SFC responses must still be recognized in an English UI.
        if ($file.FullName.StartsWith("$root\src\")) {
            foreach($line in ($code -split "\n")) {
                if ($line -cmatch '[А-ЯЁа-яё]' -and $line -cnotmatch 'Has\("') {throw "Missing translation in $($file.Name) $line"}
            }
        }
    }
    [IO.File]::WriteAllText($dest,$code)
}
Copy-Item -LiteralPath "$root/global.json","$root/NuGet.Config" -Destination $stage
$null=[IO.Directory]::CreateDirectory("$stage/scripts")
Copy-Item "$root/scripts/build.ps1" "$stage/scripts"
$check=[IO.File]::ReadAllText("$root/scripts/verify.ps1").Replace('[\u0400-\u04FF]+  OK','Self-test  OK')
[IO.File]::WriteAllText("$stage/scripts/verify.ps1",$check)
$gui=[IO.File]::ReadAllText("$root/scripts/test-window.ps1").Replace('PocketDiag.Monitor.100.ru','PocketDiag.Monitor.100.en')
foreach ($key in $map.Keys) {$gui=$gui.Replace("'"+$key+"'","'"+$map[$key]+"'")}
[IO.File]::WriteAllText("$stage/scripts/test-window.ps1",$gui)
if (!$PrepareOnly) { & "$stage/scripts/build.ps1" -ArtifactsPath (Join-Path $base 'build') }
