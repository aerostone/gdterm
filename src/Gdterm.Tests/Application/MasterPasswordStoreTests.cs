using System;
using System.IO;
using Gdterm.Security;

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
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
