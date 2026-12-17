namespace PingTool
{
    // THE rule for "the same target": scheme and host (or whole address, for a ping, tcp:// or dns:// target) ignore the case,
    // the user information, the path and the query of an http(s) URL do not: https://site/Status and https://site/status can be two
    // resources (PIN461.89, .153, .180), and a password is not its lower-case self (PIN507.118).
    internal sealed class TargetKey : IEqualityComparer<string>
    {
        public static readonly TargetKey Comparer = new();

        // Where the host of an http(s) address ends: built once (the key is computed for every comparison of two addresses), not a new
        // array at each call.
        private static readonly System.Buffers.SearchValues<char> HostEnd = System.Buffers.SearchValues.Create("/?#");

        public static string Of(string? address)
        {
            string text = (address ?? "").Trim();
            int sep = text.IndexOf("://", StringComparison.Ordinal);
            if (sep < 0) return text.ToLowerInvariant();

            string scheme = text[..sep].ToLowerInvariant();
            if (scheme is not ("http" or "https")) return (text.EndsWith('#') ? text[..^1] : text).ToLowerInvariant();   // a "#" alone: see below

            string rest = text[(sep + 3)..];
            int end = rest.AsSpan().IndexOfAny(HostEnd);
            string authority = end < 0 ? rest : rest[..end], tail = end < 0 ? "" : rest[end..];
            // What follows the "#" is how the target is probed (#family=4 and #family=6 are two targets), so it stays in the key. A "#" with
            // nothing after it says nothing: the same target as without it.
            if (tail.Length > 0 && tail.IndexOf('#') == tail.Length - 1) tail = tail[..^1];
            // The authority is [user[:password]@]host[:port]: only the host (and the port, which has no letters worth the name) ignores the
            // case. A user name or a password is case-sensitive: "user:Secret@" is not "user:secret@". The last "@"
            // ends the user information (a password may hold an unencoded one; the path and the query, after it, never count).
            int at = authority.LastIndexOf('@');
            string userInfo = at < 0 ? "" : authority[..(at + 1)], host = at < 0 ? authority : authority[(at + 1)..];
            // The port of the scheme, written out, is the port it has anyway: https://site:443/x is https://site/x, http://site:80/x is
            // http://site/x (only that pair: :80 on https is another port). The colon must belong to a port, not to an IPv6 address.
            string defaultPort = scheme == "https" ? ":443" : ":80";
            if (host.Length > defaultPort.Length && host.EndsWith(defaultPort, StringComparison.Ordinal) && host[^(defaultPort.Length + 1)] != ':')
                host = host[..^defaultPort.Length];
            // An address with a host and nothing after it IS the root: https://site, https://site/ and https://site?x=1 / https://site/?x=1
            // are the same resource, and typing one next to the other must not make two targets with two histories. The path starts with
            // "/" in the key, whichever way it was written (a query or a fragment right after the host gets it in front).
            if (host.Length > 0 && (tail.Length == 0 || tail[0] != '/')) tail = "/" + tail;
            return scheme + "://" + userInfo + host.ToLowerInvariant() + tail;
        }

        public bool Equals(string? a, string? b) => string.Equals(Of(a), Of(b), StringComparison.Ordinal);

        public int GetHashCode(string address) => Of(address).GetHashCode();

        public static bool Same(string? a, string? b) => Comparer.Equals(a, b);
    }
}
