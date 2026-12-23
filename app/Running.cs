using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Management;

namespace TempSweep
{
    /// <summary>A snapshot of the running programs, used to tell who is using a folder.</summary>
    public sealed class Running
    {
        sealed class Proc
        {
            public string Name;
            public string Label;
            public string Text;     // exe path and command line, lower case, single backslashes
        }

        readonly List<Proc> procs = new List<Proc>();

        public static Running Snapshot()
        {
            Running running = new Running();
            int self = Process.GetCurrentProcess().Id;
            try
            {
                using (ManagementObjectSearcher search = new ManagementObjectSearcher(
                    "SELECT ProcessId, Name, ExecutablePath, CommandLine FROM Win32_Process"))
                using (ManagementObjectCollection found = search.Get())
                    foreach (ManagementBaseObject o in found)
                    {
                        int id = Convert.ToInt32(o["ProcessId"]);
                        if (id != self)
                            running.Add(id, o["Name"] as string, (o["ExecutablePath"] as string) + "\" " + (o["CommandLine"] as string));
                        o.Dispose();
                    }
            }
            catch
            {
                // Without WMI the names are still known. The rename before a delete catches the rest.
                running.procs.Clear();
                foreach (Process p in Process.GetProcesses())
                    using (p)
                        if (p.Id != self) running.Add(p.Id, p.ProcessName + ".exe", "");
            }
            return running;
        }

        void Add(int id, string name, string text)
        {
            Proc p = new Proc();
            p.Name = (name ?? "").ToLowerInvariant();
            p.Label = (name ?? "a program") + " (process " + id + ")";
            p.Text = Normal(text);
            procs.Add(p);
        }

        // Command lines spell the same path as C:/x, C:\x and, inside JSON, C:\\x.
        static string Normal(string path)
        {
            string s = path.ToLowerInvariant().Replace('/', '\\');
            while (s.IndexOf("\\\\", StringComparison.Ordinal) >= 0) s = s.Replace("\\\\", "\\");
            return s;
        }

        /// <summary>
        /// Maps each name directly below the folder to a program that mentions it in its exe path
        /// or command line. Keys are lower case.
        /// </summary>
        public Dictionary<string, string> UsersUnder(string folder)
        {
            Dictionary<string, string> users = new Dictionary<string, string>(StringComparer.Ordinal);
            string prefix = Normal(folder).TrimEnd('\\') + "\\";
            foreach (Proc p in procs)
            {
                int at = p.Text.IndexOf(prefix, StringComparison.Ordinal);
                while (at >= 0)
                {
                    int start = at + prefix.Length;
                    int end = p.Text.IndexOfAny(new char[] { '\\', '"' }, start);
                    string name = end < 0 ? p.Text.Substring(start) : p.Text.Substring(start, end - start);
                    if (name.Length > 0)
                    {
                        users[name] = p.Label;
                        // An unquoted path ends at the next separator; a quoted one may contain it.
                        int cut = name.IndexOfAny(new char[] { ' ', ',', ';', '\'' });
                        if (cut > 0) users[name.Substring(0, cut)] = p.Label;
                    }
                    at = p.Text.IndexOf(prefix, start, StringComparison.Ordinal);
                }
            }
            return users;
        }

        /// <summary>A program using anything inside the folder, or null.</summary>
        public string UserOf(string folder)
        {
            foreach (string label in UsersUnder(folder).Values) return label;
            return null;
        }

        /// <summary>The first running program with one of these exe names, or null.</summary>
        public string FirstNamed(string[] exeNames)
        {
            foreach (Proc p in procs)
                foreach (string name in exeNames)
                    if (p.Name == name) return p.Label;
            return null;
        }
    }
}
