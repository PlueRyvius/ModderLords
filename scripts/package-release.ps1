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

# Players' launchers replace the client ModderLords.Compat only when its SubModule.xml version goes up (or its files
# differ at the same version). That version is bumped by hand, so refuse a release whose module code changed since the
# last tag while the number stayed put: the players who most need the fix would be the last to get it.
$syncModuleXml = 'src/ModderLords.CompatSync/_Module/SubModule.xml'
$syncModuleSources = @('src/ModderLords.CompatSync', 'src/ModderLords.CompatSync.Coop', 'src/ModderLords.CompatSync.CoopApi', 'src/ModderLords.Operations', 'src/Shared')
$previousTag = git -C $root describe --tags --abbrev=0 --match 'v*' --exclude "v$Version" HEAD 2>$null
if ($LASTEXITCODE -eq 0 -and $previousTag) {
    git -C $root diff --quiet $previousTag HEAD -- $syncModuleSources
    $codeChanged = $LASTEXITCODE -ne 0
    $versionOf = { param($xml) if ($xml -match '<Version value="([^"]+)"') { $Matches[1] } }
    $before = & $versionOf ((git -C $root show "${previousTag}:$syncModuleXml") -join "`n")
    $now = & $versionOf (Get-Content (Join-Path $root $syncModuleXml) -Raw)
    if ($codeChanged -and $before -eq $now) {
        throw "ModderLords.Compat code changed since $previousTag but $syncModuleXml is still $now. Bump its Version value first."
    }
    # The overview of every feature goes stale one release at a time, so a release that changed the app or the in-game
    # modules has to touch it, or say with -DocsChecked that nothing in it needed to change (docs/RELEASING.md step 2a).
    $howItWorks = 'docs/HOW-IT-WORKS.md'
    git -C $root diff --quiet $previousTag HEAD -- (@('src/ModderLords.App', 'src/ModderLords.Coop', 'src/ModderLords.Compat', 'coop-compat') + $syncModuleSources)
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
# Publish also drops it beside the exe as a Core content item; one copy is enough, and data\ is the one we read.
Remove-Item (Join-Path $out 'compat-db.json'), (Join-Path $out 'verified-profiles.json') -Force -ErrorAction SilentlyContinue

# The Compat module (net472, loaded by the engine) ships under compat\ next to the exe.
dotnet build (Join-Path $root 'src\ModderLords.Compat\ModderLords.Compat.csproj') -c Release
if ($LASTEXITCODE -ne 0) { throw "compat build failed" }
$compatOut = Join-Path $out 'compat\DedicatedServer.ModderLordsCompat'
New-Item -ItemType Directory -Path $compatOut -Force | Out-Null
Copy-Item (Join-Path $root 'src\ModderLords.Compat\_Module\*') $compatOut -Recurse -Force
Get-ChildItem $compatOut -Recurse -Filter *.pdb | Remove-Item -Force

# The shared client+server sync module (players copy this one into their game's Modules folder).
dotnet build (Join-Path $root 'src\ModderLords.CompatSync\ModderLords.CompatSync.csproj') -c Release
if ($LASTEXITCODE -ne 0) { throw "compat sync build failed" }
# The Coop-touching adapter. CI builds the app without it on purpose (no workshop item on a runner), but a
# RELEASE must never ship without it: settings sync would silently do nothing on every server it reached.
dotnet build (Join-Path $root 'src\ModderLords.CompatSync.Coop\ModderLords.CompatSync.Coop.csproj') -c Release
if ($LASTEXITCODE -ne 0) { throw "compat sync adapter build failed (needs the Bannerlord Coop workshop item, or -p:CoopRefDir=...)" }
$adapter = Join-Path $root 'src\ModderLords.CompatSync\_Module\bin\Win64_Shipping_Client\ModderLords.CompatSync.Coop.dll'
if (-not (Test-Path $adapter)) { throw "ModderLords.CompatSync.Coop.dll was not produced; a release cannot ship without the settings-sync adapter." }
# The same adapter for a Coop with Coop.Api.dll (after 0.1.9). A release without it loses all co-op support for everyone
# whose Coop has updated.
dotnet build (Join-Path $root 'src\ModderLords.CompatSync.CoopApi\ModderLords.CompatSync.CoopApi.csproj') -c Release
if ($LASTEXITCODE -ne 0) { throw "compat sync adapter build for the newer Coop failed (needs a Coop with Coop.Api.dll: -p:CoopApiRefDir=... or `$env:CoopApiRefDir)" }
$apiAdapter = Join-Path $root 'src\ModderLords.CompatSync\_Module\bin\Win64_Shipping_Client\ModderLords.CompatSync.CoopApi.dll'
if (-not (Test-Path $apiAdapter)) { throw "ModderLords.CompatSync.CoopApi.dll was not produced; a release cannot ship without the adapter for the newer Coop." }
$syncOut = Join-Path $out 'compat\ModderLords.Compat'
New-Item -ItemType Directory -Path $syncOut -Force | Out-Null
Copy-Item (Join-Path $root 'src\ModderLords.CompatSync\_Module\*') $syncOut -Recurse -Force
Get-ChildItem $syncOut -Recurse -Filter *.pdb | Remove-Item -Force

# Test modules' own step DLLs (the Tests tab looks for them in compat\ beside the exe). Bellum's reads its mod by
# reflection and builds everywhere; the others are built only where their mod is installed (Directory.Build.props),
# so say which ship rather than fail on a PC without one of those mods.
foreach ($m in 'Bellum', 'Retinues', 'Smithing', 'Taom') {
    $dll = Join-Path $root "src\ModderLords.Tests.$m\bin\Release\ModderLords.Tests.$m.dll"
    if (Test-Path $dll) { Copy-Item $dll (Join-Path $out 'compat') -Force; Write-Host "test module steps: ModderLords.Tests.$m.dll" }
    else { Write-Warning "test module steps: ModderLords.Tests.$m.dll was not built (its mod is not installed here); the release's Tests tab will say so" }
}

# The standalone co-op compat modules (coop-compat\), which the launcher adds after their mods and installs for players
# (LaunchSession.CompanionModules). Each builds against the local game install, like the community repo's modules.
# Projects: the module, then any Coop adapter it loads by hand (built into the same folder): once for Coop 0.1.9 (CoopRefDir) and once for a Coop with
# Coop.Api.dll (CoopApiRefDir). Dlls: what ships.
$companionModules = @(
    # The .Net part (player agency, built against Coop) is a sibling folder; the module loads it by hand
    # (Agency.NetAssembly). Without it Bellum's player agency stays off (1.10.0 shipped without it).
    @{ Folder = 'BellumCivileCoopCompat'; Id = 'BellumCivile.CoopCompat'
       Projects = @('BellumCivileCoopCompat.csproj', '..\BellumCivileCoopCompat.Net\BellumCivileCoopCompat.Net.csproj',
           '..\BellumCivileCoopCompat.NetApi\BellumCivileCoopCompat.NetApi.csproj')
       Dlls = @('BellumCivile.CoopCompat.dll', 'BellumCivile.CoopCompat.Net.dll', 'BellumCivile.CoopCompat.NetApi.dll') },
    @{ Folder = 'BetterEconomyCoopCompat'; Id = 'BetterEconomy.CoopCompat'
       Projects = @('BetterEconomyCoopCompat.csproj', 'Coop\BetterEconomyCoopCompat.Coop.csproj', 'CoopApi\BetterEconomyCoopCompat.CoopApi.csproj')
       Dlls = @('BetterEconomy.CoopCompat.dll', 'BetterEconomy.CoopCompat.Coop.dll', 'BetterEconomy.CoopCompat.CoopApi.dll') }
)
foreach ($c in $companionModules) {
    $src = Join-Path $root "coop-compat\$($c.Folder)"
    $bin = Join-Path $src 'bin\Release'
    foreach ($project in $c.Projects) {
        dotnet build (Join-Path $src $project) -c Release -o $bin
        if ($LASTEXITCODE -ne 0) { throw "$($c.Id) build failed ($project; it needs the game, Harmony and, for an adapter, the Coop workshop items installed)" }
    }
    $cOut = Join-Path $out "compat\$($c.Id)"
    foreach ($side in 'Win64_Shipping_Client', 'Win64_Shipping_Server') {
        New-Item -ItemType Directory -Path (Join-Path $cOut "bin\$side") -Force | Out-Null
        foreach ($dll in $c.Dlls) { Copy-Item (Join-Path $bin $dll) (Join-Path $cOut "bin\$side") -Force }
    }
    Copy-Item (Join-Path $src 'SubModule.xml'), (Join-Path $src 'README.txt') $cOut -Force
}

# The _Module output dirs are source-tree build outputs that accumulate leftovers (e.g. a win-x64 RID subfolder
# from a self-contained build, or DLLs under the pre-rename names). The stale-name check below matches ModularCoop
# ANYWHERE in the file name, not just at the start: the old server module was DedicatedServer.ModularCoopCompat.dll,
# which a prefix match sailed straight past and shipped in the v0.9.0 zip on the first attempt.
# from a self-contained build). A Bannerlord module only wants the flat Win64_Shipping_* bins, so strip the rest.
foreach ($m in @($compatOut, $syncOut)) {
    Get-ChildItem $m -Recurse -Directory | Where-Object { $_.Name -eq 'win-x64' } | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
    Get-ChildItem $m -Recurse -Filter *.json | Where-Object { $_.Name -match 'deps|runtimeconfig' } | Remove-Item -Force -ErrorAction SilentlyContinue
    Get-ChildItem $m -Recurse -Filter recipes.json | Remove-Item -Force -ErrorAction SilentlyContinue
    # These are source-tree outputs, so a rename leaves the old assemblies sitting next to the new ones and they
    # get packaged. A module folder holding a DLL its SubModule.xml never mentions is at best confusing.
    $stale = Get-ChildItem $m -Recurse -File | Where-Object { $_.Name -like '*ModularCoop*' }
    if ($stale) { throw "Stale pre-rename build output in $m ($($stale.Name -join ', ')). Delete the _Module bin folders and rebuild." }
}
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
