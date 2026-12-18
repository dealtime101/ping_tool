using System.Globalization;
using System.Text;

namespace PingTool
{
    // A list of targets from a spreadsheet (CSV) or a plain text file: one target per line, as
    //   address, name, slow above (ms), loss (%), down after, service
    // where only the address is needed. The address says how it is probed, as in the address box (tcp://, https://, dns://, nothing = ping).
    // The file is untrusted input: every address goes through ProbeTarget, every name and limit through TargetOptions, and a line that is
    // not used is given back with its number and the reason.
    internal static class TargetList
    {
        internal sealed record Result(List<string> Hosts, Dictionary<string, TargetOptions> Options, List<string> Rejected);

        private static readonly HashSet<string> HeaderWords = new(StringComparer.OrdinalIgnoreCase)
            { "address", "adresse", "host", "hote", "hôte", "target", "cible", "url", "ip" };

        public static bool IsListFile(string path) => Path.GetExtension(path).ToLowerInvariant() is ".csv" or ".txt" or ".tsv";

        // A spreadsheet set to French saves a CSV in the Windows code page, not in UTF-8: the accents then come out as U+FFFD, and the file
        // is read again in that code page (1252 for French and English). Not Latin-1: it reads œ, Œ, € and ’ (0x80 to 0x9F in 1252) as
        // invisible control characters.
        public static string ReadText(string path)
        {
            string text = File.ReadAllText(path);
            if (!text.Contains('�')) return text;
            var ansi = CodePagesEncodingProvider.Instance.GetEncoding(System.Globalization.CultureInfo.CurrentCulture.TextInfo.ANSICodePage) ?? Encoding.Latin1;
            return File.ReadAllText(path, ansi);
        }

        public static Result Parse(string text)
        {
            var result = new Result(new List<string>(), new Dictionary<string, TargetOptions>(TargetKey.Comparer), new List<string>());
            char separator = SeparatorOf(text.TrimStart((char)0xFEFF));
            bool first = true;

            foreach (var (fields, line, problem) in PingLogReader.Rows(text.TrimStart((char)0xFEFF), separator))
            {
                var f = fields.Select(x => x.Trim()).ToList();
                if (f[0].StartsWith('#') || f.All(x => x.Length == 0)) continue;   // a comment, a blank line
                bool header = first && HeaderWords.Contains(f[0]);
                first = false;
                if (header) continue;

                void Reject(string why) => result.Rejected.Add(Loc.T("tl.line", line, TextCut.Units(f[0], 40), why));
                if (problem is not null) { Reject(Loc.T("tl.quote")); continue; }

                // dns://name#server=1.1.1.1,8.8.8.8 written without quotes: the second server is not the name of the target.
                while (separator == ',' && f.Count > 1 && f[0].Contains("#server=", StringComparison.OrdinalIgnoreCase) && System.Net.IPAddress.TryParse(f[1], out _))
                {
                    f[0] += "," + f[1];
                    f.RemoveAt(1);
                }

                string At(int i) => i < f.Count ? f[i] : "";
                if (!ProbeTarget.TryPair(f[0], out string[]? hosts, out _))
                {
                    if (!ProbeTarget.TryParse(f[0], out _, out string error)) { Reject(error); continue; }
                    hosts = new[] { f[0] };
                }

                if (!Number(At(2), out int? slow) || !Number(At(3).TrimEnd('%', ' ', ' '), out int? loss) || !Number(At(4), out int? down))
                {
                    Reject(Loc.T("tl.number"));
                    continue;
                }

                if (hosts.Any(h => result.Hosts.Contains(h, TargetKey.Comparer))) { Reject(Loc.T("tl.twice")); continue; }
                if (result.Hosts.Count + hosts.Length > ProfileExchange.MaxHostsPerProfile) { Reject(Loc.T("tl.many", ProfileExchange.MaxHostsPerProfile)); continue; }

                var options = TargetOptions.Normalize(new TargetOptions(At(1), slow, loss, down, At(5)));
                foreach (string h in hosts)
                {
                    result.Hosts.Add(h);
                    if (options is not null) result.Options[h] = options;
                }
            }

            return result;
        }

        // Tabs (copied from a spreadsheet), semicolons (a spreadsheet set to French) or commas: the one the first line that has any uses most,
        // not one met anywhere in the file (a ";" in a comment or in a quoted name separates nothing). The commas between the servers of
        // #server= do not count. The same number of two of them: in that order.
        private static char SeparatorOf(string text)
        {
            foreach (string line in text.Split('\r', '\n'))
            {
                if (line.TrimStart().StartsWith('#')) continue;
                string bare = System.Text.RegularExpressions.Regex.Replace(line, "\"[^\"]*\"|#server=[0-9a-f.:,]*", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                char best = "\t;,".MaxBy(s => bare.Count(c => c == s));
                if (bare.Contains(best)) return best;
            }

            return ',';
        }

        // The profile a list becomes is named after its file.
        public static string ProfileName(string path) =>
            ProfileBook.TryName(TextCut.Units(Path.GetFileNameWithoutExtension(path), ProfileBook.MaxNameLength), out string name, out _) ? name : "Import";

        private static bool Number(string text, out int? value)
        {
            value = null;
            if (text.Length == 0) return true;
            if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int n)) return false;
            value = n;
            return true;
        }
    }
}
