using System;
using System.IO;
using Gdterm.Security;
using Gdterm.KeePass;
using Gdterm.KeePass.Models;
using Gdterm.ApplicationServices;

namespace Gdterm.Tests.ApplicationServices
{
    public static class MasterPasswordStoreTests
    {
        public static void Run()
        {
            string root = Path.Combine(Path.GetTempPath(), "gdterm-master-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                Assert.True(MasterPasswordStore.Load(root) == null, "absent configuration is first use");
                using (var security = new SecurityManager())
                {
                    security.SetMasterPassword(null, "ConfigTest!43785");
                    MasterPasswordStore.Save(root, security.GetPasswordConfig());
                }
                using (var reloaded = new SecurityManager(passwordConfig: MasterPasswordStore.Load(root)))
                {
                    Assert.True(reloaded.Unlock("ConfigTest!43785"), "shared INI hash reopens");
                    Assert.True(!reloaded.VerifyMasterPassword("wrong"), "wrong password rejected after config reload");
                }
                var config = MasterPasswordStore.Load(root);
                File.Delete(Path.Combine(root, "master-password.ini"));
                File.WriteAllText(Path.Combine(root, "master-password.json"), "{\n\"passwordHash\" : \"" + config.PasswordHash + "\", \"salt\" : \"" + config.Salt + "\",\"algorithm\":\"pbkdf2\",\"iterations\":100000}");
                using (var legacy = new SecurityManager(passwordConfig: MasterPasswordStore.Load(root)))
                    Assert.True(legacy.Unlock("ConfigTest!43785"), "legacy JSON whitespace supported");
                File.WriteAllText(Path.Combine(root, "master-password.ini"), "corrupt configuration");
                bool rejected = false;
                try { MasterPasswordStore.Load(root); } catch (InvalidDataException) { rejected = true; }
                Assert.True(rejected, "corrupt existing config never becomes first use");
                string vaultPath = Path.Combine(root, "legacy.kdbx");
                using (var vault = new KeePassService(vaultPath))
                {
                    Assert.True(vault.UnlockAsync("old").GetAwaiter().GetResult(), "create genuine legacy weak-password vault");
                    vault.CreateEntry(new KeePassEntry { Title = "preserved", Username = "user", Password = "secret" });
                }
                byte[] original = File.ReadAllBytes(vaultPath);
                Assert.True(MasterPasswordRecovery.VerifyExistingVaultAsync(vaultPath, "wrong").GetAwaiter().GetResult() == null, "recovery rejects wrong password");
                var restored = MasterPasswordRecovery.VerifyExistingVaultAsync(vaultPath, "old").GetAwaiter().GetResult();
                Assert.True(restored != null, "verified legacy weak password can rebuild hash configuration");
                using (var recovered = new SecurityManager(passwordConfig: restored))
                    Assert.True(recovered.Unlock("old") && !recovered.VerifyMasterPassword("new"), "recovered configuration authenticates only the verified old password");
                Assert.True(Convert.ToBase64String(original) == Convert.ToBase64String(File.ReadAllBytes(vaultPath)), "recovery never rewrites the existing vault");
                using (var vault = new KeePassService(vaultPath, false))
                {
                    Assert.True(vault.UnlockAsync("old").GetAwaiter().GetResult() && vault.ListEntries().Count == 1, "recovery preserves real credentials");
                }
                string missing = Path.Combine(root, "missing.kdbx");
                Assert.True(MasterPasswordRecovery.VerifyExistingVaultAsync(missing, "old").GetAwaiter().GetResult() == null && !File.Exists(missing), "recovery never creates a missing vault");
                using (var noCreate = new KeePassService(missing, false))
                    Assert.True(!noCreate.EnsureDatabaseAsync("old").GetAwaiter().GetResult() && !File.Exists(missing), "existing-only service rejects missing vault throughout its lifecycle");
                using (var fresh = new SecurityManager())
                {
                    bool weakRejected = false;
                    try { fresh.Unlock("old"); } catch (Gdterm.Security.WeakPasswordException) { weakRejected = true; }
                    Assert.True(weakRejected && fresh.IsLocked, "new workspace still rejects weak passwords");
                }
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
