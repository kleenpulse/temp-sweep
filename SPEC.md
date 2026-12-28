# SPEC — TempSweep: Agents page + weekly report

Source: feature request on X, 2026-12-28: "a weekly report showing how much storage each agent is
consuming … especially for people using multiple coding agents". Scope = this feature only.

## §G Goals

- G1: 1 page answers "how much disk does each coding agent use, ∧ how did it change in a week".
- G2: report can come to user weekly w/o app resident in background.

## §C Constraints

- C1: C# 5 / .NET Framework 4.8 / csc from Windows. ⊥ packages, ⊥ SDK. exe stays ~350 KB.
- C2: nothing leaves PC. ⊥ network.
- C3: ⊥ admin prompt.
- C4: reuse window parts (`DrawRow`, `Details`, `Track`, `Chip`); ⊥ new visual language.
- C5: Bun = build + test. Tests drive real exe ∈ throwaway home.

## §I Interfaces

- I.page: rail screen `Agents` (after Big Folders). total + change, row per agent, folders + past weeks on open.
- I.weekly: tick "Open this report every Monday at 10:00" → Task Scheduler task `TempSweep weekly report` → `TempSweep.exe --weekly`.
- I.arg.weekly: `--weekly` = open window on Agents page, measure agents first.
- I.arg.agents: `--scan --agents` + (`--all` | `--home DIR`) → report gains `agents[]`: `{id, name, bytes, since, change, paths[{path, bytes}]}`.
- I.arg.history: `--history FILE` = readings file for run w/o window. absent → nothing stored.
- I.file: `%LOCALAPPDATA%\TempSweep\agents.txt`, line = `id \t utc \t bytes`.
- I.catalog: `app/Agents.cs` = list of agents + folders.

## §V Invariants

- V1: agent folders read-only. ⊥ delete path from this page. measure via `Engine.MeasureOnDisk` (Guard refuses delete).
- V2: byte counted once. folder of agent A inside folder of agent B → A's only (e.g. `.gemini\antigravity`, Claude extension ∈ `.antigravity-ide\extensions`).
- V3: ⊥ follow junction|symlink: inside folder, folder itself, ∨ any folder above it up to profile|Local|Roaming|Temp.
- V4: change shown ⇒ date of compared reading shown. compared = reading ≥ 3.5 d old closest to 7 d, else closest before today, none → "First reading".
- V5: ≤ 1 reading per agent per local day (last wins). readings > 60 d dropped.
- V6: stopped measure ⊥ stored ∧ ⊥ compared.
- V7: ∀ catalog agents stored, 0 bytes too → agent installed|removed later still shows true change.
- V8: readings file unreadable ∨ holds a line that is no reading → ⊥ overwrite; user told. write = new file beside + replace, ⊥ truncate in place.
- V9: agent bytes ⊥ in Overview totals, ⊥ in `rows[]` (some folders already have row there).
- V10: weekly task off until user ticks. tick shows what Windows holds, ⊥ remembered flag. untick deletes task; task already gone = success. after any change, failed too, tick = asked again from Windows. first start ⊥ in past.
- V11: second window (weekly) ⊥ lose readings to older open window → readings in own file, read again at each store.
- V12: agent size = space taken on disk. sparse|compressed file → allocated size, ⊥ length. (hard links still count per name: known limit.)
- V13: global bun|npm packages of an agent count for it, `-win…` sibling package too.

## §T Tasks

id|status|task|cites
T1|x|`app/Agents.cs`: agent list + `Readings`; `Brain.MeasureAgents` w/ nested folders skipped|V1,V2,V3,V4,V5,V7,V8,V11,I.catalog,I.file
T2|x|CLI `--agents`, `--history`, JSON `agents[]`; tests|V2,V3,V4,V5,V7,V8,V9,I.arg.agents,I.arg.history
T3|x|Agents page: total, rows, past weeks, stop, empty states, icon|V1,V4,V6,V9,I.page
T4|x|`app/Schedule.cs` + tick + `--weekly`|V10,C3,I.weekly,I.arg.weekly
T5|x|README: Use, Command line, Layout, Contributing|I.page,I.weekly,I.arg.agents
T6|x|verify: `bun test`, real window both themes, task on → fires → off|V10

## §B Bugs

id|date|cause|fix
B1|2026-12-28|`FileInfo.Length` of sparse file = claimed size: 34 empty demo files ∈ Temp\claude showed as 73 GB of Claude Code|V12
B2|2026-12-28|only last folder of path checked for link; nested bytes subtracted from parent that never held them, clamp to 0 hid it|V2,V3
B3|2026-12-28|unparsable history lines skipped, then file rewritten w/o them; write truncated first|V8
B4|2026-12-28|failed untick guessed tick state instead of asking Windows|V10
B5|2026-12-28|Codex installed as global bun package not in list → shown as absent|V13
