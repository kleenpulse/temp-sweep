// Builds dist/TempSweep.exe with the C# compiler that ships with Windows (.NET Framework 4.x).
// No SDK or packages needed. Run: bun run build
import { existsSync, mkdirSync } from "node:fs";
import { join } from "node:path";

const here = import.meta.dir;
const windir = process.env.WINDIR ?? "C:\\Windows";
const csc = join(windir, "Microsoft.NET", "Framework64", "v4.0.30319", "csc.exe");

if (!existsSync(csc)) {
  console.error(`C# compiler not found at ${csc}`);
  process.exit(1);
}

mkdirSync(join(here, "dist"), { recursive: true });
const out = join(here, "dist", "TempSweep.exe");

const result = Bun.spawnSync(
  [
    csc,
    "/nologo",
    "/target:winexe",
    "/optimize+",
    "/warn:4",
    `/out:${out}`,
    `/win32icon:${join(here, "app", "TempSweep.ico")}`, // drawn by icon.ts
    "/r:System.Windows.Forms.dll",
    "/r:System.Drawing.dll",
    join(here, "app", "Engine.cs"),
    join(here, "app", "MainForm.cs"),
    join(here, "app", "Program.cs"),
  ],
  { stdout: "inherit", stderr: "inherit" },
);

if (result.exitCode !== 0) process.exit(result.exitCode ?? 1);
console.log(`Built ${out}`);
