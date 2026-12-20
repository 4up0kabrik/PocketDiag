[CmdletBinding()]
param([string]$ArtifactsPath, [switch]$NoRestore)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $ArtifactsPath) { $ArtifactsPath = Join-Path $root 'artifacts' }
$ArtifactsPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ArtifactsPath)
$outDir = Join-Path $ArtifactsPath 'usb'
$project = Join-Path $root 'src\PocketDiag.Recovery\PocketDiag.Recovery.csproj'
$tests = Join-Path $root 'tests\PocketDiag.Tests\PocketDiag.Tests.csproj'
$testOut = Join-Path $ArtifactsPath 'tests'
$dotnet = (Get-Command dotnet.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1).Source
if (-not $dotnet) { $dotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe' }
$previous = $env:DOTNET_CLI_TELEMETRY_OPTOUT
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
Push-Location -LiteralPath $root
try {
    & $dotnet --version
    if ($LASTEXITCODE -ne 0) { throw 'Install the SDK selected by global.json.' }
    if (-not $NoRestore) {
        & $dotnet restore $tests --artifacts-path $testOut --configfile .\NuGet.Config
        if ($LASTEXITCODE -ne 0) { throw "Test restore failed ($LASTEXITCODE)." }
        & $dotnet restore $project -r win-x64 --artifacts-path $ArtifactsPath -p:Configuration=Release --configfile .\NuGet.Config
        if ($LASTEXITCODE -ne 0) { throw "Restore failed ($LASTEXITCODE)." }
    }
    & $dotnet build $tests -c Release --artifacts-path $testOut --no-restore --disable-build-servers
    if ($LASTEXITCODE -ne 0) { throw "Test build failed ($LASTEXITCODE)." }
    & $dotnet (Join-Path $testOut 'bin\PocketDiag.Tests\release\PocketDiag.Tests.dll')
    if ($LASTEXITCODE -ne 0) { throw "Tests failed ($LASTEXITCODE)." }
    & $dotnet publish $project -c Release -r win-x64 -p:PublishAot=true --no-restore --artifacts-path $ArtifactsPath -o $outDir --disable-build-servers
    if ($LASTEXITCODE -ne 0) { throw "Publish failed ($LASTEXITCODE)." }
    $exe = Join-Path $outDir 'PocketDiag.exe'
    $files = @(Get-ChildItem -LiteralPath $outDir -Recurse -File -Force)
    if ($files.Count -ne 1 -or $files[0].FullName -ne $exe) {
        throw "Expected PocketDiag.exe alone. Check the contents of $outDir."
    }
    $obj = Get-ChildItem -LiteralPath (Join-Path $ArtifactsPath 'obj\PocketDiag.Recovery') -Recurse -Filter PocketDiag.obj -File
    if (-not $obj) { throw 'No Native AOT compiler output found.' }
    & (Join-Path $PSScriptRoot 'verify.ps1') -Exe $exe -ImportsPath (Join-Path $ArtifactsPath 'imports.txt')
}
finally {
    Pop-Location
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = $previous
}
