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
        // an address lost on a save.
        public static string Protect(string plain)
        {
            try
            {
                return Prefix + Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), null, DataProtectionScope.CurrentUser));
            }
            catch (Exception ex) when (ex is CryptographicException or PlatformNotSupportedException)
            {
                System.Diagnostics.Debug.WriteLine($"Secret not encrypted: {ex.GetType().Name}");
                return plain;
            }
        }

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
