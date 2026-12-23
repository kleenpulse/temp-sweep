using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace TempSweep
{
    /// <summary>
    /// What the app remembers between runs: rows the user ticked or unticked, when a row was last
    /// cleaned, how big a folder was the last time it was measured, and how the window looked.
    /// Plain text, one fact a line.
    /// </summary>
    public sealed class Memory
    {
        public struct Fact
        {
            public DateTime Utc;
            public long Bytes;
        }

        readonly string file;
        readonly Dictionary<string, bool> ticks = new Dictionary<string, bool>();
        readonly Dictionary<string, string> look = new Dictionary<string, string>();
        readonly Dictionary<string, Fact> cleaned = new Dictionary<string, Fact>();
        readonly Dictionary<string, Fact> seen = new Dictionary<string, Fact>(StringComparer.OrdinalIgnoreCase);

        /// <summary>A null file keeps everything in memory only.</summary>
        public Memory(string file)
        {
            this.file = file;
            try
            {
                if (file == null || !File.Exists(file)) return;
                foreach (string line in File.ReadAllLines(file))
                {
                    string[] p = line.Split('\t');
                    if (p.Length == 3 && p[0] == "tick") ticks[p[1]] = p[2] == "1";
                    if (p.Length == 3 && p[0] == "look") look[p[1]] = p[2];
                    if (p.Length != 4) continue;
                    Fact fact = new Fact();
                    if (!long.TryParse(p[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out fact.Bytes)) continue;
                    if (!DateTime.TryParse(p[2], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out fact.Utc)) continue;
                    if (p[0] == "cleaned") cleaned[p[1]] = fact;
                    if (p[0] == "seen") seen[p[1]] = fact;
                }
            }
            catch { }
        }

        public bool Ticked(Row row)
        {
            bool value;
            return ticks.TryGetValue(row.Id, out value) ? value : row.TickedByDefault;
        }

        // Only a choice that differs from the default is kept, so a better default still reaches the user.
        public void SetTicked(Row row, bool value)
        {
            if (value == row.TickedByDefault) ticks.Remove(row.Id);
            else ticks[row.Id] = value;
        }

        /// <summary>A choice about the window, such as its theme, or null.</summary>
        public string Look(string key)
        {
            string value;
            return look.TryGetValue(key, out value) ? value : null;
        }

        public void SetLook(string key, string value)
        {
            if (value == null) look.Remove(key);
            else look[key] = value;
            Save();
        }

        public void SetCleaned(string id, long bytesLeft) { cleaned[id] = Now(bytesLeft); }

        public Fact? Cleaned(string id)
        {
            Fact fact;
            return cleaned.TryGetValue(id, out fact) ? fact : (Fact?)null;
        }

        public void SetSeen(string path, long bytes) { seen[path] = Now(bytes); }

        public Fact? Seen(string path)
        {
            Fact fact;
            return seen.TryGetValue(path, out fact) ? fact : (Fact?)null;
        }

        static Fact Now(long bytes)
        {
            Fact fact = new Fact();
            fact.Utc = DateTime.UtcNow;
            fact.Bytes = bytes;
            return fact;
        }

        public void Save()
        {
            if (file == null) return;
            StringBuilder sb = new StringBuilder();
            foreach (KeyValuePair<string, bool> t in ticks)
                sb.Append("tick\t").Append(t.Key).Append('\t').Append(t.Value ? "1" : "0").Append("\r\n");
            foreach (KeyValuePair<string, string> l in look)
                sb.Append("look\t").Append(l.Key).Append('\t').Append(l.Value).Append("\r\n");
            Append(sb, "cleaned", cleaned);
            Append(sb, "seen", seen);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllText(file, sb.ToString(), new UTF8Encoding(false));
            }
            catch { }
        }

        static void Append(StringBuilder sb, string kind, Dictionary<string, Fact> facts)
        {
            foreach (KeyValuePair<string, Fact> f in facts)
                sb.Append(kind).Append('\t').Append(f.Key).Append('\t')
                  .Append(f.Value.Utc.ToString("o", CultureInfo.InvariantCulture)).Append('\t')
                  .Append(f.Value.Bytes.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
        }
    }
}
