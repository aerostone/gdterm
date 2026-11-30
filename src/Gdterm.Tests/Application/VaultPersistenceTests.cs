using System;
using System.IO;
using System.Linq;
using System.Text;
using Gdterm.KeePass;
using Gdterm.KeePass.Models;

namespace Gdterm.Tests.ApplicationServices
{
    public static class VaultPersistenceTests
    {
        public static void Run()
        {
            var root = Path.Combine(Path.GetTempPath(), "gdterm-vault-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var path = Path.Combine(root, "vault.kdbx");
                const string password = "VaultTest!43859", replacement = "ChangedVault!67839";
                using (var vault = new KeePassService(path))
                {
                    Assert.True(vault.EnsureDatabaseAsync(password).GetAwaiter().GetResult(), "create real portable vault");
                    Assert.True(File.Exists(path), "successful creation persists database");
                    byte[] key = Encoding.UTF8.GetBytes("private attachment with Chinese 中文");
                    var entry = vault.CreateEntry(new KeePassEntry { Title = "server", Username = "user", Password = "secret-value",
                        GroupPath = "team/production", SshPrivateKeyData = key, SshPrivateKeyPassphrase = "key-passphrase" });
                    File.Move(path, path + ".backup"); Directory.CreateDirectory(path);
                    try
                    {
                        try { vault.CreateEntry(new KeePassEntry { Title = "unsaved" }); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                        Assert.Equal(1, vault.ListEntries().Count, "failed creation does not leave a phantom credential");
                        try { vault.UpdateEntry(new KeePassEntry { Id = entry.Id, Title = "unsaved edit" }); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                        Assert.Equal("server", vault.GetEntry(entry.Id).Title, "failed edit restores previous credential");
                        try { vault.DeleteEntry(entry.Id); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                        Assert.True(vault.GetEntry(entry.Id) != null, "failed delete keeps the credential available");
                    }
                    finally { Directory.Delete(path); File.Move(path + ".backup", path); }
                    vault.Lock();
                    byte[] before = File.ReadAllBytes(path);
                    Assert.True(!vault.UnlockAsync("wrong").GetAwaiter().GetResult() && !vault.IsUnlocked, "wrong password keeps vault locked");
                    Assert.True(before.SequenceEqual(File.ReadAllBytes(path)), "wrong password never overwrites existing vault");
                    Assert.True(vault.UnlockAsync(password).GetAwaiter().GetResult(), "reopen real vault");
                    var loaded = vault.GetEntry(entry.Id);
                    Assert.Equal("secret-value", loaded.Password, "password survives reopening");
                    Assert.Equal("/team/production", loaded.GroupPath, "group survives reopening");
                    Assert.True(key.SequenceEqual(loaded.SshPrivateKeyData), "attachment survives reopening");
                    Assert.Equal("key-passphrase", loaded.SshPrivateKeyPassphrase, "passphrase survives reopening");
                    loaded.Password = ""; loaded.SshPrivateKeyPassphrase = "";
                    vault.UpdateEntry(loaded); vault.Lock();
                    Assert.True(vault.UnlockAsync(password).GetAwaiter().GetResult(), "reopen after explicitly clearing secrets");
                    loaded = vault.GetEntry(entry.Id);
                    Assert.Equal("", loaded.Password, "explicitly cleared password persists");
                    Assert.Equal("", loaded.SshPrivateKeyPassphrase, "explicitly cleared key passphrase persists");
                    Assert.True(key.SequenceEqual(loaded.SshPrivateKeyData), "clearing passphrase preserves private key attachment");
                    loaded.Password = "secret-value"; loaded.SshPrivateKeyPassphrase = "key-passphrase";
                    vault.UpdateEntry(loaded);
                    Assert.True(!vault.ChangeMasterPasswordAsync("wrong", "wrong").GetAwaiter().GetResult(), "same-password change still verifies old password");
                    Assert.True(vault.ChangeMasterPasswordAsync(password, replacement).GetAwaiter().GetResult(), "change real database password");
                    vault.Lock();
                    Assert.True(!vault.UnlockAsync(password).GetAwaiter().GetResult(), "old password rejected after change");
                    Assert.True(vault.UnlockAsync(replacement).GetAwaiter().GetResult(), "new password reopens vault");
                    Assert.Equal(entry.Id, vault.GetEntry(entry.Id).Id, "stable entry UUID after rekey");
                    vault.DeleteEntry(entry.Id); vault.Lock(); vault.UnlockAsync(replacement).GetAwaiter().GetResult();
                    Assert.Equal(0, vault.ListEntries().Count, "delete persisted");
                    var bytes = File.ReadAllBytes(path);
                    Assert.Equal(3, (int)bytes[10], "saved KDBX major version remains classic-compatible 3");
                }
                File.WriteAllText(path, "damaged vault");
                using (var vault = new KeePassService(path))
                {
                    Assert.True(!vault.UnlockAsync(password).GetAwaiter().GetResult(), "damaged vault fails closed");
                    Assert.Equal("damaged vault", File.ReadAllText(path), "damaged vault never replaced");
                }
                var blocked = Path.Combine(root, "directory-not-file"); Directory.CreateDirectory(blocked);
                using (var vault = new KeePassService(blocked))
                    Assert.True(!vault.EnsureDatabaseAsync(password).GetAwaiter().GetResult() && !vault.IsUnlocked, "creation save failure cannot report unlocked success");
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
