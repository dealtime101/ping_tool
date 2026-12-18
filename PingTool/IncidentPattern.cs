using System.Globalization;

namespace PingTool
{
    // Outages of one target that come back at a regular interval ("7 of the 9 gaps are of about 4 h") or at the same time of day: a lead (a
    // DHCP lease, the renewal of a session, a scheduled task) that a list of dates does not show. A hint, with its counts, never a proof.
    internal static class IncidentPattern
    {
        private const int MinGaps = 4, MinDays = 3;
        private const double MinShare = 0.6, Tolerance = 0.1;
        private static readonly TimeSpan MinInterval = TimeSpan.FromMinutes(10), HourWindow = TimeSpan.FromMinutes(30);

        public static string Note => Loc.T("ic.regular.note", MinGaps, (int)(Tolerance * 100), (int)MinInterval.TotalMinutes, MinDays, (int)HourWindow.TotalMinutes, (int)(MinShare * 100));

        // One sentence per regularity, the target apart (the report writes its name its own way); the one seen the most often first.
        // Slowdowns are left out (dated when they are noticed, not when they begin), and so are the planned outages (regular by decision).
        public static IReadOnlyList<(string Host, string Text)> For(IEnumerable<Incident> incidents, CultureInfo c)
        {
            var found = new List<(string Host, string Text, int Count)>();
            foreach (var host in incidents.Where(i => i.Kind == IncidentKind.Outage && !i.Planned).GroupBy(i => i.Host, TargetKey.Comparer))
            {
                var starts = host.Select(i => i.Start).Order().ToList();
                var hour = AtSameTime(starts);
                if (hour is { } h)
                    found.Add((host.Key, Loc.T("ic.regular.hour", h.Count, starts.Count, h.From.ToString("t", c), h.To.ToString("t", c), h.Days), h.Count));

                // "Every 24 h" says again what "at the same time of day" has just said, less well.
                if (Interval(starts) is { } g && (hour is null || (g.Typical - TimeSpan.FromDays(1)).Duration() > TimeSpan.FromDays(Tolerance)))
                    found.Add((host.Key, Loc.T("ic.regular.interval", g.Count, starts.Count - 1, IncidentLog.FormatDuration(g.Typical), IncidentLog.FormatDuration(g.Min), IncidentLog.FormatDuration(g.Max)), g.Count));
            }

            return found.OrderByDescending(f => f.Count).Select(f => (f.Host, f.Text)).ToList();
        }

        // The gap that the most others are close to; `starts` in order.
        private static (int Count, TimeSpan Typical, TimeSpan Min, TimeSpan Max)? Interval(List<DateTimeOffset> starts)
        {
            var gaps = starts.Zip(starts.Skip(1), (a, b) => b - a).Order().ToList();
            var best = new List<TimeSpan>();
            foreach (var center in gaps.Where(g => g >= MinInterval))
            {
                var near = gaps.Where(g => (g - center).Duration() <= center * Tolerance).ToList();
                if (near.Count > best.Count) best = near;
            }

            return best.Count < MinGaps || best.Count < MinShare * gaps.Count ? null : (best.Count, best[best.Count / 2], best[0], best[^1]);
        }

        // The half hour of the day, on the local clock, in which the most outages began. It can go over midnight.
        private static (int Count, int Days, DateTime From, DateTime To)? AtSameTime(List<DateTimeOffset> starts)
        {
            var local = starts.Select(s => s.ToLocalTime().DateTime).ToList();
            (int Count, int Days, DateTime From, DateTime To)? best = null;
            foreach (var opening in local.Select(t => t.TimeOfDay))
            {
                // Moved back by the opening of the window, a moment of the window is in the first half hour of its day.
                var inside = local.Select(t => t - opening).Where(t => t.TimeOfDay <= HourWindow).ToList();
                if (inside.Count <= (best?.Count ?? 0)) continue;
                var last = inside.Max(t => t.TimeOfDay);
                // The end is the minute after the last one: the seconds are not shown, and "between 03:00 and 03:00" says nothing.
                best = (inside.Count, inside.Select(t => t.Date).Distinct().Count(), DateTime.Today + opening, DateTime.Today + opening + last + TimeSpan.FromMinutes(1));
            }

            return best is { } b && b.Days >= MinDays && b.Count >= MinShare * local.Count ? b : null;
        }
    }
}
