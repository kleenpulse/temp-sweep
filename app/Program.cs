using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Windows.Forms;

// Targeting 4.8 switches on modern path handling, which the \\?\ long paths in Engine need.
[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]
[assembly: AssemblyTitle("TempSweep")]
[assembly: AssemblyProduct("TempSweep")]
[assembly: AssemblyDescription("One-click cleanup of stale files in the Windows Temp folder")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace TempSweep
{
    static class Program
    {
        [DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();

        /// <summary>
        /// No arguments: opens the window on the user's Temp folder.
        /// --scan or --clean runs without a window and writes a JSON report (used by the tests):
        ///   --root DIR  --keep-hours N  --report FILE  --now ISO-TIME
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

            string root = Path.GetTempPath();
            string report = null;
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
            Engine engine;
            try
            {
                engine = new Engine(root);
                engine.FixedNowUtc = now;
            }
            catch (Exception ex)
            {
                return Fail(headless, report, ex.Message);
            }

            if (headless)
            {
                try
                {
                    ScanResult scan = engine.Scan(keepHours);
                    CleanResult result = clean ? engine.Clean(scan.Deletable(null)) : null;
                    WriteReport(report, Report.ToJson(engine, keepHours, scan, result));
                    return 0;
                }
                catch (Exception ex)
                {
                    return Fail(true, report, ex.Message);
                }
            }

            SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm(engine, keepHours));
            return 0;
        }

        static int Fail(bool headless, string report, string message)
        {
            if (headless) WriteReport(report, "{\"error\": " + Report.Str(message) + "}\n");
            else MessageBox.Show(message, "TempSweep", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }

        static void WriteReport(string file, string json)
        {
            if (string.IsNullOrEmpty(file)) return;
            try { File.WriteAllText(file, json, new UTF8Encoding(false)); }
            catch { }
        }
    }
}
