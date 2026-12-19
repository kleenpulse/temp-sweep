// End-to-end tests: build the real exe, point it at a throwaway folder, check the disk afterwards.
// The exe's --now flag pins its clock, so "three days old" needs no waiting.
import { afterAll, beforeAll, expect, setDefaultTimeout, test } from "bun:test";
import {
  chmodSync,
  existsSync,
  mkdirSync,
  mkdtempSync,
  readFileSync,
  rmSync,
  statSync,
  symlinkSync,
  utimesSync,
  writeFileSync,
} from "node:fs";
import { tmpdir } from "node:os";
import { dirname, join } from "node:path";

const exe = join(import.meta.dir, "dist", "TempSweep.exe");
const HOUR = 3_600_000;
const MINUTE = 60_000;

let work = "";
let reports = 0;

type Report = {
  error?: string;
  deletableBytes: number;
  freedBytes?: number;
  removed?: number;
  locked?: string[];
  items: { name: string; category: string; verdict: string; bytes: number; files: number }[];
};

// On a machine that has not run them yet (a fresh CI runner), the C# compiler and the exe each
// take several seconds to start. Bun's default limit of 5 seconds is too short for that.
setDefaultTimeout(30_000);

beforeAll(() => {
  const build = Bun.spawnSync(["bun", join(import.meta.dir, "build.ts")], { stdout: "pipe", stderr: "pipe" });
  if (build.exitCode !== 0) throw new Error(`build failed:\n${build.stdout}\n${build.stderr}`);
  work = mkdtempSync(join(tmpdir(), "tempsweep-test-"));
}, 120_000);

afterAll(() => {
  if (work) rmSync(work, { recursive: true, force: true });
});

function newRoot(name: string): string {
  const root = join(work, name, "temp");
  mkdirSync(root, { recursive: true });
  return root;
}

function put(file: string, mtime?: Date, content = "x".repeat(1000)): void {
  mkdirSync(dirname(file), { recursive: true });
  writeFileSync(file, content);
  if (mtime) utimesSync(file, mtime, mtime);
}

function sweep(root: string, mode: "--scan" | "--clean", now: Date, keepHours = 24) {
  const reportFile = join(work, `report-${reports++}.json`);
  const run = Bun.spawnSync([
    exe, mode, "--root", root, "--keep-hours", String(keepHours), "--now", now.toISOString(), "--report", reportFile,
  ]);
  const report = JSON.parse(readFileSync(reportFile, "utf8")) as Report;
  const verdict = (name: string) => report.items.find((i) => i.name === name)?.verdict;
  return { code: run.exitCode, report, verdict };
}

// Everything the tests create is "now"; running the exe three days ahead makes it all stale.
const threeDaysOn = () => new Date(Date.now() + 72 * HOUR);

test("removes stale files and folders, keeps what was touched inside the window", () => {
  const root = newRoot("age");
  const now = threeDaysOn();
  put(join(root, "old-dir", "a", "b.txt"));
  put(join(root, "old-file.tmp"));
  put(join(root, "recent-dir", "deep", "live.txt"), new Date(now.getTime() - HOUR));
  put(join(root, "recent-file.tmp"), new Date(now.getTime() - 2 * HOUR));

  const { code, report, verdict } = sweep(root, "--clean", now);

  expect(code).toBe(0);
  expect(verdict("old-dir")).toBe("Delete");
  expect(verdict("recent-dir")).toBe("KeptRecent");
  expect(existsSync(join(root, "old-dir"))).toBe(false);
  expect(existsSync(join(root, "old-file.tmp"))).toBe(false);
  expect(existsSync(join(root, "recent-dir", "deep", "live.txt"))).toBe(true);
  expect(existsSync(join(root, "recent-file.tmp"))).toBe(true);
  expect(report.removed).toBe(2);
  expect(report.freedBytes).toBe(2000);
  expect(report.locked).toEqual([]);
});

test("a file with an old modified date but created just now counts as recent", () => {
  const root = newRoot("created");
  const now = new Date(Date.now() + HOUR);
  put(join(root, "unpacked", "old-looking.dll"), new Date(now.getTime() - 240 * HOUR));

  const { verdict } = sweep(root, "--clean", now);

  expect(verdict("unpacked")).toBe("KeptRecent");
  expect(existsSync(join(root, "unpacked", "old-looking.dll"))).toBe(true);
});

test("scan mode reports but deletes nothing", () => {
  const root = newRoot("scan");
  put(join(root, "old-dir", "a.txt"));

  const { report, verdict } = sweep(root, "--scan", threeDaysOn());

  expect(verdict("old-dir")).toBe("Delete");
  expect(report.deletableBytes).toBe(1000);
  expect(report.freedBytes).toBeUndefined();
  expect(existsSync(join(root, "old-dir", "a.txt"))).toBe(true);
});

test("known caches go even when recent, unless used in the last 10 minutes", () => {
  const root = newRoot("caches");
  const now = threeDaysOn();
  put(join(root, "node-compile-cache", "v24", "blob"), new Date(now.getTime() - HOUR));
  put(join(root, "pytest-of-someone", "pytest-1", "f.txt"), new Date(now.getTime() - 3 * HOUR));
  put(join(root, "jest", "cache", "blob"), new Date(now.getTime() - 2 * MINUTE));
  put(join(root, "bunx-123-tool@latest", "bin.js"), new Date(now.getTime() - HOUR));

  const { verdict } = sweep(root, "--clean", now);

  expect(existsSync(join(root, "node-compile-cache"))).toBe(false);
  expect(existsSync(join(root, "pytest-of-someone"))).toBe(false);
  expect(verdict("jest")).toBe("KeptRecent");
  expect(existsSync(join(root, "jest", "cache", "blob"))).toBe(true);
  // bunx folders are caches too, but follow the normal keep window.
  expect(verdict("bunx-123-tool@latest")).toBe("KeptRecent");
});

test("never follows a junction out of the folder", () => {
  const root = newRoot("junction");
  const outside = join(work, "junction", "outside");
  put(join(outside, "precious.txt"));
  put(join(root, "old-dir", "a.txt"));
  symlinkSync(outside, join(root, "old-dir", "link"), "junction");
  symlinkSync(outside, join(root, "top-link"), "junction");

  const { report } = sweep(root, "--clean", threeDaysOn());

  expect(existsSync(join(root, "old-dir"))).toBe(false);
  expect(existsSync(join(root, "top-link"))).toBe(false);
  expect(existsSync(join(outside, "precious.txt"))).toBe(true);
  // The target's size must not be counted as freed either.
  expect(report.freedBytes).toBe(1000);
});

test("deletes read-only files and paths longer than 260 characters", () => {
  const root = newRoot("awkward");
  const readOnly = join(root, "old-dir", "locked-down.txt");
  put(readOnly);
  chmodSync(readOnly, 0o444);
  expect(statSync(readOnly).mode & 0o200).toBe(0);

  let deep = join(root, "deep-dir");
  for (let i = 0; i < 25; i++) deep = join(deep, `segment-${String(i).padStart(4, "0")}`);
  const deepFile = join(deep, "file.txt");
  put(deepFile);
  expect(deepFile.length).toBeGreaterThan(300);

  const { report } = sweep(root, "--clean", threeDaysOn());

  expect(existsSync(join(root, "old-dir"))).toBe(false);
  expect(existsSync(join(root, "deep-dir"))).toBe(false);
  expect(report.locked).toEqual([]);
});

test("keeps a folder holding git commits that are on no remote", () => {
  const root = newRoot("git");
  const shaA = "a".repeat(40);
  const shaB = "b".repeat(40);
  const shaTag = "c".repeat(40);
  const head = "ref: refs/heads/main\n";

  // Local branch with a commit and no remote at all.
  put(join(root, "repo-local", ".git", "HEAD"), undefined, head);
  put(join(root, "repo-local", ".git", "refs", "heads", "main"), undefined, shaA + "\n");
  put(join(root, "repo-local", "work.ts"));

  // Local branch ahead of its remote, nested a few levels down.
  put(join(root, "repo-ahead", "x", "clone", ".git", "HEAD"), undefined, head);
  put(join(root, "repo-ahead", "x", "clone", ".git", "refs", "heads", "main"), undefined, shaB + "\n");
  put(join(root, "repo-ahead", "x", "clone", ".git", "refs", "remotes", "origin", "main"), undefined, shaA + "\n");

  // Branch tip equals the remote tip (packed refs): nothing would be lost.
  put(join(root, "repo-pushed", ".git", "HEAD"), undefined, head);
  put(join(root, "repo-pushed", ".git", "refs", "heads", "main"), undefined, shaA + "\n");
  put(
    join(root, "repo-pushed", ".git", "packed-refs"),
    undefined,
    `# pack-refs with: peeled fully-peeled sorted\n${shaA} refs/remotes/origin/main\n`,
  );

  // Detached at an annotated tag: the peeled line carries the commit.
  put(join(root, "repo-tag", ".git", "HEAD"), undefined, shaTag + "\n");
  put(
    join(root, "repo-tag", ".git", "packed-refs"),
    undefined,
    `${"d".repeat(40)} refs/tags/v1.0.0\n^${shaTag}\n`,
  );

  // A stash is work that exists nowhere else.
  put(join(root, "repo-stash", ".git", "HEAD"), undefined, head);
  put(join(root, "repo-stash", ".git", "refs", "stash"), undefined, shaB + "\n");

  // `git init` with no commits, and a bare .git stub like test fixtures leave behind.
  put(join(root, "repo-empty", ".git", "HEAD"), undefined, head);
  mkdirSync(join(root, "repo-stub", ".git"), { recursive: true });

  const { verdict } = sweep(root, "--clean", threeDaysOn());

  expect(verdict("repo-local")).toBe("KeptGitWork");
  expect(verdict("repo-ahead")).toBe("KeptGitWork");
  expect(verdict("repo-stash")).toBe("KeptGitWork");
  expect(existsSync(join(root, "repo-local", "work.ts"))).toBe(true);
  expect(existsSync(join(root, "repo-ahead"))).toBe(true);
  expect(existsSync(join(root, "repo-stash"))).toBe(true);
  expect(existsSync(join(root, "repo-pushed"))).toBe(false);
  expect(existsSync(join(root, "repo-tag"))).toBe(false);
  expect(existsSync(join(root, "repo-empty"))).toBe(false);
  expect(existsSync(join(root, "repo-stub"))).toBe(false);
});

test("in claude\\ only the stale session scratch folders are touched", () => {
  const root = newRoot("claude");
  const now = threeDaysOn();
  put(join(root, "claude", "s", "111", "scratchpad", "junk.bin"));
  put(join(root, "claude", "s", "222", "scratchpad", "live.txt"), new Date(now.getTime() - HOUR));
  put(join(root, "claude", "abc123", "session-1", "tasks", "out.txt"));
  put(join(root, "claude", "bundled-skills", "1.0.0", "skill.md"));

  const { report, verdict } = sweep(root, "--clean", now);

  expect(verdict("claude\\s\\111")).toBe("Delete");
  expect(verdict("claude\\s\\222")).toBe("KeptRecent");
  expect(report.items.find((i) => i.name === "claude\\s\\111")?.category).toBe("ClaudeScratch");
  expect(report.items.some((i) => i.name === "claude")).toBe(false);
  expect(existsSync(join(root, "claude", "s", "111"))).toBe(false);
  expect(existsSync(join(root, "claude", "s"))).toBe(true);
  expect(existsSync(join(root, "claude", "s", "222", "scratchpad", "live.txt"))).toBe(true);
  expect(existsSync(join(root, "claude", "abc123", "session-1", "tasks", "out.txt"))).toBe(true);
  expect(existsSync(join(root, "claude", "bundled-skills", "1.0.0", "skill.md"))).toBe(true);
});

test("refuses a drive root, a top-level folder and the user profile", () => {
  // Scan mode only: even a broken guard could not delete anything here.
  for (const bad of ["C:\\", "C:\\Windows", process.env.USERPROFILE ?? ""]) {
    const { code, report } = sweep(bad, "--scan", new Date());
    expect(code).toBe(1);
    expect(report.error).toBeDefined();
  }
});
