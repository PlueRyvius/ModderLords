# The in-game modules players install as well as servers: what each is made of, how it is built, and the check that its
# version went up with its code. Dot-sourced by package-release.ps1 (which ships them all) and package-compat-release.ps1
# (which releases one on its own). Needs the game, Harmony and the Bannerlord Coop Workshop items installed.
$repo = Split-Path $PSScriptRoot -Parent
$compatIndex = 'src/ModderLords.Core/compat-releases.json'

$CompatModules = @(
    @{ Id = 'ModderLords.Compat'; Manifest = 'src/ModderLords.CompatSync/_Module/SubModule.xml'
       Sources = @('src/ModderLords.CompatSync', 'src/ModderLords.CompatSync.Coop', 'src/ModderLords.Operations', 'src/Shared') },
    # The standalone co-op compat modules, which the launcher adds after their mods and installs for players
    # (LaunchSession.CompanionModules). Projects: the module, then any Coop adapter it loads by hand (built into the same
    # folder). Dlls: what ships. Bellum's .Net part (player agency, built against Coop) is a sibling folder; without it
    # Bellum's player agency stays off (1.10.0 shipped without it).
    @{ Id = 'BellumCivile.CoopCompat'; Manifest = 'coop-compat/BellumCivileCoopCompat/SubModule.xml'
       Sources = @('coop-compat/BellumCivileCoopCompat', 'coop-compat/BellumCivileCoopCompat.Net')
       Folder = 'BellumCivileCoopCompat'
       Projects = @('BellumCivileCoopCompat.csproj', '..\BellumCivileCoopCompat.Net\BellumCivileCoopCompat.Net.csproj')
       Dlls = @('BellumCivile.CoopCompat.dll', 'BellumCivile.CoopCompat.Net.dll') },
    @{ Id = 'BetterEconomy.CoopCompat'; Manifest = 'coop-compat/BetterEconomyCoopCompat/SubModule.xml'
       Sources = @('coop-compat/BetterEconomyCoopCompat')
       Folder = 'BetterEconomyCoopCompat'
       Projects = @('BetterEconomyCoopCompat.csproj', 'Coop\BetterEconomyCoopCompat.Coop.csproj')
       Dlls = @('BetterEconomy.CoopCompat.dll', 'BetterEconomy.CoopCompat.Coop.dll') }
)

function Get-ManifestVersion([string]$Xml) { if ($Xml -match '<Version value="([^"]+)"') { $Matches[1] } }

function Get-CompatVersion($Module) { Get-ManifestVersion (Get-Content (Join-Path $repo $Module.Manifest) -Raw) }

# The releases already listed for a module, oldest first as they are in the file. Its // comments are dropped for
# Windows PowerShell 5.1, which cannot read them.
function Get-CompatReleases($Module) {
    $text = (Get-Content (Join-Path $repo $compatIndex) | Where-Object { $_ -notmatch '^\s*//' }) -join "`n"
    @(($text | ConvertFrom-Json).releases | Where-Object { $_ -and $_.module -eq $Module.Id })
}

# Players' launchers replace a module only when its version goes up, and Coop lets a player join when the versions match.
# So two builds under one number are the worst case: refuse code that changed while the number stayed put, since the last
# app release and since every release of the module on its own.
function Assert-CompatVersionBumped($Module, [string]$NotTag = 'none') {
    $now = Get-CompatVersion $Module
    $since = @()
    $tag = git -C $repo describe --tags --abbrev=0 --match 'v*' --exclude $NotTag HEAD 2>$null
    if ($LASTEXITCODE -eq 0 -and $tag) {
        $before = Get-ManifestVersion ((git -C $repo show "${tag}:$($Module.Manifest)" 2>$null) -join "`n")
        $since += @{ Ref = $tag; Version = $before }
    }
    foreach ($r in Get-CompatReleases $Module) { $since += @{ Ref = $r.commit; Version = $r.version } }
    foreach ($s in $since | Where-Object { $_.Version -eq $now }) {
        git -C $repo cat-file -e "$($s.Ref)^{commit}" 2>$null
        if ($LASTEXITCODE -ne 0) { throw "$($Module.Id) $now was released from $($s.Ref), which is not in this clone. Run git fetch origin first." }
        git -C $repo diff --quiet $s.Ref HEAD -- $Module.Sources
        if ($LASTEXITCODE -ne 0) { throw "$($Module.Id) code changed since $($s.Ref) but $($Module.Manifest) is still $now. Bump its Version value first." }
    }
}

# A module folder holds build outputs from the source tree, which collect leftovers: a win-x64 subfolder from a
# self-contained build, or DLLs under a name used before a rename. The name is matched anywhere, not only at the start:
# DedicatedServer.ModularCoopCompat.dll went past a prefix match once.
function Clear-ModuleLeftovers([string]$Folder) {
    Get-ChildItem $Folder -Recurse -Filter *.pdb | Remove-Item -Force
    Get-ChildItem $Folder -Recurse -Directory | Where-Object { $_.Name -eq 'win-x64' } | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
    Get-ChildItem $Folder -Recurse -Filter *.json | Where-Object { $_.Name -match 'deps|runtimeconfig' } | Remove-Item -Force -ErrorAction SilentlyContinue
    # The host's: written beside the module at every launch from a dev build.
    Get-ChildItem $Folder -Recurse -Filter recipes.json | Remove-Item -Force -ErrorAction SilentlyContinue
    $stale = Get-ChildItem $Folder -Recurse -File | Where-Object { $_.Name -like '*ModularCoop*' }
    if ($stale) { throw "Stale pre-rename build output in $Folder ($($stale.Name -join ', ')). Delete the _Module bin folders and rebuild." }
}

# Builds a module and puts what ships in $Destination, a folder that does not exist yet.
function Build-CompatModule($Module, [string]$Destination) {
    if ($Module.Id -eq 'ModderLords.Compat') {
        dotnet build (Join-Path $repo 'src\ModderLords.CompatSync\ModderLords.CompatSync.csproj') -c Release | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "compat sync build failed" }
        # The Coop-touching adapter. CI builds the app without it on purpose (no workshop item on a runner), but a
        # RELEASE must never ship without it: settings sync would silently do nothing on every server it reached.
        dotnet build (Join-Path $repo 'src\ModderLords.CompatSync.Coop\ModderLords.CompatSync.Coop.csproj') -c Release | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "compat sync adapter build failed (needs the Bannerlord Coop workshop item, or -p:CoopRefDir=...)" }
        $adapter = Join-Path $repo 'src\ModderLords.CompatSync\_Module\bin\Win64_Shipping_Client\ModderLords.CompatSync.Coop.dll'
        if (-not (Test-Path $adapter)) { throw "ModderLords.CompatSync.Coop.dll was not produced; a release cannot ship without the settings-sync adapter." }
        New-Item -ItemType Directory -Path $Destination -Force | Out-Null
        Copy-Item (Join-Path $repo 'src\ModderLords.CompatSync\_Module\*') $Destination -Recurse -Force
    }
    else {
        $src = Join-Path $repo "coop-compat\$($Module.Folder)"
        $bin = Join-Path $src 'bin\Release'
        foreach ($project in $Module.Projects) {
            dotnet build (Join-Path $src $project) -c Release -o $bin | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "$($Module.Id) build failed ($project; it needs the game, Harmony and, for an adapter, the Coop workshop items installed)" }
        }
        foreach ($side in 'Win64_Shipping_Client', 'Win64_Shipping_Server') {
            New-Item -ItemType Directory -Path (Join-Path $Destination "bin\$side") -Force | Out-Null
            foreach ($dll in $Module.Dlls) { Copy-Item (Join-Path $bin $dll) (Join-Path $Destination "bin\$side") -Force }
        }
        Copy-Item (Join-Path $src 'SubModule.xml'), (Join-Path $src 'README.txt') $Destination -Force
    }
    Clear-ModuleLeftovers $Destination
}
