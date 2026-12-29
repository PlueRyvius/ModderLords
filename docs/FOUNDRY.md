# ModderLords Foundry

The maintainer's app for making compat mods and looking after them. It is separate from ModderLords, shares its look and
is not part of a release.

```powershell
dotnet run --project src/ModderLords.Foundry
```

## What works

| Tab | Works now | Not built |
|---|---|---|
| **Needs you** | Decisions, failures, and mods a Coop update will break | |
| **Requested online** | What people asked for on the donation board and in the app, one line per mod; add one or open its page | Dismissing a line |
| **New mods** | Add a mod, assess it, second pass, decide; take in a new version and update the table for it; write the board text and feature list; mark what works; link rows to in-game tests and see which passed; publish to the board | Build, Prove and Ship; starting in-game tests |
| **Maintenance** | Code check against a Coop or game update; support level; last in-game test | Checking for mod updates; starting in-game tests |
| **Kit and rules** | The patterns, and the house rules | The shared kit itself |
| **Activity** | Every job sent to Claude, with progress and Cancel | |

## Adding and assessing a mod

1. **Intake.** A GitHub link, a Steam Workshop link (the item must be downloaded already), a zip, 7z or rar, or a folder.
   Nexus needs a sign-in, so download the zip there first. The mod gets its own folder. DLLs are decompiled with
   `ilspycmd` when there is no source, and ModderLords' analyzer writes `scan.json` as a hint. The DLLs are
   also checked against the installed game, which catches an old download without using Claude. A mod that
   ships one DLL per game version will show problems for the versions you don't have. Nothing from the mod runs.
2. **Map.** Claude lists what the mod does and matches each thing to a pattern. It also covers
   [what runs without a click](#what-runs-without-a-click).
3. **Second pass.** An independent read looks only for what the table missed or got wrong, and its findings are merged in.
4. **Decide.** Go ahead, Hold or Decline.

`AssessmentCheck` stands between these steps: a table with a row that has no known pattern, place, fix or test does not
reach a decision. It proves that the table is complete, not that it is right.

**Sizes.** The map counts the rows that need something done and picks a size from the count, then moves it up one
size, once, when the mod has shared-battle work, creates parties, clans or heroes during play, or can't load on a
dedicated server as built. The bands are a first guess from three mods:

| Size | Rows that need work | Typical shape |
|---|---|---|
| Small | under 10 | Rules or data only: nothing saved, no screens, no battle code |
| Medium | 10 to 40 | One feature area, with its own saved data and player actions |
| Large | 40 to 100 | Several feature areas |
| Huge | over 100, or several parts that could each be a mod | Done part by part |

**Usage.** The app counts what each request used, from the transcript Claude Code keeps of the session that did
the work. The account's weekly meter is not used: it also moves for every other chat that is running.

- The chat gives its session id in the `done` file, as `"session"`: the value of the environment variable
  `CLAUDE_CODE_SESSION_ID`. It reads no meter and writes no usage entry.
- When the app takes in a `done` file for a map, second pass, board text, fill, test links or update, it reads
  `%USERPROFILE%\.claude\projects\<project>\<session id>.jsonl` and the helpers' transcripts in
  `<session id>\subagents\agent-*.jsonl` beside it (`SessionUsage`). Each answer is counted once by its message id.
  Only answers stamped between the request being taken and its `done` file being handled count, so a chat that does
  several requests in one session gets a count for each. `listen.ps1` stamps the `taken` file with the time it took
  the request; if that file is gone, the time in the request's id is used.
- It then adds one entry to the mod's `usage.json` (`UsageLog`): `request`, `kind`, `day`, `session`, `input`,
  `output`, `cacheWrite`, `cacheRead`, `tokens` (the four added up), `messages`, `helpers`, `models` (tokens for each
  model) and `note`. With no session id, or no transcript on this PC, the entry is still added, with `null` counts
  and a note saying why. A request never gets a second entry.
- Entries from before this have `weekly_before`, `weekly_after` and a `tokens` figure the chat's helpers reported.
  They stay as they are, and are shown as "Meter reading, may include other work on the account".
- **The Summary tab** lists the entries under **AI usage**: the day, the kind, the tokens ("2.9M tokens: 2.3M in /
  603K out, plus 55.7M reread from cache, 7 helpers") and the note. "in" is new input plus what was written to the
  cache. The headline and the mod's total leave out what was reread from the cache: a long chat rereads its whole
  history on every reply, and that figure would swamp the rest. Above the list is the mod's total: one sum counted from transcripts and, when the
  mod has older entries, a second sum of what the chats reported. The weekly percents are shown per entry and never
  added up. There is no cost, price or time. With no entries it says "No usage recorded yet".
- Nothing here can stop a request: the count runs after the request has ended. A `usage.json` that cannot be read is
  never written over; the Summary tab says so in one line, and nothing is added until it is mended.
- The count is taken when the `done` file is handled, so the chat's last words after writing that file are not in it.
  The tests point `MODDERLORDS_CLAUDE_PROJECTS` at a folder of their own in place of `.claude\projects`.

### What was read

A map and a second pass each say what they did with the mod's source files, so a gap in the reading can be seen.

- **The list.** `assessment.json` and `review.json` hold `reading`:

  ```json
  "reading": [ { "file": "Campaign/RansomBehavior.cs", "how": "read" }, { "file": "UI/RansomVM.cs", "how": "searched" } ]
  ```

  `how` is `read` (the file was opened and read), `searched` (only looked in for names) or `not opened`. `file` is
  the path inside the mod's source folder. Either slash works, and case does not matter.
- **It is a self-report.** The chat writes it, and nothing checks it. The Summary tab says so.
- **The app counts the files.** The source folder is `code`, the decompiled code, when it holds any source file, and
  `module` otherwise, for a mod that came with its source. Source files are the `.cs` files under it, leaving out
  any `bin` or `obj` folder (`Reading.Files`). The app gives the chat no list to copy, so a file the chat never
  mentions shows as not reported.
- **Counting** (`Reading.Count`). A file named more than once gets the highest of its entries: `read` over
  `searched` over `not opened`. A `how` the Foundry does not know counts as not reported. An entry that names a file
  that is not there counts for nothing, and the tab says how many there are.
- **The second pass** is told, when the request is sent, how the first table's reading counts and the 20 largest
  files it did not report as `read`, as the place to start. It writes its own `reading` in `review.json`, of what it
  looked at itself. The app adds that to the table's list (`Reading.Merge`), and a file only ever goes up:
  `searched` can become `read`, never the other way. A file the map never listed is added.
- **The map** is asked for an entry for every source file, including the ones it never opened. Helpers report
  their own lists and the chat that puts the table together combines them, highest first.
- **The Summary tab** shows, under **What was read**: "Of 1221 files: 264 read, 133 searched, 101 not opened, 723
  not reported", the line that it is the chat's own report and is not checked, and the eight largest files not yet
  reported as read, each with its size and what was reported for it. Sizes come from the files on disk.
- **A table from before this** has no `reading`. Every file shows as not reported, with a quiet line saying why.
  Nothing is an error, and nothing stops a decision.
- **Assess again** replaces the list with the new map's. **Fill in weights** leaves it alone.

### Big mods are mapped in parts

A mod with more than 60,000 lines of source (`Parts.Threshold`) is too much for one reading, so the app cuts it
into parts and the map gives one helper each part. It is still one request and one chat.

- **Lines** are counted by the app over the same files as [What was read](#what-was-read): the `.cs` files of
  `code`, or of `module` for a mod that came with source, without `bin` and `obj`.
- **The cut** (`Parts.Cut`) is made from the files alone, so the same files always give the same parts:
  1. Files that share a stem are never separated: `Ransom.cs`, `RansomVM.cs`, `RansomBehavior.cs`,
     `RansomPatch.cs` and `Ransom.Offers.cs`, anywhere under the same top namespace. They live where the biggest
     of them does.
  2. Files are grouped by namespace, read from the file's `namespace` line. A file without one goes with its folder.
  3. A namespace over the limit is split by the folders under it, and those by theirs.
  4. What is still over the limit sits in one folder, as decompiled code does. Its files are grouped by the leading
     word of their names ("Court" of `CourtAgendaBehavior`, past the mod's own name), together with those of every
     other such folder of the same top namespace. A word still over the limit is cut into alphabetical runs.
  5. Words are joined with their neighbours, in alphabetical order, until a part is near the target. Folders and
     whole namespaces are dealt out by size instead: the biggest first, each to the part with the fewest lines.
  6. A part left under a quarter of the target joins the smallest part it fits in.
- **Sizes.** The target is 20,000 lines (`Parts.Target`) and the limit a quarter more. No part is over the limit
  unless one file, with its siblings, is. Bellum Civile (268,000 lines) comes to 14 parts and RBM (197,000) to 11.
- **Names** come from a part's biggest pieces: "Court", "Marriage, lordship, marshal and others", "Terrain
  (RBMAI)". They say where the lines are, not what the part means, and a name never holds a colon.
- **Background parts.** A part holds the ids of the background parts whose `where` names a type in its files: the
  file called after the type, else a file that declares it. The rest (data files, required mods, server files) are
  listed as `shared`, and stay with the chat that merges.
- **`parts.json`**, in the mod's folder:

  ```json
  { "lines": 267737, "target": 20000, "made": "2026-12-28T22:47:23-06:00", "version": "v1.5.9",
    "source": { "files": 1221, "bytes": 11340953 },
    "parts": [ { "id": "P1", "name": "Court", "lines": 24089, "files": ["Mod/Court/CourtAgendaBehavior.cs"], "background": ["B3", "B4"] } ],
    "shared": ["B1"] }
  ```

  Only the app writes it: when a mod is added, when a new version is taken in, and again before every map. It is
  also made when the app loads a mod whose file is missing or was made from other source (another version, another
  number of files or bytes in `source`, or a newer `background.json`). A mod at or under the threshold has no file,
  and one it had is removed.
- **The map's instructions** gain a section for a mod with parts: the parts with their names and line counts, the
  path of `parts.json` for the files (they are not written out), one helper for each part on the same model as the
  chat, what a helper returns (rows for its files, its background ids accounted for, its `reading` list, its
  answers for the areas, and anything it saw that belongs to another part), and what stays with the chat: the
  shared background parts, the links between parts and the one table.
- **Progress lines.** The chat appends a line when a helper starts and when one finishes, in this form:
  `Part 3 of 14, Court: done, 41 rows`. The app takes a line that begins "Part N of M" as the latest state of part
  N (`Parts.States`) and passes over any other line. The name and the total are not checked.
- **The second pass** is told that the cut exists and where, and that it may use it or make its own: being
  independent of the first table matters more than matching its parts. It still gets the largest files not read.
- **An update** names the parts only when the changed and added files together hold more than 60,000 lines.
- **A mod under the threshold** gets the instructions it always got, word for word.
- **The Summary tab** has **Parts** for a mod with parts: "267,737 lines in 14 parts", then each part with its
  lines and files. While Claude works on the mod the block moves to the top of the tab and each part shows its
  latest state, or "not started". A mod with no table yet has no tabs, so the block is on the mod's page.

### Row ids

Every row of the table has an `id`: `R1`, `R2` and so on. The app gives them, not Claude. A table without ids gets
them the first time the app loads it, in the table's order, and the file is saved so they stay. A new row gets the
next unused number. A number is never given twice: `lastId` in `assessment.json` holds the highest one ever given, so
the id of a row that has gone is not handed to another row. A second row with the same id, or an id that is not `R`
and a number, gets a new one. The Table tab shows the id in its first column.

Other files name a row by its id: the feature list, a review's corrections and a fill.

A row also has these fields. All are optional, and a table without them means what it always meant:

| Field | Values | Used for |
|---|---|---|
| `weight` | `minor`, `normal`, `major`; empty or `null` means normal | How much the row counts on the Status tab and the board. See [Counting by importance](#counting-by-importance) |
| `ours`, `oursNote` | `built`, `partly` or empty; a note | What our own module does about the row, by reading. See [Our own module](#our-own-module) |
| `suites` | A list of in-game test suites, each as `module/suite` | Which tests cover the row. See [In-game tests](#in-game-tests) |

`weight` is `major` when a player loses something, is acted on without being asked, or the server cannot run. It is
`minor` when only a notice, a label or a log is affected. Anything else is `normal`. The map and the second pass are
asked for it on every row.

#### Counting by importance

A `minor` row counts 0.5, a `normal` one 1 and a `major` one 3. Empty, `null` and a row the table no longer has count
as normal. A feature's count is its rows' weights added up, rounded up and never below 1 (`Feature.Count`). A table
with no weights therefore gives every feature its plain number of rows, and shows the numbers it always did.

- **Status tab.** The heading gives both: "160 of 510 rows, 31% by importance". The rows are plain rows. The
  percentage is the working features' counts over all features' counts, and the bar follows it, as the board's bar
  does. It never says 0% once something works, or 100% while something is left. Each feature shows its rows, and
  "counts as N by importance" only when that differs from its rows.
- **The board.** `Feature.ForBoard` sends the weighted count, so the board's bar and percentage are by importance.
- **The limit.** The board reads a count of 1000 or more as 1. `Feature.Problems` refuses to publish a feature whose
  count would reach 1000, and says to split it.
- **Sizes.** The size bands stay on plain row counts.

`weight` and `ours` are read without regard to case and saved in lower case. A value the Foundry does not know is a
problem with the table, like a row with no known pattern.

### The second pass and row ids

A correction in `review.json` names its row by `id`. One without an id is matched as before: by `where`, plus `row`
(the row's `what`) when several rows share that place. A correction whose id is not in the table is not applied, and
shows as a risk.

A correction may also give `weight`, `ours` and `oursNote`. One that gives only those needs no `pattern`: the row
keeps its pattern, its text and its "found by". A value the Foundry does not know stops that correction. In a
correction or a fill line, and only there, `"ours": "none"` takes a wrong `built` or `partly` off a row, with its note.

Rows the second pass adds get new ids from the app, whatever id the review gave them.

### Assessing again

**Assess again** rewrites the table whole. Before the request is sent, the app copies the table to
`assessment.previous.json`, and the instructions list every id with its row's `where`. Claude gives a row that still
stands its old `id` and leaves it empty on a new row. When the new table comes back:

- new rows get ids above every id the old table had;
- a row that kept its id keeps its `suites`, unless the new table names its own;
- `weight` and `ours` are the new map's;
- the copy is removed.

If a re-map is cancelled or fails after the table was written, the copy stays and is used the next time.

The feature list is not rewritten. A feature that names a row the new table dropped is reported when you publish, so
ask for the board text again after assessing again.

### A new version of a mod

A mod that is already in the Foundry is not added again: **New version…**, beside Assess on the mod's page, takes a
newer download and keeps everything recorded against the old one. **Update the table** then has Claude read only
what changed. **Assess again** is still there, as the full redo.

- **New version…** opens a window that says what will happen to the files there now, then takes a zip, a folder or,
  for a mod that came from GitHub or the Workshop, the same link again. It is refused while Claude is busy with the
  mod. Dropping a zip of a mod that is already listed says to use this button.
- **The same intake.** The new files go through the steps a new mod's do (`Intake.NewVersionAsync`): the same
  archive reader, the same decompiling with `ilspycmd`, the same check against the game, the same background list
  and scan. They are made ready in `incoming`, inside the mod's folder, beside the old ones. The download must hold
  a module with the mod's id.
- **The swap comes last** (`Versions.TakeIn`). Only when all of that has worked do the old `module` and `code` move
  to `previous` and the new ones take their place. If a move or a write fails, every step is undone and the mod's
  folder is as it was; the tests hold a file open to prove it. A download that cannot be read, or is another mod,
  changes nothing.
- **Only one `previous` is kept.** The one before it is deleted, and the window says so first. The exception: while
  the table has not been updated since the last new version, `previous` still holds the version the table
  describes, so it stays, the version in between is not kept, and the comparison is made against `previous`.
- **What stays.** `assessment.json` (but see the ids below), `features.json`, `faults.json`, `usage.json`,
  `board.json`, and the mod's step, attention and decisions. In `status.json`, `version`, `files`, the game check
  and `source` become the new version's, and `previousVersion` is the version in `previous`. `background.json` and
  `scan.json` are made again.
- **`changed.json`** says what changed:

  ```json
  { "from": "v1.5.9", "to": "v1.5.10", "at": "2026-12-28T22:14:01-06:00",
    "added": ["Campaign/New.cs"], "removed": ["UI/Old.cs"], "changed": ["Campaign/RansomBehavior.cs"], "same": 1213,
    "data": { "added": [], "removed": [], "changed": ["ModuleData/items.xml"], "same": 310 },
    "background": { "matched": 201, "dropped": [ { "id": "B4", "kind": "Game event", "what": "DailyTickEvent", "where": "Old::OnDay", "rows": ["R12"], "cleared": false } ],
                    "added": [ { "id": "B9", "kind": "Patch on the game", "what": "Changes Hero.Gold", "where": "New::Prefix" } ], "uncovered": ["B9"] },
    "readingDropped": 3, "tableUpdated": false }
  ```

  - `added`, `removed`, `changed` and `same` are the source files, as [What was read](#what-was-read) counts them:
    the `.cs` files of `code`, or of `module` for a mod that came with source, without `bin` and `obj`. The paths
    are inside that folder. Two files are the same when their text is equal once **all whitespace is left out**
    (`Versions.SourceHash`), so a file that was only laid out again, or decompiled with other line ends, is not a
    change.
  - `data` is every other file under `module`, compared byte for byte, since a Bannerlord mod changes what it does
    through XML too. Left out: debug symbols, the mod's own DLLs (their code is compared as source), and `obj`,
    `.git` and `.vs` folders. A library DLL the mod carries is data.
  - `tableUpdated` becomes true when an update request has been taken in. It starts true for a mod with no table.
- **Background ids.** The background list is numbered afresh on every read, so a new version shifts the ids that
  every row's `covers` and the table's `clear` hold. When the version is taken in, each old part is matched to a new
  one by kind, what and where (`Versions.MatchParts`; "which Coop changes too" is left out of the comparison, and
  parts that share all three are told apart by namespace), and every `covers` and `clear` is rewritten to the new
  ids. A part that has gone is taken out and listed under `background.dropped` with its old id, the rows that
  covered it and whether it was cleared. `added` holds the parts only the new version has, and `uncovered` the new
  ids nothing accounts for. An entry that is not an id is left as it is.
- **What was read.** The `reading` entries of changed and removed files are taken off the table, because nobody has
  read the new text; `readingDropped` counts them. The Summary tab's count shows those files as not reported again.
- **Through the table's own JSON.** The ids and the reading are changed in the file's JSON tree (`TableFile`), so
  every other field, and any field the Foundry does not know, is as it was.
- **The Summary tab** has a **New version** box once one has been taken in: when, which version is in `previous`,
  "Of 1221 source files: 40 changed, 6 added, 2 removed. Of 310 other files: …", what happened to background parts
  and reading entries, and **Update the table** while the table still describes the old version. When nothing
  changed in source or data, it says the table needs no update and offers none.
- **In-game results** need nothing: a pass counts only on the mod's version in `status.json`, so the rows show
  "Other version" until the suites are run again.

#### Update the table

**Update the table** sends an `update` request. Our own module is fetched first, as for a map. The instructions
(`Instructions.Update`) give Claude the two versions, the lists from `changed.json` (the first 60 of each, with
the file named for the rest), where the new source, `previous` and the table are, the background parts that have
gone and the ones nothing accounts for, and the rules of a map: `unknown` when unsure, never run the mod's files,
read only the changed and added files and what they touch. It writes `update.json`:

```json
{ "add": [ { "what": "…", "pattern": "player-action", "where": "Type::Method", "state": "…", "fix": "…", "test": "…", "weight": "normal", "covers": ["B9"] } ],
  "change": [ { "id": "R12", "fix": "only the fields that change" } ],
  "drop": [ { "id": "R40", "why": "the feature was removed" } ],
  "clear": [ { "parts": ["B7"], "why": "only draws an icon" } ],
  "reading": [ { "file": "Campaign/RansomBehavior.cs", "how": "read" } ],
  "size": "", "why": "",
  "summary": "one or two plain sentences on what the new version changed" }
```

The app takes it in with its own merge (`TableUpdates`), not the second pass's:

- **`change`** names a row by id. Only `what`, `pattern`, `where`, `state`, `fix`, `test`, `covers`, `ours`,
  `oursNote`, `weight` and `suites` can be set. A text that is given and not empty replaces the row's; a list
  that is given replaces the row's list; `"ours": "none"` clears it. Everything else on the row stays: its id, its
  `ours`, `weight` and `suites` when not given, and fields the Foundry does not know. No pattern is needed. The
  row is never marked as found by the second pass.
- **`add`** rows get new ids from `lastId`, whatever id the chat wrote. A row that is already in the table (same
  `where` and `what`) is left out.
- **`drop`** removes a row by id. Its id is never given again.
- **Checked like a map's rows** (`AssessmentCheck.RowProblems`): a new row that breaks a rule, and a change that
  would leave its row with a problem it did not have, are left out and named. A line that names an id the table
  does not have is ignored and counted.
- **`clear`** is added to the table's, `reading` is merged upward as a second pass's is, and `size` and `why`
  replace the table's when given. The size is the chat's count by the map's bands; the app does not work one out.
- **Features.** Dropped ids are taken out of `features.json`. A feature left with no rows is kept, with its state
  and note, and named in the result; publishing reports it until it is removed or refilled. New rows are in no
  feature until the board text is written again, and the result says how many.
- **Left alone.** The mod's step, attention and decisions, the faults, and the board: nothing is published.
- **`update-log.json`** keeps what each update did, newest first (at most 50): the versions, the ids added,
  changed and dropped, the features touched, what was left out, and the chat's `summary`. The Summary tab shows the
  newest in the New version box, "Updated from v1.5.9 to v1.5.10: 12 rows added, 30 changed, 4 dropped. Features
  changed: A, B.", with the summary under it and earlier ones below.
- A request that fails, or writes no `update.json`, changes nothing, and the button stays.

### Our own module

For some mods we already have a separate Coop module of our own. The Foundry can be told where its **source** is, so
a map says which rows that module has built already.

- **Where it is read from.** Best is its GitHub repository: the Foundry fetches it before every map and second pass,
  so the code read is never an old one. A local folder is the second choice, for work that is not pushed yet. Nothing
  keeps a folder up to date, and the Summary tab says so beside it ("local, may be out of date"). The first folder
  set for Bellum was 45 files behind main, which is why the repository came first.
- **The question.** The app asks when a mod is added, whichever way it came in (Add mod, a zip or folder, drag and
  drop, Requested online). The answers are **Use this repository** (repository, branch and folder filled in),
  **Choose a local folder…**, **We have none**, or **Ask me later**. Ask me later leaves `oursAsked` false, and the
  app asks once more when you press Assess. Nothing is asked when the app only saves pictures of itself
  (`--snapshot`).
- **The Summary tab** shows what is set, with **Set repository…**, **Choose folder…** and **Clear**; each counts as
  an answer. A repository and a local folder are not kept together: the one set last is the one read. None of the
  three works while Claude is busy with the mod.
- **In `status.json`:**

  | Field | Holds |
  | --- | --- |
  | `oursRepo` | `owner/name`. An `https://github.com/owner/name` address is accepted and saved in this form |
  | `oursBranch` | The branch to read. Empty means the repository's default branch |
  | `oursPath` | The module's folder inside the repository, such as `src/OurModule`. Empty means the whole repository |
  | `oursRead` | `commit` and `at`: the commit the last map or second pass read, and when it finished |
  | `oursFolder` | The local folder, when no repository is set |
  | `oursAsked` | True once the question was answered, so "none" differs from "never asked" |

- **The Foundry's own copy.** A repository is fetched into `ours\<mod id>` in the Foundry folder (`OursCopy`). The
  copy is one commit deep, and only `oursPath` is on disk. It is brought to the tip of the branch before every map
  and second pass, and the request names that copy as our module. If the fetch fails, the request is not sent and
  the status line says why: git is not installed, the repository was not found or git has no access to it, the
  branch or the folder is not there, GitHub could not be reached, or git did not finish in three minutes. When it
  is the second pass that could not fetch, the mod shows as stopped; press Assess again. Changing the repository,
  branch or folder reuses the same copy. Clearing it, or removing the mod, leaves the copy on disk.
  `MODDERLORDS_OURS_REMOTE` replaces `https://github.com/` as where repositories are fetched from, for checking
  the app against a folder of bare repositories on this PC.
- **Git and sign-in.** The Foundry runs the `git` on this PC and handles no sign-in. Git is told never to ask for
  anything, so it cannot hang waiting for an answer. A private repository must already work with git here: if
  `git ls-remote https://github.com/owner/name` works in a terminal without asking, the Foundry can read it.
  The names you type are checked before git sees them: a repository is `owner/name` only, and a branch or folder may
  hold letters, digits and a few marks, may not start with `-` and may not contain `..`.
- **The commit read.** When a map or a second pass ends well, the commit that was fetched for it is saved as
  `oursRead`, and the Summary tab says "Last read at commit abc1234" with the date. Setting a different repository,
  branch or folder forgets it.
- **Changed since it was read.** In the background the app asks GitHub which commit the branch is at: when it starts,
  when you open the mod, and at most once every five minutes for a mod. When that differs from the commit read, the
  Summary tab says "Our module has changed since it was read". Assess again to read the new code. If GitHub cannot
  be asked, nothing is said; the next Assess fetches, and reports a problem then. Nothing is asked of GitHub when the
  app only saves pictures of itself.
- **Not the Maintenance tab's folder.** `ShippedMod.Folder` in `shipped.json` is a built module, read by the update
  check. `oursRepo` or `oursFolder` is source code, read by Claude for one new mod. They are related and set separately.
- **Forks.** A mod we forked, such as Retinues, has no separate module. Answer We have none: it is mapped as the mod it is.
- **Reading, never changing.** The standing rules in `connect.md` let a chat read, and never change, the folder a
  request names as our own module. `connect.md` is written again every time the app starts and every time a request
  is sent, so a Foundry folder made before this has the new rule.
- **Map and second pass.** Only when a repository or a folder is set, the instructions name the folder (the fetched
  copy's `oursPath`, or the local folder) and ask Claude to search it for each row's type and method names and fill
  in `ours` and `oursNote`. For a repository they also say the folder is the Foundry's own fresh copy. The second
  pass opens at least ten files in each part of our module, names them in its notes and corrects the values that are
  wrong. With neither set the instructions are word for word what they were, and with only a folder they are what
  they were before repositories.
- **Counts.** They are a reading of the code, not a test, and they stand beside the states you set without changing
  any. Only rows that need work count (every pattern but `safe`).
  - Summary: "Our module, by reading: N built, N partly, N nothing, of N rows that need work", when the mod has a
    repository, a folder or any row with a value.
  - Status: the same for the rows in the feature list under the progress bar, and "by reading: N built, N partly"
    under each feature. A mod whose table has no `ours` value shows neither.
  - Table: an **Our module** column, with the note as its tip, and a choice of All rows, Built, Partly built or
    Nothing yet. Both show under the same condition as the Summary line.
- **The board.** A feature may be written `in_progress` when any of its rows is `built` or `partly`, and a feature
  still `not_started` in an existing list may be raised the same way. Other states are kept. Claude never writes
  `working`: only you set that. Our module, its file names and its faults are on the list of things the board text
  and the feature list must leave out.

### Faults in our own module

A fault is something our own module for a mod does wrongly: a message sent to the wrong player, a value saved on one
side and read on the other. Something the module has not built yet is not a fault; that is a row with an empty `ours`.
Each mod keeps its faults in `faults.json`, in its folder:

```json
{
  "lastId": 2,
  "faults": [
    { "id": "F1", "what": "The answer to a ransom offer goes to every player", "where": "RansomBehavior::OnOfferAnswered",
      "file": "Sync/RansomSync.cs", "howFound": "read", "test": "Two players; one answers; the other sees nothing",
      "state": "open", "note": "" }
  ]
}
```

| Field | Holds |
| --- | --- |
| `id` | `F1`, `F2`… Given by the app and never given to another fault. `lastId` is the highest number ever given, so a removed fault's id is not used again |
| `what` | What goes wrong, in a plain sentence |
| `where` | The mod's `Type::Method` the fault is about, as a row's `where` gives it |
| `file` | The file in our module |
| `howFound` | `read` (found by reading the code) or `seen in game` |
| `test` | How it would be seen in a game |
| `state` | `open`, `confirmed`, `fixed` or `not a fault`. Yours to set |
| `note` | Your own words. Nothing but you changes them |

A plain list, `[ { … } ]`, is read too, so a file can be written by hand without ids: on load every fault without a
usable id gets the next one, an empty or unknown `state` becomes `open`, an empty `howFound` becomes `read`, and the
file is saved in the form above.

- **From the second pass.** For a mod that has our own module (a repository or a local folder), the second pass is
  also asked to write `faults-review.json`: the faults it found while reading our module, each with `what`, `where`,
  `file` and `test`, and `howFound` `read`. A mod without our module is not asked, and its instructions are word for
  word what they were. When the second pass finishes, the app merges that file into `faults.json` (`Faults.Merge`).
  Two faults are the same one when their `where` and `file` match, whatever the case or the spaces round them. A
  fault already listed keeps its `id`, `state`, `note` and `howFound` and takes the new wording; a new one is added
  as `open`; one the second pass did not mention is left exactly as it was. An entry with no `what`, or with neither
  `where` nor `file`, is left out and counted.
- **A missing or broken `faults-review.json` never fails the second pass.** The table is taken in as usual, and the
  status bar and the Faults tab say in one line what happened. The old `faults-review.json` is deleted when a second
  pass is sent, so one pass's faults are never taken for the next one's.
- **The Faults tab** is always there, beside the other four, once the mod has a table. It lists each fault with its id, what goes wrong, where, the file, how it was
  found and its test, with a state to choose and a note to type; both are saved as you change them. At the foot,
  **Add fault** adds one you saw in a game: it needs only what goes wrong, and is added as `open` and `seen in game`.
  With no file the tab says "No faults recorded".
- **The mods list** shows "2 open faults" under a mod that has any. Open and confirmed count; fixed and not a fault
  do not.
- **A `faults.json` that cannot be read** does not stop the mod: the rest of its page loads, and the Faults tab shows
  one line naming the file and what is wrong. Nothing is shown, added or saved until the file is mended or deleted and
  the Foundry is started again, so the app never writes over it. A `usage.json` that cannot be read is treated the
  same way, in one line under **AI usage** on the Summary tab.
- **Private.** Faults go into no request to the board and no board file. The board text's instructions list our
  module and its faults among the things to leave out, and the board text is written from `assessment.json` alone.

### Fill in weights

**Fill in weights**, beside **Write board text** and shown under the same conditions, sends a `fill` request. It is
for a table made before rows had a weight. Claude reads the table, and only as much of the mod's code as a row
needs, and writes `fill.json`:

```json
[ { "id": "R1", "weight": "major" }, { "id": "R2", "weight": "minor" } ]
```

A line may also hold `ours` and `oursNote`. When the request finishes, the app sets those fields on the rows by id
and saves the table. A line with an unknown id or value is left out and the status line says how many were. Nothing
else in the table changes.

### In-game tests

A row can be linked to the in-game test suites that cover it, and the Foundry then says whether those suites passed.
It runs nothing in a game itself: it reads what the test harness wrote (`docs/INGAME-TEST-HARNESS.md`, "Results
history").

- **The suites.** They come from the test modules built into ModderLords (`TestSuites.Modules()`), not from files:
  every suite whose requirements, its module's included, name the mod's id (`InGame.SuitesFor`). For Bellum Civile
  that is the `bellum` module. A mod no module needs has no suites, and its pages say nothing about in-game tests.
- **Names.** A row's `suites` holds names as `module/suite`, which is also what the history calls a suite. A bare
  name is taken only when one suite of the mod has it. A name that is no suite of the mod (misspelt, in two modules,
  or a suite that has gone) is shown as such on the row and is never dropped by the app.
- **The results.** `history.jsonl` is read from one folder: the one in `MODDERLORDS_TEST_HISTORY_DIR` when that is
  set (the harness's own variable), else the Foundry's setting (`testHistoryDir` in `settings.json` in the Foundry
  folder), else `%LOCALAPPDATA%\ModderLords\tests`. The games run on another PC, so the folder is a share both PCs
  see, or a copy made by hand. It is read when the Foundry starts, when a mod is added and when you press
  **Refresh**. Nothing watches it.
- **The current Coop version.** The Foundry is not on the PC the games run on, so it takes the newest Coop version
  any result in the history was run on: the highest, when every one reads as a version, else the one of the latest
  result (`InGame.CurrentCoop`). The Table tab names it, so it is clear what "current" means.
- **A row's state** (`InGame.Row`). Only a suite's latest result counts (`TestHistory.Latest`); a skipped run is not
  a result. A row is as good as its worst suite:

  | State | Means |
  |---|---|
  | No suite | The row names no suite |
  | Unknown suite | A name it holds is no suite of this mod |
  | Failed | A suite's latest run failed, or its steps passed and the launch's closing check or the launch itself failed |
  | Not run | A suite has no result yet |
  | Other version | A suite passed, but on another version of the mod or of Coop, in single player, or with no version recorded. The reason says which |
  | Passed | Every suite passed, on the mod's version in `status.json` and the current Coop version |

  Versions are compared as numbers when both read as versions, so `v1.5.9` and `1.5.9.0` are the same. A mod with
  no version in `status.json` has no row that passed.
- **The Table tab.** Above the table: where the results are read from, how many there are and the current Coop
  version, with **Refresh**, **Results folder…** and, once a folder is set, **Use default**. The table has an **In
  game** column, with the reason as its tip, for a mod that has suites or links. Select a row and a pane under the
  table shows its texts in full, its state in game, and a tick list of the mod's suites grouped by test module, each
  with its latest result. A linked name that is no suite is listed apart, ticked, so it can be unticked. **Save
  links** writes that row's `suites` to `assessment.json` and nothing else: the file is changed through its own JSON
  (`TableFile.SetSuites`), so a field the app does not know stays. If the file changed since the table was read,
  nothing is written, the table is read again, and the status line says so. Nothing is saved while Claude is busy
  with the mod.
- **Propose test links**, on the Table tab, sends a `tests` request. Claude is given the table and, for every suite
  of the mod, its description and the steps it runs, because it cannot see the suites' files. It writes `tests.json`:

  ```json
  { "rows": [ { "id": "R12", "suites": ["bellum/treaty-vote"] } ], "none": ["R3", "R7"] }
  ```

  The app sets `suites` on the rows named in `rows`, by id, and nothing else (`InGame.Plan`). A row's suites are
  replaced only when the chat names it with at least one suite of the mod, so a row you linked by hand and the chat
  does not name keeps its links, and so does a row named with no usable suite. `none` is only a list: it changes
  nothing. Lines for rows the table does not have and names that are no suite are left out, and the status line says
  how many.
- **The Status tab.** Once any row names a suite, each feature says "3 of 11 rows passed in game" (of its rows that
  need work), and the heading has "Passed in game: N of M rows" with the versions it was counted on, under the "by
  reading" line. A feature whose rows all passed, and that is not Working, gets a **Mark working** button. It sets
  the state exactly as the list beside it does, and publishes nothing.
- **Only you make a feature Working.** Nothing a chat writes can: a `tests` request links tests, and the board
  request never writes `working`. A pass in game is an offer, taken with one click.
- **Not published.** Links and results go to no board file and no request to the board.

### Request kinds

| Kind | Button | When it is sent, finishes or is cancelled |
|---|---|---|
| `map` | Assess, Assess again | The mod moves to Map; a finished map starts the second pass; cancel sends it back to Map |
| `review` | (follows a map) | The mod moves to Second pass, then to Decide; cancel sends it back to Map |
| `board` | Write board text | The mod's step and attention are left as they are |
| `fill` | Fill in weights | The mod's step and attention are left as they are |
| `tests` | Propose test links | The mod's step and attention are left as they are |
| `update` | Update the table | The mod's step and attention are left as they are |

`RequestKind.KeepsStep` holds the last column. A new kind is added there, so it says which of the two it is.

### Board text, status and the donation board

A mod's page has five tabs: **Summary**, **Status**, **Table**, **Board text** and **Faults**. Faults is described
under [Faults in our own module](#faults-in-our-own-module); nothing on it goes to the board.

The donation board (`worker/commissions`) can show, under a mod's card, why the job is small, medium, large or huge, and how
many of its features work in Coop. Once a mod has reached Decide, **Write board text** asks Claude for two files, made
from the finished table only:

- `board.json`: what the mod does, why it is its size, the work in numbers and what may be switched off in Coop.
- `features.json`: the table's rows grouped under names a player would use, such as "Settings follow the host". Rows
  that need nothing done are left out. The instructions ask for six to fifteen; the board takes at most 60
  (`Feature.Max`, and `FEATURES.max` in the worker), and more than that is refused before publishing. Each feature's
  `rows` holds row ids:

  ```json
  [ { "label": "Settings follow the host", "rows": ["R8", "R4", "R21"], "state": "not_started", "note": "" } ]
  ```

  A file from before rows had ids holds numbers there, counted from 1 in the table's order. The app still reads it:
  on load each number becomes the id of the row at that place, and the file is saved in the new form. The counts on
  the Status tab and on the board are the same before and after. A number the table has no row for is left as it is
  and reported as a problem.

Both leave out the author and their permissions, the recommendation, the open questions and anything about other
people's patches. Writing them does not change the mod's step or your decision.

**Board text** shows the text in a box you can edit. **Accept and publish** checks it against the board's limits
(`BoardText.Problems`), saves it and sends it to the board with the mod's size, and the feature list when there is one.
**Status** lists the features; you set each one to Not started, In progress, Working, Off in Coop or Blocked, with an
optional public note, and **Publish status** sends that list alone: each name, its state, its note and its count by
importance. Asking for the board text again keeps the states
you set.

The board finds the mod by **the mod's page** (its Nexus or Workshop link), else by name. A mod the board does not
have is added hidden, so nothing shows publicly until you set its status on the board's admin page. Publishing never
touches donations, statuses or author notes.

### Requested online

The tab merges the board's requests with the app's suggestions (`worker/compat-intake`, `/suggestions`), one line per
mod, most asked first. Only the name, the link and the count are read. **Add** takes a Workshop or GitHub link straight
into intake; a Nexus mod opens its page, since the download needs a sign-in. A mod already in the Foundry says so.

### The board's key

Reading requests and publishing use the board's `FOUNDRY_KEY` (`worker/commissions/src/api.js`), which can do only
those two things. On this PC it is the one line of `%USERPROFILE%\modderlords-foundry-board-key.txt`: in the user's
profile, not in the Foundry's folder. Without it the app's suggestions still show and publishing says where the key
belongs. `MODDERLORDS_BOARD` points the Foundry at a board run locally.

## What runs without a click

Many Coop problems start with the world, the engine or the server, not a player. Two things make sure they are looked at:

- **Areas.** `Areas.cs` lists 16, such as world creation, both kinds of Coop server, battles and joining. They come from
  our own compat work and from what Coodsz had to solve. Every assessment must answer each one, even if only with
  "doesn't apply"; a missing answer stops it. An assessment made before the areas existed has to be run again.
- **The background list.** The Foundry reads the mod's DLLs and files and writes `background.json`: game events, patches,
  replaced game rules, battle code, saved data, start-up code, data files, other mods it requires, and missing server
  files, each with the feature it belongs to. It marks patches on a game method that the installed Coop changes too.
  Claude ties each part to a row, or clears it with a reason. The second pass gets the ones left over, plus a quarter of
  the cleared ones to read again, picked at random by the app. Any still left are shown above the decision. They are a
  warning and don't stop it.

**Late joiners and campaign-start setup.** In Coop a player's character is made after the campaign has started on the
server. Anything a mod sets up once at campaign start never happens for that player's clan or hero. We first missed
this with Retinues' always-unlocked troops, in December 2026. The Foundry covers it in three places so no assessment
skips it:
- the `campaign-start` pattern, with its standard fix and test;
- the joining area, which asks for every start-up step and whether it also happens for a later character;
- a line in the Coop facts Claude is given.

The fix is never to rerun a whole start-up event: that can give things twice or redo world setup. Only the part that
belongs to one clan or hero runs, once, for each new player.

**Joining and rejoining.** Looking for more late-joiner gaps across the supported mods turned up three of the same
kind, on the player's side:
- Living Economy's player side said hello to the server once per game session, so a player who left and joined again
  might never be answered.
- Bellum Civile's server sent its state once a game day and nothing asked for it on joining, so a joining player saw
  stale state until the next day, or for as long as the server stayed paused.
- The TAOM layer reported a player's career only when it changed since the last report of the game session. The first
  report could come from the campaign a new character is made in, which the server never sees.

Not all three are confirmed in game yet; the Living Economy and TAOM ones were rated likely. The lesson holds either
way: a player's game makes a character in a campaign it throws away, and can rejoin without restarting, so anything it
does once per game session must happen again for each campaign it loads, and it should ask for the server's state on
joining. The Foundry covers this with the `rejoin` pattern, two questions in the joining area, and a line in the Coop
facts.

The list misses anything wired up by a name built while running, and shows those patches only as "a method it picks while
running". Being on the list as read means Claude said it read the part, not that the answer is right. Crashes, timing and
speed still need an in-game test.

## How it reaches Claude

Buttons with hazard stripes start Claude working. No other button does.

The app cannot type into a chat, so a chat listens. **Connect Claude** opens a new Code chat in the Claude app with a
message filled in; the user presses send. **Copy message** does the same for a chat that is already open.

The chat runs `listen.ps1` in the background. It ends when a request file appears, which wakes the chat. The chat does the
work, writes its result into the mod's folder and starts listening again. An idle listener uses no Claude allowance. If
the chat is closed, requests wait in the folder.

| In `requests\` | Written by | Means |
|---|---|---|
| `<id>.json` | app | Waiting |
| `taken\<id>.json` | listener | A chat has it. Its time is when it was taken. If it disappears, the user cancelled |
| `progress\<id>.txt` | chat | The last line is shown in the app. For a mod in parts, so is the last line of each part: see [Big mods are mapped in parts](#big-mods-are-mapped-in-parts) |
| `done\<id>.json` | chat | `{ "ok": true, "detail": "…", "session": "…" }`. `session` is the chat's Claude Code session id, for the usage count; it may be left out |

## The update check

For each shipped mod, the Foundry reads from its DLLs what it uses of Coop (or the game), then compares two versions:

- **Called directly:** compiled references. If one is missing, the mod will break there.
- **Found by name:** a type's full name in the mod's text, plus names of that type's members in the same class. If one is
  missing, the mod may still cope, because many look for several names in turn. A common word can match by accident.
- **Changed:** still there, but its code, or a lambda or async part of it, is different.

It cannot see reliance on timing, id formats or other behaviour, nor names built at run time. So only a person sets
"Last tested in game".

Every version read is saved under `versions\`, so a version can still be compared after an update has replaced it. The
first game check only saves the installed version.

## Where things are kept

`Documents\ModderLords Foundry`, or the folder in `MODDERLORDS_FOUNDRY_DIR`. It holds other people's mods and decompiled
code, so it stays out of this repository.

## Checking the UI without using the desktop

```powershell
ModderLordsFoundry.exe --snapshot <folder> [--check] [--light] [--mod-tab <n>] [--row <id>] [--height <n>] [--assess <path>]
```

This saves a picture of every tab with the window off screen. `--mod-tab` opens that tab of the mod's page: 0 is Summary, 1 Status, 2 Table, 3 Board text, 4 Faults. `--row` selects that row on the Table tab (`--row R12`), so its pane shows. `--height` makes the window that tall, to see the foot of a long tab. `--assess` needs a listening chat.
