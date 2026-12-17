using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace PingTool
{
    // Why a ping failed. Short fits the big result label (about 8 characters
    // at 32 pt), Detail is the full sentence for the tooltip and the CSV log.
    internal sealed record PingFailure(string Short, string Detail)
    {
        public static readonly PingFailure Timeout = new("Timeout", "No reply within the timeout");

        // family = the address family of the target, when known: status 11004 means two different
        // things depending on it (see ProtocolOrProhibited).
        public static PingFailure From(IPStatus status, AddressFamily? family = null) => status switch
        {
            IPStatus.TimedOut => Timeout,
            IPStatus.DestinationNetworkUnreachable => new("No route", "Destination network unreachable"),
            IPStatus.DestinationHostUnreachable => new("Unreach", "Destination host unreachable"),
            IPStatus.DestinationUnreachable => new("Unreach", "Destination unreachable"),
            IPStatus.DestinationProtocolUnreachable => ProtocolOrProhibited(family),
            IPStatus.DestinationPortUnreachable => new("Refused", "Destination port unreachable"),
            IPStatus.DestinationScopeMismatch => new("Bad dest", "Source and destination address scopes do not match"),
            IPStatus.BadDestination => new("Bad dest", "Bad destination address"),
            IPStatus.PacketTooBig => new("Too big", "Packet too big for the path: lower the packet size"),
            // ICMP "Time Exceeded" has two causes. .NET names them apart for IPv4: the TTL ran out on
            // the way, or the fragments of a packet did not all arrive in time (a different problem:
            // nothing to do with the number of hops).
            IPStatus.TtlExpired => new("TTL", "TTL expired in transit"),
            IPStatus.TtlReassemblyTimeExceeded
                => new("Frag", "Fragment reassembly time exceeded: the pieces of the packet did not all arrive in time (not a hop-count problem)"),
            // The IPv6 status covers both causes without saying which; the TTL is the usual one.
            IPStatus.TimeExceeded
                => new("TTL", "Time exceeded in transit: usually the TTL (hop limit) ran out; this status can also mean a fragment-reassembly timeout"),
            // The status only says the network resources were not enough: this computer's own as well as a device's on the way. Naming
            // "the path" sent users to look at routers for what is often their own machine.
            IPStatus.NoResources => new("Busy", "Not enough network resources to carry the probe. The status does not say whether they ran short on this computer or on the way."),
            // Source Quench can come from ANY router on the way, not only from the host that was pinged.
            // It is also obsolete (RFC 6633): seeing it at all is unusual.
            IPStatus.SourceQuench => new("Busy", "A router on the path, or the destination, asked the sender to slow down (ICMP source quench, obsolete). The host you pinged is not necessarily the one that asked."),
            // These two are not ICMP messages from the network: the system reports them about the probe itself. Called "ICMP error" they
            // would send the person to look at the network for what the computer says about its own adapter, or says nothing about.
            IPStatus.HardwareError => new("HW error", "The system reported a hardware error for the probe (the network adapter or its driver): this is not an answer from the network."),
            IPStatus.Unknown => new("Unknown", "The system gave no reason for the failure of the probe (status Unknown): this is not an answer from the network."),
            _ => new("Error", "ICMP error: " + status),
        };

        // .NET gives ONE status code (11004, named both DestinationProtocolUnreachable and
        // DestinationProhibited) to two different errors: ICMPv4 "protocol unreachable" (the host
        // does not implement the protocol: not a filtering rule at all) and ICMPv6 "communication
        // administratively prohibited" (a filtering rule). Saying "refused" for both pointed IPv4
        // users at a firewall that is not the cause. The address family tells them apart.
        private static PingFailure ProtocolOrProhibited(AddressFamily? family) => family switch
        {
            AddressFamily.InterNetwork
                => new("No proto", "The destination host does not support the protocol (ICMP protocol unreachable). This is not a filtering rule."),
            AddressFamily.InterNetworkV6
                => new("Blocked", "Communication with the destination is administratively prohibited: a filtering rule is in the way."),
            _ => new("Rejected", "The destination reports the protocol as unreachable or the traffic as prohibited (one status code covers both): either the host does not support the protocol (IPv4, not a filtering rule) or a filtering rule is in the way (IPv6). The address family is not known here: find out whether the target is reached over IPv4 or IPv6 to tell which."),
        };

        // The first exception of type T in what was thrown: the exception itself, then its InnerException, and theirs, also through an
        // AggregateException (a task that failed), the nearest first. The component that threw may wrap the error that explains it by
        // any number of layers (the HTTP layer, a stream, a task), and looking at the first only called a refused connection "Error".
        // Bounded: the search looks at 64 exceptions at most, so that a chain of any length (or one that came back on itself) ends.
        internal static T? Find<T>(Exception ex) where T : Exception
        {
            var queue = new Queue<Exception>();
            queue.Enqueue(ex);
            for (int looked = 0; queue.Count > 0 && looked < 64; looked++)
            {
                var current = queue.Dequeue();
                if (current is T found) return found;
                if (current is AggregateException aggregate) foreach (var inner in aggregate.InnerExceptions) queue.Enqueue(inner);
                else if (current.InnerException is { } next) queue.Enqueue(next);
            }

            return null;
        }

        public static PingFailure From(Exception ex)
        {
            // Ping wraps the socket error that explains it.
            var socket = Find<SocketException>(ex);
            return socket?.SocketErrorCode switch
            {
                SocketError.HostNotFound
                    => new("No host", "Name could not be resolved"),
                // The name EXISTS but has no address of the kind asked for (no IPv6 record, say): calling it "no host" would send the
                // user to correct a good name.
                SocketError.NoData
                    => new("No addr", "The name exists but has no address of the requested type (for example no IPv6 record)"),
                // A passing failure of the DNS server, not a wrong name: say so, or the user "fixes" a good name.
                SocketError.TryAgain
                    => new("DNS fail", "The DNS server failed for the moment (temporary): the name may be right, try again"),
                // The same two words as the ICMP statuses above, so one fault has one label whether it came as an
                // exception or as a reply (the big label and the CSV can then be filtered on it).
                // The text says the fault once, in English, with the system's error NUMBER (the same on every language of Windows): the
                // message of the system is in the language of the machine, said the same fault twice, and made the CSV vary from PC to PC.
                SocketError.NetworkUnreachable
                    => new("No route", "Destination network unreachable (system error " + socket.ErrorCode.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")"),
                SocketError.HostUnreachable
                    => new("Unreach", "Destination host unreachable (system error " + socket.ErrorCode.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")"),
                SocketError.ConnectionRefused
                    => new("Refused", "Connection refused: usually nothing is listening on that port, but a firewall or another rule that rejects the connection actively gives the same answer"),
                SocketError.TimedOut => Timeout,
                SocketError.ConnectionReset
                    => new("Reset", "The connection was closed by the other side"),
                // Aborted is the OTHER direction: the software of THIS computer (a firewall, an antivirus, a time limit of its own, a
                // network change) cut the connection. Saying "the other side closed it" would send the user to the wrong machine.
                SocketError.ConnectionAborted
                    => new("Aborted", "The connection was aborted on this computer (its software or network settings), not necessarily by the other side"),
                // A deadline that ran out is a Timeout whether the socket reported it or the HTTP layer did (a request that exceeds
                // HttpClient.Timeout is a TaskCanceledException WITH a TimeoutException inside). A bare cancellation is not one:
                // that is somebody pressing Stop.
                _ when Find<TimeoutException>(ex) is not null => Timeout,
                // The callers filter Stop out before they get here (ProbeRunner.RunAsync rethrows it, StartPinging and the headless loop
                // catch it). One that still arrives is named for what it is, not shown as a fault of the network named "Error".
                _ when ex is OperationCanceledException => new("Stopped", "The probe was cancelled before it finished (Stop or close), not a failure of the host"),
                // The parameter that was refused says which setting is wrong (Ping.SendPingAsync checks its buffer and its timeout as well as
                // the name): calling every one of them an address sent the user to correct an address that was right.
                _ when ex is ArgumentException { ParamName: "buffer" } => new("Bad size", "Invalid packet size: " + ex.Message),
                _ when ex is ArgumentException { ParamName: "timeout" } => new("Bad time", "Invalid timeout: " + ex.Message),
                _ when ex is ArgumentException { ParamName: "hostNameOrAddress" or "hostName" or "hostname" or "host" or "address" or "addresses" or "ipString" or "unicode" or "requestUri" }
                    => new("Bad addr", "Invalid address: " + ex.Message),   // "unicode": a name that IdnMapping refuses
                _ when ex is ArgumentException => new("Bad arg", "Invalid setting: " + ex.Message),
                // Raised by SslStream itself, or wrapped by the HTTP layer: both levels, as for the socket error above. When Windows refused the
                // negotiation the message only says "see inner exception": the number of that one is the cause (in hexadecimal, as the errors
                // of the Windows security layer are documented: 0x80090331 = no TLS version or cipher in common).
                _ when Find<System.Security.Authentication.AuthenticationException>(ex) is { } tls
                    => new("TLS", "The secure connection could not be set up: " + tls.Message
                        + (Find<System.ComponentModel.Win32Exception>(tls) is { } cause
                            ? " (system error 0x" + cause.NativeErrorCode.ToString("X8", System.Globalization.CultureInfo.InvariantCulture) + ")" : "")),
                // A socket error with no sentence of its own above: its NAME (the same in every language) and the system's NUMBER, not the
                // message of the system, which is in the language of the machine and made the CSV vary from one PC to another (as for the two
                // unreachable cases above). The other exceptions are the runtime's, whose messages are English.
                _ when socket is not null
                    => new("Error", "Network error " + socket.SocketErrorCode + " (system error " + socket.ErrorCode.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")"),
                _ when Find<System.ComponentModel.Win32Exception>(ex) is { } system
                    => new("Error", "System error " + system.NativeErrorCode.ToString(System.Globalization.CultureInfo.InvariantCulture) + " (" + system.GetType().Name + ")"),
                _ => new("Error", ex.InnerException?.Message ?? ex.Message),
            };
        }
    }
}
