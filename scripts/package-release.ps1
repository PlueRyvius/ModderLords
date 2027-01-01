# Builds a self-contained win-x64 release zip: app + hook + README + roadmap.
# Usage: .\scripts\package-release.ps1 -Version 0.3.0 [-DocsChecked]
param([Parameter(Mandatory = $true)][string]$Version, [switch]$DocsChecked)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent

# The version lives in Directory.Build.props so every build reports it, dev builds included. Refuse to package a
# different number rather than shipping a zip whose title bar disagrees with its release tag.
$propsPath = Join-Path $root 'Directory.Build.props'
# Directory.Build.props has several PropertyGroups now, so this dotted path yields one entry per group and
# most of them are empty. Take the one that is actually set.
$declared = ([xml](Get-Content $propsPath)).Project.PropertyGroup.VersionPrefix | Where-Object { $_ } | Select-Object -First 1
if ($declared -ne $Version) {
    throw "Directory.Build.props says $declared but you asked to package $Version. Bump VersionPrefix first (one line, then commit it)."
}

# The in-game modules players install, how each is built and the check that its version went up with its code. Shared with
# package-compat-release.ps1, which releases one of them on its own.
. (Join-Path $PSScriptRoot 'compat-modules.ps1')
foreach ($m in $CompatModules) { Assert-CompatVersionBumped $m "v$Version" }
$previousTag = git -C $root describe --tags --abbrev=0 --match 'v*' --exclude "v$Version" HEAD 2>$null
if ($LASTEXITCODE -eq 0 -and $previousTag) {
    # The overview of every feature goes stale one release at a time, so a release that changed the app or the in-game
    # modules has to touch it, or say with -DocsChecked that nothing in it needed to change (docs/RELEASING.md step 2a).
    $howItWorks = 'docs/HOW-IT-WORKS.md'
    git -C $root diff --quiet $previousTag HEAD -- (@('src/ModderLords.App', 'src/ModderLords.Coop', 'src/ModderLords.Compat') + $CompatModules.Sources)
    $featuresChanged = $LASTEXITCODE -ne 0
    git -C $root diff --quiet $previousTag HEAD -- $howItWorks
    $docsChanged = $LASTEXITCODE -ne 0
    if ($featuresChanged -and -not $docsChanged -and -not $DocsChecked) {
        throw "The app or the in-game modules changed since $previousTag but $howItWorks did not. Update it for this release's features, or pass -DocsChecked if nothing in it needs to change."
    }
}
$out = Join-Path $root "artifacts\ModderLords-$Version"
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory -Path $out | Out-Null

# The hook is loaded into the engine (net6.0); build it first so the app's CopyHook target finds it.
dotnet build (Join-Path $root 'src\ModderLords.Hook\ModderLords.Hook.csproj') -c Release
if ($LASTEXITCODE -ne 0) { throw "hook build failed" }

dotnet publish (Join-Path $root 'src\ModderLords.App\ModderLords.App.csproj') -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none `
    -p:Version=$Version -o $out
if ($LASTEXITCODE -ne 0) { throw "publish failed" }

# Anything the exe cannot swallow goes in a folder rather than beside it. The hook must stay a real file:
# the ENGINE loads it through DOTNET_STARTUP_HOOKS, in its own process, so it can never live inside our exe.
$binOut = Join-Path $out 'bin'
New-Item -ItemType Directory -Path $binOut -Force | Out-Null
Copy-Item (Join-Path $root 'src\ModderLords.Hook\bin\Release\net6.0\ModderLords.Hook.dll') $binOut -Force
# The curated compat database and the verified profiles are Content items of Core; publish carries them next to the exe. Copy as a belt-and-braces.
$dataOut = Join-Path $out 'data'
New-Item -ItemType Directory -Path $dataOut -Force | Out-Null
Copy-Item (Join-Path $root 'src\ModderLords.Core\compat-db.json') $dataOut -Force
Copy-Item (Join-Path $root 'src\ModderLords.Core\verified-profiles.json') $dataOut -Force
Copy-Item (Join-Path $root 'src\ModderLords.Core\compat-releases.json') $dataOut -Force
Copy-Item (Join-Path $root 'src\ModderLords.Core\live-servers.json') $dataOut -Force
# Publish also drops it beside the exe as a Core content item; one copy is enough, and data\ is the one we read.
Remove-Item (Join-Path $out 'compat-db.json'), (Join-Path $out 'verified-profiles.json'), (Join-Path $out 'compat-releases.json'), (Join-Path $out 'live-servers.json') -Force -ErrorAction SilentlyContinue

# The Compat module (net472, loaded by the engine) ships under compat\ next to the exe.
dotnet build (Join-Path $root 'src\ModderLords.Compat\ModderLords.Compat.csproj') -c Release
if ($LASTEXITCODE -ne 0) { throw "compat build failed" }
$compatOut = Join-Path $out 'compat\DedicatedServer.ModderLordsCompat'
New-Item -ItemType Directory -Path $compatOut -Force | Out-Null
Copy-Item (Join-Path $root 'src\ModderLords.Compat\_Module\*') $compatOut -Recurse -Force
Get-ChildItem $compatOut -Recurse -Filter *.pdb | Remove-Item -Force

# The modules players install too, each of which can also be released on its own.
foreach ($m in $CompatModules) { Build-CompatModule $m (Join-Path $out "compat\$($m.Id)") }

# Test modules' own step DLLs (the Tests tab looks for them in compat\ beside the exe). Bellum's and Fourberie's read their mod by
# reflection and build everywhere; the others are built only where their mod is installed (Directory.Build.props),
# so say which ship rather than fail on a PC without one of those mods.
foreach ($m in 'Bellum', 'Fourberie', 'Retinues', 'Smithing', 'Taom') {
    $dll = Join-Path $root "src\ModderLords.Tests.$m\bin\Release\ModderLords.Tests.$m.dll"
    if (Test-Path $dll) { Copy-Item $dll (Join-Path $out 'compat') -Force; Write-Host "test module steps: ModderLords.Tests.$m.dll" }
    else { Write-Warning "test module steps: ModderLords.Tests.$m.dll was not built (its mod is not installed here); the release's Tests tab will say so" }
}

Clear-ModuleLeftovers $compatOut
# Mods dropped on ModderLords are kept in a Mods folder beside the exe. An update unpacks the release zip over the app
# folder, so a Mods folder in the zip could overwrite a user's store; nothing should ever put one there.
if (Test-Path (Join-Path $out 'Mods')) { throw "The release folder has a Mods folder ($out\Mods). Mods is the user's mod store and must never ship." }
Copy-Item (Join-Path $root 'README.md') (Join-Path $out 'README.txt') -Force
$docsOut = Join-Path $out 'docs'
New-Item -ItemType Directory -Path $docsOut -Force | Out-Null
Copy-Item (Join-Path $root 'docs\ROADMAP.md') $docsOut -Force

# The README shows the app rather than only describing it, so its images travel with it. Two copies ship at different
# depths - README.txt at the root, docs\README.md one level down - so a single relative path cannot serve both; the
# docs copy gets its image paths rewritten. A reference the zip cannot carry fails the build instead of shipping a
# README full of broken images.
$readme = Get-Content (Join-Path $root 'README.md') -Raw
$refs = [regex]::Matches($readme, '!\[[^\]]*\]\((?<p>[^)]+)\)') | ForEach-Object { $_.Groups['p'].Value } | Sort-Object -Unique
$missing = @($refs | Where-Object { -not (Test-Path (Join-Path $root $_)) })
if ($missing.Count) { throw "README references images not in the repository: $($missing -join ', ')" }
$imagesSrc = Join-Path $root 'docs\images'
if (Test-Path $imagesSrc) {
    $imagesOut = Join-Path $docsOut 'images'
    New-Item -ItemType Directory -Path $imagesOut -Force | Out-Null
    Copy-Item (Join-Path $imagesSrc '*') $imagesOut -Recurse -Force
}
($readme -replace 'docs/images/', 'images/') | Set-Content (Join-Path $docsOut 'README.md') -Encoding utf8 -NoNewline
foreach ($r in $refs) {
    if (-not (Test-Path (Join-Path $out $r))) { throw "README.txt would have a broken image: $r" }
    $inDocs = $r -replace '^docs/images/', 'images/'
    if (-not (Test-Path (Join-Path $docsOut $inDocs))) { throw "docs\README.md would have a broken image: $inDocs" }
}
# The world-generation records are maintainer evidence full of diagnostic commands a host must NOT run. They stay in
# the repository; a zip handed to players and hosts carries only what they should follow.
if (Test-Path (Join-Path $root 'LICENSE')) { Copy-Item (Join-Path $root 'LICENSE') $out -Force }
if (Test-Path (Join-Path $root 'THIRD-PARTY-NOTICES.md')) { Copy-Item (Join-Path $root 'THIRD-PARTY-NOTICES.md') $docsOut -Force }

# Leftovers a self-contained publish drops beside the exe that no player needs.
Get-ChildItem $out -File | Where-Object { $_.Extension -eq '.pdb' -or $_.Name -eq 'createdump.exe' } | Remove-Item -Force

# The point of all the above: if the top level ever fills back up with loose files, fail loudly.
$loose = @(Get-ChildItem $out -File)
if ($loose.Count -gt 4) {
    throw "Release root has $($loose.Count) loose files; it should be the exe plus a couple of documents. Put new files in a folder. ($($loose.Name -join ', '))"
}

$zip = "$out.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path "$out\*" -DestinationPath $zip
Write-Host "Release package: $zip"
