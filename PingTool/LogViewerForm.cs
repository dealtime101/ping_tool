using System.Globalization;

namespace PingTool
{
    // A recorded night, read back from PingTool log files (see LogReplay): the same timeline, incidents and HTML report
    // as live, for a session that is over - the application closed, or crashed, in the meantime.
    internal sealed class LogViewerForm : Form
    {
        private readonly ReplayResult replay;

        // `entries` is only read here, in the constructor and the handlers it creates (they capture the parameter): not a field.
        public LogViewerForm(ReplayResult replay, List<LogEntry> entries, string sources)
        {
            this.replay = replay;

            Text = Loc.T("ui.lv.title");
            ClientSize = new Size(560, 250);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = Color.FromArgb(64, 64, 64);

            var c = CultureInfo.CurrentCulture;
            string When(DateTimeOffset t) => t.ToLocalTime().ToString("G", c);
            var hosts = replay.Sessions.Keys.OrderBy(h => h, StringComparer.OrdinalIgnoreCase).ToList();
            string text = string.Join("\n", new[]
            {
                sources,
                Loc.T("ui.lv.span", When(replay.From), When(replay.To), IncidentLog.FormatDuration(replay.To - replay.From)),
                Loc.T("ui.lv.counts", entries.Count.ToString("N0", c), Loc.Count("ui.n.target", hosts.Count), string.Join(", ", hosts.Take(4)), hosts.Count > 4 ? ", ..." : ""),
                replay.Incidents.Summary(replay.To),
                Loc.T("ui.lv.limits", HostMonitor.DefaultLatencyMs.ToString(c), HostMonitor.DefaultLossPercent.ToString(c), HostMonitor.DefaultDownAfter.ToString(c)),
            });
            // A read-only box that scrolls, not a label of a fixed height: the sources (a file name, or how many files: never a path, see
            // Form1.btnOpenLog_Click) can be a long name, and the sentence on the
            // limits comes last, so a label cut the end off with no way to read it. (A TextBox breaks lines on CR LF only.)
            var info = new TextBox
            {
                Text = text.Replace("\n", "\r\n", StringComparison.Ordinal),
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BorderStyle = BorderStyle.None,
                BackColor = Color.FromArgb(64, 64, 64),
                ForeColor = Color.White,
                Location = new Point(12, 12),
                Size = new Size(536, 150),
                AccessibleName = Loc.T("ui.lv.an"),
            };

            var timeline = new Button { Text = Loc.T("ui.lv.timeline"), Location = new Point(12, 176), Size = new Size(170, 28), UseVisualStyleBackColor = true };
            var incidents = new Button { Text = Loc.T("ui.lv.incidents"), Location = new Point(190, 176), Size = new Size(170, 28), UseVisualStyleBackColor = true };
            var report = new Button { Text = Loc.T("ui.lv.report"), Location = new Point(368, 176), Size = new Size(180, 28), UseVisualStyleBackColor = true };
            var compare = new Button { Text = Loc.T("ui.lv.compare"), Location = new Point(12, 212), Size = new Size(220, 28), UseVisualStyleBackColor = true };
            var comparePc = new Button { Text = Loc.T("ui.lv.comparepc"), Location = new Point(240, 212), Size = new Size(210, 28), UseVisualStyleBackColor = true };
            var close = new Button { Text = Loc.T("ui.lv.close"), DialogResult = DialogResult.Cancel, Location = new Point(458, 212), Size = new Size(90, 28), UseVisualStyleBackColor = true };
            CancelButton = close;

            async Task Compare(bool otherPc)
            {
                // All but Close: the other log is read in the background, and a dialog opened meanwhile would have the next one of the
                // comparison (or its error) come up over it.
                var busy = new[] { timeline, incidents, report, compare, comparePc };
                foreach (var b in busy) b.Enabled = false;
                try { await CompareWith(entries, sources, otherPc); }
                finally { foreach (var b in busy) b.Enabled = true; }
            }

            compare.Click += async (_, _) => await Compare(otherPc: false);
            comparePc.Click += async (_, _) => await Compare(otherPc: true);

            timeline.Click += (_, _) =>
            {
                // The first target, if there is one: the reader of logs refuses a log with no ping, so there always is today; this window does not
                // depend on that rule being kept somewhere else (an empty list gave an exception from the click, not a timeline).
                using var dialog = new TimelineForm(entries, replay.Incidents.Incidents.ToList(), hosts, hosts.FirstOrDefault(), networkEvents: replay.Notes);
                dialog.ShowDialog(this);
            };
            incidents.Click += (_, _) =>
            {
                using var dialog = new IncidentsForm(replay.Incidents.Incidents, replay.Incidents.Summary(replay.To), replay.To);
                dialog.ShowDialog(this);
            };
            report.Click += (_, _) => SaveReport(entries);

            Controls.AddRange(new Control[] { info, timeline, incidents, report, compare, comparePc, close });
            DpiScale.ScaleWindow(this);
            ActiveControl = timeline;  // a text box that gets the focus first opens with its whole text selected
        }

        // Two periods side by side: this log and another one the person picks (a night before and a night after a new router, a cable, a
        // provider). The page opens in the browser like the report; see PeriodComparison for what it says and what it warns about.
        // otherPc: the other log is that of another PC over the same period (see PcComparison), not another period.
        private async Task CompareWith(List<LogEntry> entries, string sources, bool otherPc)
        {
            using var open = new OpenFileDialog { Filter = Loc.T("ui.dlg.logfilter"), Multiselect = true, Title = Loc.T("ui.lv.othertitle", sources) };
            if (open.ShowDialog(this) != DialogResult.OK) return;

            string[] paths = open.FileNames;
            Cursor = Cursors.WaitCursor;
            try
            {
                var (other, otherEntries, error) = await Task.Run(() => MainForm.LoadLogs(paths));
                // This window can be closed (and disposed by whoever opened it) while the other log is read: nothing is shown over it then.
                if (IsDisposed) return;

                if (other is null || otherEntries is null) { ShowError(error ?? Loc.T("ui.lv.otherfail")); return; }

                string otherName = paths.Length == 1 ? Path.GetFileName(paths[0]) : Loc.T("ui.logfiles", paths.Length);
                if (otherPc)
                {
                    var (mine, theirs) = await Task.Run(() => (new PcLog(replay, entries), new PcLog(other, otherEntries)));
                    if (IsDisposed) return;
                    if (PcComparison.SharedHosts(mine, theirs).Count == 0) { ShowError(Loc.T("ui.pw.noshared")); return; }
                    Cursor = Cursors.Default;
                    using var dialog = new ComparePcsForm(mine, sources, theirs, otherName);
                    dialog.ShowDialog(this);
                    return;
                }

                // The order, the part of each log to take, the targets to pair by hand, the mask: asked together (ComparePeriodsForm).
                using var ask = new ComparePeriodsForm(sources, replay.From, replay.To, replay.Sessions.Keys.ToList(), otherName, other.From, other.To, other.Sessions.Keys.ToList());
                if (ask.ShowDialog(this) != DialogResult.OK || ask.Result is not { } choice) return;

                // Built on another thread like the logs were read: with long logs, the window would freeze after the periods were chosen.
                var (html, emptyLog, key) = await Task.Run(() =>
                {
                    string? page = PeriodComparison.BuildFor(sources, entries, otherName, otherEntries, choice, DateTimeOffset.Now, out string? empty, out var pseudonyms, replay.Settings, other.Settings);
                    return (page, empty, pseudonyms);
                });
                if (IsDisposed) return;
                if (html is null) { ShowError(Loc.T("ui.cmp.nothing", emptyLog ?? "")); return; }

                using var save = new SaveFileDialog { Filter = Loc.T("ui.dlg.htmlfilter"), FileName = $"pingtool-comparison-{DateTime.Now:yyyyMMdd-HHmmss}.html" };
                if (save.ShowDialog(this) != DialogResult.OK) return;

                AtomicFile.WriteAllText(save.FileName, html);
                ReportMaskingForm.ShowKey(this, key);   // what the pseudonyms stand for, to the sender only (nothing when the page is not masked)
                FileOpener.OfferToOpen(this, "ui.saved.comparison", save.FileName);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ShowError(Loc.T("ui.msg.writefail", ex.Message));
            }
            finally
            {
                if (!IsDisposed) Cursor = Cursors.Default;
            }
        }

        // A failure is shown over THIS window, with the error icon: this window is a dialog that is not in the taskbar, and a box with no
        // owner could open behind it, with nothing to say that it is about a failure.
        private void ShowError(string text) => MessageBox.Show(this, text, "PingTool", MessageBoxButtons.OK, MessageBoxIcon.Error);

        private void SaveReport(List<LogEntry> entries)
        {
            var sessions = replay.Sessions.Values.OrderBy(s => s.Address, StringComparer.OrdinalIgnoreCase).ToList();
            var data = new ReportData(DateTimeOffset.Now, replay.From, "", AppVersion.Display, 0, 0, 0,
                HostMonitor.DefaultLatencyMs, HostMonitor.DefaultLossPercent,
                sessions.Select(s => new HostReport(s.Address, s.IpText, s.Monitor.State, s.Stats.Sent, s.Stats.Lost,
                    s.Stats.LossPercent, s.Stats.Min, s.Stats.Avg, s.Stats.Max, s.Stats.Jitter, s.History.ToArray(), s.Stats.Hours, Mos: s.Mos, FirstPing: s.Stats.First, LastPing: s.Stats.LastAt)).ToList(),
                Diagnosis.For(sessions.Select(s => s.ToTarget()).ToList()),
                replay.Incidents.Summary(replay.To), replay.Incidents.Incidents.ToList(),
                FromLogFile: true, PeriodEnd: replay.To, NetworkEvents: replay.Notes);

            if (ReportMaskingForm.Ask(this, ref data) is not { } masking) return;
            var masked = ReportAnonymizer.Mask(data, masking);

            using var dialog = new SaveFileDialog
            {
                Filter = Loc.T("ui.dlg.reportfilter"),
                FileName = $"pingtool-report-{replay.From.ToLocalTime():yyyyMMdd-HHmmss}.html",
            };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;

            try
            {
                string saved = ReportArchive.Save(dialog.FileName, dialog.FilterIndex == 2, masked.Data, ReportAnonymizer.MaskEntries(masked, entries));
                ReportMaskingForm.ShowKey(this, masked.Key);
                FileOpener.OfferToOpen(this, "ui.saved.report", saved);   // where it is, and the offer to open it
            }
            catch (IOException ex)
            {
                ShowError(Loc.T("ui.msg.writefail", ex.Message));
            }
            catch (UnauthorizedAccessException ex)
            {
                ShowError(Loc.T("ui.msg.writefail", ex.Message));
            }
        }
    }
}
