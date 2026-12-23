// Builds dist/TempSweep.exe with the C# compiler that ships with Windows (.NET Framework 4.x).
// No SDK or packages needed. Run: bun run build
import { existsSync, mkdirSync, mkdtempSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";

const here = import.meta.dir;
const windir = process.env.WINDIR ?? "C:\\Windows";
const framework = join(windir, "Microsoft.NET", "Framework64", "v4.0.30319");
const csc = join(framework, "csc.exe");
const powershell = join(windir, "System32", "WindowsPowerShell", "v1.0", "powershell.exe");

if (!existsSync(csc)) {
  console.error(`C# compiler not found at ${csc}`);
  process.exit(1);
}

mkdirSync(join(here, "dist"), { recursive: true });
const out = join(here, "dist", "TempSweep.exe");

// WPF only finds a font inside an exe when it sits in a .resources file, and Windows ships no tool
// that writes one. .NET has a class for it, and PowerShell can reach that class.
const scratch = mkdtempSync(join(tmpdir(), "tempsweep-build-"));
const fonts = join(scratch, "fonts.resources");
const pack = Bun.spawnSync(
  [
    powershell,
    "-NoProfile",
    "-NonInteractive",
    "-Command",
    `$ErrorActionPreference = 'Stop'
    $writer = New-Object System.Resources.ResourceWriter $env:PACK_OUT
    foreach ($font in Get-ChildItem -LiteralPath $env:PACK_FONTS -Filter *.ttf | Sort-Object Name) {
      $stream = New-Object IO.MemoryStream (,[IO.File]::ReadAllBytes($font.FullName))
      $writer.AddResource('fonts/' + $font.Name.ToLowerInvariant(), $stream)
    }
    $writer.Close()`,
  ],
  {
    env: { ...process.env, PACK_OUT: fonts, PACK_FONTS: join(here, "app", "fonts") },
    stdin: "ignore",
    stdout: "inherit",
    stderr: "inherit",
  },
);
if (pack.exitCode !== 0) process.exit(pack.exitCode ?? 1);

const result = Bun.spawnSync(
  [
    csc,
    "/nologo",
    "/target:winexe",
    "/optimize+",
    "/warn:4",
    `/out:${out}`,
    `/win32icon:${join(here, "app", "TempSweep.ico")}`, // drawn by icon.ts
    `/win32manifest:${join(here, "app", "app.manifest")}`,
    `/resource:${fonts},TempSweep.g.resources`,
    `/resource:${join(here, "app", "Look.xaml")},Look.xaml`,
    `/resource:${join(here, "app", "Shell.xaml")},Shell.xaml`,
    `/lib:${framework},${join(framework, "WPF")}`,
    "/r:PresentationFramework.dll",
    "/r:PresentationCore.dll",
    "/r:WindowsBase.dll",
    "/r:System.Xaml.dll",
    "/r:System.Management.dll",
    ...[...new Bun.Glob("*.cs").scanSync(join(here, "app"))].sort().map((file) => join(here, "app", file)),
  ],
  { stdout: "inherit", stderr: "inherit" },
);
rmSync(scratch, { recursive: true, force: true });

if (result.exitCode !== 0) process.exit(result.exitCode ?? 1);
console.log(`Built ${out}`);
