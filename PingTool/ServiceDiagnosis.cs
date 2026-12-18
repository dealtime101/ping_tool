using System.Net;

namespace PingTool
{
    // Several targets can be ONE service seen from different sides: dns://example.com, example.com (ping), tcp://example.com:443,
    // https://example.com/. Read side by side they say more than separate lights: "the name does not resolve" is not "the server is down".
    // The service is declared by the user (the Service box of "Name and limits": the targets that share it are one service, whatever their
    // host names) or, when nobody declared one, it is the targets with the same host name. A target typed as an address joins the service
    // whose name resolved to that address (so that "reached by address" can be told from "reached by name").
    //
    // The sentences are hints from the pattern, worded as such ("likely"): pinging cannot tell a dead service from a firewall rule.
    internal static class ServiceDiagnosis
    {
        public const int MaxServices = 2;

        // One sentence per service that has a story to tell, the ones with a problem only; empty when there is nothing to say. Nothing is said
        // when every target is down: that points at this PC or its link, and a failing name would then be a consequence, not a cause.
        public static List<string> For(IReadOnlyList<Target> targets)
        {
            var said = new List<string>();
            var data = targets.Where(t => t.HasData && t.Host.Length > 0 && !t.NoRecord && !t.IsOwn && !(t.Ip is { } ip && IPAddress.IsLoopback(ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip))).ToList();
            if (data.Count < 2 || data.All(t => t.State == HostState.Down)) return said;

            // A declared service gathers its targets whatever their host names; without one, the targets of a host name are the service.
            // The keys are told apart (a service called like a host is not that host).
            var services = new Dictionary<string, (string Name, List<Target> Named, List<Target> ByAddress)>(StringComparer.OrdinalIgnoreCase);
            void Join(string key, string name, Target t, bool byAddress)
            {
                if (!services.TryGetValue(key, out var group)) services[key] = group = (name, new List<Target>(), new List<Target>());
                (byAddress ? group.ByAddress : group.Named).Add(t);
            }

            foreach (var t in data)
            {
                bool literal = IPAddress.TryParse(t.Host, out _);
                if (t.Service is { Length: > 0 } declared) Join("service:" + declared, declared, t, literal);
                else if (!literal) Join("host:" + t.Host, t.Host, t, false);
            }

            // The targets typed as an address, with no service of their own, join the service whose name resolved to that address.
            foreach (var t in data.Where(t => t.Service is not { Length: > 0 } && IPAddress.TryParse(t.Host, out _)))
            {
                var literal = IPAddress.Parse(t.Host);
                foreach (var group in services.Values)
                    if (group.Named.Any(n => n.Ip is { } resolved && Same(resolved, literal))) group.ByAddress.Add(t);
            }

            foreach (var (name, named, byAddress) in services.Values)
            {
                // A declared service typed with addresses only has no name to compare them with: they are its targets like any other.
                var sentence = named.Count + byAddress.Count < 2 ? null
                    : named.Count == 0 ? Read(name, byAddress, new List<Target>()) : Read(name, named, byAddress);
                if (sentence is not null) said.Add(sentence);
            }

            return said;
        }

        private static bool Same(IPAddress a, IPAddress b) =>
            (a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a).Equals(b.IsIPv4MappedToIPv6 ? b.MapToIPv4() : b);

        // The state of one kind of probe of the service (see Combined); null when there is none of that kind.
        private static HostState? State(IEnumerable<Target> targets, ProbeKind kind) => Combined(targets.Where(t => t.Kind == kind).ToList());

        // The state of a group of targets of one service, as the service is seen: down only when every one is, slow when all the ones
        // that answer are slow, up when one answers well. Not the worst of them: one port down among others that answer is not said here.
        // null for an empty group.
        private static HostState? Combined(List<Target> list)
        {
            if (list.Count == 0) return null;
            var alive = list.Where(t => t.State != HostState.Down).ToList();
            if (alive.Count == 0) return HostState.Down;
            return alive.All(t => t.State == HostState.Degraded) ? HostState.Degraded : HostState.Up;
        }

        // The sentence for one service, or null when its probes do not tell a story (all well, or too few kinds to compare).
        internal static string? Read(string name, List<Target> named, List<Target> byAddress)
        {
            // A dual-stack service probed on each family (#family=4 and #family=6 entries): one family weaker than the other is told first.
            // Like with like: a port that is closed over IPv4 says nothing about IPv6 when it is a page that answers there.
            foreach (var same in named.Where(t => t.Family != 0).GroupBy(t => (t.Kind, t.Port)))
            {
                var v4 = Combined(same.Where(t => t.Family == 4).ToList());
                var v6 = Combined(same.Where(t => t.Family == 6).ToList());
                if (v4 is null || v6 is null || v4 == v6 || (v4 != HostState.Up && v6 != HostState.Up)) continue;
                string weak = v6 == HostState.Up ? "IPv4" : "IPv6", strong = weak == "IPv4" ? "IPv6" : "IPv4";
                string how = Loc.T((weak == "IPv4" ? v4 : v6) == HostState.Down ? "sv.family.fails" : "sv.family.slow");
                return Loc.T("sv.family", name, weak, how, strong);
            }

            var dns = State(named, ProbeKind.Dns);
            var ping = State(named, ProbeKind.Icmp);
            var tcp = State(named, ProbeKind.Tcp);
            var web = State(named, ProbeKind.Http);
            var direct = Combined(byAddress);

            int kinds = new[] { dns, ping, tcp, web }.Count(s => s is not null);
            if (kinds < 2 && !(dns is not null && direct is not null)) return null;

            // The kinds other than the name lookup that are present.
            var others = new[] { ping, tcp, web }.Where(s => s is not null).ToList();

            if (dns == HostState.Down && direct is not null && direct != HostState.Down)
                return Loc.T("sv.dns.direct", name);

            if (dns == HostState.Down && others.Count > 0 && others.All(s => s == HostState.Down))
                return Loc.T("sv.dns.all", name);

            if (dns != HostState.Down && others.Count >= 2 && others.All(s => s == HostState.Down))
                return Loc.T(dns is null ? "sv.server" : "sv.server.named", name);   // a slow lookup is still a name that resolves

            if (ping is not null and not HostState.Down && tcp == HostState.Down)
                return Loc.T("sv.port", name, named.First(t => t.Kind == ProbeKind.Tcp && t.State == HostState.Down).Port);

            if (web == HostState.Down)
            {
                // "The port opens" is about the port of the page: an SSH port that opens on that machine only says the machine is there.
                var pages = named.Where(t => t.Kind == ProbeKind.Http).ToList();
                var sameHost = named.Where(t => t.Kind == ProbeKind.Tcp && pages.Any(p => p.Host.Equals(t.Host, StringComparison.OrdinalIgnoreCase))).ToList();
                var ports = sameHost.Where(t => pages.Any(p => p.Port == t.Port && p.Host.Equals(t.Host, StringComparison.OrdinalIgnoreCase))).ToList();
                var port = Combined(ports);
                if (port is not null and not HostState.Down) return Loc.T("sv.web.port", name);
                if (ping is not null and not HostState.Down) return port is null ? Loc.T("sv.web.ping", name) : Loc.T("sv.port", name, ports[0].Port);
                if (Combined(sameHost) is not null and not HostState.Down) return Loc.T("sv.web.host", name);
            }

            if (web == HostState.Degraded && (tcp == HostState.Up || ping == HostState.Up))
                return Loc.T("sv.web.slow", name);

            return null;
        }
    }
}
