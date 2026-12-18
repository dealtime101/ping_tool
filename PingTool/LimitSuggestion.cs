namespace PingTool
{
    // "Slow above" for one target, from what it measured: what it was worked out from, and the limit.
    internal sealed record LimitSuggestion(int Replies, double Median, double P95, int SlowMs)
    {
        // Under either of these the sample says more about the moment than about the target.
        public const int MinReplies = 100;
        public static readonly TimeSpan MinSpan = TimeSpan.FromMinutes(10);

        // One ping: RTT -1 = lost. Expected = made during a maintenance window or a load test, when nobody is told.
        internal readonly record struct Sample(DateTimeOffset Time, long Rtt, bool Expected);

        private static List<Sample> Kept(IReadOnlyList<Sample> samples) => samples.Where(s => s.Rtt >= 0 && !s.Expected).ToList();

        // How many replies there are to work with, and over how long (the failed pings, so the outages, and the expected times are left out).
        public static (int Replies, TimeSpan Span) Usable(IReadOnlyList<Sample> samples)
        {
            var ok = Kept(samples);
            return (ok.Count, ok.Count == 0 ? TimeSpan.Zero : ok[^1].Time - ok[0].Time);
        }

        // null when the sample is too short. Half above the 95th percentile, and 20 ms above the median at least (a router at 1 ms would
        // be "slow" at 2), rounded up to a number one would write by hand.
        public static LimitSuggestion? For(IReadOnlyList<Sample> samples)
        {
            var (count, span) = Usable(samples);
            if (count < MinReplies || span < MinSpan) return null;

            var stats = RecentStats.From(Kept(samples).Select(s => s.Rtt).ToList(), int.MaxValue);
            if (stats.P50 is not double median || stats.P95 is not double p95) return null;
            double limit = Math.Max(p95 * 1.5, median + 20);
            int step = limit < 100 ? 5 : limit < 1000 ? 10 : 100;
            return new LimitSuggestion(count, median, p95, Limits.Clamp((int)Math.Ceiling(limit / step) * step, Limits.DegradedLatencyMs));
        }

        // How many times the person would have been told that the target is slow, with these limits, on these pings: the same monitor and the
        // same rule for the expected times as live. A slowdown declared for its loss alone is not one of them.
        public static int SlowAlerts(IReadOnlyList<Sample> samples, int slowMs, int lossPercent, int downAfter)
        {
            var session = new HostSession("", slowMs, lossPercent, downAfter);
            int alerts = 0;
            bool slow = false;
            foreach (var s in samples)
            {
                if (session.Monitor.Update(s.Rtt) == HostChange.Degraded) slow = session.Monitor.WindowAvgMs >= slowMs;
                if (session.Due(s.Expected) == HostChange.Degraded && slow) alerts++;
            }

            return alerts;
        }
    }
}
