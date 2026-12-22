using System;
using System.Drawing;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Diagnostics;

namespace PingTool
{
    public partial class MainForm : Form
    {
        private bool isRunning;
        private bool hasRun;
        // Set when the window starts closing: late callbacks must leave the screen alone.
        private bool closing;
        private DateTimeOffset runStart = DateTimeOffset.Now;
        private RunSettings? runSettings;   // the probe settings of the run in the list, fixed at Start
        private List<LoggedSettings> loggedSettings = new();   // the same for each target, with its own limits, as the log files keep them
        private CancellationTokenSource? cts;
        private readonly List<HostSession> sessions = new();
        private HostSession? selected;
        private readonly PingLog log = new();
        // Every ping on disk as it happens (when "Save log to disk" is ticked); written every few seconds.
        private AutoLog? autoLog;
        private readonly List<AutoLog> retiredLogs = new();   // logs of earlier runs that still hold pings to write
        private bool autoLogWarned;
        private int droppedReported;
        private bool dropWarned;
        private readonly System.Windows.Forms.Timer autoLogTimer = new() { Interval = 5000 };
        // Takes the notification icon away again once a balloon has been shown (see ShowBalloon).
        private readonly System.Windows.Forms.Timer trayIconTimer = new() { Interval = 10_000 };
        // Changes of this PC's own network during the run (see NetworkWatch): cyan lines on the timeline, a table in the report.
        private readonly List<NetworkEvent> networkEvents = new();
        private List<NicState>? lastNetwork;   // the cards as last read; null = not read yet, or the last reading failed at the start
        private bool networkReadFailureSaid;   // a failed reading has been written among the events: not again until one works
        private readonly System.Windows.Forms.Timer networkTimer = new() { Interval = 1500 };
        // The Wi-Fi (network name, access point, signal) is read every 5 s while running: a move to another access point changes neither the
        // address nor the gateway, so no system event announces it (see WifiWatch).
        private readonly System.Windows.Forms.Timer wifiTimer = new() { Interval = 5000 };
        private WifiTracker wifi = new();
        private readonly WifiHistory wifiHistory = new();   // of the run, like networkEvents: for the timeline and the report
        private readonly TrafficHistory trafficHistory = new();   // read with the Wi-Fi: for the incidents and the report
        private (DateTimeOffset Time, WifiNeighbors Seen)? busiestChannel;   // the reading with the most strong neighbours of the run: for the report
        private readonly DnsHistory dnsHistory = new();   // the resolver of this PC, asked at the pace of the Wi-Fi: for the report
        private bool dnsAsking;   // the questions of the last turn are still waited for (2 s at most each)
        private bool wifiReading;   // a reading is under way (it runs off the window's thread): not a second one on top of it
        // Alerts also go to the webhooks of settings.json, in the background (see WebhookSender); null when none.
        private WebhookSender? webhooks;
        private readonly HashSet<string> webhookWarned = new();
        private readonly IncidentLog incidents = new();
        private MaintenanceWindows maintenance = MaintenanceWindows.None;
        // Route captures running in the background; the run waits for them before releasing its token.
        private List<Task> pathCaptures = new();
        private readonly Settings settings = Settings.Load(Settings.DefaultPath);
        private static readonly string[] DefaultAddresses = { "google.ca", "8.8.8.8", "1.1.1.1", "192.168.0.1" };
        // Everything below the top block: hidden in compact mode.
        private Control[] detailControls = Array.Empty<Control>();

        private static readonly Size FullSize = new(620, 625);
        // Tall enough for address, big result, Start/Stop and the stats label.
        private static readonly Size CompactSize = new(284, 282);
        private readonly ToolTip toolTip = new();
        private readonly NotifyIcon notifyIcon = new() { Icon = AppIcon.Load(SystemInformation.SmallIconSize), Text = "PingTool" };

        // How the program was started (command line); None when opened normally.
        private readonly StartupOptions startup;

        public MainForm() : this(null)
        {
        }

        internal MainForm(StartupOptions? startup)
        {
            this.startup = startup ?? StartupOptions.None;
            // Form1.Designer.cs is generated and rewritten by the designer, so what is worth keeping is written here:
            // each settings box comes right after its label in tab order (that is how a screen reader names it), and its
            // AccessibleName says it outright so that a later reordering cannot break it.
            InitializeComponent();
            LocalizeWindow();   // the texts of the designer are the English ones; the language of Windows decides what is shown
            Icon = AppIcon.Load();   // the title bar, Alt+Tab and the taskbar
            Text = AppVersion.Title(null);
            toolTip.SetToolTip(cmbAddress, ProbeTarget.Help);
            // The label before it (tab order) is only a hint to a screen reader, which names a box by what it is told: said outright, as for
            // the other boxes of the window.
            cmbAddress.AccessibleName = Loc.T("ui.an.address");
            cmbAddress.AccessibleDescription = Loc.T("ui.an.address.desc");
            // The label is short (the column is narrow): what happens is said here, and in the accessible name.
            string downHelp = Loc.T("ui.tip.downafter");
            toolTip.SetToolTip(lblDownAfter, downHelp);
            toolTip.SetToolTip(numDownAfter, downHelp);
            toolTip.SetToolTip(cboProfile, Loc.T("ui.tip.profile"));
            FormClosed += (_, _) =>
            {
                // The end of the session went ahead: what FormClosing left running stops, and the pings since then are written.
                if (!closing) { TearDown(); FlushAutoLogAtExit(); }
                notifyIcon.Dispose();
                toolTip.Dispose();
            };

            detailControls = new Control[]
            {
                graphLatency, lblInterval, lblTimeout, lblSize, numInterval, numTimeout, numSize,
                lblSlow, numSlow, lblLoss, numLoss, lblMos, numMos, lblDownAfter, numDownAfter,
                chkAlert, chkSaveLog, chkGroup, lstHosts, btnAddHost, btnRemoveHost, btnExport, btnIncidents, btnReport, btnTimeline, btnOpenLog, btnImportProfiles, btnExportProfiles, btnNetworkDiagnosis, lblProfile, cboProfile, btnSaveProfile, btnDeleteProfile, lblDiagnosis, chkCompare,
            };
            notifyIcon.DoubleClick += (_, _) => RestoreFromTray();
            ApplyAnchors();
            ApplySettings();
            if (chkCompact.Checked)
            {
                // Started compact: the full size to come back to is the saved one, not the designer's.
                var saved = WindowSizing.Restore(settings.WindowWidth, settings.WindowHeight, FullSize) ?? FullSize;
                normalClientSize = DpiScale.Scale(saved, DeviceDpi);
            }
            else ApplyCompact(false);   // the checkbox did not change, so nothing applied the resizable full window yet
            autoLogTimer.Tick += (_, _) => FlushAutoLogInBackground();

            // The system says "something changed" several times for one real change (address, then availability, then
            // the gateway): a short wait lets them settle, and only then the cards are compared with what they were.
            networkTimer.Tick += (_, _) => ReadNetworkChange();
            wifiTimer.Tick += (_, _) => { PollWifi(); PollDns(); };
            System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
            System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;

            if (settings.Webhooks.Count > 0)
            {
                webhooks = new WebhookSender(
                    settings.Webhooks.Select(w => WebhookPayload.TryParseUrl(w, out var url) ? url : null).OfType<Uri>(),
                    AppVersion.Number);
                // The sender reports from a background thread: the window is touched on its own thread only.
                webhooks.Failed += (label, reason) => PostToWindow(() => WebhookFailed(label, reason));
            }

            // A settings file that could not be read is said once the window is up, with where it went (or in a balloon when started minimized).
            if (settings.LoadProblem is string loadProblem) WarnAtLaunch(loadProblem);

            // Host column = what the other columns and the scroll bar leave (see ColumnFit).
            lstHosts.SizeChanged += (_, _) => FitHostColumns();
            Shown += (_, _) => FitHostColumns();

            // The colours of the designer are the dark ones; in a high-contrast theme of Windows the window takes the system's (see ApplyTheme).
            foreach (Control c in Controls)
                if (c is Label or CheckBox && c != lblState && c != lblPingResult && c != lblDiagnosis) darkTexts.Add((c, c.ForeColor));
            if (SystemInformation.HighContrast) ApplyTheme();

            // Enter in the address box STARTS the monitoring, and only that. There is no default button any
            // more: Start and Stop are one button, so Enter used to flip the state - and could stop a run
            // from anywhere in the window. (The box is locked while running, so it never stops anything.)
            cmbAddress.KeyDown += (_, e) =>
            {
                if (e.KeyCode != Keys.Enter) return;
                e.SuppressKeyPress = true;
                if (isRunning) return;

                string typed = cmbAddress.Text.Trim();
                bool inList = sessions.Any(s => TargetKey.Same(s.Address, typed));
                switch (AddressBoxEnter.Decide(typed, sessions.Count == 0, inList))
                {
                    case EnterOutcome.Refuse:
                        IsValidTarget(typed);   // says why; nothing starts on a list that leaves out what was typed
                        return;
                    case EnterOutcome.AddAndStart:
                        AddHost(typed);
                        break;
                }

                btnStartStop_Click(this, EventArgs.Empty);
            };
            trayIconTimer.Tick += (_, _) => HideTrayIconIfWindowShown();

            // --minimized hides the window in the notification area (alerts still show as balloons);
            // --start then begins the monitoring: no click needed.
            // Started minimized, the window is never shown at all (see SetVisibleCore): hiding it from Shown made it flash on
            // screen first. Started normally, --start begins when the window is up.
            // this.startup, not the parameter: the parameter is null for the parameterless constructor (the field is StartupOptions.None then).
            startHidden = this.startup.Minimized;
            Shown += (_, _) =>
            {
                if (this.startup.Start && !isRunning) btnStartStop_Click(this, EventArgs.Empty);
            };

            // Right-click (or the menu key) on a host: where does the path to it stop?
            var hostMenu = new ContextMenuStrip();
            hostMenu.Items.Add(Loc.T("ui.menu.trace")).Click += (_, _) => TraceSelected();
            hostMenu.Items.Add(Loc.T("ui.menu.packet")).Click += (_, _) => TestPacketSize();
            hostMenu.Items.Add(Loc.T("ui.menu.options")).Click += (_, _) => EditSelectedTarget();
            var markItem = hostMenu.Items.Add(Loc.T("ui.menu.mark"));
            markItem.Click += (_, _) => MarkEvent();
            var scheduleItem = hostMenu.Items.Add(Loc.T("ui.menu.schedule"));
            scheduleItem.Click += (_, _) => ScheduleMeasurement();
            var loadItem = hostMenu.Items.Add(Loc.T("ui.menu.load"));
            loadItem.Click += (_, _) => TestUnderLoad();
            var diagnosisItem = hostMenu.Items.Add(Loc.T("ui.btn.netdiag").Replace("&", "", StringComparison.Ordinal));
            diagnosisItem.Click += btnNetworkDiagnosis_Click;
            // The host entries need a host; the note does not (it can apply to every target), but only a run has a session to keep it in;
            // scheduling and the test under load need neither.
            hostMenu.Opening += (_, e) =>
            {
                foreach (ToolStripItem item in hostMenu.Items) item.Enabled = selected is not null || item == markItem || item == scheduleItem || item == loadItem || item == diagnosisItem;
                markItem.Enabled = isRunning;
            };
            lstHosts.ContextMenuStrip = hostMenu;
            FormClosing += (_, e) =>
            {
                // Windows asks every program before it ends the session, and the end can still be called off (another program refuses, the
                // person cancels): the window then stays open. At that question only what must not be lost is saved; the monitoring is taken
                // down once the close is sure (FormClosed). Any other close is sure here.
                if (e.CloseReason != CloseReason.WindowsShutDown) TearDown();
                FlushAutoLogAtExit();
                SaveSettings(tell: e.CloseReason is not (CloseReason.WindowsShutDown or CloseReason.TaskManagerClosing), tellFailure: false);
            };
        }

        private void chkCompact_CheckedChanged(object? sender, EventArgs e) => ApplyCompact(chkCompact.Checked);

        // Compact = small, always on top, and minimizing goes to the notification
        // area instead of the taskbar (see OnResize).
        private void ApplyCompact(bool compact)
        {
            TopMost = compact;
            foreach (var c in detailControls) c.Visible = !compact;

            // The sizes are in pixels at 100 %: scaled to this screen, like the controls inside.
            if (compact)
            {
                // The compact window has a size of its own and cannot be dragged: remember the one the user had.
                // A maximized window has no normal size of its own on screen: the one it will have when restored is its RestoreBounds less the
                // frame and the title bar, which the style of the window gives (not Size less ClientSize: a minimized window is only a title bar).
                if (FormBorderStyle == FormBorderStyle.Sizable)
                    normalClientSize = WindowState == FormWindowState.Normal ? ClientSize : WindowSizing.RestoredClient(RestoreBounds.Size, SizeFromClientSize(Size.Empty));
                WindowState = FormWindowState.Normal;
                MinimumSize = Size.Empty;
                FormBorderStyle = FormBorderStyle.FixedSingle;
                MaximizeBox = false;
                ClientSize = DpiScale.Scale(CompactSize, DeviceDpi);
                // The figures under the big result are centred in the compact window, as the result and the button above them are: the label takes
                // the whole width and the rest of the height, and centres each line.
                lblStats.AutoSize = false;
                lblStats.TextAlign = ContentAlignment.TopCenter;
                lblStats.SetBounds(0, lblStats.Top, ClientSize.Width, Math.Max(0, ClientSize.Height - lblStats.Top));
                return;
            }

            // The full window: the figures at the left, as the designer put them, the size of their text.
            lblStats.TextAlign = ContentAlignment.TopLeft;
            lblStats.AutoSize = true;
            lblStats.Left = DpiScale.Scale(new Size(30, 0), DeviceDpi).Width;

            // Back to the full window: resizable, never smaller than what its controls need, at the size it had before
            // compact mode, or the size saved at the last close, or the default.
            var minimum = DpiScale.Scale(FullSize, DeviceDpi);
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = true;
            MinimumSize = SizeFromClientSize(minimum);
            var saved = WindowSizing.Restore(settings.WindowWidth, settings.WindowHeight, FullSize);
            ClientSize = normalClientSize ?? (saved is Size s ? DpiScale.Scale(s, DeviceDpi) : minimum);
            normalClientSize = null;
        }

        // The size the full window had when it went compact (null otherwise).
        private Size? normalClientSize;

        // The window and its texts in the colours of the theme: the dark ones the designer draws, or the system's in a high-contrast theme, where the
        // person has chosen the colours they can read (the graph already followed it, and so do the timeline and incidents windows). The labels
        // and boxes whose colour is fixed by the designer are remembered as they were (darkTexts); the three whose colour is set as the run goes
        // (the state, the big result, the diagnosis) take the theme at each setting and are drawn again here. In the usual theme nothing is
        // changed: this runs at the start only for a high-contrast theme, and when the theme changes.
        private bool highContrast;
        private readonly List<(Control Control, Color Dark)> darkTexts = new();

        private void ApplyTheme()
        {
            highContrast = SystemInformation.HighContrast;
            BackColor = UiColors.FormBack(highContrast);
            foreach (var (control, dark) in darkTexts) control.ForeColor = UiColors.Themed(dark, highContrast);
            ShowRunState();
            RenderSelected();
        }

        protected override void OnSystemColorsChanged(EventArgs e)
        {
            base.OnSystemColorsChanged(e);
            if (SystemInformation.HighContrast || highContrast) ApplyTheme();   // in a high-contrast theme (its colours may have changed), or just left it
        }

        // Where the window can grow: the extra width goes to the right column (host list, profile box, buttons), the extra height to the
        // host list and the graph; what sits at the bottom stays at the bottom. Without this a bigger window is just empty space.
        private void ApplyAnchors()
        {
            const AnchorStyles T = AnchorStyles.Top, B = AnchorStyles.Bottom, L = AnchorStyles.Left, R = AnchorStyles.Right;
            (Control Control, AnchorStyles Anchor)[] rules =
            {
                (graphLatency, T | B | L),
                (lblInterval, B | L), (numInterval, B | L), (lblTimeout, B | L), (numTimeout, B | L), (lblSize, B | L), (numSize, B | L),
                (lblSlow, B | L), (numSlow, B | L), (lblLoss, B | L), (numLoss, B | L), (lblMos, B | L), (numMos, B | L), (lblDownAfter, B | L), (numDownAfter, B | L),
                (chkAlert, B | L), (chkSaveLog, B | L), (chkGroup, B | L),
                (lblProfile, T | L), (cboProfile, T | L | R),(btnSaveProfile, T | R), (btnDeleteProfile, T | R),
                (lstHosts, T | B | L | R), (lblDiagnosis, B | L | R),
                (btnAddHost, B | L), (btnRemoveHost, B | R),
                (btnExport, B | L), (btnIncidents, B | R), (chkCompare, B | L),
                (btnReport, B | L | R), (btnTimeline, B | L), (btnOpenLog, B | R),
                (btnImportProfiles, B | L), (btnExportProfiles, B | R), (btnNetworkDiagnosis, B | L | R),
            };
            foreach (var (control, anchor) in rules) control.Anchor = anchor;
        }

        private void FitHostColumns() =>
            colHost.Width = ColumnFit.HostWidth(lstHosts.ClientSize.Width, SystemInformation.VerticalScrollBarWidth,
                colLast.Width + colAvg.Width + colLoss.Width + colMos.Width, DeviceDpi);

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (chkCompact.Checked && WindowState == FormWindowState.Minimized)
            {
                Hide();
                notifyIcon.Visible = true;
            }
        }

        // True until the first time the window is asked to show itself, when it was started with --minimized.
        private bool startHidden;

        // What this launch has to say (see LaunchWarnings): a box once the window is shown, and, started minimized, one balloon from
        // SetVisibleCore, since the window (and so its boxes) does not come up then.
        private readonly List<string> launchWarnings = new();

        // The texts of the main window in the language of Windows. The designer wrote the English ones; they are set again here from the
        // table (English comes out as it was: a test compares the two), the accelerator keys with them.
        private void LocalizeWindow()
        {
            lblAddress.Text = Loc.T("ui.addr");
            btnStartStop.Text = Loc.T("ui.start");
            lblInterval.Text = Loc.T("ui.interval");
            lblTimeout.Text = Loc.T("ui.timeout");
            lblSize.Text = Loc.T("ui.size");
            lblSlow.Text = Loc.T("ui.slow");
            lblLoss.Text = Loc.T("ui.loss");
            lblMos.Text = Loc.T("ui.mos");
            lblDownAfter.Text = Loc.T("ui.downafter");
            chkSaveLog.Text = Loc.T("ui.savelog");
            chkGroup.Text = Loc.T("ui.group");
            chkAlert.Text = Loc.T("ui.alert");
            colHost.Text = Loc.T("ui.col.host");
            colLast.Text = Loc.T("ui.col.last");
            colAvg.Text = Loc.T("ui.col.avg");
            colLoss.Text = Loc.T("ui.col.loss");
            colMos.Text = Loc.T("ui.col.mos");
            btnAddHost.Text = Loc.T("ui.btn.add");
            btnRemoveHost.Text = Loc.T("ui.btn.remove");
            btnExport.Text = Loc.T("ui.btn.export");
            btnIncidents.Text = Loc.T("ui.btn.incidents", 0);
            btnReport.Text = Loc.T("ui.btn.report");
            btnTimeline.Text = Loc.T("ui.btn.timeline");
            btnOpenLog.Text = Loc.T("ui.btn.openlog");
            btnImportProfiles.Text = Loc.T("ui.btn.importprof");
            btnExportProfiles.Text = Loc.T("ui.btn.exportprof");
            btnNetworkDiagnosis.Text = Loc.T("ui.btn.netdiag");
            chkCompact.Text = Loc.T("ui.compact");
            chkCompare.Text = Loc.T("ui.compare");
            lblProfile.Text = Loc.T("ui.profile");
            btnSaveProfile.Text = Loc.T("ui.save");
            btnDeleteProfile.Text = Loc.T("ui.delete");
            numInterval.AccessibleName = Loc.T("ui.an.interval");
            numTimeout.AccessibleName = Loc.T("ui.an.timeout");
            numSize.AccessibleName = Loc.T("ui.an.size");
            numSlow.AccessibleName = Loc.T("ui.an.slow");
            numLoss.AccessibleName = Loc.T("ui.an.loss");
            numMos.AccessibleName = Loc.T("ui.an.mos");
            numDownAfter.AccessibleName = Loc.T("ui.an.downafter");
            lstHosts.AccessibleName = Loc.T("ui.an.hosts");
            cboProfile.AccessibleName = Loc.T("ui.an.profile");
            btnSaveProfile.AccessibleName = Loc.T("ui.an.saveprofile");
            btnDeleteProfile.AccessibleName = Loc.T("ui.an.deleteprofile");
        }

        private void WarnAtLaunch(string text)
        {
            launchWarnings.Add(text);
            Shown += (_, _) => MessageBox.Show(text, "PingTool");
        }

        // Application.Run shows the main window once: with --minimized that one request is turned down, so the window never
        // appears (not even for a frame) and the notification icon is the only trace; double-clicking it shows the window for real.
        // The handle is created anyway, so that the message loop can run what the window would have started from Shown.
        protected override void SetVisibleCore(bool value)
        {
            if (startHidden)
            {
                startHidden = false;
                value = false;
                if (!IsHandleCreated) CreateHandle();
                notifyIcon.Visible = true;
                if (launchWarnings.Count > 0) BeginInvoke(() => ShowBalloon(LaunchWarnings.Balloon(launchWarnings), ToolTipIcon.Warning));
                if (startup.Start) BeginInvoke(() => { if (!isRunning) btnStartStop_Click(this, EventArgs.Empty); });
            }

            base.SetVisibleCore(value);
        }

        private void RestoreFromTray()
        {
            Show();
            WindowState = FormWindowState.Normal;
            Activate();
            notifyIcon.Visible = false;
        }

        // Recent addresses first, then the built-in ones not already listed.
        private void RefreshAddressList()
        {
            string typed = cmbAddress.Text;
            cmbAddress.Items.Clear();
            cmbAddress.Items.AddRange(settings.Recent.Concat(DefaultAddresses)
                .Distinct(TargetKey.Comparer).ToArray<object>());
            cmbAddress.Text = typed;
        }

        private void ApplySettings()
        {
            RefreshAddressList();
            if (settings.Address.Length > 0) cmbAddress.Text = settings.Address;

            numInterval.Value = Math.Clamp(settings.IntervalMs, (int)numInterval.Minimum, (int)numInterval.Maximum);
            numTimeout.Value = Math.Clamp(settings.TimeoutMs, (int)numTimeout.Minimum, (int)numTimeout.Maximum);
            numSize.Value = Math.Clamp(settings.PacketSize, (int)numSize.Minimum, (int)numSize.Maximum);
            numSlow.Value = Math.Clamp(settings.DegradedLatencyMs, (int)numSlow.Minimum, (int)numSlow.Maximum);
            numLoss.Value = Math.Clamp(settings.DegradedLossPercent, (int)numLoss.Minimum, (int)numLoss.Maximum);
            numMos.Value = (decimal)Limits.ClampMos(settings.DegradedMos);
            maintenance = settings.GetMaintenance();
            incidents.PlannedWhen = IsExpected;
            // The box turns the grouping on or off; the length of the window is the one of settings.json (10 s when it was never set).
            groupSeconds = settings.AlertGroupSeconds > 0 ? settings.AlertGroupSeconds : DefaultGroupSeconds;
            chkGroup.Checked = settings.AlertGroupSeconds > 0 && !settings.AlertGroupOff;
            alertGrouper.WindowSeconds = chkGroup.Checked ? groupSeconds : 0;
            chkGroup.CheckedChanged += (_, _) => alertGrouper.WindowSeconds = chkGroup.Checked ? groupSeconds : 0;
            toolTip.SetToolTip(chkGroup, Loc.T("ui.tip.group", groupSeconds));
            toolTip.SetToolTip(numMos, Loc.T("ui.tip.mos"));
            numDownAfter.Value = Math.Clamp(settings.DownAfter, (int)numDownAfter.Minimum, (int)numDownAfter.Maximum);
            chkAlert.Checked = settings.Alert;
            chkSaveLog.Checked = settings.SaveLog;
            if (settings.LogFolder.Length == 0) AutoLog.BringFromRoaming();
            toolTip.SetToolTip(chkSaveLog, Loc.T("ui.tip.savelog", settings.LogFolder.Length > 0 ? settings.LogFolder : AutoLog.DefaultFolder));
            chkCompact.Checked = settings.Compact;
            RefreshProfileList();
            cboProfile.Text = settings.ActiveProfile;

            // Targets and interval from the command line win for this launch (and are not saved: see SaveSettings).
            if (startup.IntervalMs is int ms)
                numInterval.Value = Math.Clamp(ms, (int)numInterval.Minimum, (int)numInterval.Maximum);
            IEnumerable<string> hostsOfThisLaunch = settings.Hosts;
            string? noGatewayText = null;
            if (startup.OverridesHosts)
            {
                var discovered = new List<string>();
                if (startup.Diagnose)
                {
                    discovered = DiagnosticTargets.Discover(out bool gatewayFound, out string whenMissing);
                    if (!gatewayFound) noGatewayText = whenMissing;
                }

                hostsOfThisLaunch = discovered.Concat(startup.Hosts);
            }

            // Started minimized, no window is shown (see SetVisibleCore): the balloon is what can say it then.
            if (noGatewayText is not null)
            {
                WarnAtLaunch(noGatewayText);   // with the reason when a card could not be read, taken now: the box comes later
            }
            // Same rule as typing an address: what the address box would refuse is left out, and said once the window is up.
            var validHosts = ProbeTarget.KeepValid(hostsOfThisLaunch.Distinct(TargetKey.Comparer), out int refused);
            foreach (var host in validHosts) AddHost(host);
            if (refused > 0)
                WarnAtLaunch(Loc.Count("ui.msg.refused", refused));
        }

        // tell: false when Windows is closing the session (a box would hold it up; the copy is made all the same).
        // tellFailure: false where a box would stop something that goes on without the file: the close of the window, the start of a monitoring
        // (nobody may be there to click). A save that failed is in crash.log in every case.
        private void SaveSettings(bool tell = true, bool tellFailure = true)
        {
            settings.Address = cmbAddress.Text.Trim();
            // What the command line imposed for this launch is not what the user chose: keep the saved values.
            if (!startup.OverridesHosts) settings.Hosts = sessions.Select(s => s.Address).ToList();
            if (startup.IntervalMs is null) settings.IntervalMs = (int)numInterval.Value;
            settings.TimeoutMs = (int)numTimeout.Value;
            settings.PacketSize = (int)numSize.Value;
            settings.DegradedLatencyMs = (int)numSlow.Value;
            settings.DegradedLossPercent = (int)numLoss.Value;
            settings.DegradedMos = (double)numMos.Value;
            settings.DownAfter = (int)numDownAfter.Value;
            settings.Alert = chkAlert.Checked;
            if (chkGroup.Checked) settings.AlertGroupSeconds = groupSeconds;
            settings.AlertGroupOff = !chkGroup.Checked && settings.AlertGroupSeconds > 0;   // never set with 0: seconds typed in the file later then turn it on
            settings.SaveLog = chkSaveLog.Checked;
            settings.Compact = chkCompact.Checked;
            // The size of the full window (what it was before compact mode, when compact now); a maximized window is not a size to keep.
            var full = normalClientSize ?? (WindowState == FormWindowState.Normal ? ClientSize : (Size?)null);
            if (full is Size f)
            {
                var b = WindowSizing.ToBase(f, DeviceDpi);
                settings.WindowWidth = b.Width;
                settings.WindowHeight = b.Height;
            }

            try
            {
                settings.Save(Settings.DefaultPath);
                if (tell && settings.KeptCopy is string copy) MessageBox.Show(Loc.T("st.changed", copy), "PingTool");
                if (tellFailure && SecretText.TellUnencrypted())
                    MessageBox.Show(Loc.T("st.plain", Settings.DefaultPath), "PingTool", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                CrashLog.TryAppend(CrashLog.DefaultPath, CrashLog.Entry(ex, DateTimeOffset.Now, AppVersion.Display, fatal: false));
                if (tellFailure) MessageBox.Show(Loc.T("st.notsaved", ex.Message, Settings.DefaultPath), "PingTool", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private HostSession? AddHost(string address)
        {
            if (string.IsNullOrWhiteSpace(address)) return null;
            // #family=both: the two entries of a dual-stack service (the IPv4 one and the IPv6 one), added together.
            if (ProbeTarget.TryPair(address, out var pair, out _))
            {
                HostSession? second = null;
                foreach (var one in pair) second = AddHost(one);
                return second;
            }

            var existing = sessions.Find(s => TargetKey.Same(s.Address, address));
            if (existing != null) return existing;

            settings.TargetOptions.TryGetValue(address, out var options);
            var (slow, loss, down) = TargetOptions.Effective(options, (int)numSlow.Value, (int)numLoss.Value, (int)numDownAfter.Value);
            var session = new HostSession(address, slow, loss, down, (double)numMos.Value) { Options = options, RunLimits = options is null ? null : TargetOptions.DescribeLimits(options) };
            sessions.Add(session);
            var item = new ListViewItem(new[] { session.DisplayName, "-", "-", "-", "-" }) { Tag = session };
            lstHosts.Items.Add(item);
            RenderRow(item);   // the hover text is there from the start, not after the first ping
            item.Selected = true;
            return session;
        }

        private void RefreshProfileList()
        {
            string typed = cboProfile.Text;
            cboProfile.Items.Clear();
            // The built-in diagnosis comes first: it is not saved, its targets are read from the network cards when it is picked.
            cboProfile.Items.Add(DiagnosticTargets.ProfileName);
            cboProfile.Items.AddRange(settings.Profiles.Select(p => p.Name).ToArray<object>());
            cboProfile.Text = typed;
        }

        // Keeps the current setup (the targets and the settings that shape the probing: see Profile) under the name typed in the box.
        // Not the window mode (compact) nor "Save the log to disk": those belong to the person's way of working, not to what is monitored.
        private void btnSaveProfile_Click(object? sender, EventArgs e)
        {
            if (!ProfileBook.TryName(cboProfile.Text, out string name, out string error))
            {
                MessageBox.Show(error, "PingTool");
                return;
            }

            var hosts = sessions.Select(s => s.Address).ToList();
            if (hosts.Count == 0)
            {
                string typed = cmbAddress.Text.Trim();
                if (!IsValidTarget(typed)) return;
                if (ProbeTarget.TryPair(typed, out var typedPair, out _)) hosts.AddRange(typedPair);
                else hosts.Add(typed);
            }

            if (ProfileBook.Find(settings.Profiles, name) is not null
                && MessageBox.Show(Loc.T("ui.msg.replaceprofile", name), "PingTool", MessageBoxButtons.YesNo) != DialogResult.Yes)
                return;

            // The names and own limits of this profile's hosts go with it.
            var profile = ProfileFromWindow(name, hosts, hosts.Where(settings.TargetOptions.ContainsKey)
                .ToDictionary(h => h, h => settings.TargetOptions[h], TargetKey.Comparer));

            if (!ProfileBook.Upsert(settings.Profiles, profile))
            {
                MessageBox.Show(Loc.T("ui.msg.maxprofiles", ProfileBook.MaxProfiles), "PingTool");
                return;
            }

            settings.ActiveProfile = name;
            RefreshProfileList();
            cboProfile.Text = name;
            SaveSettings();
        }

        // These targets, with the probing settings the window shows now.
        private Profile ProfileFromWindow(string name, List<string> hosts, Dictionary<string, TargetOptions> options) => new()
        {
            Name = name,
            Hosts = hosts,
            IntervalMs = (int)numInterval.Value,
            TimeoutMs = (int)numTimeout.Value,
            PacketSize = (int)numSize.Value,
            Alert = chkAlert.Checked,
            DegradedLatencyMs = (int)numSlow.Value,
            DegradedLossPercent = (int)numLoss.Value,
            DegradedMos = (double)numMos.Value,
            DownAfter = (int)numDownAfter.Value,
            TargetOptions = options,
        };

        private void btnDeleteProfile_Click(object? sender, EventArgs e)
        {
            var profile = ProfileBook.Find(settings.Profiles, cboProfile.Text);
            if (profile is null)
            {
                MessageBox.Show(Loc.T("ui.msg.pickdelete"), "PingTool");
                return;
            }

            if (MessageBox.Show(Loc.T("ui.msg.deleteprofile", profile.Name), "PingTool", MessageBoxButtons.YesNo) != DialogResult.Yes) return;

            ProfileBook.Remove(settings.Profiles, profile.Name);
            settings.ActiveProfile = "";
            cboProfile.Text = "";
            RefreshProfileList();
            SaveSettings();
        }

        // Every saved profile, as a file to keep or to give to a colleague.
        private void btnExportProfiles_Click(object? sender, EventArgs e)
        {
            if (settings.Profiles.Count == 0)
            {
                MessageBox.Show(Loc.T("ui.msg.noprofile"), "PingTool");
                return;
            }

            using var dialog = new SaveFileDialog
            {
                Filter = Loc.T("ui.dlg.profilesfilter"),
                FileName = "PingTool-profiles.json",
                DefaultExt = "json",
                OverwritePrompt = true,
            };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;

            try
            {
                AtomicFile.WriteAllText(dialog.FileName, ProfileExchange.Export(settings.Profiles));
                MessageBox.Show(Loc.Count("ui.msg.profileswritten", settings.Profiles.Count, dialog.FileName), "PingTool");
            }
            catch (IOException ex)
            {
                MessageBox.Show(Loc.T("ui.msg.writefail", ex.Message), "PingTool");
            }
            catch (UnauthorizedAccessException ex)
            {
                MessageBox.Show(Loc.T("ui.msg.writefail", ex.Message), "PingTool");
            }
        }

        // Reads a profiles file. Nothing of yours is replaced before the user has been shown which
        // profiles would be.
        private void btnImportProfiles_Click(object? sender, EventArgs e)
        {
            if (isRunning) return;

            using var dialog = new OpenFileDialog { Filter = Loc.T("ui.dlg.profilesfilter.all") };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;

            string text;
            try
            {
                if (new FileInfo(dialog.FileName).Length > ProfileExchange.MaxFileBytes)
                {
                    MessageBox.Show(Loc.T("ui.msg.profilestoolarge"), "PingTool");
                    return;
                }

                text = TargetList.IsListFile(dialog.FileName) ? TargetList.ReadText(dialog.FileName) : File.ReadAllText(dialog.FileName);
            }
            catch (IOException ex)
            {
                MessageBox.Show(Loc.T("ui.msg.readfail", ex.Message), "PingTool");
                return;
            }
            catch (UnauthorizedAccessException ex)
            {
                MessageBox.Show(Loc.T("ui.msg.readfail", ex.Message), "PingTool");
                return;
            }

            if (TargetList.IsListFile(dialog.FileName))
            {
                ImportTargetList(TargetList.Parse(text), TargetList.ProfileName(dialog.FileName));
                return;
            }

            if (!ProfileExchange.TryParse(text, out var imported, out string error))
            {
                MessageBox.Show(error, "PingTool");
                return;
            }

            var replaced = ProfileExchange.Replaced(settings.Profiles, imported.Profiles);
            string left = imported.ProfilesDropped + imported.TargetsDropped > 0
                ? Loc.T("ui.msg.leftout", Loc.Count("ui.n.profile", imported.ProfilesDropped), Loc.Count("ui.n.target", imported.TargetsDropped))
                    + (imported.Problem is null ? "" : "\n" + imported.Problem)
                : "";
            string question = Loc.Count("ui.msg.import", imported.Profiles.Count)
                + (replaced.Count > 0 ? Loc.T("ui.msg.replaced", string.Join(", ", replaced)) : "")
                + left;
            if (MessageBox.Show(question, "PingTool", MessageBoxButtons.YesNo) != DialogResult.Yes) return;

            int notFitting = ProfileExchange.Merge(settings.Profiles, imported.Profiles);
            RefreshProfileList();
            SaveSettings();
            if (notFitting > 0)
                MessageBox.Show(Loc.Count("ui.msg.notfit", notFitting, ProfileBook.MaxProfiles), "PingTool");
        }

        // A list of targets becomes a profile, once the person has seen what was read and which lines were left out, with the reason.
        private void ImportTargetList(TargetList.Result list, string name)
        {
            string rejected = list.Rejected.Count == 0 ? "" : Loc.T("ui.msg.list.rejected", list.Rejected.Count, FirstLines(list.Rejected, 8));
            if (list.Hosts.Count == 0)
            {
                MessageBox.Show(Loc.T("ui.msg.list.none") + rejected, "PingTool");
                return;
            }

            bool replaces = ProfileBook.Find(settings.Profiles, name) is not null;
            var shown = list.Hosts.Select(h => list.Options.GetValueOrDefault(h)?.Label is { } label ? label + " (" + h + ")" : h).ToList();
            string question = Loc.T("ui.msg.list", list.Hosts.Count, name, FirstLines(shown, 8)) + rejected + (replaces ? Loc.T("ui.msg.replaced", name) : "");
            if (MessageBox.Show(question, "PingTool", MessageBoxButtons.YesNo) != DialogResult.Yes) return;

            if (!ProfileBook.Upsert(settings.Profiles, ProfileFromWindow(name, list.Hosts, list.Options)))
            {
                MessageBox.Show(Loc.T("ui.msg.maxprofiles", ProfileBook.MaxProfiles), "PingTool");
                return;
            }

            RefreshProfileList();
            SaveSettings();
        }

        private static string FirstLines(List<string> lines, int max) =>
            string.Join("\n", lines.Take(max)) + (lines.Count > max ? "\n" + Loc.T("ui.msg.list.more", lines.Count - max) : "");

        // Targets = default gateway, DNS servers and Internet references (see DiagnosticTargets); every other setting stays as it is.
        private void ApplyDiagnosis()
        {
            if (isRunning) return;

            var targets = DiagnosticTargets.Discover(out bool gatewayFound, out string noGatewayText);
            ApplyProfile(new Profile
            {
                Name = DiagnosticTargets.ProfileName,
                Hosts = targets,
                IntervalMs = (int)numInterval.Value,
                TimeoutMs = (int)numTimeout.Value,
                PacketSize = (int)numSize.Value,
                Alert = chkAlert.Checked,
                DegradedLatencyMs = (int)numSlow.Value,
                DegradedLossPercent = (int)numLoss.Value,
                DegradedMos = (double)numMos.Value,
                DownAfter = (int)numDownAfter.Value,
            });

            if (!gatewayFound)
                MessageBox.Show(noGatewayText, "PingTool");
        }

        // Picking a profile replaces the target list and clears the figures. Nothing to ask when nothing would be lost; else the
        // user is told what, and "No" puts the box back on the profile that is really applied.
        private bool ConfirmReplace()
        {
            // The built-in diagnosis is not saved (its targets are read from the network again), so it never counts as lost work.
            bool diagnosisActive = string.Equals(settings.ActiveProfile, DiagnosticTargets.ProfileName, StringComparison.Ordinal);
            bool unsavedList = !diagnosisActive
                && !ProfileBook.SameTargets(sessions.Select(s => s.Address), ProfileBook.Find(settings.Profiles, settings.ActiveProfile));
            bool figures = log.Count > 0;
            if (!unsavedList && !figures) return true;

            string lost = unsavedList && figures ? Loc.T("ui.msg.lost.both")
                : unsavedList ? Loc.T("ui.msg.lost.list")
                : Loc.T("ui.msg.lost.figures");
            if (MessageBox.Show(Loc.T("ui.msg.applyloses", lost), "PingTool",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes) return true;

            cboProfile.Text = settings.ActiveProfile;
            return false;
        }

        private void cboProfile_SelectionChangeCommitted(object? sender, EventArgs e)
        {
            if (!isRunning && !ConfirmReplace()) return;
            if (string.Equals(cboProfile.SelectedItem?.ToString(), DiagnosticTargets.ProfileName, StringComparison.Ordinal))
            {
                ApplyDiagnosis();
                return;
            }

            var profile = ProfileBook.Find(settings.Profiles, cboProfile.SelectedItem?.ToString());
            if (profile is not null) ApplyProfile(profile);
        }

        // Replaces the target list and the settings with the profile's. Only while stopped: the box
        // is locked during a run.
        private void ApplyProfile(Profile profile)
        {
            if (isRunning) return;

            numSlow.Value = Math.Clamp(profile.DegradedLatencyMs, (int)numSlow.Minimum, (int)numSlow.Maximum);
            numLoss.Value = Math.Clamp(profile.DegradedLossPercent, (int)numLoss.Minimum, (int)numLoss.Maximum);
            numMos.Value = (decimal)Limits.ClampMos(profile.DegradedMos);
            numDownAfter.Value = Math.Clamp(profile.DownAfter, (int)numDownAfter.Minimum, (int)numDownAfter.Maximum);
            numInterval.Value = Math.Clamp(profile.IntervalMs, (int)numInterval.Minimum, (int)numInterval.Maximum);
            numTimeout.Value = Math.Clamp(profile.TimeoutMs, (int)numTimeout.Minimum, (int)numTimeout.Maximum);
            numSize.Value = Math.Clamp(profile.PacketSize, (int)numSize.Minimum, (int)numSize.Maximum);
            chkAlert.Checked = profile.Alert;

            // The profile's names and limits for its hosts replace the ones of the same addresses (AddHost reads them), and a host it says
            // nothing about goes back to the global limits, not to those of the profile that was loaded before.
            ProfileBook.ApplyTargetOptions(settings.TargetOptions, profile);

            sessions.Clear();
            lstHosts.Items.Clear();
            selected = null;
            int skipped = 0;
            foreach (var host in profile.Hosts)
            {
                if (ProbeTarget.TryParse(host, out _, out _)) AddHost(host);
                else skipped++;
            }

            // The figures of the previous setup mean nothing for this one.
            log.Clear();
            incidents.Clear();
            UpdateIncidentButton();
            hasRun = false;
            ShowRunState();
            RenderSelected();

            settings.ActiveProfile = profile.Name;
            SaveSettings();

            if (skipped > 0)
                MessageBox.Show(Loc.Count("ui.msg.profileskipped", skipped), "PingTool");
        }

        // False (with a message) when the text is not a valid target.
        private static bool IsValidTarget(string address)
        {
            if (ProbeTarget.WantsPair(address))
            {
                if (ProbeTarget.TryPair(address, out _, out string pairProblem)) return true;
                MessageBox.Show(pairProblem, "PingTool");
                return false;
            }

            if (ProbeTarget.TryParse(address, out _, out string problem)) return true;
            MessageBox.Show(problem, "PingTool");
            return false;
        }

        private void btnAddHost_Click(object? sender, EventArgs e)
        {
            string address = cmbAddress.Text.Trim();
            if (IsValidTarget(address)) AddHost(address);
        }

        private void btnRemoveHost_Click(object? sender, EventArgs e)
        {
            if (selected == null) return;
            var item = lstHosts.SelectedItems.Count > 0 ? lstHosts.SelectedItems[0] : null;
            sessions.Remove(selected);
            if (item != null) lstHosts.Items.Remove(item);
            selected = null;
            RenderSelected();
        }

        private async void btnExport_Click(object? sender, EventArgs e)
        {
            if (log.Count == 0)
            {
                MessageBox.Show(Loc.T("ui.msg.noexport"), "PingTool");
                return;
            }

            using var dialog = new SaveFileDialog
            {
                Filter = Loc.T("ui.dlg.csvfilter"),
                FileName = $"pingtool-{DateTime.Now:yyyyMMdd-HHmmss}.csv",
            };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;

            // Written on another thread, as the report is (btnReport_Click): a big log, or a share that is slow or gone, must not freeze the
            // window nor delay the probes, which come back to its thread. The notes and settings are copied here; the log takes its own
            // picture under its lock (WriteCsv). The button is off until it is over.
            string target = dialog.FileName;
            var notes = networkEvents.ToList();
            var settingsRows = loggedSettings.ToList();
            btnExport.Enabled = false;
            Cursor = Cursors.WaitCursor;
            try
            {
                await Task.Run(() =>
                {
                    // UTF-8 with BOM so Excel reads accented host names correctly.
                    using var writer = new StreamWriter(target, false, new System.Text.UTF8Encoding(true));
                    log.WriteCsv(writer, notes, settingsRows);   // the notes of the person and the settings of the run go with the pings
                });
                if (closing || IsDisposed) return;

                // The file is not the whole session once the log has let its oldest pings go: say so.
                if (log.DroppedNote is string dropped)
                    MessageBox.Show(Loc.T("ui.msg.incomplete", dropped, log.Entries.First().Time.ToLocalTime().ToString("G", CultureInfo.CurrentCulture),
                        chkSaveLog.Text.Replace("&", "", StringComparison.Ordinal)), "PingTool");   // the label as it is on screen: without the & that marks the key
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (!closing && !IsDisposed) MessageBox.Show(Loc.T("ui.msg.writefail", ex.Message), "PingTool");
            }
            finally
            {
                if (!IsDisposed)
                {
                    Cursor = Cursors.Default;
                    btnExport.Enabled = true;
                }
            }
        }

        private void lstHosts_SelectedIndexChanged(object? sender, EventArgs e)
        {
            selected = lstHosts.SelectedItems.Count > 0 ? (HostSession)lstHosts.SelectedItems[0].Tag! : null;
            RenderSelected();
        }

        private async void btnStartStop_Click(object sender, EventArgs e)
        {
            if (!isRunning)
            {
                // The list is what gets pinged. The box only matters when the list is
                // empty (old behaviour: ping the typed address); it is read once, here,
                // and the loops use the address stored in their session.
                if (sessions.Count == 0)
                {
                    string address = cmbAddress.Text.Trim();
                    if (!IsValidTarget(address)) return;

                    AddHost(address);
                }
                else if (chkCompact.Checked && !ConfirmCompactTarget()) return;

                foreach (var s in sessions) settings.AddRecent(s.Address);
                RefreshAddressList();
                SaveSettings(tellFailure: false);

                isRunning = true;
                hasRun = true;
                alertGrouper.Reset();
                btnStartStop.Text = Loc.T("ui.stop");   // the same key as Start: one button, one key
                SetSettingsEnabled(false);
                ShowRunState();

                // The limits may have been changed since the hosts were added: each session takes the
                // ones in the boxes (it builds a fresh monitor with them).
                foreach (var s in sessions)
                {
                    var (slow, loss, down) = TargetOptions.Effective(s.Options, (int)numSlow.Value, (int)numLoss.Value, (int)numDownAfter.Value);
                    s.ApplyThresholds(slow, loss, down, (double)numMos.Value);
                    s.RunLimits = s.Options is null ? null : TargetOptions.DescribeLimits(s.Options);
                    s.Reset();
                }
                runStart = DateTimeOffset.Now;
                runSettings = new RunSettings((int)numInterval.Value, (int)numTimeout.Value, (int)numSize.Value, (int)numSlow.Value, (int)numLoss.Value, (int)numDownAfter.Value, (double)numMos.Value);
                log.Clear();
                StartAutoLog();
                // What each target is measured with, for the log files: the limits are its own when it has some.
                loggedSettings = sessions.Select(s =>
                {
                    var (slow, loss, down) = TargetOptions.Effective(s.Options, runSettings.DegradedLatencyMs, runSettings.DegradedLossPercent, runSettings.DownAfter);
                    return new LoggedSettings(runStart, s.Address, runSettings with { DegradedLatencyMs = slow, DegradedLossPercent = loss, DownAfter = down });
                }).ToList();
                foreach (var s in loggedSettings) autoLog?.AddSettings(s);
                webhookWarned.Clear();
                noticed.Clear();
                networkEvents.Clear();
                networkReadFailureSaid = false;
                lastNetwork = NetworkWatch.Snapshot(out _);
                wifi = new WifiTracker();
                wifiHistory.Clear();
                trafficHistory.Clear();
                dnsHistory.Clear();
                busiestChannel = null;
                wifiTimer.Start();
                PollWifi();
                PollDns();
                incidents.Clear();
                UpdateIncidentButton();
                foreach (ListViewItem item in lstHosts.Items) RenderRow(item);
                RenderSelected();
                // One source per run, owned by this call: a quick Stop then Start
                // must not have the old run dispose the new run's source.
                var runCts = new CancellationTokenSource();
                cts = runCts;
                // This run's own route captures: a newer run (quick Stop then Start) gets its own list,
                // so this one never waits for, or clears, someone else's.
                var runCaptures = new List<Task>();
                pathCaptures = runCaptures;

                try
                {
                    await Task.WhenAll(sessions.ToArray().Select(s => StartPinging(s, runCts.Token)));
                }
                catch (OperationCanceledException)
                {
                    // Stop: expected, nothing to say.
                }
                // Anything else is an error nobody foresaw: it is NOT swallowed here (it only went to the debugger, so the monitoring
                // stopped with no word to the user). It leaves this handler once the finally below has put the screen back, reaches the
                // window-thread handler of Program (written to the crash log, one box per run) and PingTool carries on.
                finally
                {
                    // The loops ended by themselves (every host failed), not through Stop: the run
                    // is over, so the screen says so NOW. Only for THIS run: after a quick Stop then
                    // Start, the old run finishing must not end the new one. It comes BEFORE waiting
                    // for the captures: nobody cancelled them, and a route trace can last ~20 s, during
                    // which the screen would have stayed on "Running" with nothing being measured.
                    if (ReferenceEquals(cts, runCts) && isRunning) FinishRun();

                    // A capture still tracing uses the token: let it end (Stop cancels it) before the
                    // token's source is released.
                    await Task.WhenAll(runCaptures.ToArray());

                    runCts.Dispose();
                    if (ReferenceEquals(cts, runCts)) cts = null;   // not a newer run's token
                }
            }
            else
            {
                FinishRun();
                cts?.Cancel();
            }
        }

        // Compact mode hides the list, so the address box looks like THE target. With a list already there only the list is pinged:
        // a new address typed in the box would be ignored without a word. Same rule as Enter in the box (AddressBoxEnter), but asked.
        // False = do not start.
        private bool ConfirmCompactTarget()
        {
            string typed = cmbAddress.Text.Trim();
            bool inList = sessions.Any(s => TargetKey.Same(s.Address, typed));
            switch (AddressBoxEnter.Decide(typed, listIsEmpty: false, inList))
            {
                case EnterOutcome.Refuse:
                    IsValidTarget(typed);   // says why; nothing starts on a list that leaves out what was typed
                    return false;
                case EnterOutcome.AddAndStart:
                    string watched = string.Join(", ", sessions.Take(3).Select(s => s.DisplayName)) + (sessions.Count > 3 ? Loc.Count("ui.and.more", sessions.Count - 3) : "");
                    var answer = MessageBox.Show(this,
                        Loc.T("ui.start.ask", typed, watched),
                        "PingTool", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                    if (answer == DialogResult.Cancel) return false;
                    if (answer == DialogResult.Yes) AddHost(typed);
                    return true;
                default:
                    return true;
            }
        }

        // A new run: whatever the previous run could not write yet is NOT dropped (the balloon said it would be retried) and is not waited
        // for either (a share that does not answer would freeze the window at Start): the same log goes on when the folder is the same,
        // otherwise the old one is retired, and the timer writes both in the background.
        private void StartAutoLog()
        {
            string folder = settings.LogFolder.Length > 0 ? settings.LogFolder : AutoLog.DefaultFolder;
            var previous = autoLog;
            autoLog = AutoLog.Next(previous, chkSaveLog.Checked ? folder : null, retiredLogs, note => ShowBalloon(note, ToolTipIcon.Warning));
            if (!ReferenceEquals(autoLog, previous))
            {
                autoLogWarned = false;
                droppedReported = 0;
                dropWarned = false;
            }

            // The timer keeps running after Stop: pings still in flight are written by the next tick.
            autoLogTimer.Enabled = autoLog is not null || retiredLogs.Count > 0;
        }

        // A file that cannot be written (open in a spreadsheet, disk full) never stops the monitoring:
        // one balloon says so, the entries wait and go out at the next tick that works (FlushAutoLogInBackground).
        // At exit what is queued must be written NOW, but for at most AutoLog.CloseWait: the window does not stay open on a dead share.
        private void FlushAutoLogAtExit() => AutoLog.FlushWithin(autoLog, retiredLogs, AutoLog.CloseWait);

        // What cannot be undone at closing: the loops stop BEFORE FormClosed disposes the notification icon and the tooltip (a ping
        // answering during the close would touch them, and the controls, after disposal), the timers and the network events too.
        private void TearDown()
        {
            closing = true;
            cts?.Cancel();
            autoLogTimer.Stop();
            trayIconTimer.Stop();
            networkTimer.Stop();
            wifiTimer.Stop();
            System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
            System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
            webhooks?.Dispose();
        }

        // The timer's flush: the disk work (a share that went away can hold a write for tens of seconds, once per file) runs off the
        // window's thread, one flush at a time, so the window never freezes on it; the result is read back here.
        private async void FlushAutoLogInBackground()
        {
            var log = autoLog;
            var retired = retiredLogs.ToList();
            try
            {
                Task<bool?> own = log?.FlushInBackground() ?? Task.FromResult<bool?>(null);
                Task<List<AutoLog>> others = retired.Count == 0
                    ? Task.FromResult(new List<AutoLog>())
                    : AutoLog.FlushRetiredInBackground(retired);   // one flush at a time for each log, like the current one
                bool? written = await own;
                var emptied = await others;
                if (closing || IsDisposed) return;

                retiredLogs.RemoveAll(emptied.Contains);
                if (log is null)
                {
                    if (retiredLogs.Count == 0) autoLogTimer.Stop();
                    return;
                }

                // null: the flush of an earlier tick is still on the disk and reports for itself when it ends.
                // Not the current log any more (a new run changed the folder meanwhile): its state is not the window's.
                if (written is bool done && ReferenceEquals(log, autoLog)) ReportFlush(log, done);
            }
            catch (Exception ex)
            {
                // Anything the flush did not expect is said once, like a file that cannot be written: monitoring goes on.
                System.Diagnostics.Debug.WriteLine($"Log flush failed: {ex}");
                if (!closing && !IsDisposed && !autoLogWarned)
                {
                    autoLogWarned = true;
                    ShowBalloon(Loc.T("log.notwritten", ex.Message), ToolTipIcon.Warning);
                }
            }
        }

        // What a flush says to the user. One balloon for a failure, not one per tick.
        private void ReportFlush(AutoLog log, bool written)
        {
            // What there is to say, and the state of the telling afterwards, are worked out by FlushNotices (and tested there).
            var (state, balloons) = FlushNotices.After(new FlushState(autoLogWarned, droppedReported, dropWarned), written, closing,
                log.LastError, log.DropNote, log.Dropped);
            (autoLogWarned, droppedReported, dropWarned) = (state.Warned, state.Reported, state.DropWarned);
            if (log.TakeDamagedNote() is string damaged) balloons.Add(damaged);
            foreach (string text in balloons) ShowBalloon(text, ToolTipIcon.Warning);
        }

        // Back to the idle screen: button, locked settings, state word, stale-value cue.
        private void FinishRun()
        {
            if (closing) return;
            isRunning = false;
            wifiTimer.Stop();
            btnStartStop.Text = Loc.T("ui.start");
            SetSettingsEnabled(true);
            ShowRunState();
            RenderSelected();
        }

        // Word and colour: the value on screen is only live while "Running".
        private void ShowRunState()
        {
            lblState.Text = isRunning ? Loc.T("ui.state.running") : hasRun ? Loc.T("ui.state.stopped") : "";
            lblState.ForeColor = UiColors.Themed(isRunning ? Color.LimeGreen : Color.Silver, highContrast);
        }

        private void SetSettingsEnabled(bool enabled)
        {
            cmbAddress.Enabled = enabled;
            numInterval.Enabled = enabled;
            numTimeout.Enabled = enabled;
            numSize.Enabled = enabled;
            numSlow.Enabled = enabled;
            numLoss.Enabled = enabled;
            numMos.Enabled = enabled;
            numDownAfter.Enabled = enabled;
            chkSaveLog.Enabled = enabled;
            btnAddHost.Enabled = enabled;
            btnRemoveHost.Enabled = enabled;
            cboProfile.Enabled = enabled;
            btnSaveProfile.Enabled = enabled;
            btnDeleteProfile.Enabled = enabled;
            btnImportProfiles.Enabled = enabled;
        }

        // One host's loop. An error it cannot survive (0.0.0.0 and :: make Dns throw
        // ArgumentException, a 300-character name ArgumentOutOfRangeException) ends THAT
        // host and shows why. It must not escape: Task.WhenAll would fail and the screen
        // would stay on "Running" with nothing being measured.
        private async Task StartPinging(HostSession session, CancellationToken token)
        {
            // The route is followed for as long as the host is pinged, and no longer: a loop that ends by itself cancels nothing else.
            using var pinged = CancellationTokenSource.CreateLinkedTokenSource(token);
            var route = session.WatchRouteAsync(PingHopProbe.Create(RouteWatch.TimeoutMs), pinged.Token);
            try
            {
                await PingLoop(session, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Ping loop for {session.Address} ended: {ex}");
                // After Stop the screen is not touched (as for a reply that lands late): with a quick Stop then Start, the failure of the OLD
                // loop would be counted as a ping of the NEW run.
                if (!token.IsCancellationRequested) UpdatePingUI(session, -1, token, PingFailure.From(ex));
            }
            finally
            {
                await pinged.CancelAsync();
                await route;   // never throws
            }
        }

        private async Task PingLoop(HostSession session, CancellationToken token)
        {
            string address = session.Address;
            // The box validates what is typed, but a hand-edited settings.json can hold anything:
            // a bad address ends THIS host with the reason (see StartPinging).
            if (!ProbeTarget.TryParse(address, out var target, out string problem))
                throw new ArgumentException(problem);

            // The numeric boxes are locked while running, so one read is enough.
            int interval = (int)numInterval.Value;
            int timeout = (int)numTimeout.Value;
            byte[] buffer = new byte[(int)numSize.Value];

            using Ping ping = new Ping();   // Stop reaches a ping in flight through the token given to ProbeRunner

            // Resolve first so the IP shows even for a host that never answers.
            // Not for dns://, whose probe IS the lookup and sets the address itself.
            if (target.Kind != ProbeKind.Dns)
            {
                try
                {
                    var resolved = await Dns.GetHostAddressesAsync(target.Host, token);
                    if (resolved.Length > 0) session.SetIp(resolved[0]);
                }
                catch (SocketException ex)
                {
                    Debug.WriteLine($"DNS lookup of {address} failed: {ex.SocketErrorCode}");
                    session.SetUnresolved();
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }

            if (session == selected) RenderSelected();

            while (!token.IsCancellationRequested)
            {
                var probeClock = Stopwatch.StartNew();
                try
                {
                    // Ping, TCP connect, web request or name lookup, depending on the prefix typed.
                    var outcome = await ProbeRunner.RunAsync(target, timeout, ping, buffer, token);

                    // A reply that lands after Stop must not touch the display.
                    if (token.IsCancellationRequested) break;

                    if (outcome.Error is not null) Debug.WriteLine($"Probe of {address} threw: {outcome.Error}");

                    // What actually answered beats what DNS listed first.
                    if (outcome.Ip is not null) session.SetIp(outcome.Ip);
                    UpdatePingUI(session, outcome.Rtt, token, outcome.Failure);
                    RaiseNotice(session, outcome.Warning);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }

                try
                {
                    // Probes start one interval apart, whatever the answer took (see Cadence).
                    await Task.Delay(Cadence.WaitMs(interval, probeClock.ElapsedMilliseconds), token);
                }
                catch (TaskCanceledException)
                {
                    break;
                }
            }
        }

        // `token` = the one of the run that made the ping (not the field cts, which a quick Stop then Start replaces, or which is null once
        // the run has ended): the route captures started from here are cancelled with THAT run.
        private void UpdatePingUI(HostSession session, long ping, CancellationToken token, PingFailure? failure = null)
        {
            if (closing) return;
            session.Add(ping, failure, DateTimeOffset.Now);
            var why = session.LastFailure;
            var entry = log.Add(DateTimeOffset.Now, session.Address, why?.Short ?? "OK", ping >= 0 ? ping : null, why?.Detail ?? "");
            autoLog?.Add(entry);
            var change = session.Monitor.Update(ping);
            incidents.Observe(DateTimeOffset.Now, session.Address, ping, session.LastFailure, change,
                session.Monitor.WindowLossPercent, session.Monitor.WindowAvgMs);
            if (change != HostChange.None) UpdateIncidentButton();
            // In a maintenance window the incident is recorded (marked planned) but nobody is told, until it ends (see Due). The windows are
            // those read from settings.json when PingTool started.
            var due = session.Due(IsExpected(DateTimeOffset.Now));
            // The outage the host just came back from, already closed by Observe above.
            TimeSpan? outage = due == HostChange.Up
                ? incidents.Incidents.LastOrDefault(i => i.Host == session.Address && i.Kind == IncidentKind.Outage)?.Duration(DateTimeOffset.Now)
                : null;
            Alert(session, due, outage);

            // Where do the answers stop? Trace the route the moment an outage is declared, and once
            // while the host is healthy, so the two can be compared.
            // An outage declared before the address was known gets its route now that the address is there.
            Incident? traced = null;
            if (session.TakePendingCapture() is { } waiting)
            {
                StartPathCapture(session, waiting, token);
                traced = waiting;
            }

            if (change == HostChange.Down)
            {
                // The same outage is never traced twice (it may be the one that was waiting for the address).
                var current = incidents.Incidents.LastOrDefault(i => i.Host == session.Address && i.Kind == IncidentKind.Outage && i.Ongoing);
                if (!ReferenceEquals(current, traced)) StartPathCapture(session, current, token);
            }
            else if (ping >= 0 && !session.BaselineRequested)
                StartPathCapture(session, null, token);

            foreach (ListViewItem item in lstHosts.Items)
                if (item.Tag == session) RenderRow(item);

            // The comparison graph and the diagnosis read every host, not just the selected one.
            if (session == selected || chkCompare.Checked) RenderSelected();
            else RenderDiagnosis();
        }

        private static void RenderRow(ListViewItem item)
        {
            var s = (HostSession)item.Tag!;
            item.SubItems[0].Text = s.DisplayName;
            // A long name is cut by the narrow column: the whole of it (and the address behind a name) shows on hover.
            item.ToolTipText = s.Options?.Label is null ? s.Address : s.Options.Label + " (" + s.Address + ")";
            item.SubItems[1].Text = s.Last is null ? "-" : s.LastFailure?.Short ?? s.Last + " ms";
            item.SubItems[2].Text = s.Stats.Avg is null ? "-" : s.Stats.Avg.Value.ToString("0.#", CultureInfo.CurrentCulture);
            item.SubItems[3].Text = s.Stats.LossPercent is double loss ? loss.ToString("0.#", CultureInfo.CurrentCulture) + "%" : "-";
            item.SubItems[4].Text = s.Mos is double mos ? mos.ToString("0.0", CultureInfo.CurrentCulture) : "-";
        }

        // Everything the run measured until now, as the report and the network diagnosis read it.
        private ReportData CurrentData(DateTimeOffset now)
        {
            // What the measures were taken with, not what the boxes say now (they are editable again after Stop).
            var run = runSettings ?? new RunSettings((int)numInterval.Value, (int)numTimeout.Value, (int)numSize.Value, (int)numSlow.Value, (int)numLoss.Value, (int)numDownAfter.Value, (double)numMos.Value);
            return new ReportData(now, runStart, Environment.MachineName,
                AppVersion.Display,
                run.IntervalMs, run.TimeoutMs, run.PacketSize,
                run.DegradedLatencyMs, run.DegradedLossPercent,
                sessions.Select(s => new HostReport(s.Address, s.IpText, s.Monitor.State, s.Stats.Sent, s.Stats.Lost,
                    s.Stats.LossPercent, s.Stats.Min, s.Stats.Avg, s.Stats.Max, s.Stats.Jitter, s.History.ToArray(), s.Stats.Hours,
                    s.Options?.Label, s.RunLimits, s.Notice, s.Mos, s.Options?.Service, s.Route?.Figures(), s.Stats.First, s.Stats.LastAt, s.LargestPacket)).ToList(),
                Diagnosis.For(sessions.Select(s => s.ToTarget()).ToList()),
                incidents.Summary(now), incidents.Incidents.ToList(), NetworkEvents: networkEvents.ToList(), DownAfter: run.DownAfter, DegradedMos: run.DegradedMos, Wifi: wifiHistory.Samples, Traffic: trafficHistory.Samples, Dns: dnsHistory.Samples, Neighbors: busiestChannel, Load: LoadTestForm.LastLoad);
        }

        // The likely causes and the measures behind them, live, without saving a report (from NetworkAnalyzer).
        private void btnNetworkDiagnosis_Click(object? sender, EventArgs e)
        {
            using var dialog = new NetworkDiagnosisForm(() => sessions.Any(s => s.Last is not null) ? CurrentData(DateTimeOffset.Now) : null, owner =>
            {
                using var load = new LoadTestForm(MarkLoad);
                load.ShowDialog(owner);
            });
            dialog.ShowDialog(this);
        }

        // A report for someone who does not have PingTool: one self-contained HTML file.
        private async void btnReport_Click(object? sender, EventArgs e)
        {
            if (sessions.All(s => s.Last is null))
            {
                MessageBox.Show(Loc.T("ui.msg.noreport"), "PingTool");
                return;
            }

            var data = CurrentData(DateTimeOffset.Now);

            // The pings of the same moment as the figures above (a copy): the monitoring goes on behind the boxes that follow, and the
            // archive would hold pings, even a whole outage, that its report does not count.
            var pings = log.Entries;
            long dropped = log.Dropped;

            // What to hide from the reader first: the pseudonyms are worked out on a copy of the data, the window keeps the real ones.
            if (ReportMaskingForm.Ask(this, ref data) is not { } masking) return;
            var masked = ReportAnonymizer.Mask(data, masking);

            using var dialog = new SaveFileDialog
            {
                // The archive holds the report, the measures (every ping) and the probe settings, all under the same pseudonyms.
                Filter = Loc.T("ui.dlg.reportfilter"),
                FileName = $"pingtool-report-{DateTime.Now:yyyyMMdd-HHmmss}.html",
            };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;

            // Building the file and writing it - to a network share that is slow or gone, it can take a long time - runs on another thread,
            // so the window answers and the probes go on being timed meanwhile. The button is off until it is over, so that two reports do
            // not run at once.
            var measures = ReportAnonymizer.MaskEntries(masked, pings);
            string target = dialog.FileName;
            bool archive = dialog.FilterIndex == 2;
            btnReport.Enabled = false;
            Cursor = Cursors.WaitCursor;
            try
            {
                string saved = await Task.Run(() => ReportArchive.Save(target, archive, masked.Data, measures, dropped));
                if (closing || IsDisposed) return;

                ReportMaskingForm.ShowKey(this, masked.Key);
                FileOpener.OfferToOpen(this, "ui.saved.report", saved);   // where it is, and the offer to open it
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (!closing && !IsDisposed) MessageBox.Show(Loc.T("ui.msg.writefail", ex.Message), "PingTool");
            }
            finally
            {
                if (!IsDisposed)
                {
                    Cursor = Cursors.Default;
                    btnReport.Enabled = true;
                }
            }
        }

        // outage = the incident to attach the route to; null = the healthy baseline of the host.
        private void StartPathCapture(HostSession session, Incident? outage, CancellationToken token)
        {
            // A token that is already cancelled belongs to a run that is over: its capture would end at once, and the list below is the
            // one of the run in progress (pathCaptures is replaced at each Start), so nothing of an old run is added to it. Not reachable
            // today (the loops leave before UpdatePingUI once cancelled); this keeps it so.
            if (token.IsCancellationRequested) return;

            if (session.Ip is not { } ip)
            {
                // No address yet: an outage keeps its place in line and is traced at the first ping after the address is known (see
                // UpdatePingUI); the baseline needs no waiting list, it is asked again at the next reply by itself.
                if (outage is not null) session.CaptureWhenAddressKnown(outage);
                return;
            }
            if (outage is null) session.BaselineRequested = true;
            pathCaptures.Add(CapturePathAsync(session, ip, outage, session.Epoch, token));
        }

        // `epoch`: the run of the session when the capture began. A result that comes back after a new run began (see HostSession.Epoch)
        // is dropped, so that the route of an old run never becomes the reference of the new one.
        private static async Task CapturePathAsync(HostSession session, IPAddress ip, Incident? outage, int epoch, CancellationToken token)
        {
            try
            {
                var path = await TraceRunner.RunAsync(session.Address, ip, PingHopProbe.Create(1000), DateTimeOffset.Now, token: token);
                if (outage is null) session.PublishBaseline(epoch, path);
                else session.PublishOutagePath(epoch, outage, path);
            }
            catch (OperationCanceledException)
            {
                // Stop or close: the trace is simply abandoned.
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Path capture for {session.Address} failed: {ex}");
                if (outage is null) session.BaselineFailed(epoch);   // the baseline is asked again at a next reply (a few times)
            }
        }

        // A readable name and limits of its own for the selected host. Kept in settings.json by address (and in the profiles
        // saved afterwards); the name shows at once, the limits from the next Start.
        private void EditSelectedTarget()
        {
            if (selected is not { } session) return;

            using var dialog = new TargetOptionsForm(session.Address, session.Options,
                (int)numSlow.Value, (int)numLoss.Value, (int)numDownAfter.Value,
                () => log.Entries.Where(e => e.Host == session.Address).Select(e => new LimitSuggestion.Sample(e.Time, e.RttMs ?? -1, IsExpected(e.Time))).ToList());
            if (dialog.ShowDialog(this) != DialogResult.OK) return;

            session.Options = dialog.Result;
            if (dialog.Result is null) settings.TargetOptions.Remove(session.Address);
            else settings.TargetOptions[session.Address] = dialog.Result;

            foreach (ListViewItem item in lstHosts.Items) if (ReferenceEquals(item.Tag, session)) RenderRow(item);
            RenderSelected();
            SaveSettings();
        }

        // A task of the Task Scheduler that runs PingTool without a window (see ScheduledMeasure). The targets are saved first: that is
        // what the task reads when it starts.
        private void ScheduleMeasurement()
        {
            SaveSettings();
            string folderDefault = settings.LogFolder.Length > 0 ? Path.Combine(settings.LogFolder, "reports") : Path.Combine(AutoLog.DefaultFolder, "reports");
            using var dialog = new ScheduleForm(settings.Profiles.Select(p => p.Name).ToList(), folderDefault, settings.Webhooks.Count > 0);
            dialog.ShowDialog(this);
        }

        // A note of something done by hand, kept with the events of the run (timeline, report). Not saved after the run: the events are not.
        private void MarkEvent()
        {
            if (!isRunning) return;

            using var dialog = new AnnotationForm(selected?.DisplayName, selected?.Address);
            if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Result is not { } note) return;

            networkEvents.Add(note);
            KeepNote(note);
        }

        // The note goes to the log files too (when "Save the log" is on): to the file of its target, or of every target when it applies to all,
        // so that a night looked at again from the files still has it. Without the log files it lasts as long as the run, as it did.
        private void KeepNote(NetworkEvent note)
        {
            if (autoLog is null) return;
            var hosts = note.Target is null ? sessions.Select(s => s.Address) : new[] { note.Target };
            foreach (string host in hosts.Distinct(TargetKey.Comparer))
                autoLog.Add(new LogEntry(note.Time, host, PingLog.NoteStatus, null, note.ToRemark()));
        }

        // While the line is filled on purpose, and a little after (the pings of that time are still in the window of the monitors).
        private (DateTimeOffset From, DateTimeOffset? To)? loadTest;
        private static readonly TimeSpan AfterLoad = TimeSpan.FromSeconds(15);

        // Times when a fault is expected: nobody is told, and the incident is marked planned.
        private bool IsExpected(DateTimeOffset time) =>
            maintenance.IsActive(time) || loadTest is { } t && time >= t.From && (t.To is null || time <= t.To + AfterLoad);

        private void TestUnderLoad()
        {
            using var dialog = new LoadTestForm(MarkLoad);
            dialog.ShowDialog(this);
        }

        // On the timeline and in the report, so that what the test did to the measures is not taken for a fault of the line.
        private void MarkLoad(bool begins)
        {
            var now = DateTimeOffset.Now;
            loadTest = begins ? (now, null) : (loadTest?.From ?? now, now);
            if (!isRunning || NetworkEvent.FromNote(Loc.T(begins ? "lt.mark.start" : "lt.mark.end"), now, null) is not { } note) return;
            networkEvents.Add(note);
            KeepNote(note);
        }

        private void TraceSelected()
        {
            if (selected is null) return;
            if (selected.Ip is not { } ip)
            {
                MessageBox.Show(Loc.T("ui.msg.noaddress", selected.Address), "PingTool");
                return;
            }

            using var dialog = new TraceForm(selected, ip);
            dialog.ShowDialog(this);
        }

        private void TestPacketSize()
        {
            if (selected is not { } session) return;
            if (session.Ip is not { } ip)
            {
                MessageBox.Show(Loc.T("ui.msg.noaddress", session.Address), "PingTool");
                return;
            }

            using var dialog = new PacketSizeForm(session, ip);
            dialog.ShowDialog(this);
            session.LargestPacket = dialog.Result ?? session.LargestPacket;   // a test that was closed early does not take the last one away
        }

        // The whole session of a host, not just the last 180 pings of the live graph.
        private void btnTimeline_Click(object? sender, EventArgs e)
        {
            var snapshot = log.Entries;   // one copy of the log for this window
            var hosts = sessions.Select(s => s.Address).Where(a => snapshot.Any(x => x.Host == a)).ToList();
            if (hosts.Count == 0)
            {
                MessageBox.Show(Loc.T("ui.msg.noshow"), "PingTool");
                return;
            }

            using var dialog = new TimelineForm(snapshot, incidents.Incidents.ToList(), hosts, selected?.Address, log.DroppedNote, networkEvents.ToList(), wifiHistory.Samples);
            dialog.ShowDialog(this);
        }

        private const long MaxLogFileBytes = 200L * 1024 * 1024;

        // Looks again at a recorded night: one or several log files (the CSV of the export, or the daily files of
        // "Save the log to disk"). Reading and replaying happen off the window's thread; the result is read-only.
        private async void btnOpenLog_Click(object? sender, EventArgs e)
        {
            using var dialog = new OpenFileDialog
            {
                Filter = Loc.T("ui.dlg.logfilter"),
                Multiselect = true,
                InitialDirectory = Directory.Exists(settings.LogFolder.Length > 0 ? settings.LogFolder : AutoLog.DefaultFolder)
                    ? (settings.LogFolder.Length > 0 ? settings.LogFolder : AutoLog.DefaultFolder) : "",
            };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;

            string[] paths = dialog.FileNames;
            btnOpenLog.Enabled = false;
            Cursor = Cursors.WaitCursor;
            try
            {
                var (replay, entries, error) = await Task.Run(() => LoadLogs(paths));
                // The window can be closed while a big file is read: nobody is left to show it to, and a box or a viewer opened over a window
                // that is gone throws (ShowDialog: InvalidOperationException, MessageBox with that owner: ObjectDisposedException).
                if (closing || IsDisposed) return;

                if (replay is null || entries is null)
                {
                    MessageBox.Show(error, "PingTool");
                    return;
                }

                using var viewer = new LogViewerForm(replay, entries,
                    paths.Length == 1 ? Path.GetFileName(paths[0]) : Loc.T("ui.logfiles", paths.Length));
                viewer.ShowDialog(this);
            }
            finally
            {
                if (!IsDisposed)
                {
                    Cursor = Cursors.Default;
                    btnOpenLog.Enabled = true;
                }
            }
        }

        internal static (ReplayResult? Replay, List<LogEntry>? Entries, string? Error) LoadLogs(string[] paths)
        {
            var all = new List<LogEntry>();
            var allNotes = new List<NetworkEvent>();
            var allSettings = new List<LoggedSettings>();
            foreach (string path in paths)
            {
                string name = Path.GetFileName(path);
                string text;
                try
                {
                    if (new FileInfo(path).Length > MaxLogFileBytes) return (null, null, Loc.T("ui.log.toolarge", name));
                    text = File.ReadAllText(path);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return (null, null, Loc.T("ui.log.readfail", name, ex.Message));
                }

                if (!PingLogReader.TryParse(text, out var part, out var partNotes, out var partSettings, out string error)) return (null, null, name + ": " + error);
                all.AddRange(part);
                allSettings.AddRange(partSettings);
                allNotes.AddRange(partNotes);
                if (all.Count > PingLogReader.MaxEntries) return (null, null, Loc.T("ui.log.toomany"));
            }

            all = LogReplay.OneSpelling(all);
            // A note written to the files of several targets (it applies to all of them) is one note.
            var notes = allNotes.Distinct().Take(PingLogReader.MaxNotes).ToList();
            return (LogReplay.Run(all) with { Notes = notes, Settings = allSettings.Distinct().ToList() }, all, null);
        }

        private void UpdateIncidentButton() =>
            btnIncidents.Text = Loc.T("ui.btn.incidents", incidents.Incidents.Count.ToString(CultureInfo.CurrentCulture));

        private void btnIncidents_Click(object? sender, EventArgs e)
        {
            var now = DateTimeOffset.Now;
            using var dialog = new IncidentsForm(incidents.Incidents, incidents.Summary(now), now, trafficHistory.Samples);
            dialog.ShowDialog(this);
        }

        private void chkCompare_CheckedChanged(object? sender, EventArgs e) => RenderSelected();

        // The sentence that compares the targets: where the fault most likely is.
        private void RenderDiagnosis()
        {
            lblDiagnosis.Text = Diagnosis.For(sessions.Select(s => s.ToTarget()).ToList()) ?? "";
            toolTip.SetToolTip(lblDiagnosis, lblDiagnosis.Text);   // the box is small: with the lines about a service, the whole text comes up here
            lblDiagnosis.ForeColor = UiColors.Themed(sessions.Any(s => s.Monitor.State != HostState.Up) ? UiColors.SmallTextRed : Color.Silver, highContrast);
            RenderTrayIcon();
        }

        private HostState? trayState;   // what the icon of the notification area shows now (null = the plain icon)

        // The worst state of the targets, on the icon and in its text: the window can stay hidden. Called after every ping, so the picture is
        // only made again when the state changes.
        private void RenderTrayIcon()
        {
            var seen = isRunning ? sessions.Where(s => s.Last is not null).Select(s => s.Monitor.State).ToList() : new List<HostState>();
            HostState? worst = seen.Count == 0 ? null : seen.Max();
            string text = TrayText(seen);
            if (notifyIcon.Text != text) notifyIcon.Text = text;
            if (worst == trayState) return;

            var old = notifyIcon.Icon;
            notifyIcon.Icon = AppIcon.LoadFor(worst, SystemInformation.SmallIconSize);
            old?.Dispose();
            trayState = worst;
        }

        internal static string TrayText(IReadOnlyCollection<HostState> seen)
        {
            if (seen.Count == 0) return "PingTool";
            int down = seen.Count(s => s == HostState.Down), slow = seen.Count(s => s == HostState.Degraded);
            var parts = new List<string>();
            if (down > 0) parts.Add(Loc.Count("ui.tray.down", down));
            if (slow > 0) parts.Add(Loc.Count("ui.tray.slow", slow));
            return "PingTool - " + (parts.Count == 0 ? Loc.Count("ui.tray.up", seen.Count) : string.Join(", ", parts));
        }

        // Big value, stats and graph all follow the host selected in the list.
        private void RenderSelected()
        {
            if (closing) return;
            Text = AppVersion.Title(selected?.DisplayName);
            if (chkCompare.Checked)
            {
                // The right edge is "now" while the run goes on; once it is stopped it is the last ping made, so the picture does not slide
                // away from what it holds. The interval is the one the run started with (the box can be changed after Stop).
                var lastPing = sessions.Select(s => s.HistoryTimes.LastOrDefault()).DefaultIfEmpty().Max();
                var edge = isRunning || lastPing == default ? DateTimeOffset.Now : lastPing;
                var every = TimeSpan.FromMilliseconds(runSettings?.IntervalMs ?? (int)numInterval.Value);
                graphLatency.ShowAll(sessions.Select((s, i) => new GraphSeries(s.DisplayName, HostPalette.ColorFor(i), s.History, s.HistoryTimes)).ToList(), edge, every);
            }
            else
                graphLatency.Show(selected?.History);
            RenderDiagnosis();
            UpdateStatsUI();

            long? ping = selected?.Last;
            if (ping is null)
            {
                lblPingResult.Text = "---";
                lblPingResult.ForeColor = UiColors.Themed(Color.Silver, highContrast);
            }
            else
            {
                ShowPing(ping.Value, selected?.LastFailure);

                // Stopped: keep the number but drop the green/orange/red verdict,
                // which would pass an old reading off as a live one.
                if (!isRunning && hasRun) lblPingResult.ForeColor = UiColors.Themed(Color.Silver, highContrast);
            }

            // The full sentence is on hover (the label only has room for a word); empty when there is no value.
            toolTip.SetToolTip(lblPingResult, ResultHint.For(ping, selected?.LastFailure, !isRunning && hasRun));
        }

        private void ShowPing(long ping, PingFailure? failure)
        {
            if (ping >= 0)
            {
                lblPingResult.Text = ping + " ms";

                // Steps of the host's own "slow" limit (what the state and the report use), not fixed 50 and 100 ms.
                lblPingResult.ForeColor = UiColors.Themed(HostMonitor.LatencyBand(ping, selected?.Monitor.LatencyMs ?? HostMonitor.DefaultLatencyMs) switch
                {
                    0 => Color.LimeGreen,
                    1 => Color.Orange,
                    _ => Color.Tomato,
                }, highContrast);
            }
            else
            {
                lblPingResult.Text = (failure ?? PingFailure.Timeout).Short;
                lblPingResult.ForeColor = UiColors.Themed(Color.Tomato, highContrast);
            }
        }

        private void Alert(HostSession session, HostChange change, TimeSpan? outage)
        {
            if (closing || change == HostChange.None || !chkAlert.Checked) return;

            var monitor = session.Monitor;
            string text = AlertMessage.For(session.DisplayName, change, monitor.WindowLossPercent, monitor.WindowAvgMs, outage, monitor.Voice);
            var alert = new HeldAlert(session.Address, session.DisplayName, change, text, outage, DateTimeOffset.Now, session.Options?.Service);

            // The optional grouping: down and up alerts wait for the window to close, then go out as one (see AlertGrouper).
            if (alertGrouper.Hold(alert, out bool first))
            {
                if (first)
                    Task.Delay(TimeSpan.FromSeconds(alertGrouper.WindowSeconds)).ContinueWith(_ => PostToWindow(() => FlushAlerts(change)), TaskScheduler.Default);
                return;
            }

            Deliver(alert);
        }

        private void FlushAlerts(HostChange change)
        {
            var items = alertGrouper.Take(change);
            if (items.Count == 0 || !chkAlert.Checked) return;

            // The targets of a group told as down are followed until every one is back: then one more alert says so.
            alertGrouper.Announce(change == HostChange.Down ? items : Array.Empty<HeldAlert>());
            if (change == HostChange.Up && alertGrouper.Recovered(items, DateTimeOffset.Now) is { } everyone)
            {
                Deliver(new HeldAlert(items[0].Address, "", change, everyone, null, DateTimeOffset.Now), summary: true);
                return;
            }

            if (items.Count == 1) { Deliver(items[0]); return; }

            // The summary goes to the webhooks as a notice for the whole group: the host field is the first address, as in a notice.
            Deliver(new HeldAlert(items[0].Address, "", change, AlertGrouper.Summary(items), null, DateTimeOffset.Now), summary: true);
        }

        private void Deliver(HeldAlert alert, bool summary = false)
        {
            webhooks?.Send(new WebhookEvent(alert.Address, summary ? HostChange.Notice : alert.Change, alert.Text, alert.Outage, alert.Time));
            var (sound, icon) = alert.Change switch
            {
                HostChange.Down => (System.Media.SystemSounds.Hand, ToolTipIcon.Error),
                HostChange.Degraded => (System.Media.SystemSounds.Exclamation, ToolTipIcon.Warning),
                _ => (System.Media.SystemSounds.Asterisk, ToolTipIcon.Info),
            };

            sound.Play();
            ShowBalloon(alert.Text, icon);
        }

        private readonly AlertGrouper alertGrouper = new();
        private const int DefaultGroupSeconds = 10;
        private int groupSeconds = DefaultGroupSeconds;

        // These two events come from a system thread: the window is only touched through BeginInvoke.
        private void OnNetworkAddressChanged(object? sender, EventArgs e) => NetworkSignal();
        private void OnNetworkAvailabilityChanged(object? sender, System.Net.NetworkInformation.NetworkAvailabilityEventArgs e) => NetworkSignal();

        private void NetworkSignal()
        {
            // The networks the cards are on are kept for a minute (LocalNetworks.Lifetime); a change of address or of availability is exactly
            // what makes them out of date, and until the minute was over a host of the new network would be called "routed" or "on the
            // link" by the old one, in the diagnosis and the report. Forgotten here, on the system's thread (it takes its own lock): the
            // next question reads the cards again.
            LocalNetworks.Forget();
            PostToWindow(() =>
            {
                networkTimer.Stop();
                networkTimer.Start();
            });
        }

        // From any other thread (the webhook sender's, the system's): run `action` on the window's thread, unless the window is on its way out.
        // The handle can be destroyed between the check and BeginInvoke (the other thread cannot know), so BeginInvoke is guarded too, and
        // `closing` is read again where the action runs, which may be after the form began to close.
        private void PostToWindow(Action action)
        {
            if (closing || !IsHandleCreated) return;
            try
            {
                BeginInvoke(() =>
                {
                    if (!closing && !IsDisposed) action();
                });
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
                // The window is closing: what this was about no longer has anyone to be told.
            }
        }

        // The reading runs off the window's thread (Windows may take a moment to answer); its sentences are added here, to the same list as
        // the changes of address and gateway.
        // Each question has a limit of its own (2 s): nothing to cancel at Stop, an answer that comes after it is dropped.
        private async void PollDns()
        {
            if (dnsAsking || !isRunning || closing) return;

            dnsAsking = true;
            var history = dnsHistory;
            var started = runStart;
            try
            {
                var found = await Task.Run(() => history.ProbeAsync(CancellationToken.None));
                if (isRunning && runStart == started) history.Add(found);
            }
            catch (Exception ex) when (ex is System.Net.NetworkInformation.NetworkInformationException or InvalidOperationException) { }   // no card readable now: next turn
            finally { dnsAsking = false; }
        }

        private void PollWifi()
        {
            if (wifiReading || !isRunning || closing) return;

            wifiReading = true;
            var tracker = wifi;
            // The counters of the card too: they are read at the moment they are timed, the Wi-Fi (netsh) can take a second.
            Task.Run(() => (Traffic: (Time: DateTimeOffset.Now, Counters: TrafficHistory.Read()), Wifi: WifiWatch.Read())).ContinueWith(task => PostToWindow(() =>
            {
                wifiReading = false;
                if (!isRunning || tracker != wifi) return;

                var reading = task.IsCompletedSuccessfully ? task.Result.Wifi : new WifiReading(null);
                if (task.IsCompletedSuccessfully) trafficHistory.Add(task.Result.Traffic.Time, task.Result.Traffic.Counters);
                wifiHistory.Add(DateTimeOffset.Now, reading.State);
                if (reading.Neighbors is { } heard && (busiestChannel is null || heard.SameChannelStrong >= busiestChannel.Value.Seen.SameChannelStrong))
                    busiestChannel = (DateTimeOffset.Now, heard);
                foreach (string text in tracker.Observe(reading)) networkEvents.Add(new NetworkEvent(DateTimeOffset.Now, text));
            }), TaskScheduler.Default);
        }

        private void ReadNetworkChange()
        {
            networkTimer.Stop();
            // A reading that failed changes nothing: it is not "the network went away" (see NetworkWatch.Snapshot).
            var reading = NetworkWatch.Snapshot(out string? readError);
            (lastNetwork, string? text) = NetworkWatch.Compare(lastNetwork, reading, ref networkReadFailureSaid, readError);
            if (text is not null && isRunning && !closing) networkEvents.Add(new NetworkEvent(DateTimeOffset.Now, text));
        }

        // What a successful probe still has to say (a certificate about to expire): kept on the host for the report, and told ONCE
        // per host and per text, which changes with the day count - so a reminder a day, not a balloon at every probe.
        private readonly HashSet<string> noticed = new();

        private void RaiseNotice(HostSession session, string? text)
        {
            session.Notice = text;
            if (text is null || closing || !chkAlert.Checked || !noticed.Add(session.Address + "|" + text)) return;

            webhooks?.Send(new WebhookEvent(session.Address, HostChange.Notice, text, null, DateTimeOffset.Now));   // the host field is the address, as in Alert
            ShowBalloon(text, ToolTipIcon.Warning);
        }

        // One balloon per webhook and per run, not one per lost alert: a receiver that is down would otherwise
        // fill the screen. The address itself is never shown (see Settings.Webhooks).
        private void WebhookFailed(string label, string reason)
        {
            if (closing || !webhookWarned.Add(label)) return;
            ShowBalloon(Loc.T("ui.webhook.fail", label, reason), ToolTipIcon.Warning);
        }

        // The icon exists to carry the balloon. Once the balloon has had its time it goes away again,
        // unless the window is hidden in the notification area (then the icon is the way back in).
        // A timer rather than BalloonTipClosed: Windows 10/11 do not always raise that event, and a second
        // alert must not have its balloon cut by the end of the first one (each balloon restarts the timer).
        private void ShowBalloon(string text, ToolTipIcon icon)
        {
            notifyIcon.Visible = true;
            notifyIcon.ShowBalloonTip(5000, "PingTool", text, icon);
            trayIconTimer.Stop();
            trayIconTimer.Start();
        }

        private void HideTrayIconIfWindowShown()
        {
            trayIconTimer.Stop();
            if (Visible && !closing) notifyIcon.Visible = false;
        }

        private void UpdateStatsUI()
        {
            string ms(double? v) => v is null ? "-" : v.Value.ToString("0.#", CultureInfo.CurrentCulture);
            var stats = selected?.Stats ?? new SessionStats();
            string lossText = stats.LossPercent is null ? "-" : Loc.T("ui.stats.loss", ms(stats.LossPercent), stats.Lost, stats.Sent);
            lblStats.Text =
                Loc.T("ui.stats", ms(stats.Min), ms(stats.Avg), ms(stats.Max), ms(stats.Jitter), lossText) + "\n" +
                (selected?.IpText ?? "-") + "\n" +
                RecentStats.From(selected?.History ?? new Queue<long>()).Describe();
        }
    }

    // Live latency trace of one host's history (HostSession.HistorySize pings,
    // so three minutes at one per second). A timeout is a red tick on the
    // baseline, not a zero, so a lost packet cannot be mistaken for a fast one.
    internal sealed class LatencyGraph : Control
    {
        private const int MaxSamples = HostSession.HistorySize;
        private const int MaxLegend = 5;
        private int legendOffset, legendFirst, legendRows;   // the page of the legend shown, as drawn last (for the click and the tooltip)
        private float[] legendRowLeft = Array.Empty<float>();   // the left edge of each row as drawn, the "more" row last: the zone of the pointer
        private string legendTipText = "";
        private readonly ToolTip legendTip = new();
        private IReadOnlyList<GraphSeries> series = Array.Empty<GraphSeries>();
        private bool compare;
        private DateTimeOffset timeNow;   // the instant of the right edge, in compare mode
        private TimeSpan interval;        // the time between two pings of a run, in compare mode
        private GraphPalette palette = GraphPalette.For(SystemInformation.HighContrast);
        private static readonly System.Drawing.Drawing2D.DashStyle[] LinePatterns =
        {
            System.Drawing.Drawing2D.DashStyle.Solid, System.Drawing.Drawing2D.DashStyle.Dash,
            System.Drawing.Drawing2D.DashStyle.Dot, System.Drawing.Drawing2D.DashStyle.DashDot,
        };

        // The user switched to (or away from) a high-contrast theme while the program runs.
        protected override void OnSystemColorsChanged(EventArgs e)
        {
            base.OnSystemColorsChanged(e);
            palette = GraphPalette.For(SystemInformation.HighContrast);
            BackColor = palette.Back;
            Invalidate();
        }

        public LatencyGraph()
        {
            DoubleBuffered = true;
            BackColor = palette.Back;
            AccessibleName = Loc.T("ui.an.graph");
            AccessibleRole = AccessibleRole.Chart;
        }

        // What a screen reader gets: the picture says nothing, so the figures are read out from the data - computed when a
        // reader asks, not at every ping.
        private sealed class GraphAccessibleObject(LatencyGraph owner) : ControlAccessibleObject(owner)
        {
            // The figures of every host, and when the legend has several pages which one is shown and how to turn it.
            public override string? Description
            {
                get
                {
                    string text = GraphSummary.Describe(owner.series);
                    // From the page WANTED (legendOffset), held to what exists as the paint does, and not from what was drawn last (legendFirst,
                    // legendRows): a page turned now is announced before the repaint, and a reader that asks then would be told the page before
                    // it (or, after Show, a legend of no rows: page 1 of 1).
                    var (first, rows) = GraphLayout.LegendWindow(owner.series.Count, owner.legendOffset, MaxLegend);
                    if (!owner.compare || owner.series.Count <= rows) return text;
                    var (page, pages) = GraphLayout.LegendPage(owner.series.Count, first, rows);
                    return Loc.T("graph.legend.page", text, page, pages);
                }
            }
        }

        protected override AccessibleObject CreateAccessibilityInstance() => new GraphAccessibleObject(this);

        // One host. Draws the host's own queue: it is repainted, never copied.
        public void Show(IReadOnlyCollection<long>? history)
        {
            compare = false;
            series = history is null ? Array.Empty<GraphSeries>() : new[] { new GraphSeries("", Color.LimeGreen, history) };
            legendRows = 0;   // the legend as drawn last belongs to the old series: no tooltip from it until the repaint
            legendRowLeft = Array.Empty<float>();
            Invalidate();
        }

        // Every host on one shared scale AND one time axis: each ping is where its time puts it (now = the right edge, a ping one interval old
        // one column to the left), so a host that stopped being measured ends where it stopped and two hosts' pings of one moment line up.
        public void ShowAll(IReadOnlyList<GraphSeries> all, DateTimeOffset now, TimeSpan interval)
        {
            compare = true;
            series = all;
            timeNow = now;
            this.interval = interval;
            legendRows = 0;   // see Show
            legendRowLeft = Array.Empty<float>();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            // The labels are text like the rest of the window: ClearType, as the labels of the controls, not the grey smoothing GDI+ picks.
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            long top = Math.Max(50, series.Count == 0 ? 0 : series.Max(s => s.Samples.Count == 0 ? 0 : s.Samples.Max()));
            using var grey = new SolidBrush(palette.Text);
            g.DrawString(Loc.T("graph.ms", top.ToString(CultureInfo.CurrentCulture)), Font, grey, 2, 0);   // the unit through the table, as the spoken summary of the graph does
            g.DrawString("0", Font, grey, 2, Height - Font.Height);

            for (int i = 0; i < series.Count; i++) DrawSeries(g, series[i], top, i);
            if (compare) DrawLegend(g);
            else if (series.Count == 1) DrawP95(g, series[0].Samples, top);
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, ClientRectangle);   // where the keyboard is
        }

        private void DrawSeries(Graphics g, GraphSeries s, long top, int index)
        {
            // Where everything goes is computed by GraphLayout (and tested there); this only paints.
            var shapes = compare
                ? GraphLayout.Build(s.Samples, Width, Height, top, MaxSamples, s.Times, timeNow, interval)   // compared hosts: one time axis
                : GraphLayout.Build(s.Samples, Width, Height, top, MaxSamples);

            var color = palette.Series(index, s.Color);
            using var line = new Pen(color, palette.Width(index)) { DashStyle = LinePatterns[palette.Dash(index)] };
            // Alone, a loss is red; compared, it keeps its host's colour so you can tell whose it is.
            using var lost = new Pen(palette.Loss(compare, color), 2f);
            using var dot = new SolidBrush(color);

            foreach (var (from, to) in shapes.Lines) g.DrawLine(line, from.X, from.Y, to.X, to.Y);
            // A reply with no neighbour to be joined to (the first one, or one between two losses)
            // is a dot: as a line it would have no length and the reply would not show at all.
            foreach (var d in shapes.Dots) g.FillEllipse(dot, d.X - 2f, d.Y - 2f, 4f, 4f);
            var (tickBottom, tickTop) = GraphLayout.LossTick(index, series.Count, Height, compare);
            foreach (float x in shapes.LossXs) g.DrawLine(lost, x, tickBottom, x, tickTop);
        }

        // A dotted line at the recent p95: "95 % of the last pings were at or below this".
        private void DrawP95(Graphics g, IReadOnlyCollection<long> samples, long top)
        {
            if (RecentStats.From(samples).P95 is not double p95) return;

            float y = Height - 1 - (Height - 1f) * (float)p95 / top;
            using var pen = new Pen(palette.Text) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dot };
            g.DrawLine(pen, 0, y, Width, y);

            string label = Loc.T("graph.p95.label", p95.ToString("0", CultureInfo.CurrentCulture));
            using var brush = new SolidBrush(palette.Text);
            g.DrawString(label, Font, brush, Width - g.MeasureString(label, Font).Width - 2, Math.Max(0, y - Font.Height));
        }

        // MaxLegend lines at a time; with more hosts a click on the legend shows the next ones. Each line carries a sample of its curve
        // (colour and pattern), and the full name of a host is in the tooltip of its line (names are cut to fit the graph).
        private void DrawLegend(Graphics g)
        {
            var (first, rows) = GraphLayout.LegendWindow(series.Count, legendOffset, MaxLegend);
            legendOffset = legendFirst = first;
            legendRows = rows;
            var rowLefts = new List<float>();
            float y = 0;
            for (int i = first; i < first + rows; i++)
            {
                var s = series[i];
                string name = FitName(g, s.Name, Width * 0.4f);
                var color = palette.Series(i, s.Color);
                using var brush = new SolidBrush(color);
                float x = Width - g.MeasureString(name, Font).Width - 2;
                g.DrawString(name, Font, brush, x, y);
                using var sample = new Pen(color, palette.Width(i)) { DashStyle = LinePatterns[palette.Dash(i)] };
                float left = x - 4 - palette.SampleLength;
                g.DrawLine(sample, left, y + Font.Height / 2f, x - 4, y + Font.Height / 2f);
                rowLefts.Add(left);
                y += Font.Height;
            }

            if (series.Count > rows)
            {
                using var grey = new SolidBrush(palette.Text);
                string more = Loc.T("graph.legend.more", first + 1, first + rows, series.Count);
                float x = Width - g.MeasureString(more, Font).Width - 2;
                g.DrawString(more, Font, grey, x, y);
                rowLefts.Add(x);
            }

            legendRowLeft = rowLefts.ToArray();
        }

        // The name cut (with an ellipsis) until it fits `room` pixels: a character at a time, never through the two halves of an emoji.
        private string FitName(Graphics g, string name, float room) =>
            TextCut.Ellipsize(name, text => g.MeasureString(text, Font).Width <= room);

        // On a row of the legend, as wide as its own text and its sample of the curve: beside a short name the curve is the curve.
        private bool InLegend(Point p) =>
            compare && series.Count > 0 && GraphLayout.LegendHit(p.X, p.Y, Font.Height, legendRowLeft) >= 0;

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            // The left button turns the page. The others keep their own meaning (a right click is for a context menu, a middle click and a
            // wheel click for the wheel): they must not move the legend.
            if (e.Button != MouseButtons.Left || !InLegend(e.Location) || series.Count <= legendRows) return;
            TurnLegendPage(forward: true);   // the next page, round to the first
        }

        // One way to change the page, for the mouse and the keyboard alike: a screen reader is told the page changed whichever was used.
        private void TurnLegendPage(bool forward)
        {
            // From the page wanted, not the one drawn last: two turns before the repaint (a key held down) are two pages, not the same one twice.
            var (first, rows) = GraphLayout.LegendWindow(series.Count, legendOffset, MaxLegend);
            legendOffset = GraphLayout.NextLegendOffset(series.Count, first, rows, forward);
            ForgetLegendTip();
            Invalidate();
            AccessibilityNotifyClients(AccessibleEvents.DescriptionChange, -1);
        }

        // A new page puts other hosts under the pointer: the tip of the row it was on belongs to the page before. It is emptied and hidden;
        // the next move of the mouse (or the first tip after the repaint) says the name of the host that is there now.
        private void ForgetLegendTip()
        {
            legendTipText = "";
            legendTip.SetToolTip(this, "");
            legendTip.Hide(this);
        }

        // The same without a mouse: with the graph focused (Tab), Page Down shows the next page of the legend and Page Up the one before.
        // Only when there is more than one page; other keys are left to the window.
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (!compare || series.Count <= legendRows || e.Modifiers != Keys.None) return;
            if (e.KeyCode is not (Keys.PageDown or Keys.PageUp)) return;

            e.Handled = true;
            TurnLegendPage(forward: e.KeyCode == Keys.PageDown);
        }

        // The focus is shown, as on any control the keyboard can reach.
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int row = e.Y / Math.Max(1, Font.Height);
            string text = InLegend(e.Location) && row < legendRows ? series[legendFirst + row].Name : "";
            if (text == legendTipText) return;
            legendTipText = text;
            legendTip.SetToolTip(this, text);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) legendTip.Dispose();
            base.Dispose(disposing);
        }
    }

}