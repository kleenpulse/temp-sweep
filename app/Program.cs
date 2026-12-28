using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using System.Text;
using System.Windows;

// Targeting 4.8 switches on modern path handling, which the \\?\ long paths in Engine need.
[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]
[assembly: AssemblyTitle("TempSweep")]
[assembly: AssemblyProduct("TempSweep")]
[assembly: AssemblyDescription("One-click cleanup of stale temp files and developer caches on Windows")]
[assembly: AssemblyVersion("2.0.0.0")]

namespace TempSweep
{
    static class Program
    {
        /// <summary>
        /// No arguments: opens the window on this PC. --weekly opens it on the Agents page (the weekly task does).
        /// --scan or --clean runs without a window and writes a JSON report (used by the tests):
        ///   --root DIR  --keep-hours N  --report FILE  --now ISO-TIME
        ///   --all         also look at the caches outside Temp
        ///   --home DIR    the same, inside a throwaway home folder instead of the real one
        ///   --only ID,ID  clean exactly these rows instead of the ones ticked by default
        ///   --agents      also measure the coding agents (needs --all or --home)
        ///   --history FILE  compare the agents with the readings in this file, and add this one
        /// </summary>
        [STAThread]
        static int Main(string[] args)
        {
            try
            {
                AppContext.SetSwitch("Switch.System.IO.UseLegacyPathHandling", false);
                AppContext.SetSwitch("Switch.System.IO.BlockLongPaths", false);
            }
            catch { }

            string root = null;
            string home = null;
            string only = null;
            string report = null;
            string history = null;
            bool all = false;
            bool agents = false;
            bool weekly = false;
            int keepHours = 24;
            bool scanOnly = false;
            bool clean = false;
            DateTime? now = null;

            try
            {
                for (int i = 0; i < args.Length; i++)
                {
                    string a = args[i];
                    if (a == "--scan") scanOnly = true;
                    else if (a == "--clean") clean = true;
                    else if (a == "--root") root = args[++i];
                    else if (a == "--home") home = args[++i];
                    else if (a == "--all") all = true;
                    else if (a == "--only") only = args[++i];
                    else if (a == "--agents") agents = true;
                    else if (a == "--history") history = args[++i];
                    else if (a == "--weekly") weekly = true;
                    else if (a == "--report") report = args[++i];
                    else if (a == "--keep-hours") keepHours = int.Parse(args[++i], CultureInfo.InvariantCulture);
                    else if (a == "--now")
                        now = DateTime.Parse(args[++i], CultureInfo.InvariantCulture,
                            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
                    else throw new ArgumentException("Unknown argument: " + a);
                }
                if (keepHours < 0) throw new ArgumentException("--keep-hours cannot be negative.");
                if (agents && !all && home == null) throw new ArgumentException("--agents needs --all or --home.");
            }
            catch (Exception ex)
            {
                return Fail(scanOnly || clean, report, "Bad arguments: " + ex.Message);
            }

            bool headless = scanOnly || clean;
            Brain brain;
            try
            {
                Places places = home != null ? Places.Below(home) : all || !headless && root == null ? Places.ThisPc() : null;
                if (root == null) root = home != null ? places.Local + "\\Temp" : Path.GetTempPath();
                string own = headless || home != null ? null
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TempSweep");
                brain = new Brain(root, places, new Memory(own == null ? null : own + "\\memory.txt"), now);
                brain.AgentHistory = history ?? (own == null ? null : own + "\\agents.txt");
            }
            catch (Exception ex)
            {
                return Fail(headless, report, ex.Message);
            }

            if (headless)
            {
                try
                {
                    Picture picture = brain.Look(keepHours);
                    CleanResult result = null;
                    if (clean)
                    {
                        List<string> ids = new List<string>();
                        if (only != null) ids.AddRange(only.Split(','));
                        else foreach (Row row in picture.Rows) if (row.TickedByDefault) ids.Add(row.Id);
                        result = brain.Clean(picture, ids);
                    }
                    List<Agent> found = agents ? brain.MeasureAgents() : null;
                    // The rest of the report still counts: a clean may have run.
                    string unsaved = found == null || brain.RecordAgents(found) ? null : "Could not read or save the history in " + history;
                    WriteReport(report, Report.ToJson(brain, picture, result, found, unsaved));
                    return unsaved == null ? 0 : 1;
                }
                catch (Exception ex)
                {
                    return Fail(true, report, ex.GetBaseException().Message);
                }
            }

            brain.AllowWindowsSettings = true;
            OpenWindow(brain, keepHours, weekly);
            return 0;
        }

        // Kept out of Main, so a run without a window never loads the window's libraries.
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void OpenWindow(Brain brain, int keepHours, bool weekly)
        {
            Application app = new Application();
            Look.Load(app, brain.Memory.Look("theme"));
            app.Run(new MainWindow(brain, keepHours, weekly));
        }

        static int Fail(bool headless, string report, string message)
        {
            if (headless) WriteReport(report, "{\"error\": " + Report.Str(message) + "}\n");
            else Tell(message);
            return 1;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void Tell(string message)
        {
            MessageBox.Show(message, "TempSweep", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        static void WriteReport(string file, string json)
        {
            if (string.IsNullOrEmpty(file)) return;
            try { File.WriteAllText(file, json, new UTF8Encoding(false)); }
            catch { }
        }
    }
}
