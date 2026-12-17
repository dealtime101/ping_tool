using System.ComponentModel;

namespace PingTool
{
    // What Process.Start can throw for a file the shell is asked to open (FileOpener): no program for it or none allowed (Win32Exception), a
    // file that went meanwhile (FileNotFoundException), a refused permission or a folder that is not there (UnauthorizedAccess, IO), a path the
    // system does not take (Argument, NotSupported). All of them end as the box that says where the file is saved. A bug (a null reference, a
    // null path, an object already disposed) or a lack of memory is not one of them: it is not hidden behind that box. The null path and the
    // disposed object are left out by name: their types derive from two that are in the list (Argument, InvalidOperation).
    internal static class OpenFailure
    {
        public static bool Is(Exception ex) =>
            ex is not (ArgumentNullException or ObjectDisposedException)
            && ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;
    }
}
