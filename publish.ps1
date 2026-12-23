# Builds the single exe into dist, and keeps the version it replaces as DynamicIsland-old.exe.
# The exe must never be renamed or replaced while it runs: it still reads parts of itself from that path,
# for example when the tray menu first opens, and would crash.
param([string]$To = "$PSScriptRoot\dist")
$ErrorActionPreference = 'Stop'
$new = Join-Path ([IO.Path]::GetTempPath()) "DynamicIsland-publish"
dotnet publish "$PSScriptRoot\src\DynamicIsland" -c Release -o $new -v q -p:RestoreLockedMode=true
if ($LASTEXITCODE -ne 0) { exit 1 }

New-Item -ItemType Directory -Force $To | Out-Null
$To = (Resolve-Path $To).Path
if (Get-Process DynamicIsland* | Where-Object { $_.Path -like "$To\*" }) {
    Write-Host "Dynamic Island is running from $To. Nothing was replaced: choose Exit from the tray icon, then run this again."
    exit 2
}
$exe = Join-Path $To 'DynamicIsland.exe'
if (Test-Path $exe) { Move-Item $exe (Join-Path $To 'DynamicIsland-old.exe') -Force }
Copy-Item "$new\DynamicIsland.exe" $exe
Write-Host "Published $((Get-Item $exe).VersionInfo.ProductVersion) to $exe"
