using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Gdterm.Core;
using Gdterm.Connections;
using Gdterm.KeePass;
using Gdterm.Security;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Gdterm.Tests")]

namespace Gdterm.ApplicationServices
{
    /// <summary>One password-change transaction shared by both desktop hosts.</summary>
    public sealed class MasterPasswordChange
    {
        private readonly string root;
        private readonly ISecurityManager security;
        private readonly IKeePassService vault;
        private int busy;
        internal Action<string> Checkpoint { get; set; }

        public MasterPasswordChange(string root, ISecurityManager security, IKeePassService vault)
        {
            this.root = root ?? throw new ArgumentNullException(nameof(root));
            this.security = security ?? throw new ArgumentNullException(nameof(security));
            this.vault = vault ?? throw new ArgumentNullException(nameof(vault));
        }
        public static void RecoverInterrupted(string root) => MasterPasswordFileTransaction.Recover(root);
        public async Task ChangeAsync(string oldPassword, string newPassword)
        {
            if (Interlocked.Exchange(ref busy, 1) != 0) throw new InvalidOperationException("A password change is already in progress.");
            try
            {
                await Task.Run(() => security.ChangeMasterPassword(oldPassword, newPassword, config => {
                    RequireUnlocked();
                    if (oldPassword == newPassword) throw new ArgumentException(L10n.T("新密码不能与当前密码相同"));
                    if (!File.Exists(Path.Combine(root, "gdterm.kdbx"))) throw new FileNotFoundException(L10n.T("密码库重加密失败：旧密码不正确或文件损坏"));
                    using (var transaction = new MasterPasswordFileTransaction(root))
                    {
                        bool changedVault = false;
                        try
                        {
                            var updates = new Dictionary<string, string>();
                            foreach (string path in new[] { "connections.json", "otp-entries.json", "config/ai-models.json" })
                            {
                                string text = transaction.OriginalText(path);
                                if (text == null) continue;
                                string changed = JsonText.TransformStringProperties(text, (key, value) => Rekey(path, key, value, oldPassword, newPassword));
                                if (changed != text) updates[path] = changed;
                            }
                            RequireUnlocked();
                            if (!vault.ChangeMasterPasswordAsync(oldPassword, newPassword).GetAwaiter().GetResult())
                                throw new InvalidOperationException(L10n.T("密码库重加密失败：旧密码不正确或文件损坏"));
                            changedVault = true;
                            Checkpoint?.Invoke("vault"); RequireUnlocked();
                            foreach (var update in updates) transaction.WriteText(update.Key, update.Value);
                            Checkpoint?.Invoke("secrets"); RequireUnlocked();
                            MasterPasswordStore.Save(root, config);
                            File.Delete(Path.Combine(root, "master-password.json"));
                            Checkpoint?.Invoke("config"); RequireUnlocked();
                            transaction.Commit();
                        }
                        catch
                        {
                            if (changedVault) vault.Lock();
                            transaction.Rollback();
                            if (changedVault && !security.IsLocked)
                                if (!vault.UnlockAsync(oldPassword).GetAwaiter().GetResult())
                                    throw new InvalidOperationException("The password change was rolled back but the vault could not be reopened.");
                            throw;
                        }
                        finally { if (security.IsLocked) vault.Lock(); }
                        Checkpoint?.Invoke("committed");
                    }
                })).ConfigureAwait(false);
            }
            finally { oldPassword = newPassword = null; Volatile.Write(ref busy, 0); }
        }
        private void RequireUnlocked()
        {
            if (security.IsLocked || !vault.IsUnlocked) throw new InvalidOperationException(L10n.T("应用已锁定，请先解锁"));
        }
        private static string Rekey(string path, string key, string value, string oldPassword, string newPassword)
        {
            if (path == "connections.json" && key.Equals("password", StringComparison.OrdinalIgnoreCase) &&
                value.StartsWith(ProxyPasswordProtection.Prefix, StringComparison.Ordinal))
                return ProxyPasswordProtection.Protect(ProxyPasswordProtection.Unprotect(value, oldPassword), newPassword);
            if (path == "connections.json" && (key.Equals("host", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("username", StringComparison.OrdinalIgnoreCase) || key.Equals("password", StringComparison.OrdinalIgnoreCase)) &&
                value.StartsWith("gdh2:", StringComparison.Ordinal))
                return "gdh2:" + PasswordCipher.Encrypt(PasswordCipher.Decrypt(value.Substring(5), oldPassword, false), newPassword, false);
            if (path == "otp-entries.json" && key.Equals("secret", StringComparison.OrdinalIgnoreCase) && value.StartsWith("gdo1:", StringComparison.Ordinal))
                return "gdo1:" + PasswordCipher.Encrypt(PasswordCipher.Decrypt(value.Substring(5), oldPassword, false), newPassword, false);
            if (path == "config/ai-models.json" && key.Equals("ApiKey", StringComparison.OrdinalIgnoreCase))
            {
                if (value.StartsWith("gdk3:", StringComparison.Ordinal))
                    return "gdk3:" + PasswordCipher.Encrypt(PasswordCipher.Decrypt(value.Substring(5), oldPassword), newPassword);
                if (value.StartsWith("gdk2:", StringComparison.Ordinal))
                    return "gdk3:" + PasswordCipher.Encrypt(PasswordCipher.Decrypt(value.Substring(5), oldPassword, false), newPassword);
            }
            return value;
        }
    }
}
