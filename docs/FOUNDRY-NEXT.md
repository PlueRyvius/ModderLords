# Foundry: next steps

2026-12-28. Status on 2026-12-29: steps A, 1, 1b, 2, 4, usage in the app, 5a, H, 3, 5b and 5c are merged; a step's own
"Not built" lines say what it left out. Second draft: the first was checked against the code on `origin/main` (a5cf164)
by an independent agent, and its findings are worked in. What it changed is listed at the end.

It comes from mapping Bellum Civile, a mod we already ship a Coop module for: the Status tab opened at 0 of 510, the
map had to be told by hand to look at our module, and the most useful findings (faults in our own module) ended up
buried in review notes.

Each step is one pull request from `origin/main`, with tests in `tests/ModderLords.Foundry.Tests` and `docs/FOUNDRY.md`
updated in the same PR. None changes `docs/HOW-IT-WORKS.md`: the Foundry is a maintainer tool outside the app's help.
Steps that change the board also change `worker/commissions` and need a deploy, which needs Andy.

**Order:** D (first version), A, 1, 1b, 2, 4 with the feature limit (one board deploy), usage in the app, 5a, H, 3, 5b, 5c.

## Decisions for Andy before building

Andy agreed to the recommendation on all three on 2026-12-28.

1. **May a chat write a public "working"?** The board's card says "features working in Coop". Step 1 would let a
   code read set that, on the day six faults were found in a module that reads as built. Recommended: a chat may
   write at most `in_progress`; the Status tab shows "built, by reading" as its own count; only the maintainer, or a
   passed in-game suite (step 3), makes a feature Working.
2. **Where is "our module" for a fork?** For Bellum it is a source folder (`coop-compat/BellumCivileCoopCompat`). For
   Retinues our work is inside the mod itself. Recommended: step 1 covers separate modules only; a fork is mapped as
   the mod it is.
3. **Where do in-game results come from?** Runs happen on the second PC, and the Foundry is on this one. Recommended:
   the harness history file (step H) is written to a folder the Foundry is pointed at, copied or shared by hand.

## A. Rows get an id, and the new fields arrive together

**Problem.** Rows have no identity. `features.json` names them by position (`Features.cs:14`), a review is merged by
`where` plus `what` (`Patterns.cs:66`), and "assess again" rewrites the table whole. Anything set on a row by hand or
by a later request would be lost or point at the wrong row. Steps 1, 3, 4 and 5b all need this first.

**Change.**

- `MapRow` gains `Id` (`R1`, `R2`…, given by the app on load when missing, never reused), and these fields, all
  optional, with exact JSON names: `ours` (`""`, `built`, `partly`), `oursNote`, `weight` (`minor`, `normal`, `major`),
  `suites` (list). `Correction` gains `id`, `ours`, `oursNote`, `weight`.
- `features.json` moves from row numbers to row ids. Old files are converted on load.
- `AssessmentCheck.Merge` matches by id when a correction has one, else as today; it copies the new fields; a
  correction that changes only `ours` or `weight` needs no pattern.
- Re-mapping: the map instructions are given the existing ids with their `where`, and told to keep an id for a row
  that still stands. The app carries `suites` over by id; `ours` and `weight` are rewritten by the map.
- `Instructions.Map` and `Instructions.Review` ask for `weight` and (when the mod has our module, step 1) `ours` from
  this PR on, so a mod is not mapped three times to fill three fields. The UI for each comes in its own step.
- Values are checked without regard to case; an unknown value is a problem, `null` or missing is the default.
- A new request kind, `fill`, asks a chat to fill `weight` and `ours` on an existing table without re-reading the
  mod's whole code. It, and every later new kind, says what finishing and cancelling do: the mod's step and attention
  are left alone, as `board` does today (`MainViewModel.cs:423, 457-478, 594`).

**Done when.** Bellum's table loads with ids, its feature file is converted and shows the same counts, and a review
correction by id lands on the right row after rows are added.

## 1. Know about our own module

**Change.**

- `ModStatus` gains `oursFolder`: the **source** folder of our separate Coop module for this mod, and `oursAsked`
  (so "none" differs from "never asked"). The question is asked in the view model after intake, on every way a mod
  is added (button, drag and drop, Requested online). The Summary tab has a folder picker. Related to, not the same
  as, `ShippedMod.Folder` on the Maintenance tab: say so in the docs.
- The standing rules in `connect.md` (`Requests.ConnectText`) say to work only in the mod's folder and `requests`.
  Add: "and read, never change, the folder a request names as our own module."
- `Instructions.Map` and `Review`: when `oursFolder` is set, search it for each row's type and method names and fill
  `ours` and `oursNote`; the review reads at least ten named files per part and corrects wrong ones.
- **Counting.** `Feature.Progress` takes the assessment as well as the features. The Status tab shows, per feature and
  in total, rows built and partly built by reading, beside the maintainer's state. Features stay named for what a
  player notices (six to fifteen); they are not split by `ours`.
- `Instructions.Board`: per decision 1, a new feature may be written `in_progress` when any of its rows is `built` or
  `partly`. For an existing file, a feature still `not_started` may be raised the same way; other states are kept.
  The private list gains "our own module, its file names and its faults", since the table now holds `oursNote`.
- Table tab: a column and a filter for `ours`. Summary tab: "Our module, by reading: N built, N partly, N nothing, of
  N rows that need work".
- **Bellum, once:** convert the `fix` prefixes ("Ours already", "Ours partly") into `ours`, and replace the hand-made
  three-way feature split with player-named features.

**Done when.** After map, review and a board request, a mod with `oursFolder` shows the built and partly built counts
on its Status tab with no hand editing; a mod without it behaves as today.

## 1b. Our module from GitHub, not a folder

Added 2026-12-28. A folder goes stale without anyone noticing: the first one set for Bellum was 45 files behind main.

**Change.**

- `ModStatus` gains `oursRepo` (a GitHub repository, `owner/name` or its address), `oursBranch` (empty means the
  repository's default) and `oursPath` (the module's folder inside it). `oursFolder` stays as the second choice, for
  work that is not pushed yet, and is labelled "local, may be out of date".
- The Foundry keeps its own copy under `ours\<mod id>` in its folder: a shallow clone of only that path. It fetches
  before every map and second pass, and the request names that copy as our module. If the fetch fails the request is
  not sent, and the app says why.
- Git runs as the user's own `git`, with prompts turned off so it can never hang. The app handles no sign-in.
- Each map and second pass records the commit it read (`oursRead`: commit and time). The Summary tab shows it, and
  says when the branch has moved on since.
- The question after intake asks for the repository, branch and path, or a local folder, or none.

**Done when.** A mod set to a repository is mapped from a fresh fetch with no folder chosen by hand, the Summary tab
names the commit read, and a push to the branch makes it say the module has changed.

## 2. Faults in our module, as their own list

**Change.**

- New file per mod, `faults.json`: `[{ "id", "what", "where", "file", "howFound", "test", "state", "note" }]`. `where`
  is the mod's `Type::Method`, `file` the file in our module, `howFound` is `read` or `seen in game`, `state` is
  `open`, `confirmed`, `fixed` or `not a fault`.
- `Instructions.Review`, when `oursFolder` is set, writes `faults-review.json`. The app merges it into `faults.json`
  by `where` plus `file`, keeping every `state` and `note` the maintainer set.
- A fifth tab, **Faults**, always present and empty when there is no file, so `--mod-tab` indexes in
  `docs/FOUNDRY.md` stay stable (add the new one). The mods list shows the count of open faults.
- `faults.json` and `usage.json` load outside the try that marks a whole mod Failed (`MainViewModel.cs:356`): a bad
  file shows a line on its own tab.
- Private. The guard is the instruction in step 1, not the payload, which never held it.

**Done when.** The six Bellum faults of 2026-12-28 are entered and tracked there, and a second review of Bellum keeps
their states.

## 4. Weight the rows (with the feature limit, one board deploy)

**Change.**

- `weight` from step A: `major` when a player loses something, is acted on without being asked, or the server
  cannot run; `minor` when only a notice, a label or a log is affected.
- `normal` weighs 1, so an old table shows today's numbers: `minor` 0.5, `normal` 1, `major` 3, summed per feature,
  rounded up and never below 1.
- The Status tab shows both: "160 of 510 rows, 41% by importance". `Feature.ForBoard` sends the weighted count.
- The worker silently turns a count of 1000 or more into 1 (`data.js:72`): `Feature.Problems` refuses a feature whose
  count would reach 1000.
- Card, admin page and README say "by importance" where they say "features". Tests to update:
  `BoardLinkTests.cs:83-91, 131-134`; `board.test.js:394`.
- **Feature limit:** `Feature.Max` and `FEATURES.max` go from 30 to 60; `MAX_BODY` (`api.js:13`) goes from 20,000 to
  40,000, since sixty full features with a full `why` come to about 19.6 KB; `board.test.js:404` pins 31 as an error;
  the board instructions state the maximum. The worker deploys first.
- Size bands stay on plain row counts.

## Usage in the app

**Built.** The account's weekly meter turned out to be the wrong measure: it moves for every chat running at the same
time. The app now counts each request itself, from the transcript of the session that did it.

- `SessionUsage` (Core) finds `<session id>.jsonl` under `.claude\projects` and sums input, output, cache-write and
  cache-read tokens over it and its `subagents\agent-*.jsonl` files, once per message id, inside the request's time
  window, with totals per model.
- The chat's only part is `"session"` in the `done` file, from `CLAUDE_CODE_SESSION_ID`. `Instructions.Finish` and
  `connect.md` no longer ask for the meter or a hand-written entry.
- `UsageLog` (Core) adds the entry to `usage.json` when the `done` file is handled, and reads the list for the
  Summary tab's **AI usage** block. Old meter entries are kept and labelled; the two kinds are summed apart, and the
  weekly percents are never summed.
- Details are in `FOUNDRY.md`, under "Usage".

Not built: sorting the mods list by usage (it has no sort control), and helpers of helpers if Claude Code ever keeps
their transcripts somewhere other than the session's `subagents` folder.

## 5a. Record what was read

The assessment and the review gain `reading`: `[{ "file", "how" }]`, `how` one of `read`, `searched`, `not opened`
(plain strings). The app counts the files itself (`code`, or `module` for a mod that came with source) and shows "of
N files: N read, N searched, N not opened, N not reported". A review's list replaces a file's entry only upward
(`searched` to `read`). It is a self-report with no check; the tab says so. The review instructions name the largest
files not yet `read` as the place to start.

**Built.**

- `Reading` (Core) finds the source folder (`code` when it holds source, else `module`), lists its `.cs` files
  outside `bin` and `obj`, counts a `reading` list against them, and merges a second pass's list upward only.
- `Assessment` and `Review` hold `reading`. `AssessmentCheck.Merge` adds the review's list to the table's, so the
  second pass still never rewrites the first table.
- The map is asked for an entry for every source file. The second pass is given the count and the 20 largest files
  not reported as `read`, made by the app when the request is sent, and asked for its own list.
- The Summary tab has **What was read**: the count, that it is the chat's own report, and the eight largest files
  not yet read. A table without `reading` shows every file as not reported.
- Details are in `FOUNDRY.md`, under "What was read".

Not built: a check of the report against the session's transcript, and counting data files (`.xml`), which the
background list covers.

## H. Harness: a result history the Foundry can read

A harness PR, before step 3 (`docs/INGAME-TEST-HARNESS.md:241` has it as designed, not built). Today results are in
`%LOCALAPPDATA%\ModderLords\tests\<runId>\report.json`, record only game, Coop and ModderLords versions, name suites
without their module (`SuiteSelection.cs:352`; `takeover-check` exists in two modules), and only the newest 50 runs
are kept (`TestRunRetention.cs:15`), so "the last result of each suite" cannot be recovered.

Add one history file, appended per suite run: module-qualified suite name, pass or fail, date, game and Coop
versions, and the id and version of each mod the module requires. Say whether a failed `end` check fails the suites
of that run. The file's folder is a setting, so it can sit on a share both PCs see (decision 3).

**Built 2026-12-28.** `history.jsonl`, one line per suite and launch; the format is in
`docs/INGAME-TEST-HARNESS.md` ("Results history"). The folder is `test --history-dir DIR`, else
`MODDERLORDS_TEST_HISTORY_DIR`, else the tests folder. A failed `end` check changes no suite's result and marks every
line of its launch `endFailed`; `launchFailed` does the same for a failure that is the launcher's own. Step 3 reads it
with `TestHistory.Read(folder)` and `TestHistory.Latest(entries)` (ModderLords.Core), and counts a suite as passed
only by `TestHistoryEntry.Passed`. Nothing in the Foundry reads it yet.

## 3. Link rows to in-game tests

**Change.**

- The suite list comes from `TestSuites.Modules()` (the suites are embedded in ModderLords.Core, which Foundry.Core
  already references), filtered to modules whose `requires` names the mod's id. Not from source files.
- `suites` from step A. The Table grid is read-only today (`MainWindow.xaml:59`) and nothing saves a table from the
  UI: this step adds a row detail pane with a suite picker, and saving.
- A request kind, `tests`, proposes which suites cover which rows and lists the rows with none. It writes only
  `suites`, by row id.
- Per row and per feature: **built, by reading** (step 1) and **passed in game**: every linked suite's latest entry
  in the history passed, on the mod version in `status.json` and the installed Coop version.
- The Status tab shows "3 of 11 rows passed in game" beside each feature. Per decision 1, a feature whose rows all
  passed may be offered as Working with one click.

**Done when.** After a `bellum` module run, Bellum's linked rows show "passed in game" and the rest show no suite.

**Built 2026-12-28.**

- `InGame` (Core) lists a mod's suites from `TestSuites.Modules()`, resolves the names in a row's `suites`
  (`module/suite`, or a bare name only one suite has), reads the history with `TestHistory.Read` and `Latest`, and
  gives each row a state: no suite, unknown suite, failed, not run, other version, passed.
- The current Coop version is the newest one in the history, since the Foundry is not on the game PC.
- The history folder is `MODDERLORDS_TEST_HISTORY_DIR`, else `testHistoryDir` in the Foundry's `settings.json`, else
  the harness's tests folder. It is read at start, when a mod is added and on Refresh.
- Table tab: an In game column, a pane for the selected row with a suite picker, and **Save links**, which writes
  only that row's `suites` through the file's own JSON (`TableFile`) and refuses when the file changed.
- Request kind `tests` and **Propose test links**: `tests.json` is merged by row id, `suites` only.
- Status tab: "N of M rows passed in game" per feature and in the heading, and **Mark working** when all of a
  feature's rows passed.
- Details are in `FOUNDRY.md`, under "In-game tests".

Not built: checked against a real `bellum` run (the check used a hand-made history); a filter for the suite list
(Bellum has 72); telling a pass on a newer mod version from one on an older; reading the history off the window's
thread, which a slow share would want.

## 5b. Update instead of redo

After A, 1, 3 and 4, so their fields survive.

- **Intake:** today a mod whose folder exists is refused (`Intake.cs:49`). Add "New version": the old `module` and
  `code` move to `previous`, and `changed.json` lists files added, removed and changed, by hash of the decompiled
  file ignoring whitespace (of the source file, for a mod that came with source).
- **Background ids** are renumbered on every read (`Checklist.cs:89`), so a new version would shift every `covers`
  and `clear`. Match old parts to new by kind, what and where, and rewrite them; unmatched old ids are dropped and
  listed.
- **Request kind `update`:** maps only the changed files against the existing table and writes `update.json`: rows to
  add, change (by id) or drop (by id).
- **Its own merge**, not the review's: it can drop a row, does not mark rows "Second pass", needs no pattern on a
  change, and leaves the mod's step and attention alone. Dropped ids leave feature lists; the app says which
  features changed.

**Built 2026-12-28.**

- **New version…** on a mod's page takes a zip, a folder or the mod's own link (`Intake.NewVersionAsync`). The new
  files are made ready beside the old ones with the same steps as a new mod; the swap to `previous` is last and is
  undone if it fails. Only one `previous` is kept.
- `Versions` (Core) writes `changed.json`: source files by a hash that ignores whitespace, other files under
  `module` byte for byte, and what happened to the background parts.
- Old background parts are matched to new by kind, what and where; `covers` and `clear` are rewritten in the
  table's own JSON, and parts that went are listed. `reading` entries of changed and removed files are taken off.
- Request kind `update` (`Instructions.Update`, `RequestKind.KeepsStep`) and its own merge (`TableUpdates`):
  add, change and drop by id, checked like a map's rows, through the JSON tree so untouched fields stay.
- Dropped ids leave `features.json`; an emptied feature is kept and named. `update-log.json` keeps each result,
  and the Summary tab shows it in a New version box with **Update the table**.
- Details are in `FOUNDRY.md`, under "A new version of a mod".

Not built: a size worked out by the app (the update chat gives it, by the map's bands); changed answers for the
background areas (`areas`) in an update; placing new rows in features (write the board text again); a diff view
of a changed file; keeping more than one earlier version; checking for new versions of a mod by itself. Checked
with Proven Steel and made-up versions of it, not with a real new release of a mod.

## 5c. Split big mods in the app

One chat takes one request: `listen.ps1` hands over one file and exits, the app blocks a second request per mod
(`MainViewModel.cs:406`), and requests of one kind share one instructions file (`Requests.cs:42`). So this step keeps
one request. For a mod over 60,000 lines (of `code`, or of source files under `module`), the app writes `parts.json`
(parts cut by namespace and file-name keywords, balanced by lines, each with its files and background parts) and the
map instructions tell the chat to give one helper each part and merge. The chat's progress lines name the part, and
the Summary tab shows them. A review may reuse the cut or make its own.

**Built 2026-12-28.**

- `Parts` (Core) counts lines over the files `Reading` counts and, over 60,000, cuts them: sibling files stay
  together, then namespace, then folders, then the leading word of the file name, then alphabetical runs. Words
  are joined in alphabetical order and folders are dealt out by size, towards 20,000 lines and never past 25,000.
- 20,000 was picked from the two mods over the threshold: Bellum Civile comes to 14 parts and RBM to 11, each one
  a helper can read through. 15,000 gave 19 and 15 parts to merge; 25,000 gave 11 and 9, with parts of up to 31,000 lines.
- `parts.json` holds each part's files and background ids, and the shared background parts. The app writes it at
  intake, on a new version, before every map, and on load when the source no longer matches it.
- The map's instructions for a mod with parts: one helper each part on the chat's own model, what a helper
  returns, what stays with the chat, and the progress line "Part 3 of 14, Court: done, 41 rows". The second pass is
  told it may use the cut or make its own. An update names the parts only past 60,000 changed lines. A mod under
  the threshold gets its instructions unchanged, checked byte for byte against the build before this.
- The Summary tab's **Parts** block, with each part's latest state while a request runs.
- Details are in `FOUNDRY.md`, under "Big mods are mapped in parts".

Not built: a cut by meaning (Bellum's parts are mostly alphabetical runs of leading words, so only Court, Feudal
and Patches are one subject each); splitting a part by its background parts (Bellum's Patches part holds 299 of
837); keeping a folder together when its files are in two namespaces; per-file line counts in `parts.json`; a
check that the chat used helpers or the cut at all; one request per part (step D's later version). Checked
against copies of the four mods' source and a hand-made progress file, not with a real map of a big mod.

## D. A new session per request

Andy agreed to add this on 2026-12-28. It needs no Foundry change to start, so it can come before step A.

**Problem.** Every request lands in one long chat. Its window fills and is summarized, which can lose the standing
rules; a review is only independent if that chat remembers to hand it to helpers; and one chat takes one request at a
time.

**Change, first version (no app change).**

- The connected chat becomes a dispatcher. When `listen.ps1` hands over a request, it starts a new session with the
  request's instructions file, `connect.md` and the house rules as the whole brief, then restarts the listener at
  once. It does none of the work itself.
- The new session does the job as `connect.md` describes: progress lines and the `done` file, with its own session
  id in it so the app counts that session's usage. The
  dispatcher writes `done` with `ok: false` only if the session could not be started.
- Sessions go in the Bannerlord group in the sidebar, titled "Foundry: <mod>, <kind>".
- `connect.md` (`Requests.ConnectText`) gains the dispatcher's rules, and says the session id in the `done` file is
  the session's that did the work, not the dispatcher's.
- The dispatcher can start a second mod's request while the first runs. The app still blocks a second request for
  the same mod (`MainViewModel.cs:406`), which is right.

**Model.** The session that splits, briefs and merges can run on Opus at medium effort. The helpers that read the
code decide the quality, and they inherit their session's model unless told otherwise. Before settling this, run one
mod's second pass both ways and compare the findings and the usage. Until then, helpers stay on the model used on
2026-12-28.

**To check before building.** Whether a session can be started directly into a sidebar group or must be moved after;
whether a started session can be given its model and effort at start; what the dispatcher sees when a session ends,
and whether the app's request timeout needs to know the work moved.

**Later version.** The Foundry starts the session itself and no connected chat is needed. That changes `listen.ps1`,
`connect.md` and how the app shows "connected", so it is its own step after 5c. With it, step 5c could send one
request per part instead of one request with a part list.

**Done when.** A map, a review and a board request for one mod each run in their own session, the dispatcher's
context does not grow with the work, and two mods can be mapped at the same time.

## Smaller items

- **Already supported?** Step 1's question covers it. For the warning before a large map, match the mod's id against
  `shipped.json` and the test modules' `requires`, not folder names under `coop-compat/`.

## Not in this plan

- Running anything in a game from the Foundry.
- Changing the size bands.
- A target per part for huge mods on the board. Still Andy's decision.

## What the check changed

The first draft was wrong or thin in these ways, each confirmed in code by the checking agent:

- Its board rule ("working only when every row is built") would have put Bellum back at 0 working, because real
  features mix built and unbuilt rows. Now progress is counted by row.
- Rows had no id, so hand-set fields would be lost on a re-map and feature lists would go stale. Step A is new.
- "The existing merge applies an update" was false: the merge cannot drop rows, forces the mod's step, and a new
  version renumbers every background id. Step 5b now has its own merge, intake path and id remapping.
- Weights of 1, 3 and 9 with a default of 3 would have tripled old counts and hit a silent cap at 1000 in the worker.
- The harness records no mod version, drops the module from suite names and keeps only 50 runs. Step H is now a
  required harness PR, not a maybe.
- The suite list is embedded in ModderLords.Core, not readable from source files by an installed Foundry.
- New request kinds would have been treated as a map or review and moved the mod's step.
- Reading our module contradicts the chat's standing rules in `connect.md` unless they are changed.
- A second review would have overwritten the maintainer's fault states.
- The 60-feature limit also needs the worker's body limit raised and two pinned tests changed.
- One chat cannot take several requests, so the in-app split keeps one request.
