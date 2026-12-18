using System.Globalization;

namespace PingTool
{
    // One reading of the Wi-Fi. State = null: not connected, or it could not be read.
    internal readonly record struct WifiSample(DateTimeOffset Time, WifiState? State);

    // The readings of a run, the oldest dropped first: a week at one every 5 seconds.
    internal sealed class WifiHistory
    {
        public const int MaxSamples = 120_960;

        private readonly Queue<WifiSample> samples = new();
        private WifiState? last;

        public void Add(DateTimeOffset time, WifiState? state)
        {
            if (state is not null) last = state = state == last ? last : state;   // the same state again: one object, not one per reading
            samples.Enqueue(new WifiSample(time, state));
            if (samples.Count > MaxSamples) samples.Dequeue();
        }

        public void Clear() => samples.Clear();

        public IReadOnlyList<WifiSample> Samples => samples.ToArray();
    }

    // The signal over a time range, cut into the columns of the chart above it. A column with no reading is not in Columns: a gap, not a zero.
    // Marks = the changes of access point.
    internal sealed record WifiBand(IReadOnlyList<(float X, float Width, int Low, int High)> Columns, IReadOnlyList<float> Marks,
        double Average, int Lowest, DateTimeOffset LowestAt, TimeSpan Missing)
    {
        // A reading holds until the next one, but not longer than this (three times the usual distance): the PC slept, or Windows did not answer.
        internal static readonly TimeSpan Hold = TimeSpan.FromSeconds(15);

        // null when there was no Wi-Fi signal to show in that range.
        public static WifiBand? Build(IReadOnlyList<WifiSample> samples, DateTimeOffset from, DateTimeOffset to, float width, int columns)
        {
            double span = (to - from).Ticks;
            if (span <= 0 || columns < 1) return null;

            var low = new int?[columns];
            var high = new int[columns];
            var marks = new List<float>();
            WifiState? last = null;
            double sum = 0, covered = 0;
            int lowest = int.MaxValue;
            var lowestAt = from;
            for (int i = 0; i < samples.Count; i++)
            {
                var (time, state) = samples[i];
                if (state is null) continue;

                // The access point is compared with the last one known, over a gap too.
                if (last is not null && last.Bssid != state.Bssid && time >= from && time <= to) marks.Add((float)((time - from).Ticks / span * width));
                last = state;

                var stop = time + Hold;
                if (i + 1 < samples.Count && samples[i + 1].Time < stop) stop = samples[i + 1].Time;
                var start = time > from ? time : from;
                if (stop > to) stop = to;
                if (stop <= start) continue;

                double length = (stop - start).Ticks;
                covered += length;
                sum += length * state.Quality;
                if (state.Quality < lowest) (lowest, lowestAt) = (state.Quality, start);
                int first = Math.Min(columns - 1, (int)((start - from).Ticks / span * columns));
                int end = Math.Clamp((int)Math.Ceiling((stop - from).Ticks / span * columns) - 1, first, columns - 1);
                for (int k = first; k <= end; k++)
                {
                    high[k] = low[k] is null ? state.Quality : Math.Max(high[k], state.Quality);
                    low[k] = Math.Min(low[k] ?? state.Quality, state.Quality);
                }
            }

            if (covered <= 0) return null;
            float cell = width / columns;
            return new WifiBand(Enumerable.Range(0, columns).Where(k => low[k] is not null).Select(k => (k * cell, cell, low[k]!.Value, high[k])).ToList(),
                marks, sum / covered, lowest, lowestAt, TimeSpan.FromTicks((long)(span - covered)));
        }

        // "average 62%, lowest 31% (18:03:10), 2 changes of access point, no reading for 4 min 05 s"
        public string Describe(CultureInfo c, Func<DateTimeOffset, string> when)
        {
            string text = Loc.T("wf.band", Average.ToString("0", c), Lowest, when(LowestAt));
            if (Marks.Count > 0) text += ", " + Loc.Count("wf.band.change", Marks.Count);
            if (Missing >= 2 * Hold) text += ", " + Loc.T("wf.band.missing", IncidentLog.FormatDuration(Missing));
            return text;
        }
    }
}
