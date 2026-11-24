param(
    [Parameter(Mandatory)][string]$Target,
    [switch]$CheckOnly
)
$ErrorActionPreference = 'Stop'
$packageRoot = [IO.Path]::GetFullPath($PSScriptRoot)
$targetRoot = [IO.Path]::GetFullPath($Target).TrimEnd('\')
if (-not (Test-Path -LiteralPath $targetRoot -PathType Container)) { throw "Target not found: $targetRoot" }
if ($packageRoot -eq $targetRoot) { throw 'Package and target must be different folders.' }
$manifest = Get-Content -LiteralPath (Join-Path $packageRoot 'update-manifest.json') -Raw -Encoding UTF8 | ConvertFrom-Json
foreach ($entry in $manifest) {
    $source = [IO.Path]::GetFullPath((Join-Path $packageRoot $entry.path))
    $destination = [IO.Path]::GetFullPath((Join-Path $targetRoot $entry.path))
    if (-not $source.StartsWith($packageRoot + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Invalid package path.' }
    if (-not $destination.StartsWith($targetRoot + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Invalid destination path.' }
    if ((Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash -ne $entry.sha256) { throw "Package changed: $($entry.path)" }
    if ($entry.originalSha256) {
        if (-not (Test-Path -LiteralPath $destination -PathType Leaf)) { throw "Original missing: $($entry.path)" }
        if ((Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash -ne $entry.originalSha256) {
            throw "Original changed since optimization. Preserve your changes before installing: $($entry.path)"
        }
    } elseif (Test-Path -LiteralPath $destination) {
        throw "New file already exists at target: $($entry.path)"
    }
}
if ($CheckOnly) { Write-Host "Verified $($manifest.Count) files. No target files were changed."; return }
$running = @(Get-Process -Name BlackSoulsTrainer -ErrorAction SilentlyContinue)
if ($running.Count -gt 0) { throw 'Close BlackSoulsTrainer before installing.' }
$backup = Join-Path $targetRoot ('backup-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [Guid]::NewGuid().ToString('N').Substring(0,6))
New-Item -ItemType Directory -Path $backup | Out-Null
foreach ($entry in $manifest) {
    $destination = Join-Path $targetRoot $entry.path
    if (Test-Path -LiteralPath $destination -PathType Leaf) {
        $backupFile = Join-Path $backup $entry.path
        New-Item -ItemType Directory -Path (Split-Path -Parent $backupFile) -Force | Out-Null
        Copy-Item -LiteralPath $destination -Destination $backupFile
    }
}
Copy-Item -LiteralPath (Join-Path $packageRoot 'update-manifest.json') -Destination $backup
foreach ($entry in $manifest) {
    $destination = Join-Path $targetRoot $entry.path
    New-Item -ItemType Directory -Path (Split-Path -Parent $destination) -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $packageRoot $entry.path) -Destination $destination -Force
}
Write-Host "Installed $($manifest.Count) files."
Write-Host "Backup: $backup"
Write-Host "Run: $(Join-Path $targetRoot 'dist\BlackSoulsTrainer.exe')"
