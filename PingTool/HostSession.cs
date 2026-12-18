namespace PingTool
{
    // Everything one monitored host owns. The form runs one ping loop per
    // session and shows whichever session is selected in the list.
    internal sealed class HostSession
    {
        public const int HistorySize = 180;

        public HostSession(string address, int degradedLatencyMs = HostMonitor.DefaultLatencyMs, int degradedLossPercent = HostMonitor.DefaultLossPercent, int downAfter = HostMonitor.DefaultDownAfter, double mosBelow = 0)
        {
            Address = address;
            Monitor = new HostMonitor(degradedLatencyMs, degradedLossPercent, downAfter, mosBelow);
        }

        public string Address { get; }

        // A readable name and limits of its own, when the user gave them (see TargetOptions).
        public TargetOptions? Options { get; set; }

        // The limits of its own it was monitored with (Options may be edited later; the monitor keeps the old ones until the next Start).
        public string? RunLimits { get; set; }

        // What the list, the alerts and the report call it: its name, or its address.
        public string DisplayName => TargetOptions.DisplayName(Address, Options);
        public SessionStats Stats { get; } = new();
        public HostMonitor Monitor { get; private set; }

        // The user can change the thresholds between two runs: the monitor is built with them, so
        // it is replaced (starting from a clean state), not edited. ONLY the monitor is replaced: what the session has measured
        // (Stats, History, Last) stays, on purpose - the replay of a log restarts the monitor after a hole in the log and goes on
        // counting the same session. A caller that starts a new run follows it with Reset(), as the window does (Form1, at Start).
        public void ApplyThresholds(int degradedLatencyMs, int degradedLossPercent, int downAfter, double mosBelow = 0) =>
            Monitor = new HostMonitor(degradedLatencyMs, degradedLossPercent, downAfter, mosBelow);

        // The voice quality of the last RecentStats.Window pings (the figure of the "Last 60" line); null with no reply.
        public double? Mos => RecentStats.From(History).Mos;

        // The last HistorySize pings, oldest first, and when each was made (HistoryTimes, always as many as History): what lets the
        // comparison graph put the pings of several hosts on ONE time axis, and lets a host that stopped being measured end where it
        // stopped. Read only from outside: the two queues are one fact and only Add and Reset change them, together (a caller that
        // took one of them for its own would have put the pings at the wrong instants).
        private readonly Queue<long> history = new();
        private readonly Queue<DateTimeOffset> historyTimes = new();
        public IReadOnlyCollection<long> History => history;
        public IReadOnlyCollection<DateTimeOffset> HistoryTimes => historyTimes;

        // null until the first reply or timeout of the current run.
        public long? Last { get; private set; }

        // Why the last ping failed; null when it succeeded or none was sent.
        public PingFailure? LastFailure { get; private set; }

        // Something worth knowing although the last probe succeeded (a certificate about to expire); null when nothing.
        public string? Notice { get; set; }

        // "IPv4 142.250.80.35", "IPv6 2607:f8b0::2004", "-" before resolution.
        public string IpText { get; private set; } = "-";

        // The address behind IpText, for telling a local target from an Internet one.
        public System.Net.IPAddress? Ip { get; private set; }

        // Which run this session is in: Reset (the start of a run) moves it on. A route capture takes the number when it starts and gives
        // its result back with it (PublishBaseline, PublishOutagePath): a trace that outlives its run - the loops ended by themselves,
        // nobody cancelled it, and a new run started during the ~20 s it lasts - is dropped instead of replacing the new run's reference.
        public int Epoch { get; private set; }

        public bool PublishBaseline(int epoch, PathCapture path)
        {
            if (epoch != Epoch) return false;
            BaselinePath = path;
            return true;
        }

        public bool PublishOutagePath(int epoch, Incident outage, PathCapture path)
        {
            if (epoch != Epoch) return false;
            outage.Path = path;
            outage.PathNotes.AddRange(PathCapture.Compare(BaselinePath, path));
            return true;
        }

        // A baseline trace of an earlier run that failed says nothing about this run's tries.
        public bool BaselineFailed(int epoch) => epoch == Epoch && BaselineFailed();

        // The state the user has been told. What changes in a maintenance window is not told, and what is still different when the window
        // ends is told then: an outage that began in the window and goes on after it is not left unsaid for ever.
        private HostState told = HostState.Up;

        // The change to alert about after a ping, None when the user knows the state already or must not be told now.
        public HostChange Due(bool maintenance)
        {
            var now = Monitor.State;
            if (maintenance || now == told) return HostChange.None;
            var before = told;
            told = now;
            return now switch
            {
                HostState.Down => HostChange.Down,
                HostState.Degraded => HostChange.Degraded,
                _ => before == HostState.Down ? HostChange.Up : HostChange.Recovered,
            };
        }

        public void Reset()
        {
            told = HostState.Up;
            Epoch++;
            Stats.Reset();
            Monitor.Reset();
            history.Clear();
            historyTimes.Clear();
            Last = null;
            LastFailure = null;
            Notice = null;
            IpText = "-";
            Ip = null;
            BaselinePath = null;
            BaselineRequested = false;
            baselineFailures = 0;
            pendingCapture = null;
            Route = null;
            LargestPacket = null;
        }

        // The last test of the largest packet that reaches this host, made by hand during this run or after it (see PacketSizeTest): for the report.
        public PacketSizeResult? LargestPacket { get; set; }

        // The route followed hop by hop during this run, when the option of the target is on (see RouteWatch); kept after Stop, for the report.
        public RouteWatch? Route { get; private set; }

        // Until `token` is cancelled; done at once without the option. gate: what the caller locks to change the session, when it does not
        // run on the window's thread.
        public Task WatchRouteAsync(HopProbe probe, CancellationToken token, object? gate = null)
        {
            if (Options?.Route != true) return Task.CompletedTask;
            gate ??= new object();
            Route = new RouteWatch();
            return Route.RunAsync(() => { lock (gate) return new RouteWatch.Look(Ip, Last >= 0, BaselinePath); }, probe, RouteWatch.Every, token);
        }

        // The route to this host while it was healthy, to compare with the one at an outage.
        // Captured once per run, at the first reply. Written only by PublishBaseline (which checks the trace is of this run) and Reset.
        public PathCapture? BaselinePath { get; private set; }
        public bool BaselineRequested { get; set; }

        // An outage that was declared before the address of the host was known: the route cannot be traced without it, so the capture waits
        // here and is started at the first ping after the address is there (TakePendingCapture). One at a time: a new outage replaces it.
        private Incident? pendingCapture;

        public void CaptureWhenAddressKnown(Incident outage) => pendingCapture = outage;

        // The outage that was waiting for the address, if the address is known now and that outage is still going on (the route of an outage
        // that is over says nothing about it); it is handed over once. null otherwise.
        public Incident? TakePendingCapture()
        {
            if (pendingCapture is not { } waiting || Ip is null) return null;
            pendingCapture = null;
            return waiting.Ongoing ? waiting : null;
        }

        public const int MaxBaselineTries = 3;
        private int baselineFailures;

        // The trace of the baseline failed: ask again at the next reply, but not for ever (a refused permission would
        // start a trace at every ping). False when the tries are used up and the baseline stays missing for this run.
        public bool BaselineFailed()
        {
            if (++baselineFailures >= MaxBaselineTries) return false;
            BaselineRequested = false;
            return true;
        }

        public void SetIp(System.Net.IPAddress ip)
        {
            Ip = Unmapped(ip);
            IpText = Describe(Ip);
        }

        // A dual-stack socket reports an IPv4 peer as ::ffff:a.b.c.d: it is the IPv4 address that is kept and shown (one rule, here).
        public static System.Net.IPAddress Unmapped(System.Net.IPAddress ip) => ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;

        public void SetUnresolved()
        {
            Ip = null;
            IpText = Loc.T("ui.notresolved");
        }

        // What the comparison reads: only a host that has been pinged this run has data.
        public Target ToTarget()
        {
            _ = ProbeTarget.TryParse(Address, out var probe, out _);   // null when it is not a target: the defaults below
            return new(Address, Ip, Monitor.State, Last is not null, Ip is not null && LocalNetworks.IsOnLink(Ip),
                probe?.Kind ?? ProbeKind.Icmp, probe?.Host ?? "", probe?.Port ?? 0, Options?.Service,
                probe?.Family ?? 0, LastFailure?.Short == ProbeRunner.NoRecordShort, NetworksKnown: LocalNetworks.IsKnown(), IsOwn: Ip is not null && LocalNetworks.IsOwn(Ip));
        }

        public static string Describe(System.Net.IPAddress ip)
        {
            ip = Unmapped(ip);
            string version = ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? "IPv6" : "IPv4";
            return version + " " + ip;
        }

        // ping < 0 means failure; without a stated cause it is a plain timeout.
        public void Add(long ping, PingFailure? failure = null, DateTimeOffset? at = null)
        {
            Last = ping;
            LastFailure = ping < 0 ? failure ?? PingFailure.Timeout : null;
            Stats.Add(ping, at);
            history.Enqueue(ping);
            historyTimes.Enqueue(at ?? DateTimeOffset.Now);
            while (history.Count > HistorySize) { history.Dequeue(); historyTimes.Dequeue(); }
        }
    }
}
