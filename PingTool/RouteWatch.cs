using System.Diagnostics;
using System.Globalization;
using System.Net;

namespace PingTool
{
    // What one distance of the route did since the watch began. Who = the routers seen there ("*" = none yet).
    internal sealed record HopFigures(int Ttl, string Who, int Sent, int Lost, double? Median, double? P95)
    {
        public double LossPercent => Sent == 0 ? 0 : 100.0 * Lost / Sent;
        public bool Answers => Lost < Sent;
    }

    // The route of a target followed over time, hop by hop. ToTarget = the last hop is the target itself; false when it does not answer
    // these probes: the route then stops at the last router that does.
    internal sealed record RouteFigures(DateTimeOffset Since, IPAddress Target, bool ToTarget, IReadOnlyList<HopFigures> Hops)
    {
        // Below these the loss of the target is not worth a verdict: 30 rounds are five minutes.
        public const int MinRounds = 30, MinLost = 3;
        public const double MinLossPercent = 2;

        // The hop from which the loss is found again all the way to the target; null when there is none to point at. Loss at one router that
        // the next ones do not show is that router limiting its replies, not a fault: what counts is what reaches the target.
        // Read from the target back: a hop that loses at least half of what the target loses is on the far side of the fault, the first
        // one that loses less is on the near side. A router that never answers, or that loses over twice what the target does (it limits
        // its replies, whatever else it does), says nothing either way and is passed over.
        public int? LossFrom()
        {
            if (!ToTarget || Hops.Count == 0) return null;
            var end = Hops[^1];
            if (end.Sent < MinRounds || end.Lost < MinLost || end.LossPercent < MinLossPercent) return null;

            int from = end.Ttl;
            foreach (var h in Hops.Reverse().Skip(1))
            {
                if (!h.Answers || h.Sent < MinRounds || h.LossPercent > 2 * end.LossPercent) continue;
                if (h.LossPercent < end.LossPercent / 2) break;
                from = h.Ttl;
            }

            return from;
        }

        public string Verdict(CultureInfo c)
        {
            if (!ToTarget) return Loc.T("rw.notarget");
            var end = Hops[^1];
            if (end.Sent < MinRounds) return Loc.T("rw.few", end.Sent, MinRounds);
            if (LossFrom() is not int from) return Loc.T("rw.none");

            string loss = Availability.FormatLoss(end.LossPercent, c), who = Hops.First(h => h.Ttl == from).Who;
            return Hops.LastOrDefault(h => h.Ttl < from && h.Answers && h.LossPercent < end.LossPercent / 2) is { } before
                ? Loc.T("rw.from", from, who, loss, before.Ttl, before.Who)
                : Loc.T("rw.from.first", from, who, loss);
        }

        // For the route window (a fixed-width font): the address last, so that a long one pushes nothing out of line.
        public string Describe(CultureInfo c)
        {
            string Line(string hop, string sent, string loss, string median, string p95, string who) => $"{hop,4} {sent,7} {loss,8} {median,8} {p95,8}  {who}";
            var lines = new List<string>
            {
                Loc.T("rw.head", Since.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)),
                Line(Loc.T("rw.hop"), Loc.T("rp.sent"), Loc.T("rp.losspct"), "p50", "p95", Loc.T("rp.address")),
            };
            lines.AddRange(Hops.Select(h => Line(h.Ttl.ToString(c), h.Sent.ToString(c), Loss(h, c), Ms(h.Median, c), Ms(h.P95, c), h.Who)));
            lines.Add("");
            lines.Add(Verdict(c));
            return string.Join("\n", lines);
        }

        // A router that never answered is silent, which many are: "100 %" would read as a fault.
        public static string Loss(HopFigures h, CultureInfo c) => h.Answers ? Availability.FormatLoss(h.LossPercent, c) : "-";
        public static string Ms(double? v, CultureInfo c) => v is double ms ? ms.ToString("0", c) : "-";
    }

    // Follows every router between this PC and one target, slowly: one probe per hop every ten seconds, for the targets whose option is on
    // (TargetOptions.Route). The trace at an outage is a picture of one moment; this says since when, how often and from which router on.
    internal sealed class RouteWatch
    {
        public static readonly TimeSpan Every = TimeSpan.FromSeconds(10);
        public const int TimeoutMs = 1000;

        // The rounds kept, the latest ones: about 27 hours, like the log of the pings.
        public const int MaxRounds = 10_000;

        // What the watch needs to know of its session at each round.
        internal readonly record struct Look(IPAddress? Ip, bool Answers, PathCapture? Healthy);

        private sealed class Distance
        {
            public readonly Queue<long> Samples = new();   // -1 = lost, as in the history of a session
            public readonly List<IPAddress> Seen = new();
        }

        private readonly object gate = new();   // without a window the rounds and the report run on different threads
        private readonly List<Distance> hops = new();
        private IPAddress? target;   // the first address the target answered from: a name that moves to another address has another route
        private bool toTarget;
        private DateTimeOffset since;

        // Until `token` is cancelled; never throws. A round that fails is one round less, not the end of the watch.
        public async Task RunAsync(Func<Look> look, HopProbe probe, TimeSpan every, CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(every, token);
                    await RoundAsync(look(), probe, token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                catch (Exception ex) { Debug.WriteLine("Route watch: " + ex); }
            }
        }

        internal async Task RoundAsync(Look now, HopProbe probe, CancellationToken token = default)
        {
            if (target is null && !await BeginAsync(now, probe, token)) return;

            int length;
            lock (gate) length = hops.Count;
            var replies = await Task.WhenAll(Enumerable.Range(1, length).Select(ttl => TraceRunner.SendAsync(probe, target!, ttl, token)));

            lock (gate)
            {
                for (int i = 0; i < replies.Length; i++)
                {
                    // A probe that could not be sent says nothing of the network.
                    if (replies[i].Reply is not { Status: not HopStatus.Failed } reply) continue;

                    bool answered = reply.Status is HopStatus.Expired or HopStatus.Reached;
                    hops[i].Samples.Enqueue(answered ? reply.RttMs : -1);
                    if (hops[i].Samples.Count > MaxRounds) hops[i].Samples.Dequeue();
                    if (answered && reply.Address is { } address && !hops[i].Seen.Contains(address)) hops[i].Seen.Add(address);
                }

                // The last hop stays the target when the route changes length: nearer, what is beyond is the target again; farther (a router
                // answers where the target was), one more hop is probed.
                // ponytail: a route that keeps changing length starts its last hop again each time; keep the figures per length if that is seen.
                int reached = Array.FindIndex(replies, r => r.Reply?.Status == HopStatus.Reached);
                if (reached >= 0)
                {
                    toTarget = true;
                    hops.RemoveRange(reached + 1, hops.Count - reached - 1);
                }
                else if (toTarget && replies[^1].Reply?.Status == HopStatus.Expired && hops.Count < TraceRunner.MaxHops) hops.Add(new Distance());
            }
        }

        // The length of the route, from the healthy one of the session or from a trace made now. Only while the target answers: the length
        // of a broken route is not the one to follow.
        private async Task<bool> BeginAsync(Look now, HopProbe probe, CancellationToken token)
        {
            if (now.Ip is not { } ip || !now.Answers) return false;
            // The healthy route of the session stops early on a few silent hops: when it did not get to the target, a whole one is traced.
            var path = now.Healthy is { Reached: true } healthy && healthy.Target.Equals(ip) ? healthy
                : await TraceRunner.RunAsync(ip.ToString(), ip, probe, DateTimeOffset.Now, giveUpAfter: TraceRunner.MaxHops, token: token);
            int length = path.Reached ? path.Hops.Count : path.LastResponding?.Ttl ?? 0;
            if (length == 0) return false;   // nothing answers these probes now: asked again at the next round

            lock (gate)
            {
                for (int i = 0; i < length; i++) hops.Add(new Distance());
                toTarget = path.Reached;
                since = DateTimeOffset.Now;
                target = ip;
            }

            return true;
        }

        // null until the first round.
        public RouteFigures? Figures()
        {
            lock (gate)
            {
                if (target is null || hops.TrueForAll(h => h.Samples.Count == 0)) return null;

                return new RouteFigures(since, target, toTarget, hops.Select((h, i) =>
                {
                    var s = RecentStats.From(h.Samples, MaxRounds);
                    return new HopFigures(i + 1, h.Seen.Count == 0 ? "*" : string.Join(" / ", h.Seen), s.Samples, s.Lost, s.P50, s.P95);
                }).ToList());
            }
        }
    }
}
