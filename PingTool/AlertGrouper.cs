namespace PingTool
{
    // One target's alert, kept back for a moment so that several can be told as one.
    // Service: the service the user declared for the target (see TargetOptions), which the summary uses to show what belongs together.
    internal sealed record HeldAlert(string Address, string Name, HostChange Change, string Text, TimeSpan? Outage, DateTimeOffset Time, string? Service = null);

    // The optional grouping of alerts (Settings.AlertGroupSeconds, 0 = off): a connection that drops takes many targets down within a
    // few seconds, and one balloon, one sound and one webhook message each is a burst nobody can read. While the window is open, the
    // "down" alerts are held, and the "up" alerts apart; when it closes, two or more of a kind become ONE summary naming the targets,
    // and a single one is told as it always was. Degraded and recovered alerts are never held. The incidents themselves, the log and the
    // report are not touched: each target keeps its own outage there.
    internal sealed class AlertGrouper
    {
        public const int MaxSeconds = 120;
        public const int NamesShown = 4;

        public int WindowSeconds { get; set; }

        private readonly Dictionary<HostChange, List<HeldAlert>> held = new();

        public static bool CanGroup(HostChange change) => change is HostChange.Down or HostChange.Up;

        // True when the alert is kept back; `first` then says that it opened the window, so the caller has to flush when it closes.
        public bool Hold(HeldAlert alert, out bool first)
        {
            first = false;
            if (WindowSeconds <= 0 || !CanGroup(alert.Change)) return false;

            if (!held.TryGetValue(alert.Change, out var list)) held[alert.Change] = list = new List<HeldAlert>();
            first = list.Count == 0;
            list.Add(alert);
            return true;
        }

        public List<HeldAlert> Take(HostChange change)
        {
            if (!held.Remove(change, out var list)) return new List<HeldAlert>();
            return list;
        }

        // The targets of the last outage told as a group, still waiting to be told back up together: address -> name.
        private readonly Dictionary<string, string> open = new();
        private readonly HashSet<string> group = new();   // every address of that outage, the ones already back included
        private DateTimeOffset openSince;

        public void Reset()
        {
            held.Clear();
            open.Clear();
            group.Clear();
        }

        // A summary of several targets down has just been told: those targets are now followed until all of them are back. One that had come
        // back and goes down again, alone, before the others are back is followed again: "all back" would be false without it.
        public void Announce(IReadOnlyList<HeldAlert> downs)
        {
            if (downs.Count < 2 && !(open.Count > 0 && downs.Any(d => group.Contains(d.Address)))) return;
            if (open.Count == 0) openSince = downs.Min(d => d.Time);
            foreach (var d in downs)
            {
                open[d.Address] = d.Name;
                group.Add(d.Address);
            }
        }

        // Targets are back up: the text that says the whole group is back, or null while some of it is still down (or when no group was told).
        public string? Recovered(IReadOnlyList<HeldAlert> ups, DateTimeOffset now)
        {
            if (open.Count == 0) return null;
            foreach (var u in ups) open.Remove(u.Address);
            if (open.Count > 0) return null;

            string text = Loc.T("alert.group.allup", group.Count, IncidentLog.FormatDuration(now - openSince));
            group.Clear();
            return text;
        }

        // Targets of a declared service are shown together: "Mail (a, b), c". At most NamesShown targets are named, in a service or not, and the
        // others are counted: "Mail (a, b, c, d) (+26 more)".
        // `items`: one per target. Two targets of the same name are told apart by their address: "a [10.0.0.1], a [10.0.0.2]".
        private static string Shown(IReadOnlyList<HeldAlert> items)
        {
            var twice = items.GroupBy(i => i.Name, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
            var shown = new List<string>();
            int left = NamesShown, more = 0;
            foreach (var service in items.GroupBy(i => i.Service ?? "", StringComparer.OrdinalIgnoreCase))
            {
                var all = service.Select(i => twice.Contains(i.Name) ? $"{i.Name} [{i.Address}]" : i.Name).ToList();
                var names = all.Take(left).ToList();
                left -= names.Count;
                more += all.Count - names.Count;
                if (names.Count == 0) continue;
                if (service.Key.Length > 0 && all.Count > 1) shown.Add($"{service.Key} ({string.Join(", ", names)})");
                else shown.AddRange(names);
            }

            return string.Join(", ", shown) + (more > 0 ? " " + Loc.T("alert.group.more", more) : "");
        }

        // The text of several alerts of one kind told as one: how many, which, and for the targets back up how long the longest outage lasted.
        public static string Summary(IReadOnlyList<HeldAlert> items)
        {
            // Targets are counted by address, as Announce does: two of them can have the same name.
            var targets = items.DistinctBy(i => i.Address, TargetKey.Comparer).ToList();
            string list = Shown(targets);
            if (items[0].Change == HostChange.Down) return Loc.T("alert.group.down", targets.Count, list);

            TimeSpan? longest = items.Where(i => i.Outage is not null).Select(i => i.Outage!.Value).DefaultIfEmpty().Max();
            return longest is { } d && d > TimeSpan.Zero
                ? Loc.T("alert.group.up.after", targets.Count, list, IncidentLog.FormatDuration(d))
                : Loc.T("alert.group.up", targets.Count, list);
        }
    }
}
