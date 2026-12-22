# SPDX-FileCopyrightText: 2026 RepoShelf contributors
# SPDX-License-Identifier: GPL-3.0-or-later
#
# Builds a release: tests, the single-file program (self-contained, nothing else to install), SHA256SUMS and the
# release manifest (release.json) that the self-update checks. The manifest is signed separately with the release key
# (kept outside the repository): see CONTRIBUTING.md, "Releases".
#
#   powershell -ExecutionPolicy Bypass -File tools/build-release.ps1 [-SkipTests]
param([switch]$SkipTests)
$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root

[xml]$props = Get-Content (Join-Path $root 'Directory.Build.props')
$version = $props.Project.PropertyGroup.Version | Select-Object -First 1
if (-not $version) { throw 'Version not found in Directory.Build.props' }
$tag = "v$version"
$dist = Join-Path $root 'dist'
if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
New-Item -ItemType Directory $dist | Out-Null

if (-not $SkipTests) {
    & python -X utf8 -I tools/check_strings.py
    if ($LASTEXITCODE -ne 0) { throw 'check_strings.py failed' }
    & dotnet test RepoShelf.Windows.slnx -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw 'tests failed' }
}

$files = @()
foreach ($rid in @('win-x64')) {
    $arch = $rid.Split('-')[1]
    $out = Join-Path $root "artifacts\publish\$rid"
    & dotnet publish src/RepoShelf.App/RepoShelf.App.csproj -c Release -r $rid -o $out --nologo
    if ($LASTEXITCODE -ne 0) { throw "publish $rid failed" }
    & python -X utf8 -I tools/check_bundle.py (Join-Path $out 'RepoShelf.exe')
    if ($LASTEXITCODE -ne 0) { throw 'check_bundle.py failed' }
    $name = "RepoShelf-Windows-$version-$arch.exe"
    Copy-Item (Join-Path $out 'RepoShelf.exe') (Join-Path $dist $name)
    $file = Get-Item (Join-Path $dist $name)
    $sha = (Get-FileHash $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $files += [ordered]@{ name = $name; arch = $arch; size = $file.Length; sha256 = $sha }
}

# SHA256SUMS (sha256sum format) and the manifest, both with LF line endings.
$sums = ($files | ForEach-Object { "$($_.sha256)  $($_.name)" }) -join "`n"
[IO.File]::WriteAllText((Join-Path $dist 'SHA256SUMS'), "$sums`n", (New-Object Text.UTF8Encoding $false))
$manifest = [ordered]@{ format = 1; product = 'reposhelf-windows'; version = $version; tag = $tag; files = $files }
$json = ($manifest | ConvertTo-Json -Depth 5) -replace "`r`n", "`n"
[IO.File]::WriteAllText((Join-Path $dist 'release.json'), "$json`n", (New-Object Text.UTF8Encoding $false))
Copy-Item (Join-Path $root 'THIRD_PARTY_NOTICES.md') $dist -ErrorAction SilentlyContinue

Write-Output "Release $tag in $dist :"
Get-ChildItem $dist | ForEach-Object { Write-Output ("  {0,-40} {1,12:N0} bytes" -f $_.Name, $_.Length) }
Write-Output 'Next: sign release.json with the release key (release.json.sig), then attach all files to the GitHub release.'
