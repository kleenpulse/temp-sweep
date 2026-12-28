using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace TempSweep
{
    public enum State
    {
        Ready,      // safe to clear, comes back by itself
        YourCall,   // can be cleared, but costs something, so it starts unticked
        InUse,      // a program needs it right now
        Refused,    // clearing it would break something, or it is not what it claims to be
        Report,     // shown only
    }

    /// <summary>One line in the window: something found on this PC and what the app thinks of it.</summary>
    public sealed class Row
    {
        public string Id;
        public string Group;
        public string Title;
        public string About;
        public string Status = "";
        public string Why = "";
        public string Past = "";        // earlier sizes, for the details
        public State State;
        public long Bytes;
        public int Items;
        public bool TickedByDefault = true;
        public readonly List<string> Paths = new List<string>();
        public readonly Dictionary<string, long> PathBytes = new Dictionary<string, long>();

        public Cache Cache;             // null for the rows about the Temp folder
        public int TempCategory = -1;   // a Category, or Brain.EditedWork

        public long Freed;
        public string Outcome;          // set after cleaning when something was left behind

        public bool CanClean { get { return State == State.Ready || State == State.YourCall; } }
    }

    /// <summary>Everything one look at the PC found.</summary>
    public sealed class Picture
    {
        public readonly List<Row> Rows = new List<Row>();
        public ScanResult Temp;
        public int KeepHours;
        public int AlreadyClean;
        public DateTime TakenUtc;

        /// <summary>Too old to delete from: Temp is scanned again first.</summary>
        public bool IsStale { get { return DateTime.UtcNow - TakenUtc > StaleAfter; } }
        static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(2);

        public Row Find(string id)
        {
            foreach (Row r in Rows) if (r.Id == id) return r;
            return null;
        }
    }

    public sealed class BigFolder
    {
        public string Path;
        public long Bytes;
        public long Known;      // the part of it that already has a row
    }

    /// <summary>Looks at every known place, decides what is safe to clear, and clears what was ticked.</summary>
    public sealed class Brain
    {
        public const int EditedWork = 4;

        const long WorthShowing = 1024 * 1024;
        const long WorthAWord = 1024L * 1024 * 1024;
        const long BigFolderBytes = 500L * 1024 * 1024;
        const int LookThreads = 4;

        static readonly string[] TempIds = { "temp-claude", "temp-tools", "temp-browsers", "temp-other", "temp-edited" };
        static readonly string[] TempTitles =
        {
            "Claude session scratch folders",
            "Tool caches (Cursor, Node, Jest, pytest, bunx)",
            "Browser automation profiles",
            "Other stale temp files",
            "Folders with edited source files",
        };
        static readonly string[] TempAbout =
        {
            "Scratch folders of old Claude Code sessions. Live session state is never touched.",
            "Tools fill these again when they need them.",
            "Throwaway browser profiles left by Playwright, Puppeteer and similar.",
            "Everything else in Temp that nothing has touched inside the keep window.",
            "Somebody changed source files in these, and the edits may exist nowhere else. Check that they landed in the real project first.",
        };

        public readonly Progress Progress = new Progress();
        public readonly Memory Memory;
        public bool AllowWindowsSettings;       // off without a window, so a script cannot turn off hibernation
        public string AgentHistory;             // file with past sizes of the agents, or null to keep none

        readonly Engine temp;
        readonly Places places;                 // null: only the Temp folder
        readonly DateTime? fixedNow;
        readonly string homeDrive;

        public Brain(string tempRoot, Places places, Memory memory, DateTime? fixedNow)
        {
            this.places = places;
            this.fixedNow = fixedNow;
            Memory = memory;
            temp = new Engine(tempRoot, Progress);
            temp.FixedNowUtc = fixedNow;
            homeDrive = Path.GetPathRoot(places != null ? places.Profile : temp.Root);
        }

        public string TempRoot { get { return temp.Root; } }
        public string Drive { get { return homeDrive.TrimEnd('\\'); } }
        DateTime Now { get { return fixedNow.HasValue ? fixedNow.Value : DateTime.UtcNow; } }

        // ---------------------------------------------------------------- look

        public Picture Look(int keepHours)
        {
            Progress.Start(1);
            try
            {
                Picture picture = new Picture();
                picture.KeepHours = keepHours;
                Running running = Running.Snapshot();
                List<Cache> caches = places == null ? new List<Cache>() : Catalog.For(places);
                Row[] found = new Row[caches.Count];

                // -1 is the Temp folder. Each worker takes one job at a time, so a large cache holds up nothing else.
                List<int> jobs = new List<int>();
                for (int i = -1; i < caches.Count; i++) jobs.Add(i);
                Interlocked.Add(ref Progress.Total, caches.Count);
                Each(jobs, delegate(int i)
                {
                    if (i < 0) picture.Temp = temp.Scan(keepHours, running);
                    else
                    {
                        found[i] = Assess(caches[i], keepHours, running);
                        Interlocked.Increment(ref Progress.Done);
                    }
                });

                AddTempRows(picture);
                foreach (Row row in found)
                {
                    if (row == null) continue;
                    if (row.Bytes >= WorthShowing || row.State == State.Refused) picture.Rows.Add(row);
                    else if (row.State != State.Report) picture.AlreadyClean++;
                }
                picture.TakenUtc = DateTime.UtcNow;
                return picture;
            }
            finally { Progress.Phase = 0; }
        }

        static void Each<T>(IList<T> jobs, Action<T> work)
        {
            ParallelOptions options = new ParallelOptions();
            options.MaxDegreeOfParallelism = LookThreads;
            Parallel.ForEach(Partitioner.Create(jobs, EnumerablePartitionerOptions.NoBuffering), options, work);
        }

        void AddTempRows(Picture picture)
        {
            for (int i = 0; i < TempIds.Length; i++)
            {
                Row row = new Row();
                row.Id = TempIds[i];
                row.Group = Catalog.Temp;
                row.Title = TempTitles[i];
                row.About = TempAbout[i];
                row.TempCategory = i;
                row.Paths.Add(temp.Root);
                foreach (Item it in picture.Temp.Items)
                {
                    if (i == EditedWork ? it.Verdict != Verdict.KeptEditedWork
                                        : it.Verdict != Verdict.Delete || (int)it.Category != i) continue;
                    row.Items++;
                    row.Bytes += it.Bytes;
                }
                if (i == EditedWork)
                {
                    if (row.Items == 0) continue;
                    row.State = State.YourCall;
                    row.Status = "Look first";
                    row.TickedByDefault = false;
                }
                else row.Status = row.Items == 0 ? "Nothing stale" : row.Items + (row.Items == 1 ? " item" : " items");
                picture.Rows.Add(row);
            }
        }

        // ------------------------------------------------------------- judging

        Row Assess(Cache cache, int keepHours, Running running)
        {
            Progress.Current = cache.Title;
            Row row = new Row();
            row.Id = cache.Id;
            row.Group = cache.Group;
            row.Title = cache.Title;
            row.About = cache.About;
            row.Cache = cache;
            row.TickedByDefault = cache.TickedByDefault;

            if (cache.Method == Method.Hibernation || cache.Method == Method.Report)
            {
                foreach (string path in cache.Paths)
                {
                    long size = Directory.Exists(path) ? Engine.MeasureOnly(path, Progress).Bytes : RootFileSize(path);
                    if (size == 0) continue;
                    row.Paths.Add(path);
                    row.PathBytes[path] = size;
                    row.Bytes += size;
                }
                if (row.Paths.Count == 0) return null;
                row.State = cache.Method == Method.Report ? State.Report : State.YourCall;
                row.Status = cache.Method == Method.Report ? "Not touched" : "Your call";
                return row;
            }

            DateTime newest = DateTime.MinValue;
            foreach (string path in cache.Paths)
            {
                List<string> leftovers = Leftovers(path);
                if (!Directory.Exists(path) && leftovers.Count == 0) continue;
                row.Paths.Add(path);
                long before = row.Bytes;
                foreach (string leftover in leftovers) row.Bytes += Engine.MeasureOnly(leftover, Progress).Bytes;
                if (!Directory.Exists(path)) continue;

                Engine engine;
                try { engine = Open(path); }
                catch (ArgumentException ex) { return Refuse(row, "Left alone", ex.Message); }

                List<string> names = engine.TopNames();
                if (!Recognised(cache, names))
                    return Refuse(row, "Not recognised", "This folder does not look like that cache, so nothing in it is touched. Check the setting that points here.");
                if (HasLinkedStore(cache, path))
                    return Refuse(Measured(row, engine, cache), "Projects need it",
                        "Installed packages are links into this store, so clearing it would break projects that work today. " +
                        "The tool's own prune command removes only what nothing uses.");

                if (cache.Method == Method.TempRules)
                {
                    ScanResult scan = engine.Scan(keepHours, running);
                    row.Bytes += scan.Bytes(Verdict.Delete);
                }
                else if (cache.Method == Method.OldVersions)
                {
                    foreach (string old in OlderVersions(names)) row.Bytes += Engine.MeasureOnly(path + "\\" + old, Progress).Bytes;
                }
                else
                {
                    Item all = engine.MeasureContents(cache.Keep);
                    row.Bytes += all.Bytes;
                    if (all.Newest > newest) newest = all.Newest;
                }
                row.PathBytes[path] = row.Bytes - before;
            }
            if (row.Paths.Count == 0) return null;

            string status, why;
            if (Blocked(cache, row.Paths, running, out status, out why))
            {
                row.State = State.InUse;
                row.Status = status;
                row.Why = why;
                return row;
            }
            if (!cache.AlwaysBusy && newest > Now.AddMinutes(-Engine.InUseMinutes))
            {
                row.State = State.InUse;
                row.Status = "Just used";
                row.Why = "Something wrote to it in the last " + Engine.InUseMinutes + " minutes, so an install may be running. Try again soon.";
                return row;
            }

            row.State = cache.TickedByDefault ? State.Ready : State.YourCall;
            row.Status = cache.TickedByDefault ? "Safe to clear" : "Your call";
            string drive = Path.GetPathRoot(row.Paths[0]);
            if (!string.Equals(drive, homeDrive, StringComparison.OrdinalIgnoreCase))
            {
                row.State = State.YourCall;
                row.Status = "On " + drive.TrimEnd('\\');
                row.Why = "It is on " + drive.TrimEnd('\\') + ", so clearing it frees nothing on " + Drive + ".";
                row.TickedByDefault = false;
            }
            return row;
        }

        Engine Open(string path)
        {
            Engine engine = new Engine(path, Progress);
            engine.FixedNowUtc = fixedNow;
            return engine;
        }

        Row Measured(Row row, Engine engine, Cache cache)
        {
            long size = engine.MeasureContents(cache.Keep).Bytes;
            row.Bytes += size;
            row.PathBytes[engine.Root] = size;
            return row;
        }

        static Row Refuse(Row row, string status, string why)
        {
            row.State = State.Refused;
            row.Status = status;
            row.Why = why;
            return row;
        }

        static bool Recognised(Cache cache, List<string> names)
        {
            if (cache.LooksLike == null || names.Count == 0) return true;
            foreach (string name in names) if (cache.LooksLike.IsMatch(name)) return true;
            return false;
        }

        // pnpm and Bun can keep one shared store that node_modules folders link into instead of copying.
        static bool HasLinkedStore(Cache cache, string path)
        {
            if (cache.LinkedStore == null) return false;
            try
            {
                string[] parts = cache.LinkedStore.Split('\\');
                string[] parents = parts.Length == 1 ? new string[] { path } : Directory.GetDirectories(path, parts[0]);
                foreach (string parent in parents)
                {
                    string store = parent + "\\" + parts[parts.Length - 1];
                    if (Directory.Exists(store) && Directory.GetFileSystemEntries(store).Length > 0) return true;
                }
                return false;
            }
            catch { return true; }
        }

        /// <summary>True while a running program needs the cache.</summary>
        static bool Blocked(Cache cache, List<string> paths, Running running, out string status, out string why)
        {
            status = why = null;
            string user;
            if (cache.MustBeClosed != null && (user = running.FirstNamed(cache.MustBeClosed)) != null)
            {
                string name = user.Substring(0, user.IndexOf(".exe", StringComparison.OrdinalIgnoreCase));
                status = "Close " + char.ToUpperInvariant(name[0]) + name.Substring(1) + " first";
                why = user + " is running and writes here.";
                return true;
            }
            // These two styles check every folder inside on its own.
            if (cache.Method == Method.TempRules || cache.Method == Method.OldVersions) return false;
            foreach (string path in paths)
            {
                user = running.UserOf(path);
                if (user == null && cache.LockFile != null && IsHeld(path + "\\" + cache.LockFile))
                    user = running.FirstNamed(cache.LockedBy) ?? "A program";
                if (user == null) continue;
                status = "In use";
                why = user + " is using it. Stop that program, then rescan.";
                return true;
            }
            return false;
        }

        static bool IsHeld(string file)
        {
            if (!File.Exists(file)) return false;
            try
            {
                using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) return false;
            }
            catch { return true; }
        }

        static readonly Regex Versioned = new Regex(@"^(.+)-(\d{1,9})$", RegexOptions.CultureInvariant);

        static List<string> OlderVersions(List<string> names)
        {
            Dictionary<string, int> newest = new Dictionary<string, int>();
            foreach (string name in names)
            {
                Match m = Versioned.Match(name);
                if (!m.Success) continue;
                int version = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), best;
                if (!newest.TryGetValue(m.Groups[1].Value, out best) || version > best) newest[m.Groups[1].Value] = version;
            }
            List<string> older = new List<string>();
            foreach (string name in names)
            {
                Match m = Versioned.Match(name);
                if (name.EndsWith(Engine.AsideSuffix, StringComparison.OrdinalIgnoreCase) ||
                    m.Success && int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) < newest[m.Groups[1].Value]) older.Add(name);
            }
            return older;
        }

        // Folders a stopped or interrupted clean moved aside and did not finish deleting.
        static List<string> Leftovers(string path)
        {
            List<string> found = new List<string>();
            try
            {
                string parent = Path.GetDirectoryName(path);
                if (Directory.Exists(parent))
                    found.AddRange(Directory.GetDirectories(parent, Path.GetFileName(path) + Engine.AsideSuffix + "*"));
            }
            catch { }
            return found;
        }

        // pagefile.sys and hiberfil.sys cannot be opened, but the folder listing carries their size.
        static long RootFileSize(string path)
        {
            try
            {
                foreach (FileInfo f in new DirectoryInfo(Path.GetDirectoryName(path)).GetFiles(Path.GetFileName(path))) return f.Length;
            }
            catch { }
            return 0;
        }

        // --------------------------------------------------------------- clean

        /// <summary>
        /// Cleans the rows with these ids. Rules are checked again right before each delete,
        /// because programs may have started since the look.
        /// </summary>
        public CleanResult Clean(Picture picture, ICollection<string> ids)
        {
            CleanResult total = new CleanResult();
            try
            {
                Running running = Running.Snapshot();
                ScanResult tempScan = picture.Temp;
                if (picture.IsStale)
                {
                    Progress.Start(1);
                    tempScan = temp.Scan(picture.KeepHours, running);
                }

                Progress.Start(2);
                long planned = 0;
                foreach (Row row in picture.Rows) if (ids.Contains(row.Id) && row.CanClean) planned += row.Bytes;
                Interlocked.Exchange(ref Progress.PlannedBytes, planned);

                foreach (Row row in picture.Rows)
                {
                    row.Freed = 0;
                    row.Outcome = null;
                    if (!ids.Contains(row.Id) || !row.CanClean) continue;
                    if (Progress.CancelRequested) break;
                    long before = Interlocked.Read(ref Progress.BytesDone);

                    if (row.TempCategory >= 0) CleanTemp(row, tempScan, total);
                    else if (row.Cache.Method == Method.Hibernation) TurnOffHibernation(row);
                    else CleanCache(row, picture.KeepHours, running, total);

                    row.Freed = Interlocked.Read(ref Progress.BytesDone) - before;
                    Memory.SetCleaned(row.Id, Math.Max(0, row.Bytes - row.Freed));
                }
                total.BytesFreed = Interlocked.Read(ref Progress.BytesDone);
                total.Cancelled = Progress.CancelRequested;
                Memory.Save();
                return total;
            }
            finally { Progress.Phase = 0; }
        }

        void CleanTemp(Row row, ScanResult scan, CleanResult total)
        {
            List<Item> items;
            if (row.TempCategory == EditedWork) items = scan.ApproveEditedWork();
            else
            {
                bool[] only = new bool[4];
                only[row.TempCategory] = true;
                items = scan.Deletable(only);
            }
            Merge(row, temp.Clean(items), total);
        }

        static void Merge(Row row, CleanResult part, CleanResult total)
        {
            total.Removed += part.Removed;
            total.Locked.AddRange(part.Locked);
            if (part.Locked.Count > 0) row.Outcome = part.Locked.Count + " in use and left in place";
        }

        void CleanCache(Row row, int keepHours, Running running, CleanResult total)
        {
            Cache cache = row.Cache;
            string status, why;
            if (Blocked(cache, row.Paths, running, out status, out why))
            {
                row.Outcome = "Left alone. " + why;
                total.Locked.Add(row.Title);
                return;
            }
            bool whole = true;
            foreach (string path in row.Paths)
            {
                if (Progress.CancelRequested) return;
                Progress.Current = row.Title;
                foreach (string leftover in Leftovers(path)) DeleteAside(leftover);
                if (!Directory.Exists(path)) continue;

                Engine engine = Open(path);
                if (!Recognised(cache, engine.TopNames()) || HasLinkedStore(cache, path)) { whole = false; continue; }

                if (cache.Method == Method.TempRules)
                    Merge(row, engine.Clean(engine.Scan(keepHours, running).Deletable(null)), total);
                else if (cache.Method == Method.OldVersions)
                {
                    Dictionary<string, string> users = running.UsersUnder(path);
                    foreach (string old in OlderVersions(engine.TopNames()))
                        if (users.ContainsKey(old.ToLowerInvariant()) || !ClearWhole(path + "\\" + old, false)) whole = false;
                }
                // A cache folder that is itself a link was moved to another drive on purpose. Keep the link.
                else if (cache.Method == Method.Contents || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    engine.CleanContents(cache.Keep);
                else if (!ClearWhole(path, true)) whole = false;
            }
            if (whole) total.Removed++;
            else
            {
                row.Outcome = "Part of it is in use and was left alone";
                total.Locked.Add(row.Title);
            }
        }

        /// <summary>
        /// Moves the folder aside in one step, then deletes it. Tools see a full cache or an empty
        /// one, never half of one, and Windows refuses the move while a file inside is open.
        /// </summary>
        bool ClearWhole(string path, bool recreate)
        {
            string aside = path;
            if (!path.EndsWith(Engine.AsideSuffix, StringComparison.OrdinalIgnoreCase))
            {
                aside = path + Engine.AsideSuffix;
                for (int n = 2; Directory.Exists(aside); n++) aside = path + Engine.AsideSuffix + n;
                if (!Engine.TryMove(path, aside)) return false;
                if (recreate) Directory.CreateDirectory(path);
            }
            DeleteAside(aside);
            return true;
        }

        void DeleteAside(string aside)
        {
            Open(aside).CleanContents(null);
            try { Directory.Delete(aside); } catch { }
        }

        void TurnOffHibernation(Row row)
        {
            if (!AllowWindowsSettings) { row.Outcome = "Only possible from the window"; return; }
            try
            {
                ProcessStartInfo start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "powercfg.exe"), "/h off");
                start.Verb = "runas";       // Windows asks for permission
                start.UseShellExecute = true;
                start.WindowStyle = ProcessWindowStyle.Hidden;
                using (Process p = Process.Start(start)) p.WaitForExit(60000);
            }
            catch (Win32Exception) { row.Outcome = "Windows did not get permission"; return; }
            if (RootFileSize(row.Paths[0]) == 0) Interlocked.Add(ref Progress.BytesDone, row.Bytes);
            else row.Outcome = "Windows kept the hibernation file";
        }

        // --------------------------------------------------- what else is big?

        /// <summary>Measures the folders where programs hide things. Reads only.</summary>
        public List<BigFolder> LookAround(Picture picture)
        {
            Progress.Start(1);
            try
            {
                List<string> parents = new List<string>();
                parents.Add(places.Profile);
                parents.Add(places.Local);
                parents.Add(places.Roaming);
                parents.Add(places.LocalLow);
                parents.Add(places.Local + "\\Packages");
                parents.Add(places.Local + "\\Programs");
                if (places.Real)
                {
                    parents.Add(homeDrive.TrimEnd('\\'));
                    parents.Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
                    parents.Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
                    parents.Add(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
                }
                HashSet<string> skip = new HashSet<string>(parents, StringComparer.OrdinalIgnoreCase);
                skip.Add(places.Profile + "\\AppData");
                skip.Add(Path.GetDirectoryName(places.Profile));
                skip.Add(temp.Root);
                skip.Add(Environment.GetFolderPath(Environment.SpecialFolder.Windows));

                List<string> folders = new List<string>();
                foreach (string parent in parents)
                {
                    if (string.IsNullOrEmpty(parent)) continue;
                    string[] children;
                    try { children = Directory.GetDirectories(parent + "\\"); } catch { continue; }
                    foreach (string child in children)
                    {
                        if (skip.Contains(child)) continue;
                        try { if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0) continue; } catch { continue; }
                        folders.Add(child);
                    }
                }
                Interlocked.Exchange(ref Progress.Total, folders.Count);

                List<BigFolder> big = new List<BigFolder>();
                Each(folders, delegate(string folder)
                {
                    if (Progress.CancelRequested) return;
                    Progress.Current = folder;
                    long bytes = Engine.MeasureOnly(folder, Progress).Bytes;
                    Interlocked.Increment(ref Progress.Done);
                    if (bytes < BigFolderBytes) return;
                    BigFolder b = new BigFolder();
                    b.Path = folder;
                    b.Bytes = bytes;
                    foreach (Row row in picture.Rows)
                        foreach (KeyValuePair<string, long> part in row.PathBytes)
                            if ((part.Key + "\\").StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase)) b.Known += part.Value;
                    lock (big) big.Add(b);
                });
                big.Sort(delegate(BigFolder a, BigFolder b) { return b.Bytes.CompareTo(a.Bytes); });
                return big;
            }
            finally { Progress.Phase = 0; }
        }

        // -------------------------------------------------------------- agents

        /// <summary>Measures what every known coding agent keeps on this PC, largest first. Reads only.</summary>
        public List<Agent> MeasureAgents()
        {
            Progress.Start(1);
            try
            {
                List<Agent> agents = Agents.For(places, temp.Root, Progress);
                List<KeyValuePair<Agent, string>> folders = new List<KeyValuePair<Agent, string>>();
                foreach (Agent agent in agents)
                    foreach (string path in agent.Paths.Keys) folders.Add(new KeyValuePair<Agent, string>(agent, path));
                // A folder of one agent can sit inside another's. Each is measured without the others in it, so no
                // byte counts twice: Antigravity keeps its data in Gemini's folder, and editors keep extensions in theirs.
                List<string> owned = new List<string>();
                foreach (KeyValuePair<Agent, string> folder in folders) owned.Add(folder.Value);
                Interlocked.Exchange(ref Progress.Total, folders.Count);
                Each(folders, delegate(KeyValuePair<Agent, string> folder)
                {
                    if (Progress.CancelRequested) return;
                    Progress.Current = folder.Key.Name;
                    long bytes = Directory.Exists(folder.Value) ? Engine.MeasureOnDisk(folder.Value, owned, Progress) : FileSize(folder.Value);
                    lock (agents) folder.Key.Paths[folder.Value] = bytes;
                    Interlocked.Increment(ref Progress.Done);
                });
                foreach (Agent agent in agents) foreach (long bytes in agent.Paths.Values) agent.Bytes += bytes;
                agents.Sort(delegate(Agent a, Agent b) { return b.Bytes.CompareTo(a.Bytes); });
                return agents;
            }
            finally { Progress.Phase = 0; }
        }

        static long FileSize(string path)
        {
            try { return new FileInfo(path).Length; }
            catch { return 0; }
        }

        /// <summary>Compares the agents with earlier readings and keeps this one. False when it could not be saved.</summary>
        public bool RecordAgents(List<Agent> agents) { return Readings.Record(AgentHistory, agents, Now); }

        // -------------------------------------------------------------- advice

        /// <summary>The one or two things worth knowing that a click on Clean will not solve.</summary>
        public List<string> Advice(Picture picture)
        {
            List<string> advice = new List<string>();
            Row blocked = null;
            foreach (Row row in picture.Rows)
                if (row.State == State.InUse && row.Bytes >= WorthAWord && (blocked == null || row.Bytes > blocked.Bytes)) blocked = row;
            if (blocked != null)
                advice.Add(Format.Size(blocked.Bytes) + " more is waiting in " + blocked.Title + ". " + blocked.Why);

            Row edited = picture.Find(TempIds[EditedWork]);
            if (edited != null)
                advice.Add(edited.Items == 1
                    ? "1 item in Temp (" + Format.Size(edited.Bytes) + ") holds edited source files. Look before you clear it."
                    : edited.Items + " items in Temp (" + Format.Size(edited.Bytes) + ") hold edited source files. Look before you clear them.");

            Row page = picture.Find("pagefile");
            if (page != null && page.Bytes >= 8 * WorthAWord)
                advice.Add("The Windows page file has grown to " + Format.Size(page.Bytes) +
                           ". Closing heavy programs or restarting shrinks it.");
            return advice;
        }

        /// <summary>How a row changed since it was last cleaned, or null.</summary>
        public string SinceCleaned(Row row)
        {
            Memory.Fact? last = Memory.Cleaned(row.Id);
            if (!last.HasValue) return null;
            long grown = row.Bytes - last.Value.Bytes;
            string when = last.Value.Utc.ToLocalTime().ToString("d MMM", CultureInfo.InvariantCulture);
            return grown > 0 ? "Grew " + Format.Size(grown) + " since you cleaned it on " + when + "." : "Last cleaned on " + when + ".";
        }
    }

    public static class Report
    {
        public static string ToJson(Brain brain, Picture picture, CleanResult clean, List<Agent> agents, string error)
        {
            ScanResult scan = picture.Temp;
            StringBuilder sb = new StringBuilder();
            sb.Append("{\n");
            if (error != null) sb.Append("  \"error\": ").Append(Str(error)).Append(",\n");
            sb.Append("  \"root\": ").Append(Str(brain.TempRoot)).Append(",\n");
            sb.Append("  \"keepHours\": ").Append(picture.KeepHours).Append(",\n");
            sb.Append("  \"totalBytes\": ").Append(scan.TotalBytes()).Append(",\n");
            sb.Append("  \"deletableBytes\": ").Append(scan.Bytes(Verdict.Delete)).Append(",\n");
            if (clean != null)
            {
                sb.Append("  \"freedBytes\": ").Append(clean.BytesFreed).Append(",\n");
                sb.Append("  \"removed\": ").Append(clean.Removed).Append(",\n");
                sb.Append("  \"locked\": ").Append(List(clean.Locked)).Append(",\n");
            }
            sb.Append("  \"advice\": ").Append(List(brain.Advice(picture))).Append(",\n");
            if (agents != null)
            {
                sb.Append("  \"agents\": [\n");
                for (int i = 0; i < agents.Count; i++)
                {
                    Agent a = agents[i];
                    sb.Append("    {\"id\": ").Append(Str(a.Id));
                    sb.Append(", \"name\": ").Append(Str(a.Name));
                    sb.Append(", \"bytes\": ").Append(a.Bytes);
                    sb.Append(", \"since\": ").Append(a.Since == null ? "null" : Str(a.Since.Utc.ToString("o", CultureInfo.InvariantCulture)));
                    sb.Append(", \"change\": ").Append(a.Since == null ? "null" : a.Change.ToString(CultureInfo.InvariantCulture));
                    sb.Append(", \"paths\": [");
                    int n = 0;
                    foreach (KeyValuePair<string, long> part in a.Paths)
                        sb.Append(n++ > 0 ? ", " : "").Append("{\"path\": ").Append(Str(part.Key)).Append(", \"bytes\": ").Append(part.Value).Append("}");
                    sb.Append(i < agents.Count - 1 ? "]},\n" : "]}\n");
                }
                sb.Append("  ],\n");
            }
            sb.Append("  \"rows\": [\n");
            for (int i = 0; i < picture.Rows.Count; i++)
            {
                Row r = picture.Rows[i];
                sb.Append("    {\"id\": ").Append(Str(r.Id));
                sb.Append(", \"title\": ").Append(Str(r.Title));
                sb.Append(", \"state\": ").Append(Str(r.State.ToString()));
                sb.Append(", \"status\": ").Append(Str(r.Status));
                sb.Append(", \"why\": ").Append(Str(r.Why));
                sb.Append(", \"ticked\": ").Append(r.CanClean && brain.Memory.Ticked(r) ? "true" : "false");
                sb.Append(", \"bytes\": ").Append(r.Bytes);
                sb.Append(", \"freed\": ").Append(r.Freed);
                sb.Append(", \"outcome\": ").Append(Str(r.Outcome));
                sb.Append(", \"paths\": ").Append(List(r.Paths));
                sb.Append(i < picture.Rows.Count - 1 ? "},\n" : "}\n");
            }
            sb.Append("  ],\n");
            sb.Append("  \"items\": [\n");
            for (int i = 0; i < scan.Items.Count; i++)
            {
                Item it = scan.Items[i];
                sb.Append("    {\"name\": ").Append(Str(it.Name));
                sb.Append(", \"category\": ").Append(Str(it.Category.ToString()));
                sb.Append(", \"verdict\": ").Append(Str(it.Verdict.ToString()));
                sb.Append(", \"reason\": ").Append(Str(it.Reason));
                sb.Append(", \"bytes\": ").Append(it.Bytes);
                sb.Append(", \"files\": ").Append(it.Files);
                sb.Append(", \"newest\": ").Append(Str(it.Newest.ToString("o", CultureInfo.InvariantCulture)));
                sb.Append(i < scan.Items.Count - 1 ? "},\n" : "}\n");
            }
            sb.Append("  ]\n}\n");
            return sb.ToString();
        }

        static string List(List<string> values)
        {
            StringBuilder sb = new StringBuilder("[");
            for (int i = 0; i < values.Count; i++) sb.Append(i > 0 ? ", " : "").Append(Str(values[i]));
            return sb.Append("]").ToString();
        }

        public static string Str(string s)
        {
            StringBuilder sb = new StringBuilder("\"");
            foreach (char c in s ?? "")
            {
                if (c == '"') sb.Append("\\\"");
                else if (c == '\\') sb.Append("\\\\");
                else if (c == '\n') sb.Append("\\n");
                else if (c == '\r') sb.Append("\\r");
                else if (c == '\t') sb.Append("\\t");
                else if (c < 32) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                else sb.Append(c);
            }
            return sb.Append('"').ToString();
        }
    }
}
