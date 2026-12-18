using System.Globalization;
using System.Text;

namespace PingTool
{
    // What an exception nobody caught leaves behind: one entry in crash.log next to settings.json, so that a monitoring that stopped
    // or misbehaved in the night can be explained in the morning. Writing it must never throw (it runs inside the handler of last resort).
    internal static class CrashLog
    {
        public const long MaxBytes = 1_000_000;   // the file never goes past this once it holds an entry (one generation kept): it cannot grow for ever

        // The file is moved aside BEFORE the entry that would take it over MaxBytes (the size it has now plus the entry), not after: an
        // entry written on top of a file that was exactly at the limit, or a large one, went over it. An entry bigger than MaxBytes on its
        // own is the one case where the file is larger: it holds only that entry.
        internal static bool NeedsRotation(long currentBytes, long entryBytes) => currentBytes > 0 && currentBytes + entryBytes > MaxBytes;

        private static readonly object gate = new();

        public static string DefaultPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PingTool", "crash.log");

        // fatal = the process is going down (a thread other than the window's); otherwise PingTool carries on after the error.
        public static string Entry(object? exception, DateTimeOffset time, string version, bool fatal)
        {
            var text = new StringBuilder();
            text.Append(time.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture))
                .Append(" PingTool ").Append(version).Append(fatal ? " - FATAL" : " - continued").Append("\r\n")
                .Append(RemoveSecrets(MaskProfile(Describe(exception), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)))).Append("\r\n\r\n");
            return text.ToString();
        }

        // The addresses of the webhooks (a secret: whoever has one can post to the channel), told by Settings when it reads them: wherever one
        // shows in the text of an exception it is replaced. One that was told stays known: a save reads the file again, and an address taken
        // out of it meanwhile is still the one this window posts to.
        private static string[] knownSecrets = Array.Empty<string>();

        internal static void KnowSecrets(IEnumerable<string> secrets) => knownSecrets = knownSecrets.Concat(secrets).Where(s => s.Length >= 8).Distinct(StringComparer.Ordinal).ToArray();

        // Everything before "@" in the authority: "user:password@", but also a token alone ("https://token@host") and ":password@".
        private static readonly System.Text.RegularExpressions.Regex UserInfo = new(@"(?<=://)[^/\s?#@]+@", System.Text.RegularExpressions.RegexOptions.Compiled);
        private static readonly System.Text.RegularExpressions.Regex Query = new(@"(?<url>[a-z][a-z0-9+.-]*://[^\s?#""'<>]+)\?[^\s""'<>]*", System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        private static readonly System.Text.RegularExpressions.Regex Bearer = new(@"\b(Bearer|Basic)\s+[A-Za-z0-9._~+/=-]{8,}", System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        // The name may have a prefix ("access_token", "client_secret": "_" is a letter for \b, which found no edge there), and quotes may stand
        // around the name and the value (JSON "password":"abc", password="abc"); a quoted value is taken whole, spaces included.
        private static readonly System.Text.RegularExpressions.Regex Named = new(@"(?<![A-Za-z0-9])(?<name>(?:[A-Za-z0-9]+[_-])*(?:token|password|passwd|secret|api[_-]?key|access[_-]?key))(?<sep>[""']?\s*[=:]\s*)(?<value>""[^""]*""|'[^']*'|[^\s&;,""']+)", System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        // The file is attached to bug reports. What an exception says can hold a secret that the program does not know it holds: the user and
        // password of an address ("user:password@" before the host), the query of an address (?token=...), an Authorization header, a value after
        // "password=" or "token=". These forms are taken out, and the webhook addresses of the settings. It is a list of forms, not of
        // everything an exception may say: a secret that has none of these forms stays.
        internal static string RemoveSecrets(string text)
        {
            foreach (string secret in knownSecrets) text = text.Replace(secret, "(webhook address)", StringComparison.Ordinal);
            text = UserInfo.Replace(text, "***@");   // no space in it: the address must still read as one for the query rule below
            text = Query.Replace(text, "${url}?(query removed)");
            text = Bearer.Replace(text, "$1 (removed)");
            return Named.Replace(text, "${name}${sep}(removed)");
        }

        // The file is the one a person attaches to a bug report: the folder of the user's profile (C:\Users\name\...) appears in the message
        // of a file error and in a stack trace with source paths, and it holds the user's name. It is written as %USERPROFILE% instead.
        internal static string MaskProfile(string text, string profileFolder)
        {
            string folder = profileFolder.TrimEnd('\\', '/');
            if (folder.Length < 3) return text;
            // Only the folder itself, not the beginning of another name: C:\Users\bob must not eat the start of C:\Users\bobby\... (the
            // report would show "%USERPROFILE%by" and mislead). A letter, a digit, "_" or "-" after it means the name goes on.
            return System.Text.RegularExpressions.Regex.Replace(text, System.Text.RegularExpressions.Regex.Escape(folder) + @"(?![\p{L}\p{N}_\-])",
                "%USERPROFILE%", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        }

        // "TypeName: message" for a box or a console line; the type alone when the message cannot be read (a Message that throws), and a
        // fixed word when there is no exception object. Never throws: it is called while the program is going down.
        public static string Summary(object? exception)
        {
            if (exception is not Exception ex) return exception is null ? "unknown error" : "unknown error (" + exception.GetType().Name + ")";
            string type = ex.GetType().Name;
            try
            {
                return type + ": " + ex.Message;
            }
            catch (Exception)
            {
                return type + " (its message could not be read)";
            }
        }

        // The text of the exception. This runs in the handler of last resort, where a throw is a trace lost: an exception whose own ToString,
        // Message or StackTrace throws is described by its type (and what can still be read of it) instead of breaking the entry.
        private static string Describe(object? exception)
        {
            if (exception is null) return "(no exception object)";
            try
            {
                return exception.ToString() ?? "(no text)";
            }
            catch (Exception ex)
            {
                string type = exception.GetType().FullName ?? exception.GetType().Name;
                string why = ex.GetType().FullName ?? ex.GetType().Name;
                return $"{type} (its own text could not be read: {why})";
            }
        }

        // The errors whose entry is in the file and which may come again, the most recent last. Several, not only the last one: two errors
        // that take turns would each be new every time, and written in full every time.
        // Written = how many repeats the last note in the file counts (1 = the entry alone). A repeat that is counted between two milestones is
        // not in the file until a note says it: when a new error comes, or the process ends (FlushRepeats), the count so far is written, so
        // that "10 times so far" is not all the file says of an error that came 57 times.
        private sealed class Seen(string signature, string path)
        {
            public string Signature { get; } = signature;
            public string Path { get; } = path;
            public int Repeats = 1, Written = 1;
            // When it came last: the final note is written when the process ends, maybe hours after the error stopped.
            public DateTimeOffset Last = DateTimeOffset.Now;
        }

        private const int MaxSeen = 8;
        private static readonly List<Seen> recent = new();

        // What identifies an error: the entry without its first line (the time and the version) - but with whether it is FATAL, which is
        // on that line. The same error that PingTool survived a minute ago and now ends the process is not a repeat: counted as one, it
        // would not be written at all (a repeat is written at the 2nd time, then the 10th...), and the log would not say that it stopped.
        private static string SignatureOf(string entry)
        {
            int at = entry.IndexOf("\r\n", StringComparison.Ordinal);
            if (at < 0) return entry;
            return (entry.AsSpan(0, at).EndsWith(" - FATAL", StringComparison.Ordinal) ? "FATAL\r\n" : "") + entry[(at + 2)..];
        }

        // A repeat is written to the file at the 2nd time, then at the 10th, the 100th, the 1000th...
        internal static bool IsMilestone(int n)
        {
            if (n == 2) return true;
            if (n < 10) return false;
            while (n % 10 == 0) n /= 10;
            return n == 1;
        }

        // The error is named by the first line of its entry: the entry right above the note can be that of another one.
        private static string RepeatNote(Seen error, bool final = false)
        {
            string[] lines = error.Signature.Split("\r\n", 3);
            string name = lines[0] == "FATAL" && lines.Length > 1 ? lines[1] : lines[0];
            const string Time = "yyyy-MM-dd HH:mm:ss zzz";
            return DateTimeOffset.Now.ToString(Time, CultureInfo.InvariantCulture)
                + " The same error again: " + error.Repeats.ToString(CultureInfo.InvariantCulture)
                + (final ? " times in all, the last at " + error.Last.ToString(Time, CultureInfo.InvariantCulture) : " times so far")
                + " (see the entry above: " + TextCut.Units(name.Split('\n')[0], 200) + ").\r\n\r\n";
        }

        private static void Append(string path, string text, Action<string, string>? write) =>
            (write ?? ((p, t) => File.AppendAllText(p, t, new UTF8Encoding(false))))(path, text);

        // Writes the counts that the file does not say yet; true when there was one. Under `gate`.
        private static bool WriteUnsaid(Action<string, string>? write, Func<string, bool>? exists)
        {
            bool any = false;
            foreach (var error in recent.Where(r => r.Repeats > r.Written && (exists ?? File.Exists)(r.Path)))
            {
                Append(error.Path, RepeatNote(error, final: true), write);
                error.Written = error.Repeats;
                any = true;
            }

            return any;
        }

        // The count of the repeats that the file does not say yet, written; true when a note was written. Called when the process ends. Only
        // while the entry that the note points at is in the file (a file deleted since holds none).
        public static bool FlushRepeats(Action<string, string>? write = null, Func<string, bool>? exists = null)
        {
            try
            {
                lock (gate) return WriteUnsaid(write, exists);
            }
            catch (Exception)
            {
                return false;   // the last-resort handler never throws
            }
        }

        // Forgets the errors seen (what the tests use to start from nothing).
        internal static void ForgetLast() { lock (gate) recent.Clear(); }

        // False when it could not be written (no folder, disk full...): the caller says so, nothing is thrown. WHATEVER the cause: this is
        // the last-resort handler, called from the code that handles what nobody else caught, and an exception leaving it (a
        // SecurityException from a locked-down profile, a path the system refuses in a way not foreseen here) would replace the error
        // that is being reported by another one and end the program. `write` is a seam for the tests: what appends the text.
        // `exists` is a seam too: whether the file is there (File.Exists).
        public static bool TryAppend(string path, string entry, Action<string, string>? write = null, Func<string, bool>? exists = null)
        {
            try
            {
                lock (gate)
                {
                    // The same error over and over (a loop that fails every second) would fill the file, and two rotations later the FIRST
                    // entry, the cause, would be gone. The first one is written in full; the repeats are counted and said at 2, 10, 100...
                    // A repeat points at "the entry above": it is one only while that entry is in the file. A file that was deleted since (by
                    // the user, a cleaner) holds no such entry, and the error is written in full again.
                    string original = entry;
                    string signature = SignatureOf(entry);
                    if (!(exists ?? File.Exists)(path)) recent.RemoveAll(r => r.Path == path);
                    var known = recent.Find(r => r.Signature == signature && r.Path == path);
                    bool repeat = known is not null;
                    // A new error: the counts that the file does not say yet are written first (they were counted, not written).
                    if (known is null)
                    {
                        try { WriteUnsaid(write, exists); }
                        catch (Exception) { }   // a note that did not reach the file is lost; the new entry is the one that matters
                    }
                    else
                    {
                        recent.Remove(known);   // the most recent last
                        recent.Add(known);
                        known.Repeats++;
                        known.Last = DateTimeOffset.Now;
                        if (!IsMilestone(known.Repeats)) return true;   // counted, not written: it is in the entry above
                        entry = RepeatNote(known);
                    }

                    bool reached = false;
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                        // Moving the old file aside is housekeeping: if it fails (crash.log.1 held by an editor or an antivirus), the entry is written
                        // all the same, the file just goes over MaxBytes this once. The entry is the one thing this method is for.
                        bool rotated = false;
                        try
                        {
                            if (File.Exists(path) && NeedsRotation(new FileInfo(path).Length, Encoding.UTF8.GetByteCount(entry)))
                            {
                                File.Move(path, path + ".1", overwrite: true);
                                rotated = true;
                            }
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
                        {
                            System.Diagnostics.Debug.WriteLine("crash.log could not be rotated: " + ex.Message);
                        }

                        // The entries that the notes would send the reader to have just been moved to crash.log.1: the new file starts with the error
                        // in full, and the others are written in full again if they come back (their last counts go with their entries).
                        if (rotated)
                        {
                            entry = original;
                            repeat = false;
                            foreach (var other in recent.Where(r => r != known && r.Path == path && r.Repeats > r.Written))
                            {
                                try { Append(path + ".1", RepeatNote(other, final: true), write); }
                                catch (Exception) { }   // a count lost, not the entry
                            }

                            recent.RemoveAll(r => r.Path == path);
                        }

                        Append(path, entry, write);
                        reached = true;
                    }
                    finally
                    {
                        // The note of a milestone did not reach the file: the count goes back, so that the next occurrence is the same
                        // milestone again and tries once more, not an ordinary repeat that is counted and never written.
                        if (!reached && known is not null) known.Repeats--;
                    }

                    // Only an entry that REACHED the file is the one the repeats refer to: after a failed write the next one must be written.
                    if (!repeat)
                    {
                        if (signature.Length > 0) recent.Add(new Seen(signature, path));
                        if (recent.Count > MaxSeen) recent.RemoveAt(0);   // its count was written above, before the new entry
                    }
                    else known!.Written = known.Repeats;   // the note of a milestone is in the file: the count it says
                }

                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
