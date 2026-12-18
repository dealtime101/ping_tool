using System.Drawing;
using System.Net;
using System.Net.Sockets;

namespace PingTool
{
    // What the comparison needs to know about one monitored host.
    // OnLink: the address is in the network of one of this PC's own cards (same prefix): it is reached without the Internet even when
    // its address is a global one (a LAN machine with a global IPv6 address, a public IPv4 range handed out on the LAN).
    // Kind, Host, Port: what the target is probed with and where (see ServiceDiagnosis: targets of one host name are one service seen from
    // different sides). Host is empty when it is not known. Service: the service the user declared for it (TargetOptions), or null.
    // NetworksKnown: the cards were read and have networks, so "not in any of them" means something: a private address that is not
    // on the link is then a ROUTED one (a network behind the router, or at the far end of a VPN), whose path is not known. Without it
    // (the cards could not be read) the ranges of the addresses alone decide, as they always did.
    // IsOwn: the address is one of this PC's own (exactly): like a loopback address, it is answered by the PC's own stack, so it says nothing
    // about the link, the router or the Internet.
    internal sealed record Target(string Name, IPAddress? Ip, HostState State, bool HasData, bool OnLink = false,
        ProbeKind Kind = ProbeKind.Icmp, string Host = "", int Port = 0, string? Service = null, int Family = 0, bool NoRecord = false,
        bool NetworksKnown = false, bool IsOwn = false);

    // The networks this PC is directly attached to, read from its cards (address and prefix length), kept for a while: the diagnosis is
    // asked for at every refresh and the cards do not change that often.
    internal static class LocalNetworks
    {
        public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(60);

        // A seam for the tests: what the cards say.
        internal static Func<IReadOnlyList<(IPAddress Address, int Prefix)>> Read = ReadCards;
        private static IReadOnlyList<(IPAddress Address, int Prefix)>? cached;
        private static DateTime cachedAt;
        private static readonly object gate = new();

        private static IReadOnlyList<(IPAddress Address, int Prefix)> ReadCards()
        {
            System.Net.NetworkInformation.NetworkInterface[] nics;
            try { nics = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces(); }
            catch (Exception ex) when (IsCardFault(ex)) { return Array.Empty<(IPAddress, int)>(); }   // no card can be listed: the ranges alone decide (as before)

            return ReadFrom(nics.Select(nic => (Func<IReadOnlyList<(IPAddress, int)>>)(() => OneCard(nic))));
        }

        private static List<(IPAddress, int)> OneCard(System.Net.NetworkInformation.NetworkInterface nic)
        {
            var found = new List<(IPAddress, int)>();
            if (nic.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up
                || nic.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback) return found;
            foreach (var u in nic.GetIPProperties().UnicastAddresses)
                if (u.PrefixLength > 0) found.Add((u.Address, u.PrefixLength));
            return found;
        }

        private static bool IsCardFault(Exception ex) =>
            ex is System.Net.NetworkInformation.NetworkInformationException or InvalidOperationException or PlatformNotSupportedException;

        // The networks of the cards, one card at a time: a card that cannot be read (a virtual driver, a card being removed) is left out and
        // the others are still read. The whole list used to stop at the first one, and what was missing was kept for a minute (Lifetime).
        internal static IReadOnlyList<(IPAddress Address, int Prefix)> ReadFrom(IEnumerable<Func<IReadOnlyList<(IPAddress, int)>>> cards)
        {
            var found = new CardNetworks();
            foreach (var card in cards)
            {
                try { found.AddRange(card()); }
                catch (Exception ex) when (IsCardFault(ex)) { found.Incomplete = true; }   // this card tells nothing; the next one may
            }

            return found;
        }

        // The networks read, and whether a card could not be read: its network is then unknown, and "in none of these" proves nothing.
        private sealed class CardNetworks : List<(IPAddress, int)>
        {
            public bool Incomplete;
        }

        // The shortest prefix that still names a local network, by family. IPv4: 8 bits (10.0.0.0/8 is the widest private range). IPv6: 48,
        // the size of a site (a LAN is a /64, a corporate ULA a /48): a tunnel or VPN card announces a /32 (Teredo, 2001::/32) or a /16
        // (6to4), which holds a very large part of the Internet, and the hosts there would be called "on the link" and so the PC's own fault.
        internal static int MinPrefix(System.Net.Sockets.AddressFamily family) => family == System.Net.Sockets.AddressFamily.InterNetworkV6 ? 48 : 8;

        // True when `ip` is in the same network as one of the (address, prefix) pairs: same family and the same first `prefix` bits.
        internal static bool Contains(IPAddress ip, IEnumerable<(IPAddress Address, int Prefix)> networks)
        {
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            byte[] target = ip.GetAddressBytes();
            foreach (var (address, prefix) in networks)
            {
                var a = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
                byte[] mine = a.GetAddressBytes();
                // A prefix shorter than the shortest of a real network would take in a large part of the Internet (a tunnel's odd mask): not
                // a local network.
                if (a.AddressFamily != ip.AddressFamily || prefix < MinPrefix(a.AddressFamily) || prefix > mine.Length * 8) continue;

                int whole = prefix / 8, rest = prefix % 8;
                bool same = target.AsSpan(0, whole).SequenceEqual(mine.AsSpan(0, whole));
                if (same && rest > 0)
                {
                    int mask = 0xFF << (8 - rest) & 0xFF;
                    same = (target[whole] & mask) == (mine[whole] & mask);
                }

                if (same) return true;
            }

            return false;
        }

        public static bool IsOnLink(IPAddress ip) => Contains(ip, Current());

        // True when `ip` is exactly an address of one of this PC's cards (any prefix; the zone of an IPv6 address is not part of the comparison).
        public static bool IsOwn(IPAddress ip)
        {
            var wanted = (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).GetAddressBytes();
            foreach (var (address, _) in Current())
            {
                var mine = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
                if (mine.AddressFamily == (wanted.Length == 4 ? AddressFamily.InterNetwork : AddressFamily.InterNetworkV6) && mine.GetAddressBytes().AsSpan().SequenceEqual(wanted)) return true;
            }

            return false;
        }

        // True when every card was read and they have networks: "not in any of them" then says that the address is not on the link. A card
        // that could not be read may hold the network of a private device: the ranges alone decide then.
        public static bool IsKnown() => Current() is { Count: > 0 } read && read is not CardNetworks { Incomplete: true };

        // Listing the cards can take a while (a card being removed, a driver that is slow to answer), so it is done OUTSIDE the lock: the lock
        // guards the two fields only. Held through the read, it kept every other asker waiting for it, and the thread of the system that
        // says "the network changed" (Forget) waited for the read it was telling to be thrown away.
        private static IReadOnlyList<(IPAddress Address, int Prefix)> Current()
        {
            int seen;
            lock (gate)
            {
                if (cached is not null && DateTime.UtcNow - cachedAt <= Lifetime) return cached;
                seen = generation;
            }

            var read = Read();
            lock (gate)
            {
                // A Forget during the read says that what was read may be out of date already: it answers this question, and is not kept.
                if (seen == generation) { cached = read; cachedAt = DateTime.UtcNow; }
            }

            return read;
        }

        private static int generation;   // changed by every Forget, under the lock

        internal static void Forget() { lock (gate) { cached = null; generation++; } }
    }

    // Reads the states of SEVERAL targets side by side and says where the fault
    // most likely is. It is a hint from the pattern, not a proof: pinging cannot
    // tell a dead service from a firewall rule, and the sentence says so ("likely").
    internal static class Diagnosis
    {
        private const int MaxNames = 3;

        private static bool IsLoopback(IPAddress ip) => IPAddress.IsLoopback(ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip);

        // Private, loopback and link-local ranges: reachable without the Internet.
        public static bool IsLocal(IPAddress ip) => IsLinkScope(ip) || IsPrivateRange(ip);

        // Loopback and link-local addresses: on this PC or on its link by their very nature, whatever the cards say.
        private static bool IsLinkScope(IPAddress ip)
        {
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            if (IPAddress.IsLoopback(ip)) return true;
            if (ip.AddressFamily == AddressFamily.InterNetwork)
            {
                var b = ip.GetAddressBytes();
                return b[0] == 169 && b[1] == 254;
            }

            return ip.IsIPv6LinkLocal;
        }

        // The private ranges (10/8, 172.16/12, 192.168/16, fc00::/7) and the shared one (100.64/10: a provider's CGNAT, the peers of a
        // Tailscale VPN): an address of a network that is not on the Internet, but that is not necessarily the network of this PC - it can
        // be one behind the router, or at the far end of a VPN.
        private static bool IsPrivateRange(IPAddress ip)
        {
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            if (ip.AddressFamily == AddressFamily.InterNetwork)
            {
                var b = ip.GetAddressBytes();
                return b[0] == 10
                    || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                    || (b[0] == 192 && b[1] == 168)
                    || (b[0] == 100 && (b[1] & 0xC0) == 64);
            }

            return ip.IsIPv6UniqueLocal;
        }

        // A private address that the cards say is NOT on the link: its path (a router, a VPN) is not known, so a fault there is not a
        // fault of "a local device".
        private static bool IsRouted(Target t) => t.Ip is { } ip && t.NetworksKnown && !t.OnLink && IsPrivateRange(ip);

        // null = nothing useful to say (fewer than two targets have answered or timed out yet). The comparison of all the targets, then, on
        // their own lines, what the probes of one service (the targets of one host name) say side by side (see ServiceDiagnosis).
        public static string? For(IReadOnlyList<Target> all)
        {
            string? general = Compare(all);
            if (general is null) return null;

            var services = ServiceDiagnosis.For(all);
            if (services.Count == 0) return general;

            var shown = services.Take(ServiceDiagnosis.MaxServices).ToList();
            if (services.Count > shown.Count) shown.Add(Loc.T("dx.moreservices", services.Count - shown.Count));
            return general + "\n" + string.Join("\n", shown);
        }

        private static string? Compare(IReadOnlyList<Target> all)
        {
            // A loopback target (127.0.0.1, ::1) answers from this PC's own stack whatever its network card does: it proves nothing about
            // the link, the router or the Internet, and would make "Local targets answer" true with the cable unplugged. It is left
            // out of the comparison (the window still shows its state). So is an address of this PC's own cards (IsOwn): the system answers
            // a ping to it from its own stack too, and "the local target answers" would be said of the PC itself, not of a device on the link.
            var targets = all.Where(t => t.HasData && !t.IsOwn && !(t.Ip is { } ip && IsLoopback(ip))).ToList();
            int n = targets.Count;
            if (n < 2) return null;

            var down = targets.Where(t => t.State == HostState.Down).ToList();
            var slow = targets.Where(t => t.State == HostState.Degraded).ToList();

            if (down.Count == 0)
            {
                if (slow.Count == 0) return Loc.T("dx.allfine", n);
                if (slow.Count == n) return Loc.T("dx.allslow", n);
                return Loc.T("dx.someslow", Slow(slow), Loc.Count("dx.others.fine", n - slow.Count), Specific(slow.Count));
            }

            if (down.Count == n)
                // Possibilities, not a verdict: this PC, its link, or a path (or a fault) the targets share can each give this; the targets
                // may even be one device. Ruling the targets out would need independent ones and a check point that answers.
                return Loc.T("dx.alldown", n);

            // Some are down and EVERY other one is slow or losing packets: nothing answers well, whatever the target: that points at what they
            // share (this PC's link, the path), not at the one that is down. (It used to say that the others "answer".)
            if (slow.Count > 0 && down.Count + slow.Count == n)
                return Loc.Count("dx.mixed", down.Count, n, Loc.Count("dx.mixed.other", slow.Count));

            // Local: a link-local address, or one in the network of this PC's own cards (a global address on the LAN), or a private
            // address when the cards could not say otherwise. A private address of a network the cards are NOT in (behind a router, at the
            // far end of a VPN) is neither local nor Internet: its path is unknown, so it is in neither list and a fault there is not
            // put on "a local device" (the general sentence says "that target or its path").
            var local = targets.Where(t => t.Ip is not null && !IsRouted(t) && (t.OnLink || IsLocal(t.Ip))).ToList();
            var remote = targets.Where(t => t.Ip is not null && !IsRouted(t) && !(t.OnLink || IsLocal(t.Ip))).ToList();

            // A target whose address is not known (a local name that does not resolve, "nas.local") is neither local nor Internet:
            // counting it as Internet would blame the router or the link for a device that may be off. Without an address for
            // every target the local / Internet reading is not made, and the general sentence below is used.
            bool allKnown = targets.All(t => t.Ip is not null);
            // Nor when a routed target is down or slow: the sentence would only speak of the two sides and leave that one out.
            bool routedFine = targets.All(t => !IsRouted(t) || t.State == HostState.Up);
            if (allKnown && routedFine && local.Count > 0 && remote.Count > 0)
            {
                // The number follows the targets, as everywhere else in this file: one router is "the local target", not "the local ones".
                // The ones that "answer" may be slow or losing packets: that is said too, or the sentence would blame one side only.
                if (local.All(t => t.State != HostState.Down) && remote.All(t => t.State == HostState.Down))
                {
                    var slowLocal = local.Where(t => t.State == HostState.Degraded).ToList();
                    return Loc.T("dx.wan", Loc.Count("dx.wan.local", local.Count), Loc.Count("dx.wan.remote", remote.Count))
                        + (slowLocal.Count == 0 ? "" : Loc.T("dx.wan.slow", Slow(slowLocal)));
                }

                if (local.All(t => t.State == HostState.Down) && remote.All(t => t.State != HostState.Down))
                {
                    var slowRemote = remote.Where(t => t.State == HostState.Degraded).ToList();
                    return Loc.T("dx.lan", Loc.Count("dx.lan.remote", remote.Count), Loc.Count("dx.lan.local", local.Count))
                        + (slowRemote.Count == 0 ? "" : Loc.T("dx.lan.slow", Slow(slowRemote)));
                }
            }

            // Slow ones among the rest are said, not counted as answering normally.
            if (slow.Count > 0)
                return Loc.T("dx.only.slow", OnlyDown(down), Slow(slow), Loc.Count("dx.others.answer", n - down.Count - slow.Count), Specific(down.Count + slow.Count));

            return Loc.T("dx.only", OnlyDown(down), Loc.Count("dx.others.answer", n - down.Count), Specific(down.Count));
        }

        // "that target or its path" / "those targets or their paths": the possessive follows the number too.
        private static string Specific(int count) => Loc.Count("dx.specific", count);

        // "a is slow or losing packets", "a, b are slow or losing packets": the verb follows the number of names.
        private static string Slow(List<Target> list) => Loc.Count("dx.slow", list.Count, Names(list));
        private static string OnlyDown(List<Target> list) => Loc.Count("dx.onlydown", list.Count, Names(list));

        private static string Names(List<Target> list)
        {
            string text = string.Join(", ", list.Take(MaxNames).Select(t => t.Name));
            return list.Count > MaxNames ? text + $" +{list.Count - MaxNames}" : text;
        }
    }

    // One colour per host on the comparison graph. Okabe-Ito colours that stay
    // apart for the common colour-blindness types, all at least 3:1 on the graph's
    // 40,40,40 background; they repeat after six hosts, so the legend carries the names.
    internal static class HostPalette
    {
        private static readonly Color[] Colors =
        {
            Color.FromArgb(86, 180, 233),   // sky blue
            Color.FromArgb(230, 159, 0),    // orange
            Color.FromArgb(0, 158, 115),    // bluish green
            Color.FromArgb(240, 228, 66),   // yellow
            Color.FromArgb(204, 121, 167),  // reddish purple
            Color.FromArgb(213, 94, 0),     // vermillion
        };

        public static int Count => Colors.Length;

        public static Color ColorFor(int index) => Colors[((index % Colors.Length) + Colors.Length) % Colors.Length];
    }
}
