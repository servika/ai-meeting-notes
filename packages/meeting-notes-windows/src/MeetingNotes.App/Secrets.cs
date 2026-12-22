using System.Security.Cryptography;
using System.Text;
using MeetingNotes.Core;

namespace MeetingNotes.App;

/// <summary>Encrypts settings secrets with Windows DPAPI: only this Windows user can read them back.</summary>
internal static class Secrets
{
    public static string Protect(string secret) => secret.Length == 0 ? ""
        : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(secret), null, DataProtectionScope.CurrentUser));

    /// <summary>"" when it can't be decrypted, e.g. settings copied from another PC.</summary>
    public static string Unprotect(string stored)
    {
        if (stored.Length == 0) return "";
        try
        {
            return Encoding.UTF8.GetString(
                ProtectedData.Unprotect(Convert.FromBase64String(stored), null, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            DiagnosticLog.Exception("settings: API key", ex);
            return "";
        }
    }
}
