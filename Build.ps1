param([switch]$SkipTests, [switch]$Offline)
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'trainer\BlackSoulsTrainer.csproj'
$restore = @()
if ($Offline) { $restore += '--ignore-failed-sources', '-p:NuGetAudit=false' }
if (-not $SkipTests) {
    dotnet build (Join-Path $PSScriptRoot 'trainer\test\TrainerTest.csproj') -c Release @restore
    if ($LASTEXITCODE -ne 0) { throw 'Test build failed.' }
    $x86 = Join-Path ([Environment]::GetEnvironmentVariable('ProgramFiles(x86)')) 'dotnet\dotnet.exe'
    & $x86 (Join-Path $PSScriptRoot 'trainer\test\bin\Release\net8.0-windows\TrainerTest.dll')
    if ($LASTEXITCODE -ne 0) { throw 'Regression checks failed.' }
}
dotnet publish $project -c Release -r win-x86 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false @restore -o (Join-Path $PSScriptRoot 'dist')
if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
$manifestPath = Join-Path $PSScriptRoot 'update-manifest.json'
if (Test-Path -LiteralPath $manifestPath) {
    $entries = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
    foreach ($entry in $entries) {
        $entry.sha256 = (Get-FileHash -LiteralPath (Join-Path $PSScriptRoot $entry.path) -Algorithm SHA256).Hash
    }
    $entries | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $manifestPath -Encoding UTF8
}
Write-Host 'Build complete.'
Get-FileHash -LiteralPath (Join-Path $PSScriptRoot 'dist\BlackSoulsTrainer.exe') -Algorithm SHA256
