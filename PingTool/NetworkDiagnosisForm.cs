using System.Globalization;
using System.Text;

namespace PingTool
{
    // "Network diagnosis": the likely causes and the measures of this PC behind them (DNS, traffic, Wi-Fi), as the report has them,
    // refreshed every 5 seconds while it is open. From NetworkAnalyzer.
    internal sealed class NetworkDiagnosisForm : Form
    {
        private readonly Func<ReportData?> data;
        private readonly TextBox text;
        private readonly System.Windows.Forms.Timer refresh = new() { Interval = 5000 };

        // data: what the run measured until now, null when nothing was measured yet. testUnderLoad: opens the test under load over this window.
        public NetworkDiagnosisForm(Func<ReportData?> data, Action<IWin32Window> testUnderLoad)
        {
            this.data = data;
            Text = Loc.T("nd.title");
            ClientSize = new Size(640, 520);
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = Color.FromArgb(64, 64, 64);

            text = new TextBox
            {
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Location = new Point(12, 12), Size = new Size(616, 458),
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                BorderStyle = BorderStyle.None, BackColor = BackColor, ForeColor = Color.White, AccessibleName = Loc.T("nd.title"),
            };
            var load = new Button { Text = Loc.T("ui.menu.load"), Location = new Point(12, 480), Size = new Size(300, 28), Anchor = AnchorStyles.Bottom | AnchorStyles.Left, UseVisualStyleBackColor = true };
            var close = new Button { Text = Loc.T("ui.close"), DialogResult = DialogResult.Cancel, Location = new Point(538, 480), Size = new Size(90, 28), Anchor = AnchorStyles.Bottom | AnchorStyles.Right, UseVisualStyleBackColor = true };
            CancelButton = close;
            Controls.AddRange(new Control[] { text, load, close });
            DpiScale.ScaleWindow(this);

            load.Click += (_, _) => { testUnderLoad(this); Fill(); };
            refresh.Tick += (_, _) => Fill();
            Shown += (_, _) => { Fill(); refresh.Start(); };
            FormClosed += (_, _) => refresh.Dispose();
        }

        // A new text only when it changed: rewriting it would send the reader back to the top every 5 seconds.
        private void Fill()
        {
            string now = Describe(data(), DateTimeOffset.Now, CultureInfo.CurrentCulture).Replace("\n", "\r\n", StringComparison.Ordinal);
            if (now != text.Text) text.Text = now;
        }

        internal static string Describe(ReportData? d, DateTimeOffset now, CultureInfo c)
        {
            if (d is null) return Loc.T("nd.nothing");
            var s = new StringBuilder();
            void Title(string key) => s.Append('\n').Append(Loc.T(key).ToUpper(c)).Append('\n');

            Title("hy.title");
            var causes = Hypotheses.For(d, FaultSides.For(d), now, c);
            foreach (var x in causes.Where(x => x.Score > 0))
            {
                s.Append(Loc.T("nd.cause", Loc.T("hy." + x.Key), Loc.T(x.Level), x.Score.ToString("0.#", c))).Append('\n');
                foreach (var line in x.For) s.Append("  + ").Append(line).Append('\n');
                foreach (var line in x.Against) s.Append("  - ").Append(line).Append('\n');
                s.Append("  ").Append(Loc.T("hy.try", Loc.T("hy." + x.Key + ".do"))).Append('\n');
            }
            if (!causes.Any(x => x.Score > 0)) s.Append(Loc.T("nd.nocause")).Append('\n');
            foreach (var x in causes.Where(x => x.Score == 0 && x.Against.Count > 0))
                s.Append(Loc.T("nd.aside", Loc.T("hy." + x.Key), string.Join(" ", x.Against))).Append('\n');
            if (d.Load is null || d.Load.Time < d.RunStart) s.Append(Loc.T("nd.noload")).Append('\n');

            Title("dn.title");
            if (d.Dns is not null && DnsFigures.Over(d.Dns, d.RunStart, now) is { } dns)
                foreach (var line in dns.Describe(c)) s.Append(line).Append('\n');
            else s.Append(Loc.T("nd.notyet")).Append('\n');

            Title("tf.title");
            if (d.Traffic is not null && TrafficFigures.Over(d.Traffic, d.RunStart, now) is { } traffic)
            {
                s.Append(Loc.T("tf.period", traffic.Describe(c))).Append('\n');
                if (d.Traffic.Count > 0 && TrafficFigures.Over(d.Traffic, d.Traffic[^1].Start, d.Traffic[^1].End) is { } last)
                    s.Append(Loc.T("nd.traffic.now", last.Describe(c))).Append('\n');
            }
            else s.Append(Loc.T("nd.notyet")).Append('\n');

            Title("rp.wifi");
            var wifi = d.Wifi?.LastOrDefault(w => w.Time >= d.RunStart);
            if (wifi?.State is { } state) s.Append(Loc.T("nd.wifi", state.Quality)).Append('\n');
            else s.Append(Loc.T(d.Wifi is { Count: > 0 } ? "nd.nowifi" : "nd.notyet")).Append('\n');
            if (d.Neighbors is { } heard) s.Append(heard.Seen.Describe()).Append('\n');
            return s.ToString().TrimStart('\n');
        }
    }
}
