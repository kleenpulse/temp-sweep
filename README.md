# TempSweep

[![CI](https://github.com/kleenpulse/temp-sweep/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/kleenpulse/temp-sweep/actions/workflows/ci.yml)

A small native Windows app that finds what is filling your C: drive, works out what is safe to clear,
and clears it with one click.

![The TempSweep window in use: the Developer page lists caches with a verdict each, one row opens to say why it is held back, then a click on Clean clears 55.11 GB and the bar at the foot shows the drive with 117.87 GB free](docs/demo.gif)

*The window on a made-up profile. The sizes are not from a real PC, and a real clean can take longer.*

Developer tools hide their caches in places nobody opens: Bun, uv, npm, Go, Playwright, editors,
the graphics driver. On the PC this was written for, the Temp folder alone had grown to 24 GB, and
the caches outside it later held about 50 GB. TempSweep knows where these are. For each one it
checks whether a program is using it and whether projects depend on it, then gives a verdict in
plain words. In the Temp folder it also looks for work that exists nowhere else: git commits that
are on no remote, and source files somebody edited there.

## Install

Download `TempSweep.exe` from the [latest release](https://github.com/kleenpulse/temp-sweep/releases/latest)
and run it. There is no installer. The exe is about 350 KB and needs nothing else.

- It needs Windows 10 (version 1903 or newer) or Windows 11. Both come with .NET Framework 4.8,
  which is all the app uses.
- The exe is not code-signed, so Windows SmartScreen may warn the first time you open it. Choose
  **More info**, then **Run anyway**. You can also [build it yourself](#build-and-test) in a few
  seconds.

## Use

Open `TempSweep.exe`. It looks at the drive, which takes a few seconds (longer when the caches are
large), and waits. Click **Clean**.

- Every row has a verdict. Rows that are safe start ticked. Rows that cost you something start
  unticked. Rows that are in use, or that would break a project, have no tick box.
- Click a row to see why it got that verdict, where it is on disk, and what is in it.
- The bar at the foot is the whole drive. Tall bars are used and low ones are free. The amber ones
  are what the ticked rows would give back.
- The app remembers which rows you tick and untick.
- **Big Folders** measures the largest folders on the drive, including ones the app does not know,
  and shows how much they grew since the last time. It is only a report.
- **Agents** shows how much each coding agent keeps on the PC (Claude Code, Codex, Cursor, Copilot,
  Gemini, OpenCode and more), and what changed in a week. See [below](#the-weekly-agents-report).
- **Keep the last**, on the Temp card, sets the keep window: 1 hour, 6 hours, 24 hours (default),
  3 days or 7 days.
- While it deletes, the button turns into **Stop**.
- It follows the dark or light mode of Windows until you pick one. `F5` looks again, `[` folds the
  rail, and `Esc` closes an open row.

Deleted files do not go to the Recycle Bin. The space comes back straight away.

## The weekly Agents report

The **Agents** page adds up everything an agent keeps under your user profile: its program when it is
installed there, global Bun and npm packages, editor extensions, caches and past sessions. Click an
agent to see each folder with its size. The page only measures. Nothing on it can be cleaned.

- Each time the page measures, it keeps the sizes of that day in
  `%LOCALAPPDATA%\TempSweep\agents.txt`, for 60 days. Nothing leaves your PC.
- The change is against the reading closest to a week old. One from the last three days is only used when
  there is nothing older. The date is always shown.
- Tick **Open this report every Monday at 10:00** and Windows opens the app on this page once a week.
  It is a normal task in Task Scheduler, called "TempSweep weekly report". It is off until you tick it,
  and unticking removes it. If you move `TempSweep.exe`, tick it again. Untick it before you delete the
  app.
- A folder that belongs to one agent but sits inside another's counts once, for the agent it belongs to.
- Known limits: work an agent leaves inside your projects is not counted, nor is an agent installed with
  another package manager, such as pnpm, pip, winget or Scoop, or anything reached through a junction or
  symlink. A file with several hard links counts once for each.

## What it removes, and what it never touches

In the Temp folder:

| Group | Rule |
| --- | --- |
| Claude session scratch folders (`claude\s\*`) | removed when older than the keep window |
| `cursor-sandbox-cache`, `node-compile-cache`, `jest`, `pytest-of-*` | always removed, unless written to in the last 10 minutes |
| Other tool caches (`bunx-*`, `vscode-*`, ...) and browser automation profiles | removed when older than the keep window |
| Folders with edited source files, and patch files | kept, in their own unticked row |
| Everything else at the top of Temp | removed when older than the keep window |

Outside the Temp folder:

| Row | Starts |
| --- | --- |
| Packages of Bun, uv, npm, pnpm, Yarn, pip, Go, Cargo and Gradle; downloads of Electron and node-gyp | ticked |
| Graphics shader caches, Spotify streaming cache, editor installers and crash reports, browser web caches, crash dumps | ticked |
| Old Playwright browsers (the newest of each stays), Hugging Face models | unticked |
| Turn off hibernation (Windows asks for permission first) | unticked |
| Any cache on another drive | unticked |
| Windows page file, Claude session history, Spotify downloads | shown, never touched |

Safety rules, each covered by a test:

- **Age is measured by the newest file inside a folder**, using both the modified and the created
  date. A folder unpacked five minutes ago is recent even if its files carry old dates.
- **It never follows a junction or symlink.** The link is removed, the folder it points to is not.
- **It never deletes outside the folder it was started on**, and refuses to start on a drive root,
  a top-level folder or the user profile.
- **A folder holding git commits that are on no remote is kept** and listed. This is checked by
  reading the ref files; git itself is never run, so nothing inside a temp repository is executed.
- **In `claude\` only `s\*` is touched.** Live session state next to it is left alone.
- **A folder that a running program mentions** in its path or command line is kept. So is a cache
  whose tool holds its lock, or that something wrote to in the last 10 minutes.
- **A folder is renamed before it is deleted.** Windows refuses that while a program has a file
  inside it open, so a folder in use stays whole instead of being half deleted.
- **A package store that projects link into is refused.** pnpm and Bun can keep one shared store and
  link `node_modules` to it. Clearing it would break projects that work today.
- **A folder named in a setting has to look like that cache.** If a setting points at your documents
  by mistake, the row says "Not recognised" and nothing is deleted.
- **Source files edited in Temp are kept.** A file counts as edited when it was saved more than five
  minutes after it was created. `node_modules`, `dist` and similar folders are ignored.
- **Claude's own folders in your profile (`.claude*`) cannot be cleaned at all.**

Two more, not covered by a test:

- If the look on screen is more than two minutes old, Temp is scanned again before anything is
  deleted.
- Running programs are always checked again right before a delete.

Known limits: a program that uses a folder without naming it on its command line is only noticed when
the rename fails. Uncommitted edits made within five minutes of creating a file look like a plain
copy, and only the keep window protects them.

## Command line

With `--scan` or `--clean` the exe runs without a window and writes a JSON report. The tests use
this.

```
TempSweep.exe --scan  --report out.json                    # the Temp folder
TempSweep.exe --scan  --all --report out.json              # and every known cache
TempSweep.exe --scan  --all --agents --report out.json     # and every coding agent
TempSweep.exe --clean --all --only uv,npm --report out.json
```

`--clean` clears the rows that start ticked, or exactly the ones in `--only`. It never changes
hibernation. `--keep-hours N` sets the keep window. `--history FILE` compares the agents with the
readings in that file and adds this one; without it no reading is kept. `--root DIR` points it at
another Temp folder, `--home DIR` at another user profile, and `--now ISO-TIME` pins its clock. These
three exist for the tests.

## Build and test

Needs [Bun](https://bun.sh) and Windows. The C# compiler that ships with Windows does the
compiling, so there is no SDK to install and there are no packages.

```
bun run build    # writes dist\TempSweep.exe
bun test         # builds, then runs the exe against throwaway folders and checks the disk
```

The same `bun test` runs on GitHub Actions, on a Windows runner, for every push to `main` and every
pull request.

Bun is the build and test runner. The app is C# and WPF on .NET Framework 4.8 because Bun has no
native window toolkit, and this keeps the exe at about 350 KB with nothing to install. The tests run
the exe without its window, so look at the window yourself after a change to it.

## Layout

```
app\Catalog.cs     the known caches: where they are, what clearing costs
app\Brain.cs       judges every row, cleans the ticked ones, writes the report
app\Engine.cs      scan and delete rules for one folder
app\Agents.cs      the known coding agents, and their past sizes
app\Schedule.cs    the weekly task in Windows' Task Scheduler
app\Running.cs     which running program uses which folder
app\Memory.cs      your ticks, past sizes and theme (%LOCALAPPDATA%\TempSweep\memory.txt)
app\MainWindow.cs  the window: its screens, rows and buttons
app\Shell.xaml     the frame of the window: rail, page and bar
app\Look.xaml      type, buttons and scrolling
app\Look.cs        colours of both themes, icons and motion
app\DriveStrip.cs  the drive as a row of bars
app\Program.cs     entry point and command line
app\app.manifest   tells Windows the app handles every screen scale
app\TempSweep.ico  the icon, embedded in the exe
app\fonts          the fonts, embedded in the exe, and the script that cut them
icon.ts            draws the icon (bun run icon); only needed to change it
build.ts           build script
engine.test.ts     end-to-end tests
.github\workflows  CI: runs bun test on Windows
```

## Contributing

Issues and pull requests are welcome. A change to what gets deleted needs a test in
`engine.test.ts` that checks the disk afterwards. A new cache is one entry in
`app\Catalog.cs`: where it is, what clearing it costs, and how to recognise it. A new coding agent is
one line in `app\Agents.cs`: its folders, the ids of its editor extensions and the names of its npm packages.

## License

[MIT](LICENSE). The fonts and icons inside the exe have their own licences: see
[THIRD-PARTY.md](THIRD-PARTY.md).
