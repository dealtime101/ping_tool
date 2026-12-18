using System.Globalization;
using System.Net;
using System.Text;

namespace PingTool
{
    // Who saw an incident: both PCs, one of them only, or nobody can say (the other one was not measuring that target then).
    internal enum SeenBy { Both, OnlyA, OnlyB, NotCompared }

    // One incident of a target, on the clock of PC A. TimeA and TimeB = how long each PC saw it (null: it detected none).
    internal sealed record PcEvent(string Host, IncidentKind Kind, DateTimeOffset Start, TimeSpan? TimeA, TimeSpan? TimeB, SeenBy Seen);

    // The log of one PC, ready to be compared: its incidents, and its pings per target in time order (RTT -1 = lost).
    internal sealed class PcLog
    {
        public ReplayResult Replay { get; }
        public Dictionary<string, (long[] Ticks, long[] Rtt)> Pings { get; }
        public ILookup<string, Incident> Incidents { get; }

        public PcLog(ReplayResult replay, IEnumerable<LogEntry> entries)
        {
            Replay = replay;
            Incidents = replay.Incidents.Incidents.ToLookup(i => i.Host, TargetKey.Comparer);
            Pings = entries.GroupBy(e => e.Host, TargetKey.Comparer).ToDictionary(g => g.Key, g =>
            {
                var list = g.OrderBy(e => e.Time).ToList();
                return (list.Select(e => e.Time.UtcTicks).ToArray(), list.Select(e => e.Status == "OK" && e.RttMs is long ms ? ms : -1L).ToArray());
            }, TargetKey.Comparer);
        }

        // Whether this PC had the same trouble between two moments of its own clock; null when it sent no ping to that target then.
        // An outage: at least half of the pings lost. A slowdown: the limits of the monitor, on what was measured there.
        public bool? HadTrouble(string host, IncidentKind kind, long from, long to)
        {
            var (ticks, rtt) = Pings[host];
            (int Count, int Lost, double Sum) Between(long start, long end)
            {
                int first = Array.BinarySearch(ticks, start);
                if (first < 0) first = ~first;
                while (first > 0 && ticks[first - 1] == start) first--;
                int count = 0, lost = 0;
                double sum = 0;
                for (int i = first; i < ticks.Length && ticks[i] <= end; i++)
                {
                    count++;
                    if (rtt[i] < 0) lost++; else sum += rtt[i];
                }

                return (count, lost, sum);
            }

            var (count, lost, sum) = Between(from, to);
            // Too few pings in there to make an outage (a short cut, a PC that pings every 5 seconds): one lost ping, with the same tolerance as
            // for two incidents, is the cut seen by that PC.
            if (kind == IncidentKind.Outage && count < HostMonitor.DefaultDownAfter && Between(from - PcComparison.Slack.Ticks, to + PcComparison.Slack.Ticks).Lost > 0) return true;
            if (count == 0) return null;
            if (kind == IncidentKind.Outage) return lost * 2 >= count;
            return lost * 100.0 / count >= HostMonitor.DefaultLossPercent || (lost < count && sum / (count - lost) >= HostMonitor.DefaultLatencyMs);
        }
    }

    // "Is it this PC or the line?": the logs of two PCs of one network over the same period, incident by incident.
    internal static class PcComparison
    {
        // Two incidents of one target this close are the same one: the PCs do not ping at the same instant, and a clock set by hand is set to a second.
        internal static readonly TimeSpan Slack = TimeSpan.FromSeconds(5);

        public static List<string> SharedHosts(PcLog a, PcLog b) =>
            a.Pings.Keys.Where(b.Pings.ContainsKey).OrderBy(h => h, StringComparer.OrdinalIgnoreCase).ToList();

        // The time both logs cover, on the clock of A; null when they have no moment in common. offset: what is added to the times of B.
        public static (DateTimeOffset From, DateTimeOffset To)? Common(PcLog a, PcLog b, TimeSpan offset)
        {
            DateTimeOffset fromB = b.Replay.From + offset, toB = b.Replay.To + offset;
            var from = a.Replay.From > fromB ? a.Replay.From : fromB;
            var to = a.Replay.To < toB ? a.Replay.To : toB;
            return from < to ? (from, to) : null;
        }

        // Only the targets that both PCs measured: a target of one log says nothing about the other PC.
        public static List<PcEvent> Compare(PcLog a, PcLog b, TimeSpan offset)
        {
            var events = new List<PcEvent>();
            foreach (string host in SharedHosts(a, b))
                foreach (var kind in new[] { IncidentKind.Outage, IncidentKind.Slowdown })
                {
                    var all = a.Incidents[host].Where(i => i.Kind == kind).Select(i => (i.Start, End: i.End ?? a.Replay.To, FromA: true))
                        .Concat(b.Incidents[host].Where(i => i.Kind == kind).Select(i => (Start: i.Start + offset, End: (i.End ?? b.Replay.To) + offset, FromA: false)))
                        .OrderBy(i => i.Start).ToList();
                    for (int i = 0; i < all.Count;)
                    {
                        var (start, end, _) = all[i];
                        TimeSpan? timeA = null, timeB = null;
                        for (; i < all.Count && all[i].Start <= end + Slack; i++)
                        {
                            var length = all[i].End - all[i].Start;
                            if (all[i].FromA) timeA = (timeA ?? TimeSpan.Zero) + length; else timeB = (timeB ?? TimeSpan.Zero) + length;
                            if (all[i].End > end) end = all[i].End;
                        }

                        // Seen by one PC only: the pings of the other one say whether it had the same trouble (three failures in a row make an
                        // outage, so a short cut is none for a PC that pings less often), had none, or was not measuring.
                        var seen = timeA is not null && timeB is not null ? SeenBy.Both
                            : timeA is not null ? b.HadTrouble(host, kind, (start - offset).UtcTicks, (end - offset).UtcTicks) switch { null => SeenBy.NotCompared, true => SeenBy.Both, false => SeenBy.OnlyA }
                            : a.HadTrouble(host, kind, start.UtcTicks, end.UtcTicks) switch { null => SeenBy.NotCompared, true => SeenBy.Both, false => SeenBy.OnlyB };
                        events.Add(new PcEvent(host, kind, start, timeA, timeB, seen));
                    }
                }

            return events.OrderBy(e => e.Start).ToList();
        }

        public static string SeenText(SeenBy seen, string nameA, string nameB) => seen switch
        {
            SeenBy.Both => Loc.T("pw.both"),
            SeenBy.OnlyA => Loc.T("pw.only", nameA),
            SeenBy.OnlyB => Loc.T("pw.only", nameB),
            _ => Loc.T("pw.none"),
        };

        public static string KindText(IncidentKind kind) => Loc.T(kind == IncidentKind.Outage ? "ui.in.outage" : "ui.in.slowdown");

        // "Outages: 3 in common, 1 Office only, 0 Laptop only." and the same for the slowdowns, then what was left out.
        public static List<string> Summary(IReadOnlyList<PcEvent> events, string nameA, string nameB)
        {
            int Count(IncidentKind kind, SeenBy seen) => events.Count(e => e.Kind == kind && e.Seen == seen);
            string Line(string key, IncidentKind kind) =>
                Loc.T(key, Count(kind, SeenBy.Both), Count(kind, SeenBy.OnlyA), nameA, Count(kind, SeenBy.OnlyB), nameB);
            var lines = new List<string> { Line("pw.sum.outages", IncidentKind.Outage), Line("pw.sum.slowdowns", IncidentKind.Slowdown) };
            int left = events.Count(e => e.Seen == SeenBy.NotCompared);
            if (left > 0) lines.Add(Loc.T("pw.sum.left", left));
            return lines;
        }

        public static string OffsetText(TimeSpan offset, string nameB) => offset == TimeSpan.Zero ? Loc.T("pw.offset.none")
            : Loc.T("pw.offset", (offset > TimeSpan.Zero ? "+" : "") + offset.TotalSeconds.ToString("0", CultureInfo.CurrentCulture), nameB);

        // mask: the targets are target-1, target-2...; key = what they stand for (empty when not masked). The names of the PCs are those typed.
        public static string BuildHtml(PcLog a, PcLog b, string nameA, string nameB, TimeSpan offset, bool mask, DateTimeOffset generated, out List<string> key)
        {
            var c = CultureInfo.CurrentCulture;
            var events = Compare(a, b, offset);
            var shared = SharedHosts(a, b);
            var names = shared.Select((h, i) => (h, i)).ToDictionary(x => x.h, x => mask ? "target-" + (x.i + 1).ToString(CultureInfo.InvariantCulture) : x.h, TargetKey.Comparer);
            key = mask ? shared.Select(h => names[h] + " = " + h).ToList() : new List<string>();
            string E(string s) => WebUtility.HtmlEncode(s);
            string L(string k, params object[] args) => E(Loc.T(k, args));
            string When(DateTimeOffset t) => t.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", c);
            string Span(DateTimeOffset from, DateTimeOffset to) => Loc.T("ui.lv.span", When(from), When(to), IncidentLog.FormatDuration(to - from));
            string Dur(TimeSpan? t) => t is null ? "-" : IncidentLog.FormatDuration(t.Value);

            var h = new StringBuilder();
            h.AppendLine(c, $"<!DOCTYPE html><html lang=\"{Loc.Language}\"><head><meta charset=\"utf-8\" /><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\" /><title>{L("pw.title")}</title>");
            h.AppendLine("<style>body{font-family:Segoe UI,Arial,sans-serif;margin:24px;color:#222;max-width:900px}h1{font-size:22px}h2{font-size:16px;margin-top:28px;border-bottom:1px solid #ccc;padding-bottom:4px}"
                + "table{border-collapse:collapse;width:100%;font-size:13px}th,td{border:1px solid #ccc;padding:4px 8px;text-align:left}th{background:#f0f0f0}"
                + ".Both{background:#fde8e8}.OnlyA{background:#e6f0fb}.OnlyB{background:#fff4e5}.NotCompared{color:#555}.w{overflow-x:auto}small{color:#555}</style></head><body>");
            h.AppendLine(c, $"<h1>{L("pw.title")}</h1><p><small>{L("pw.generated", When(generated))}</small></p>");
            h.AppendLine(c, $"<div class=\"w\"><table><tr><th scope=\"row\">{E(nameA)}</th><td>{E(Span(a.Replay.From, a.Replay.To))}</td></tr>");
            h.AppendLine(c, $"<tr><th scope=\"row\">{E(nameB)}</th><td>{E(Span(b.Replay.From + offset, b.Replay.To + offset))}</td></tr>");
            h.AppendLine(c, $"<tr><th scope=\"row\">{L("pw.common")}</th><td>{E(Common(a, b, offset) is { } common ? Span(common.From, common.To) : Loc.T("pw.nocommon"))}</td></tr>");
            h.AppendLine(c, $"<tr><th scope=\"row\">{L("pw.clock")}</th><td>{E(OffsetText(offset, nameB))}</td></tr>");
            h.AppendLine(c, $"<tr><th scope=\"row\">{L("pw.targets")}</th><td>{E(string.Join(", ", shared.Select(s => names[s])))}</td></tr></table></div>");

            h.AppendLine(c, $"<h2>{L("pc.short")}</h2>");
            foreach (string line in Summary(events, nameA, nameB)) h.AppendLine(c, $"<p>{E(line)}</p>");
            h.AppendLine(c, $"<p><small>{L("pw.read", nameA, nameB, Slack.TotalSeconds)}</small></p>");

            h.AppendLine(c, $"<h2>{L("rp.incidents")}</h2>");
            if (events.Count == 0) h.AppendLine(c, $"<p>{L("pw.nothing")}</p>");
            else
            {
                h.AppendLine("<div class=\"w\"><table><thead><tr>" + string.Concat(Columns(nameA, nameB).Select(t => "<th scope=\"col\">" + E(t) + "</th>")) + "</tr></thead>");
                foreach (var e in events)
                    h.AppendLine(c, $"<tr class=\"{e.Seen}\"><td>{E(When(e.Start))}</td><td>{E(names[e.Host])}</td><td>{E(KindText(e.Kind))}</td><td>{E(Dur(e.TimeA))}</td><td>{E(Dur(e.TimeB))}</td><td>{E(SeenText(e.Seen, nameA, nameB))}</td></tr>");
                h.AppendLine("</table></div>");
            }

            h.AppendLine(c, $"<hr /><p><small>{L("pc.foot", Loc.T(mask ? "pc.foot.masked" : "pc.foot.plain"))}</small></p></body></html>");
            return h.ToString();
        }

        // The titles of the table, of the page and of the window.
        public static string[] Columns(string nameA, string nameB) => new[]
        {
            Loc.T("ui.in.col.start"), Loc.T("rp.target"), Loc.T("ui.in.col.type"), Loc.T("pw.col.time", nameA), Loc.T("pw.col.time", nameB), Loc.T("pw.col.seen"),
        };
    }
}
