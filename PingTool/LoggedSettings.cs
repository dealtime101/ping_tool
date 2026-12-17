using System.Globalization;
using System.Text.Json;

namespace PingTool
{
    // The probe settings and the limits a target was measured with, from this moment on: kept in the log files as a remark row
    // ("# settings ", see PingLog.SettingsRow), so that a comparison of two periods can say what was not the same. Written at each Start, and
    // again at the top of each daily file (see AutoLog). A reader that does not know the row skips it like any remark.
    internal sealed record LoggedSettings(DateTimeOffset Time, string Host, RunSettings Settings)
    {
        public const string RemarkTag = "settings ";
        private const string TimeFormat = "yyyy-MM-dd'T'HH:mm:ss.fffzzz";

        // I interval, O timeout, S packet size, L slow above, P loss percent, D down after, M voice quality (0 = not used).
        private sealed record Remark(string T, string H, int I, int O, int S, int L, int P, int D, double M);

        public string ToRemark() => JsonSerializer.Serialize(new Remark(Time.ToString(TimeFormat, CultureInfo.InvariantCulture), Host, Settings.IntervalMs, Settings.TimeoutMs,
            Settings.PacketSize, Settings.DegradedLatencyMs, Settings.DegradedLossPercent, Settings.DownAfter, Settings.DegradedMos));

        public LogEntry ToEntry() => new(Time, Host, PingLog.SettingsStatus, null, ToRemark());

        // Null when the text is not a well formed row: it is then a remark like another.
        public static LoggedSettings? FromRemark(string escaped)
        {
            try
            {
                var r = JsonSerializer.Deserialize<Remark>(Uri.UnescapeDataString(escaped));
                if (r is null || string.IsNullOrEmpty(r.H) || r.I <= 0
                    || !DateTimeOffset.TryParseExact(r.T, TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)) return null;
                return new LoggedSettings(time, r.H, new RunSettings(r.I, r.O, r.S, r.L, r.P, r.D, r.M));
            }
            catch (JsonException)
            {
                return null;
            }
        }

        // What `host` was measured with between two of its pings, in order, each once. Known: the settings of the FIRST ping are there too
        // (a log begun by an earlier version has none for its beginning).
        public static (List<RunSettings> Used, bool Known) Between(IEnumerable<LoggedSettings> all, string host, DateTimeOffset first, DateTimeOffset last)
        {
            var rows = all.Where(s => TargetKey.Same(s.Host, host) && s.Time <= last).OrderBy(s => s.Time).ToList();
            int start = rows.FindLastIndex(s => s.Time <= first);
            return (rows.Skip(Math.Max(0, start)).Select(s => s.Settings).Distinct().ToList(), start >= 0);
        }
    }
}
