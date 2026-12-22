using System.Globalization;
using System.Net;

namespace PingTool
{
    // "Test the connection under load": see LoadTest. Started by hand, after a box that says how much data it can use.
    internal sealed class LoadTestForm : Form
    {
        // What was typed lasts as long as the program: the next test is most often the same one, after a change in the router.
        private static string lastDownload = LoadTest.DefaultDownload, lastUpload = LoadTest.DefaultUpload;
        private static int lastMegabytes = 100;
        internal static RouterSetup? LastRouter { get; private set; }   // the QoS of the router as typed last (null = never said)
        internal static LoadResult? LastLoad { get; private set; }   // the last test that ended, for the report (see Hypotheses)

        private readonly TextBox download, upload, verdict;
        private readonly NumericUpDown volume, limitDown, limitUp;
        private readonly ComboBox qos;
        private IReadOnlyList<LoadPhase>? phases;   // of the last test that ended: the verdict follows the QoS typed after it
        private readonly ListView list;
        private readonly Button start, close;
        private readonly Action<bool> loading;
        private CancellationTokenSource? running;
        private bool closeWhenDone;

        // loading: see LoadTest.RunAsync; called on the thread of the window.
        public LoadTestForm(Action<bool> loading)
        {
            this.loading = loading;
            Text = Loc.T("lt.title");
            ClientSize = new Size(640, 516);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = Color.FromArgb(64, 64, 64);

            Label Caption(string key, int x, int y, int width, int height = 20) =>
                new() { Text = Loc.T(key), ForeColor = Color.White, Location = new Point(x, y), Size = new Size(width, height) };

            Controls.Add(Caption("lt.intro", 12, 10, 616, 52));
            Controls.Add(Caption("lt.url.down", 12, 69, 180));
            download = new TextBox { Text = lastDownload, Location = new Point(196, 66), Size = new Size(432, 23), AccessibleName = Loc.T("lt.url.down") };
            Controls.Add(download);
            Controls.Add(Caption("lt.url.up", 12, 99, 180));
            upload = new TextBox { Text = lastUpload, Location = new Point(196, 96), Size = new Size(432, 23), AccessibleName = Loc.T("lt.url.up") };
            Controls.Add(upload);
            Controls.Add(Caption("lt.volume", 12, 129, 180));
            volume = new NumericUpDown { Minimum = 10, Maximum = 2000, Increment = 10, Value = lastMegabytes, Location = new Point(196, 126), Size = new Size(80, 23), AccessibleName = Loc.T("lt.volume") };
            Controls.Add(volume);
            var help = Caption("lt.url.help", 286, 129, 342, 36);
            help.ForeColor = Color.Silver;
            Controls.Add(help);

            list = new ListView { View = View.Details, FullRowSelect = true, GridLines = true, Location = new Point(12, 170), Size = new Size(616, 144), HeaderStyle = ColumnHeaderStyle.Nonclickable, AccessibleName = Loc.T("lt.results") };
            foreach (var (key, width) in new[] { ("lt.col.phase", 190), ("lt.col.target", 170), ("lt.col.median", 70), ("lt.col.p95", 60), ("lt.col.loss", 60), ("lt.col.pings", 50) })
                list.Columns.Add(Loc.T(key), DpiScale.Scale(new Size(width, 0), DeviceDpi).Width);
            Controls.Add(list);

            verdict = new TextBox
            {
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Location = new Point(12, 324), Size = new Size(616, 112),
                BorderStyle = BorderStyle.None, BackColor = BackColor, ForeColor = Color.White, AccessibleName = Loc.T("lt.verdict"),
            };
            Controls.Add(verdict);

            // The QoS of the router, read by the person in its settings: nothing is sent to the router.
            Controls.Add(Caption("rq.label", 12, 447, 110));
            qos = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(126, 444), Size = new Size(200, 23), AccessibleName = Loc.T("rq.label") };
            qos.Items.AddRange(new object[] { Loc.T("rq.t.unknown"), Loc.T("rq.t.off"), Loc.T("rq.t.priority"), Loc.T("rq.t.limit"), Loc.T("rq.t.sqm") });
            Controls.Add(qos);
            Controls.Add(Caption("rq.down", 336, 447, 70));
            limitDown = new NumericUpDown { Maximum = 100_000, DecimalPlaces = 1, Location = new Point(408, 444), Size = new Size(80, 23), AccessibleName = Loc.T("rq.down") };
            Controls.Add(limitDown);
            Controls.Add(Caption("rq.up", 498, 447, 50));
            limitUp = new NumericUpDown { Maximum = 100_000, DecimalPlaces = 1, Location = new Point(548, 444), Size = new Size(80, 23), AccessibleName = Loc.T("rq.up") };
            Controls.Add(limitUp);
            var qosHelp = Caption("rq.help", 12, 472, 380, 36);
            qosHelp.ForeColor = Color.Silver;
            Controls.Add(qosHelp);
            qos.SelectedIndex = (int)(LastRouter?.Qos ?? RouterQos.Unknown);
            limitDown.Value = (decimal)(LastRouter?.DownMbps ?? 0);
            limitUp.Value = (decimal)(LastRouter?.UpMbps ?? 0);
            LimitsFollowQos();
            qos.SelectedIndexChanged += (_, _) => { LimitsFollowQos(); RouterChanged(); };
            limitDown.ValueChanged += (_, _) => RouterChanged();
            limitUp.ValueChanged += (_, _) => RouterChanged();

            start = new Button { Text = Loc.T("lt.start"), Location = new Point(404, 478), Size = new Size(120, 28), UseVisualStyleBackColor = true };
            close = new Button { Text = Loc.T("ui.close"), DialogResult = DialogResult.Cancel, Location = new Point(538, 478), Size = new Size(90, 28), UseVisualStyleBackColor = true };
            CancelButton = close;
            Controls.Add(start);
            Controls.Add(close);
            DpiScale.ScaleWindow(this);
            start.Click += async (_, _) =>
            {
                if (running is null) await Run();
                else running.Cancel();
            };
        }

        // A rate counts for a limit or SQM only.
        private void LimitsFollowQos() => limitDown.Enabled = limitUp.Enabled = qos.SelectedIndex is (int)RouterQos.Limit or (int)RouterQos.Sqm;

        private void RouterChanged()
        {
            double? Rate(NumericUpDown n) => n.Value > 0 ? (double)n.Value : null;
            LastRouter = new RouterSetup((RouterQos)Math.Max(0, qos.SelectedIndex), Rate(limitDown), Rate(limitUp));
            if (LastLoad is { } load) LastLoad = load with { Router = LastRouter };
            if (phases is not null && running is null) ShowVerdict();
        }

        private void ShowVerdict() =>
            verdict.Text = LoadTest.Verdict(phases!, CultureInfo.CurrentCulture, LastRouter).Replace("\n", "\r\n\r\n", StringComparison.Ordinal);

        // Closing stops the test first: the window goes once the line is free again, and the end of the load is marked.
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (running is not null)
            {
                closeWhenDone = true;
                running.Cancel();
                if (e.CloseReason != CloseReason.WindowsShutDown) e.Cancel = true;
            }

            base.OnFormClosing(e);
        }

        private async Task Run()
        {
            if (!LoadTest.TryUrl(download.Text, out string down) || !LoadTest.TryUrl(upload.Text, out string up) || down.Length + up.Length == 0)
            {
                MessageBox.Show(this, Loc.T("lt.url.bad"), "PingTool");
                return;
            }

            int megabytes = (int)volume.Value, directions = (down.Length > 0 ? 1 : 0) + (up.Length > 0 ? 1 : 0);
            string servers = string.Join(", ", new[] { down, up }.Where(u => u.Length > 0).Select(u => new Uri(u.Replace("{bytes}", "1", StringComparison.Ordinal)).Host).Distinct());
            if (MessageBox.Show(this, Loc.T("lt.confirm", megabytes * directions, servers), "PingTool", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

            (lastDownload, lastUpload, lastMegabytes) = (down, up, megabytes);
            using var stop = running = new CancellationTokenSource();
            start.Text = Loc.T("lt.stop");
            download.Enabled = upload.Enabled = volume.Enabled = false;
            list.Items.Clear();
            verdict.Text = Loc.T("lt.running");
            try
            {
                var (gateway, internet) = await Task.Run(Targets);
                phases = null;
                var done = await LoadTest.RunAsync(new LoadOptions(down, up, megabytes * 1_000_000L, gateway, internet), p => Show(p, gateway, internet), loading, stop.Token);
                LastLoad = new LoadResult(DateTimeOffset.Now, done, LastRouter);
                if (!IsDisposed)
                {
                    phases = done;
                    ShowVerdict();
                }
            }
            catch (OperationCanceledException)
            {
                if (!IsDisposed) verdict.Text = Loc.T("lt.stopped");
            }
            finally
            {
                running = null;
                if (!IsDisposed)
                {
                    start.Text = Loc.T("lt.start");
                    download.Enabled = upload.Enabled = volume.Enabled = true;
                    if (closeWhenDone) Close();
                }
            }
        }

        // The router (null when none was found) and one Internet reference, of the family the connection has: those of the diagnosis.
        private static (IPAddress? Gateway, IPAddress Internet) Targets()
        {
            var targets = DiagnosticTargets.Discover(out bool found, out _);
            string reference = targets.Contains(DiagnosticTargets.InternetReferencesIPv6[0]) ? DiagnosticTargets.InternetReferencesIPv6[0] : DiagnosticTargets.InternetReferences[0];
            return (found && IPAddress.TryParse(targets[0], out var gateway) ? gateway : null, IPAddress.Parse(reference));
        }

        private void Show(LoadPhase p, IPAddress? gateway, IPAddress internet)
        {
            if (IsDisposed) return;
            var c = CultureInfo.CurrentCulture;
            string phase = p.Kind switch { LoadKind.Idle => Loc.T("lt.idle"), LoadKind.Download => Loc.T("lt.download"), _ => Loc.T("lt.upload") };
            if (p.Kind != LoadKind.Idle) phase += $" ({p.Mbps.ToString("0.#", c)} Mbit/s)";
            void Row(string target, LoadFigures f) => list.Items.Add(new ListViewItem(new[]
            {
                phase, target, f.Median is double m ? m.ToString("0", c) + " ms" : "-", f.P95 is double q ? q.ToString("0", c) + " ms" : "-",
                Availability.FormatLoss(f.LossPercent, c) + " %", f.Sent.ToString(c),
            }));
            if (gateway is not null && p.Gateway is not null) Row(Loc.T("lt.router", gateway), p.Gateway);
            Row(Loc.T("lt.internet", internet), p.Internet);
        }
    }
}
