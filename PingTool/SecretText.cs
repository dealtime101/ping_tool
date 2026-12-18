using System.Security.Cryptography;
using System.Text;

namespace PingTool
{
    // A secret as it is written in settings.json: "dpapi:" and the text encrypted by Windows for the current user (DPAPI). Another user, or
    // the same file in a backup or a synchronised folder read on another PC, cannot turn it back. A text without the prefix is taken as it
    // is, so an address can still be typed in the file by hand: the next save encrypts it.
    internal static class SecretText
    {
        private const string Prefix = "dpapi:";

        // When Windows cannot encrypt (no user key to be had), the text is kept as it is: an alert that still goes out is worth more than
        // an address lost on a save. But it is not silent: the first failure goes to the crash log, and the window says it (see TellUnencrypted).
        public static string Protect(string plain)
        {
            try
            {
                return Prefix + Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), null, DataProtectionScope.CurrentUser));
            }
            catch (Exception ex) when (ex is CryptographicException or PlatformNotSupportedException)
            {
                if (Interlocked.CompareExchange(ref unencrypted, 1, 0) == 0)
                    CrashLog.TryAppend(CrashLog.DefaultPath, CrashLog.Entry(ex, DateTimeOffset.Now, AppVersion.Display, fatal: false));
                return plain;
            }
        }

        // 0 = every secret was encrypted, 1 = one was written in clear and nobody was told yet, 2 = told.
        private static int unencrypted;

        // True once, the first time it is asked after a secret was written in clear: the caller tells the person.
        public static bool TellUnencrypted() => Interlocked.CompareExchange(ref unencrypted, 2, 1) == 1;

        // False when the text is encrypted and this user, on this PC, cannot read it (or it was damaged).
        public static bool TryReveal(string stored, out string plain)
        {
            plain = stored;
            if (!stored.StartsWith(Prefix, StringComparison.Ordinal)) return true;
            try
            {
                plain = Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(stored[Prefix.Length..]), null, DataProtectionScope.CurrentUser));
                return true;
            }
            catch (Exception ex) when (ex is CryptographicException or FormatException or PlatformNotSupportedException)
            {
                return false;
            }
        }
    }
}
