using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace TempSweep
{
    public enum Category { ClaudeScratch = 0, ToolCaches = 1, BrowserProfiles = 2, OtherStale = 3 }

    public enum Verdict { Delete = 0, KeptRecent = 1, KeptGitWork = 2 }

    public sealed class Item
    {
        public string FullPath;
        public string Name;
        public bool IsDirectory;
        public long Bytes;
        public int Files;
        public DateTime Newest;
        public Category Category;
        public Verdict Verdict;
    }

    public sealed class ScanResult
    {
        public readonly List<Item> Items = new List<Item>();
        public DateTime TakenUtc;

        public long Bytes(Verdict verdict)
        {
            long sum = 0;
            foreach (Item it in Items) if (it.Verdict == verdict) sum += it.Bytes;
            return sum;
        }

        public int Count(Verdict verdict)
        {
            int n = 0;
            foreach (Item it in Items) if (it.Verdict == verdict) n++;
            return n;
        }

        public long TotalBytes()
        {
            long sum = 0;
            foreach (Item it in Items) sum += it.Bytes;
            return sum;
        }

        public List<Item> Deletable(bool[] wantedCategories)
        {
            List<Item> list = new List<Item>();
            foreach (Item it in Items)
            {
                if (it.Verdict != Verdict.Delete) continue;
                if (wantedCategories != null && !wantedCategories[(int)it.Category]) continue;
                list.Add(it);
            }
            return list;
        }
    }

    public sealed class CleanResult
    {
        public long BytesFreed;
        public int Removed;
        public bool Cancelled;
        public readonly List<string> Locked = new List<string>();
    }

    /// <summary>
    /// Scans a temp folder and deletes what is stale. It never follows a junction or
    /// symlink, never touches a path outside its root, and keeps anything touched
    /// inside the keep window or holding git commits that exist on no remote.
    /// </summary>
    public sealed class Engine
    {
        // A cache on the always-delete list is still left alone when something wrote to it this recently.
        public const int InUseMinutes = 10;
        const int GitSearchDepth = 6;

        static readonly Regex ForcedCaches = new Regex(
            @"^(cursor-sandbox-cache|node-compile-cache|jest|jest_[0-9a-z]+|pytest-of-.+)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        static readonly Regex ToolCacheNames = new Regex(
            @"^(bunx-|bun-|uv-|pip-|npm-|yarn-|pnpm-|v8-compile-cache|go-build|gocache|vscode-|pyright-|shadcn-|gkinstall|node-gyp)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        static readonly Regex BrowserNames = new Regex(
            @"^(playwright|puppeteer|HeadlessChrome|HeadlessEdge|scoped_dir|cdp-|chrome_|chromium_|edge_|msedge)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        readonly string root;
        readonly string longRoot;

        // Live counters, read by the UI on a timer.
        public volatile string Current = "";
        public volatile int Phase;            // 0 idle, 1 scanning, 2 deleting
        public volatile bool CancelRequested;
        public int Done;
        public int Total;
        public long BytesDone;
        public long PlannedBytes;

        // Test hook: pins the clock so age rules can be checked without waiting.
        public DateTime? FixedNowUtc;

        public Engine(string rootPath)
        {
            if (string.IsNullOrWhiteSpace(rootPath)) throw new ArgumentException("No folder given.");
            string full = Path.GetFullPath(rootPath).TrimEnd('\\');
            if (full.StartsWith("\\\\", StringComparison.Ordinal))
                throw new ArgumentException("Network paths are not supported: " + full);
            if (full.Split('\\').Length < 3)
                throw new ArgumentException("Refusing to clean '" + full + "': too close to the drive root.");
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\');
            if (string.Equals(full, profile, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Refusing to clean the user profile folder.");
            if (!Directory.Exists(full))
                throw new ArgumentException("Folder not found: " + full);
            root = full;
            longRoot = "\\\\?\\" + full + "\\";
        }

        public string Root { get { return root; } }

        DateTime Now { get { return FixedNowUtc.HasValue ? FixedNowUtc.Value : DateTime.UtcNow; } }

        // ---------------------------------------------------------------- scan

        public ScanResult Scan(int keepHours)
        {
            Phase = 1;
            Interlocked.Exchange(ref Done, 0);
            Interlocked.Exchange(ref Total, 0);
            Current = "";
            try
            {
                ScanResult result = new ScanResult();
                List<Item> pending = new List<Item>();

                foreach (FileSystemInfo e in SafeList(new DirectoryInfo(longRoot)))
                {
                    // Claude Code keeps live session state in claude\. Only the per-session
                    // scratch folders under claude\s are candidates; the rest is left alone.
                    if (IsDir(e) && !IsLink(e) && string.Equals(e.Name, "claude", StringComparison.OrdinalIgnoreCase))
                    {
                        DirectoryInfo scratch = new DirectoryInfo(e.FullName + "\\s");
                        if (scratch.Exists && !IsLink(scratch))
                            foreach (FileSystemInfo child in SafeList(scratch))
                                pending.Add(MakeItem(child, Category.ClaudeScratch));
                        continue;
                    }
                    pending.Add(MakeItem(e, Classify(e.Name)));
                }

                Interlocked.Exchange(ref Total, pending.Count);
                foreach (Item it in pending)
                {
                    if (CancelRequested) break;
                    Current = it.Name;
                    List<string> gitDirs = new List<string>();
                    Measure(it, gitDirs);
                    it.Verdict = Decide(it, gitDirs, keepHours);
                    result.Items.Add(it);
                    Interlocked.Increment(ref Done);
                }
                result.TakenUtc = DateTime.UtcNow;
                return result;
            }
            finally
            {
                Phase = 0;
            }
        }

        Item MakeItem(FileSystemInfo e, Category category)
        {
            Item it = new Item();
            it.FullPath = e.FullName.Substring(4);          // drop the \\?\ prefix
            it.Name = e.FullName.Substring(longRoot.Length);
            it.IsDirectory = IsDir(e);
            it.Category = category;
            return it;
        }

        static Category Classify(string name)
        {
            if (ForcedCaches.IsMatch(name) || ToolCacheNames.IsMatch(name)) return Category.ToolCaches;
            if (BrowserNames.IsMatch(name)) return Category.BrowserProfiles;
            return Category.OtherStale;
        }

        Verdict Decide(Item it, List<string> gitDirs, int keepHours)
        {
            DateTime now = Now;
            bool forced = it.Category == Category.ToolCaches && ForcedCaches.IsMatch(it.Name);
            if (forced)
                return it.Newest > now.AddMinutes(-InUseMinutes) ? Verdict.KeptRecent : Verdict.Delete;
            if (keepHours > 0 && it.Newest > now.AddHours(-keepHours)) return Verdict.KeptRecent;
            foreach (string gitDir in gitDirs)
                if (HasLocalGitWork(gitDir)) return Verdict.KeptGitWork;
            return Verdict.Delete;
        }

        struct Frame
        {
            public DirectoryInfo Dir;
            public int Depth;
            public bool UnderNodeModules;
        }

        void Measure(Item item, List<string> gitDirs)
        {
            string longPath = "\\\\?\\" + item.FullPath;
            long bytes = 0;
            int files = 0;
            DateTime newest = DateTime.MinValue;

            if (!item.IsDirectory)
            {
                FileInfo fi = new FileInfo(longPath);
                try
                {
                    newest = Later(Later(newest, fi.LastWriteTimeUtc), fi.CreationTimeUtc);
                    if (!IsLink(fi)) bytes = fi.Length;
                    files = 1;
                }
                catch { }
            }
            else
            {
                DirectoryInfo top = new DirectoryInfo(longPath);
                try { newest = Later(Later(newest, top.LastWriteTimeUtc), top.CreationTimeUtc); } catch { }
                if (!IsLink(top))
                {
                    Stack<Frame> stack = new Stack<Frame>();
                    Frame first = new Frame();
                    first.Dir = top;
                    first.Depth = 1;
                    stack.Push(first);
                    while (stack.Count > 0)
                    {
                        if (CancelRequested) break;
                        Frame f = stack.Pop();
                        foreach (FileSystemInfo e in SafeList(f.Dir))
                        {
                            bool isDir, isLink;
                            try { isDir = IsDir(e); isLink = IsLink(e); } catch { continue; }
                            if (isDir && !isLink)
                            {
                                if (!f.UnderNodeModules && f.Depth <= GitSearchDepth && e.Name == ".git")
                                    gitDirs.Add(e.FullName);
                                Frame next = new Frame();
                                next.Dir = (DirectoryInfo)e;
                                next.Depth = f.Depth + 1;
                                next.UnderNodeModules = f.UnderNodeModules ||
                                    string.Equals(e.Name, "node_modules", StringComparison.OrdinalIgnoreCase);
                                stack.Push(next);
                            }
                            else if (!isDir)
                            {
                                try
                                {
                                    FileInfo fi = (FileInfo)e;
                                    if (!isLink) bytes += fi.Length;
                                    files++;
                                    newest = Later(Later(newest, fi.LastWriteTimeUtc), fi.CreationTimeUtc);
                                }
                                catch { }
                            }
                        }
                    }
                }
            }

            item.Bytes = bytes;
            item.Files = files;
            item.Newest = newest;
        }

        // A timestamp from the future is a broken clock or a forged file, not proof of recent use.
        DateTime Later(DateTime current, DateTime candidate)
        {
            if (candidate > Now.AddDays(1)) return current;
            return candidate > current ? candidate : current;
        }

        // ------------------------------------------------------------ git guard

        /// <summary>
        /// True when the repository holds commits that are on no remote. It only reads
        /// ref files and never runs git, so nothing in the repository gets executed.
        /// It errs on the side of keeping: anything it cannot read counts as work.
        /// Uncommitted edits are not detected; the keep window covers recent ones.
        /// </summary>
        static bool HasLocalGitWork(string gitDir)
        {
            try
            {
                string headFile = gitDir + "\\HEAD";
                if (!File.Exists(headFile)) return false;               // a stub, not a repository
                if (Directory.Exists(gitDir + "\\reftable")) return true; // format this code cannot read
                if (File.Exists(gitDir + "\\refs\\stash")) return true;

                List<string> local = new List<string>();
                List<string> elsewhere = new List<string>();
                CollectLooseRefs(gitDir + "\\refs\\heads", local);
                CollectLooseRefs(gitDir + "\\refs\\remotes", elsewhere);
                CollectLooseRefs(gitDir + "\\refs\\tags", elsewhere);

                string packed = gitDir + "\\packed-refs";
                if (File.Exists(packed))
                {
                    bool lastWasElsewhere = false;
                    foreach (string raw in File.ReadAllLines(packed))
                    {
                        string line = raw.Trim();
                        if (line.Length == 0 || line[0] == '#') continue;
                        if (line[0] == '^')
                        {
                            if (lastWasElsewhere) elsewhere.Add(line.Substring(1).Trim());
                            continue;
                        }
                        int space = line.IndexOf(' ');
                        if (space <= 0) continue;
                        string sha = line.Substring(0, space);
                        string name = line.Substring(space + 1).Trim();
                        lastWasElsewhere = false;
                        if (name == "refs/stash") return true;
                        if (name.StartsWith("refs/heads/", StringComparison.Ordinal)) local.Add(sha);
                        else if (name.StartsWith("refs/remotes/", StringComparison.Ordinal) ||
                                 name.StartsWith("refs/tags/", StringComparison.Ordinal))
                        {
                            elsewhere.Add(sha);
                            lastWasElsewhere = true;
                        }
                    }
                }

                string head = File.ReadAllText(headFile).Trim();
                if (head.Length > 0 && !head.StartsWith("ref:", StringComparison.Ordinal)) local.Add(head);

                HashSet<string> known = new HashSet<string>(elsewhere, StringComparer.OrdinalIgnoreCase);
                foreach (string sha in local)
                    if (!known.Contains(sha)) return true;
                return false;
            }
            catch
            {
                return true;
            }
        }

        static void CollectLooseRefs(string dir, List<string> into)
        {
            if (!Directory.Exists(dir)) return;
            foreach (string file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
            {
                string text = File.ReadAllText(file).Trim();
                if (text.Length == 0 || text.StartsWith("ref:", StringComparison.Ordinal)) continue;
                into.Add(text);
            }
        }

        // --------------------------------------------------------------- clean

        public CleanResult Clean(IList<Item> items)
        {
            Phase = 2;
            Interlocked.Exchange(ref Done, 0);
            Interlocked.Exchange(ref BytesDone, 0);
            Current = "";
            try
            {
                long planned = 0;
                int count = 0;
                foreach (Item it in items)
                {
                    if (it.Verdict != Verdict.Delete) continue;
                    planned += it.Bytes;
                    count++;
                }
                Interlocked.Exchange(ref PlannedBytes, planned);
                Interlocked.Exchange(ref Total, count);

                CleanResult result = new CleanResult();
                foreach (Item it in items)
                {
                    if (it.Verdict != Verdict.Delete) continue;
                    if (CancelRequested) break;
                    Current = it.Name;
                    string longPath = "\\\\?\\" + it.FullPath;
                    Guard(longPath);
                    try
                    {
                        if (it.IsDirectory)
                        {
                            DirectoryInfo di = new DirectoryInfo(longPath);
                            if (di.Exists)
                            {
                                if (IsLink(di)) di.Delete();   // removes the link, never its target
                                else DeleteDirectory(di);
                            }
                        }
                        else
                        {
                            FileInfo fi = new FileInfo(longPath);
                            if (fi.Exists) DeleteFile(fi);
                        }
                    }
                    catch { }

                    bool stillThere = it.IsDirectory ? Directory.Exists(longPath) : File.Exists(longPath);
                    if (!stillThere) result.Removed++;
                    else if (!CancelRequested) result.Locked.Add(it.Name);
                    Interlocked.Increment(ref Done);
                }
                result.BytesFreed = Interlocked.Read(ref BytesDone);
                result.Cancelled = CancelRequested;
                return result;
            }
            finally
            {
                Phase = 0;
            }
        }

        void Guard(string longPath)
        {
            if (longPath == null ||
                longPath.Length <= longRoot.Length ||
                !longPath.StartsWith(longRoot, StringComparison.OrdinalIgnoreCase) ||
                longPath.IndexOf("\\..", StringComparison.Ordinal) >= 0)
                throw new InvalidOperationException("Refusing to delete outside the temp folder: " + longPath);
        }

        void DeleteDirectory(DirectoryInfo dir)
        {
            Guard(dir.FullName);
            foreach (FileSystemInfo e in SafeList(dir))
            {
                if (CancelRequested) return;
                try
                {
                    bool isDir = IsDir(e);
                    bool isLink = IsLink(e);
                    if (isDir && !isLink) DeleteDirectory((DirectoryInfo)e);
                    else if (isDir) e.Delete();                // junction or directory symlink: unlink only
                    else DeleteFile((FileInfo)e);
                }
                catch { }
            }
            try
            {
                if ((dir.Attributes & FileAttributes.ReadOnly) != 0)
                    dir.Attributes = dir.Attributes & ~FileAttributes.ReadOnly;
                dir.Delete();
            }
            catch { }
        }

        void DeleteFile(FileInfo file)
        {
            Guard(file.FullName);
            long length = IsLink(file) ? 0 : file.Length;
            if ((file.Attributes & FileAttributes.ReadOnly) != 0)
                file.Attributes = file.Attributes & ~FileAttributes.ReadOnly;
            file.Delete();
            Interlocked.Add(ref BytesDone, length);
        }

        // ------------------------------------------------------------- helpers

        static FileSystemInfo[] SafeList(DirectoryInfo dir)
        {
            try { return dir.GetFileSystemInfos(); }
            catch { return new FileSystemInfo[0]; }
        }

        static bool IsDir(FileSystemInfo e) { return (e.Attributes & FileAttributes.Directory) != 0; }

        static bool IsLink(FileSystemInfo e) { return (e.Attributes & FileAttributes.ReparsePoint) != 0; }
    }

    public static class Format
    {
        public static string Size(long bytes)
        {
            const double KB = 1024, MB = KB * 1024, GB = MB * 1024;
            if (bytes >= GB) return (bytes / GB).ToString("0.00", CultureInfo.InvariantCulture) + " GB";
            if (bytes >= MB) return (bytes / MB).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
            if (bytes >= KB) return (bytes / KB).ToString("0", CultureInfo.InvariantCulture) + " KB";
            return bytes.ToString(CultureInfo.InvariantCulture) + " bytes";
        }

        public static string Shorten(string text, int max)
        {
            if (text == null) return "";
            if (text.Length <= max) return text;
            return text.Substring(0, max - 1) + "\u2026";
        }
    }

    public static class Report
    {
        public static string ToJson(Engine engine, int keepHours, ScanResult scan, CleanResult clean)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("{\n");
            sb.Append("  \"root\": ").Append(Str(engine.Root)).Append(",\n");
            sb.Append("  \"keepHours\": ").Append(keepHours).Append(",\n");
            sb.Append("  \"totalBytes\": ").Append(scan.TotalBytes()).Append(",\n");
            sb.Append("  \"deletableBytes\": ").Append(scan.Bytes(Verdict.Delete)).Append(",\n");
            if (clean != null)
            {
                sb.Append("  \"freedBytes\": ").Append(clean.BytesFreed).Append(",\n");
                sb.Append("  \"removed\": ").Append(clean.Removed).Append(",\n");
                sb.Append("  \"locked\": [");
                for (int i = 0; i < clean.Locked.Count; i++)
                {
                    if (i > 0) sb.Append(", ");
                    sb.Append(Str(clean.Locked[i]));
                }
                sb.Append("],\n");
            }
            sb.Append("  \"items\": [\n");
            for (int i = 0; i < scan.Items.Count; i++)
            {
                Item it = scan.Items[i];
                sb.Append("    {\"name\": ").Append(Str(it.Name));
                sb.Append(", \"category\": ").Append(Str(it.Category.ToString()));
                sb.Append(", \"verdict\": ").Append(Str(it.Verdict.ToString()));
                sb.Append(", \"bytes\": ").Append(it.Bytes);
                sb.Append(", \"files\": ").Append(it.Files);
                sb.Append(", \"newest\": ").Append(Str(it.Newest.ToString("o", CultureInfo.InvariantCulture)));
                sb.Append(i < scan.Items.Count - 1 ? "},\n" : "}\n");
            }
            sb.Append("  ]\n}\n");
            return sb.ToString();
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
