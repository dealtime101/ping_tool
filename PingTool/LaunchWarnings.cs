namespace PingTool
{
    // What a launch has to say: a settings file that could not be read, addresses left out, no gateway found. With the window up each is a
    // box (once the window is shown); started minimized (the window never shows, so no box does) all of them go in one balloon, so that a
    // monitoring that runs with an incomplete list or the default settings is not silent about it.
    internal static class LaunchWarnings
    {
        public const int MaxBalloonChars = 250;   // a balloon holds 255 characters; beyond that the system cuts or refuses the text

        // One text for the balloon: the warnings one under the other. Too long for it, each is cut to its share of the room (what a short one
        // does not use goes to the others), so that a long first one does not hide that there are others, and a pointer to the window ends it.
        public static string Balloon(IReadOnlyList<string> warnings)
        {
            const string More = "\n(open the window for the rest)";
            var texts = warnings.Where(w => !string.IsNullOrWhiteSpace(w)).Select(w => w.Trim().Replace("\r\n", " ", StringComparison.Ordinal).Replace('\n', ' ')).ToList();
            string whole = string.Join("\n", texts);
            if (whole.Length <= MaxBalloonChars) return whole;

            int room = MaxBalloonChars - More.Length - (texts.Count - 1), left = texts.Count;
            foreach (int i in Enumerable.Range(0, texts.Count).OrderBy(i => texts[i].Length).ToList())
            {
                int share = Math.Max(1, room / left--);
                if (texts[i].Length > share) texts[i] = TextCut.Units(texts[i], share - 1).TrimEnd() + "…";
                room -= texts[i].Length;
            }

            return string.Join("\n", texts) + More;
        }
    }
}
