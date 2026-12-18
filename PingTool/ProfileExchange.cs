using System.Text.Json;

namespace PingTool
{
    // Sharing profiles as a file: "Export profiles" writes every saved profile, "Import profiles" reads
    // one back (yours from another PC, or a colleague's). The file is untrusted input: it is parsed
    // strictly, every number is pulled into range, targets that the address box would refuse are
    // dropped, and nothing replaces a profile of yours without the user being told which ones.
    internal static class ProfileExchange
    {
        public const string FormatName = "pingtool-profiles";
        public const int FormatVersion = 1;
        public const int MaxFileBytes = 1_000_000;
        public const int MaxHostsPerProfile = 100;

        // Relaxed: the file is opened by hand, so "Réseau été" is written as it reads, not as é. It is a JSON file, never put in a web page.
        private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        // A file edited by hand may say "name" or "hosts": the case of a key is not worth a refusal.
        private static readonly JsonSerializerOptions ReadOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            // A profile is read again from its text in the file, with its commas and comments: the same tolerance as for the document.
            AllowTrailingCommas = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            // "hosts" twice in a profile (any case): the last list would replace the first without a word. That profile is left out, and said.
            AllowDuplicateProperties = false,
            Converters = { new LenientInt() },
        };

        // A number in a file written by hand: "5" between quotes is 5; a number with decimals loses them (CUT toward zero, not rounded:
        // 1000.9 is 1000, -1.5 is -1); and 1e12 does not fit an int: it goes to the nearest int that fits (the largest or the smallest)
        // and ProfileBook.Sanitize brings it into the range of its setting (the promise of the comment above), instead of the JSON
        // reader refusing the whole file. Anything that is not a number at all still fails, for that profile only.
        private sealed class LenientInt : System.Text.Json.Serialization.JsonConverter<int>
        {
            public override int Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            {
                double value;
                if (reader.TokenType == JsonTokenType.Number) value = reader.GetDouble();
                else if (reader.TokenType == JsonTokenType.String
                         && double.TryParse(reader.GetString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value)) { }
                else throw new JsonException($"The JSON value could not be converted to a number.");
                if (double.IsNaN(value)) throw new JsonException("The JSON value is not a number.");
                return (int)Math.Clamp(Math.Truncate(value), int.MinValue, int.MaxValue);
            }

            public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options) => writer.WriteNumberValue(value);
        }

        private sealed class Document
        {
            public string Format { get; set; } = FormatName;
            public int Version { get; set; } = FormatVersion;
            public List<Profile> Profiles { get; set; } = new();
        }

        // What was usable in a file, and what was left out (to say so rather than lose it silently).
        // Problem: why the first profile that could not be read was not, and where it is in the file.
        internal sealed record Imported(List<Profile> Profiles, int ProfilesDropped, int TargetsDropped, string? Problem = null);

        public static string Export(IEnumerable<Profile> profiles) =>
            JsonSerializer.Serialize(new Document { Profiles = profiles.ToList() }, WriteOptions);

        // The column, counted from 0 in characters (UTF-16 units, as the editors of text count), of a place the JSON reader gives as a line
        // (from 0, the lines ending at "\n" as the reader counts them) and a position in bytes of the UTF-8 line. A position past the end
        // of the line, or a line the text does not have, gives the bytes as they are.
        internal static long ColumnOf(string text, long line, long bytePosition)
        {
            int start = 0;
            for (long i = 0; i < line; i++)
            {
                int newline = text.IndexOf('\n', start);
                if (newline < 0) return bytePosition;
                start = newline + 1;
            }

            int end = text.IndexOf('\n', start);
            var bytes = System.Text.Encoding.UTF8.GetBytes(end < 0 ? text[start..] : text[start..end]);
            return System.Text.Encoding.UTF8.GetCharCount(bytes, 0, (int)Math.Clamp(bytePosition, 0, bytes.Length));
        }

        // A file made by Export, or just a JSON list of profiles.
        public static bool TryParse(string json, out Imported imported, out string error)
        {
            imported = new Imported(new List<Profile>(), 0, 0);
            error = "";

            // Bytes, as the name says: a character takes up to 4. (MainForm already refuses a bigger FILE before reading it; this
            // protects every other way to hand a string in.) Length first: it is free, and a string longer than the limit in
            // characters is longer in bytes.
            if (json.Length > MaxFileBytes || System.Text.Encoding.UTF8.GetByteCount(json) > MaxFileBytes)
            {
                error = Loc.T("px.large");
                return false;
            }

            List<Profile?>? raw;
            string where = "$";   // where the list sits in the file, for an error found inside it
            string? firstProblem = null;
            try
            {
                // A file edited by hand: a comma after the last item and // or /* */ comments are what a person leaves in, and not worth
                // refusing the whole file for (the same tolerance as for the case of the keys and the numbers between quotes).
                using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                var root = doc.RootElement;
                JsonElement list;

                if (root.ValueKind == JsonValueKind.Array)
                {
                    list = root;
                }
                else if (root.ValueKind == JsonValueKind.Object)
                {
                    // A key that stands twice (the same name, any case): which one counts is not known. The first was taken and the rest left
                    // unread without a word, so a list pasted twice into a file kept only the first one, and a second "version" could not
                    // stop a file that the first one let in. Refused, naming the key.
                    foreach (string key in new[] { "Format", "Version", "Profiles" })
                    {
                        if (CountOf(root, key) > 1)
                        {
                            error = Loc.T("px.twice", key.ToLowerInvariant());
                            return false;
                        }
                    }

                    // Absent is fine (a list written by hand); PRESENT, it must be what we write: a number, null or another name there
                    // means a file from somewhere else.
                    if (Find(root, "Format") is { } f && !(f.ValueKind == JsonValueKind.String && f.GetString() == FormatName))
                    {
                        error = Loc.T("px.notformat");
                        return false;
                    }

                    if (Find(root, "Version") is { } v)
                    {
                        if (!TryReadVersion(v, out int version))
                        {
                            error = Loc.T("px.version.bad");
                            return false;
                        }

                        if (version > FormatVersion)
                        {
                            error = Loc.T("px.version.new");
                            return false;
                        }
                    }

                    if (Find(root, "Profiles") is not { ValueKind: JsonValueKind.Array } p)
                    {
                        error = Loc.T("px.nolist");
                        return false;
                    }

                    list = p;
                    where = "$.Profiles";
                }
                else
                {
                    error = Loc.T("px.nolist");
                    return false;
                }

                // One profile at a time: a profile that cannot be read is dropped (and counted), the others are kept. Each element is
                // read as itself, not as a copy of its text, so an error names a place in the FILE (its path), not in a copy.
                raw = new List<Profile?>();
                int index = 0;
                foreach (var element in list.EnumerateArray())
                {
                    try
                    {
                        raw.Add(element.Deserialize<Profile?>(ReadOptions));
                    }
                    catch (JsonException ex)
                    {
                        raw.Add(null);
                        string at = where + "[" + index.ToString(System.Globalization.CultureInfo.InvariantCulture) + "]" + (ex.Path is { Length: > 1 } path ? path[1..] : "");
                        // In our own words, like the error of the file itself below: the text of the exception is the library's, written for a
                        // developer (type names, "could not be converted to System.Int32"), in the language of the runtime. The place says
                        // where to look.
                        firstProblem ??= Loc.T("px.badprofile", at);
                    }

                    index++;
                }
            }
            catch (JsonException ex)
            {
                // The file itself is not JSON: here the line and position are those of the file. Said in our own words (the text of the
                // exception is the library's, for a developer, and in the language of the runtime), with the place counted from 1 as an
                // editor shows it (the library counts from 0, and the position in BYTES of the UTF-8 text: turned into a column of
                // characters from the line itself, so that an accent, an emoji or an ideogram before the fault does not shift it).
                error = ex.LineNumber is long line && ex.BytePositionInLine is long position
                    ? Loc.T("px.json.at", (line + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), (ColumnOf(json, line, position) + 1).ToString(System.Globalization.CultureInfo.InvariantCulture))
                    : Loc.T("px.json");
                return false;
            }
            catch (InvalidOperationException)
            {
                // A string that parses but cannot be a .NET string ("\ud800", half of a pair alone) throws at GetString or at the name of a
                // key: the file is refused like one that is not JSON, not thrown at the caller.
                error = Loc.T("px.json");
                return false;
            }

            int targetsDropped = 0;
            var usable = new List<Profile?>();
            foreach (var profile in raw ?? new List<Profile?>())
            {
                if (profile is null) { usable.Add(null); continue; }

                var hosts = new List<string>();
                foreach (string? host in profile.Hosts ?? new List<string>())
                {
                    string text = (host ?? "").Trim();
                    bool fine = ProbeTarget.TryParse(text, out _, out _)
                        && !hosts.Contains(text, TargetKey.Comparer)
                        && hosts.Count < MaxHostsPerProfile;
                    if (fine) hosts.Add(text); else targetsDropped++;
                }

                profile.Hosts = hosts;
                usable.Add(hosts.Count > 0 ? profile : null);   // a profile with nothing to monitor is no profile
            }

            // Names, numbers in range, duplicates and the 20-profile limit are ProfileBook's job.
            var clean = ProfileBook.Sanitize(usable);
            imported = new Imported(clean, (raw?.Count ?? 0) - clean.Count, targetsDropped, firstProblem);
            if (clean.Count == 0)
            {
                error = firstProblem ?? Loc.T("px.none");
                return false;
            }

            return true;
        }

        // The profiles of the book that importing would replace (same name, any case).
        public static List<string> Replaced(IEnumerable<Profile> book, IEnumerable<Profile> incoming) =>
            incoming.Where(i => ProfileBook.Find(book, i.Name) is not null).Select(i => i.Name).ToList();

        // Puts the imported profiles in the book, within its limit. Returns how many did not fit.
        public static int Merge(List<Profile> book, IEnumerable<Profile> incoming)
        {
            int notFitting = 0;
            foreach (var profile in incoming)
                if (!ProfileBook.Upsert(book, profile)) notFitting++;
            return notFitting;
        }

        // The version of a file made by hand is read as leniently as every other number of a profile (see LenientInt): 1, 1.0, "1" and
        // "1.0" are version 1; a decimal part is cut. Anything that is not a number, or that is under 1, is not a version.
        internal static bool TryReadVersion(JsonElement v, out int version)
        {
            version = 0;
            double value;
            if (v.ValueKind == JsonValueKind.Number) value = v.GetDouble();
            else if (v.ValueKind == JsonValueKind.String
                     && double.TryParse(v.GetString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value)) { }
            else return false;
            if (double.IsNaN(value)) return false;
            version = (int)Math.Clamp(Math.Truncate(value), int.MinValue, int.MaxValue);
            return version >= 1;
        }

        private static int CountOf(JsonElement obj, string name) =>
            obj.EnumerateObject().Count(property => string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase));

        private static JsonElement? Find(JsonElement obj, string name)
        {
            foreach (var property in obj.EnumerateObject())
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) return property.Value;
            return null;
        }
    }
}
