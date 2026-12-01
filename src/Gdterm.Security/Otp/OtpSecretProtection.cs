using System;
using Gdterm.Core;

namespace Gdterm.Security.Otp
{
    public static class OtpSecretProtection
    {
        public const string Prefix = "gdo2:";
        public static bool IsProtected(string value) => value != null &&
            (value.StartsWith(Prefix, StringComparison.Ordinal) || value.StartsWith("gdo1:", StringComparison.Ordinal));

        public static string Protect(string value, string master)
        {
            if (string.IsNullOrEmpty(value)) return value;
            if (IsProtected(value))
            {
                if (string.IsNullOrEmpty(master)) return value;
                value = Unprotect(value, master);
            }
            if (string.IsNullOrEmpty(master)) throw new InvalidOperationException(L10n.T("应用已锁定，请先解锁"));
            return Prefix + PasswordCipher.Encrypt(value, master);
        }
        public static string Unprotect(string value, string master)
        {
            if (!IsProtected(value) || string.IsNullOrEmpty(master)) return value;
            return PasswordCipher.Decrypt(value.Substring(5), master, value.StartsWith(Prefix, StringComparison.Ordinal));
        }
    }
}
