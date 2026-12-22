using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace PingTool
{
    // Known = a common name, often in the cache of the resolver. Unknown = a name nobody asked before: the resolver has to ask the Internet.
    // Reference = the same kind of unknown name, asked to 1.1.1.1: what a public resolver does from here.
    internal enum DnsQuestion { Known, Unknown, Reference }

    // Ms = null: no good answer within the time (no reply, or a failure for a name that exists).
    internal readonly record struct DnsSample(DateTimeOffset Time, DnsQuestion Question, double? Ms);

    // The resolver of this PC, measured during a run: a known name every 5 seconds, an unknown one every 15 (to it and to 1.1.1.1).
    // Asked straight over UDP/53, past the cache of Windows. A week of them at most, the oldest dropped first.
    internal sealed class DnsHistory
    {
        public const int MaxSamples = 210_000;
        internal static readonly string[] KnownNames = { "www.wikipedia.org", "www.microsoft.com", "www.cloudflare.com", "www.mozilla.org" };
        internal static readonly IPAddress ReferenceServer = IPAddress.Parse("1.1.1.1");
        private static readonly TimeSpan Limit = TimeSpan.FromSeconds(2);

        private readonly Queue<DnsSample> samples = new();
        private int round;

        public void Add(IEnumerable<DnsSample> some)
        {
            foreach (var s in some) samples.Enqueue(s);
            while (samples.Count > MaxSamples) samples.Dequeue();
        }

        public void Clear()
        {
            samples.Clear();
            round = 0;
        }

        public IReadOnlyList<DnsSample> Samples => samples.ToArray();

        // The questions of this turn; none when the PC has no resolver it can tell. ask: what the tests replace.
        public async Task<List<DnsSample>> ProbeAsync(CancellationToken token, Func<string, IPAddress, CancellationToken, Task<DnsClient.Reply>>? ask = null)
        {
            ask ??= (name, server, t) => DnsClient.QueryAsync(name, "A", server, t);
            var found = new List<DnsSample>();
            if (SystemResolver() is not { } server) return found;

            int turn = round++;
            async Task Time(DnsQuestion question, string name, IPAddress to)
            {
                var start = DateTimeOffset.Now;
                var watch = Stopwatch.StartNew();
                double? ms = null;
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
                limit.CancelAfter(Limit);
                try
                {
                    var reply = await ask(name, to, limit.Token);
                    // A name that exists must come with its records; for an unknown one "it does not exist" is the right answer.
                    bool good = question == DnsQuestion.Known ? reply.Rcode == 0 && reply.Records.Count > 0 : reply.Rcode is 0 or 3;
                    if (good) ms = watch.Elapsed.TotalMilliseconds;
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested) { }   // no answer in time
                catch (SocketException) { }   // refused, unreachable: no answer either
                found.Add(new DnsSample(start, question, ms));
            }

            await Time(DnsQuestion.Known, KnownNames[turn % KnownNames.Length], server);
            if (turn % 3 == 0)
            {
                // Under example.com, kept for examples (RFC 2606): a random name there exists nowhere, and asks nothing of anybody's site.
                await Time(DnsQuestion.Unknown, UnknownName(), server);
                if (!server.Equals(ReferenceServer)) await Time(DnsQuestion.Reference, UnknownName(), ReferenceServer);
            }

            return found;
        }

        private static string UnknownName() => "pt" + Random.Shared.NextInt64().ToString("x", CultureInfo.InvariantCulture) + ".example.com";

        // The first resolver of the card the Internet goes through, as Windows would ask it; null when there is none.
        internal static IPAddress? SystemResolver()
        {
            try
            {
                var all = PacketSizeTest.CardTo(ReferenceServer)?.GetIPProperties().DnsAddresses;
                // An IPv6 resolver of the site (fec0::) is a placeholder of Windows, not a server.
                return all?.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
                    ?? all?.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetworkV6 && !a.IsIPv6SiteLocal);
            }
            catch (System.Net.NetworkInformation.NetworkInformationException) { return null; }
        }
    }

    // The resolver over a period: the median time of each kind of question, and the questions to it that got no good answer.
    internal sealed record DnsFigures(double? Known, double? Unknown, double? Reference, int Asked, int Unanswered)
    {
        // From NetworkAnalyzer: a known name over 100 ms, an unknown one over 300 ms, 2 % of questions unanswered.
        public const double SlowKnownMs = 100, SlowUnknownMs = 300, FailPercent = 2;

        public double FailedPercent => Asked == 0 ? 0 : 100.0 * Unanswered / Asked;

        public static DnsFigures? Over(IReadOnlyList<DnsSample> samples, DateTimeOffset from, DateTimeOffset to)
        {
            var inside = samples.Where(s => s.Time >= from && s.Time <= to).ToList();
            var own = inside.Where(s => s.Question != DnsQuestion.Reference).ToList();
            if (own.Count == 0) return null;
            double? Median(DnsQuestion q)
            {
                var v = inside.Where(s => s.Question == q && s.Ms is not null).Select(s => s.Ms!.Value).OrderBy(x => x).ToList();
                return v.Count == 0 ? null : v.Count % 2 == 1 ? v[v.Count / 2] : (v[v.Count / 2 - 1] + v[v.Count / 2]) / 2;
            }

            return new DnsFigures(Median(DnsQuestion.Known), Median(DnsQuestion.Unknown), Median(DnsQuestion.Reference), own.Count, own.Count(s => s.Ms is null));
        }

        // 1.1.1.1 answers an unknown name in less than half the time, and at least 80 ms sooner.
        public bool ReferenceFaster => Reference is { } r && Unknown is { } u && r < 0.5 * u && u - r >= 80;

        public bool Healthy => FailedPercent < FailPercent && !(Known >= SlowKnownMs) && !(Unknown >= SlowUnknownMs) && !ReferenceFaster;

        // The lines of the report: the figures, then what they point at.
        public IEnumerable<string> Describe(CultureInfo c)
        {
            string Ms(double? v) => v is null ? "-" : v.Value.ToString("0", c) + " ms";
            yield return Loc.T("dn.figures", Ms(Known), Ms(Unknown), Ms(Reference), Unanswered, Asked);
            if (FailedPercent >= FailPercent) yield return Loc.T("dn.fail", FailedPercent.ToString("0.#", c));
            if (Known >= SlowKnownMs) yield return Loc.T("dn.slow", Ms(Known));
            if (Unknown >= SlowUnknownMs) yield return Loc.T("dn.cold", Ms(Unknown));
            if (ReferenceFaster) yield return Loc.T("dn.ref", Ms(Reference), Ms(Unknown));
            if (Healthy) yield return Loc.T("dn.fine");
        }
    }
}
