using System;
using System.Security.Cryptography;
using Gdterm.Core;

namespace Gdterm.Connections
{
    /// <summary>Proxy credentials use authenticated encryption; host metadata remains separate.</summary>
    public static class ProxyPasswordProtection
    {
        public const string Prefix = "gdp1:";

        public static string Protect(string value, string master)
        {
            if (string.IsNullOrEmpty(value)) return value;
            if (value.StartsWith(Prefix, StringComparison.Ordinal))
            {
                // Locked stores may preserve an existing encrypted value exactly.
                if (!string.IsNullOrEmpty(master)) Unprotect(value, master);
                return value;
            }
            if (string.IsNullOrEmpty(master)) throw new InvalidOperationException(L10n.T("应用已锁定，请先解锁"));
            return Prefix + PasswordCipher.Encrypt(Unprotect(value, master), master);
        }

        public static string Unprotect(string stored, string master)
        {
            if (string.IsNullOrEmpty(stored)) return stored;
            if (stored.StartsWith(Prefix, StringComparison.Ordinal))
                return string.IsNullOrEmpty(master) ? stored : PasswordCipher.Decrypt(stored.Substring(Prefix.Length), master);
            if (stored.StartsWith("gdh2:", StringComparison.Ordinal))
            {
                if (string.IsNullOrEmpty(master)) return stored;
                return ConnectionHostProtection.DecryptLegacy(stored.Substring(5), master);
            }
            if (stored.StartsWith("gdh1:", StringComparison.Ordinal))
            {
                string plain = ConnectionHostProtection.Unprotect(stored);
                if (plain == stored) throw new CryptographicException("Invalid legacy proxy secret.");
                return plain;
            }
            return stored;
        }
    }
}
