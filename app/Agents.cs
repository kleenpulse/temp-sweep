using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace TempSweep
{
    /// <summary>One coding agent and what it keeps on this PC.</summary>
    public sealed class Agent
    {
        public string Id;
        public string Name;
        public long Bytes;
        public readonly Dictionary<string, long> Paths = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

        public Reading Since;                                   // what Bytes is compared with, or null
        public readonly List<Reading> Weeks = new List<Reading>();  // one a week, newest first

        public long Change { get { return Since == null ? 0 : Bytes - Since.Bytes; } }
    }

    /// <summary>
    /// The coding agents the app knows. To add one: name the folders it keeps under the user profile, the
    /// ids of its editor extensions and the names of its npm packages. The folders are only ever measured.
    /// </summary>
    public sealed class Agents
    {
        readonly Places at;
        readonly Progress progress;
        readonly List<Agent> all = new List<Agent>();
        readonly HashSet<string> roots;     // links are looked for below these; how Windows reaches them does not matter
        readonly Dictionary<string, bool> linked = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        readonly List<string> extensions = new List<string>();
        readonly List<string> storage = new List<string>();
        readonly List<string> packages = new List<string>();

        public static List<Agent> For(Places at, string tempRoot, Progress progress)
        {
            Agents finder = new Agents(at, tempRoot, progress);
            finder.Find(tempRoot);
            return finder.all;
        }

        Agents(Places at, string tempRoot, Progress progress)
        {
            this.at = at;
            this.progress = progress;
            roots = new HashSet<string>(new string[] { at.Profile, at.Local, at.Roaming, tempRoot }, StringComparer.OrdinalIgnoreCase);

            // Listed once, then matched against every agent.
            foreach (string editor in Below(at.Profile, ".*")) extensions.AddRange(Below(editor + "\\extensions", "*"));
            foreach (string editor in Below(at.Roaming, "*"))
            {
                storage.AddRange(Below(editor + "\\User\\globalStorage", "*"));
                foreach (string project in Below(editor + "\\User\\workspaceStorage", "*")) storage.AddRange(Below(project, "*"));
            }
            string bun = at.Env("BUN_INSTALL") ?? at.Profile + "\\.bun";
            foreach (string modules in new string[] { bun + "\\install\\global\\node_modules", at.Roaming + "\\npm\\node_modules" })
                foreach (string folder in Below(modules, "*"))
                    if (Path.GetFileName(folder)[0] == '@') packages.AddRange(Below(folder, "*"));
                    else packages.Add(folder);
        }

        void Find(string tempRoot)
        {
            string home = at.Profile + "\\", local = at.Local + "\\", roaming = at.Roaming + "\\";
            string programs = local + "Programs\\";

            Agent claude = Add("claude-code", "Claude Code", "anthropic.claude-code", "@anthropic-ai/claude-code",
                home + ".local\\bin\\claude.exe", home + ".local\\share\\claude", home + ".local\\state\\claude", home + ".cache\\claude",
                local + "claude-cli-nodejs", tempRoot + "\\claude");
            // A second account keeps its own folder, such as .claude-work.
            foreach (string folder in Below(at.Profile, ".claude*"))
                if (Same(folder, home + ".claude") || Directory.Exists(folder + "\\projects")) Put(claude, folder);
            Agent desktop = Add("claude-desktop", "Claude Desktop", "", "",
                roaming + "Claude", local + "Claude", local + "Claude-3p", local + "AnthropicClaude");
            foreach (string folder in Below(local + "Packages", "Claude_*")) Put(desktop, folder);

            Agent codex = Add("codex", "Codex", "openai.chatgpt", "@openai/codex",
                at.Env("CODEX_HOME") ?? home + ".codex", home + ".cache\\codex-runtimes");
            foreach (string folder in Below(local + "Packages", "OpenAI.Codex_*")) Put(codex, folder);

            Add("cursor", "Cursor", "", "",
                home + ".cursor", roaming + "Cursor", local + "Cursor", local + "cursor-agent", local + "cursor-compile-cache",
                programs + "cursor", tempRoot + "\\cursor-sandbox-cache");
            Add("copilot", "GitHub Copilot", "github.copilot github.copilot-chat", "@github/copilot",
                home + ".copilot", local + "copilot", local + "github-copilot");
            Add("gemini", "Gemini", "google.gemini-cli-vscode-ide-companion google.geminicodeassist", "@google/gemini-cli",
                home + ".gemini", tempRoot + "\\gemini");
            Agent antigravity = Add("antigravity", "Antigravity", "", "", local + "antigravity-updater");
            foreach (string parent in new string[] { home + ".gemini", at.Roaming, programs })
                foreach (string folder in Below(parent, "antigravity*")) Put(antigravity, folder);
            foreach (string folder in Below(at.Profile, ".antigravity*")) Put(antigravity, folder);
            Add("windsurf", "Windsurf", "codeium.codeium", "",
                home + ".codeium", home + ".windsurf", roaming + "Windsurf", programs + "Windsurf");

            Add("opencode", "OpenCode", "sst-dev.opencode", "opencode-ai opencode", Xdg(home, "opencode",
                home + ".opencode", roaming + "ai.opencode.desktop", local + "@opencode-aidesktop-updater"));
            Add("kilo", "Kilo Code", "kilocode.kilo-code", "@kilocode/cli", Xdg(home, "kilo", home + ".kilocode"));
            Add("amp", "Amp", "sourcegraph.amp", "@sourcegraph/amp", Xdg(home, "amp", home + ".amp"));
            Add("cline", "Cline", "saoudrizwan.claude-dev", "cline", home + ".cline");
            Add("roo", "Roo Code", "rooveterinaryinc.roo-cline", "", home + ".roo");
            Add("continue", "Continue", "continue.continue", "@continuedev/cli", home + ".continue");
            Add("augment", "Augment", "augment.vscode-augment", "@augmentcode/auggie", home + ".augment");

            Add("kiro", "Kiro", "", "", home + ".kiro", roaming + "Kiro", programs + "Kiro");
            Add("qoder", "Qoder", "", "", home + ".qoder", roaming + "Qoder", programs + "Qoder");
            Add("trae", "Trae", "", "", home + ".trae", roaming + "Trae", programs + "Trae");
            Add("verdent", "Verdent", "", "", home + ".verdent", roaming + "Verdent", local + "@verdentmain-updater");
            Add("factory", "Factory Droid", "", "", home + ".factory");
            Add("goose", "Goose", "", "", roaming + "Block\\goose");
            Add("aider", "Aider", "", "", home + ".aider");
            Add("grok", "Grok", "", "", home + ".grok", local + "grok");
            Add("qwen", "Qwen Code", "", "@qwen-code/qwen-code", home + ".qwen");
        }

        // Extensions and packages are lists with a space between the names.
        Agent Add(string id, string name, string extensionIds, string packageNames, params string[] paths)
        {
            Agent agent = new Agent();
            agent.Id = id;
            agent.Name = name;
            foreach (string path in paths) Put(agent, path);
            foreach (string extension in extensionIds.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                foreach (string folder in extensions) if (IsVersionOf(Path.GetFileName(folder), extension)) Put(agent, folder);
                foreach (string folder in storage) if (Same(Path.GetFileName(folder), extension)) Put(agent, folder);
            }
            foreach (string package in packageNames.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                // The program itself is often in a package beside it, such as codex-win32-x64.
                string tail = "\\node_modules\\" + package.Replace('/', '\\');
                foreach (string folder in packages)
                {
                    int found = folder.IndexOf(tail, StringComparison.OrdinalIgnoreCase);
                    if (found < 0) continue;
                    string rest = folder.Substring(found + tail.Length);
                    if (rest.Length == 0 || rest.StartsWith("-win", StringComparison.OrdinalIgnoreCase)) Put(agent, folder);
                }
            }
            all.Add(agent);
            return agent;
        }

        // github.copilot-1.0.0 is a version of github.copilot, github.copilot-chat-1.0.0 is not.
        static bool IsVersionOf(string folder, string extension)
        {
            return folder.Length > extension.Length + 1 && folder.StartsWith(extension + "-", StringComparison.OrdinalIgnoreCase) &&
                   char.IsDigit(folder[extension.Length + 1]);
        }

        // Command line tools from Linux keep its folder names on Windows too.
        static string[] Xdg(string home, string name, params string[] more)
        {
            List<string> paths = new List<string>(more);
            foreach (string parent in new string[] { ".local\\share\\", ".local\\state\\", ".cache\\", ".config\\" })
                paths.Add(home + parent + name);
            return paths.ToArray();
        }

        void Put(Agent agent, string path)
        {
            try
            {
                string full = Path.GetFullPath(path).TrimEnd('\\');
                if ((Directory.Exists(full) || File.Exists(full)) && !BehindLink(full)) agent.Paths[full] = 0;
            }
            catch { }       // not readable, or a setting that is no path
        }

        /// <summary>
        /// True when the path or a folder above it is a link. What is behind a link is somewhere else, or
        /// belongs to a folder that is counted already.
        /// </summary>
        bool BehindLink(string path)
        {
            if (path == null || roots.Contains(path)) return false;
            bool link;
            if (!linked.TryGetValue(path, out link))
                linked[path] = link = (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 || BehindLink(Path.GetDirectoryName(path));
            return link;
        }

        string[] Below(string folder, string pattern)
        {
            try
            {
                if (progress.CancelRequested || !Directory.Exists(folder) || BehindLink(folder)) return new string[0];
                return Directory.GetDirectories(folder, pattern);
            }
            catch { return new string[0]; }
        }

        static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
    }

    /// <summary>How much an agent held at one moment.</summary>
    public sealed class Reading
    {
        public DateTime Utc;
        public long Bytes;
    }

    /// <summary>
    /// Past sizes of every agent, one a day. They have their own file, read again for every report: a window
    /// that was left open cannot write an old copy over what the weekly one added.
    /// </summary>
    public static class Readings
    {
        const int KeepDays = 60;
        const double HalfWeek = 3.5;

        /// <summary>Compares the agents with the past and adds today. False when today could not be saved.</summary>
        public static bool Record(string file, List<Agent> agents, DateTime now)
        {
            if (file == null) return true;
            Dictionary<string, List<Reading>> past;
            try { past = Load(file); }
            catch { return false; }     // there may be history in it, so it is not written over

            StringBuilder sb = new StringBuilder();
            foreach (Agent agent in agents)
            {
                List<Reading> readings;
                if (!past.TryGetValue(agent.Id, out readings)) readings = new List<Reading>();
                DateTime today = now.ToLocalTime().Date;
                readings.RemoveAll(delegate(Reading r) { return r.Utc.ToLocalTime().Date >= today || r.Utc < now.AddDays(-KeepDays); });
                readings.Sort(delegate(Reading a, Reading b) { return b.Utc.CompareTo(a.Utc); });
                Compare(agent, readings, now);

                // Nothing found is a reading too: next week it tells a new agent from one the app has just learned about.
                Reading current = new Reading();
                current.Utc = now;
                current.Bytes = agent.Bytes;
                readings.Insert(0, current);
                past[agent.Id] = readings;
            }
            foreach (KeyValuePair<string, List<Reading>> agent in past)
                foreach (Reading r in agent.Value)
                    sb.Append(agent.Key).Append('\t').Append(r.Utc.ToString("o", CultureInfo.InvariantCulture)).Append('\t')
                      .Append(r.Bytes.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
            // Written beside the old file, which stays whole until the new one is: a full disk must not cost the history.
            string fresh = file + ".new";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file)));
                File.WriteAllText(fresh, sb.ToString(), new UTF8Encoding(false));
                if (File.Exists(file)) File.Replace(fresh, file, null);
                else File.Move(fresh, file);
                return true;
            }
            catch
            {
                try { File.Delete(fresh); } catch { }
                return false;
            }
        }

        // The readings are from before today. The one closest to a week old is the one to compare with: when
        // the PC was off last Monday, that is Tuesday's and not the one of two weeks ago. A look a day or two
        // ago only counts when there is nothing older.
        static void Compare(Agent agent, List<Reading> readings, DateTime now)
        {
            agent.Since = Closest(readings.FindAll(delegate(Reading r) { return r.Utc <= now.AddDays(-HalfWeek); }), now.AddDays(-7))
                ?? Closest(readings, now.AddDays(-7));
            agent.Weeks.Clear();
            for (int days = 7; days <= KeepDays; days += 7)
            {
                Reading r = Closest(readings, now.AddDays(-days));
                if (r != null && Math.Abs((now.AddDays(-days) - r.Utc).TotalDays) <= HalfWeek && !agent.Weeks.Contains(r)) agent.Weeks.Add(r);
            }
        }

        static Reading Closest(List<Reading> readings, DateTime to)
        {
            Reading best = null;
            foreach (Reading r in readings)
                if (best == null || (r.Utc - to).Duration() < (best.Utc - to).Duration()) best = r;
            return best;
        }

        static Dictionary<string, List<Reading>> Load(string file)
        {
            Dictionary<string, List<Reading>> past = new Dictionary<string, List<Reading>>();
            if (!File.Exists(file)) return past;
            foreach (string line in File.ReadAllLines(file))
            {
                if (line.Length == 0) continue;
                string[] p = line.Split('\t');
                Reading r = new Reading();
                if (p.Length != 3 || !long.TryParse(p[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out r.Bytes) ||
                    !DateTime.TryParse(p[1], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out r.Utc))
                    throw new InvalidDataException("This is not a file of readings: " + file);
                List<Reading> readings;
                if (!past.TryGetValue(p[0], out readings)) past[p[0]] = readings = new List<Reading>();
                readings.Add(r);
            }
            return past;
        }
    }
}
