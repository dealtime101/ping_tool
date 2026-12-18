using System.Net;

namespace PingTool
{
    // On which side of the router one outage most likely was. Unknown = the other targets do not settle it. None = not asked (a slowdown).
    internal enum FaultSide { None, Provider, Here, Target, Unknown }

    // The local network during one outage: the router answered; a device did (which one is the router is not known, or it was not measured);
    // one of them failed; none was measured.
    internal enum LocalWitness { NotMeasured, Router, Device, Failed }

    // Diagnosis reads the states of the targets NOW; this reads the incidents, so that EACH outage of a report has its likely side: what a claim
    // to a provider needs. A hint from what the other targets did at that moment, not a proof, and the report says so.
    internal static class FaultSides
    {
        // Two targets that fail for the same reason do not fail at the same ping.
        internal static readonly TimeSpan Slack = TimeSpan.FromSeconds(10);
        // A change of the PC's own network this close to the start of an outage leaves the question open.
        internal static readonly TimeSpan NearChange = TimeSpan.FromSeconds(60);

        // The addresses of this PC's routers; a seam for the tests.
        internal static Func<HashSet<string>> Gateways = () =>
            (NetworkWatch.Snapshot(out _) ?? new List<NicState>()).SelectMany(n => n.Gateway.Split(", ", StringSplitOptions.RemoveEmptyEntries)).ToHashSet();

        private enum Zone { Local, Internet, Other }

        private sealed record Seen(HostReport Report, Zone Zone, string Place, bool IsDns, List<Incident> Incidents);

        // One side per incident of d.Incidents, in the same order. Needs the real addresses: asked before anything is masked.
        public static IReadOnlyList<FaultSide> For(ReportData d) => Judge(d).Select(x => x.Side).ToList();

        // The same, with what was seen of the local network during each outage: a router that was not measured is not a router that answered.
        public static IReadOnlyList<(FaultSide Side, LocalWitness Local)> Judge(ReportData d)
        {
            var end = d.PeriodEnd ?? d.GeneratedAt;
            var byHost = d.Incidents.ToLookup(i => i.Host, TargetKey.Comparer);
            var hosts = d.Hosts.Where(x => x.Sent > 0).Select(x => Read(x, d.FromLogFile, byHost[x.Address].ToList())).ToList();
            var changes = (d.NetworkEvents ?? Array.Empty<NetworkEvent>()).Where(n => !n.Note).Select(n => n.Time).ToList();
            var gateways = d.FromLogFile ? new HashSet<string>() : Gateways();   // the router of today is not the one of the day of the log

            return d.Incidents.Select(i =>
            {
                if (i.Kind != IncidentKind.Outage) return (FaultSide.None, LocalWitness.NotMeasured);
                var me = hosts.FirstOrDefault(h => TargetKey.Same(h.Report.Address, i.Host));

                // A name lookup says nothing of the link (the server asked may be the router). An entry for the same address is the same witness.
                var others = hosts.Where(h => !ReferenceEquals(h, me) && !h.IsDns && MeasuredAt(h.Report, i.Start)).ToList();
                // Out means out: a target that was only slow at that moment was answering.
                bool Hit(Seen h) => h.Incidents.Any(o => o.Kind == IncidentKind.Outage && o.Start <= (i.End ?? end) + Slack && (o.End ?? end) >= i.Start - Slack);

                var local = others.Where(h => h.Zone == Zone.Local).ToList();
                // A printer switched off is not the local network: "here" takes every local target out, or the router itself.
                var router = local.Where(h => gateways.Contains(h.Place)).ToList();
                var witness = local.Count == 0 ? LocalWitness.NotMeasured
                    : router.Count > 0 ? router.Any(Hit) ? LocalWitness.Failed : LocalWitness.Router
                    : local.Any(Hit) ? LocalWitness.Failed : LocalWitness.Device;
                return (Side(), witness);

                FaultSide Side()
                {
                    if (me is null || me.Zone == Zone.Other) return FaultSide.Unknown;
                    if (me.Zone == Zone.Local) return FaultSide.Here;
                    if (router.Any(Hit) || local.Count > 0 && local.All(Hit)) return FaultSide.Here;
                    if (changes.Any(t => (t - i.Start).Duration() <= NearChange)) return FaultSide.Unknown;

                    var internet = others.Where(h => h.Zone == Zone.Internet && h.Place != me.Place).ToList();
                    if (internet.Any(h => !Hit(h))) return FaultSide.Target;
                    // Everything seen on the Internet failed: beyond the router only if the router was seen to answer or, when it is not known
                    // which target it is, if every local one did (the one that failed may be the router).
                    return internet.Count > 0 && local.Count > 0 && (router.Count > 0 || !local.Any(Hit)) ? FaultSide.Provider : FaultSide.Unknown;
                }
            }).ToList();
        }

        private static Seen Read(HostReport x, bool fromLog, List<Incident> incidents)
        {
            _ = ProbeTarget.TryParse(x.Address, out var probe, out _);   // null when it is not a target: handled below
            if (!IPAddress.TryParse(x.IpText[(x.IpText.LastIndexOf(' ') + 1)..], out var ip)) _ = IPAddress.TryParse(probe?.Host, out ip);   // null for a name
            return new Seen(x, ZoneOf(ip, fromLog), ip?.ToString() ?? probe?.Host ?? x.Address, probe?.Kind == ProbeKind.Dns, incidents);
        }

        private static Zone ZoneOf(IPAddress? ip, bool fromLog)
        {
            if (ip is null) return Zone.Internet;   // a name that did not resolve (in a log: an address that is not recorded)
            if (IPAddress.IsLoopback(ip)) return Zone.Other;
            if (fromLog) return Diagnosis.IsLocal(ip) ? Zone.Local : Zone.Internet;   // the cards of today say nothing of the day of the log
            if (LocalNetworks.IsOwn(ip)) return Zone.Other;
            if (LocalNetworks.IsOnLink(ip)) return Zone.Local;
            // A private address that is not on the link is behind a router or at the far end of a VPN: no witness for either side.
            return !Diagnosis.IsLocal(ip) ? Zone.Internet : LocalNetworks.IsKnown() ? Zone.Other : Zone.Local;
        }

        // Several logs opened together do not all cover the same hours: a target that was not pinged then is not a witness.
        private static bool MeasuredAt(HostReport x, DateTimeOffset time)
        {
            // To the second when it is known: a target first measured at 10:40 is no witness for 10:05, although both are in the hour of 10.
            if (x.FirstPing is { } first && x.LastPing is { } last) return first <= time + Slack && time <= last + Slack;
            if (x.Hours is null) return true;
            var local = time.ToLocalTime();
            return x.Hours.Any(h => h.Sent > 0 && h.Hour.Date == local.Date && h.Hour.Hour == local.Hour);
        }
    }
}
