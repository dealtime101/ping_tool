using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;

namespace PingTool
{
    internal enum LoadKind { Idle, Download, Upload }

    // The pings to one address during one phase. Median and P95 = of the replies (null with none); the loss is told apart.
    internal sealed record LoadFigures(int Sent, int Lost, double? Median, double? P95)
    {
        public double LossPercent => Sent == 0 ? 0 : 100.0 * Lost / Sent;

        public static LoadFigures Of(IReadOnlyList<long?> pings)
        {
            var ok = pings.OfType<long>().Order().ToList();
            double? Rank(double p) => ok.Count == 0 ? null : ok[Math.Max(0, (int)Math.Ceiling(p * ok.Count - 1e-9) - 1)];   // nearest rank, as RecentStats
            return new LoadFigures(pings.Count, pings.Count - ok.Count, Rank(0.5), Rank(0.95));
        }
    }

    // Gateway = null when there is none. Error = why the load stopped before its end, if it did.
    internal sealed record LoadPhase(LoadKind Kind, LoadFigures? Gateway, LoadFigures Internet, long Bytes, TimeSpan Elapsed, string? Error)
    {
        public double Mbps => Elapsed.TotalSeconds <= 0 ? 0 : Bytes * 8 / 1e6 / Elapsed.TotalSeconds;
    }

    // DownloadUrl, UploadUrl: blank = that phase is not run. "{bytes}" in an address becomes the size asked for.
    internal sealed record LoadOptions(string DownloadUrl, string UploadUrl, long MaxBytes, IPAddress? Gateway, IPAddress Internet);

    // The latency of the line at rest, then while it is full, one way and the other: a line that is excellent at rest and unusable during an
    // upload has a queue that fills up (most often in the router), which no measure of a quiet line shows.
    internal static class LoadTest
    {
        public const string DefaultDownload = "https://speed.cloudflare.com/__down?bytes={bytes}", DefaultUpload = "https://speed.cloudflare.com/__up";
        public const int Connections = 4, MinPings = 20;
        private const long MaxChunk = 25_000_000;
        internal const double Noticeable = 30;
        private const double Strong = 100, LossPoints = 2;   // ms added to the median; points of loss added

        internal static TimeSpan PhaseLength = TimeSpan.FromSeconds(10);   // at most; only a test changes it
        private static readonly TimeSpan Every = TimeSpan.FromMilliseconds(100);
        private const int PingTimeoutMs = 2000;

        // A seam for the tests: the time of one ping, null when it is lost.
        internal static Func<IPAddress, Task<long?>> PingOnce = async address =>
        {
            try
            {
                using var ping = new Ping();
                var reply = await ping.SendPingAsync(address, PingTimeoutMs);
                return reply.Status == IPStatus.Success ? reply.RoundtripTime : null;
            }
            catch (PingException) { return null; }
        };

        public static bool TryUrl(string text, out string url)
        {
            url = text.Trim();
            return url.Length == 0 || Uri.TryCreate(url.Replace("{bytes}", "1", StringComparison.Ordinal), UriKind.Absolute, out var u) && u.Scheme is "http" or "https";
        }

        // loading: told true when the line begins to be filled and false when it no longer is, whatever happens in between.
        public static async Task<List<LoadPhase>> RunAsync(LoadOptions o, Action<LoadPhase> done, Action<bool> loading, CancellationToken token)
        {
            var phases = new List<LoadPhase>();
            async Task Run(LoadKind kind, string url)
            {
                var phase = await PhaseAsync(kind, url, o, token);
                phases.Add(phase);
                done(phase);
            }

            await Run(LoadKind.Idle, "");
            loading(true);
            try
            {
                if (o.DownloadUrl.Length > 0) await Run(LoadKind.Download, o.DownloadUrl);
                if (o.UploadUrl.Length > 0) await Run(LoadKind.Upload, o.UploadUrl);
            }
            finally { loading(false); }

            return phases;
        }

        private static async Task<LoadPhase> PhaseAsync(LoadKind kind, string url, LoadOptions o, CancellationToken token)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(PhaseLength);
            var clock = Stopwatch.StartNew();
            var load = kind == LoadKind.Idle ? RestAsync(limit.Token) : FillAsync(kind, url, o.MaxBytes, limit.Token);

            // One ping to each every 100 ms, without waiting for the one before: a full queue can hold a reply longer than that.
            var gateway = new List<Task<long?>>();
            var internet = new List<Task<long?>>();
            while (!load.IsCompleted)
            {
                if (o.Gateway is not null) gateway.Add(PingOnce(o.Gateway));
                internet.Add(PingOnce(o.Internet));
                await Task.WhenAny(load, Task.Delay(Every, CancellationToken.None));
            }

            var (bytes, error) = await load;
            var elapsed = clock.Elapsed;
            var g = await Task.WhenAll(gateway);
            var i = await Task.WhenAll(internet);
            token.ThrowIfCancellationRequested();
            return new LoadPhase(kind, o.Gateway is null ? null : LoadFigures.Of(g), LoadFigures.Of(i), bytes, elapsed, error);
        }

        private static async Task<(long, string?)> RestAsync(CancellationToken token)
        {
            try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
            catch (OperationCanceledException) { }
            return (0, null);
        }

        // Several connections share one budget of bytes, taken from it BEFORE they are asked for, so the volume announced is kept. To the
        // byte with "{bytes}"; with the address of a plain file, what the server had already sent when the reading stops comes on top.
        private static async Task<(long, string?)> FillAsync(LoadKind kind, string url, long budget, CancellationToken token)
        {
            long left = budget, moved = 0, chunk = Math.Min(MaxChunk, (budget + Connections - 1) / Connections);
            string? error = null;
            var gate = new object();
            long Take() { lock (gate) { long n = Math.Min(chunk, left); left -= n; return n; } }
            void GiveBack(long n) { lock (gate) left += n; }
            void Count(int n) => Interlocked.Add(ref moved, n);

            using var http = new HttpClient(new SocketsHttpHandler { MaxConnectionsPerServer = Connections }) { Timeout = Timeout.InfiniteTimeSpan };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("PingTool/" + AppVersion.Number);

            async Task Worker()
            {
                try
                {
                    while (Take() is > 0 and var size)
                    {
                        string address = url.Replace("{bytes}", size.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
                        using var request = new HttpRequestMessage(kind == LoadKind.Upload ? HttpMethod.Post : HttpMethod.Get, address);
                        if (kind == LoadKind.Upload) request.Content = new Filler(size, Count);
                        using var reply = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
                        if (!reply.IsSuccessStatusCode) { error ??= "HTTP " + ((int)reply.StatusCode).ToString(CultureInfo.InvariantCulture); return; }
                        if (kind == LoadKind.Upload) continue;

                        await using var body = await reply.Content.ReadAsStreamAsync(token);
                        var buffer = new byte[65536];
                        long rest = size;
                        while (rest > 0)
                        {
                            int n = await body.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, rest)), token);
                            if (n == 0) break;
                            rest -= n;
                            Count(n);
                        }

                        if (rest == size) { error ??= Loc.T("lt.empty"); return; }   // asking again for nothing would go on for the whole phase
                        GiveBack(rest);   // a file smaller than the part asked for: the next turn takes it again
                    }
                }
                catch (OperationCanceledException) { }   // the time of the phase is over, or the person stopped
                catch (Exception ex) when (ex is HttpRequestException or IOException) { if (!token.IsCancellationRequested) error ??= ex.GetBaseException().Message; }
            }

            await Task.WhenAll(Enumerable.Range(0, Connections).Select(_ => Task.Run(Worker, CancellationToken.None)));
            return (Interlocked.Read(ref moved), error);
        }

        // Bytes that do not compress, written as they are sent.
        private sealed class Filler(long size, Action<int> count) : HttpContent
        {
            protected override bool TryComputeLength(out long length) { length = size; return true; }

            protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => SerializeToStreamAsync(stream, context, CancellationToken.None);

            protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken token)
            {
                var block = new byte[65536];
                Random.Shared.NextBytes(block);
                for (long rest = size; rest > 0;)
                {
                    int n = (int)Math.Min(block.Length, rest);
                    await stream.WriteAsync(block.AsMemory(0, n), token);
                    rest -= n;
                    count(n);
                }
            }
        }

        // What the phases say, one sentence or two for each direction. A hint: the thresholds are those of a call that starts to suffer.
        // router: what the person read in the settings of the router (null = nothing said); it adds what that setting explains.
        public static string Verdict(IReadOnlyList<LoadPhase> phases, CultureInfo c, RouterSetup? router = null)
        {
            var idle = phases.First(p => p.Kind == LoadKind.Idle);
            var lines = new List<string>();
            foreach (var p in phases.Where(p => p.Kind != LoadKind.Idle))
            {
                string name = Loc.T(p.Kind == LoadKind.Download ? "lt.download" : "lt.upload");
                string N(double? v) => v is double d ? d.ToString("0", c) : "-";
                if (p.Error is not null && (p.Bytes == 0 || p.Internet.Sent < MinPings)) { lines.Add(Loc.T("lt.v.failed", name, p.Error)); continue; }
                if (p.Internet.Sent < MinPings) { lines.Add(Loc.T("lt.v.short", name, p.Internet.Sent, MinPings)); continue; }
                if (idle.Internet.Median is not double rest) { lines.Add(Loc.T("lt.v.noanswer", name)); continue; }

                // Nothing came back while the line was full, though it did at rest: the worst there is, and there is no median to say it.
                double rise = p.Internet.Median is double m ? m - rest : double.PositiveInfinity;
                double lost = p.Internet.LossPercent - idle.Internet.LossPercent;
                string level = rise >= Strong ? "lt.v.strong" : rise >= Noticeable || lost >= LossPoints ? "lt.v.some" : "lt.v.good";
                string text = Loc.T(level, name, N(rest), N(p.Internet.Median), N(p.Internet.P95), Availability.FormatLoss(p.Internet.LossPercent, c), p.Mbps.ToString("0.#", c));

                // The router seen through the same card: late too, the wait begins before it.
                if (level != "lt.v.good" && rise >= Noticeable && idle.Gateway?.Median is double near && p.Gateway?.Median is double far)
                    text += " " + Loc.T(far - near >= Math.Min(rise, 1000) / 2 ? "lt.v.local" : "lt.v.line");
                if (router?.Explain(p.Kind == LoadKind.Download ? router.DownMbps : router.UpMbps, p.Mbps, rise >= Noticeable, c) is { } said) text += " " + said;
                lines.Add(text);
            }

            return string.Join("\n", lines);
        }
    }

    // The QoS of the router as the person reads it in its settings: PingTool never connects to the router and changes nothing in it
    // (no common interface across makes and models, and it would take the router's password). From NetworkAnalyzer.
    internal enum RouterQos { Unknown, Off, Priority, Limit, Sqm }

    // DownMbps, UpMbps: the rates typed in the router for the line (null = none); they count with Limit and Sqm only.
    internal sealed record RouterSetup(RouterQos Qos, double? DownMbps, double? UpMbps)
    {
        // A limit 10 % over what went through limits nothing; one under 85 % of it costs speed for little; 90 % is the usual advice.
        private const double NoEffect = 1.1, Exceeded = 1.15, Low = 0.5, Below = 0.85, Advised = 0.9;

        // One direction: limit = the rate typed for it, measured = what the load got through, slowed = the latency rose under the load.
        public string? Explain(double? limit, double measured, bool slowed, CultureInfo c)
        {
            string M(double v) => v.ToString("0.#", c);
            string advice = M(Advised * measured);
            if (Qos is RouterQos.Limit or RouterQos.Sqm && limit is double l && l > 0 && measured > 0)
            {
                double ratio = l / measured;
                if (ratio is >= 800 and <= 1200 || ratio is >= 0.0008 and <= 0.0012) return Loc.T("rq.unit", M(l), M(measured));
                if (measured > Exceeded * l) return Loc.T("rq.exceeded", M(measured), M(l));
                if (ratio >= NoEffect) return Loc.T(slowed ? "rq.noeffect.slow" : "rq.noeffect", M(l), M(measured), advice);
                if (ratio < Low) return Loc.T("rq.toolow", M(l), M(measured));
                if (ratio < Below) return Loc.T("rq.below", M(l), (ratio * 100).ToString("0", c));
                return slowed ? Loc.T("rq.ok.slow", M(l)) : Loc.T("rq.ok", M(l));
            }

            if (!slowed) return null;
            return Qos switch
            {
                RouterQos.Off => Loc.T("rq.off", advice),
                RouterQos.Priority => Loc.T("rq.priority", advice),
                RouterQos.Unknown => null,
                _ => Loc.T("rq.nolimit", advice),   // limit or SQM without a rate for this direction
            };
        }
    }
}
