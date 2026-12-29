# Your servers

Status: **agreed 2026-12-28; both parts of the build order are built.** Written 2026-12-28 after the maintainer tried to manage the first Live Server (Lab Rat 1,
on a Linux machine) from the app and could not tell how to connect to it.

## The problem

A server is managed by opening the profile it was launched from. Nothing on screen says so.

What happened: with the profile `!Modular` open, the maintainer picked the Linux machine under **Where the server runs**.
That changed where `!Modular` would run its own server. It did not connect to the server already running there, and
nothing said that server existed, that it was not connected, or what to do instead.

Reading the code turned up four more problems on the same path:

| # | Today | Where |
|---|---|---|
| A | Once connected to a Linux server, you cannot open another profile without stopping the server for everyone. The app says "Stop the server before switching profiles". The only other way out is to close ModderLords. | `MainViewModel.SwitchTo`, `LiveServersViewModel` |
| B | Launching a second profile on the same machine is not checked for ports. Every profile starts with 4200 and 7210, so the two would collide. | `HostViewModel.LaunchOnce` skips the port check for a Linux server |
| C | Reconnecting runs the full launch preparation on this PC (server folder links, config files), though it should only watch. A PC that lacks the Coop server package cannot connect at all, and a missing mod can stop it too. | `LaunchOnce` calls `LaunchSession.Prepare` with side effects when `attach` is true |
| D | The machine knows a server only by a shortened name (`lab-rat-1`). Two profiles whose names shorten to the same thing would share one server folder, and the second launch would replace the first server. | `RemoteHosts.Slug` |

## Decisions

| # | Proposed | Why |
|---|---|---|
| 1 | Profiles stay as they are underneath. The app shows **servers**, and opening one opens its profile. | The profile holds the mods, settings and world. A second kind of object would have to be kept in step with it. |
| 2 | The list shows servers on the machines you added, and a server this PC is running now. It does **not** list every profile. | There are 38 profiles on the maintainer's PC and one server. |
| 3 | One line at the top of the window, on every tab in Host mode, says what you are connected to. | The Console is the only place that shows it today. |
| 4 | **Disconnect** is separate from **Stop**. Disconnect leaves the server running. | Stopping a public server to look at another profile is wrong (problem A). |
| 5 | Connecting only watches. It writes nothing on this PC but the profile's own record. | Problem C. |
| 6 | The machine keeps each server's full profile name. | Problem D, and the list can then show "Lab Rat 1" rather than `lab-rat-1`. |
| 7 | The list stays behind **Are you Cool?**, as Linux hosting is, unless a machine was already added. The line at the top is for every host. | Linux hosting is being kept quiet. |

## What it looks like

### The line at the top

Under the toolbar, Host mode only:

| State | Text | Button |
|---|---|---|
| Nothing running | Not connected to a server | |
| Connecting | Connecting to Lab Rat 1 on potato… | |
| Linux server | **Connected to Lab Rat 1 on potato** · up · 2 players | Disconnect |
| This PC | **Hosting !Modular on this PC** · up · 2 players | |
| Starting | **Connected to Lab Rat 1 on potato** · loading the world | Disconnect |
| Lost | Lost the connection to potato. The server is probably still running; trying again… | Disconnect |

When nothing is connected but a server is running on one of your machines, the line says so:
"Not connected. Lab Rat 1 is running on potato." with **Manage**.

### Your servers, at the top of the Host tab

| Server | Where | Status | |
|---|---|---|---|
| Lab Rat 1 *(Live Server)* | potato | Up · 0 players | **Manage** |
| Winter | potato | Stopped | **Open** |
| old-test | potato | Running, no profile on this PC | |

- **Manage** opens the profile and connects. **Open** opens the profile only; **Launch server** starts it.
- The row you are connected to is marked **Connected** and has **Disconnect** in place of Manage.
- A running server with no profile here is shown without a button, with a tooltip that says why. A stopped one with no
  profile here is hidden: it is left over from an old test (there are two on potato).
- A machine that does not answer gets one row: "potato: could not be reached", with the reason in the tooltip.
- **Refresh**, and **Add Linux server…**, which moves here from below.

### Where the server runs

- Renamed **Run this profile's server on**, with the profile's name in the line under it.
- Picking a machine that already runs another profile's server asks:

  > potato is already running **Lab Rat 1**. What do you want to do?
  > **Manage Lab Rat 1** · **Run !Modular there too** · **Cancel**

  Only servers this PC can manage are asked about; the launch check covers the rest.

  Manage puts the choice back as it was, then opens the other profile. Adding a new machine asks the same.

### Launch server

Before a launch on a Linux machine sends anything, it stops with a reason when:

- another running server there uses the same join port. It names the server and suggests the next free port. The engine
  port is not compared: the Linux server never opens it (checked on the maintainer's machine).
- the server folder there belongs to a profile with another name (problem D).

## How it works underneath

**Reading a machine's servers.** One SSH command per machine returns, for each folder in `/opt/modderlords/servers`
(not `.old` or `.new`): the unit's state, join port, profile name, Live Server mark, and the last
state and player count from its log. The log is read from the end, with a limit, so a large one costs little.

- New `RemoteServerList` in `ModderLords.Remote`, with the parsing apart from the SSH so it can be tested.
- `remote servers` in the CLI prints the same list.
- It only reads. It never starts, stops or changes anything.

**Profile name.** Setup writes `profile.name` next to `save.name`. A server set up before this has none, so its short
name is shown until its next launch or update. A profile matches a server when it is set to run on that machine and its
short name is the same.

**When it reads.** When Host mode opens, when the Host tab is shown, after a launch, stop or disconnect, on **Refresh**,
and every 30 seconds while the Host tab is in front. Never on the UI thread. One machine that is off does not hold up
the others.

**Connecting.** `ReattachIfRunningAsync` stays the one way in, so opening the app on a profile, picking a profile and
**Manage** all behave the same. The reconnect prepares with `applySideEffects: false`, which skips the links, config
files and edits to mod files, and lists missing mods instead of refusing. That call still refuses without the Coop server
package (`ServerPaths.Validate`), so a reconnect must carry on without a plan: the Console, Characters, Mod settings,
time buttons and Stop need none. **Update server** does, and says so. When connecting fails, the line at the top says
why; today only the Console does.

**Disconnecting.** Today's `LeaveServerRunning` is only for closing the app. It cancels the watcher, but the launch flow
goes on waiting for the server to exit. A proper disconnect has to end that flow without:

- recording the run as stopped or crashed, in the history or in reports
- starting the "reconnect once it is back" wait
- leaving the settings mirror, performance timer or log file open

**Switching profiles.** `SwitchTo` disconnects first when the server is on a Linux machine. For a server on this PC it
still refuses, since closing it would stop the game for its players. The same rule goes in using a verified profile, Live
Servers, the mode switch and updating ModderLords. **Rename and delete still need the server stopped**: its folder on the
machine is named after the profile.

## Build order

Two pull requests, the second started after the first is merged.

### 1. Connect and disconnect safely

1. Disconnect, and switching profiles while connected to a Linux server.
2. Reconnecting without side effects on this PC.
3. The line at the top, without its "is running on potato" hint.
4. The launch checks: ports, and a folder that belongs to another profile. `profile.name` is written here.

On its own this fixes problems A to D.

### 2. The list

1. `RemoteServerList` and `remote servers`.
2. **Your servers** on the Host tab, with Manage, Open and Refresh.
3. The new wording, and the question when a machine already runs another server.
4. The hint in the line at the top.

Each updates `HOW-IT-WORKS.md` (Host on a Linux server, Hosting on a Linux machine, the Host tab, part 2) and `README.md`.

## Tests

- **Unit:** the list's parsing (running, stopped, starting, no name file, no log, odd names, a machine that prints extra
  text at login); matching profiles to servers; port and folder checks; no profile saved or history written by a
  disconnect.
- **App workflow tests** with a stand-in machine: Manage opens the right profile and connects; unsaved changes are asked
  about first, and Cancel changes nothing; switching disconnects and sends no stop; a server on this PC still refuses.
- **In the real app**, on the hidden desktop with throwaway data, against potato:
  - connect to a **test** server, disconnect, switch away and back, and check that its process never restarted
  - pull the network and see the line change, then recover
  - connect with this PC's server folder and mod folders compared before and after, then again with no server package
- **Lab Rat 1** is only connected to and disconnected from, with nobody playing. No stop, launch or settings change.

## Risks

| Risk | What limits it |
|---|---|
| A disconnect that stops a public server. | It never sends a command to the machine. The real test compares the server's process id before and after. |
| Something quietly relied on the full preparation when reconnecting. | Every use of the prepared plan after a reconnect is listed and checked first; the real test goes through each tab. |
| Disconnect touches the launch flow, which every host uses. | It is a separate way out, used only for a Linux server. The existing workflow tests cover hosting on this PC. |
| Manage throws away unsaved edits. | It goes through the same Save / Discard / Cancel question as switching profiles. |
| A slow or sleeping machine makes the app feel stuck. | Each machine is read in the background with a time limit. |

## Left for later

- **Managing from another PC.** The list shows a server, but without its profile that PC cannot manage it. The machine
  could keep a copy of the profile for any of your PCs to take. Mod folders differ between PCs, so it needs its own design.
- **Gameplay settings are shared by every profile on a PC.** The **Gameplay** tab edits one `mod-config.json`, which goes
  to the machine at each launch or update. Changing it for another profile also changes Lab Rat 1 the next time it is
  launched or updated. Worth fixing separately.
- Removing leftover server folders from a machine.
- Asking before **Stop** when players are online.

## Questions, answered 2026-12-28

1. **Where the list goes.** Proposed: the top of the **Host** tab, with the line at the top of the window as the shortcut.
   Agreed. The other choice was inside the **Profile** menu, which is always in reach but mixes two things again.
2. **Switching profiles while connected.** Proposed: disconnect without asking, because the server keeps running and
   Manage brings it back. Agreed. The other choice was to ask each time.
