using System.Text;

namespace PingTool
{
    // A file written whole or not at all. File.WriteAllText empties the file that is there BEFORE it writes the new content: a full disk, a
    // share that goes away or a crash in between leaves an empty or half written file, and the last good one is lost. Here the content goes
    // to a file of its own name in the SAME folder (so that the final move is a rename, not a copy), is flushed to the disk, and only then
    // replaces the target; whatever fails before that leaves the target as it was, and the temporary file is removed.
    internal static class AtomicFile
    {
        // move is Replace below, a parameter so that a failure of the last step can be replayed in a test.
        public static void Write(string path, Action<Stream> write, Action<string, string>? move = null)
        {
            move ??= Replace;
            string full = RealPath(path);
            string temp = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
            bool existed = File.Exists(full);
            if (existed) RemoveLeftovers(full);
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    write(stream);
                    stream.Flush(true);   // the bytes are on the disk before the name points at them
                }

                move(temp, full);
            }
            catch
            {
                // A replacement that failed half way can have removed the old file already (rare, but Windows documents it): the temporary
                // file is then the only copy there is, and it stays.
                if (!existed || File.Exists(full))
                    try { File.Delete(temp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                throw;
            }
        }

        // How old a temporary file of this target must be to be taken for one a crash left: a write in progress (another window) is younger.
        internal static readonly TimeSpan LeftoverAge = TimeSpan.FromMinutes(10);

        // The temporary files of this target that a process killed or a PC cut before the rename left behind (each write has its own name,
        // so no later write would meet them): removed, as far as possible. Only when the target is there: without it, such a file may be the
        // only copy left by a replacement that failed half way (see the catch above).
        private static void RemoveLeftovers(string full)
        {
            try
            {
                string name = Path.GetFileName(full);
                foreach (string file in Directory.EnumerateFiles(Path.GetDirectoryName(full)!, name + ".*.tmp"))
                {
                    string leaf = Path.GetFileName(file);
                    if (!leaf.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;   // Windows matches "*.tmp" with ".tmpx" too
                    string middle = leaf[(name.Length + 1)..^4];
                    if (middle.Length == 32 && middle.All(Uri.IsHexDigit) && DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > LeftoverAge)
                        try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        // UTF-8 without a byte order mark, like the files written before.
        public static void WriteAllText(string path, string text, Action<string, string>? move = null) =>
            Write(path, stream =>
            {
                var bytes = new UTF8Encoding(false).GetBytes(text);
                stream.Write(bytes, 0, bytes.Length);
            }, move);

        // The file that a path leads to: the target of a symbolic link (a settings file kept in a synchronised folder, for one), so that
        // the file it points at is the one written, and the link stays a link. Any other path is itself.
        public static string RealPath(string path)
        {
            string full = Path.GetFullPath(path);
            return new FileInfo(full).LinkTarget is null ? full : File.ResolveLinkTarget(full, returnFinalTarget: true)?.FullName ?? full;
        }

        // A file that is there is replaced by its content only: File.Replace leaves it the permissions and the attributes it had, where a
        // move gives it those of the temporary file. A drive that cannot do that (some shares) gets the move: the content comes first.
        private static void Replace(string temp, string full)
        {
            if (File.Exists(full))
            {
                try
                {
                    File.Replace(temp, full, null, ignoreMetadataErrors: true);
                    return;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException && File.Exists(temp)) { }
            }

            File.Move(temp, full, overwrite: true);
        }
    }
}
