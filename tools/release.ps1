# Publishes the version in DynamicIsland.csproj for everyone: the app looks for updates in the releases of this repository.
#   .\tools\release.ps1 -Notes "What is new, for the user"
# Raise <Version> and push first: GitHub puts the tag on what is there. -Try builds, signs and checks, and publishes nothing.
#
# latest.json is signed, and the app takes only what is signed with this key, so whoever gets into the GitHub account still cannot send out an update.
# It is the key of Fluid Dock, in %USERPROFILE%\.fluid-dock, locked by Windows to this user. It is made, copied and restored with
# tools\signing-key.ps1 of that project. Never commit it.
param([Parameter(Mandatory)][string]$Notes, [switch]$Try)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Add-Type -AssemblyName System.Security
$key = [Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes("$env:USERPROFILE\.fluid-dock\update-key"), $null, 'CurrentUser')

$updater = Get-Content "$root\src\DynamicIsland\Updater.cs" -Raw
if (-not $updater.Contains("Maker = `"$([Convert]::ToBase64String([byte[]]$key[32..95]))`"")) { throw 'The key on this PC is not the one the app knows. Every app out there would refuse this version.' }
$repo = [regex]::Match($updater, 'Repo = "([^"]+)"').Groups[1].Value
$version = [regex]::Match((Get-Content "$root\src\DynamicIsland\DynamicIsland.csproj" -Raw), '<Version>(\d+\.\d+\.\d+)</Version>').Groups[1].Value
if (-not $repo -or -not $version) { throw 'No repository in Updater.cs, or no version like 1.2.3 in DynamicIsland.csproj.' }
if (-not $Try) {
    git -C $root fetch -q origin
    if ((git -C $root status --porcelain) -or (git -C $root rev-parse HEAD) -ne (git -C $root rev-parse origin/main)) { throw 'Commit and push first, so the release is what is on GitHub.' }
}

$to = "$root\dist\release"
& "$root\publish.ps1" -To $to
if ($LASTEXITCODE) { throw 'The build failed.' }
$exe = "$to\DynamicIsland.exe"
Remove-Item "$to\DynamicIsland-old.exe" -ErrorAction SilentlyContinue
if ((Get-Item $exe).VersionInfo.ProductVersion -notmatch "^$([regex]::Escape($version))(\+|$)") { throw "The exe is not version $version." }

# Nothing of this PC may be in a public file: neither the name of its user nor where the project is.
$found = Get-ChildItem "$root\src\DynamicIsland\obj\Release\net10.0-windows10.0.19041.0" -Recurse -Filter DynamicIsland.dll
if (-not $found) { throw 'There is no program to look through.' }
foreach ($file in $found) {
    $text = [Text.Encoding]::GetEncoding(28591).GetString([IO.File]::ReadAllBytes($file.FullName)).Replace([string][char]0, '') # without zeros, both kinds of text read the same
    if ($text.IndexOf($repo, [StringComparison]::Ordinal) -lt 0) { throw "The look through $($file.FullName) does not work." }
    foreach ($word in $env:USERNAME, $root) { if ($text.IndexOf($word, [StringComparison]::OrdinalIgnoreCase) -ge 0) { throw "$($file.FullName) contains $word." } }
}

$plain = New-Object Text.UTF8Encoding($false)
$sum = (Get-FileHash $exe -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$to\latest.json", ([ordered]@{ app = 'DynamicIsland'; version = $version; sha256 = $sum; notes = $Notes } | ConvertTo-Json), $plain)
$p = New-Object Security.Cryptography.ECParameters
$p.Curve = [Security.Cryptography.ECCurve+NamedCurves]::nistP256
$q = New-Object Security.Cryptography.ECPoint
$q.X = [byte[]]$key[32..63]; $q.Y = [byte[]]$key[64..95]
$p.Q = $q; $p.D = [byte[]]$key[0..31]
$signature = [Security.Cryptography.ECDsa]::Create($p).SignData([IO.File]::ReadAllBytes("$to\latest.json"), [Security.Cryptography.HashAlgorithmName]::SHA256)
[IO.File]::WriteAllText("$to\latest.json.sig", [Convert]::ToBase64String($signature), $plain)
[IO.File]::WriteAllText("$to\notes.md", "$Notes`n`nThe exe has no Windows code signature, so Windows may show a warning the first time. Its SHA-256 is:`n`n``````n$sum`n``````n", $plain)
Copy-Item "$root\LICENSE" "$to\LICENSE.txt"
Copy-Item "$root\THIRD-PARTY-NOTICES.md" "$to\THIRD-PARTY-NOTICES.txt"
Write-Host "Dynamic Island $version, sha256 $sum"
if ($Try) { Write-Host 'Nothing was published.'; exit 0 }
gh release create "v$version" $exe "$to\latest.json" "$to\latest.json.sig" "$to\LICENSE.txt" "$to\THIRD-PARTY-NOTICES.txt" --repo $repo --target main --title "Dynamic Island $version" --notes-file "$to\notes.md"
if ($LASTEXITCODE) { throw 'GitHub did not take the release.' }
