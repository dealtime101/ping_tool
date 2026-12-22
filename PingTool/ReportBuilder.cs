using System.Globalization;
using System.Net;
using System.Text;

namespace PingTool
{
    internal sealed record HostReport(string Address, string IpText, HostState State, long Sent, long Lost,
        double? LossPercent, double? Min, double? Avg, double? Max, double? Jitter, IReadOnlyList<long> History,
        // Pings sent and lost per clock hour, for the hour-by-day grid (null = not recorded).
        IReadOnlyList<HourCell>? Hours = null,
        // The name the user gave the target and the limits it ran with, when they are not the defaults (see TargetOptions).
        string? Label = null, string? Limits = null,
        // A warning the last probe came with although it succeeded (a certificate about to expire).
        string? Notice = null,
        // The voice quality (MOS) of the last RecentStats.Window pings, as the window shows it; null with no reply.
        double? Mos = null,
        // The service the user declared for the target, when there is one (named in the diagnosis lines: see ServiceDiagnosis).
        string? Service = null,
        // Each router on the way, when the target was followed hop by hop (see RouteWatch).
        RouteFigures? Route = null,
        // The first and the last ping measured (null = not recorded): whether it can witness a moment (see FaultSides).
        DateTimeOffset? FirstPing = null, DateTimeOffset? LastPing = null,
        // The largest packet that reaches it, when that was tested (see PacketSizeTest).
        PacketSizeResult? Packet = null);

    // The probe settings a run was STARTED with: the boxes can be changed after Stop, and a report must describe the measures it holds.
    internal sealed record RunSettings(int IntervalMs, int TimeoutMs, int PacketSize, int DegradedLatencyMs, int DegradedLossPercent, int DownAfter, double DegradedMos = 0);

    internal sealed record ReportData(DateTimeOffset GeneratedAt, DateTimeOffset RunStart, string Machine, string Version,
        int IntervalMs, int TimeoutMs, int PacketSize, int DegradedLatencyMs, int DegradedLossPercent,
        IReadOnlyList<HostReport> Hosts, string? Diagnosis, string IncidentSummary, IReadOnlyList<Incident> Incidents,
        // A report rebuilt from log files (see LogReplay): the period ends at the last ping of the log (not "now"), and what a log
        // does not record - the probe settings, the computer, the limits used - is not invented.
        bool FromLogFile = false, DateTimeOffset? PeriodEnd = null,
        // Changes of the PC's own network during the period (Wi-Fi, VPN, adapter, address, gateway).
        IReadOnlyList<NetworkEvent>? NetworkEvents = null,
        // Consecutive failed pings after which a host was reported down (the default when a log does not record it).
        int DownAfter = HostMonitor.DefaultDownAfter,
        // "MOS below" limit the run had (0 = none).
        double DegradedMos = 0,
        // What the sender hid (see ReportAnonymizer), said in the report so that "target-1" is not taken for a name that was typed.
        string? MaskedNote = null,
        // The likely side of each incident, in their order (see FaultSides); null = worked out by the report. ReportAnonymizer fills it, as it
        // cannot be worked out once the addresses are hidden.
        IReadOnlyList<FaultSide>? Sides = null,
        // Made for a provider: only the outages that point beyond the router are listed, with their routes.
        bool ProviderView = false,
        // The readings of the Wi-Fi signal during the period (null = none kept). The report shows the curve, never the names in them.
        IReadOnlyList<WifiSample>? Wifi = null,
        // What this PC received and sent during the period (null = not read): no address and no name of a card in them.
        IReadOnlyList<TrafficSample>? Traffic = null,
        // The times of the resolver of this PC during the period (null = not measured): no address of a resolver in them.
        IReadOnlyList<DnsSample>? Dns = null,
        // The reading of the period that heard the most strong access points on the channel of this PC (null = none): counts, no names.
        (DateTimeOffset Time, WifiNeighbors Seen)? Neighbors = null,
        // The last test under load, counted when it fell in the period (see Hypotheses).
        LoadResult? Load = null);

    // A self-contained diagnostic report: ONE html file, no script, no external resource, graphs
    // drawn as inline SVG. Meant to be sent to an ISP or an IT team who do not have PingTool.
    //
    // It is written for a reader somewhere else, so it does not use this PC's culture:
    // numbers use a decimal point and times are ISO-like with their UTC offset. Only its words follow the language of the window.
    // Everything the user typed (host names) goes through HtmlEncode. The markup is kept
    // well-formed (every tag closed) so it can also be checked by an XML parser.
    internal static class ReportBuilder
    {
        private const int GraphWidth = 640;
        private const int GraphHeight = 90;
        private const int MinScaleMs = 50;   // the top of a graph is the highest ping, never lower: a quiet host does not fill the height

        public static string Build(ReportData d)
        {
            // A report rebuilt from a log ends at its last ping: without that time it would end "now", with availabilities, durations and
            // ongoing outages counted over time that is not in the log. Said, not guessed.
            if (d.FromLogFile && d.PeriodEnd is null)
                throw new ArgumentException("A report from a log file needs the end of its period (PeriodEnd): the time of the last ping of the log.", nameof(d));

            var c = CultureInfo.InvariantCulture;
            var h = new StringBuilder();
            string E(string s) => WebUtility.HtmlEncode(s);
            string N(double? v) => v is null ? "-" : v.Value.ToString("0.#", c);
            string T(DateTimeOffset t) => t.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz", c);
            // "Box (192.168.1.1)" when the target has a name, its address otherwise; the address is what the pings went to.
            string Who(HostReport x) => x.Label is null ? E(x.Address) : E(x.Label) + " <small>(" + E(x.Address) + ")</small>";
            // The same for the key an incident carries: the named target it belongs to (the same target by TargetKey), else the key as it is.
            string WhoHost(string host) => d.Hosts.FirstOrDefault(x => TargetKey.Same(x.Address, host)) is { } named ? Who(named) : E(host);
            // Cut, never rounded up, to two decimals: 99.997 % with a real outage must not read "100 %" in a claim to a provider.
            string Pct(double v) => (Math.Floor(v * 100 + 1e-9) / 100).ToString("0.##", c);
            // The words are in the language of the window (LocReport); L = a text, encoded; H = a text whose arguments are already HTML; Th = a header row.
            string L(string key, params object[] args) => E(Loc.T(key, args));
            string H(string key, params string[] html) => string.Format(c, L(key, html.Select((_, i) => (object)("{" + i + "}")).ToArray()), html);
            string Th(params string[] keys) => "<tr>" + string.Concat(keys.Select(k => "<th>" + L(k) + "</th>")) + "</tr>";

            h.AppendLine("<!DOCTYPE html>");
            h.AppendLine(c, $"<html lang=\"{Loc.Language}\"><head><meta charset=\"utf-8\" /><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\" /><title>{L("rp.title")}</title>");
            h.AppendLine("<style>body{font-family:Segoe UI,Arial,sans-serif;margin:24px;color:#222;max-width:900px}"
                + "h1{font-size:22px}h2{font-size:16px;margin-top:28px;border-bottom:1px solid #ccc;padding-bottom:4px}"
                + "table{border-collapse:collapse;width:100%;font-size:13px}th,td{border:1px solid #ccc;padding:4px 8px;text-align:left}"
                + "th{background:#f0f0f0}td.n{text-align:right}.box{background:#fff4e5;border:1px solid #e0b060;padding:8px 12px}"
                + ".ok{background:#eef8ee;border-color:#8c8}.meta th{width:200px;font-weight:600;background:none}"
                + ".down{color:#b00020;font-weight:600}.deg{color:#9a6700;font-weight:600}svg{border:1px solid #ccc;background:#fafafa;max-width:100%;height:auto}.w{overflow-x:auto}"
                + "small{color:#555}h3{font-size:14px;margin-top:18px}"
                + "table.grid{width:auto;font-size:10px}table.grid th,table.grid td{padding:0;text-align:center}table.grid th{background:none;border:none;padding:0 2px;font-weight:400}"
                + "table.grid td{width:18px;height:14px;position:relative}.sr{position:absolute;width:1px;height:1px;overflow:hidden;clip:rect(0 0 0 0);white-space:nowrap}.hn{background:#e6e6e6}.h0{background:#9ed89e}"
                // The classes are told apart by a pattern as well as by the colour (red-green colour blindness, a black and white print):
                // up to 5 % = stripes one way, up to 30 % = stripes the other way, more = both ways (a mesh). The legend squares are the same classes.
                + ".h1{background:#f2e394 repeating-linear-gradient(45deg,transparent 0 3px,rgba(0,0,0,.35) 3px 4px)}"
                + ".h2{background:#f0a95a repeating-linear-gradient(-45deg,transparent 0 3px,rgba(0,0,0,.4) 3px 4px)}"
                // Two layers: the colour can only be in the LAST layer of the shorthand, so it is given on its own (a colour in the first layer
                // made the whole declaration invalid, and the worst hours came out with no red and no mesh at all).
                + ".h3{background-color:#d9534f;background-image:repeating-linear-gradient(45deg,transparent 0 3px,rgba(0,0,0,.45) 3px 4px),repeating-linear-gradient(-45deg,transparent 0 3px,rgba(0,0,0,.45) 3px 4px)}"
                + ".gl{display:inline-block;width:12px;height:12px;border:1px solid #bbb;vertical-align:middle}"
                // A browser leaves the backgrounds out of a print or a PDF unless told otherwise: the grid and its legend, which are nothing
                // but backgrounds, came out as empty boxes.
                + "table.grid td,.gl{-webkit-print-color-adjust:exact;print-color-adjust:exact}"
                + "pre{background:#f6f6f6;border:1px solid #ccc;padding:8px;font-size:12px;overflow-x:auto}</style></head><body>");

            h.AppendLine(c, $"<h1>{L("rp.title")}</h1>");

            h.AppendLine("<table class=\"meta\">");
            Row(h, Loc.T("rp.generated"), T(d.GeneratedAt), E);
            var end = d.PeriodEnd ?? d.GeneratedAt;
            Row(h, Loc.T("rp.period"), Loc.T("rp.span", T(d.RunStart), T(end), IncidentLog.FormatDuration(end - d.RunStart)), E);
            if (d.FromLogFile) Row(h, Loc.T("rp.source"), Loc.T("rp.source.log"), E);
            else Row(h, Loc.T("rp.computer"), d.Machine, E);
            Row(h, Loc.T("rp.version"), d.Version, E);
            if (d.MaskedNote is not null) Row(h, Loc.T("rp.privacy"), d.MaskedNote, E);
            if (!d.FromLogFile) Row(h, Loc.T("rp.settings"), Loc.T("rp.settings.value", d.IntervalMs, d.TimeoutMs, d.PacketSize), E);
            Row(h, Loc.T(d.FromLogFile ? "rp.degraded.when.log" : "rp.degraded.when", HostMonitor.WindowSize), Loc.T("rp.degraded.value", d.DegradedLossPercent, d.DegradedLatencyMs)
                + (d.DegradedMos > 0 ? Loc.T("rp.degraded.mos", d.DegradedMos.ToString("0.0", c)) : ""), E);
            Row(h, Loc.T(d.FromLogFile ? "rp.down.when.log" : "rp.down.when"), Loc.Count("rp.down.value", d.DownAfter), E);
            h.AppendLine("</table>");

            // The figures a provider's support asks for first, before any graph.
            if (d.Hosts.Count > 0)
            {
                h.AppendLine(c, $"<h2>{L("rp.availability")}</h2>");
                h.AppendLine("<table>" + Th("rp.target", "rp.availability", "rp.outages", "rp.totaldown", "rp.meanoutage", "rp.longest", "rp.pingloss"));
                foreach (var x in d.Hosts)
                {
                    var row = Availability.For(x.Address, d.Incidents, d.RunStart, end);
                    string Dur(TimeSpan? t) => t is null ? "-" : IncidentLog.FormatDuration(t.Value);
                    h.AppendLine(c, $"<tr><td>{Who(x)}</td><td class=\"n\">{(row.AvailabilityPercent is null ? "-" : L("rp.percent", Pct(row.AvailabilityPercent.Value)))}</td>"
                        + $"<td class=\"n\">{row.Outages.ToString(c)}</td><td class=\"n\">{E(Dur(row.TotalDown))}</td><td class=\"n\">{E(Dur(row.Mean))}</td><td class=\"n\">{E(Dur(row.Longest))}</td>"
                        + $"<td class=\"n\">{(x.LossPercent is null ? "-" : L("rp.percent", Availability.FormatLoss(x.LossPercent.Value, c)))}</td></tr>");
                }

                h.AppendLine("</table>");
                h.AppendLine(c, $"<p><small>{L("rp.availability.note")}</small></p>");
            }

            // Outages that began in a maintenance window are counted above, as they were real: here are the figures without them, so that an
            // expected interruption is told apart from a fault. Nothing is removed from the incidents below.
            if (d.Hosts.Count > 0 && d.Incidents.Any(i => i.Planned && i.Kind == IncidentKind.Outage))
            {
                h.AppendLine(c, $"<h3>{L("rp.unplanned")}</h3>");
                h.AppendLine("<table>" + Th("rp.target", "rp.availability", "rp.outages", "rp.totaldown"));
                foreach (var x in d.Hosts)
                {
                    var unplanned = Availability.For(x.Address, d.Incidents.Where(i => !i.Planned), d.RunStart, end);
                    h.AppendLine(c, $"<tr><td>{Who(x)}</td><td class=\"n\">{(unplanned.AvailabilityPercent is null ? "-" : L("rp.percent", Pct(unplanned.AvailabilityPercent.Value)))}</td>"
                        + $"<td class=\"n\">{unplanned.Outages.ToString(c)}</td><td class=\"n\">{E(IncidentLog.FormatDuration(unplanned.TotalDown))}</td></tr>");
                }

                h.AppendLine("</table>");
                h.AppendLine(c, $"<p><small>{L("rp.unplanned.note")}</small></p>");
            }

            h.AppendLine(c, $"<h2>{L("rp.where")}</h2>");
            if (d.Diagnosis is null)
                h.AppendLine(c, $"<p>{L("rp.where.few")}</p>");
            else
                h.AppendLine(c, $"<p class=\"box{(d.Hosts.All(x => x.State == HostState.Up) ? " ok" : "")}\">{E(d.Diagnosis).Replace("\n", "<br />", StringComparison.Ordinal)}</p>");

            // The likely causes, strongest first; those with nothing for them only say what speaks against them.
            var causes = Hypotheses.For(d, d.Sides ?? FaultSides.For(d), end, c);
            if (causes.Any(x => x.For.Count + x.Against.Count > 0))
            {
                h.AppendLine(c, $"<h2>{L("hy.title")}</h2>");
                foreach (var x in causes.Where(x => x.Score > 0))
                {
                    h.AppendLine(c, $"<p><b>{L("hy." + x.Key)}</b>: {L(x.Level)} ({x.Score.ToString("0.#", c)}/10)</p>");
                    h.AppendLine("<ul>" + string.Concat(x.For.Select(line => $"<li>{E(line)}</li>")) + string.Concat(x.Against.Select(line => $"<li>{L("hy.against", line)}</li>")) + "</ul>");
                    h.AppendLine(c, $"<p>{L("hy.try", Loc.T("hy." + x.Key + ".do"))}</p>");
                }

                var aside = causes.Where(x => x.Score == 0 && x.Against.Count > 0).ToList();
                if (aside.Count > 0)
                    h.AppendLine($"<p>{L("hy.aside")}</p><ul>" + string.Concat(aside.Select(x => $"<li><b>{L("hy." + x.Key)}</b>: {E(string.Join(" ", x.Against))}</li>")) + "</ul>");
                h.AppendLine(c, $"<p><small>{L("hy.note")}</small></p>");
            }

            // A name probed on both IP families (#family=4 and #family=6): when only one of them answered, and for how long.
            var familyGaps = FamilyGaps.For(d.Hosts, d.Incidents, end,
                d.FromLogFile ? FamilyGaps.ShortestFor(1000, 1000) : FamilyGaps.ShortestFor(d.IntervalMs, d.TimeoutMs));   // a log does not record them: the defaults
            if (familyGaps.Count > 0)
                h.AppendLine(c, $"<p class=\"box\">{string.Join("<br />", familyGaps.Select(E))}</p>");

            h.AppendLine(c, $"<h2>{L("rp.targets")}</h2>");
            h.AppendLine("<table>" + Th("rp.target", "rp.address", "rp.state", "rp.sent", "rp.lost", "rp.losspct", "rp.min", "rp.avg", "rp.max", "rp.jitter", "rp.mos", "rp.limits"));
            foreach (var x in d.Hosts)
            {
                string state = x.State switch { HostState.Down => $"<td class=\"down\">{L("rp.state.down")}</td>", HostState.Degraded => $"<td class=\"deg\">{L("rp.state.degraded")}</td>", _ => $"<td>{L("rp.state.up")}</td>" };
                h.AppendLine(c, $"<tr><td>{Who(x)}</td><td>{E(x.IpText)}</td>{state}<td class=\"n\">{x.Sent.ToString(c)}</td><td class=\"n\">{x.Lost.ToString(c)}</td>"
                    + $"<td class=\"n\">{(x.LossPercent is null ? "-" : E(Availability.FormatLoss(x.LossPercent.Value, c)))}</td><td class=\"n\">{N(x.Min)}</td><td class=\"n\">{N(x.Avg)}</td><td class=\"n\">{N(x.Max)}</td><td class=\"n\">{N(x.Jitter)}</td><td class=\"n\">{(x.Mos is double mos ? E(mos.ToString("0.0", c) + " " + Loc.T("stats.voice." + RecentStats.Verdict(mos))) : "-")}</td><td>{E(x.Limits ?? Loc.T(d.FromLogFile ? "rp.notrecorded" : "lm.global"))}</td></tr>");   // a log does not record the limits: do not claim the global ones
            }
            h.AppendLine("</table>");

            foreach (var x in d.Hosts.Where(x => x.Notice is not null))
                h.AppendLine(c, $"<p class=\"box\"><b>{Who(x)}</b>: {E(EndSentence(x.Notice!))}</p>");

            h.AppendLine(c, $"<h2>{L("rp.latency")}</h2>");
            h.AppendLine(c, $"<p><small>{L("rp.latency.note", MinScaleMs)}</small></p>");
            foreach (var x in d.Hosts)
            {
                long top = Math.Max(MinScaleMs, x.History.Count == 0 ? 0 : x.History.Max());
                h.AppendLine(c, $"<p><b>{Who(x)}</b> <small>{L("rp.graph.scale", top, x.History.Count)}</small><br />");
                h.AppendLine(Svg(x.History, top, c, GraphAlt(x.Label ?? x.Address, x.History, top, c)));
                h.AppendLine("</p>");
                // The same pings as text, in time order, for who cannot read the curve (the red ticks are the only mark of a loss).
                if (x.History.Count > 0)
                    h.AppendLine(c, $"<details><summary>{H("rp.graph.text", x.History.Count.ToString(c), Who(x))}</summary><p>{E(SamplesText(x.History, c))}</p></details>");
            }

            if (d.Wifi is not null && WifiBand.Build(d.Wifi, d.RunStart, end, GraphWidth, GraphWidth / 4) is { } wifi)
            {
                h.AppendLine(c, $"<h2>{L("rp.wifi")}</h2>");
                h.AppendLine(c, $"<p>{WifiSvg(wifi, d, end, c, Loc.T("rp.wifi") + ": " + wifi.Describe(c, T))}<br />{E(EndSentence(wifi.Describe(c, T)))}</p>");
                if (d.Neighbors is { } heard) h.AppendLine(c, $"<p>{E(Loc.T("wf.neighbors.when", T(heard.Time), heard.Seen.Describe()))}</p>");
                h.AppendLine(c, $"<p><small>{L("rp.wifi.note", WifiWatch.WeakBelow)}</small></p>");
            }

            if (d.Traffic is not null && TrafficFigures.Over(d.Traffic, d.RunStart, end) is { } traffic)
            {
                h.AppendLine(c, $"<h2>{L("tf.title")}</h2>");
                h.AppendLine(c, $"<p>{E(EndSentence(Loc.T("tf.period", traffic.Describe(c))))}</p>");
                // The incidents during which the PC itself was busy: its own traffic may be the cause, not the line.
                var busy = d.Incidents.Select(i => (i, f: TrafficFigures.Over(d.Traffic, i.Start, i.End ?? end))).Where(x => x.f?.Busy == true).ToList();
                h.AppendLine(c, $"<p>{(busy.Count == 0 ? L("tf.busy.none", TrafficFigures.BusyMbps) : L("tf.busy", busy.Count, d.Incidents.Count, TrafficFigures.BusyMbps))}</p>");
                if (busy.Count > 0)
                    h.AppendLine("<ul>" + string.Concat(busy.Select(x => $"<li>{WhoHost(x.i.Host)}, {E(T(x.i.Start))}: {E(x.f!.Describe(c))}</li>")) + "</ul>");
                h.AppendLine(c, $"<p><small>{L("tf.note")}</small></p>");
            }

            if (d.Dns is not null && DnsFigures.Over(d.Dns, d.RunStart, end) is { } dns)
            {
                h.AppendLine(c, $"<h2>{L("dn.title")}</h2>");
                h.AppendLine("<ul>" + string.Concat(dns.Describe(c).Select(line => $"<li>{E(line)}</li>")) + "</ul>");
                h.AppendLine(c, $"<p><small>{L("dn.note")}</small></p>");
            }

            // When the cuts happen: one grid per target, a row per day, a column per hour, coloured by the share of lost pings.
            var grids = d.Hosts.Where(x => x.Hours is { Count: > 0 }).ToList();
            if (grids.Count > 0)
            {
                h.AppendLine(c, $"<h2>{L("rp.hours")}</h2>");
                string Square(string css) => $"<span class=\"{css} gl\"></span>";
                h.AppendLine(c, $"<p><small>{H("rp.hours.note", Square("hn"), Square("h0"), Square("h1"), Square("h2"), Square("h3"), Availability.MaxGridDays.ToString(c))}</small></p>");
                foreach (var x in grids)
                {
                    h.AppendLine(c, $"<p><b>{Who(x)}</b></p>");
                    h.Append("<table class=\"grid\"><tr><th></th>");
                    for (int hour = 0; hour < 24; hour++) h.Append(c, $"<th>{hour}</th>");
                    h.AppendLine("</tr>");
                    var grid = Availability.Grid(x.Hours!);
                    foreach (var (day, hours) in grid)
                    {
                        h.Append(c, $"<tr><th>{day:yyyy-MM-dd}</th>");
                        for (int hour = 0; hour < 24; hour++)
                        {
                            // The figures are in the cell as text too (hidden on screen, read by a screen reader, kept when the colours
                            // are not shown): the colour and the hover text alone say nothing to everyone who cannot use them.
                            string figures = E(Availability.Title(day, hour, hours[hour]));
                            h.Append(c, $"<td class=\"{Availability.LossClass(hours[hour])}\" title=\"{figures}\"><span class=\"sr\">{figures}</span></td>");
                        }
                        h.AppendLine("</tr>");
                    }

                    h.AppendLine("</table>");
                    // The same figures as plain text, for the person who cannot hover (a phone) and does not use a screen reader.
                    string lossHours = Availability.LossHoursText(grid);
                    h.AppendLine(c, $"<details><summary>{H("rp.hours.text", Who(x))}</summary><p>{(lossHours.Length == 0 ? L("rp.hours.none") : E(lossHours))}</p></details>");
                }
            }

            // Where the loss begins, for the targets followed hop by hop.
            var routes = d.Hosts.Where(x => x.Route is not null).ToList();
            if (routes.Count > 0)
            {
                h.AppendLine(c, $"<h2>{L("rw.title")}</h2>");
                foreach (var x in routes)
                {
                    h.AppendLine(c, $"<p><b>{Who(x)}</b> <small>{L("rw.head", T(x.Route!.Since))}</small></p>");
                    h.AppendLine("<table>" + Th("rw.hop", "rp.address", "rp.sent", "rp.losspct", "rw.median", "rw.p95"));
                    foreach (var hop in x.Route.Hops)
                        h.AppendLine(c, $"<tr><td class=\"n\">{hop.Ttl}</td><td>{E(hop.Who)}</td><td class=\"n\">{hop.Sent}</td><td class=\"n\">{E(RouteFigures.Loss(hop, c))}</td>"
                            + $"<td class=\"n\">{RouteFigures.Ms(hop.Median, c)}</td><td class=\"n\">{RouteFigures.Ms(hop.P95, c)}</td></tr>");
                    h.AppendLine("</table>");
                    h.AppendLine(c, $"<p>{E(x.Route.Verdict(c))}</p>");
                }

                h.AppendLine(c, $"<p><small>{L("rw.note")}</small></p>");
            }

            var packets = d.Hosts.Where(x => x.Packet is not null).ToList();
            if (packets.Count > 0)
            {
                h.AppendLine(c, $"<h2>{L("ps.title")}</h2>");
                // The card has no name here: "Office VPN" would say more than the report needs.
                foreach (var x in packets) h.AppendLine(c, $"<p>{E(x.Packet!.Describe(x.Label ?? x.Address, Loc.T("ps.card")))} <small>{L("ps.when", T(x.Packet.Time))}</small></p>");
            }

            h.AppendLine(c, $"<h2>{L("rp.incidents")}</h2>");
            h.AppendLine(c, $"<p>{E(d.IncidentSummary)}</p>");
            // The incidents of a log are found again from its pings, not read back: said where they are listed, so that they are not
            // taken for the incidents the program showed at the time (other limits, another version of the detection may have been in use).
            if (d.FromLogFile)
                h.AppendLine(c, $"<p><small>{L("rp.incidents.log")}</small></p>");
            var sides = d.Sides ?? FaultSides.For(d);
            var listed = d.Incidents.Zip(sides).ToList();
            if (d.ProviderView)
            {
                listed = listed.Where(x => x.Second == FaultSide.Provider && !x.First.Planned).ToList();
                h.AppendLine(c, $"<p class=\"box\">{L("rp.provider", listed.Count, d.Incidents.Count)}</p>");
            }

            if (listed.Count > 0)
            {
                h.AppendLine("<table>" + Th("rp.target", "rp.in.type", "rp.in.start", "rp.in.end", "rp.in.duration", "rp.in.failed", "rp.in.cause", "rp.side", "rp.in.times"));
                foreach (var (i, side) in listed)
                {
                    bool outage = i.Kind == IncidentKind.Outage;
                    // No average = not one reply in the window of the monitor: said, not "average - ms".
                    string detail = outage ? i.Cause
                        : i.AvgMs is null ? Loc.T("rp.in.slow.noreply", Availability.FormatLoss(i.LossPercent, c), HostMonitor.WindowSize)
                        : Loc.T("rp.in.slow", Availability.FormatLoss(i.LossPercent, c), N(i.AvgMs));
                    h.AppendLine(c, $"<tr><td>{WhoHost(i.Host)}</td><td>{L(outage ? "ui.in.outage" : "ui.in.slowdown")}</td><td>{E(T(i.Start))}</td>"
                        + $"<td>{(i.End is null ? L("ui.in.ongoing") : E(T(i.End.Value)))}</td><td>{E(IncidentLog.FormatDuration(i.Duration(end)))}</td>"
                        + $"<td class=\"n\">{(outage ? i.FailedPings.ToString(c) : "-")}</td><td>{E(detail + (i.Planned ? Loc.T("rp.in.planned") : ""))}</td><td>{(side == FaultSide.None ? "-" : L("rp.side." + side.ToString().ToLowerInvariant()))}</td><td class=\"n\">{i.Occurrence.ToString(c)}</td></tr>");
                }

                h.AppendLine("</table>");
                h.AppendLine("<p><small>" + E(IncidentLog.DatingNote) + " " + L("rp.in.count") + "</small></p>");
                if (sides.Any(x => x != FaultSide.None))
                    h.AppendLine(c, $"<p><small>{L("rp.side.note")}{(d.FromLogFile ? " " + L("rp.side.note.log") : "")}</small></p>");

                // From the incidents listed above, so that the counts are those of the table (a report for a provider lists its own only).
                var regular = IncidentPattern.For(listed.Select(x => x.First), c);
                if (regular.Count > 0)
                {
                    h.AppendLine(c, $"<h3>{L("ic.regular")}</h3><ul>");
                    foreach (var (host, text) in regular) h.AppendLine(c, $"<li>{H("ic.regular.line", WhoHost(host), E(text))}</li>");
                    h.AppendLine(c, $"</ul><p><small>{E(IncidentPattern.Note)}</small></p>");
                }

                // The route to the target when each outage began, hop by hop, with what changed.
                foreach (var i in listed.Select(x => x.First).Where(x => x.Path is not null))
                    h.AppendLine(c, $"<h3>{H("rp.path", WhoHost(i.Host), E(T(i.Start)))}</h3><pre>{E(i.PathText())}</pre>");
            }

            // What happened on THIS side of the line: a cut that matches a Wi-Fi or VPN change may be local (a hint, not a proof).
            var allEvents = (d.NetworkEvents ?? Array.Empty<NetworkEvent>()).OrderBy(n => n.Time).ToList();
            var notes = allEvents.Where(n => n.Note).ToList();
            var network = allEvents.Where(n => !n.Note).ToList();
            if (notes.Count > 0)
            {
                // Written by hand during the run: what was done, when, so that a change in the figures can be read against it.
                h.AppendLine(c, $"<h2>{L("rp.notes")}</h2>");
                h.AppendLine("<table>" + Th("rp.time", "rp.note"));
                foreach (var n in notes) h.AppendLine(c, $"<tr><td>{E(T(n.Time))}</td><td>{E(n.Text)}</td></tr>");
                h.AppendLine("</table>");
            }

            if (network.Count > 0)
            {
                h.AppendLine(c, $"<h2>{L("rp.network")}</h2>");
                h.AppendLine("<table>" + Th("rp.time", "rp.change"));
                foreach (var n in network) h.AppendLine(c, $"<tr><td>{E(T(n.Time))}</td><td>{E(n.Text)}</td></tr>");
                h.AppendLine("</table>");
                h.AppendLine(c, $"<p><small>{L("rp.network.note")}</small></p>");
            }

            h.AppendLine(c, $"<hr /><p><small>{L("rp.foot")}</small></p>");
            h.AppendLine("</body></html>");
            // A wide table scrolls inside its own box on a phone instead of widening the page (every cell text is HTML-encoded,
            // so a literal "<table" can only be ours).
            return Accessible(h.ToString().Replace("<table", "<div class=\"w\"><table").Replace("</table>", "</table></div>"));
        }

        // Lets assistive technology link a cell to its headings: a row made only of <th> is the header (<thead>, scope="col"),
        // and a <th> that opens a row of cells names that row (scope="row"). Headings are our literals, cell text is encoded.
        internal static string Accessible(string html)
        {
            html = System.Text.RegularExpressions.Regex.Replace(html, "<tr>((?:<th>[^<]*</th>)+)</tr>",
                m => "<thead><tr>" + m.Groups[1].Value.Replace("<th>", "<th scope=\"col\">") + "</tr></thead>");
            return System.Text.RegularExpressions.Regex.Replace(html, "<tr><th>([^<]*)</th><td", "<tr><th scope=\"row\">$1</th><td");
        }

        private static void Row(StringBuilder h, string label, string value, Func<string, string> e) =>
            h.AppendLine(CultureInfo.InvariantCulture, $"<tr><th scope=\"row\">{e(label)}</th><td>{e(value)}</td></tr>");

        // A notice is a sentence without its end (the producers write "The certificate of x expires in 3 days (2026-10-20)"): the report ends
        // it with a full stop, unless it already ends with a mark (. ! ? or an ellipsis, also followed by a closing quote or bracket), so
        // that a notice written with its own full stop is not shown with two.
        internal static string EndSentence(string notice)
        {
            string text = notice.TrimEnd();
            if (text.Length == 0) return text;
            int last = text.Length - 1;
            while (last >= 0 && text[last] is ')' or ']' or '"' or '\'' or '»' or '”' or '’') last--;
            return last >= 0 && text[last] is '.' or '!' or '?' or '…' or '。' or '！' or '？' ? text : text + ".";
        }

        // What the picture says, for a screen reader or a text-only mail client: the figures the eye reads off the curve.
        internal static string GraphAlt(string name, IReadOnlyList<long> history, long top, CultureInfo c)
        {
            var ok = history.Where(v => v >= 0).ToList();
            int lost = history.Count - ok.Count;
            if (history.Count == 0) return Loc.T("rp.alt.none", name);
            string figures = ok.Count == 0 ? Loc.T("rp.alt.noanswer")
                : Loc.T("rp.alt.figures", ok.Min(), ok.Average().ToString("0.#", c), ok.Max());
            return Loc.T("rp.alt", name, figures, lost, history.Count, top);
        }

        // "12, 14, lost, 13 (ms; oldest first)": every ping in time order, a loss in words.
        internal static string SamplesText(IReadOnlyList<long> history, CultureInfo c) =>
            Loc.T("rp.samples", string.Join(", ", history.Select(v => v < 0 ? Loc.T("rp.sample.lost") : v.ToString(c))));

        // The signal over the whole period, with the outages behind it and a few dates under it (the graphs above show the last pings only).
        private static string WifiSvg(WifiBand band, ReportData d, DateTimeOffset end, CultureInfo c, string alt)
        {
            const int Height = 60;
            string a = WebUtility.HtmlEncode(alt);
            string F(double v) => v.ToString("0.#", c);
            double X(DateTimeOffset t) => Math.Clamp((t - d.RunStart).Ticks / (double)(end - d.RunStart).Ticks, 0, 1) * GraphWidth;
            double Y(int quality) => Height * (1 - quality / 100.0);
            var s = new StringBuilder();
            void Rect(double x, double y, double w, double h, string fill) => s.Append(c, $"<rect x=\"{F(x)}\" y=\"{F(y)}\" width=\"{F(w)}\" height=\"{F(h)}\" fill=\"{fill}\" />");
            void Line(double x0, double y0, double x1, double y1, string style) => s.Append(c, $"<line x1=\"{F(x0)}\" y1=\"{F(y0)}\" x2=\"{F(x1)}\" y2=\"{F(y1)}\" {style} />");

            s.Append(c, $"<svg xmlns=\"http://www.w3.org/2000/svg\" role=\"img\" aria-label=\"{a}\" width=\"{GraphWidth}\" height=\"{Height + 16}\" viewBox=\"0 0 {GraphWidth} {Height + 16}\"><title>{a}</title>");
            foreach (var i in d.Incidents.Where(i => i.Kind == IncidentKind.Outage && i.Start < end && (i.End ?? end) > d.RunStart))
                Rect(X(i.Start), 0, Math.Max(2, X(i.End ?? end) - X(i.Start)), Height, "#f4b6b0");
            foreach (var (x, w, low, high) in band.Columns)
            {
                Rect(x, Y(high), w, Y(low) - Y(high), "#8fb8e8");
                Rect(x, Y(low), w, Height - Y(low), "#0b6bcb");
            }

            // Dark dashes on a white line: seen on the blue and on the blank.
            Line(0, Y(WifiWatch.WeakBelow), GraphWidth, Y(WifiWatch.WeakBelow), "stroke=\"#fff\"");
            Line(0, Y(WifiWatch.WeakBelow), GraphWidth, Y(WifiWatch.WeakBelow), "stroke=\"#000\" stroke-dasharray=\"4 3\"");
            foreach (float x in band.Marks) Line(x, 0, x, Height, "stroke=\"#000\" stroke-width=\"2\"");
            foreach (var (time, _) in Timeline.Ticks(d.RunStart, end, 6))
            {
                Line(X(time), Height, X(time), Height + 4, "stroke=\"#555\"");
                string anchor = X(time) < 40 ? "start" : X(time) > GraphWidth - 40 ? "end" : "middle";
                s.Append(c, $"<text x=\"{F(X(time))}\" y=\"{Height + 14}\" font-size=\"10\" text-anchor=\"{anchor}\" fill=\"#555\">{time.ToLocalTime().ToString("MM-dd HH:mm", c)}</text>");
            }

            return s.Append("</svg>").ToString();
        }

        // Oldest on the left. A lost ping breaks the line and leaves a red tick; a lone success is a dot.
        private static string Svg(IReadOnlyList<long> history, long top, CultureInfo c, string alt)
        {
            var s = new StringBuilder();
            string a = WebUtility.HtmlEncode(alt);
            s.Append(c, $"<svg xmlns=\"http://www.w3.org/2000/svg\" role=\"img\" aria-label=\"{a}\" width=\"{GraphWidth}\" height=\"{GraphHeight}\" viewBox=\"0 0 {GraphWidth} {GraphHeight}\"><title>{a}</title>");
            int n = history.Count;
            double step = n > 1 ? (GraphWidth - 8.0) / (n - 1) : 0;
            double X(int i) => 4 + i * step;
            double Y(long v) => GraphHeight - 4 - (GraphHeight - 8.0) * v / top;
            string F(double v) => v.ToString("0.#", c);

            var run = new List<string>();
            void Flush()
            {
                if (run.Count == 1) s.Append(c, $"<circle cx=\"{run[0].Split(',')[0]}\" cy=\"{run[0].Split(',')[1]}\" r=\"1.5\" fill=\"#0b6bcb\" />");
                else if (run.Count > 1) s.Append(c, $"<polyline points=\"{string.Join(" ", run)}\" fill=\"none\" stroke=\"#0b6bcb\" stroke-width=\"1.5\" />");
                run.Clear();
            }

            for (int i = 0; i < n; i++)
            {
                if (history[i] < 0)
                {
                    Flush();
                    s.Append(c, $"<line x1=\"{F(X(i))}\" y1=\"{GraphHeight - 4}\" x2=\"{F(X(i))}\" y2=\"{GraphHeight - 14}\" stroke=\"#c62828\" stroke-width=\"2\" />");
                }
                else run.Add($"{F(X(i))},{F(Y(history[i]))}");
            }

            Flush();
            s.Append("</svg>");
            return s.ToString();
        }
    }
}
