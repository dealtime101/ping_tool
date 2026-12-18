namespace PingTool
{
    // "Schedule a measurement": a task of the Windows Task Scheduler that runs PingTool without a window at a given time, on the days
    // ticked, for a given time, with a saved profile (or the saved list of targets), and writes an HTML report per run. See ScheduledMeasure.
    internal sealed class ScheduleForm : Form
    {
        private readonly TextBox name, folder;
        private readonly DateTimePicker time;
        private readonly NumericUpDown hours;
        private readonly ComboBox profile;
        private readonly CheckBox[] days = new CheckBox[7];
        private static string NoProfile => Loc.T("ui.sc.noprofile");

        private readonly CheckBox send;

        public ScheduleForm(IReadOnlyList<string> profileNames, string defaultFolder, bool hasWebhooks)
        {
            Text = Loc.T("ui.sc.title");
            ClientSize = new Size(420, 448);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = Color.FromArgb(64, 64, 64);

            Label Caption(string text, int x, int y) => new() { Text = text, ForeColor = Color.White, AutoSize = true, Location = new Point(x, y) };

            Controls.Add(Caption(Loc.T("ui.sc.taskname"), 12, 12));
            name = new TextBox { Location = new Point(12, 32), Size = new Size(396, 23), MaxLength = ScheduledMeasure.MaxNameLength, Text = Loc.T("ui.sc.defaultname"), AccessibleName = Loc.T("ui.sc.taskname.an") };
            Controls.Add(name);

            Controls.Add(Caption(Loc.T("ui.sc.startat"), 12, 66));
            time = new DateTimePicker { Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", ShowUpDown = true, Location = new Point(12, 86), Size = new Size(90, 23), Value = DateTime.Today.AddHours(22), AccessibleName = Loc.T("ui.sc.startat.an") };
            Controls.Add(time);
            Controls.Add(Caption(Loc.T("ui.sc.hours"), 130, 66));
            hours = new NumericUpDown { Minimum = 1, Maximum = 24 * 30, Value = 8, Location = new Point(130, 86), Size = new Size(90, 23), AccessibleName = Loc.T("ui.sc.hours.an") };
            Controls.Add(hours);

            Controls.Add(Caption(Loc.T("ui.sc.days"), 12, 122));
            string[] labels = Enumerable.Range(0, 7).Select(d => Loc.T("ui.day." + d)).ToArray();   // Sunday first, as DayOfWeek
            int x = 12;
            foreach (int d in new[] { 1, 2, 3, 4, 5, 6, 0 })   // Monday first
            {
                days[d] = new CheckBox { Text = labels[d], ForeColor = Color.White, AutoSize = true, Checked = true, Location = new Point(x, 142), AccessibleName = labels[d] };
                Controls.Add(days[d]);
                x += 56;
            }

            Controls.Add(Caption(Loc.T("ui.sc.profile"), 12, 178));
            profile = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(12, 198), Size = new Size(396, 23), AccessibleName = Loc.T("ui.sc.profile.an") };
            profile.Items.Add(NoProfile);
            foreach (string p in profileNames) profile.Items.Add(p);
            profile.SelectedIndex = 0;
            Controls.Add(profile);

            Controls.Add(Caption(Loc.T("ui.sc.folder"), 12, 234));
            folder = new TextBox { Location = new Point(12, 254), Size = new Size(296, 23), Text = defaultFolder, AccessibleName = Loc.T("ui.sc.folder.an") };
            Controls.Add(folder);
            var browse = new Button { Text = Loc.T("ui.sc.browse"), Location = new Point(314, 252), Size = new Size(94, 27), UseVisualStyleBackColor = true };
            browse.Click += (_, _) => Browse();
            Controls.Add(browse);

            // Off unless asked for: it sends something out of the PC. Without a webhook there is nowhere to send it.
            string sendText = Loc.T(hasWebhooks ? "ui.sc.send" : "ui.sc.send.none");
            send = new CheckBox { Text = sendText, ForeColor = Color.White, AutoSize = true, Enabled = hasWebhooks, Location = new Point(12, 286), AccessibleName = sendText };
            Controls.Add(send);

            Controls.Add(new Label
            {
                Text = Loc.T("ui.sc.help"),
                ForeColor = Color.Silver, AutoSize = false, Location = new Point(12, 316), Size = new Size(396, 92),   // no AccessibleName: it would be read in the place of the text
            });

            var create = new Button { Text = Loc.T("ui.sc.create"), Location = new Point(230, 412), Size = new Size(84, 28), UseVisualStyleBackColor = true };
            var cancel = new Button { Text = Loc.T("ui.close"), DialogResult = DialogResult.Cancel, Location = new Point(324, 412), Size = new Size(84, 28), UseVisualStyleBackColor = true };
            AcceptButton = create;
            CancelButton = cancel;
            Controls.Add(create);
            Controls.Add(cancel);
            DpiScale.ScaleWindow(this);
            create.Click += async (_, _) => await Create(create);
        }

        // While the task is being created the window stays, to say whether it was: closing it would leave the person not knowing.
        private bool creating;

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (creating && e.CloseReason != CloseReason.WindowsShutDown) e.Cancel = true;
            base.OnFormClosing(e);
        }

        private void Browse()
        {
            string current = folder.Text.Trim();
            using var dialog = new FolderBrowserDialog { InitialDirectory = Directory.Exists(current) ? current : "" };
            if (dialog.ShowDialog(this) == DialogResult.OK) folder.Text = dialog.SelectedPath;
        }

        private async Task Create(Button create)
        {
            string dir = folder.Text.Trim();
            // The characters Windows refuses in a name (the ":" of the drive aside), then the folder itself, the way the run will check it at
            // its start (made if missing, a file written in it): an error found now, not after a night of measures with no report.
            if (dir.Length == 0 || dir.Any(char.IsControl) || dir.IndexOfAny(new[] { '"', '<', '>', '|', '?', '*' }) >= 0 || dir.LastIndexOf(':') > 1 || !Path.IsPathFullyQualified(dir))
            {
                MessageBox.Show(this, Loc.T("ui.sc.folder.bad"), "PingTool");
                return;
            }

            string report = Path.Combine(dir, "pingtool-{date}.html");
            if (!HeadlessRunner.TryPrepareReportPath(report, DateTimeOffset.Now, out _, out string unusable))
            {
                MessageBox.Show(this, unusable, "PingTool");
                return;
            }
            var duration = TimeSpan.FromHours((double)hours.Value);
            string command = ScheduledMeasure.BuildCommand(Application.ExecutablePath, duration, report,
                profile.SelectedIndex > 0 ? (string)profile.SelectedItem! : null, send.Checked);
            var chosen = Enumerable.Range(0, 7).Where(d => days[d].Checked).Select(d => (DayOfWeek)d).ToList();
            string xmlPath = Path.Combine(Path.GetTempPath(), "pingtool-task-" + Guid.NewGuid().ToString("N") + ".xml");
            var args = ScheduledMeasure.CreateArguments(name.Text, command, time.Value.TimeOfDay, chosen, duration, xmlPath, out string xml, out string error);
            if (args is null) { MessageBox.Show(this, error, "PingTool"); return; }
            int between = ScheduledMeasure.HoursBetweenStarts(chosen);
            if (hours.Value >= between)
            {
                MessageBox.Show(this, Loc.T("ui.sc.overlap", between, between - 1), "PingTool");
                return;
            }

            // Off the window's thread: the Task Scheduler can take up to 15 s to answer (or not to).
            creating = true;
            create.Enabled = false;
            UseWaitCursor = true;
            bool ok;
            string text;
            try
            {
                (ok, text) = await Task.Run(() =>
                {
                    try
                    {
                        File.WriteAllText(xmlPath, xml, System.Text.Encoding.Unicode);   // UTF-16, as the definition says
                        return ScheduledMeasure.Run(args);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (false, ex.Message); }
                    finally { try { File.Delete(xmlPath); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
                });
            }
            finally
            {
                creating = false;
                create.Enabled = true;
                UseWaitCursor = false;
            }

            MessageBox.Show(this, Loc.T(ok ? "ui.sc.created" : "ui.sc.notcreated", text),
                "PingTool", MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            if (ok) DialogResult = DialogResult.OK;
        }
    }
}
