using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;

namespace PingTool
{
    // What this PC received and sent per second, in bits, between two readings of its card.
    internal readonly record struct TrafficSample(DateTimeOffset Start, DateTimeOffset End, double DownBps, double UpBps);

    // Bytes counted by ONE card, the one the Internet goes through: never a sum (a virtual switch or a filter counts the same bytes again).
    internal readonly record struct TrafficCounters(string Card, long Received, long Sent);

    // The traffic of a run, from readings of the counters of the card, the oldest dropped first: a week at one every 5 seconds.
    internal sealed class TrafficHistory
    {
        public const int MaxSamples = 120_960;
        // Longer than this between two readings: the PC slept, or the window was busy; the bytes of the pause are not a rate.
        internal static readonly TimeSpan Longest = TimeSpan.FromSeconds(15);

        private readonly Queue<TrafficSample> samples = new();
        private (DateTimeOffset Time, TrafficCounters Counters)? last;

        // counters = null: the card could not be read; the next reading starts again from itself.
        public void Add(DateTimeOffset time, TrafficCounters? counters)
        {
            var previous = last;
            last = counters is { } c ? (time, c) : null;
            if (previous is not { } p || counters is not { } now) return;
            // Another card (Wi-Fi to cable, a VPN), a counter that went back (a card reset) or a pause: no rate between those two.
            var span = time - p.Time;
            if (now.Card != p.Counters.Card || now.Received < p.Counters.Received || now.Sent < p.Counters.Sent || span <= TimeSpan.Zero || span > Longest) return;

            samples.Enqueue(new TrafficSample(p.Time, time, (now.Received - p.Counters.Received) * 8 / span.TotalSeconds, (now.Sent - p.Counters.Sent) * 8 / span.TotalSeconds));
            if (samples.Count > MaxSamples) samples.Dequeue();
        }

        public void Clear()
        {
            samples.Clear();
            last = null;
        }

        public IReadOnlyList<TrafficSample> Samples => samples.ToArray();

        // The counters of the card the Internet goes through (the route to 1.1.1.1); null when there is none or it cannot be read.
        public static TrafficCounters? Read()
        {
            try
            {
                if (PacketSizeTest.CardTo(IPAddress.Parse("1.1.1.1")) is not { } card) return null;
                var statistics = card.GetIPStatistics();
                return new TrafficCounters(card.Id, statistics.BytesReceived, statistics.BytesSent);
            }
            catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException) { return null; }
        }
    }

    // The traffic over a period, in Mbit/s: the median and the highest reading that overlaps it, each way.
    internal sealed record TrafficFigures(double DownMedian, double DownMax, double UpMedian, double UpMax)
    {
        // At or above this, each way, the PC itself was busy (5 Mbit/s: a video, a download, a backup; a game or a call stays well under it).
        public const double BusyMbps = 5;

        public bool Busy => DownMax >= BusyMbps || UpMax >= BusyMbps;

        // null with no reading in the period. A reading covers 5 s: one that overlaps a short outage counts for it.
        public static TrafficFigures? Over(IReadOnlyList<TrafficSample> samples, DateTimeOffset from, DateTimeOffset to)
        {
            var inside = samples.Where(s => s.End > from && s.Start < to).ToList();
            if (inside.Count == 0) return null;
            double Median(IEnumerable<double> values)
            {
                var sorted = values.OrderBy(v => v).ToList();
                return sorted.Count % 2 == 1 ? sorted[sorted.Count / 2] : (sorted[sorted.Count / 2 - 1] + sorted[sorted.Count / 2]) / 2;
            }

            return new TrafficFigures(Median(inside.Select(s => s.DownBps)) / 1e6, inside.Max(s => s.DownBps) / 1e6,
                Median(inside.Select(s => s.UpBps)) / 1e6, inside.Max(s => s.UpBps) / 1e6);
        }

        // "received 12.3 Mbit/s (at most 45.0), sent 0.4 Mbit/s (at most 1.2)"
        public string Describe(CultureInfo c) => Loc.T("tf.figures", Mbps(DownMedian, c), Mbps(DownMax, c), Mbps(UpMedian, c), Mbps(UpMax, c));

        private static string Mbps(double value, CultureInfo c) => value.ToString(value < 10 ? "0.0" : "0", c);
    }
}
