using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace PingTool
{
    internal enum PacketAnswer { Ok, TooBig, None }

    // NoAnswer = the target does not answer a small ping either. Full = the largest packet the card allows passes. TooBig = something on the
    // way said so. Silent = the large ones get no answer at all. Unstable = the same size passed and did not: nothing to conclude.
    internal enum PacketOutcome { NoAnswer, Full, TooBig, Silent, Unstable }

    // Sizes are those of whole IPv4 packets (the MTU), not of the data of a ping. No name and no address but that of who refused, which the
    // report does not show.
    internal sealed record PacketSizeResult(PacketOutcome Outcome, int Largest, int CardMtu, DateTimeOffset Time, IPAddress? RefusedBy = null)
    {
        public string Describe(string target, string card) => Outcome switch
        {
            PacketOutcome.NoAnswer => Loc.T("ps.noanswer", target),
            PacketOutcome.Full => Loc.T("ps.full", target, Largest, card),
            PacketOutcome.TooBig => Loc.T("ps.toobig", target, Largest, card, CardMtu),
            PacketOutcome.Silent => Loc.T("ps.silent", target, Largest, card, CardMtu),
            _ => Loc.T("ps.unstable", target),
        };
    }

    // One ping that must not be fragmented, with this many bytes of data.
    internal delegate Task<(PacketAnswer Answer, IPAddress? From)> PacketProbe(int data, CancellationToken token);

    // "The pings are fine but the pages hang": the largest packet that reaches a target in one piece, found by halving. IPv4 only: over IPv6
    // Windows itself cuts a ping that is too large, and the answer would say nothing about the way.
    internal static class PacketSizeTest
    {
        public const int Headers = 28;         // IPv4 (20) and ICMP (8), around the data of a ping
        public const int Smallest = 68;        // every IPv4 link carries that much
        public const int DefaultMtu = 1500;    // Ethernet and Wi-Fi: when the card does not say
        public const int Tries = 3;            // a size with no answer is sent that many times: one lost ping is not a limit
        public const int TimeoutMs = 1500;

        public static PacketProbe WindowsProbe(IPAddress target) => async (data, token) =>
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(target, TimeSpan.FromMilliseconds(TimeoutMs), new byte[data], new PingOptions(128, dontFragment: true), token);
            return (reply.Status switch { IPStatus.Success => PacketAnswer.Ok, IPStatus.PacketTooBig => PacketAnswer.TooBig, _ => PacketAnswer.None }, reply.Address);
        };

        // progress: each size asked and what came back, in packet bytes.
        public static async Task<PacketSizeResult> RunAsync(PacketProbe probe, int cardMtu, Action<int, PacketAnswer> progress, CancellationToken token)
        {
            IPAddress? from = null;
            async Task<PacketAnswer> Ask(int size)
            {
                var answer = PacketAnswer.None;
                for (int i = 0; i < Tries && answer == PacketAnswer.None; i++)
                {
                    token.ThrowIfCancellationRequested();
                    (answer, var who) = await probe(size - Headers, token);
                    if (answer == PacketAnswer.TooBig) from = who;
                }

                progress(size, answer);
                return answer;
            }

            PacketSizeResult Result(PacketOutcome outcome, int largest, IPAddress? by = null) => new(outcome, largest, cardMtu, DateTimeOffset.Now, by);

            if (await Ask(Smallest) != PacketAnswer.Ok) return Result(PacketOutcome.NoAnswer, 0);
            int passes = Smallest, refused = Math.Clamp(cardMtu, Smallest + 1, Limits.PacketSize.Max + Headers);
            var why = await Ask(refused);
            if (why == PacketAnswer.Ok) return Result(PacketOutcome.Full, refused);

            while (refused - passes > 1)
            {
                int middle = (passes + refused) / 2;
                var answer = await Ask(middle);
                if (answer == PacketAnswer.Ok) passes = middle; else (refused, why) = (middle, answer);
            }

            if (why == PacketAnswer.TooBig) return Result(PacketOutcome.TooBig, passes, from);

            // A silence is only a limit if it comes back: the size that passed still passes, the next one still does not.
            return await Ask(passes) == PacketAnswer.Ok && await Ask(refused) != PacketAnswer.Ok
                ? Result(PacketOutcome.Silent, passes) : Result(PacketOutcome.Unstable, passes);
        }

        // The card that the packets to this address leave by, and its MTU; null when it cannot be told.
        public static (string Name, int Mtu)? CardFor(IPAddress target)
        {
            try
            {
                if (CardTo(target) is not { } card) return null;
                int mtu = card.GetIPProperties().GetIPv4Properties().Mtu;
                return mtu > Smallest ? (card.Name, mtu) : null;
            }
            catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException) { return null; }
        }

        // The card that the packets to this IPv4 address leave by; null when it cannot be told.
        public static NetworkInterface? CardTo(IPAddress target)
        {
            try
            {
                using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                socket.Connect(target, 9);   // UDP: nothing is sent, the route is chosen
                var local = ((IPEndPoint)socket.LocalEndPoint!).Address;
                return NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(card => card.GetIPProperties().UnicastAddresses.Any(a => a.Address.Equals(local)));
            }
            catch (Exception ex) when (ex is SocketException or NetworkInformationException or PlatformNotSupportedException) { return null; }
        }

        // The IPv4 address to test: that of the session, or the one its name also has; null when there is none.
        public static async Task<IPAddress?> Ipv4Of(string host, IPAddress known, CancellationToken token)
        {
            if (known.AddressFamily == AddressFamily.InterNetwork) return known;
            if (host.Length == 0 || IPAddress.TryParse(host, out _)) return null;
            try { return (await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, token)).FirstOrDefault(); }
            catch (SocketException) { return null; }
        }
    }
}
