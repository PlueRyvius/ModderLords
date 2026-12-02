<#
.SYNOPSIS
    Counts the Claude tokens spent on ModderLords and on each mod made to work with Coop, for the app's Thank you tab.

.DESCRIPTION
    Reads the local Claude Code transcripts (~\.claude\projects\<project>\<session>.jsonl, plus each session's
    subagent transcripts under <project>\<session>\) and sums the `usage` block of every assistant message: input,
    output, cache read and cache creation tokens. Claude Code writes one transcript line per content block, all
    carrying the same message id and usage, so each message id is counted once (across every file, which also stops a
    forked session from counting its parent's history twice).

    Each session is attributed to one group:
      1. Only sessions whose working folder is ModderLords (or one of its worktrees) or a mod's own folder count at
         all; scratch workspaces and other projects are skipped.
      2. A session whose title matches $Excluded (unrelated chats started in the ModderLords folder) is skipped.
      3. The first group whose pattern matches the working folder, then the session title, wins.
      4. A title that names ModderLords (and no mod) is ModderLords.
      5. Otherwise, if the session's first prompt names exactly one mod, that mod.
      6. Otherwise ModderLords.

    The output is the JSON file the app embeds (src\ModderLords.Core\ThankYou\claude-tokens.json). It holds only
    totals per group: no paths, titles or prompts, because it ships to every user.

    Runs on Windows PowerShell 5.1 and PowerShell 7. Re-run it, check the -ListSessions table, and commit the JSON.

.PARAMETER ProjectsDir
    The Claude Code projects folder. Defaults to ~\.claude\projects.

.PARAMETER OutFile
    Where to write the JSON. Defaults to the file the app embeds.

.PARAMETER ListSessions
    Also print every counted or skipped session with its group, so the attribution can be checked by eye.

.PARAMETER Partial
    Mark the numbers as covering only some of the machines the work was done on (shown on the tab). On by default,
    because the work is spread over several PCs; pass -Partial:$false after merging every machine's transcripts.
#>
[CmdletBinding()]
param(
    [string]$ProjectsDir = (Join-Path $env:USERPROFILE '.claude\projects'),
    [string]$OutFile,
    [switch]$ListSessions,
    [bool]$Partial = $true
)

$ErrorActionPreference = 'Stop'
# Windows PowerShell 5.1 has no $PSScriptRoot while binding parameter defaults.
if (-not $OutFile) { $OutFile = Join-Path $PSScriptRoot '..\..\src\ModderLords.Core\ThankYou\claude-tokens.json' }

# Working folders that are ModderLords work at all. Everything else (other projects, scratch workspaces) is skipped.
$InScopeFolder = '(?i)\\Modderlords|\\Bannerlord Mods\\|retinues|smithing|warehouse|bellum|taom|coodsz|fourberie'

# Unrelated chats that happened to be started in the ModderLords folder.
$Excluded = '(?i)radon|orchestra|persistent memory|calculator|^say test$'

# Display order on the tab, and the patterns that pick each group. ModderLords itself is the fallback.
$Groups = [ordered]@{
    'ModderLords'                     = $null
    'Retinues'                        = '(?i)retinue'
    'Modular Smithing 2'              = '(?i)modular ?smithing|\bMS2\b|ballista|smithing'
    'Modular Warehouses +'            = '(?i)warehouse'
    'TAOM'                            = '(?i)\bTAOM\b'
    'Bellum Civile'                   = '(?i)bellum'
    'Fourberie'                       = '(?i)fou?r?berie'
    'Compat records'                  = '(?i)coodsz|ModKingdomDecisions|compat record'
}

function Find-Group([string]$text) {
    if ([string]::IsNullOrEmpty($text)) { return $null }
    foreach ($name in $Groups.Keys) {
        $pattern = $Groups[$name]
        if ($pattern -and $text -match $pattern) { return $name }
    }
    return $null
}

function Find-OnlyGroup([string]$text) {
    if ([string]::IsNullOrEmpty($text)) { return $null }
    $hits = @($Groups.Keys | Where-Object { $Groups[$_] -and $text -match $Groups[$_] })
    if ($hits.Count -eq 1) { return $hits[0] }
    return $null
}

$reId        = [regex]'"id":"(msg_[A-Za-z0-9_]+)"'
$reInput     = [regex]'"input_tokens":(\d+)'
$reOutput    = [regex]'"output_tokens":(\d+)'
$reCacheRead = [regex]'"cache_read_input_tokens":(\d+)'
$reCacheMake = [regex]'"cache_creation_input_tokens":(\d+)'
$reCwd       = [regex]'"cwd":"((?:[^"\\]|\\.)*)"'
$reTitle     = [regex]'"(?:customTitle|aiTitle)":"((?:[^"\\]|\\.)*)"'
$reText      = [regex]'"text":"((?:[^"\\]|\\.)*)"|"content":"((?:[^"\\]|\\.)*)"'

function Get-Number([regex]$re, [string]$s) {
    $m = $re.Match($s)
    if ($m.Success) { return [long]$m.Groups[1].Value }
    return [long]0
}

function Unescape([string]$s) { return $s -replace '\\\\', '\' -replace '\\"', '"' }

$seen = New-Object 'System.Collections.Generic.HashSet[string]'
$totals = @{}
foreach ($name in $Groups.Keys) {
    $totals[$name] = [ordered]@{ name = $name; sessions = 0; input = [long]0; output = [long]0; cacheRead = [long]0; cacheCreation = [long]0 }
}
$rows = New-Object System.Collections.Generic.List[object]
$latest = [datetime]::MinValue

$sessionFiles = Get-ChildItem -Path $ProjectsDir -Directory | ForEach-Object { Get-ChildItem -Path $_.FullName -Filter *.jsonl -File }

foreach ($main in $sessionFiles) {
    $sessionId = [IO.Path]::GetFileNameWithoutExtension($main.Name)

    # Pass 1: the main transcript's folder, title and first prompt (cheap fields, no JSON parsing).
    $cwd = $null; $title = $null; $firstPrompt = $null
    foreach ($line in [IO.File]::ReadLines($main.FullName)) {
        if (-not $cwd) { $m = $reCwd.Match($line); if ($m.Success) { $cwd = Unescape $m.Groups[1].Value } }
        if ($line.Contains('"type":"custom-title"') -or $line.Contains('"type":"ai-title"')) {
            $m = $reTitle.Match($line); if ($m.Success) { $title = Unescape $m.Groups[1].Value }
        }
        elseif (-not $firstPrompt -and $line.StartsWith('{') -and $line.Contains('"type":"user"') -and -not $line.Contains('"isMeta":true')) {
            $m = $reText.Match($line)
            if ($m.Success) {
                $t = if ($m.Groups[1].Success) { $m.Groups[1].Value } else { $m.Groups[2].Value }
                if ($t -and -not $t.StartsWith('<')) { $firstPrompt = Unescape $t }
            }
        }
    }

    if (-not $cwd -or $cwd -notmatch $InScopeFolder) {
        if ($ListSessions) { $rows.Add([pscustomobject]@{ Group = '(other project)'; Tokens = ''; Title = $title }) }
        continue
    }
    if ($title -and $title -match $Excluded) {
        if ($ListSessions) { $rows.Add([pscustomobject]@{ Group = '(excluded)'; Tokens = ''; Title = $title }) }
        continue
    }

    $folderForMatch = $cwd -replace '(?i)^.*\\Modderlords(\\\.claude\\worktrees\\[^\\]+)?', ''  # a worktree's random name is no hint
    $group = Find-Group $folderForMatch
    if (-not $group) { $group = Find-Group $title }
    if (-not $group -and $title -match '(?i)modderlords') { $group = 'ModderLords' }
    if (-not $group) { $group = Find-OnlyGroup $firstPrompt }
    if (-not $group) { $group = 'ModderLords' }

    # Pass 2: usage on every assistant message, in the session and its subagents.
    $files = @($main.FullName)
    $subDir = Join-Path $main.DirectoryName $sessionId
    if (Test-Path $subDir) { $files += @(Get-ChildItem -Path $subDir -Filter *.jsonl -File -Recurse | ForEach-Object FullName) }

    $sessionTotal = [long]0
    foreach ($file in $files) {
        foreach ($line in [IO.File]::ReadLines($file)) {
            if (-not $line.Contains('"type":"assistant"')) { continue }
            $usageAt = $line.IndexOf('"usage":{')
            if ($usageAt -lt 0) { continue }
            $idMatch = $reId.Match($line)
            if (-not $idMatch.Success -or -not $seen.Add($idMatch.Groups[1].Value)) { continue }

            # The first of each field after "usage":{ is the message's own; later ones are per-iteration copies.
            $usage = $line.Substring($usageAt)
            $in = Get-Number $reInput $usage
            $out = Get-Number $reOutput $usage
            $cr = Get-Number $reCacheRead $usage
            $cc = Get-Number $reCacheMake $usage
            $t = $totals[$group]
            $t.input += $in; $t.output += $out; $t.cacheRead += $cr; $t.cacheCreation += $cc
            $sessionTotal += $in + $out + $cr + $cc
        }
    }
    $totals[$group].sessions++
    if ($main.LastWriteTime -gt $latest) { $latest = $main.LastWriteTime }
    if ($ListSessions) { $rows.Add([pscustomobject]@{ Group = $group; Tokens = $sessionTotal; Title = $title }) }
}

if ($ListSessions) {
    $rows | Sort-Object Group, @{ Expression = { if ($_.Tokens -is [long]) { $_.Tokens } else { 0 } }; Descending = $true } |
        Format-Table -AutoSize | Out-String -Width 200 | Write-Host
}

$groupsOut = foreach ($name in $Groups.Keys) {
    $t = $totals[$name]
    if ($t.sessions -eq 0) { continue }
    $t['total'] = $t.input + $t.output + $t.cacheRead + $t.cacheCreation
    [pscustomobject]$t
}

$asOf = if ($latest -gt [datetime]::MinValue) { $latest } else { Get-Date }
$data = [ordered]@{
    asOf     = $asOf.ToString('yyyy-MM-dd')
    partial  = $Partial
    sessions = ($groupsOut | Measure-Object -Property sessions -Sum).Sum
    groups   = @($groupsOut)
}

$json = $data | ConvertTo-Json -Depth 4
$outPath = [IO.Path]::GetFullPath($OutFile)
[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($outPath)) | Out-Null
[IO.File]::WriteAllText($outPath, $json + "`n", (New-Object Text.UTF8Encoding($false)))

$groupsOut | Format-Table name, sessions, @{ n = 'output'; e = { '{0:N0}' -f $_.output } }, @{ n = 'total'; e = { '{0:N0}' -f $_.total } } -AutoSize |
    Out-String | Write-Host
Write-Host "Wrote $outPath (as of $($data.asOf))"
