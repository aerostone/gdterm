using System;
using System.Security.Cryptography;
using System.Text;

namespace Gdterm.Core
{
    /// <summary>Portable codecs for existing gdk3 and legacy gdk2/gdo1/gdh2 payloads.</summary>
    public static class PasswordCipher
    {
        public static string Encrypt(string plain, string password, bool authenticated = true)
        {
            if (string.IsNullOrEmpty(password)) throw new ArgumentException(nameof(password));
            var salt = new byte[16];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(salt);
            byte[] key = Derive(password, salt, authenticated);
            try
            {
                using (var aes = Aes.Create())
                {
                    aes.Key = key; aes.Mode = CipherMode.CBC; aes.Padding = PaddingMode.PKCS7; aes.GenerateIV();
                    byte[] input = Encoding.UTF8.GetBytes(plain);
                    byte[] cipher;
                    try { using (var encryptor = aes.CreateEncryptor()) cipher = encryptor.TransformFinalBlock(input, 0, input.Length); }
                    finally { Array.Clear(input, 0, input.Length); }
                    var payload = new byte[32 + cipher.Length + (authenticated ? 32 : 0)];
                    Buffer.BlockCopy(salt, 0, payload, 0, 16); Buffer.BlockCopy(aes.IV, 0, payload, 16, 16);
                    Buffer.BlockCopy(cipher, 0, payload, 32, cipher.Length);
                    if (authenticated)
                        using (var hmac = new HMACSHA256(key))
                            Buffer.BlockCopy(hmac.ComputeHash(payload, 0, 32 + cipher.Length), 0, payload, 32 + cipher.Length, 32);
                    return Convert.ToBase64String(payload);
                }
            }
            finally { Array.Clear(key, 0, key.Length); }
        }

        public static string Decrypt(string encoded, string password, bool authenticated = true)
        {
            if (string.IsNullOrEmpty(password)) throw new ArgumentException(nameof(password));
            var payload = Convert.FromBase64String(encoded);
            int macSize = authenticated ? 32 : 0, cipherSize = payload.Length - 32 - macSize;
            if (cipherSize < 16 || cipherSize % 16 != 0) throw new CryptographicException("Invalid secret payload.");
            var salt = new byte[16]; var iv = new byte[16];
            Buffer.BlockCopy(payload, 0, salt, 0, 16); Buffer.BlockCopy(payload, 16, iv, 0, 16);
            byte[] key = Derive(password, salt, authenticated);
            try
            {
                if (authenticated)
                {
                    byte[] expected;
                    using (var hmac = new HMACSHA256(key)) expected = hmac.ComputeHash(payload, 0, payload.Length - 32);
                    int difference = 0;
                    for (int i = 0; i < expected.Length; i++) difference |= expected[i] ^ payload[payload.Length - 32 + i];
                    if (difference != 0) throw new CryptographicException(L10n.T("HMAC 校验失败（密文被篡改或主密码错误）"));
                }
                using (var aes = Aes.Create())
                {
                    aes.Key = key; aes.IV = iv; aes.Mode = CipherMode.CBC; aes.Padding = PaddingMode.PKCS7;
                    byte[] plain;
                    using (var decryptor = aes.CreateDecryptor()) plain = decryptor.TransformFinalBlock(payload, 32, cipherSize);
                    try { return new UTF8Encoding(false, true).GetString(plain); }
                    finally { Array.Clear(plain, 0, plain.Length); }
                }
            }
            finally { Array.Clear(key, 0, key.Length); }
        }

        private static byte[] Derive(string password, byte[] salt, bool authenticated)
        {
            // Preserve the existing PBKDF2-HMAC-SHA1 formats for portable data.
            using (var derive = new Rfc2898DeriveBytes(password, salt, authenticated ? 100000 : 10000))
                return derive.GetBytes(32);
        }
    }
}
