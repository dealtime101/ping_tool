namespace PingTool
{
    // Asked before a report is saved: what to hide from whoever will read it. Nothing ticked = the report as it always was.
    internal sealed class ReportMaskingForm : Form
    {
        private readonly CheckBox targets, ips, cards, computer, provider;
        private readonly ReportData data;
        private readonly List<string> previews = new();

        public ReportMasking Result { get; private set; } = ReportMasking.None;

        public ReportMaskingForm(ReportData data)
        {
            this.data = data;
            Text = Loc.T("ui.mask.title");
            ClientSize = new Size(420, 340);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = Color.FromArgb(64, 64, 64);

            Controls.Add(new Label
            {
                Text = Loc.T("ui.mask.intro"),
                ForeColor = Color.White, AutoSize = false, Location = new Point(12, 10), Size = new Size(396, 72),   // four lines in French, at 150 % too
            });

            targets = Box(Loc.T("ui.mask.targets"), 82);
            ips = Box(Loc.T("ui.mask.ips"), 110);
            cards = Box(Loc.T("ui.mask.cards"), 138);
            computer = Box(Loc.T("ui.mask.computer"), 166);
            provider = Box(Loc.T("ui.mask.provider"), 202);   // apart: it does not hide a name, it chooses the incidents that are listed

            Controls.Add(new Label
            {
                Text = Loc.T("ui.mask.key"),
                ForeColor = Color.Silver, AutoSize = false, Location = new Point(12, 230), Size = new Size(396, 34),
            });

            // The same data in a few lines, for a form or a chat that takes no file; with the boxes as they are now.
            var support = new Button { Text = Loc.T("ui.mask.support"), Location = new Point(12, 266), Size = new Size(396, 28), UseVisualStyleBackColor = true };
            support.Click += (_, _) => ShowSupport();
            Controls.Add(support);

            var ok = new Button { Text = Loc.T("ui.mask.save"), DialogResult = DialogResult.OK, Location = new Point(230, 302), Size = new Size(84, 28), UseVisualStyleBackColor = true };
            var cancel = new Button { Text = Loc.T("ui.cancel"), DialogResult = DialogResult.Cancel, Location = new Point(324, 302), Size = new Size(84, 28), UseVisualStyleBackColor = true };
            AcceptButton = ok;
            CancelButton = cancel;
            Controls.Add(ok);
            Controls.Add(cancel);
            ok.Click += (_, _) => Result = Current();

            // What the reader will get, before anything is saved: the report with the boxes as they are now, in the browser.
            var preview = new Button { Text = Loc.T("ui.mask.preview"), Location = new Point(12, 302), Size = new Size(110, 28), AccessibleName = Loc.T("ui.mask.preview.an"), UseVisualStyleBackColor = true };
            preview.Click += (_, _) => ShowPreview();
            Controls.Add(preview);
            DpiScale.ScaleWindow(this);

            // The previews are temporary files: they go when the box closes (the browser has the page by then).
            FormClosed += (_, _) =>
            {
                foreach (string path in previews)
                {
                    try { File.Delete(path); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a browser still holding it: the temporary folder keeps it */ }
                }
            };
        }

        private ReportMasking Current() => new(targets.Checked, ips.Checked, cards.Checked, computer.Checked);

        private void ShowPreview()
        {
            string path = Path.Combine(Path.GetTempPath(), "pingtool-preview-" + Guid.NewGuid().ToString("N") + ".html");
            try
            {
                previews.Add(path);   // before the write: a write that fails half-way (disk full) leaves a file, which the cleanup must know
                File.WriteAllText(path, ReportBuilder.Build(ReportAnonymizer.Mask(data with { ProviderView = provider.Checked }, Current()).Data), new System.Text.UTF8Encoding(false));
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                MessageBox.Show(this, Loc.T("ui.mask.previewfail", ex.Message), "PingTool");
            }
        }

        private void ShowSupport()
        {
            string text = SupportSummary.Build(data with { ProviderView = provider.Checked }, Current(), out var key);
            using (var dialog = TextWindow(Loc.T("ui.mask.supportbox"), text, editable: true)) dialog.ShowDialog(this);
            ShowKey(this, key);
        }

        private CheckBox Box(string text, int y)
        {
            string plain = text.Replace("&", "", StringComparison.Ordinal);   // what a screen reader says: without the access key mark
            var box = new CheckBox { Text = text, ForeColor = Color.White, AutoSize = true, Location = new Point(12, y), AccessibleName = plain };
            Controls.Add(box);
            return box;
        }

        // What to hide, or null when the person gives up saving. `data` comes back marked as the report for a provider when that was ticked.
        public static ReportMasking? Ask(IWin32Window owner, ref ReportData data)
        {
            using var dialog = new ReportMaskingForm(data);
            if (dialog.ShowDialog(owner) != DialogResult.OK) return null;
            data = data with { ProviderView = dialog.provider.Checked };
            return dialog.Result;
        }

        // The pseudonyms and what they stand for, for the sender: one line each.
        public static void ShowKey(IWin32Window owner, IReadOnlyList<string> key)
        {
            if (key.Count == 0) return;
            using var dialog = KeyWindow(key);
            dialog.ShowDialog(owner);
        }

        // A box that scrolls, not a message box: with many targets and addresses that one is taller than the screen, its OK button included.
        internal static Form KeyWindow(IReadOnlyList<string> key) => TextWindow(Loc.T("ui.mask.keybox"), string.Join("\r\n", key), editable: false);

        internal static Form TextWindow(string introText, string text, bool editable)
        {
            var dialog = new Form
            {
                Text = "PingTool",
                ClientSize = new Size(520, 360),
                StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false,
                ShowInTaskbar = false,
                BackColor = Color.FromArgb(64, 64, 64),
            };
            var intro = new Label { Text = introText,ForeColor = Color.White, AutoSize = false, Location = new Point(12, 12), Size = new Size(496, 36) };
            var list = new TextBox
            {
                Text = text, Multiline = true, ReadOnly = !editable, AcceptsReturn = editable, WordWrap = editable, ScrollBars = ScrollBars.Both,
                BackColor = Color.FromArgb(64, 64, 64), ForeColor = Color.White, Location = new Point(12, 52), Size = new Size(496, 260), AccessibleName = intro.Text,
            };
            var copy = new Button { Text = Loc.T("ui.mask.copy"), Location = new Point(318, 322), Size = new Size(94, 28), UseVisualStyleBackColor = true };
            var close = new Button { Text = Loc.T("ui.close"), DialogResult = DialogResult.OK, Location = new Point(418, 322), Size = new Size(90, 28), UseVisualStyleBackColor = true };
            list.TextChanged += (_, _) => copy.Text = Loc.T("ui.mask.copy");   // what was copied is no longer what is shown
            copy.Click += (_, _) =>
            {
                if (list.TextLength == 0) return;   // the clipboard refuses an empty text
                try { Clipboard.SetText(list.Text); copy.Text = Loc.T("ui.mask.copied"); }
                catch (System.Runtime.InteropServices.ExternalException ex) { MessageBox.Show(dialog, ex.Message, "PingTool", MessageBoxButtons.OK, MessageBoxIcon.Warning); }   // another program holds the clipboard
            };
            dialog.Controls.AddRange(new Control[] { intro, list, copy, close });
            DpiScale.ScaleWindow(dialog);
            dialog.AcceptButton = close;
            dialog.CancelButton = close;
            dialog.ActiveControl = close;   // a text box that gets the focus first opens with its whole text selected
            return dialog;
        }
    }
}
