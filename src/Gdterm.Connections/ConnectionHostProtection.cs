using System;
namespace Gdterm.Connections
{
    /// <summary>Classic-compatible host obfuscation and legacy AES decoding. Passwords stay in KeePass.</summary>
    public static class ConnectionHostProtection
    {
        private const string HostSecretKey = "gdterm-conn-host-key-v1";

        public static string Protect(string plain)
        {
            // 试运行：固定密钥 XOR 混淆主机/用户名，启动未解锁也可读写。
            // 真机密仍只在 kdbx；此举防 connections.json 裸奔主机，非强加密。
            if (string.IsNullOrEmpty(plain)) return plain;
            if (plain.StartsWith("gdh1:") || plain.StartsWith("gdh2:")) return plain;
            try { return "gdh1:" + XorB64(plain, HostSecretKey); }
            catch { return plain; }
        }

        public static string Unprotect(string stored, string master = null)
        {
            if (string.IsNullOrEmpty(stored)) return stored;
            try
            {
                if (stored.StartsWith("gdh1:"))
                    return XorB64Decode(stored.Substring(5), HostSecretKey);
                if (stored.StartsWith("gdh2:"))
                {
                    // 兼容曾写入的主密码 AES：解锁后可读
                    if (!string.IsNullOrEmpty(master))
                        return DecryptLegacy(stored.Substring(5), master);
                    return stored;
                }
                return stored; // 旧明文兼容
            }
            catch { return stored; }
        }

        private static string XorB64(string plain, string key)
        {
            var data = System.Text.Encoding.UTF8.GetBytes(plain ?? "");
            var k = System.Text.Encoding.UTF8.GetBytes(key ?? "");
            for (int i = 0; i < data.Length; i++) data[i] ^= k[i % k.Length];
            return Convert.ToBase64String(data);
        }

        private static string XorB64Decode(string b64, string key)
        {
            var data = Convert.FromBase64String(b64);
            var k = System.Text.Encoding.UTF8.GetBytes(key ?? "");
            for (int i = 0; i < data.Length; i++) data[i] ^= k[i % k.Length];
            return System.Text.Encoding.UTF8.GetString(data);
        }

        public static string DecryptLegacy(string payload, string master)
        {
            var all = Convert.FromBase64String(payload);
            if (all.Length < 33) return payload;
            var salt = new byte[16];
            var iv = new byte[16];
            Buffer.BlockCopy(all, 0, salt, 0, 16);
            Buffer.BlockCopy(all, 16, iv, 0, 16);
            var cipher = new byte[all.Length - 32];
            Buffer.BlockCopy(all, 32, cipher, 0, cipher.Length);
            byte[] key;
            using (var derive = new System.Security.Cryptography.Rfc2898DeriveBytes(master, salt, 10000))
                key = derive.GetBytes(32);
            using (var aes = System.Security.Cryptography.Aes.Create())
            {
                aes.KeySize = 256;
                aes.Mode = System.Security.Cryptography.CipherMode.CBC;
                aes.Padding = System.Security.Cryptography.PaddingMode.PKCS7;
                aes.Key = key;
                aes.IV = iv;
                using (var dec = aes.CreateDecryptor())
                {
                    var bytes = dec.TransformFinalBlock(cipher, 0, cipher.Length);
                    return System.Text.Encoding.UTF8.GetString(bytes);
                }
            }
        }

    }
}
