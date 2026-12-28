using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace TempSweep
{
    public enum Category { ClaudeScratch = 0, ToolCaches = 1, BrowserProfiles = 2, OtherStale = 3 }

    public enum Verdict { Delete = 0, KeptRecent = 1, KeptGitWork = 2, KeptInUse = 3, KeptEditedWork = 4 }

    /// <summary>Live counters shared by every engine of one run. The window reads them on a timer.</summary>
    public sealed class Progress
    {
        public volatile string Current = "";
        public volatile int Phase;            // 0 idle, 1 looking, 2 deleting
        public volatile bool CancelRequested;
        public int Done;
        public int Total;
        public long BytesDone;
        public long PlannedBytes;

        public void Start(int phase)
        {
            Interlocked.Exchange(ref Done, 0);
            Interlocked.Exchange(ref Total, 0);
            Interlocked.Exchange(ref BytesDone, 0);
            Interlocked.Exchange(ref PlannedBytes, 0);
            Current = "";
            Phase = phase;
        }
    }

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
        public string Reason = "";       // who uses it, or which file was edited
        public bool Approved;            // edited work the user ticked on purpose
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

        /// <summary>Folders with edited source files. Only called when the user ticked that row.</summary>
        public List<Item> ApproveEditedWork()
        {
            List<Item> list = new List<Item>();
            foreach (Item it in Items)
            {
                if (it.Verdict != Verdict.KeptEditedWork) continue;
                it.Approved = true;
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
    /// Scans a folder and deletes what is stale. It never follows a junction or symlink
    /// and never touches a path outside its root. In a temp folder it keeps anything
    /// touched inside the keep window, used by a running program, holding git commits
    /// that exist on no remote, or holding source files somebody edited there.
    /// </summary>
    public sealed class Engine
    {
        // A cache on the always-delete list is still left alone when something wrote to it this recently.
        public const int InUseMinutes = 10;
        const int GitSearchDepth = 6;

        // A file saved this long after it was created was edited in place, not just copied or unpacked.
        const int EditedAfterMinutes = 5;

        // Suffix of a folder that was moved out of the way and is being deleted.
        public const string AsideSuffix = ".sweeping";

        const int DeleteThreads = 4;

        static readonly HashSet<string> SourceExtensions = new HashSet<string>(
            (".ts .tsx .js .jsx .mjs .cjs .py .cs .go .rs .java .kt .swift .c .h .cc .cpp .hpp .css .scss " +
             ".html .vue .svelte .sql .sh .ps1 .md .mdx .ipynb .patch .diff").Split(' '),
            StringComparer.OrdinalIgnoreCase);

        // Tools write in these folders, people do not.
        static readonly HashSet<string> GeneratedFolders = new HashSet<string>(
            new string[] { "node_modules", ".git", ".next", ".turbo", ".cache", "dist", "build", "out", "target",
                           "coverage", ".venv", "venv", "site-packages", "__pycache__", "vendor" },
            StringComparer.OrdinalIgnoreCase);

        static readonly Regex ForcedCaches = new Regex(
            @"^(cursor-sandbox-cache|node-compile-cache|jest|jest_[0-9a-z]+|pytest-of-.+)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        static readonly Regex ToolCacheNames = new Regex(
            @"^(bunx-|bun-|uv-|pip-|npm-|yarn-|pnpm-|v8-compile-cache|go-build|gocache|vscode-|pyright-|shadcn-|gkinstall|node-gyp)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // Bun puts this folder on the PATH of every script it runs, so it is in use without looking like it.
        static readonly Regex NeverStale = new Regex(@"^bun-node-", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        static readonly Regex BrowserNames = new Regex(
            @"^(playwright|puppeteer|HeadlessChrome|HeadlessEdge|scoped_dir|cdp-|chrome_|chromium_|edge_|msedge)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        readonly string root;
        readonly string longRoot;

        readonly Progress progress;
        readonly bool measureOnly;
        bool onDisk;        // count what sparse and compressed files take, not the length they claim
        HashSet<string> skip;   // folders measured on their own, or null

        // Test hook: pins the clock so age rules can be checked without waiting.
        public DateTime? FixedNowUtc;

        public Engine(string rootPath) : this(rootPath, new Progress()) { }

        public Engine(string rootPath, Progress progress)
        {
            this.progress = progress;
            if (string.IsNullOrWhiteSpace(rootPath)) throw new ArgumentException("No folder given.");
            string full = Path.GetFullPath(rootPath).TrimEnd('\\');
            if (full.StartsWith("\\\\", StringComparison.Ordinal))
                throw new ArgumentException("Network paths are not supported: " + full);
            if (full.Split('\\').Length < 3)
                throw new ArgumentException("Refusing to clean '" + full + "': too close to the drive root.");
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\');
            if (string.Equals(full, profile, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Refusing to clean the user profile folder.");
            if (full.StartsWith(profile + "\\.claude", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Refusing to clean Claude's own folder: " + full);
            if (!Directory.Exists(full))
                throw new ArgumentException("Folder not found: " + full);
            root = full;
            longRoot = "\\\\?\\" + full + "\\";
        }

        // Measures a folder this app must never clean. Every delete goes through Guard, which refuses here.
        Engine(string folder, Progress progress, bool measureOnly)
        {
            this.progress = progress;
            this.measureOnly = measureOnly;
            root = Path.GetFullPath(folder).TrimEnd('\\');
            longRoot = "\\\\?\\" + root + "\\";
        }

        public static Item MeasureOnly(string folder, Progress progress)
        {
            return new Engine(folder, progress, true).MeasureContents(null);
        }

        /// <summary>
        /// The space a folder takes, which a disk image of 10 GB that holds 2 GB fills only partly.
        /// Folders named in apart are left out: they belong to somebody else, who measures them.
        /// </summary>
        public static long MeasureOnDisk(string folder, IEnumerable<string> apart, Progress progress)
        {
            Engine engine = new Engine(folder, progress, true);
            engine.onDisk = true;
            engine.skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in apart) engine.skip.Add("\\\\?\\" + path);
            return engine.MeasureContents(null).Bytes;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetCompressedFileSizeW(string file, out uint high);

        long SizeOf(FileInfo file)
        {
            if (!onDisk || (file.Attributes & (FileAttributes.SparseFile | FileAttributes.Compressed)) == 0) return file.Length;
            uint high, low = GetCompressedFileSizeW(file.FullName, out high);
            if (low == uint.MaxValue && Marshal.GetLastWin32Error() != 0) return file.Length;
            return (long)high << 32 | low;
        }

        public string Root { get { return root; } }

        DateTime Now { get { return FixedNowUtc.HasValue ? FixedNowUtc.Value : DateTime.UtcNow; } }

        // ---------------------------------------------------------------- scan

        public ScanResult Scan(int keepHours, Running running)
        {
            Dictionary<string, string> users = running.UsersUnder(root);
            Dictionary<string, string> scratchUsers = running.UsersUnder(root + "\\claude\\s");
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
                if (NeverStale.IsMatch(e.Name)) continue;
                pending.Add(MakeItem(e, Classify(e.Name)));
            }

            Interlocked.Add(ref progress.Total, pending.Count);
            foreach (Item it in pending)
            {
                if (progress.CancelRequested) break;
                progress.Current = it.Name;
                List<string> gitDirs = new List<string>();
                string edited;
                Measure(it, gitDirs, out edited);

                string user;
                Dictionary<string, string> who = it.Category == Category.ClaudeScratch ? scratchUsers : users;
                who.TryGetValue(Path.GetFileName(it.Name).ToLowerInvariant(), out user);

                it.Verdict = Decide(it, gitDirs, keepHours, user, edited);
                if (it.Verdict == Verdict.KeptInUse) it.Reason = user;
                if (it.Verdict == Verdict.KeptEditedWork) it.Reason = edited;
                result.Items.Add(it);
                Interlocked.Increment(ref progress.Done);
            }
            result.TakenUtc = DateTime.UtcNow;
            return result;
        }

        /// <summary>Size, file count and newest write of everything in the root except the names in keep.</summary>
        public Item MeasureContents(Regex keep)
        {
            Item sum = new Item();
            sum.FullPath = root;
            sum.IsDirectory = true;
            foreach (FileSystemInfo e in SafeList(new DirectoryInfo(longRoot)))
            {
                if (progress.CancelRequested) break;
                if (keep != null && keep.IsMatch(e.Name) || skip != null && skip.Contains(e.FullName)) continue;
                Item child = MakeItem(e, Category.ToolCaches);
                string edited;
                Measure(child, new List<string>(), out edited);
                sum.Bytes += child.Bytes;
                sum.Files += child.Files;
                sum.Newest = Later(sum.Newest, child.Newest);
            }
            return sum;
        }

        public List<string> TopNames()
        {
            List<string> names = new List<string>();
            foreach (FileSystemInfo e in SafeList(new DirectoryInfo(longRoot))) names.Add(e.Name);
            return names;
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

        Verdict Decide(Item it, List<string> gitDirs, int keepHours, string user, string edited)
        {
            DateTime now = Now;
            bool forced = it.Category == Category.ToolCaches && ForcedCaches.IsMatch(it.Name);
            if (forced)
                return it.Newest > now.AddMinutes(-InUseMinutes) ? Verdict.KeptRecent : Verdict.Delete;
            if (user != null) return Verdict.KeptInUse;
            if (keepHours > 0 && it.Newest > now.AddHours(-keepHours)) return Verdict.KeptRecent;
            foreach (string gitDir in gitDirs)
                if (HasLocalGitWork(gitDir)) return Verdict.KeptGitWork;
            if (it.Category == Category.OtherStale && edited != null) return Verdict.KeptEditedWork;
            return Verdict.Delete;
        }

        struct Frame
        {
            public DirectoryInfo Dir;
            public int Depth;
            public bool UnderNodeModules;
            public bool Generated;
        }

        // A patch is somebody's work however old it is. Other source files count once they were edited in place.
        static bool LooksEdited(FileInfo fi)
        {
            string ext = fi.Extension;
            if (!SourceExtensions.Contains(ext)) return false;
            if (string.Equals(ext, ".patch", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(ext, ".diff", StringComparison.OrdinalIgnoreCase)) return true;
            return fi.LastWriteTimeUtc > fi.CreationTimeUtc.AddMinutes(EditedAfterMinutes);
        }

        void Measure(Item item, List<string> gitDirs, out string edited)
        {
            edited = null;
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
                    if (!IsLink(fi)) bytes = SizeOf(fi);
                    files = 1;
                    if (LooksEdited(fi)) edited = fi.Name;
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
                        if (progress.CancelRequested) break;
                        Frame f = stack.Pop();
                        foreach (FileSystemInfo e in SafeList(f.Dir))
                        {
                            bool isDir, isLink;
                            try { isDir = IsDir(e); isLink = IsLink(e); } catch { continue; }
                            if (skip != null && skip.Contains(e.FullName)) continue;
                            if (isDir && !isLink)
                            {
                                if (!f.UnderNodeModules && f.Depth <= GitSearchDepth && e.Name == ".git")
                                    gitDirs.Add(e.FullName);
                                Frame next = new Frame();
                                next.Dir = (DirectoryInfo)e;
                                next.Depth = f.Depth + 1;
                                next.UnderNodeModules = f.UnderNodeModules ||
                                    string.Equals(e.Name, "node_modules", StringComparison.OrdinalIgnoreCase);
                                next.Generated = f.Generated || GeneratedFolders.Contains(e.Name);
                                stack.Push(next);
                            }
                            else if (!isDir)
                            {
                                try
                                {
                                    FileInfo fi = (FileInfo)e;
                                    if (!isLink) bytes += SizeOf(fi);
                                    files++;
                                    newest = Later(Later(newest, fi.LastWriteTimeUtc), fi.CreationTimeUtc);
                                    if (edited == null && !f.Generated && LooksEdited(fi))
                                        edited = fi.FullName.Substring(longPath.Length + 1);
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
        /// Uncommitted edits are caught by the edited-files rule instead.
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

        public static long Planned(IList<Item> items)
        {
            long planned = 0;
            foreach (Item it in items) planned += it.Bytes;
            return planned;
        }

        /// <summary>
        /// Deletes scanned items. A folder is renamed first: Windows refuses that while any
        /// program has something inside it open, so a folder in use stays whole instead of
        /// being half deleted. Known caches skip this step and only lose what is not in use.
        /// </summary>
        public CleanResult Clean(IList<Item> items)
        {
            CleanResult result = new CleanResult();
            long before = Interlocked.Read(ref progress.BytesDone);
            foreach (Item it in items)
            {
                if (it.Verdict != Verdict.Delete && !(it.Verdict == Verdict.KeptEditedWork && it.Approved)) continue;
                if (progress.CancelRequested) break;
                progress.Current = it.Name;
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
                            else if (it.Category == Category.ToolCaches && ForcedCaches.IsMatch(it.Name)) DeleteDirectory(di);
                            else
                            {
                                string aside = longPath.EndsWith(AsideSuffix, StringComparison.OrdinalIgnoreCase)
                                    ? longPath : longPath + AsideSuffix;
                                if (aside == longPath || TryMove(longPath, aside))
                                {
                                    longPath = aside;
                                    DeleteDirectory(new DirectoryInfo(aside));
                                }
                            }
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
                else if (!progress.CancelRequested) result.Locked.Add(it.Name);
                Interlocked.Increment(ref progress.Done);
            }
            result.BytesFreed = Interlocked.Read(ref progress.BytesDone) - before;
            result.Cancelled = progress.CancelRequested;
            return result;
        }

        /// <summary>Renames a folder. False when a program has something in it open.</summary>
        public static bool TryMove(string from, string to)
        {
            // Virus scanners and the search indexer hold files for a moment, so try more than once.
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    Directory.Move(from, to);
                    return true;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                Thread.Sleep(80);
            }
            return false;
        }

        /// <summary>Empties the root. The root folder itself and the names in keep stay.</summary>
        public void CleanContents(Regex keep)
        {
            List<FileSystemInfo> children = new List<FileSystemInfo>();
            foreach (FileSystemInfo e in SafeList(new DirectoryInfo(longRoot)))
                if (keep == null || !keep.IsMatch(e.Name)) children.Add(e);

            ParallelOptions options = new ParallelOptions();
            options.MaxDegreeOfParallelism = DeleteThreads;
            Parallel.ForEach(children, options, delegate(FileSystemInfo e)
            {
                if (progress.CancelRequested) return;
                progress.Current = e.Name;
                try
                {
                    if (!IsDir(e)) DeleteFile((FileInfo)e);
                    else if (IsLink(e)) { Guard(e.FullName); e.Delete(); }
                    else DeleteDirectory((DirectoryInfo)e);
                }
                catch { }
            });
        }

        void Guard(string longPath)
        {
            if (measureOnly || longPath == null ||
                longPath.Length <= longRoot.Length ||
                !longPath.StartsWith(longRoot, StringComparison.OrdinalIgnoreCase) ||
                longPath.IndexOf("\\..", StringComparison.Ordinal) >= 0)
                throw new InvalidOperationException("Refusing to delete outside " + root + ": " + longPath);
        }

        void DeleteDirectory(DirectoryInfo dir)
        {
            Guard(dir.FullName);
            foreach (FileSystemInfo e in SafeList(dir))
            {
                if (progress.CancelRequested) return;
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
            Interlocked.Add(ref progress.BytesDone, length);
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
}
