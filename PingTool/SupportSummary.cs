using System.Globalization;
using System.Text;

namespace PingTool
{
    // The report in a few lines of plain text, for the form or the chat of a provider's support: the period, the dated cuts, their total and
    // whether the router answered meanwhile. The cuts of several targets at the same time are one cut of the line. What does not speak of the
    // line (the local network, one target alone, planned) is counted at the end, not hidden.
    internal static class SupportSummary
    {
        public const int MaxCuts = 5;

        private sealed record Cut(DateTimeOffset Start, DateTimeOffset Stop, bool Ongoing, bool Sure, LocalWitness Local);

        // d: the real data (the sides need the real addresses); masking: what its reader must not see. key: see ReportAnonymizer.
        public static string Build(ReportData d, ReportMasking masking, out List<string> key)
        {
            var c = CultureInfo.InvariantCulture;   // dates like the report: the reader is somewhere else
            string T(DateTimeOffset t) => t.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz", c);
            var end = d.PeriodEnd ?? d.GeneratedAt;
            var outages = d.Incidents.Zip(FaultSides.Judge(d), (i, j) => (Incident: i, j.Side, j.Local)).Where(x => x.Incident.Kind == IncidentKind.Outage).ToList();
            var unplanned = outages.Where(x => !x.Incident.Planned).ToList();
            var cuts = Merge(unplanned.Where(x => x.Side == FaultSide.Provider || x.Side == FaultSide.Unknown && !d.ProviderView), end);
            var masked = ReportAnonymizer.Apply(d, masking, out key);

            var s = new StringBuilder();
            s.AppendLine(Loc.T("su.title"));
            s.AppendLine(Loc.T("su.period", T(d.RunStart), T(end), IncidentLog.FormatDuration(end - d.RunStart)));
            if (cuts.Count == 0) s.AppendLine(Loc.T(d.ProviderView ? "su.none.provider" : "su.none"));
            else
            {
                s.AppendLine(Loc.Count("su.total", cuts.Count, IncidentLog.FormatDuration(cuts.Aggregate(TimeSpan.Zero, (sum, x) => sum + (x.Stop - x.Start)))));
                s.AppendLine();
                s.AppendLine(cuts.Count > MaxCuts ? Loc.T("su.longest", MaxCuts) : Loc.T("su.list"));
                foreach (var x in cuts.OrderByDescending(x => x.Stop - x.Start).Take(MaxCuts))
                    s.AppendLine("- " + Loc.T(x.Ongoing ? "su.cut.ongoing" : "su.cut", T(x.Start), T(x.Stop), IncidentLog.FormatDuration(x.Stop - x.Start))
                        + "; " + Loc.T("su.local." + x.Local.ToString().ToLowerInvariant()) + (x.Sure ? "" : "; " + Loc.T("su.unsure")));
            }

            s.AppendLine();
            s.AppendLine(Loc.T("su.targets", string.Join(", ", masked.Hosts.Select(x => x.Label is null ? x.Address : x.Label + " (" + x.Address + ")")), d.Version));
            if (masking.Targets || masking.Ips) s.AppendLine(Loc.T("su.masked"));

            var left = new List<string>();
            void Left(string what, IEnumerable<(Incident, FaultSide, LocalWitness)> of)
            {
                int n = Merge(of, end).Count;   // counted like the cuts: several targets at the same time are one
                if (n > 0) left.Add(Loc.Count("su.left." + what, n));
            }

            Left("here", unplanned.Where(x => x.Side == FaultSide.Here));
            Left("target", unplanned.Where(x => x.Side == FaultSide.Target));
            if (d.ProviderView) Left("unknown", unplanned.Where(x => x.Side == FaultSide.Unknown));
            Left("planned", outages.Where(x => x.Incident.Planned));
            if (left.Count > 0) s.AppendLine(Loc.T("su.left", string.Join(", ", left)));
            return s.ToString().TrimEnd();
        }

        private static List<Cut> Merge(IEnumerable<(Incident Incident, FaultSide Side, LocalWitness Local)> outages, DateTimeOffset end)
        {
            var cuts = new List<Cut>();
            foreach (var (i, side, local) in outages.OrderBy(x => x.Incident.Start))
            {
                var next = new Cut(i.Start, i.End ?? end, i.Ongoing, side == FaultSide.Provider, local);
                if (cuts.Count == 0 || next.Start > cuts[^1].Stop) { cuts.Add(next); continue; }

                // One cut seen by several targets says only what all of them do.
                var last = cuts[^1];
                cuts[^1] = last with
                {
                    Stop = next.Stop > last.Stop ? next.Stop : last.Stop,
                    Ongoing = last.Ongoing || next.Ongoing,
                    Sure = last.Sure && next.Sure,
                    Local = last.Local == next.Local ? last.Local
                        : last.Local == LocalWitness.Failed || next.Local == LocalWitness.Failed ? LocalWitness.Failed
                        : last.Local == LocalWitness.NotMeasured || next.Local == LocalWitness.NotMeasured ? LocalWitness.NotMeasured : LocalWitness.Device,
                };
            }

            return cuts;
        }
    }
}
