using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PingTool
{
    // The range each numeric setting may take: the same limits as the boxes in the window.
    // A settings.json that is valid JSON can still hold -5 or 2147483647; those are pulled
    // back to the nearest limit when loaded, instead of travelling on to the code that probes.
    internal static class Limits
    {
        public static readonly (int Min, int Max) IntervalMs = (100, 60_000);
        public static readonly (int Min, int Max) TimeoutMs = (100, 10_000);
        public static readonly (int Min, int Max) PacketSize = (1, 65_500);
        public static readonly (int Min, int Max) DegradedLatencyMs = (1, 10_000);   // no reply takes longer than the longest timeout
        public static readonly (int Min, int Max) DegradedLossPercent = (1, 100);
        public static readonly (int Min, int Max) DownAfter = (1, 20);

        public static int Clamp(int value, (int Min, int Max) range) => Math.Clamp(value, range.Min, range.Max);

        // "MOS below": 0 = no such limit, otherwise a MOS between 1.0 and 4.5 (the scale ends of RecentStats.MosOf), to one decimal as
        // the box shows it. Anything that is not a number, or is under 1, means "off".
        public const double MaxMos = 4.5;
        public static double ClampMos(double value) => double.IsNaN(value) || value < 1 ? 0 : Math.Round(Math.Min(value, MaxMos), 1);
    }

    // What survives between two launches. A missing, unreadable or hand-broken
    // file must never stop the app from starting: it just means defaults.
    internal sealed class Settings
    {
        public const int MaxRecent = 10;
        private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

        // The file is meant to be edited by hand (the log folder, the limits, the webhooks live only there): a trailing comma, a
        // comment or "intervalMs" for "IntervalMs" is not a reason to throw away the host list and the profiles.
        private static readonly JsonSerializerOptions ReadOptions = new()
        {
            AllowTrailingCommas = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            PropertyNameCaseInsensitive = true,
        };

        public string Address { get; set; } = "google.ca";
        public List<string> Recent { get; set; } = new();
        public List<string> Hosts { get; set; } = new();
        public int IntervalMs { get; set; } = 1000;
        public int TimeoutMs { get; set; } = 1000;
        public int PacketSize { get; set; } = 32;
        public bool Alert { get; set; } = true;
        public bool Compact { get; set; }

        // The size of the window the user chose (client area, pixels at 100 %); 0 = never resized, use the default.
        public int WindowWidth { get; set; }
        public int WindowHeight { get; set; }

        // "Save log to disk": every ping appended to a daily CSV per host (see AutoLog), in this
        // folder; blank = %APPDATA%\PingTool\logs. The folder is edited in settings.json.
        public bool SaveLog { get; set; }

        // Webhook addresses (Slack, Discord, ntfy, Teams, or any URL that accepts a JSON POST) that receive each
        // alert besides the sound and the balloon. Edited in settings.json. A webhook address is a secret: anyone who
        // has it can post to the channel, so it is never shown in a message or written to a log, and the file holds it encrypted
        // for the Windows user (see SecretText). In memory: the plain addresses.
        public const int MaxWebhooks = 5;
        [JsonIgnore]
        public List<string> Webhooks { get; set; } = new();

        // "Webhooks" as the file holds it. Reading: encrypted or typed by hand, Normalize sorts them out. Writing: encrypted, and the ones
        // this user cannot decrypt as they were (the file may be shared with the PC or the user that can). Those refused stay too:
        // one too many is encrypted like the others, one with a typing mistake is not, since the person has to read it to correct it.
        [JsonPropertyName("Webhooks")]
        public List<string> StoredWebhooks
        {
            get => Webhooks.Select(SecretText.Protect).Concat(refusedWebhooks).Concat(lockedWebhooks).ToList();
            set => Webhooks = value;
        }

        private List<string> lockedWebhooks = new();
        private List<string> refusedWebhooks = new();
        public string LogFolder { get; set; } = "";

        // A host is "degraded" when the last 10 pings show this much loss or this
        // average latency (see HostMonitor). Edited in settings.json.
        public int DegradedLatencyMs { get; set; } = 150;
        public int DegradedLossPercent { get; set; } = 30;
        // Also degraded when the voice quality (MOS, see RecentStats) of the last 10 pings falls below this; 0 = not used.
        public double DegradedMos { get; set; }
        // Several targets going down (or coming back) within this many seconds are told as ONE alert (see AlertGrouper); 0 = each on its own.
        // Edited in settings.json.
        public int AlertGroupSeconds { get; set; }
        // The box of the window was unticked: each alert on its own, and AlertGroupSeconds keeps the length the user chose.
        public bool AlertGroupOff { get; set; }
        // Times when a fault is expected, such as "Sat,Sun 00:00-06:00" or "Mon-Fri 02:00-03:30" (see MaintenanceWindows): no alert is
        // raised in them, and an incident that begins in one is marked planned. Edited in settings.json.
        public List<string> Maintenance { get; set; } = new();

        public MaintenanceWindows GetMaintenance() => MaintenanceWindows.Parse(Maintenance, out _, out _);
        public int DownAfter { get; set; } = HostMonitor.DefaultDownAfter;

        // A readable name and limits of their own for some targets, by address (see TargetOptions).
        public Dictionary<string, TargetOptions> TargetOptions { get; set; } = new(TargetKey.Comparer);

        // Named monitoring profiles (see Profile) and the one last used.
        public List<Profile> Profiles { get; set; } = new();
        public string ActiveProfile { get; set; } = "";

        public static string DefaultPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "PingTool", "settings.json");

        public static Settings Load(string path)
        {
            try
            {
                string text = File.ReadAllText(path);   // IOException, UnauthorizedAccess and a path NotSupported all come from here: a file problem
                try
                {
                    // A document that is just `null` is valid JSON and holds no settings: like any other file that is not settings it is kept
                    // aside and said, not taken for "nothing to read" (which the next save would replace without a word).
                    var s = JsonSerializer.Deserialize<Settings>(text, ReadOptions) ?? throw new JsonException("The file holds null, not settings.");
                    s.Normalize();
                    s.known = s.Snapshot();
                    return s;
                }
                catch (NotSupportedException ex)
                {
                    // From the deserializer it is about the CONTENT (a value it cannot turn into the setting): a damaged file, not a locked one.
                    throw new JsonException(ex.Message, ex);
                }
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return new Settings();   // first launch: nothing to read, nothing to report
            }
            catch (JsonException ex)
            {
                // The file exists and is damaged (a typo is enough). The next save would overwrite it with the
                // defaults, taking the user's host list and profiles with it: keep it aside first, and say so.
                string? kept = KeepAside(path);
                return new Settings
                {
                    LoadProblem = Loc.T("st.unread", Short(ex.Message))
                        + (kept is null ? Loc.T("st.unread.nokeep") : Loc.T("st.unread.kept", kept))
                        + Loc.T("st.unread.tail"),
                    mustKeepCopy = kept is null,
                };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                // Unreadable right now (locked, no permission): not renamed, it may be fine a moment later.
                System.Diagnostics.Debug.WriteLine($"Settings not loaded from {path}: {ex}");
                return new Settings
                {
                    LoadProblem = Loc.T("st.open", Short(ex.Message)),
                    mustKeepCopy = true,
                };
            }
        }

        // What went wrong while loading, for the window to show; null when nothing did. Never saved.
        [JsonIgnore]
        public string? LoadProblem { get; private set; }

        // How many entries of "Webhooks" get no alert from here: left out on loading (invalid, repeated or over the limit), or kept in the file
        // but encrypted for another Windows user or PC. The second kind counts too: --test-webhooks must not answer "all well" with an
        // alert that will reach nobody. The start-up message tells the two apart. Never saved.
        [JsonIgnore]
        public int WebhooksIgnored { get; private set; }

        // The file exists but was not read (locked, or damaged and not moved aside): what is in memory is the defaults, not the user's
        // settings, so the first save must not be the end of the file. See Save.
        private bool mustKeepCopy;

        // settings.json -> settings.json.bad-20261003-142501-123 (a counter if that name is taken), so that two
        // damaged files in a row do not overwrite each other. Null when the move itself failed.
        // move is File.Move, a parameter so that the race below can be replayed.
        internal static string? KeepAside(string path, Action<string, string>? move = null)
        {
            move ??= File.Move;
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
            for (int n = 0; n < 100; n++)
            {
                string target = path + ".bad-" + stamp + (n == 0 ? "" : "-" + n.ToString(CultureInfo.InvariantCulture));
                if (File.Exists(target)) continue;
                try
                {
                    move(path, target);
                    return target;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // The name was free at the check and taken at the move (another instance, a sync tool): the next name will do.
                    // Any other failure (locked, no permission) is not going to be different with another name.
                    if (File.Exists(target)) continue;
                    System.Diagnostics.Debug.WriteLine($"Settings file not kept aside: {ex}");
                    return null;
                }
            }

            return null;
        }

        // settings.json -> settings.json.unread-20261003-142501-123 (a counter if that name is taken): a copy of the original is NEVER
        // overwritten, a second one (another window that also failed to read the file, in the same millisecond) takes the next name.
        // Returns the copy, or null when there was no file to keep. Throws when the copy could not be made. copy is File.Copy without
        // overwrite, a parameter so that the collision can be replayed.
        internal static string? CopyAside(string full, Action<string, string>? copy = null)
        {
            copy ??= (from, to) => File.Copy(from, to, overwrite: false);
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
            for (int n = 0; n < 100; n++)
            {
                string target = full + ".unread-" + stamp + (n == 0 ? "" : "-" + n.ToString(CultureInfo.InvariantCulture));
                try
                {
                    copy(full, target);
                    return target;
                }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    return null;
                }
                catch (IOException) when (File.Exists(target)) { }   // the name was taken: the next one will do
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw new IOException("The settings file could not be read and a copy of it could not be made: it was not replaced.", ex);
                }
            }

            throw new IOException("The settings file could not be read and no free name was found for a copy of it: it was not replaced.");
        }

        private static string Short(string message) => message.Length <= 160 ? message : TextCut.Units(message, 160) + "...";

        // Makes whatever was read usable: numbers pulled into range, lists free of nulls, blanks,
        // duplicates and excess ("Recent": null would otherwise throw later, far from the cause).
        private void Normalize()
        {
            IntervalMs = Limits.Clamp(IntervalMs, Limits.IntervalMs);
            TimeoutMs = Limits.Clamp(TimeoutMs, Limits.TimeoutMs);
            PacketSize = Limits.Clamp(PacketSize, Limits.PacketSize);
            DegradedLatencyMs = Limits.Clamp(DegradedLatencyMs, Limits.DegradedLatencyMs);
            DegradedLossPercent = Limits.Clamp(DegradedLossPercent, Limits.DegradedLossPercent);
            DegradedMos = Limits.ClampMos(DegradedMos);
            AlertGroupSeconds = Math.Clamp(AlertGroupSeconds, 0, AlertGrouper.MaxSeconds);
            DownAfter = Limits.Clamp(DownAfter, Limits.DownAfter);

            Address = (Address ?? "").Trim();
            LogFolder = (LogFolder ?? "").Trim();
            WindowWidth = WindowWidth <= 0 ? 0 : Math.Min(WindowWidth, WindowSizing.MaxClientWidth);
            WindowHeight = WindowHeight <= 0 ? 0 : Math.Min(WindowHeight, WindowSizing.MaxClientHeight);

            // Only http(s) addresses, no duplicates, at most MaxWebhooks. What is left out is said in the start-up message
            // (without echoing the address): a webhook that silently vanished would mean alerts nobody receives.
            var raw = (Webhooks ?? new List<string>()).Where(w => !string.IsNullOrWhiteSpace(w)).Select(w => w.Trim()).ToList();
            var readable = new List<string>();
            lockedWebhooks = new List<string>();
            foreach (string stored in raw)
            {
                if (SecretText.TryReveal(stored, out string plain)) readable.Add(plain);
                else lockedWebhooks.Add(stored);
            }
            var good = readable.Where(w => WebhookPayload.TryParseUrl(w, out _)).Distinct(StringComparer.Ordinal).Take(MaxWebhooks).ToList();
            refusedWebhooks = readable.Except(good, StringComparer.Ordinal).Select(w => WebhookPayload.TryParseUrl(w, out _) ? SecretText.Protect(w) : w).ToList();
            WebhooksIgnored = raw.Count - good.Count;
            if (good.Count < readable.Count)
                AddProblem(Loc.Count("st.webhooks", readable.Count - good.Count, MaxWebhooks));
            if (lockedWebhooks.Count > 0)
                AddProblem(Loc.Count("st.weblocked", lockedWebhooks.Count));
            Webhooks = good;
            CrashLog.KnowSecrets(readable);   // an exception text must never carry one of them into crash.log
            Maintenance = (Maintenance ?? new List<string>()).Where(w => !string.IsNullOrWhiteSpace(w)).Select(w => w.Trim()).ToList();
            MaintenanceWindows.Parse(Maintenance, out var badWindows, out var overLimit);
            if (badWindows.Count > 0)
                AddProblem(Loc.Count("st.windows", badWindows.Count, string.Join("; ", badWindows.Take(3))));
            if (overLimit.Count > 0)
                AddProblem(Loc.Count("st.windows.over", overLimit.Count, MaintenanceWindows.MaxWindows, string.Join("; ", overLimit.Take(3))));
            ActiveProfile ??= "";
            Recent = (Recent ?? new List<string>())
                .Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => a.Trim())
                .Distinct(TargetKey.Comparer).Take(MaxRecent).ToList();
            Hosts = (Hosts ?? new List<string>())
                .Where(h => !string.IsNullOrWhiteSpace(h)).Select(h => h.Trim())
                .Distinct(TargetKey.Comparer).ToList();   // the same rule as MainForm.AddHost
            TargetOptions = PingTool.TargetOptions.Clean(TargetOptions!);
            var leftOut = new List<string>();
            var trimmed = new List<string>();
            Profiles = ProfileBook.Sanitize(Profiles, leftOut, trimmed);
            if (leftOut.Count > 0) AddProblem(ProfileBook.DescribeLeftOut(leftOut));
            if (trimmed.Count > 0) AddProblem(ProfileBook.DescribeTrimmed(trimmed));
        }

        // What loading had to say: several things can be said at once (a webhook left out AND a profile left out), each on its own line.
        private void AddProblem(string text) => LoadProblem = LoadProblem is null ? text : LoadProblem + "\r\n" + text;

        // Written beside the target and moved over it, so a crash mid-write
        // leaves the old file instead of half of a new one.
        public void Save(string path)
        {
            // The built-in diagnosis is not a saved profile: its targets are read from the network each time it is picked. Written as the
            // active profile, the next start would show it as applied with the targets of the network of today (the gateway of a home
            // that a laptop no longer is at), and the replacement question would treat the list as a diagnosis that is still true.
            string active = ActiveProfile;
            if (string.Equals(active, DiagnosticTargets.ProfileName, StringComparison.Ordinal)) ActiveProfile = "";

            // Two PingTool windows share this file, and a person edits it by hand while they run. The saves take turns (a named mutex of the
            // file), and a save only puts into the file what THIS window changed (see PutInto): the rest stays as the file has it.
            using var turn = TakeTurn(Path.GetFullPath(path));
            try { SaveCore(path); }
            finally { ActiveProfile = active; }
        }

        // Every setting the file holds, but the webhooks: a window never changes those, so the ones of the file always stay.
        private static readonly System.Reflection.PropertyInfo[] Stored = typeof(Settings)
            .GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Where(p => p.Name != nameof(StoredWebhooks) && !p.IsDefined(typeof(JsonIgnoreAttribute), inherit: false)).ToArray();

        // The value of each setting (as JSON, to compare) when this window last read or saved it; null = neither yet: the defaults.
        private Dictionary<string, string>? known;

        private Dictionary<string, string> Snapshot() =>
            Stored.ToDictionary(p => p.Name, p => JsonSerializer.Serialize(p.GetValue(this), p.PropertyType));

        // What this window changed since `known` goes into `file`, the settings as they are on the disk now. Both changed the same setting:
        // this window wins (it is the later one), except in a list, where each entry is looked at by itself. What the file has otherwise is
        // NOT taken into this window: it shows what it showed, and the next start reads the file.
        private void PutInto(Settings file)
        {
            var before = known ?? new Settings().Snapshot();
            var now = Snapshot();
            T Before<T>(string name) => JsonSerializer.Deserialize<T>(before[name])!;
            foreach (var p in Stored.Where(p => now[p.Name] != before[p.Name]))
                p.SetValue(file, p.Name switch
                {
                    nameof(Hosts) => Merge(Hosts, file.Hosts, Before<List<string>>(p.Name), h => h, TargetKey.Comparer),
                    nameof(Recent) => Merge(Recent, file.Recent, Before<List<string>>(p.Name), a => a, TargetKey.Comparer).Take(MaxRecent).ToList(),
                    nameof(Profiles) => Merge(Profiles, file.Profiles, Before<List<Profile>>(p.Name), x => x.Name, StringComparer.OrdinalIgnoreCase).Take(ProfileBook.MaxProfiles).ToList(),
                    nameof(TargetOptions) => new Dictionary<string, TargetOptions>(
                        Merge(TargetOptions, file.TargetOptions, Before<Dictionary<string, TargetOptions>>(p.Name), x => x.Key, TargetKey.Comparer), TargetKey.Comparer),
                    _ => p.GetValue(this),
                });
        }

        // Entry by entry: one that this window added or changed is as it has it; one it did not touch is as the file has it (gone, if it was
        // taken out of the file); one added to the file is kept, unless this window knew it and took it out.
        private static List<T> Merge<T>(IEnumerable<T> mine, IEnumerable<T> file, IEnumerable<T> before, Func<T, string> key, IEqualityComparer<string> comparer)
        {
            var inFile = file.ToDictionary(key, comparer);
            var old = before.ToDictionary(key, comparer);
            var merged = new List<T>();
            foreach (var m in mine)
            {
                if (!old.TryGetValue(key(m), out var o) || JsonSerializer.Serialize(o) != JsonSerializer.Serialize(m)) merged.Add(m);
                else if (inFile.TryGetValue(key(m), out var f)) merged.Add(f);
            }

            var here = mine.Select(key).ToHashSet(comparer);
            merged.AddRange(file.Where(f => !here.Contains(key(f)) && !old.ContainsKey(key(f))));
            return merged;
        }

        // The settings on the disk; null when there is no file, or (unreadable) when what is there cannot be read as settings.
        private static Settings? ReadFile(string full, out bool unreadable)
        {
            unreadable = false;
            try
            {
                var file = JsonSerializer.Deserialize<Settings>(File.ReadAllText(full), ReadOptions);
                file?.Normalize();
                unreadable = file is null;
                return file;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
            {
                unreadable = true;
                return null;
            }
        }

        // The copy the last save made of a file that was changed meanwhile and can no longer be read, for the window to say; null when it made none.
        [JsonIgnore]
        public string? KeptCopy { get; private set; }

        private static Turn? TakeTurn(string full)
        {
            try
            {
                string name = "PingTool.Settings." + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(full.ToLowerInvariant())), 0, 8);
                var mutex = new Mutex(false, name);
                try { if (!mutex.WaitOne(TimeSpan.FromSeconds(3))) { mutex.Dispose(); return null; } }
                catch (AbandonedMutexException) { /* the other window died holding it: ours now */ }
                return new Turn(mutex);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException or PlatformNotSupportedException)
            {
                return null;   // no mutex to be had: save as before rather than not at all
            }
        }

        private sealed class Turn(Mutex mutex) : IDisposable
        {
            public void Dispose()
            {
                try { mutex.ReleaseMutex(); } catch (ApplicationException) { }
                mutex.Dispose();
            }
        }

        private void SaveCore(string path)
        {
            // A bare name like "settings.json" has directory "" (not null), which
            // CreateDirectory refuses: resolve against the current folder first.
            string full = AtomicFile.RealPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);   // null only for a root, which is no file path

            // The load failed on a file that is there: what we would write is the defaults. A copy first, and without it no save at all
            // (the user's hosts and profiles stay in the original, whatever happens to this run).
            // No File.Exists as the condition: it answers false when the permissions forbid even the check, for a file that is there.
            // The copy is tried, and only a "not found" says there is nothing to keep.
            bool copied = mustKeepCopy;
            if (mustKeepCopy) CopyAside(full);

            mustKeepCopy = false;   // the original is safe now (or there was none): later saves are ordinary ones

            // The file as it is now, with what this window changed put into it. One that cannot be read (a typing mistake made while PingTool
            // runs) is replaced, but not before a copy of it is made; without that copy, no save.
            KeptCopy = null;
            var file = ReadFile(full, out bool unreadable);
            if (unreadable && !copied) KeptCopy = CopyAside(full);
            if (file is not null) PutInto(file);

            // A crash leaves its temp file behind (each save has a name of its own, see AtomicFile): old ones are swept here.
            foreach (string old in Directory.EnumerateFiles(Path.GetDirectoryName(full)!, Path.GetFileName(full) + ".*.tmp"))
            {
                try { if (File.GetLastWriteTimeUtc(old) < DateTime.UtcNow.AddHours(-1)) File.Delete(old); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }

            AtomicFile.WriteAllText(full, JsonSerializer.Serialize(file ?? this, WriteOptions));
            known = Snapshot();
        }

        // Most recent first, no duplicates (case-insensitive), capped.
        public void AddRecent(string address)
        {
            address = address.Trim();
            if (address.Length == 0) return;
            Recent.RemoveAll(a => TargetKey.Same(a, address));
            Recent.Insert(0, address);
            if (Recent.Count > MaxRecent) Recent.RemoveRange(MaxRecent, Recent.Count - MaxRecent);
        }
    }
}
