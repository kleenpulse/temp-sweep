using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace TempSweep
{
    /// <summary>Where the user's folders are. Tests point this at a throwaway home.</summary>
    public sealed class Places
    {
        public string Profile;
        public string Local;
        public string Roaming;
        public string LocalLow;
        public bool Real;           // false for a test home: no environment, no Windows settings

        public static Places ThisPc()
        {
            Places p = Below(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            p.Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            p.Roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            p.Real = true;
            return p;
        }

        public static Places Below(string home)
        {
            Places p = new Places();
            p.Profile = Path.GetFullPath(home).TrimEnd('\\');
            p.Local = p.Profile + "\\AppData\\Local";
            p.Roaming = p.Profile + "\\AppData\\Roaming";
            p.LocalLow = p.Profile + "\\AppData\\LocalLow";
            return p;
        }

        public string Env(string name)
        {
            string value = Real ? Environment.GetEnvironmentVariable(name) : null;
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
    }

    public enum Method
    {
        WholeFolder,    // moved aside in one step, then deleted, so a tool never sees half a cache
        Contents,       // emptied file by file; files in use stay
        TempRules,      // treated like the Temp folder: age, use, git and edited work
        OldVersions,    // name-123 folders: the highest number of each name stays
        Hibernation,    // a Windows setting, not a folder
        Report,         // shown, never touched
    }

    /// <summary>One thing the app knows how to clean, or knows not to.</summary>
    public sealed class Cache
    {
        public string Id;
        public string Group;
        public string Title;
        public string About;
        public Method Method;
        public string[] Paths;
        public bool TickedByDefault = true;
        public Regex LooksLike;             // one top-level name must match, or the folder is refused
        public Regex Keep;                  // top-level names that stay
        public string LockFile;             // held open by the tool while it works
        public string[] LockedBy;           // exe names to look for when the lock is held
        public string[] MustBeClosed;       // exe names that must not be running
        public bool AlwaysBusy;             // written to all the time; skip the "just used" rule
        public string LinkedStore;          // pattern of a subfolder that projects link straight into
    }

    /// <summary>
    /// The list of known caches. To add one: say where it is, what it costs to clear, and how to
    /// recognise it. A path that can come from a setting needs LooksLike, because a wrong setting
    /// must never turn into a deleted Documents folder.
    /// </summary>
    public static class Catalog
    {
        public const string Temp = "Temp folder";
        public const string Developer = "Developer caches";
        public const string Apps = "App caches";
        public const string Windows = "Windows";
        public const string Untouched = "Never touched";
        public const string Agents = "Agents";      // rows of the Agents page, which nothing here cleans

        public static List<Cache> For(Places at)
        {
            List<Cache> all = new List<Cache>();
            AddDeveloper(all, at);
            AddApps(all, at);
            AddWindows(all, at);
            return all;
        }

        static Cache Add(List<Cache> all, string group, string id, string title, Method style, string about, params string[] paths)
        {
            Cache c = new Cache();
            c.Id = id;
            c.Group = group;
            c.Title = title;
            c.Method = style;
            c.About = about;
            c.Paths = paths;
            all.Add(c);
            return c;
        }

        static Regex Names(string pattern)
        {
            return new Regex("^(" + pattern + ")$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        // A folder that came from a setting has to prove it is that cache. The default location does not.
        static void Recognise(Cache c, string defaultPath, string names)
        {
            if (!Same(c.Paths[0], defaultPath)) c.LooksLike = Names(names);
        }

        static void AddDeveloper(List<Cache> all, Places at)
        {
            Cache c;
            string bunDefault = at.Profile + "\\.bun\\install\\cache";
            string bun = at.Env("BUN_INSTALL_CACHE_DIR") ?? BunfigCache(at) ?? bunDefault;
            c = Add(all, Developer, "bun", "Bun packages", Method.WholeFolder,
                "Bun downloads a package again the next time a project needs it.", bun);
            Recognise(c, bunDefault, @".+@@@\d+|.+\.npm");
            c.LinkedStore = "links";
            if (!Same(bun, bunDefault))
            {
                c = Add(all, Developer, "bun-old", "Bun packages, old location", Method.WholeFolder,
                    "Bun now keeps its cache in " + bun + ", so this copy is a leftover.", bunDefault);
                c.LinkedStore = "links";
            }

            Add(all, Developer, "bun-temp", "Tools started with bunx", Method.TempRules,
                "Bun unpacks bunx tools here. Those in use or used recently stay; the rest download again.",
                at.Local + "\\bun-temp");

            c = Add(all, Developer, "uv", "uv (Python) packages", Method.WholeFolder,
                "uv downloads a package again the next time a project needs it. Existing environments keep working.",
                at.Env("UV_CACHE_DIR") ?? at.Local + "\\uv\\cache");
            Recognise(c, at.Local + "\\uv\\cache", @"(archive|wheels|simple|sdists|interpreter|builds|environments)-v\d+");
            c.LockFile = ".lock";
            c.LockedBy = new string[] { "uv.exe", "uvx.exe" };

            c = Add(all, Developer, "npm", "npm packages", Method.WholeFolder,
                "npm and npx download a package again the next time it is needed.",
                at.Env("npm_config_cache") ?? at.Local + "\\npm-cache");
            Recognise(c, at.Local + "\\npm-cache", "_cacache|_npx|_logs");

            c = Add(all, Developer, "pnpm-store", "pnpm packages", Method.WholeFolder,
                "pnpm downloads a package again the next time a project needs it.", at.Local + "\\pnpm\\store");
            c.LinkedStore = "v*\\links";

            c = Add(all, Developer, "pnpm-cache", "pnpm downloads and dlx tools", Method.WholeFolder,
                "pnpm fetches these again when needed.", at.Local + "\\pnpm-cache");

            c = Add(all, Developer, "yarn", "Yarn packages", Method.WholeFolder,
                "Yarn downloads a package again the next time a project needs it.",
                at.Env("YARN_CACHE_FOLDER") ?? at.Local + "\\Yarn\\Cache");
            Recognise(c, at.Local + "\\Yarn\\Cache", @"v\d+|.+\.zip|npm-.+");

            c = Add(all, Developer, "pip", "pip packages", Method.WholeFolder,
                "pip downloads a package again the next time it is needed.",
                at.Env("PIP_CACHE_DIR") ?? at.Local + "\\pip\\Cache");
            Recognise(c, at.Local + "\\pip\\Cache", "http|http-v2|wheels|selfcheck");

            c = Add(all, Developer, "go-build", "Go build cache", Method.Contents,
                "The next Go build of each project is slower. Saved fuzzing inputs stay.",
                at.Env("GOCACHE") ?? at.Local + "\\go-build");
            Recognise(c, at.Local + "\\go-build", @"[0-9a-f]{2}|trim\.txt");
            c.Keep = Names(@"fuzz|README|trim\.txt");

            c = Add(all, Developer, "go-mod", "Go modules", Method.WholeFolder,
                "Go downloads a module again the next time a project needs it.",
                at.Env("GOMODCACHE") ?? at.Profile + "\\go\\pkg\\mod");
            Recognise(c, at.Profile + "\\go\\pkg\\mod", @"github\.com|golang\.org|.+@v.+");

            c = Add(all, Developer, "cargo", "Rust crates", Method.Contents,
                "Cargo downloads a crate again the next time a project needs it.",
                (at.Env("CARGO_HOME") ?? at.Profile + "\\.cargo") + "\\registry");
            Recognise(c, at.Profile + "\\.cargo\\registry", "cache|src|index");
            c.Keep = Names(@"index|CACHEDIR\.TAG");

            c = Add(all, Developer, "gradle", "Gradle caches", Method.WholeFolder,
                "The next Gradle build downloads its dependencies again.", at.Profile + "\\.gradle\\caches");

            Add(all, Developer, "electron", "Electron downloads", Method.Contents,
                "Downloaded again the next time an Electron app is built.",
                at.Local + "\\electron\\Cache", at.Local + "\\electron-builder\\Cache");

            Add(all, Developer, "node-gyp", "Node headers", Method.Contents,
                "Downloaded again the next time a native Node module is built.", at.Local + "\\node-gyp\\Cache");

            c = Add(all, Developer, "playwright", "Old Playwright browsers", Method.OldVersions,
                "Keeps the newest of each browser. A project pinned to an older Playwright has to install its browser again.",
                at.Local + "\\ms-playwright");
            c.TickedByDefault = false;

            c = Add(all, Developer, "huggingface", "Hugging Face models", Method.Contents,
                "AI models downloaded by Python tools. They are large, and a program that needs one downloads it again.",
                at.Profile + "\\.cache\\huggingface\\hub");
            c.TickedByDefault = false;
        }

        static void AddApps(List<Cache> all, Places at)
        {
            Cache c = Add(all, Apps, "gpu", "Graphics shader caches", Method.Contents,
                "Games and 3D apps may stutter once while shaders are built again.",
                at.Local + "\\NVIDIA\\DXCache", at.Local + "\\NVIDIA\\GLCache",
                at.LocalLow + "\\NVIDIA\\PerDriverVersion\\DXCache",
                at.Local + "\\AMD\\DxCache", at.Local + "\\AMD\\DxcCache", at.Local + "\\D3DSCache");
            c.AlwaysBusy = true;

            c = Add(all, Apps, "spotify", "Spotify streaming cache", Method.Contents,
                "Songs stream again instead of playing from disk. Downloaded songs stay.",
                at.Local + "\\Packages\\SpotifyAB.SpotifyMusic_zpdnekdrzrea0\\LocalCache\\Spotify\\Data",
                at.Local + "\\Spotify\\Data");
            c.MustBeClosed = new string[] { "spotify.exe" };

            // VS Code and every editor built on it keep the same two folders.
            foreach (string editor in FoldersIn(at.Roaming))
            {
                string vsix = editor + "\\CachedExtensionVSIXs";
                if (!Directory.Exists(vsix)) continue;
                string name = Path.GetFileName(editor);
                Add(all, Apps, "editor-" + name.ToLowerInvariant().Replace(' ', '-'),
                    (name == "Code" ? "VS Code" : name) + " installers and crash reports", Method.Contents,
                    "Copies of extension installers and crash dumps. Extensions and settings stay.",
                    vsix, editor + "\\Crashpad\\reports");
            }

            AddBrowser(all, "chrome", "Chrome", at.Local + "\\Google\\Chrome\\User Data", "chrome.exe");
            AddBrowser(all, "edge", "Edge", at.Local + "\\Microsoft\\Edge\\User Data", "msedge.exe");
            AddBrowser(all, "brave", "Brave", at.Local + "\\BraveSoftware\\Brave-Browser\\User Data", "brave.exe");

            Add(all, Apps, "crash-dumps", "Crash dumps", Method.Contents,
                "Memory snapshots Windows saved when a program crashed.", at.Local + "\\CrashDumps");
        }

        static void AddBrowser(List<Cache> all, string id, string name, string userData, string exe)
        {
            List<string> paths = new List<string>();
            foreach (string profile in FoldersIn(userData))
            {
                string folder = Path.GetFileName(profile);
                if (folder != "Default" && !folder.StartsWith("Profile ", StringComparison.Ordinal)) continue;
                paths.Add(profile + "\\Cache");
                paths.Add(profile + "\\Code Cache");
            }
            if (paths.Count == 0) return;
            Cache c = Add(all, Apps, id, name + " web cache", Method.Contents,
                "Sites load a little slower on the first visit. Logins, history and passwords stay.", paths.ToArray());
            c.MustBeClosed = new string[] { exe };
        }

        static void AddWindows(List<Cache> all, Places at)
        {
            if (at.Real)
            {
                string drive = Path.GetPathRoot(Environment.SystemDirectory);
                Cache c = Add(all, Windows, "hibernation", "Turn off hibernation", Method.Hibernation,
                    "Removes the hibernation file. You lose Hibernate and Fast Startup. Windows asks for permission first. " +
                    "To undo it, run \"powercfg /h on\" in an admin terminal.",
                    drive + "hiberfil.sys");
                c.TickedByDefault = false;

                Add(all, Untouched, "pagefile", "Windows page file", Method.Report,
                    "Windows grows this file when programs need more memory than the PC has. It shrinks when you close " +
                    "heavy programs or restart.",
                    drive + "pagefile.sys");
            }

            List<string> history = new List<string>();
            foreach (string folder in FoldersIn(at.Profile))
                if (Path.GetFileName(folder).StartsWith(".claude", StringComparison.OrdinalIgnoreCase) &&
                    Directory.Exists(folder + "\\projects")) history.Add(folder + "\\projects");
            if (history.Count > 0)
                Add(all, Untouched, "claude-history", "Claude session history", Method.Report,
                    "Your past conversations. They cannot be rebuilt, so this app refuses to open this folder for cleaning.",
                    history.ToArray());

            Add(all, Untouched, "spotify-downloads", "Spotify downloads", Method.Report,
                "Songs saved for offline use. Remove them inside Spotify.",
                at.Local + "\\Packages\\SpotifyAB.SpotifyMusic_zpdnekdrzrea0\\LocalState\\Spotify\\Storage",
                at.Local + "\\Spotify\\Storage");
        }

        static string[] FoldersIn(string path)
        {
            try { return Directory.GetDirectories(path); }
            catch { return new string[0]; }
        }

        static bool Same(string a, string b)
        {
            try { return string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase); }
            catch { return false; }
        }

        /// <summary>
        /// The cache folder set in ~\.bunfig.toml, or null. Reads the two spellings Bun documents:
        /// dir under [install.cache], and cache or cache.dir under [install].
        /// </summary>
        static string BunfigCache(Places at)
        {
            try
            {
                string file = at.Profile + "\\.bunfig.toml";
                if (!File.Exists(file)) return null;
                string section = "";
                foreach (string raw in File.ReadAllLines(file))
                {
                    string line = raw.Trim();
                    Match header = Regex.Match(line, @"^\[\s*([^\[\]]+?)\s*\]");
                    if (header.Success) { section = header.Groups[1].Value; continue; }
                    Match pair = Regex.Match(line, "^([A-Za-z.]+)\\s*=\\s*(?:\"([^\"]*)\"|'([^']*)')");
                    if (!pair.Success) continue;
                    string key = section + "." + pair.Groups[1].Value;
                    if (key != "install.cache.dir" && key != "install.cache") continue;
                    string value = pair.Groups[2].Success ? pair.Groups[2].Value.Replace("\\\\", "\\") : pair.Groups[3].Value;
                    if (value.StartsWith("~", StringComparison.Ordinal)) value = at.Profile + value.Substring(1);
                    if (value.Length > 0 && Path.IsPathRooted(value)) return Path.GetFullPath(value);
                }
            }
            catch { }
            return null;
        }
    }
}
