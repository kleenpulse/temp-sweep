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
        /// No arguments: opens the window on this PC.
        /// --scan or --clean runs without a window and writes a JSON report (used by the tests):
        ///   --root DIR  --keep-hours N  --report FILE  --now ISO-TIME
        ///   --all         also look at the caches outside Temp
        ///   --home DIR    the same, inside a throwaway home folder instead of the real one
        ///   --only ID,ID  clean exactly these rows instead of the ones ticked by default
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
            bool all = false;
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
                    else if (a == "--report") report = args[++i];
                    else if (a == "--keep-hours") keepHours = int.Parse(args[++i], CultureInfo.InvariantCulture);
                    else if (a == "--now")
                        now = DateTime.Parse(args[++i], CultureInfo.InvariantCulture,
                            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
                    else throw new ArgumentException("Unknown argument: " + a);
                }
                if (keepHours < 0) throw new ArgumentException("--keep-hours cannot be negative.");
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
                string memory = headless || home != null ? null
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TempSweep\\memory.txt");
                brain = new Brain(root, places, new Memory(memory), now);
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
                    WriteReport(report, Report.ToJson(brain, picture, result));
                    return 0;
                }
                catch (Exception ex)
                {
                    return Fail(true, report, ex.GetBaseException().Message);
                }
            }

            brain.AllowWindowsSettings = true;
            OpenWindow(brain, keepHours);
            return 0;
        }

        // Kept out of Main, so a run without a window never loads the window's libraries.
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void OpenWindow(Brain brain, int keepHours)
        {
            Application app = new Application();
            Look.Load(app, brain.Memory.Look("theme"));
            app.Run(new MainWindow(brain, keepHours));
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
