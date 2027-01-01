# Notes for coding agents

ModderLords is a Bannerlord mod loader that also hosts the Bannerlord Coop dedicated server. C#/.NET 10, WPF app.
**Start with `docs/PROJECT.md`**: what it is, its parts, how a change ships, and the traps. `README.md` has every tab and
setting, and `docs/DEVELOPMENT.md` how it is built.

## Releasing

**Follow `docs/RELEASING.md` step by step.** Installed copies update themselves from GitHub releases, so a published
release reaches every user at once. Never publish (step 7) without the maintainer's explicit go-ahead.

Test builds go out as prereleases with a suffixed tag, which installed copies ignore.

## Testing in the game

The in-game test harness runs scripted checks inside a real game (single player or Coop). **To add tests, follow
`docs/WRITING-TEST-MODULES.md`**: what a step can reach, the run loop (`ModderLords.Cli test --list`, `--modules`,
`--single-player`), and how to make a test module. The design is in `docs/INGAME-TEST-HARNESS.md`.

Coop suites share worlds by default, so write them for a used world, and mark one `"world": "fresh"` only when it needs
it. After a fix, run only the suites it touches; run the whole module once, before the PR.

## Working rules

- **Start from GitHub state.** `git fetch`, branch from `origin/main`, one PR per change.
- **Never stack PRs, and never push to a merged PR's branch.** Check merged work by content:

  ```powershell
  git merge-base --is-ancestor <sha> origin/main
  ```

- **Agents merge only when the maintainer says so**, in chat, for that PR. Before merging, check CI is green and the
  PR is mergeable, and merge that one PR only. A go-ahead for one PR is not a go-ahead for the next.
- **The public server list needs the maintainer's explicit OK.** `src/ModderLords.Core/live-servers.json` reaches every
  player as soon as it is on `main`, without a release. Never merge a change to it (a new server, address, mod or
  revision) unless the maintainer said yes to that change in chat. A standing permission to merge does not cover it.
- **Close any running ModderLords before building.** A running dev build locks the App's output exe.
- **A PR that adds or changes a feature updates `docs/HOW-IT-WORKS.md` in the same PR.** Not at release time: Part 1
  is the app's built-in help (Help, F1), so a stale line is wrong help the day the PR merges.
  - Part 1 for anything a player or host sees: a tab, button, setting, window, banner or rule that is new, renamed,
    moved, removed or behaves differently. Add `help-keywords` for words people would search, and `help-tab` when the
    article is about one tab.
  - Part 2 for how it works underneath: a new module, channel, message, launch step or contract.
  - `README.md` too, where it describes the tab or setting that changed.
  - A fix that changes nothing anyone can see needs none of this. Say so in the PR's checklist.
- **New Coop compat for a mod is a module of its own** in `coop-compat/`, never a new layer in
  `src/ModderLords.CompatSync.Coop`. Follow `coop-compat/README.md`, which also lists every place a new module is named.
- **Run the app for UI changes.** A green build proves nothing for UI. Never drive the desktop while someone is using the machine; take a screenshot first.
- **Windows PowerShell 5.1:**
  - Pass commit messages and release notes via files (`git commit -F`, `--notes-file`).
  - Build non-ASCII characters in scripts from code points, e.g. `[char]0x2026`.
- **Licensing:** never copy code from Bannerlord Coop or HexTool. Both are source-available only.
