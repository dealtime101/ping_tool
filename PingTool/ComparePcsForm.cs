using System.Globalization;

namespace PingTool
{
    // The logs of two PCs over the same period: a name for each, the difference of their clocks, and the incidents sorted at once into common and
    // one PC only, so that the right difference can be found by looking at the result. See PcComparison for the rules.
    internal sealed class ComparePcsForm : Form
    {
        private const int MaxRows = 1000;   // what the window lists; the page has them all

        private readonly PcLog a, b;
        private readonly TextBox nameA, nameB, summary;
        private readonly NumericUpDown seconds;
        private readonly CheckBox mask;
        private readonly ListView list;

        private string NameA => nameA.Text.Trim() is { Length: > 0 } name ? name : Loc.T("pw.a");
        private string NameB => nameB.Text.Trim() is { Length: > 0 } name ? name : Loc.T("pw.b");
        private TimeSpan Offset => TimeSpan.FromSeconds((double)seconds.Value);

        public ComparePcsForm(PcLog a, string sourceA, PcLog b, string sourceB)
        {
            this.a = a;
            this.b = b;
            Text = Loc.T("ui.pw.title");
            ClientSize = new Size(760, 500);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            var palette = TimelinePalette.For(SystemInformation.HighContrast);
            BackColor = palette.FormBack;

            Label Caption(string text, int x, int y, int width) =>
                new() { Text = text, ForeColor = palette.SummaryText, AutoSize = false, AutoEllipsis = true, Location = new Point(x, y), Size = new Size(width, 18), UseMnemonic = false };
            TextBox Name(string key, string source, int y)
            {
                var box = new TextBox { Text = Loc.T(key), MaxLength = 40, Location = new Point(150, y), Size = new Size(180, 23), AccessibleName = Loc.T("ui.pw.name", source) };
                Controls.Add(Caption(Loc.T("ui.pw.name.label"), 12, y + 3, 134));
                Controls.Add(box);
                Controls.Add(Caption(source, 340, y + 3, 408));
                return box;
            }

            nameA = Name("pw.a", sourceA, 12);
            nameB = Name("pw.b", sourceB, 42);
            Controls.Add(Caption(Loc.T("ui.pw.offset"), 12, 75, 640));
            // A clock can be wrong by a whole day; the time zone is in the log already.
            seconds = new NumericUpDown { Minimum = -172_800, Maximum = 172_800, Location = new Point(658, 72), Size = new Size(90, 23), AccessibleName = Loc.T("ui.pw.offset") };
            summary = new TextBox
            {
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None, BackColor = palette.FormBack, ForeColor = palette.SummaryText,
                Location = new Point(12, 104), Size = new Size(736, 88), AccessibleName = Loc.T("ui.pw.summary.an"),
            };
            list = new ListView { View = View.Details, FullRowSelect = true, GridLines = true, Location = new Point(12, 198), Size = new Size(736, 226), AccessibleName = Loc.T("rp.incidents") };
            int[] widths = { 130, 125, 105, 115, 115, 122 };
            foreach (int width in widths) list.Columns.Add("", DpiScale.Scale(new Size(width, 0), DeviceDpi).Width);   // the form does not scale the columns
            mask = new CheckBox { Text = Loc.T("ui.cmp.mask"), ForeColor = palette.SummaryText, AutoSize = false, AutoEllipsis = true, Location = new Point(12, 432), Size = new Size(736, 22) };
            var save = new Button { Text = Loc.T("ui.pw.save"), Location = new Point(12, 462), Size = new Size(240, 28), UseVisualStyleBackColor = true };
            var close = new Button { Text = Loc.T("ui.lv.close"), DialogResult = DialogResult.Cancel, Location = new Point(658, 462), Size = new Size(90, 28), UseVisualStyleBackColor = true };
            CancelButton = close;
            Controls.AddRange(new Control[] { seconds, summary, list, mask, save, close });
            DpiScale.ScaleWindow(this);

            nameA.TextChanged += (_, _) => Fill();
            nameB.TextChanged += (_, _) => Fill();
            seconds.ValueChanged += (_, _) => Fill();
            save.Click += (_, _) => Save();
            Fill();
        }

        private void Fill()
        {
            var c = CultureInfo.CurrentCulture;
            string When(DateTimeOffset t) => t.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", c);   // as on the page: to the second, and of one width
            string Dur(TimeSpan? t) => t is null ? "-" : IncidentLog.FormatDuration(t.Value);
            var events = PcComparison.Compare(a, b, Offset);
            var lines = new List<string>
            {
                PcComparison.Common(a, b, Offset) is { } common ? Loc.T("pw.common") + Loc.T("pw.colon") + Loc.T("ui.lv.span", When(common.From), When(common.To), IncidentLog.FormatDuration(common.To - common.From)) : Loc.T("pw.nocommon"),
                PcComparison.OffsetText(Offset, NameB),
            };
            lines.AddRange(PcComparison.Summary(events, NameA, NameB));
            if (events.Count > MaxRows) lines.Add(Loc.T("ui.pw.more", MaxRows, events.Count));
            summary.Text = string.Join("\r\n", lines);

            string[] titles = PcComparison.Columns(NameA, NameB);
            for (int i = 0; i < titles.Length; i++) list.Columns[i].Text = titles[i];
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                list.Items.AddRange(events.Take(MaxRows).Select(e => new ListViewItem(new[]
                {
                    When(e.Start), e.Host, PcComparison.KindText(e.Kind), Dur(e.TimeA), Dur(e.TimeB), PcComparison.SeenText(e.Seen, NameA, NameB),
                })).ToArray());
            }
            finally { list.EndUpdate(); }
        }

        private void Save()
        {
            using var dialog = new SaveFileDialog { Filter = Loc.T("ui.dlg.htmlfilter"), FileName = $"pingtool-two-pcs-{DateTime.Now:yyyyMMdd-HHmmss}.html" };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                AtomicFile.WriteAllText(dialog.FileName, PcComparison.BuildHtml(a, b, NameA, NameB, Offset, mask.Checked, DateTimeOffset.Now, out var key));
                ReportMaskingForm.ShowKey(this, key);
                FileOpener.OfferToOpen(this, "ui.saved.comparison", dialog.FileName);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(this, Loc.T("ui.msg.writefail", ex.Message), "PingTool", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}
