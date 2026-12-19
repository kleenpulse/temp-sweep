using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TempSweep
{
    public sealed class MainForm : Form
    {
        static readonly string[] CategoryNames =
        {
            "Claude session scratch folders",
            "Tool caches (Cursor, Node, Jest, pytest, bunx)",
            "Browser automation profiles",
            "Other stale temp files",
        };

        static readonly int[] KeepChoices = { 1, 6, 24, 72, 168 };
        static readonly string[] KeepLabels = { "1 hour", "6 hours", "24 hours", "3 days", "7 days" };

        // A scan older than this is repeated before deleting, so nothing that woke up since is removed.
        const double StaleScanMinutes = 2;

        readonly Engine engine;
        readonly Label statsLabel;
        readonly Label keptLabel;
        readonly Label statusLabel;
        readonly ListView list;
        readonly ComboBox keepBox;
        readonly Button rescanButton;
        readonly Button cleanButton;
        readonly ProgressBar bar;
        readonly TextBox log;
        readonly Timer timer;

        ScanResult scan;
        bool busy;
        bool cleaning;
        bool filling;

        public MainForm(Engine engine, int keepHours)
        {
            this.engine = engine;

            Text = "TempSweep";
            Font = new Font("Segoe UI", 9F);
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(600, 566);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = SystemColors.Window;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
            catch { }

            Label title = new Label();
            title.Text = "TempSweep";
            title.Font = new Font("Segoe UI Semibold", 15F);
            title.AutoSize = true;
            title.Location = new Point(16, 12);

            Label pathLabel = new Label();
            pathLabel.Text = engine.Root;
            pathLabel.ForeColor = SystemColors.GrayText;
            pathLabel.AutoEllipsis = true;
            pathLabel.Location = new Point(20, 46);
            pathLabel.Size = new Size(560, 18);

            statsLabel = new Label();
            statsLabel.Font = new Font("Segoe UI", 10F);
            statsLabel.Location = new Point(20, 70);
            statsLabel.Size = new Size(560, 22);
            statsLabel.Text = "Scanning\u2026";

            list = new ListView();
            list.View = View.Details;
            list.CheckBoxes = true;
            list.FullRowSelect = true;
            list.MultiSelect = false;
            list.HeaderStyle = ColumnHeaderStyle.Nonclickable;
            list.BorderStyle = BorderStyle.FixedSingle;
            list.Location = new Point(20, 100);
            list.Size = new Size(560, 116);
            list.Columns.Add("Clean", 338, HorizontalAlignment.Left);
            list.Columns.Add("Items", 100, HorizontalAlignment.Right);
            list.Columns.Add("Size", 120, HorizontalAlignment.Right);
            filling = true;
            foreach (string name in CategoryNames)
            {
                ListViewItem row = new ListViewItem(new string[] { name, "", "" });
                row.Checked = true;
                list.Items.Add(row);
            }
            filling = false;
            list.ItemChecked += delegate { if (!filling) UpdateCleanButton(); };

            keptLabel = new Label();
            keptLabel.ForeColor = SystemColors.GrayText;
            keptLabel.Location = new Point(20, 222);
            keptLabel.Size = new Size(560, 36);

            Label keepLabel = new Label();
            keepLabel.Text = "Keep anything touched in the last";
            keepLabel.AutoSize = true;
            keepLabel.Location = new Point(20, 270);

            keepBox = new ComboBox();
            keepBox.DropDownStyle = ComboBoxStyle.DropDownList;
            keepBox.Location = new Point(216, 266);
            keepBox.Size = new Size(100, 24);
            keepBox.Items.AddRange(KeepLabels);
            int selected = Array.IndexOf(KeepChoices, keepHours);
            keepBox.SelectedIndex = selected >= 0 ? selected : 2;
            keepBox.SelectedIndexChanged += delegate { StartScan(null); };

            rescanButton = new Button();
            rescanButton.Text = "Rescan";
            rescanButton.Location = new Point(480, 264);
            rescanButton.Size = new Size(100, 28);
            rescanButton.Click += delegate { StartScan(null); };

            cleanButton = new Button();
            cleanButton.Text = "Scanning\u2026";
            cleanButton.Font = new Font("Segoe UI Semibold", 11F);
            cleanButton.Location = new Point(20, 304);
            cleanButton.Size = new Size(560, 46);
            cleanButton.Enabled = false;
            cleanButton.Click += OnCleanClick;

            bar = new ProgressBar();
            bar.Location = new Point(20, 360);
            bar.Size = new Size(560, 10);
            bar.Maximum = 1000;

            statusLabel = new Label();
            statusLabel.AutoEllipsis = true;
            statusLabel.Location = new Point(20, 376);
            statusLabel.Size = new Size(560, 18);

            log = new TextBox();
            log.Multiline = true;
            log.ReadOnly = true;
            log.ScrollBars = ScrollBars.Vertical;
            log.BackColor = SystemColors.Window;
            log.BorderStyle = BorderStyle.FixedSingle;
            log.Font = new Font("Consolas", 9F);    // fixed width keeps the size column aligned
            log.Location = new Point(20, 400);
            log.Size = new Size(560, 150);
            log.TabStop = false;

            Controls.AddRange(new Control[]
            {
                title, pathLabel, statsLabel, list, keptLabel, keepLabel, keepBox,
                rescanButton, cleanButton, bar, statusLabel, log,
            });
            AcceptButton = cleanButton;

            timer = new Timer();
            timer.Interval = 150;
            timer.Tick += OnTick;
            timer.Start();
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            // ListView columns are not covered by form auto-scaling.
            float factor = CurrentAutoScaleDimensions.Width / 96F;
            if (factor > 1.01F)
                foreach (ColumnHeader column in list.Columns)
                    column.Width = (int)(column.Width * factor);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            StartScan(null);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            engine.CancelRequested = true;
            timer.Stop();
            base.OnFormClosing(e);
        }

        int KeepHours { get { return KeepChoices[keepBox.SelectedIndex]; } }

        long FreeBytes()
        {
            try { return new DriveInfo(Path.GetPathRoot(engine.Root)).AvailableFreeSpace; }
            catch { return 0; }
        }

        void SetBusy(bool isBusy, bool isCleaning)
        {
            busy = isBusy;
            cleaning = isBusy && isCleaning;
            keepBox.Enabled = !isBusy;
            rescanButton.Enabled = !isBusy;
            list.Enabled = !isBusy;
            if (isBusy)
            {
                cleanButton.Enabled = isCleaning;
                cleanButton.Text = isCleaning ? "Stop" : "Scanning\u2026";
            }
            else
            {
                bar.Value = 0;
                statusLabel.Text = "";
            }
        }

        async void StartScan(string headline)
        {
            if (busy) return;
            engine.CancelRequested = false;
            SetBusy(true, false);
            int hours = KeepHours;
            ScanResult result = null;
            string error = null;
            try { result = await Task.Run(() => engine.Scan(hours)); }
            catch (Exception ex) { error = ex.Message; }
            if (IsDisposed) return;

            SetBusy(false, false);
            if (result == null)
            {
                scan = null;
                statsLabel.Text = "Scan failed";
                log.Text = error ?? "Unknown error";
                UpdateCleanButton();
                return;
            }
            scan = result;
            ShowScan(headline);
        }

        void ShowScan(string headline)
        {
            int hours = KeepHours;
            int[] counts = new int[CategoryNames.Length];
            long[] bytes = new long[CategoryNames.Length];
            foreach (Item it in scan.Items)
            {
                if (it.Verdict != Verdict.Delete) continue;
                counts[(int)it.Category]++;
                bytes[(int)it.Category] += it.Bytes;
            }
            filling = true;
            for (int i = 0; i < CategoryNames.Length; i++)
            {
                list.Items[i].SubItems[1].Text = counts[i].ToString();
                list.Items[i].SubItems[2].Text = Format.Size(bytes[i]);
            }
            filling = false;

            string drive = Path.GetPathRoot(engine.Root).TrimEnd('\\');
            statsLabel.Text = drive + " has " + Format.Size(FreeBytes()) + " free   \u2022   Temp holds " +
                              Format.Size(scan.TotalBytes());

            StringBuilder kept = new StringBuilder();
            kept.Append("Kept: ").Append(scan.Count(Verdict.KeptRecent)).Append(" items touched in the last ")
                .Append(KeepLabels[keepBox.SelectedIndex]).Append(" (")
                .Append(Format.Size(scan.Bytes(Verdict.KeptRecent))).Append(")");
            int gitKept = scan.Count(Verdict.KeptGitWork);
            if (gitKept > 0)
                kept.Append(", and ").Append(gitKept).Append(" holding git commits that are on no remote (")
                    .Append(Format.Size(scan.Bytes(Verdict.KeptGitWork))).Append(")");
            kept.Append(".");
            keptLabel.Text = kept.ToString();

            StringBuilder text = new StringBuilder();
            if (!string.IsNullOrEmpty(headline)) text.AppendLine(headline).AppendLine();

            List<Item> deletable = scan.Deletable(null);
            deletable.Sort(delegate(Item a, Item b) { return b.Bytes.CompareTo(a.Bytes); });
            if (deletable.Count == 0)
            {
                text.AppendLine(string.IsNullOrEmpty(headline) ? "Nothing stale was found." : "Nothing stale is left.");
            }
            else
            {
                text.AppendLine("Largest items that will be removed:");
                for (int i = 0; i < deletable.Count && i < 12; i++)
                    text.AppendLine("  " + Format.Size(deletable[i].Bytes).PadLeft(10) + "   " + deletable[i].Name);
                if (deletable.Count > 12)
                    text.AppendLine("  \u2026 and " + (deletable.Count - 12) + " more");
            }
            if (gitKept > 0)
            {
                text.AppendLine();
                text.AppendLine("Kept because they hold git commits that are on no remote:");
                foreach (Item it in scan.Items)
                    if (it.Verdict == Verdict.KeptGitWork)
                        text.AppendLine("  " + Format.Size(it.Bytes).PadLeft(10) + "   " + it.Name);
            }
            log.Text = text.ToString();
            log.SelectionStart = 0;
            log.SelectionLength = 0;
            if (!string.IsNullOrEmpty(headline)) statusLabel.Text = headline;

            UpdateCleanButton();
        }

        bool[] WantedCategories()
        {
            bool[] wanted = new bool[CategoryNames.Length];
            for (int i = 0; i < wanted.Length; i++) wanted[i] = list.Items[i].Checked;
            return wanted;
        }

        void UpdateCleanButton()
        {
            if (busy) return;
            long total = 0;
            int count = 0;
            if (scan != null)
            {
                foreach (Item it in scan.Deletable(WantedCategories()))
                {
                    total += it.Bytes;
                    count++;
                }
            }
            cleanButton.Enabled = count > 0;
            if (count == 0) cleanButton.Text = "Nothing to clean";
            else if (total == 0) cleanButton.Text = "Clean " + count + " empty " + (count == 1 ? "item" : "items");
            else cleanButton.Text = "Clean " + Format.Size(total);
        }

        async void OnCleanClick(object sender, EventArgs e)
        {
            if (busy)
            {
                if (cleaning)
                {
                    engine.CancelRequested = true;
                    cleanButton.Enabled = false;
                }
                return;
            }
            if (scan == null) return;

            bool[] wanted = WantedCategories();
            int hours = KeepHours;
            ScanResult current = scan;
            bool rescanFirst = (DateTime.UtcNow - current.TakenUtc).TotalMinutes > StaleScanMinutes;
            long freeBefore = FreeBytes();

            engine.CancelRequested = false;
            SetBusy(true, true);
            CleanResult result = null;
            string error = null;
            try
            {
                result = await Task.Run(() =>
                {
                    ScanResult fresh = rescanFirst ? engine.Scan(hours) : current;
                    if (engine.CancelRequested)
                    {
                        CleanResult stopped = new CleanResult();
                        stopped.Cancelled = true;
                        return stopped;
                    }
                    return engine.Clean(fresh.Deletable(wanted));
                });
            }
            catch (Exception ex) { error = ex.Message; }
            if (IsDisposed) return;

            SetBusy(false, false);
            string headline;
            if (result == null)
            {
                headline = "Cleaning failed: " + (error ?? "unknown error");
            }
            else
            {
                long gained = FreeBytes() - freeBefore;
                string drive = Path.GetPathRoot(engine.Root).TrimEnd('\\');
                headline = (result.Cancelled ? "Stopped. " : "") +
                           "Removed " + result.Removed + " items (" + Format.Size(result.BytesFreed) + "). " +
                           drive + " now has " + Format.Size(FreeBytes()) + " free" +
                           (gained > 0 ? ", up " + Format.Size(gained) + "." : ".");
                if (result.Locked.Count > 0)
                    headline += " " + result.Locked.Count + " in use and left in place.";
            }
            StartScan(headline);
        }

        void OnTick(object sender, EventArgs e)
        {
            if (!busy) return;
            int phase = engine.Phase;
            if (phase == 1)
            {
                int total = engine.Total;
                int done = engine.Done;
                bar.Value = total > 0 ? Math.Min(1000, (int)(1000L * done / total)) : 0;
                statusLabel.Text = "Scanning " + done + " of " + total + "   " + Format.Shorten(engine.Current, 60);
            }
            else if (phase == 2)
            {
                long planned = System.Threading.Interlocked.Read(ref engine.PlannedBytes);
                long done = System.Threading.Interlocked.Read(ref engine.BytesDone);
                bar.Value = planned > 0 ? (int)Math.Min(1000L, 1000L * done / planned) : 0;
                statusLabel.Text = (engine.CancelRequested ? "Stopping\u2026 " : "Deleting ") +
                                   Format.Size(done) + " of " + Format.Size(planned) + "   " +
                                   Format.Shorten(engine.Current, 50);
            }
        }
    }
}
