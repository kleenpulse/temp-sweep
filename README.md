# TempSweep

[![CI](https://github.com/kleenpulse/temp-sweep/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/kleenpulse/temp-sweep/actions/workflows/ci.yml)

A small native Windows app that cleans stale files out of the Temp folder with one click.

![The TempSweep window: four groups of stale files with their sizes, a keep window of 24 hours, and a Clean button](docs/screenshot.png)

*The window after a scan. This screenshot was taken on a sample folder, not a real Temp folder.*

Developer tools leave a lot behind in `%TEMP%`: Claude Code session scratch folders, the Cursor
sandbox cache, Playwright and Puppeteer browser profiles, test fixtures, compile caches. On the
machine this was written for, that had grown to 24 GB. TempSweep finds what is stale, shows it, and
removes it. It keeps anything touched recently, and any folder holding git commits that exist
nowhere else.

## Install

Download `TempSweep.exe` from the [latest release](https://github.com/kleenpulse/temp-sweep/releases/latest)
and run it. There is no installer. The exe is about 80 KB and needs nothing else.

- It needs Windows 10 (version 1903 or newer) or Windows 11. Both come with .NET Framework 4.8,
  which is all the app uses.
- The exe is not code-signed, so Windows SmartScreen may warn the first time you open it. Choose
  **More info**, then **Run anyway**. You can also [build it yourself](#build-and-test) in a few
  seconds.

## Use

Open `TempSweep.exe`. It scans the Temp folder (a second or two when Temp is small, longer when it
holds many files), shows what can go, and waits. Click **Clean**.

- Untick a row to leave that group alone.
- **Keep anything touched in the last** sets the keep window: 1 hour, 6 hours, 24 hours (default),
  3 days or 7 days.
- While it deletes, the button turns into **Stop**.

Deleted files do not go to the Recycle Bin. The space comes back straight away.

## What it removes, and what it never touches

| Group | Rule |
| --- | --- |
| Claude session scratch folders (`claude\s\*`) | removed when older than the keep window |
| `cursor-sandbox-cache`, `node-compile-cache`, `jest`, `pytest-of-*` | always removed, unless written to in the last 10 minutes |
| Other tool caches (`bunx-*`, `vscode-*`, ...) and browser automation profiles | removed when older than the keep window |
| Everything else at the top of Temp | removed when older than the keep window |

Safety rules, each covered by a test:

- **Age is measured by the newest file inside a folder**, using both the modified and the created
  date. A folder unpacked five minutes ago is recent even if its files carry old dates.
- **It never follows a junction or symlink.** The link is removed, the folder it points to is not.
- **It never deletes outside the folder it was started on**, and refuses to start on a drive root,
  a top-level folder or the user profile.
- **A folder holding git commits that are on no remote is kept** and listed. This is checked by
  reading the ref files; git itself is never run, so nothing inside a temp repository is executed.
- **In `claude\` only `s\*` is touched.** Live session state next to it is left alone.

Two more rules, not covered by a test:

- Files that are in use are skipped and counted.
- If the scan on screen is more than two minutes old, it is repeated before anything is deleted.

Known limit: uncommitted edits in a git clone are not detected. Only commits are. The keep window
covers recent edits, because editing a file makes its folder recent.

## Command line

With `--scan` or `--clean` the exe runs without a window and writes a JSON report. The tests use
this.

```
TempSweep.exe --scan  --report out.json
TempSweep.exe --clean --keep-hours 24 --report out.json
```

`--root DIR` points it at another folder and `--now ISO-TIME` pins its clock. Both exist for the
tests.

## Build and test

Needs [Bun](https://bun.sh) and Windows. The C# compiler that ships with Windows does the
compiling, so there is no SDK to install and there are no packages.

```
bun run build    # writes dist\TempSweep.exe
bun test         # builds, then runs the exe against throwaway folders and checks the disk
```

The same `bun test` runs on GitHub Actions, on a Windows runner, for every push to `main` and every
pull request.

Bun is the build and test runner. The app is C# WinForms on .NET Framework 4.8 because Bun has no
native window toolkit, and this keeps the exe at about 80 KB with nothing to install.

## Layout

```
app\Engine.cs      scan and delete rules, no UI
app\MainForm.cs    the window
app\Program.cs     entry point and command line
app\TempSweep.ico  the icon, embedded in the exe
icon.ts            draws the icon (bun run icon); only needed to change it
build.ts           build script
engine.test.ts     end-to-end tests
.github\workflows  CI: runs bun test on Windows
```

## Contributing

Issues and pull requests are welcome. A change to what gets deleted needs a test in
`engine.test.ts` that checks the disk afterwards. If a tool you use leaves a cache in Temp that
should have its own rule, open an issue with the folder name pattern.

## License

[MIT](LICENSE)
