using System.Globalization;
using System.Net;
using System.Text;

namespace PingTool
{
    // What one target did over one period, measured from its log: the figures a comparison needs.
    internal sealed record HostFigures(string Host, int Pings, double LossPercent, double? Avg, double? P50, double? P95, double? P99,
        AvailabilityRow Availability, TimeSpan Measured, TimeSpan Gaps)
    {
        // What the log says the target was measured with (see LoggedSettings.Between); empty and false for a log that does not say.
        public IReadOnlyList<RunSettings> Used { get; init; } = Array.Empty<RunSettings>();
        public bool UsedKnown { get; init; }
    }

    internal sealed record PeriodFigures(string Name, DateTimeOffset From, DateTimeOffset To, int Pings, Dictionary<string, HostFigures> Hosts, HashSet<int> Hours);

    // What the person chose to compare two logs (see ComparePeriodsForm): which one is the period before the change, the part of each log to take
    // (null = the whole of it), the targets paired by hand (name in the other log -> name in the opened log), and whether the names are hidden.
    internal sealed record ComparisonChoice(bool OpenedIsBefore, DateTimeOffset? OpenedFrom, DateTimeOffset? OpenedTo, DateTimeOffset? OtherFrom, DateTimeOffset? OtherTo,
        IReadOnlyDictionary<string, string> OtherToOpened, bool Mask);

    // A target paired by hand: the name both periods are compared under (Common), and what it is called in each log (a router that was replaced has
    // another address after the change).
    internal sealed record HostPair(string Common, string BeforeName, string AfterName);

    // How the page is made: the targets paired by hand, and whether the names and addresses of the targets are replaced by target-1, target-2...
    internal sealed record ComparisonOptions(IReadOnlyList<HostPair>? Pairs = null, bool Mask = false);

    // "Did the new router (the cable, the provider) help?": two periods of logs, side by side per target, with the gain or the loss in
    // words and the reasons why the comparison may mislead. Targets are paired by address. Both periods are read with the default
    // limits, whatever was used; the probe settings and the limits that the logs record are compared, and what differs is said.
    internal static class PeriodComparison
    {
        public const int FewPings = 30;
        public static readonly TimeSpan ShortPeriod = TimeSpan.FromHours(1);

        // The pings of a log within [from, to] (either end open): a part of a file, a night out of a week. A null end is the end of the log.
        public static List<LogEntry> Within(IEnumerable<LogEntry> entries, DateTimeOffset? from, DateTimeOffset? to) =>
            entries.Where(e => (from is null || e.Time >= from) && (to is null || e.Time <= to)).ToList();

        // The same pings under other names (the pairs made by hand: the key is the name in this log, the value the name to compare under).
        public static List<LogEntry> Rename(IEnumerable<LogEntry> entries, IReadOnlyDictionary<string, string> map)
        {
            var byKey = new Dictionary<string, string>(map, TargetKey.Comparer);
            return entries.Select(e => byKey.TryGetValue(e.Host, out var to) ? e with { Host = to } : e).ToList();
        }

        // The page for what the person chose: the part of each log, the pairs made by hand, the order, the mask. Null (with the name of the log that has
        // no ping left in its period) when a period is empty. `key` is what the pseudonyms stand for when the page is masked (empty otherwise).
        public static string? BuildFor(string openedName, IReadOnlyList<LogEntry> opened, string otherName, IReadOnlyList<LogEntry> other, ComparisonChoice choice,
            DateTimeOffset generated, out string? emptyName, out List<string> key, IReadOnlyList<LoggedSettings>? openedSettings = null, IReadOnlyList<LoggedSettings>? otherSettings = null)
        {
            emptyName = null;
            key = new List<string>();
            var mineEntries = Within(opened, choice.OpenedFrom, choice.OpenedTo);
            if (mineEntries.Count == 0) { emptyName = openedName; return null; }
            var otherEntries = Rename(Within(other, choice.OtherFrom, choice.OtherTo), choice.OtherToOpened);
            if (otherEntries.Count == 0) { emptyName = otherName; return null; }

            // Masked, the names of the logs (file names can say as much as an address) go too.
            var renamed = new Dictionary<string, string>(choice.OtherToOpened, TargetKey.Comparer);
            var theirSettings = otherSettings?.Select(s => renamed.TryGetValue(s.Host, out var to) ? s with { Host = to } : s).ToList();
            var mine = Measure(choice.Mask ? Loc.T("pc.opened") : openedName, LogReplay.Run(mineEntries), mineEntries, openedSettings);
            var theirs = Measure(choice.Mask ? Loc.T("pc.other") : otherName, LogReplay.Run(otherEntries), otherEntries, theirSettings);
            var before = choice.OpenedIsBefore ? mine : theirs;
            var after = choice.OpenedIsBefore ? theirs : mine;
            // A pair counts when both of its sides have pings in the period chosen.
            var pairs = choice.OtherToOpened
                .Where(kv => mine.Hosts.ContainsKey(kv.Value) && theirs.Hosts.ContainsKey(kv.Value))
                .Select(kv => new HostPair(kv.Value, choice.OpenedIsBefore ? kv.Value : kv.Key, choice.OpenedIsBefore ? kv.Key : kv.Value))
                .OrderBy(p => p.Common, StringComparer.OrdinalIgnoreCase).ToList();
            var options = new ComparisonOptions(pairs, choice.Mask);
            if (choice.Mask) key = HostsOf(before, after, options).Select((n, i) => "target-" + (i + 1).ToString(CultureInfo.InvariantCulture) + " = " + n).ToList();
            return BuildHtml(before, after, generated, options);
        }

        // The targets that only one of the two logs has (by address, as the comparison pairs them): what a person can pair by hand.
        public static (List<string> OnlyFirst, List<string> OnlySecond) Unmatched(IEnumerable<string> first, IEnumerable<string> second)
        {
            var a = first.Distinct(TargetKey.Comparer).ToList();
            var b = second.Distinct(TargetKey.Comparer).ToList();
            return (a.Except(b, TargetKey.Comparer).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(),
                b.Except(a, TargetKey.Comparer).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList());
        }

        // Every target name that can appear on the page, in the order of its pseudonyms (target-1...): the names of both periods and what
        // the pairs made by hand were called in each log. Also the key a person keeps when the page is masked.
        public static List<string> HostsOf(PeriodFigures before, PeriodFigures after, ComparisonOptions? options)
        {
            var all = before.Hosts.Keys.Concat(after.Hosts.Keys)
                .Concat((options?.Pairs ?? Array.Empty<HostPair>()).SelectMany(p => new[] { p.Common, p.BeforeName, p.AfterName }));
            return all.Distinct(TargetKey.Comparer).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static PeriodFigures Measure(string name, ReplayResult replay, IReadOnlyCollection<LogEntry> entries, IReadOnlyList<LoggedSettings>? settings = null)
        {
            var ordered = entries.Distinct().OrderBy(e => e.Time).ToList();
            var gapOf = LogReplay.GapLimits(ordered);
            var hosts = new Dictionary<string, HostFigures>(TargetKey.Comparer);
            var hours = new HashSet<int>(ordered.Select(e => e.Time.ToLocalTime().Hour));

            // The rule of the dictionary it fills (a target has one spelling by now, see LogReplay.OneSpelling): a group never replaces another.
            foreach (var group in ordered.GroupBy(e => e.Host, TargetKey.Comparer))
            {
                var list = group.ToList();
                var history = list.Select(e => e.Status == "OK" && e.RttMs is not null ? e.RttMs.Value : -1L).ToList();
                var stats = RecentStats.From(history, int.MaxValue);
                var gaps = TimeSpan.Zero;
                for (int i = 1; i < list.Count; i++)
                    if (list[i].Time - list[i - 1].Time > gapOf[group.Key]) gaps += list[i].Time - list[i - 1].Time;

                var first = list[0].Time;
                var last = list[^1].Time;
                var (used, known) = LoggedSettings.Between(settings ?? Array.Empty<LoggedSettings>(), group.Key, first, last);
                hosts[group.Key] = new HostFigures(group.Key, list.Count, 100.0 * stats.Lost / Math.Max(1, stats.Samples), stats.Mean, stats.P50, stats.P95, stats.P99,
                    Availability.For(group.Key, replay.Incidents.Incidents, first, last), last - first - gaps, gaps) { Used = used, UsedKnown = known };
            }

            return new PeriodFigures(name, replay.From, replay.To, ordered.Count, hosts, hours);
        }

        // The reasons to read the comparison with care, one sentence each. Empty only when nothing at all is doubtful (it never is: the
        // last one is always there).
        public static List<string> Cautions(PeriodFigures before, PeriodFigures after, Func<string, string>? name = null, IReadOnlyList<HostPair>? pairs = null)
        {
            string H(string host) => name is null ? host : name(host);
            var said = new List<string>();
            var lenB = before.To - before.From;
            var lenA = after.To - after.From;
            string Len(TimeSpan t) => IncidentLog.FormatDuration(t);

            if (lenB < ShortPeriod || lenA < ShortPeriod)
                said.Add(Loc.T("pc.c.short", Len(lenB), Len(lenA)));
            else if (Math.Max(lenB.Ticks, lenA.Ticks) > 2 * Math.Min(lenB.Ticks, lenA.Ticks))
                said.Add(Loc.T("pc.c.length", Len(lenB), Len(lenA)));

            int shared = before.Hours.Intersect(after.Hours).Count();
            int union = before.Hours.Union(after.Hours).Count();
            if (union > 0 && shared < union / 2.0)
                said.Add(Loc.T("pc.c.hours"));

            // What was paired by hand is said first: the comparison of two different addresses is the person's word, not the program's.
            foreach (var p in pairs ?? Array.Empty<HostPair>())
                said.Add(Loc.T("pc.c.pair", H(p.BeforeName), H(p.AfterName)));

            foreach (var host in before.Hosts.Keys.Except(after.Hosts.Keys, TargetKey.Comparer))
                said.Add(Loc.T("pc.c.onlybefore", H(host)));
            foreach (var host in after.Hosts.Keys.Except(before.Hosts.Keys, TargetKey.Comparer))
                said.Add(Loc.T("pc.c.onlyafter", H(host)));

            foreach (var (host, b) in before.Hosts)
            {
                if (!after.Hosts.TryGetValue(host, out var a)) continue;
                if (b.Pings < FewPings || a.Pings < FewPings)
                    said.Add(Loc.T("pc.c.few", H(host), b.Pings, a.Pings));
                if (b.Gaps > TimeSpan.Zero || a.Gaps > TimeSpan.Zero)
                    said.Add(Loc.T("pc.c.gaps", H(host), Len(b.Gaps), Len(a.Gaps)));
            }

            // What the logs say was not the same. One sentence for all the targets that share it: the settings are those of a run, not of a target.
            var both = before.Hosts.Where(kv => after.Hosts.ContainsKey(kv.Key)).Select(kv => (kv.Value.Host, B: kv.Value, A: after.Hosts[kv.Key])).ToList();
            foreach (var (key, differences) in new (string, Func<HostFigures, HostFigures, string>)[] { ("pc.c.probe", ProbeDifferences), ("pc.c.limits", LimitDifferences) })
                foreach (var same in both.Select(x => (x.Host, Text: differences(x.B, x.A))).Where(x => x.Text.Length > 0).GroupBy(x => x.Text, StringComparer.Ordinal))
                    said.Add(Loc.T(key, string.Join(", ", same.Select(x => H(x.Host))), same.Key));

            said.Add(Loc.T(both.Count > 0 && both.All(x => x.B.UsedKnown && x.A.UsedKnown) ? "pc.c.recorded" : "pc.c.settings"));
            return said;
        }

        // The packet size is only used by a ping (an address with no "scheme://").
        private static string ProbeDifferences(HostFigures b, HostFigures a) => Differences(b, a,
            ("pc.s.interval", s => s.IntervalMs), ("pc.s.timeout", s => s.TimeoutMs), ("pc.s.size", s => b.Host.Contains("://", StringComparison.Ordinal) && a.Host.Contains("://", StringComparison.Ordinal) ? 0 : s.PacketSize));

        private static string LimitDifferences(HostFigures b, HostFigures a) => Differences(b, a,
            ("pc.s.slow", s => s.DegradedLatencyMs), ("pc.s.loss", s => s.DegradedLossPercent), ("pc.s.down", s => s.DownAfter), ("pc.s.mos", s => s.DegradedMos));

        // "interval 1000 ms, then 5000 ms; ...": the settings whose values are not the same in the two periods (several values in one period: "1000/2000").
        // Empty when nothing differs or when one of the logs says nothing.
        private static string Differences(HostFigures before, HostFigures after, params (string Key, Func<RunSettings, double> Value)[] settings)
        {
            if (before.Used.Count == 0 || after.Used.Count == 0) return "";
            var said = new List<string>();
            foreach (var (key, value) in settings)
            {
                string Values(HostFigures f) => string.Join("/", f.Used.Select(value).Distinct().Order().Select(v => v.ToString("0.##", CultureInfo.CurrentCulture)));
                string b = Values(before), a = Values(after);
                if (b != a) said.Add(Loc.T(key, b, a));
            }

            return string.Join("; ", said);
        }

        // "better", "worse" or "same" for a figure where LOWER is better (latency, loss, outages, time down). Null when one side has no figure.
        // A code (the class of the cell, the end of the "pc." key of its words), not a text.
        public static string? Verdict(double? before, double? after, double absoluteSame, double relativeSame = 0.10)
        {
            if (before is not double b || after is not double a) return null;
            double change = Math.Abs(a - b);
            if (change <= absoluteSame || change <= relativeSame * Math.Abs(b)) return "same";
            return a < b ? "better" : "worse";
        }

        public static string BuildHtml(PeriodFigures before, PeriodFigures after, DateTimeOffset generated, ComparisonOptions? options = null)
        {
            var c = CultureInfo.CurrentCulture;
            // Masked: every name and address of a target is its pseudonym (the same one everywhere on the page), in the order of HostsOf.
            var names = HostsOf(before, after, options).Select((n, i) => (n, i)).ToDictionary(x => x.n, x => "target-" + (x.i + 1).ToString(CultureInfo.InvariantCulture), TargetKey.Comparer);
            string Name(string host) => options?.Mask == true && names.TryGetValue(host, out var pseudonym) ? pseudonym : host;
            var pairOf = (options?.Pairs ?? Array.Empty<HostPair>()).ToDictionary(p => p.Common, p => p, TargetKey.Comparer);
            string E(string s) => WebUtility.HtmlEncode(s);
            string N(double? v, string unit = "") => v is null ? "-" : v.Value.ToString("0.#", c) + unit;
            // Cut, never rounded up, to two decimals: 99.997 % with a real outage must not read "100 %" (as in the report).
            string Pct(double? v) => v is null ? "-" : Loc.T("rp.percent", (Math.Floor(v.Value * 100 + 1e-9) / 100).ToString("0.##", c));
            string Loss(double? v) => v is null ? "-" : Loc.T("rp.percent", N(v));
            string L(string key, params object[] args) => E(Loc.T(key, args));
            string Span(PeriodFigures p) => Loc.T("pc.span", $"{p.From.ToLocalTime():yyyy-MM-dd HH:mm}", $"{p.To.ToLocalTime():yyyy-MM-dd HH:mm}", IncidentLog.FormatDuration(p.To - p.From), p.Pings.ToString("N0", c));
            string Dur(TimeSpan? t) => t is null ? "-" : IncidentLog.FormatDuration(t.Value);

            var h = new StringBuilder();
            h.AppendLine(c, $"<!DOCTYPE html><html lang=\"{Loc.Language}\"><head><meta charset=\"utf-8\" /><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\" /><title>{L("pc.title")}</title>");
            h.AppendLine("<style>body{font-family:Segoe UI,Arial,sans-serif;margin:24px;color:#222;max-width:900px}h1{font-size:22px}h2{font-size:16px;margin-top:28px;border-bottom:1px solid #ccc;padding-bottom:4px}"
                + "table{border-collapse:collapse;width:100%;font-size:13px}th,td{border:1px solid #ccc;padding:4px 8px;text-align:left}th{background:#f0f0f0}td.n{text-align:right}"
                + ".box{background:#fff4e5;border:1px solid #e0b060;padding:8px 12px}.better{color:#1a7f37;font-weight:600}.worse{color:#b00020;font-weight:600}.same{color:#555}.w{overflow-x:auto}small{color:#555}</style></head><body>");
            h.AppendLine(c, $"<h1>{L("pc.h1")}</h1>");
            h.AppendLine(c, $"<p><small>{L("pc.generated", generated.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz", c), pairOf.Count > 0 ? Loc.T("pc.generated.hand") : "")}</small></p>");
            h.AppendLine(c, $"<table><tr><th></th><th>{L("pc.period")}</th></tr>");
            h.AppendLine(c, $"<tr><th>{L("pc.before.name", before.Name)}</th><td>{E(Span(before))}</td></tr><tr><th>{L("pc.after.name", after.Name)}</th><td>{E(Span(after))}</td></tr></table>");

            var paired = before.Hosts.Where(kv => after.Hosts.ContainsKey(kv.Key)).OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).ToList();
            int better = 0, worse = 0, same = 0;
            var tables = new StringBuilder();

            foreach (var (host, b) in paired)
            {
                var a = after.Hosts[host];
                string pairedNote = pairOf.TryGetValue(host, out var hand) ? Loc.T("pc.paired", Name(hand.BeforeName), Name(hand.AfterName)) : "";
                tables.AppendLine(c, $"<h2>{E(Name(host) + pairedNote)}</h2><div class=\"w\"><table><tr><th>{L("pc.figure")}</th><th>{L("pc.before")}</th><th>{L("pc.after")}</th><th>{L("pc.change")}</th></tr>");

                void Line(string key, string left, string right, string? verdict, string change, bool count = false)
                {
                    tables.AppendLine(c, $"<tr><th>{L(key)}</th><td class=\"n\">{E(left)}</td><td class=\"n\">{E(right)}</td><td class=\"{verdict ?? "same"}\">{E(change)}{(verdict is null ? "" : (change.Length > 0 ? " - " : "") + L("pc." + verdict))}</td></tr>");
                    if (!count) return;
                    if (verdict == "better") better++; else if (verdict == "worse") worse++; else if (verdict == "same") same++;
                }

                string Diff(double? x, double? y, string unit, string format = "0.#") => x is double p && y is double q ? (q - p >= 0 ? "+" : "") + (q - p).ToString(format, c) + unit : "";

                string points = Loc.T("pc.points");
                Line("pc.pings", b.Pings.ToString("N0", c), a.Pings.ToString("N0", c), null, "");
                Line("pc.measured", Dur(b.Measured), Dur(a.Measured), null, "");
                double? availB = b.Availability.AvailabilityPercent, availA = a.Availability.AvailabilityPercent;
                // Higher is better: compared as the share of time spent down, so the same rule applies.
                Line("rp.availability", Pct(availB), Pct(availA),
                    Verdict(availB is null ? null : 100 - availB, availA is null ? null : 100 - availA, 0.01), Diff(availB, availA, points, "0.##"), true);   // to the hundredth, as the two figures and the verdict: not "+0" and "better"
                // A week has more outages than a night on the same line: what is compared is the figure for the time measured BEFORE, and the
                // change is written per day when the two times are not alike.
                double? scale = b.Measured > TimeSpan.Zero && a.Measured > TimeSpan.Zero ? b.Measured / a.Measured : null;
                string Change(double x, double y, Func<double, string> show) => scale is null or (>= 0.9 and <= 1.1) ? (y >= x ? "+" : "-") + show(Math.Abs(y - x))
                    : Loc.T("pc.perday", show(x / b.Measured.TotalDays), show(y / a.Measured.TotalDays));
                Line("rp.outages", b.Availability.Outages.ToString(c), a.Availability.Outages.ToString(c), Verdict(b.Availability.Outages, a.Availability.Outages * scale, 0),
                    Change(b.Availability.Outages, a.Availability.Outages, v => v.ToString("0.#", c)), true);
                double downB = b.Availability.TotalDown.TotalSeconds, downA = a.Availability.TotalDown.TotalSeconds;
                Line("rp.totaldown",Dur(b.Availability.TotalDown), Dur(a.Availability.TotalDown),
                    Verdict(downB, downA * scale, 5), Change(downB, downA, v => IncidentLog.FormatDuration(TimeSpan.FromSeconds(v))), true);
                // One outage, not a sum: its change is never given per day. No outage at all in both periods: nothing to give.
                TimeSpan longB = b.Availability.Longest ?? TimeSpan.Zero, longA = a.Availability.Longest ?? TimeSpan.Zero;
                Line("rp.longest", Dur(b.Availability.Longest), Dur(a.Availability.Longest), Verdict(longB.TotalSeconds, longA.TotalSeconds, 5),
                    longB == TimeSpan.Zero && longA == TimeSpan.Zero ? "" : (longA >= longB ? "+" : "-") + IncidentLog.FormatDuration((longA - longB).Duration()));
                Line("rp.pingloss", Loss(b.LossPercent), Loss(a.LossPercent), Verdict(b.LossPercent, a.LossPercent, 0.5), Diff(b.LossPercent, a.LossPercent, points), true);
                Line("pc.avg",N(b.Avg, " ms"), N(a.Avg, " ms"), Verdict(b.Avg, a.Avg, 2), Diff(b.Avg, a.Avg, " ms"), true);
                Line("pc.p50",N(b.P50, " ms"), N(a.P50, " ms"), Verdict(b.P50, a.P50, 2), Diff(b.P50, a.P50, " ms"));
                Line("pc.p95",N(b.P95, " ms"), N(a.P95, " ms"), Verdict(b.P95, a.P95, 2), Diff(b.P95, a.P95, " ms"));
                Line("pc.p99",N(b.P99, " ms"), N(a.P99, " ms"), Verdict(b.P99, a.P99, 2), Diff(b.P99, a.P99, " ms"));
                tables.AppendLine("</table></div>");
            }

            h.AppendLine(c, $"<h2>{L("pc.short")}</h2>");
            // The two counts are coloured: their places are filled after the sentence is encoded.
            h.AppendLine(paired.Count == 0
                ? $"<p class=\"box\">{L("pc.nothing")}</p>"
                : "<p>" + string.Format(c, L("pc.result", paired.Count, "{0}", "{1}", same),
                    $"<span class=\"better\">{L("pc.result.better", better)}</span>", $"<span class=\"worse\">{L("pc.result.worse", worse)}</span>") + "</p>");

            h.AppendLine(c, $"<h2>{L("pc.care")}</h2><div class=\"box\"><ul>");
            foreach (string caution in Cautions(before, after, Name, options?.Pairs)) h.AppendLine(c, $"<li>{E(caution)}</li>");
            h.AppendLine("</ul></div>");
            h.Append(tables);
            h.AppendLine(c, $"<hr /><p><small>{L("pc.foot", Loc.T(options?.Mask == true ? "pc.foot.masked" : "pc.foot.plain"))}</small></p></body></html>");
            return h.ToString();
        }
    }
}
