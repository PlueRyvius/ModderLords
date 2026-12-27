# Packages one compat module as a release of its own, and prints its entry for compat-releases.json.
# Publishes nothing: docs/RELEASING.md, "Compat files on their own", has the steps after it.
# Usage: .\scripts\package-compat-release.ps1 -Module ModderLords.Compat -MinModderLords 1.27.0 [-Test] [-Notes "..."]
param(
    [Parameter(Mandatory = $true)][string]$Module,
    # The oldest ModderLords this build works with: the launcher starts the module and talks to it.
    [Parameter(Mandatory = $true)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$MinModderLords,
    [switch]$Test,
    [string]$Notes)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'compat-modules.ps1')
$m = $CompatModules | Where-Object { $_.Id -eq $Module }
if (-not $m) { throw "$Module is not released on its own. One of: $($CompatModules.Id -join ', ')." }

# The entry names the commit, so what is packaged has to be what is committed.
$dirty = git -C $repo status --porcelain -- $m.Sources
if ($dirty) { throw "Commit these first; the release names the commit it was built from:`n$($dirty -join "`n")" }

# And committed where it lasts: a pull request's own commits are gone once it is squashed, and later version checks
# compare with this one.
git -C $repo merge-base --is-ancestor HEAD origin/main
if ($LASTEXITCODE -ne 0) {
    if (-not $Test) { throw "HEAD is not on origin/main. Release from main (git fetch origin, then check out origin/main), or pass -Test for a test build." }
    Write-Warning 'HEAD is not on origin/main. Fine for trying a build here; do not list it in the index.'
}

$version = Get-CompatVersion $m
Assert-CompatVersionBumped $m
$listed = @(Get-CompatReleases $m)
if ($listed | Where-Object { $_.version -eq $version }) { throw "$Module $version is already listed. Bump the Version value in $($m.Manifest) first." }
$number = { param($v) [version]$v.TrimStart('v') }
$newer = @($listed | Where-Object { (& $number $_.version) -gt (& $number $version) })
if ($newer) { throw "$Module $($newer[-1].version) is already listed and is newer than $version." }

$name = "$Module-$version"
$out = Join-Path $repo "artifacts\compat\$name"
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
Build-CompatModule $m (Join-Path $out $Module)
$zip = "$out.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($out, $zip)

$entry = [ordered]@{
    module = $Module; version = $version
    gitHub = [ordered]@{
        repo = 'PlueRyvius/ModderLords-Compat'; tag = $name; asset = "$name.zip"
        sha256 = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLower(); size = (Get-Item $zip).Length
    }
    minModderLords = $MinModderLords
    commit = (git -C $repo rev-parse HEAD); date = (Get-Date -Format 'yyyy-MM-dd')
}
if ($Test) { $entry.test = $true }
if ($Notes) { $entry.notes = $Notes }
Write-Host "`nPackage: $zip`nEntry for $compatIndex, once the release is up:`n"
$entry | ConvertTo-Json -Depth 4
