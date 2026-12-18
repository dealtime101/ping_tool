namespace PingTool
{
    // Paints a TimelineData: all of a session in one picture, with a time axis.
    // Where things go is decided by TimelineLayout (tested); this only paints.
    internal sealed class TimelineChart : Control
    {
        // Margins in pixels at 100 %, scaled to the screen like the text they hold.
        private int Px(int at100) => DpiScale.Scale(new Size(at100, 0), DeviceDpi).Width;
        // The same for the width of a line (1.5 at 100 %): a fraction of a pixel counts there.
        private float PxF(float at100) => at100 * (DeviceDpi <= 0 ? DpiScale.BaseDpi : DeviceDpi) / DpiScale.BaseDpi;
        private int TopMargin => Px(6);
        // The time labels start 5 px under the axis (+2 of slack) and are one line of the font high: the margin follows the font.
        private int BottomMargin => TimelineLayout.BottomMargin(Font.Height, Px(24), Px(7));
        private int RightMargin => Px(8);

        // The room on the left for the top value ("50 ms", or "5000 ms (peak 12000)"): as wide as that text, never narrower than 46 px at 100 %.
        private int measuredLeft;
        private int LeftMargin => Math.Max(Px(46), measuredLeft);
        private TimelineData data = Timeline.Build(Array.Empty<LogEntry>(), "", 1);
        private IReadOnlyList<Incident> incidents = Array.Empty<Incident>();
        private IReadOnlyList<NetworkEvent> networkEvents = Array.Empty<NetworkEvent>();
        private IReadOnlyList<WifiSample> wifi = Array.Empty<WifiSample>();

        // The band of the Wi-Fi signal, under the time labels, and the gap above it (at 100 %); only there when there is a signal to show.
        public const int WifiHeight = 30, WifiGap = 6;

        // The colours: the dark palette, or the system's in a high-contrast theme (looked at again when the theme changes).
        private TimelinePalette palette = TimelinePalette.For(SystemInformation.HighContrast);

        protected override void OnSystemColorsChanged(EventArgs e)
        {
            base.OnSystemColorsChanged(e);
            palette = TimelinePalette.For(SystemInformation.HighContrast);
            BackColor = palette.Back;
            Invalidate();
        }

        public TimelineChart()
        {
            DoubleBuffered = true;
            BackColor = palette.Back;
            // Reachable with Tab, so that a screen reader can land on it and read what it shows (see TimelineAccessibleObject).
            TabStop = true;
            AccessibleRole = AccessibleRole.Chart;
        }

        // What a screen reader gets: the picture says nothing, so the figures are written out - computed when asked, not at each redraw.
        private sealed class TimelineAccessibleObject(TimelineChart owner) : ControlAccessibleObject(owner)
        {
            public override string? Description => Timeline.Accessible(owner.data, owner.incidents, owner.networkEvents, wifi: owner.wifi);
        }

        protected override AccessibleObject CreateAccessibilityInstance() => new TimelineAccessibleObject(this);

        // The chart now shows another target: its name says which (the figures it reads out are computed when asked, but a screen reader that
        // already holds the old name and description is only told to ask again by an event).
        public void Announce(string name)
        {
            AccessibleName = name;
            AccessibilityNotifyClients(AccessibleEvents.NameChange, -1);
            AccessibilityNotifyClients(AccessibleEvents.DescriptionChange, -1);
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        private static string TopLabel(TimelineData d) => d.IsClipped ? Loc.T("timeline.axis.clipped", d.TopMs, d.PeakMs) : Loc.T("timeline.axis.top", d.TopMs);

        public int PlotWidth => Math.Max(20, Width - LeftMargin - RightMargin);

        public void Show(TimelineData d, IReadOnlyList<Incident> inc, IReadOnlyList<NetworkEvent>? network = null, IReadOnlyList<WifiSample>? signal = null)
        {
            data = d;
            wifi = signal ?? Array.Empty<WifiSample>();
            incidents = inc;
            networkEvents = network ?? Array.Empty<NetworkEvent>();
            Remeasure();
            Invalidate();
        }

        // The margin is the width of the top label in the font and at the scale of NOW: measured again when either changes (the window
        // dragged to a screen of another density, the font changed), from the data on show, or the label would run into the plot.
        private const TextFormatFlags MarginLabelFlags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.Left | TextFormatFlags.Top;

        private void Remeasure() =>
            measuredLeft = TextRenderer.MeasureText(TopLabel(data), Font, new Size(int.MaxValue, int.MaxValue), MarginLabelFlags).Width + Px(10);

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            Remeasure();
            Invalidate();
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            Remeasure();
            Invalidate();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            PaintChart(e.Graphics);
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, ClientRectangle);
        }

        private void PaintChart(Graphics g)
        {
            int plotW = PlotWidth, plotH = Height - TopMargin - BottomMargin;
            // The same range and the same columns as the plot above: what is under a peak happened at that moment.
            var signal = data.IsEmpty ? null : WifiBand.Build(wifi, data.From, data.To, plotW, data.Buckets.Count);
            if (signal is not null) plotH -= Px(WifiHeight) + Px(WifiGap);
            using var grey = new SolidBrush(palette.Text);

            string? nothing = Timeline.NothingToDraw(data.IsEmpty, plotH);
            if (nothing is not null)
            {
                // In the room there is, line by line: a long sentence (the French one is the longest) in a narrow chart, or at a high scale of
                // the screen, goes on a second line and is not cut by the edge. Room for three lines; the control cuts what is below.
                float room = Math.Max(Px(20), Width - LeftMargin - Px(6));
                g.DrawString(nothing, Font, grey, new RectangleF(LeftMargin, TopMargin + Px(4), room, 3f * Font.Height));
                return;
            }

            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;   // like the labels of the controls
            var shapes = TimelineLayout.Build(data, incidents, plotW, plotH, networkEvents);
            float cell = Math.Max(1f, (float)plotW / data.Buckets.Count);

            g.TranslateTransform(LeftMargin, TopMargin);

            int bandTop = plotH + BottomMargin + Px(WifiGap);
            if (signal is not null) PaintWifi(g, signal, bandTop, Px(WifiHeight), plotW);

            foreach (var (x0, x1, kind) in shapes.Bands)
            {
                // Two codings, not one: an outage is HATCHED red, a slowdown is a plain orange tint with an outline. Red against orange at this opacity
                // is almost the same for a red-green colour-blind eye; a stripe pattern is not.
                var (hatchFore, hatchBack) = palette.OutageHatch;
                using Brush band = kind == IncidentKind.Outage
                    ? new System.Drawing.Drawing2D.HatchBrush(System.Drawing.Drawing2D.HatchStyle.WideUpwardDiagonal, hatchFore, hatchBack)
                    : palette.SlowdownIsHatched
                        ? new System.Drawing.Drawing2D.HatchBrush(System.Drawing.Drawing2D.HatchStyle.LargeCheckerBoard, palette.SlowdownColor, palette.Back)   // large squares: not the stripes of an outage, not the dotted line of a network change
                        : new SolidBrush(palette.SlowdownColor);
                g.FillRectangle(band, x0, 0, x1 - x0, plotH);
                if (kind == IncidentKind.Outage) continue;
                // On whole pixels: a line between two of them is smoothed over both and loses half of its contrast.
                using var edge = new Pen(palette.SlowdownEdge, Px(1));
                float left = MathF.Round(x0), right = MathF.Round(x1);
                g.DrawRectangle(edge, left, 0, Math.Max(1, right - left), plotH);
            }

            // A change of this PC's own network (Wi-Fi, VPN, cable, wake from sleep): a cyan dotted line, to be read against the outages.
            using var netPen = new Pen(palette.Network, PxF(1.5f)) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dot };
            foreach (float x in shapes.NetworkMarkers ?? Array.Empty<float>()) g.DrawLine(netPen, x, 0, x, plotH);

            using var barBrush = new SolidBrush(palette.Bars);
            foreach (var (x, yMin, yMax) in shapes.Bars)
                g.FillRectangle(barBrush, x, yMax, Math.Max(1f, cell - 1), Math.Max(1f, yMin - yMax + 1));

            // The stronger the red, the larger the share of lost pings in that column.
            foreach (var (x, w, fraction) in shapes.LossCells)
            {
                using var loss = new SolidBrush(palette.Loss(fraction));
                g.FillRectangle(loss, x, plotH - Px(8), w, Px(8));
            }

            using var avg = new Pen(palette.Average, PxF(1.5f));
            using var dot = new SolidBrush(palette.Average);
            float radius = PxF(2f);
            foreach (var run in shapes.AvgRuns)
            {
                if (run.Count == 1) g.FillEllipse(dot, run[0].X - radius, run[0].Y - radius, 2 * radius, 2 * radius);
                else g.DrawLines(avg, run.Select(p => new PointF(p.X, p.Y)).ToArray());
            }

            using var axis = new Pen(palette.Axis);
            g.DrawLine(axis, 0, plotH, plotW, plotH);
            float labelsEnd = float.NegativeInfinity;   // where the last label drawn ends: the next one must start after it
            foreach (var (time, label) in Timeline.Ticks(data.From, data.To, Math.Max(2, plotW / Px(90))))
            {
                float x = (float)((time - data.From).Ticks / (double)data.Span.Ticks * plotW);
                g.DrawLine(axis, x, plotH, x, plotH + Px(4));
                float w = g.MeasureString(label, Font).Width;
                // Inside the control (the plot is drawn shifted by the left margin): a mark at the very end must not lose its label.
                float start = TimelineLayout.LabelStart(x, w, 2 - LeftMargin, plotW + RightMargin - 1);
                if (start < labelsEnd + Px(4)) continue;   // held in by an edge it would print over its neighbour: the mark alone says it
                g.DrawString(label, Font, grey, start, plotH + Px(5));
                labelsEnd = start + w;
            }

            // A column whose highest reply is above the scale is cut at the top: a small mark says so.
            using var cutBrush = new SolidBrush(palette.CutMark);
            foreach (float x in shapes.Clipped ?? Array.Empty<float>())
                g.FillPolygon(cutBrush, new[] { new PointF(x - Px(3), 0), new PointF(x + Px(3), 0), new PointF(x, Px(5)) });

            // The labels of the margin are drawn by the engine that measured them (TextRenderer, see Remeasure): GDI+ and GDI do not give the
            // same width for the same text, and the margin is that width plus a little room. (Not under the shifted transform: GDI ignores it.)
            g.ResetTransform();
            TextRenderer.DrawText(g, TopLabel(data), Font, new Point(Px(2), TopMargin), palette.Text, MarginLabelFlags);
            TextRenderer.DrawText(g, "0", Font, new Point(Px(2), TopMargin + plotH - Font.Height), palette.Text, MarginLabelFlags);
            if (signal is not null) TextRenderer.DrawText(g, "Wi-Fi", Font, new Point(Px(2), TopMargin + bandTop + (Px(WifiHeight) - Font.Height) / 2), palette.Text, MarginLabelFlags);
        }

        // Each column is filled to its lowest signal, then lighter to its highest; a column without a reading stays empty.
        private void PaintWifi(Graphics g, WifiBand band, int top, int height, int width)
        {
            float Y(int quality) => top + (height - 1) * (1 - quality / 100f);
            using var low = new SolidBrush(palette.WifiLow);
            using var high = new SolidBrush(palette.WifiHigh);
            // Whole pixels, side by side: smoothed edges would draw a seam between two columns.
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.None;
            foreach (var (x, w, min, max) in band.Columns)
            {
                float left = MathF.Round(x), right = MathF.Round(x + w);
                g.FillRectangle(high, left, Y(max), right - left, Y(min) - Y(max));
                g.FillRectangle(low, left, Y(min), right - left, top + height - 1 - Y(min));
            }

            // Light dashes on a dark line: seen on the blue and on the empty plot.
            using var under = new Pen(palette.Back);
            g.DrawLine(under, 0, Y(WifiWatch.WeakBelow), width, Y(WifiWatch.WeakBelow));
            using var weak = new Pen(palette.Text) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash };
            g.DrawLine(weak, 0, Y(WifiWatch.WeakBelow), width, Y(WifiWatch.WeakBelow));
            using var axis = new Pen(palette.Axis);
            g.DrawLine(axis, 0, top + height - 1, width, top + height - 1);
            using var mark = new Pen(palette.BoxText, Px(2));
            foreach (float x in band.Marks) g.DrawLine(mark, Math.Min(x, width - 1), top, Math.Min(x, width - 1), top + height - 1);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        }
    }

    // The whole session of one host, from the first ping to the last. A snapshot of the log.
    internal sealed class TimelineForm : Form
    {
        private readonly IReadOnlyCollection<LogEntry> entries;
        private readonly string? droppedNote;
        private readonly IReadOnlyList<NetworkEvent> networkEvents;
        private readonly IReadOnlyList<Incident> incidents;
        private readonly IReadOnlyList<WifiSample> wifi;
        private readonly ComboBox hostBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(10, 10), Size = new Size(260, 23), AccessibleName = Loc.T("timeline.target") };
        private readonly TimelineChart chart = new() { Location = new Point(10, 42), Size = new Size(740, 246), AccessibleName = Loc.T("timeline.chart"), Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right };
        // The summary, up to six lines: the four of Timeline.Describe (the figures of the session, the slowest period, the worst loss, the peak
        // when it is above the scale), then the network changes of this PC and, when the log let pings go, the note about it. This size is only
        // where it starts, LayoutBottom gives it the height its text needs.
        private readonly Label summary = new() { UseMnemonic = false, ForeColor = Color.White, AutoSize = false, Location = new Point(10, 294), Size = new Size(740, 106), Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right };

        // A distance written for 96 DPI, in the pixels of this window's screen.
        private int Px(int at100) => DpiScale.Scale(new Size(at100, 0), DeviceDpi).Width;

        // droppedNote: what to say when the log has let its oldest pings go (null = nothing lost).
        public TimelineForm(IReadOnlyCollection<LogEntry> entries, IReadOnlyList<Incident> incidents, IEnumerable<string> hosts, string? selected,
                            string? droppedNote = null, IReadOnlyList<NetworkEvent>? networkEvents = null, IReadOnlyList<WifiSample>? wifi = null)
        {
            this.wifi = wifi?.ToArray() ?? Array.Empty<WifiSample>();
            bool signal = this.wifi.Any(w => w.State is not null);
            // A snapshot IS a copy made here: IReadOnlyList and IReadOnlyCollection only say that THIS code does not write to what it was given,
            // not that nobody else does. A caller that handed over its live list would otherwise see the window redraw another session at the
            // next resize or change of host. (The callers copy too; the window lives as long as its dialog, so the double copy is short-lived.)
            this.networkEvents = networkEvents?.ToArray() ?? Array.Empty<NetworkEvent>();
            this.droppedNote = droppedNote;
            this.entries = entries.ToArray();
            this.incidents = incidents.ToArray();

            Text = Loc.T("timeline.title");
            ClientSize = new Size(760, 440);
            MinimumSize = SizeFromClientSize(new Size(560, 400));
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = true;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = Color.FromArgb(64, 64, 64);

            var note = new Label
            {
                Text = Loc.T("timeline.legend"),
                ForeColor = Color.Silver, AutoSize = false, Location = new Point(10, 402), Size = new Size(640, 34),
                Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
            };
            var close = new Button { Text = Loc.T("timeline.close"), DialogResult = DialogResult.Cancel, Location = new Point(660, 408), Size = new Size(90, 28), Anchor = AnchorStyles.Bottom | AnchorStyles.Right, UseVisualStyleBackColor = true };   // the system's look: without it a button takes the dark back of the form and keeps its black text
            CancelButton = close;

            var list = hosts.ToArray();
            hostBox.Items.AddRange(list.Cast<object>().ToArray());
            hostBox.SelectedIndexChanged += (_, _) => Redraw();
            chart.SizeChanged += (_, _) => Redraw();   // a wider chart gets more columns
            Controls.AddRange(new Control[] { hostBox, chart, summary, note, close });
            DpiScale.ScaleWindow(this);   // before LayoutBottom, which works in the pixels of the screen
            if (signal) ClientSize = new Size(ClientSize.Width, ClientSize.Height + Px(70));   // the band and its sentence, not taken from the chart
            legendLabel = note;
            ApplyColors();

            // The legend is as tall as its text needs at the width it has (a narrow window wraps it onto more lines, and a fixed height
            // cut the end off); the summary sits right above it and the chart takes what is left. Written in the pixels of the screen
            // (the form has been scaled by then), so the text, which grows with the scaling, has its room at any DPI.
            void LayoutBottom()
            {
                // The distances are those of 96 DPI scaled to the screen like everything else here: at 200 % a gap of 6 px is a hair, and
                // a chart kept at 60 px is a strip. Read at each layout, the DPI of the window can change.
                int gap = Px(6), minChart = Px(60) + (signal ? Px(TimelineChart.WifiHeight) + Px(TimelineChart.WifiGap) : 0), edge = Px(10), minWidth = Px(100);
                int width = Math.Max(minWidth, close.Left - note.Left - gap);   // from the left margin to the Close button
                int noteHeight = note.GetPreferredSize(new Size(width, 0)).Height;
                note.SetBounds(note.Left, ClientSize.Height - noteHeight - gap, width, noteHeight);

                // The summary is as tall as its text needs at the width it has (up to six lines, more with a bigger font or a narrower
                // window), but the chart keeps its minimum height: a fixed 106 px cut the end off, or let the text run into the legend.
                int summaryWidth = ClientSize.Width - summary.Left - edge;
                int wanted = summary.GetPreferredSize(new Size(Math.Max(minWidth, summaryWidth), 0)).Height;
                int room = note.Top - chart.Top - minChart - 2 * gap;
                int summaryHeight = TimelineLayout.SummaryHeight(wanted, room, summary.Font.Height);
                summary.SetBounds(summary.Left, note.Top - summaryHeight - gap, summaryWidth, summaryHeight);
                int chartHeight = Math.Max(minChart, summary.Top - chart.Top - gap);
                if (chart.Height != chartHeight) chart.Height = chartHeight;   // its SizeChanged redraws, once
            }

            layoutBottom = LayoutBottom;   // Redraw puts a new text in the summary: its height follows

            note.Anchor = summary.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            chart.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            SizeChanged += (_, _) => LayoutBottom();
            LayoutBottom();

            int first = Timeline.InitialHost(list, selected);
            if (first >= 0) hostBox.SelectedIndex = first;
            else
            {
                // No target at all: an empty box has no index 0 to select (that threw). Say so, as the chart does without data.
                hostBox.Enabled = false;
                summary.Text = Timeline.Describe(Timeline.Build(Array.Empty<LogEntry>(), "", 10));
            }
        }

        // What the chart was last given: the host and the number of columns. The data only depends on these (the shapes are laid out
        // again at every paint, from the size the chart has then), so a resize that does not change the number of columns, which is
        // most of the pixels of a drag, does not go through the whole log again.
        private (string Host, int Columns)? built;
        private string? announcedHost;

        private void Redraw()
        {
            if (hostBox.SelectedItem is not string host) return;

            // Another target: the chart's name says which one and a screen reader is told (not at a resize, which keeps the target).
            if (announcedHost != host)
            {
                announcedHost = host;
                chart.Announce(Loc.T("timeline.chart.of", Loc.T("timeline.chart"), host));
            }

            // About one column per 4 pixels. The width of the plot depends on the left margin, which is measured from the label of the
            // top of the scale, which comes with the data (the scale is cut or not): so the first pass counts the columns with the
            // margin of what was shown before, and a second one with the margin of what was just given, only when that changes the
            // number. Two passes are enough: the label is at most a few characters wider or narrower.
            for (int pass = 0; pass < 2; pass++)
            {
                int columns = Math.Max(10, chart.PlotWidth / 4);
                if (built == (host, columns)) break;
                built = (host, columns);
                var data = Timeline.Build(entries, host, columns);
                // A note that applies to one target is a line on the timeline of that target only; the changes of the PC and the notes
                // for all targets are on every timeline.
                var forThisHost = networkEvents.Where(n => n.Target is null || TargetKey.Same(n.Target, host)).ToList();
                chart.Show(data, incidents, forThisHost, wifi);
                string? network = data.IsEmpty ? null : Timeline.DescribeNetwork(forThisHost, data.From, data.To);
                string? band = Timeline.DescribeWifi(data, wifi);
                summary.Text = Timeline.Describe(data) + (network is null ? "" : "\n" + network) + (band is null ? "" : "\n" + band) +(droppedNote is null ? "" : "\n" + droppedNote);
                layoutBottom?.Invoke();
            }
        }

        private Action? layoutBottom;

        private Label? legendLabel;

        // The window, the summary and the legend take the colours of a high-contrast theme like the chart does (and go back to the dark
        // palette when it is switched off), looked at again when the theme changes.
        private void ApplyColors()
        {
            var palette = TimelinePalette.For(SystemInformation.HighContrast);
            BackColor = palette.FormBack;
            summary.ForeColor = palette.SummaryText;
            if (legendLabel is not null) legendLabel.ForeColor = palette.NoteText;
        }

        protected override void OnSystemColorsChanged(EventArgs e)
        {
            base.OnSystemColorsChanged(e);
            ApplyColors();
        }

        // The text of the summary does not depend on the font or on the screen, but the height it needs does: laid out again when either
        // changes (a change of size already does it), with the chart taking what is left. The language of the texts is that of Windows and
        // does not change while the window is open.
        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            layoutBottom?.Invoke();
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            layoutBottom?.Invoke();
        }
    }
}
