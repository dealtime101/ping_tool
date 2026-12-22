using System.Globalization;

namespace PingTool
{
    // One likely cause of the trouble: a score out of 10 from what was measured, what points at it, what speaks against it. From NetworkAnalyzer.
    internal sealed record Hypothesis(string Key, double Score, IReadOnlyList<string> For, IReadOnlyList<string> Against)
    {
        public string Level => Score >= 6 ? "hy.level.high" : Score >= 3 ? "hy.level.mid" : "hy.level.low";
    }

    // The last test under load and the QoS typed with it: a report counts it when it fell in its period.
    internal sealed record LoadResult(DateTimeOffset Time, IReadOnlyList<LoadPhase> Phases, RouterSetup? Router);

    // Weighs every measure of the period against each cause, strongest first. Hints for where to look first, not proofs.
    internal static class Hypotheses
    {
        // The router: loss, a slow or jumpy answer (thresholds of NetworkAnalyzer); a router that answers this well is not the trouble.
        private const double RouterLoss = 1, RouterBadLoss = 5, RouterSlowMs = 30, RouterPeakMs = 150, RouterJitterMs = 8, RouterCleanMs = 15;
        // The Wi-Fi: a median signal under 50 %, or a fall under 30 %.
        private const int WifiWeak = 50, WifiVeryWeak = 30;
        // Latency added under load, in ms, and the score it is worth.
        private static readonly (double Rise, double Score)[] Bloat = { (200, 7), (100, 6), (50, 4.5), (30, 3), (15, 1) };

        public static IReadOnlyList<Hypothesis> For(ReportData d, IReadOnlyList<FaultSide> sides, DateTimeOffset end, CultureInfo c)
        {
            string N(double v) => v.ToString("0", c);
            var counted = d.Incidents.Zip(sides).Where(x => !x.First.Planned && x.Second is FaultSide.Here or FaultSide.Provider or FaultSide.Target).ToList();
            int Count(FaultSide s) => counted.Count(x => x.Second == s);
            double Share(int n) => counted.Count == 0 ? 0 : (double)n / counted.Count;
            var all = new List<Hypothesis>();

            // The local network: the router, the outages on this side, the Wi-Fi.
            {
                double score = 0;
                var pro = new List<string>();
                var con = new List<string>();
                var gateways = d.FromLogFile ? new HashSet<string>() : FaultSides.Gateways();
                var router = d.Hosts.FirstOrDefault(x => x.Sent > 0 && gateways.Contains(x.IpText[(x.IpText.LastIndexOf(' ') + 1)..]));
                if (router is { LossPercent: double loss })
                {
                    if (loss >= RouterLoss) { score += loss >= RouterBadLoss ? 4 : 3; pro.Add(Loc.T("hy.lan.loss", Availability.FormatLoss(loss, c))); }
                    if (router.Avg >= RouterSlowMs) { score += 2; pro.Add(Loc.T("hy.lan.slow", N(router.Avg.Value))); }
                    if (router.Max >= RouterPeakMs) { score += 1; pro.Add(Loc.T("hy.lan.peaks", N(router.Max.Value))); }
                    if (router.Jitter >= RouterJitterMs) { score += 1; pro.Add(Loc.T("hy.lan.jitter", N(router.Jitter.Value))); }
                    if (score == 0 && loss < 0.5 && router.Avg < RouterCleanMs) con.Add(Loc.T("hy.lan.stable", Availability.FormatLoss(loss, c), N(router.Avg.Value)));
                }

                int here = Count(FaultSide.Here);
                if (here > 0) { score += 1 + (Share(here) >= 0.5 ? 2 : 0); pro.Add(Loc.T("hy.lan.here", here, counted.Count)); }
                else if (counted.Count > 0) con.Add(Loc.T("hy.lan.nothere", counted.Count));

                var signal = (d.Wifi ?? Array.Empty<WifiSample>()).Where(s => s.State is not null && s.Time >= d.RunStart && s.Time <= end).Select(s => s.State!.Quality).Order().ToList();
                if (signal.Count > 0)
                {
                    int median = signal[signal.Count / 2], low = signal[0];
                    if (median < WifiWeak) { score += 2; pro.Add(Loc.T("hy.lan.wifi.weak", median, low)); }
                    else if (low < WifiVeryWeak) { score += 1; pro.Add(Loc.T("hy.lan.wifi.drops", low, median)); }
                    else con.Add(Loc.T("hy.lan.wifi.ok", median, low));
                }

                if (d.Neighbors is { Seen.Crowded: true } heard) { score += 1; pro.Add(Loc.T("hy.lan.neighbors", heard.Seen.SameChannelStrong, heard.Seen.Channel())); }
                all.Add(new Hypothesis("lan", score, pro, con));
            }

            // The queue of the line, from the test under load (and the QoS of the router typed with it).
            {
                double score = 0;
                var pro = new List<string>();
                var con = new List<string>();
                if (d.Load is { } load && load.Time >= d.RunStart && load.Time <= end && load.Phases.FirstOrDefault(p => p.Kind == LoadKind.Idle)?.Internet.Median is double rest)
                {
                    double? gatewayRest = load.Phases.First(p => p.Kind == LoadKind.Idle).Gateway?.Median;
                    foreach (var p in load.Phases.Where(p => p.Kind != LoadKind.Idle && p.Internet.Sent >= LoadTest.MinPings))
                    {
                        string way = Loc.T(p.Kind == LoadKind.Download ? "lt.download" : "lt.upload");
                        double rise = p.Internet.Median is double m ? m - rest : double.PositiveInfinity;
                        double s = Bloat.FirstOrDefault(b => rise >= b.Rise).Score;
                        // Most of the wait already shows at the router: it is the local network, not the queue of the line.
                        if (s > 0 && p.Gateway?.Median is double far && gatewayRest is double near && far - near >= 10 && far - near >= Math.Min(rise, 1000) / 2) s = 1;
                        score = Math.Max(score, s);
                        string risen = double.IsInfinity(rise) ? "∞" : N(rise);
                        if (rise >= Bloat[^1].Rise) pro.Add(Loc.T("hy.bloat.ev", way, N(rest), risen, p.Mbps.ToString("0.#", c)));
                        else con.Add(Loc.T("hy.bloat.calm", way, risen));
                        if (rise >= LoadTest.Noticeable && load.Router?.Explain(p.Kind == LoadKind.Download ? load.Router.DownMbps : load.Router.UpMbps, p.Mbps, true, c) is { } said)
                            pro.Add(said);
                    }
                }
                if (pro.Count + con.Count > 0) all.Add(new Hypothesis("bloat", score, pro, con));   // not measured: not weighed (the note says so)
            }

            // The resolver of this PC.
            if (d.Dns is not null && DnsFigures.Over(d.Dns, d.RunStart, end) is { } dns)
            {
                double score = (dns.FailedPercent >= DnsFigures.FailPercent ? 4 : 0) + (dns.Known >= DnsFigures.SlowKnownMs ? 3 : 0)
                    + (dns.Unknown >= DnsFigures.SlowUnknownMs ? 2 : 0) + (dns.ReferenceFaster ? 1 : 0);
                var lines = dns.Describe(c).ToList();
                all.Add(dns.Healthy ? new Hypothesis("dns", 0, Array.Empty<string>(), lines.Take(1).ToList()) : new Hypothesis("dns", score, lines.Skip(1).ToList(), Array.Empty<string>()));
            }

            // This PC busy with its own traffic during the incidents.
            if (d.Traffic is not null && TrafficFigures.Over(d.Traffic, d.RunStart, end) is not null)
            {
                var incidents = d.Incidents.Where(i => !i.Planned).ToList();
                int busy = incidents.Count(i => TrafficFigures.Over(d.Traffic, i.Start, i.End ?? end)?.Busy == true);
                all.Add(busy > 0
                    ? new Hypothesis("busy", 3 + ((double)busy / incidents.Count >= 0.5 ? 2 : 0), new[] { Loc.T("hy.busy.ev", busy, incidents.Count, TrafficFigures.BusyMbps) }, Array.Empty<string>())
                    : new Hypothesis("busy", 0, Array.Empty<string>(), incidents.Count > 0 ? new[] { Loc.T("hy.busy.calm", incidents.Count) } : Array.Empty<string>()));
            }

            // The provider, and the target itself, from the side of each outage.
            foreach (var (key, side) in new[] { ("isp", FaultSide.Provider), ("target", FaultSide.Target) })
            {
                int n = Count(side);
                all.Add(n > 0
                    ? new Hypothesis(key, 2 + (Share(n) >= 0.5 ? 2 : 0), new[] { Loc.T("hy." + key + ".ev", n, counted.Count) }, Array.Empty<string>())
                    : new Hypothesis(key, 0, Array.Empty<string>(), counted.Count > 0 ? new[] { Loc.T("hy." + key + ".none", counted.Count) } : Array.Empty<string>()));
            }

            return all.Select(h => h with { Score = Math.Min(h.Score, 10) }).OrderByDescending(h => h.Score).ToList();
        }
    }
}
