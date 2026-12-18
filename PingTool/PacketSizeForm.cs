using System.Net;

namespace PingTool
{
    // "Largest packet that passes", on demand for the host picked in the list: see PacketSizeTest. Starts when it opens; closing it stops it.
    internal sealed class PacketSizeForm : Form
    {
        private readonly CancellationTokenSource cts = new();
        private readonly TextBox output;

        // The result, for the report; null when the test did not go to its end.
        public PacketSizeResult? Result { get; private set; }

        // probe, card: what the bench replaces.
        public PacketSizeForm(HostSession session, IPAddress ip, Func<IPAddress, PacketProbe>? probe = null, Func<IPAddress, (string Name, int Mtu)?>? card = null)
        {
            Text = Loc.T("ps.window", session.DisplayName);
            ClientSize = new Size(560, 330);
            MinimumSize = SizeFromClientSize(new Size(400, 200));
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = Color.FromArgb(64, 64, 64);

            output = new TextBox
            {
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = Color.FromArgb(40, 40, 40), ForeColor = Color.White,
                Location = new Point(10, 10), Size = new Size(540, 276), AccessibleName = Loc.T("ps.title"),
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
            };
            var close = new Button { Text = Loc.T("ui.close"), Location = new Point(470, 294), Size = new Size(80, 28), DialogResult = DialogResult.Cancel,
                Anchor = AnchorStyles.Bottom | AnchorStyles.Right, UseVisualStyleBackColor = true };
            CancelButton = close;
            Controls.Add(output);
            Controls.Add(close);
            DpiScale.ScaleWindow(this);

            FormClosing += (_, _) => cts.Cancel();
            Shown += async (_, _) => await RunAsync(session, ip, probe ?? PacketSizeTest.WindowsProbe, card ?? PacketSizeTest.CardFor);
        }

        // FormClosing has already cancelled the source: a test still running holds a token that stays valid after this.
        protected override void Dispose(bool disposing)
        {
            if (disposing) cts.Dispose();
            base.Dispose(disposing);
        }

        private void Say(string line)
        {
            if (!IsDisposed) output.AppendText(line + "\r\n");   // at the end, and the end is shown
        }

        private async Task RunAsync(HostSession session, IPAddress ip, Func<IPAddress, PacketProbe> probe, Func<IPAddress, (string Name, int Mtu)?> card)
        {
            var token = cts.Token;
            try
            {
                _ = ProbeTarget.TryParse(session.Address, out var target, out _);
                if (await PacketSizeTest.Ipv4Of(target?.Host ?? "", ip, token) is not { } address) { Say(Loc.T("ps.ipv6")); return; }

                var found = await Task.Run(() => card(address), token);
                string name = found?.Name ?? Loc.T("ps.card");
                int mtu = found?.Mtu ?? PacketSizeTest.DefaultMtu;
                Say(Loc.T("ps.start", session.DisplayName, address));
                Say(found is null ? Loc.T("ps.mtu.unknown", mtu) : Loc.T("ps.mtu", name, mtu));
                Say("");
                var result = await PacketSizeTest.RunAsync(probe(address), mtu, (size, answer) =>
                    Say(Loc.T("ps.step", size, Loc.T(answer switch { PacketAnswer.Ok => "ps.ok", PacketAnswer.TooBig => "ps.refused", _ => "ps.none" }))), token);
                if (IsDisposed) return;

                Result = result;
                Say("");
                Say(result.Describe(session.DisplayName, name));
                // Who refused, when it is a router of the way and not this PC (which answers for its own card, and for a limit it has learned).
                if (result.RefusedBy is { } by && !by.Equals(IPAddress.Any) && !IPAddress.IsLoopback(by) && !LocalNetworks.IsOwn(by)) Say(Loc.T("ps.by", by));
            }
            catch (OperationCanceledException)
            {
                // The window was closed.
            }
            catch (Exception ex)
            {
                // Nothing above an async void handler can catch it, and PingTool would stop on it.
                Say(Loc.T("ps.failed", ex.GetBaseException().Message));
            }
        }
    }
}
