// End-to-end tests: build the real exe, point it at a throwaway folder, check the disk afterwards.
// The exe's --now flag pins its clock, so "three days old" needs no waiting. Each test has its own
// folder, so they run side by side.
import { afterAll, beforeAll, expect, setDefaultTimeout, test } from "bun:test";
import {
  chmodSync,
  closeSync,
  copyFileSync,
  existsSync,
  linkSync,
  mkdirSync,
  mkdtempSync,
  openSync,
  readdirSync,
  readFileSync,
  realpathSync,
  rmSync,
  statSync,
  symlinkSync,
  truncateSync,
  utimesSync,
  writeFileSync,
} from "node:fs";
import { tmpdir } from "node:os";
import { dirname, join, sep } from "node:path";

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
  rows: {
    id: string;
    state: string;
    status: string;
    why: string;
    ticked: boolean;
    bytes: number;
    freed: number;
    outcome: string;
    paths: string[];
  }[];
  items: { name: string; category: string; verdict: string; reason: string; bytes: number; files: number }[];
  agents?: {
    id: string;
    bytes: number;
    since: string | null;
    change: number | null;
    paths: { path: string; bytes: number }[];
  }[];
};

// On a machine that has not run them yet (a fresh CI runner), the C# compiler and the exe each
// take several seconds to start. Bun's default limit of 5 seconds is too short for that.
setDefaultTimeout(30_000);

beforeAll(() => {
  const build = Bun.spawnSync(["bun", join(import.meta.dir, "build.ts")], { stdout: "pipe", stderr: "pipe" });
  if (build.exitCode !== 0) throw new Error(`build failed:\n${build.stdout}\n${build.stderr}`);
  // The exe reports long names; a CI runner's temp path can be the short RUNNER~1 kind.
  work = mkdtempSync(join(realpathSync.native(tmpdir()), "tempsweep-test-"));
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

async function run(args: string[], now: Date) {
  const reportFile = join(work, `report-${reports++}.json`);
  const proc = Bun.spawn([exe, ...args, "--now", now.toISOString(), "--report", reportFile]);
  const code = await proc.exited;
  const report = JSON.parse(readFileSync(reportFile, "utf8")) as Report;
  const verdict = (name: string) => report.items.find((i) => i.name === name)?.verdict;
  const row = (id: string) => report.rows.find((r) => r.id === id);
  return { code, report, verdict, row };
}

// The Temp folder alone.
const sweep = (root: string, mode: "--scan" | "--clean", now: Date, ...more: string[]) =>
  run([mode, "--root", root, "--keep-hours", "24", ...more], now);

// A whole throwaway user profile: Temp and every known cache.
// Looks first, and stops before any delete if a row points outside this run's own folder.
async function sweepHome(home: string, mode: "--scan" | "--clean", now: Date, ...more: string[]) {
  const look = await run(["--scan", "--home", home], now);
  const outside = look.report.rows.flatMap((r) => r.paths).filter((p) => !p.startsWith(work + sep));
  if (outside.length > 0) throw new Error(`would leave the test folder: ${outside.join(", ")}`);
  return mode === "--scan" ? look : run([mode, "--home", home, ...more], now);
}

function newHome(name: string) {
  const home = join(work, name, "home");
  const local = join(home, "AppData", "Local");
  const roaming = join(home, "AppData", "Roaming");
  mkdirSync(join(local, "Temp"), { recursive: true });
  mkdirSync(roaming, { recursive: true });
  return { home, local, roaming };
}

// Caches under 1 MB are not worth a row, so fakes have to be larger.
const big = "x".repeat(1_200_000);

// Starts a program that does nothing for a while, and waits until it is really running.
async function idle(cmd: string[], cwd?: string) {
  const proc = Bun.spawn(cmd, { cwd, stdout: "pipe", stderr: "ignore" });
  await proc.stdout.getReader().read();
  return proc;
}
const idleScript = "console.log('up'); await Bun.sleep(60_000)";

// Everything the tests create is "now"; running the exe three days ahead makes it all stale.
const threeDaysOn = () => new Date(Date.now() + 72 * HOUR);

test.concurrent("removes stale files and folders, keeps what was touched inside the window", async () => {
  const root = newRoot("age");
  const now = threeDaysOn();
  put(join(root, "old-dir", "a", "b.txt"));
  put(join(root, "old-file.tmp"));
  put(join(root, "recent-dir", "deep", "live.txt"), new Date(now.getTime() - HOUR));
  put(join(root, "recent-file.tmp"), new Date(now.getTime() - 2 * HOUR));

  const { code, report, verdict } = await sweep(root, "--clean", now);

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

test.concurrent("a file with an old modified date but created just now counts as recent", async () => {
  const root = newRoot("created");
  const now = new Date(Date.now() + HOUR);
  put(join(root, "unpacked", "old-looking.dll"), new Date(now.getTime() - 240 * HOUR));

  const { verdict } = await sweep(root, "--clean", now);

  expect(verdict("unpacked")).toBe("KeptRecent");
  expect(existsSync(join(root, "unpacked", "old-looking.dll"))).toBe(true);
});

test.concurrent("scan mode reports but deletes nothing", async () => {
  const root = newRoot("scan");
  put(join(root, "old-dir", "a.txt"));

  const { report, verdict } = await sweep(root, "--scan", threeDaysOn());

  expect(verdict("old-dir")).toBe("Delete");
  expect(report.deletableBytes).toBe(1000);
  expect(report.freedBytes).toBeUndefined();
  expect(existsSync(join(root, "old-dir", "a.txt"))).toBe(true);
});

test.concurrent("known caches go even when recent, unless used in the last 10 minutes", async () => {
  const root = newRoot("caches");
  const now = threeDaysOn();
  put(join(root, "node-compile-cache", "v24", "blob"), new Date(now.getTime() - HOUR));
  put(join(root, "pytest-of-someone", "pytest-1", "f.txt"), new Date(now.getTime() - 3 * HOUR));
  put(join(root, "jest", "cache", "blob"), new Date(now.getTime() - 2 * MINUTE));
  put(join(root, "bunx-123-tool@latest", "bin.js"), new Date(now.getTime() - HOUR));

  const { verdict } = await sweep(root, "--clean", now);

  expect(existsSync(join(root, "node-compile-cache"))).toBe(false);
  expect(existsSync(join(root, "pytest-of-someone"))).toBe(false);
  expect(verdict("jest")).toBe("KeptRecent");
  expect(existsSync(join(root, "jest", "cache", "blob"))).toBe(true);
  // bunx folders are caches too, but follow the normal keep window.
  expect(verdict("bunx-123-tool@latest")).toBe("KeptRecent");
});

test.concurrent("never follows a junction out of the folder", async () => {
  const root = newRoot("junction");
  const outside = join(work, "junction", "outside");
  put(join(outside, "precious.txt"));
  put(join(root, "old-dir", "a.txt"));
  symlinkSync(outside, join(root, "old-dir", "link"), "junction");
  symlinkSync(outside, join(root, "top-link"), "junction");

  const { report } = await sweep(root, "--clean", threeDaysOn());

  expect(existsSync(join(root, "old-dir"))).toBe(false);
  expect(existsSync(join(root, "top-link"))).toBe(false);
  expect(existsSync(join(outside, "precious.txt"))).toBe(true);
  // The target's size must not be counted as freed either.
  expect(report.freedBytes).toBe(1000);
});

test.concurrent("deletes read-only files and paths longer than 260 characters", async () => {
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

  const { report } = await sweep(root, "--clean", threeDaysOn());

  expect(existsSync(join(root, "old-dir"))).toBe(false);
  expect(existsSync(join(root, "deep-dir"))).toBe(false);
  expect(report.locked).toEqual([]);
});

test.concurrent("keeps a folder holding git commits that are on no remote", async () => {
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

  const { verdict } = await sweep(root, "--clean", threeDaysOn());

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

test.concurrent("in claude\\ only the stale session scratch folders are touched", async () => {
  const root = newRoot("claude");
  const now = threeDaysOn();
  put(join(root, "claude", "s", "111", "scratchpad", "junk.bin"));
  put(join(root, "claude", "s", "222", "scratchpad", "live.txt"), new Date(now.getTime() - HOUR));
  put(join(root, "claude", "abc123", "session-1", "tasks", "out.txt"));
  put(join(root, "claude", "bundled-skills", "1.0.0", "skill.md"));

  const { report, verdict } = await sweep(root, "--clean", now);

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

test.concurrent("refuses a drive root, a top-level folder, the user profile and Claude's folder", async () => {
  // Scan mode only: even a broken guard could not delete anything here.
  const profile = process.env.USERPROFILE ?? "";
  for (const bad of ["C:\\", "C:\\Windows", profile, join(profile, ".claude", "projects")]) {
    const { code, report } = await sweep(bad, "--scan", new Date());
    expect(code).toBe(1);
    expect(report.error).toBeDefined();
  }
});

test.concurrent("keeps source files somebody edited, until that row is chosen", async () => {
  const root = newRoot("edited");
  const now = threeDaysOn();
  const later = new Date(Date.now() + HOUR); // saved an hour after it was created
  put(join(root, "copy", "app", "page.tsx"), later);
  put(join(root, "copy", "app", "other.tsx"));
  put(join(root, "fix.patch"));
  // Not work: an untouched copy, a log that grew, and files that tools write.
  put(join(root, "untouched-copy", "app", "page.tsx"));
  put(join(root, "logs", "run.log"), later);
  put(join(root, "built", "node_modules", "x", "index.js"), later);
  put(join(root, "built", "dist", "bundle.js"), later);

  const first = await sweep(root, "--clean", now);

  expect(first.verdict("copy")).toBe("KeptEditedWork");
  expect(first.report.items.find((i) => i.name === "copy")?.reason).toBe("app\\page.tsx");
  expect(first.verdict("fix.patch")).toBe("KeptEditedWork");
  expect(first.row("temp-edited")).toMatchObject({ state: "YourCall", ticked: false });
  expect(existsSync(join(root, "copy", "app", "page.tsx"))).toBe(true);
  expect(existsSync(join(root, "fix.patch"))).toBe(true);
  expect(readdirSync(root).sort()).toEqual(["copy", "fix.patch"]);

  await sweep(root, "--clean", now, "--only", "temp-edited");
  expect(readdirSync(root)).toEqual([]);
});

test.concurrent("keeps a folder a running program was started with", async () => {
  const root = newRoot("running");
  put(join(root, "profile-1", "state.txt"));
  put(join(root, "profile-10", "state.txt"));
  // The same path as a browser gets it: inside a flag, with forward slashes.
  const flag = `--user-data-dir=${join(root, "profile-1").replaceAll("\\", "/")}`;
  const proc = await idle([process.execPath, "-e", idleScript, flag]);
  try {
    const { report, verdict } = await sweep(root, "--clean", threeDaysOn());
    expect(verdict("profile-1")).toBe("KeptInUse");
    expect(report.items.find((i) => i.name === "profile-1")?.reason).toContain(String(proc.pid));
    expect(existsSync(join(root, "profile-1", "state.txt"))).toBe(true);
    // A name that only starts the same is a different folder.
    expect(existsSync(join(root, "profile-10"))).toBe(false);
  } finally {
    proc.kill();
    await proc.exited;
  }
});

test.concurrent("a folder in use stays whole instead of being half deleted", async () => {
  const root = newRoot("whole");
  const dir = join(root, "server");
  for (const name of ["a.txt", "b.txt", "sub/c.txt"]) put(join(dir, name));
  put(join(root, "idle-dir", "a.txt"));
  // Nothing on the command line gives it away: it only has the folder as its working directory.
  const proc = await idle([process.execPath, "-e", idleScript], dir);
  try {
    const { report } = await sweep(root, "--clean", threeDaysOn());
    expect(report.locked).toEqual(["server"]);
    expect(readdirSync(dir).sort()).toEqual(["a.txt", "b.txt", "sub"]);
    expect(existsSync(join(dir, "sub", "c.txt"))).toBe(true);
    expect(existsSync(join(root, "idle-dir"))).toBe(false);
  } finally {
    proc.kill();
    await proc.exited;
  }
});

test.concurrent("clears known caches and leaves everything next to them", async () => {
  const { home, local, roaming } = newHome("caches-home");
  put(join(home, ".bun", "install", "cache", "react@19.0.0@@@1", "index.js"), undefined, big);
  put(join(home, ".bun", "bin", "bun.exe"));
  put(join(local, "npm-cache", "_cacache", "blob"), undefined, big);
  put(join(local, "go-build", "0a", "blob"), undefined, big);
  put(join(local, "go-build", "fuzz", "FuzzParse", "found-input"));
  put(join(home, ".cargo", "registry", "cache", "x.crate"), undefined, big);
  put(join(home, ".cargo", "registry", "index", "config.json"));
  put(join(home, ".cargo", "credentials.toml"));
  put(join(roaming, "Code", "CachedExtensionVSIXs", "a.b-1.0.0"), undefined, big);
  put(join(roaming, "Code", "Crashpad", "reports", "x.dmp"));
  put(join(roaming, "Code", "User", "settings.json"));

  const scan = await sweepHome(home, "--scan", threeDaysOn());
  for (const id of ["bun", "npm", "go-build", "cargo", "editor-code"])
    expect(scan.row(id)).toMatchObject({ state: "Ready", ticked: true, freed: 0 });

  const { report, row } = await sweepHome(home, "--clean", threeDaysOn());

  expect(report.locked).toEqual([]);
  expect(row("bun")?.freed).toBe(big.length);
  expect(row("editor-code")?.freed).toBe(big.length + 1000);
  // The cache folder itself is there again, empty, for tools that expect it.
  expect(readdirSync(join(home, ".bun", "install"))).toEqual(["cache"]);
  expect(readdirSync(join(home, ".bun", "install", "cache"))).toEqual([]);
  expect(readdirSync(join(local, "npm-cache"))).toEqual([]);
  expect(readdirSync(join(local, "go-build"))).toEqual(["fuzz"]);
  expect(existsSync(join(local, "go-build", "fuzz", "FuzzParse", "found-input"))).toBe(true);
  expect(readdirSync(join(home, ".cargo", "registry"))).toEqual(["index"]);
  for (const kept of [
    join(home, ".bun", "bin", "bun.exe"),
    join(home, ".cargo", "credentials.toml"),
    join(roaming, "Code", "User", "settings.json"),
  ])
    expect(existsSync(kept)).toBe(true);
});

test.concurrent("follows Bun's cache setting, and offers the old location too", async () => {
  const { home } = newHome("bunfig");
  const moved = join(work, "bunfig", "moved", "bun");
  put(join(home, ".bunfig.toml"), undefined, `[install.cache]\ndir = "${moved.replaceAll("\\", "/")}"\n`);
  put(join(moved, "react@19.0.0@@@1", "index.js"), undefined, big);
  put(join(home, ".bun", "install", "cache", "old@1.0.0@@@1", "index.js"), undefined, big);

  const { row } = await sweepHome(home, "--clean", threeDaysOn());

  expect(row("bun")?.paths).toEqual([moved]);
  expect(row("bun-old")?.freed).toBe(big.length);
  expect(readdirSync(moved)).toEqual([]);
});

test.concurrent("a setting that points at something else never gets it deleted", async () => {
  const { home } = newHome("wrong-setting");
  const documents = join(home, "Documents");
  put(join(documents, "thesis.docx"), undefined, big);
  put(join(home, ".bunfig.toml"), undefined, `[install]\ncache = '${documents}'\n`);

  const { row } = await sweepHome(home, "--clean", threeDaysOn(), "--only", "bun");

  expect(row("bun")).toMatchObject({ state: "Refused", ticked: false, freed: 0 });
  expect(existsSync(join(documents, "thesis.docx"))).toBe(true);
});

test.concurrent("refuses a package store that projects link into", async () => {
  const { home, local } = newHome("linked");
  const pnpm = join(local, "pnpm", "store", "v11");
  put(join(pnpm, "files", "00", "blob"), undefined, big);
  put(join(pnpm, "links", "@", "react", "19.0.0", "index.js"));
  const bun = join(home, ".bun", "install", "cache");
  put(join(bun, "links", "react@19.0.0", "index.js"), undefined, big);

  const { row } = await sweepHome(home, "--clean", threeDaysOn(), "--only", "pnpm-store,bun");

  for (const id of ["pnpm-store", "bun"]) expect(row(id)).toMatchObject({ state: "Refused", freed: 0 });
  expect(existsSync(join(pnpm, "links", "@", "react", "19.0.0", "index.js"))).toBe(true);
  expect(existsSync(join(bun, "links", "react@19.0.0", "index.js"))).toBe(true);
});

test.concurrent("leaves a cache alone while its tool holds the lock, or just wrote to it", async () => {
  const { home, local } = newHome("busy");
  const uv = join(local, "uv", "cache");
  put(join(uv, "wheels-v6", "x.whl"), undefined, big);
  put(join(uv, ".lock"), undefined, "");
  const now = threeDaysOn();
  put(join(local, "pip", "Cache", "http-v2", "blob"), new Date(now.getTime() - 2 * MINUTE), big);

  const lock = openSync(join(uv, ".lock"), "r+");
  try {
    const { row } = await sweepHome(home, "--clean", now);
    expect(row("uv")).toMatchObject({ state: "InUse", ticked: false, freed: 0 });
    expect(row("pip")).toMatchObject({ state: "InUse", status: "Just used", freed: 0 });
  } finally {
    closeSync(lock);
  }
  expect(existsSync(join(uv, "wheels-v6", "x.whl"))).toBe(true);
  expect(existsSync(join(local, "pip", "Cache", "http-v2", "blob"))).toBe(true);

  const { row } = await sweepHome(home, "--clean", now, "--only", "uv");
  expect(row("uv")?.freed).toBe(big.length);
});

test.concurrent("a cache with an open file is not half cleared", async () => {
  const { home, local } = newHome("open-file");
  const cache = join(local, "npm-cache");
  put(join(cache, "_cacache", "one"), undefined, big);
  put(join(cache, "_cacache", "two"), undefined, big);
  const open = openSync(join(cache, "_cacache", "one"), "r");
  try {
    const { report, row } = await sweepHome(home, "--clean", threeDaysOn());
    expect(row("npm")?.freed).toBe(0);
    expect(row("npm")?.outcome).not.toBe("");
    expect(report.locked).toEqual(["npm packages"]);
  } finally {
    closeSync(open);
  }
  expect(readdirSync(join(cache, "_cacache")).sort()).toEqual(["one", "two"]);
  expect(readdirSync(local).sort()).toEqual(["Temp", "npm-cache"]);
});

test.concurrent("an app that must be closed first blocks its cache", async () => {
  const { home, local } = newHome("spotify");
  const song = join(local, "Spotify", "Data", "song.file");
  const download = join(local, "Spotify", "Storage", "download.file");
  put(song, undefined, big);
  put(download, undefined, big);
  const app = join(work, "spotify", "spotify.exe");
  try {
    linkSync(process.execPath, app);
  } catch {
    copyFileSync(process.execPath, app); // another drive
  }
  const proc = await idle([app, "-e", idleScript]);
  try {
    const { row } = await sweepHome(home, "--clean", threeDaysOn(), "--only", "spotify,spotify-downloads");
    expect(row("spotify")).toMatchObject({ state: "InUse", status: "Close Spotify first", freed: 0 });
    expect(row("spotify-downloads")).toMatchObject({ state: "Report", freed: 0 });
  } finally {
    proc.kill();
    await proc.exited;
  }
  expect(existsSync(song)).toBe(true);
  expect(existsSync(download)).toBe(true);
});

test.concurrent("old browser versions wait for a tick, and the newest always stays", async () => {
  const { home, local } = newHome("playwright");
  const browsers = join(local, "ms-playwright");
  for (const name of ["chromium-999", "chromium-1248", "chromium_headless_shell-1248", "firefox-1543"])
    put(join(browsers, name, "app.exe"), undefined, big);
  put(join(browsers, ".links", "abc"));

  const first = await sweepHome(home, "--clean", threeDaysOn());
  expect(first.row("playwright")).toMatchObject({ state: "YourCall", ticked: false, bytes: big.length, freed: 0 });
  expect(readdirSync(browsers)).toHaveLength(5);

  await sweepHome(home, "--clean", threeDaysOn(), "--only", "playwright");
  expect(readdirSync(browsers).sort()).toEqual([
    ".links", "chromium-1248", "chromium_headless_shell-1248", "firefox-1543",
  ]);
});

test.concurrent("Claude's session history is shown but cannot be cleaned", async () => {
  const { home } = newHome("history");
  const chat = join(home, ".claude", "projects", "p", "chat.jsonl");
  const work2 = join(home, ".claude-work", "projects", "p", "chat.jsonl");
  put(chat, undefined, big);
  put(work2, undefined, big);

  const { row } = await sweepHome(home, "--clean", threeDaysOn(), "--only", "claude-history");

  expect(row("claude-history")).toMatchObject({ state: "Report", ticked: false, bytes: 2 * big.length, freed: 0 });
  expect(existsSync(chat)).toBe(true);
  expect(existsSync(work2)).toBe(true);
});

test.concurrent("finishes what an interrupted clean left behind", async () => {
  const { home, local } = newHome("leftover");
  put(join(local, "npm-cache.sweeping", "_cacache", "old"), undefined, big);
  put(join(local, "npm-cache", "_cacache", "new"), undefined, big);

  const { row } = await sweepHome(home, "--clean", threeDaysOn());

  expect(row("npm")?.freed).toBe(2 * big.length);
  expect(readdirSync(local).sort()).toEqual(["Temp", "npm-cache"]);
});

test.concurrent("a cache moved to another place with a junction keeps its junction", async () => {
  const { home, local } = newHome("moved-cache");
  const elsewhere = join(work, "moved-cache", "elsewhere");
  put(join(elsewhere, "http-v2", "blob"), undefined, big);
  mkdirSync(join(local, "pip"));
  symlinkSync(elsewhere, join(local, "pip", "Cache"), "junction");

  const { row } = await sweepHome(home, "--clean", threeDaysOn());

  expect(row("pip")?.freed).toBe(big.length);
  expect(readdirSync(elsewhere)).toEqual([]);
  expect(existsSync(join(local, "pip", "Cache"))).toBe(true);
});

// Looks at the agents of a throwaway home at a given day, keeping its readings in one file.
async function readAgents(home: string, now: Date, history?: string) {
  const more = history ? ["--history", history] : [];
  const { code, report, row } = await run(["--scan", "--home", home, "--agents", ...more], now);
  return { code, report, row, agent: (id: string) => report.agents?.find((a) => a.id === id) };
}
const DAY = 24 * HOUR;
const kb = (n: number) => "x".repeat(n * 1000);

test.concurrent("counts every folder of an agent once, for the agent that owns it", async () => {
  const { home, local, roaming } = newHome("agents");
  put(join(home, ".claude", "projects", "p", "chat.jsonl"), undefined, kb(1));
  put(join(home, ".claude-work", "projects", "p", "chat.jsonl"), undefined, kb(2));
  put(join(home, ".claude-other-tool", "data"), undefined, kb(900)); // not an account of Claude Code
  put(join(home, ".local", "bin", "claude.exe"), undefined, kb(4));
  put(join(local, "Temp", "claude", "s", "1", "x"), undefined, kb(8));
  // Antigravity lives inside Gemini's folder, and holds an extension of Claude Code.
  put(join(home, ".gemini", "settings.json"), undefined, kb(16));
  put(join(home, ".gemini", "antigravity", "brain", "x"), undefined, kb(32));
  put(join(home, ".antigravity-ide", "extensions", "anthropic.claude-code-2.1.0", "x"), undefined, kb(64));
  put(join(home, ".antigravity-ide", "argv.json"), undefined, kb(128));
  // Extensions: every version, and what they stored globally and per project.
  put(join(home, ".vscode", "extensions", "github.copilot-1.0.0", "x"), undefined, kb(1));
  put(join(home, ".vscode", "extensions", "github.copilot-1.1.0", "x"), undefined, kb(2));
  put(join(home, ".vscode", "extensions", "github.copilot-chat-0.9.0", "x"), undefined, kb(4));
  put(join(home, ".vscode", "extensions", "somebody.else-1.0.0", "x"), undefined, kb(900));
  put(join(roaming, "Code", "User", "globalStorage", "github.copilot-chat", "x"), undefined, kb(8));
  put(join(roaming, "Code", "User", "workspaceStorage", "abc", "GitHub.copilot-chat", "x"), undefined, kb(16));

  const { report, agent } = await readAgents(home, new Date());

  expect(agent("claude-code")?.bytes).toBe((1 + 2 + 4 + 8 + 64) * 1000);
  expect(agent("gemini")?.bytes).toBe(16_000);
  expect(agent("antigravity")?.bytes).toBe((32 + 128) * 1000);
  expect(agent("copilot")?.bytes).toBe((1 + 2 + 4 + 8 + 16) * 1000);
  expect(agent("codex")).toMatchObject({ bytes: 0, since: null, change: null, paths: [] });
  // The agents are a report of their own: none of them became a row that could be ticked.
  expect(report.rows.filter((r) => !r.id.startsWith("temp-"))).toEqual([]);
});

test.concurrent("an agent folder that is a link counts nothing, and links inside are not followed", async () => {
  const { home } = newHome("agent-links");
  const outside = join(work, "agent-links", "outside");
  put(join(outside, "projects", "x"), undefined, kb(900));
  put(join(home, ".claude", "projects", "chat.jsonl"), undefined, kb(1));
  symlinkSync(outside, join(home, ".claude", "skills"), "junction");
  symlinkSync(outside, join(home, ".claude-moved"), "junction");

  const { agent } = await readAgents(home, new Date());

  expect(agent("claude-code")?.bytes).toBe(1000);
});

test.concurrent("a sparse file counts what it takes on disk, not the length it claims", async () => {
  const { home } = newHome("agent-sparse");
  const image = join(home, ".codex", "vm", "disk.vhdx");
  put(image);
  const fsutil = join(process.env.WINDIR ?? "C:\\Windows", "System32", "fsutil.exe");
  expect(Bun.spawnSync([fsutil, "sparse", "setflag", image]).exitCode).toBe(0);
  truncateSync(image, 500_000_000);
  expect(statSync(image).size).toBe(500_000_000);

  const { agent } = await readAgents(home, new Date());

  expect(agent("codex")?.bytes).toBeGreaterThan(0);
  expect(agent("codex")?.bytes).toBeLessThan(1_000_000);
});

test.concurrent("compares an agent with its reading of a week ago", async () => {
  const { home } = newHome("agent-weeks");
  const history = join(work, "agent-weeks", "agents.txt");
  const start = new Date();
  const day = (n: number) => new Date(start.getTime() + n * DAY);
  const chat = join(home, ".codex", "sessions", "a.jsonl");

  put(chat, undefined, kb(10));
  expect((await readAgents(home, day(0), history)).agent("codex")).toMatchObject({ bytes: 10_000, since: null, change: null });

  // Not a week yet: the oldest reading there is, and its date says so.
  put(chat, undefined, kb(12));
  put(join(home, ".cursor", "x"), undefined, kb(5));
  const third = await readAgents(home, day(3), history);
  expect(third.agent("codex")).toMatchObject({ since: expect.stringContaining(day(0).toISOString().slice(0, 10)), change: 2000 });
  // Cursor came after the first reading, which found nothing.
  expect(third.agent("cursor")).toMatchObject({ bytes: 5000, change: 5000 });

  // Ten days on, the reading of day 3 is the newest that is a week old.
  put(chat, undefined, kb(11));
  expect((await readAgents(home, day(10), history)).agent("codex")).toMatchObject({
    since: expect.stringContaining(day(3).toISOString().slice(0, 10)),
    change: -1000,
  });

  // The same day again replaces its reading, and an agent that was removed still shows what it gave back.
  rmSync(join(home, ".codex"), { recursive: true });
  expect((await readAgents(home, day(10), history)).agent("codex")).toMatchObject({ bytes: 0, change: -12_000 });
  const kept = () => readFileSync(history, "utf8").split("\r\n").filter((line) => line.startsWith("codex\t"));
  expect(kept().map((line) => Number(line.split("\t")[2]))).toEqual([0, 12_000, 10_000]);

  // Readings older than 60 days go.
  await readAgents(home, day(65), history);
  expect(kept()).toHaveLength(2);
});

test.concurrent("never writes over a history it cannot read", async () => {
  const { home } = newHome("agent-locked");
  const history = join(work, "agent-locked", "agents.txt");
  const before = `codex\t${new Date(Date.now() - 7 * DAY).toISOString()}\t5000\r\n`;
  put(history, undefined, before);

  const held = Bun.spawn(
    [
      join(process.env.WINDIR ?? "C:\\Windows", "System32", "WindowsPowerShell", "v1.0", "powershell.exe"),
      "-NoProfile", "-NonInteractive", "-Command",
      "$f = [IO.File]::Open($env:HELD, 'Open', 'ReadWrite', 'None'); 'up'; Start-Sleep 60",
    ],
    { env: { ...process.env, HELD: history }, stdout: "pipe", stderr: "ignore" },
  );
  try {
    await held.stdout.getReader().read();
    const { code, report } = await readAgents(home, new Date(), history);
    expect(code).toBe(1);
    expect(report.error).toContain("agents.txt");
  } finally {
    held.kill();
    await held.exited;
  }
  expect(readFileSync(history, "utf8")).toBe(before);
});

test.concurrent("nothing behind a link counts, however deep the link is", async () => {
  const { home } = newHome("agent-deep-links");
  put(join(home, ".vscode", "extensions", "anthropic.claude-code-2.1.0", "x"), undefined, kb(50));
  put(join(home, ".cursor", "data"), undefined, kb(20));
  symlinkSync(join(home, ".vscode", "extensions"), join(home, ".cursor", "extensions"), "junction");
  const moved = join(work, "agent-deep-links", "moved-gemini");
  put(join(moved, "antigravity", "brain"), undefined, kb(70));
  symlinkSync(moved, join(home, ".gemini"), "junction");

  const { agent } = await readAgents(home, new Date());

  expect(agent("claude-code")?.bytes).toBe(50_000);
  expect(agent("cursor")?.bytes).toBe(20_000);
  expect(agent("gemini")?.bytes).toBe(0);
  expect(agent("antigravity")?.bytes).toBe(0);
});

test.concurrent("counts agents installed as global packages of Bun and npm", async () => {
  const { home, roaming } = newHome("agent-packages");
  const bun = join(home, ".bun", "install", "global", "node_modules");
  const npm = join(roaming, "npm", "node_modules");
  put(join(bun, "@openai", "codex", "bin.js"), undefined, kb(1));
  put(join(bun, "@openai", "codex-win32-x64", "codex.exe"), undefined, kb(2));
  put(join(bun, "@openai", "agents", "index.js"), undefined, kb(900)); // a library, not Codex
  put(join(npm, "@anthropic-ai", "claude-code", "cli.js"), undefined, kb(4));
  put(join(npm, "opencode-ai", "bin.js"), undefined, kb(8));

  const { agent } = await readAgents(home, new Date());

  expect(agent("codex")?.bytes).toBe(3000);
  expect(agent("claude-code")?.bytes).toBe(4000);
  expect(agent("opencode")?.bytes).toBe(8000);
});

test.concurrent("an odd extension folder name does not stop the measurement", async () => {
  const { home } = newHome("agent-odd-name");
  put(join(home, ".vscode", "extensions", "anthropic.claude-code-", "x"), undefined, kb(1));
  const { code, agent } = await readAgents(home, new Date());
  expect(code).toBe(0);
  expect(agent("claude-code")?.bytes).toBe(0);
});

test.concurrent("a history file that holds something else stays as it is, and a clean still reports", async () => {
  const { home, local } = newHome("agent-notes");
  const notes = join(work, "agent-notes", "notes.txt");
  const text = `codex\t${new Date(Date.now() - 7 * DAY).toISOString()}\t5000\r\nbuy milk\r\n`;
  put(notes, undefined, text);
  put(join(local, "npm-cache", "_cacache", "blob"), undefined, big);

  const { code, report, row } = await sweepHome(home, "--clean", threeDaysOn(), "--agents", "--history", notes);

  expect(code).toBe(1);
  expect(report.error).toContain("notes.txt");
  expect(readFileSync(notes, "utf8")).toBe(text);
  expect(readdirSync(dirname(notes)).sort()).toEqual(["home", "notes.txt"]);
  expect(row("npm")?.freed).toBe(big.length);
});

test.concurrent("compares with the reading closest to a week old", async () => {
  const { home } = newHome("agent-closest");
  const history = join(work, "agent-closest", "agents.txt");
  const now = new Date();
  const ago = (days: number) => new Date(now.getTime() - days * DAY).toISOString();
  put(join(home, ".codex", "x"), undefined, kb(9));
  // The PC was off last Monday, so that report came a day late.
  put(history, undefined, `codex\t${ago(6.2)}\t5000\r\ncodex\t${ago(13.2)}\t1000\r\n`);

  const late = await readAgents(home, now, history);
  expect(late.agent("codex")).toMatchObject({ since: expect.stringContaining(ago(6.2).slice(0, 10)), change: 4000 });

  // Last Monday was missed and somebody looked yesterday: a day is no week.
  writeFileSync(history, `codex\t${ago(1)}\t8000\r\ncodex\t${ago(13.5)}\t1000\r\n`);
  const missed = await readAgents(home, now, history);
  expect(missed.agent("codex")).toMatchObject({ since: expect.stringContaining(ago(13.5).slice(0, 10)), change: 8000 });
});

test.concurrent("turning off a weekly report that is already gone is not an error", async () => {
  // The task has a name of its own here, so the real one is never touched. Nothing is registered.
  const script = `$ErrorActionPreference = 'Stop'
    $app = [Reflection.Assembly]::LoadFrom($env:APP).GetType('TempSweep.Schedule')
    $app.GetField('TaskName').SetValue($null, 'TempSweep test, never registered')
    [void]$app.GetMethod('TurnOff').Invoke($null, $null)
    $app.GetMethod('IsOn').Invoke($null, $null)`;
  const powershell = join(process.env.WINDIR ?? "C:\\Windows", "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
  const proc = Bun.spawn([powershell, "-NoProfile", "-NonInteractive", "-Command", script], {
    env: { ...process.env, APP: exe }, stdout: "pipe", stderr: "pipe",
  });
  const [out, err] = await Promise.all([new Response(proc.stdout).text(), new Response(proc.stderr).text()]);
  expect(err).toBe("");
  expect(out.trim()).toBe("False");
});
