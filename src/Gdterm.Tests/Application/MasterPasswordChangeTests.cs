using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Gdterm.ApplicationServices;
using Gdterm.Core;
using Gdterm.KeePass;
using Gdterm.KeePass.Models;
using Gdterm.Security;

namespace Gdterm.Tests.ApplicationServices
{
    public static class MasterPasswordChangeTests
    {
        private const string Old = "BeforeChange!43859", New = "AfterChange!67593";
        public static bool RunFixture(string[] args)
        {
            if (args.Length != 3 || args[0] != "--password-change-interrupt") return false;
            using (var security = new SecurityManager(passwordConfig: MasterPasswordStore.Load(args[1])))
            using (var vault = new KeePassService(Path.Combine(args[1], "gdterm.kdbx"), false))
            {
                if (!security.Unlock(Old) || !vault.UnlockAsync(Old).GetAwaiter().GetResult()) throw new Exception("Invalid interrupted-change fixture.");
                var change = new MasterPasswordChange(args[1], security, vault) {
                    Checkpoint = stage => { if (stage == args[2]) Environment.Exit(37); } };
                change.ChangeAsync(Old, New).GetAwaiter().GetResult();
                throw new Exception("Interruption checkpoint was not reached.");
            }
        }

        public static void Run()
        {
            AiModelStoreTests.Run();
            ProxyPasswordTests.Run();
            CheckJson();
            WithWorkspace((root, security, vault) => {
                var original = Snapshot(root); var change = new MasterPasswordChange(root, security, vault);
                Reject(() => change.ChangeAsync("wrong", New).GetAwaiter().GetResult(), "wrong current password rejected");
                Unchanged(root, original, "wrong password");
                Reject(() => change.ChangeAsync(Old, "weak").GetAwaiter().GetResult(), "weak replacement rejected");
                Unchanged(root, original, "weak password");
                change.ChangeAsync(Old, New).GetAwaiter().GetResult();
                Assert.True(security.VerifyMasterPassword(New) && !security.VerifyMasterPassword(Old), "memory verifier changes only on success");
                Assert.Equal(New, security.GetMasterPassword(), "unlocked master-password cache follows successful change");
                using (var reloaded = new SecurityManager(passwordConfig: MasterPasswordStore.Load(root)))
                    Assert.True(reloaded.Unlock(New) && !reloaded.VerifyMasterPassword(Old), "saved password hash reopens with new password only");
                vault.Lock(); Assert.True(!vault.OpenExistingAsync(Old).GetAwaiter().GetResult(), "rekeyed vault rejects old password");
                Assert.True(vault.OpenExistingAsync(New).GetAwaiter().GetResult() && vault.ListEntries().Single().Title == "kept", "new password preserves real credentials");
                string connections = File.ReadAllText(Path.Combine(root, "connections.json"));
                Assert.Equal("host.test", PasswordCipher.Decrypt(JsonText.ExtractString(connections, "host").Substring(5), New, false), "legacy encrypted host survives password change");
                Assert.True(connections.Contains("9007199254740993") && connections.Contains("unknown"), "unknown fields and large numeric precision preserved");
                Assert.Equal("proxy-test-value", Gdterm.Connections.ProxyPasswordProtection.Unprotect(JsonText.ExtractString(connections, "password"), New), "proxy secret survives master password transaction");
                string otp = File.ReadAllText(Path.Combine(root, "otp-entries.json"));
                var otpReloaded = new Gdterm.Security.Otp.OtpStoreJson(Path.Combine(root, "otp-entries.json"), () => New).LoadAll();
                Assert.True(otpReloaded.Count == 3 && otpReloaded.All(e => e.Secret == Gdterm.Security.Otp.Base32.Encode(System.Text.Encoding.ASCII.GetBytes("12345678901234567890"))), "real OTP store reads legacy/plain/current secrets after password change");
                Assert.True(!otp.Contains("gdo1:") && !otp.Contains(otpReloaded[0].Secret), "password change upgrades every OTP format to authenticated encryption");
                string ai = File.ReadAllText(Path.Combine(root, "config/ai-models.json"));
                foreach (var model in JsonText.SplitObjects(ai))
                    Assert.Equal("api-test-value", PasswordCipher.Decrypt(JsonText.ExtractString(model, "ApiKey").Substring(5), New), "legacy/current AI keys remain readable");
                var aiStore = new Gdterm.AI.AiModelStore(Path.Combine(root, "config/ai-models.json"));
                aiStore.SetMasterPasswordProvider(() => New);
                Assert.True(aiStore.Models.All(m => m.ApiKey == "api-test-value"), "real AI model store opens all keys after master password change");
                Assert.True(!Directory.Exists(Path.Combine(root, ".master-password-change")), "successful transaction removes recovery snapshots");
                Assert.True(!File.Exists(Path.Combine(root, "master-password.json")), "old JSON hash cannot become a stale fallback after change");
            });
            foreach (string stage in new[] { "vault", "secrets", "config" })
                WithWorkspace((root, security, vault) => {
                    var original = Snapshot(root);
                    var change = new MasterPasswordChange(root, security, vault) { Checkpoint = point => { if (point == stage) throw new IOException("Simulated save failure."); } };
                    Reject(() => change.ChangeAsync(Old, New).GetAwaiter().GetResult(), "save failure reported at " + stage);
                    Unchanged(root, original, "rollback at " + stage);
                    Assert.True(security.VerifyMasterPassword(Old) && security.GetMasterPassword() == Old, "failed transaction preserves old memory state at " + stage);
                    Assert.True(vault.IsUnlocked && vault.ListEntries().Single().Title == "kept", "failed transaction reopens original vault at " + stage);
                });
            WithWorkspace((root, security, vault) => {
                var original = Snapshot(root);
                var change = new MasterPasswordChange(root, security, vault) { Checkpoint = stage => { if (stage == "vault") security.LockNow(); } };
                Reject(() => change.ChangeAsync(Old, New).GetAwaiter().GetResult(), "locking cancels the in-flight transaction");
                Unchanged(root, original, "lock rollback");
                Assert.True(security.IsLocked && security.GetMasterPassword() == null && !vault.IsUnlocked, "transaction completion never unlocks a locked session");
                Assert.True(security.Unlock(Old), "old password remains valid after locked rollback");
            });
            WithWorkspace((root, security, vault) => {
                using (var entered = new ManualResetEventSlim())
                using (var release = new ManualResetEventSlim())
                {
                    var change = new MasterPasswordChange(root, security, vault) { Checkpoint = stage => {
                        if (stage == "vault") { entered.Set(); if (!release.Wait(60000)) throw new TimeoutException(); }
                    } };
                    Task pending = change.ChangeAsync(Old, New);
                    try
                    {
                        if (!entered.Wait(60000)) throw new TimeoutException("Password change did not enter its transaction.");
                        Reject(() => change.ChangeAsync(Old, New).GetAwaiter().GetResult(), "concurrent password changes rejected");
                        Assert.True(!security.Unlock(Old), "unlock cannot replace a transaction in progress");
                    }
                    finally
                    {
                        release.Set();
                        // Join even when the entry wait or an assertion fails. The
                        // task owns the transaction lock until rollback completes.
                        pending.GetAwaiter().GetResult();
                    }
                }
            });
#if NETCOREAPP
            WithWorkspace((root, security, vault) => {
                    if (OperatingSystem.IsWindows()) return;
                    string directory = Path.Combine(root, "config"); var mode = File.GetUnixFileMode(directory);
                    var original = Snapshot(root);
                    try
                    {
                        var change = new MasterPasswordChange(root, security, vault) { Checkpoint = stage => {
                            if (stage == "vault" && !OperatingSystem.IsWindows()) File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserExecute);
                        } };
                        Reject(() => change.ChangeAsync(Old, New).GetAwaiter().GetResult(), "real filesystem save failure reported");
                        Unchanged(root, original, "real filesystem failure rollback");
                        Assert.True(vault.IsUnlocked && security.GetMasterPassword() == Old, "real save failure keeps original session usable");
                    }
                    finally { File.SetUnixFileMode(directory, mode); }
                });
#endif
            foreach (string stage in new[] { "vault", "secrets", "config", "committed" })
                WithWorkspace((root, security, vault) => {
                    var original = Snapshot(root); vault.Lock();
                    var start = new ProcessStartInfo { FileName = Process.GetCurrentProcess().MainModule.FileName, UseShellExecute = false };
                    string assembly = Assembly.GetEntryAssembly().Location;
                    start.Arguments = (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase) ? Quote(assembly) + " " : "") +
                        "--password-change-interrupt " + Quote(root) + " " + stage;
                    using (var child = Process.Start(start))
                    {
                        Console.WriteLine("[password-interrupt] waiting at " + stage);
                        if (!child.WaitForExit(60000))
                        {
                            child.Kill();
                            // Kill is asynchronous on Windows. Reap the process before
                            // WithWorkspace removes files that the child still owns.
                            if (!child.WaitForExit(10000))
                                throw new TimeoutException("Interrupted transaction child did not exit after termination at " + stage + ".");
                            throw new TimeoutException("Interrupted transaction child timed out at " + stage + ".");
                        }
                        Assert.Equal(37, child.ExitCode, "real child stopped at transaction boundary " + stage);
                        Console.WriteLine("[password-interrupt] child exited at " + stage + ": " + child.ExitCode);
                    }
                    Assert.True(Directory.Exists(Path.Combine(root, ".master-password-change")), "interrupted transaction retained journal " + stage);
                    MasterPasswordChange.RecoverInterrupted(root); MasterPasswordChange.RecoverInterrupted(root);
                    Console.WriteLine("[password-interrupt] recovered at " + stage);
                    if (stage != "committed") Unchanged(root, original, "startup recovery at " + stage);
                    using (var reloaded = new SecurityManager(passwordConfig: MasterPasswordStore.Load(root)))
                        Assert.True(reloaded.Unlock(stage == "committed" ? New : Old), "startup hash agrees with commit boundary " + stage);
                    Assert.True(vault.OpenExistingAsync(stage == "committed" ? New : Old).GetAwaiter().GetResult(), "startup recovery reopens actual KDBX " + stage);
                    if (stage == "committed")
                    {
                        string otp = File.ReadAllText(Path.Combine(root, "otp-entries.json"));
                        Assert.Equal(Gdterm.Security.Otp.Base32.Encode(System.Text.Encoding.ASCII.GetBytes("12345678901234567890")), Gdterm.Security.Otp.OtpSecretProtection.Unprotect(JsonText.ExtractString(otp, "secret"), New), "committed recovery keeps rewrapped dependent secrets");
                        Assert.True(!File.Exists(Path.Combine(root, "master-password.json")), "committed recovery keeps stale legacy hash removed");
                    }
                });
            WithWorkspace((root, security, vault) => {
                File.WriteAllText(Path.Combine(root, "config/ai-models.json"), "[{\"ApiKey\":\"gdk3:corrupted\"}]");
                var original = Snapshot(root);
                Reject(() => new MasterPasswordChange(root, security, vault).ChangeAsync(Old, New).GetAwaiter().GetResult(), "corrupt dependent ciphertext rejects entire change");
                Unchanged(root, original, "corrupt dependent ciphertext");
            });
            WithWorkspace((root, security, vault) => {
                var original = Snapshot(root);
                using (var transaction = new MasterPasswordFileTransaction(root)) { }
                File.WriteAllText(Path.Combine(root, ".master-password-change/0.bak"), "damaged backup");
                Reject(() => MasterPasswordChange.RecoverInterrupted(root), "damaged recovery journal rejected");
                Unchanged(root, original, "damaged backup does not partially restore files");
                Assert.True(Directory.Exists(Path.Combine(root, ".master-password-change")), "damaged journal kept for recovery");
            });
            WithWorkspace((root, security, vault) => {
                var original = Snapshot(root);
                var change = new MasterPasswordChange(root, security, vault) { Checkpoint = stage => { if (stage == "config") throw new IOException("save failed"); } };
                Reject(() => change.ChangeAsync("old", New).GetAwaiter().GetResult(), "weak legacy password can be rolled back without revalidating its strength");
                Unchanged(root, original, "weak legacy rollback");
                new MasterPasswordChange(root, security, vault).ChangeAsync("old", New).GetAwaiter().GetResult();
                Assert.True(security.VerifyMasterPassword(New), "legacy weak password can be changed to a strong password");
            }, "old");
            WithWorkspace((root, security, vault) => {
                vault.Lock(); File.Delete(Path.Combine(root, "gdterm.kdbx"));
                Assert.True(!vault.ChangeMasterPasswordAsync(Old, New).GetAwaiter().GetResult() && !File.Exists(Path.Combine(root, "gdterm.kdbx")), "changing a missing vault never creates an empty replacement");
            });
        }
        private static void CheckJson()
        {
            Assert.Equal("fixture 中😀\n\"\\ /", PasswordCipher.Decrypt("AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh9h+SaEOrSmI9v13yYCukVvwMRO5XWyVDbIroK88RDN6Q==", "CipherFixture!43859", false), "fixed independent legacy payload remains compatible");
            Assert.Equal("fixture 中😀\n\"\\ /", PasswordCipher.Decrypt("AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8+8ZQ7+4e5MxEWeD4stk3fHrbJKytxsOmwRcv+UoNrt5xia9ygOpFxCPDrOh45XC32wAH/Z2pBAPrkYh1H+mhn", "CipherFixture!43859", true), "fixed independent legacy payload remains compatible");
            Reject(() => PasswordCipher.Decrypt("AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8+8ZQ6+4e5MxEWeD4stk3fHrbJKytxsOmwRcv+UoNrt5xia9ygOpFxCPDrOh45XC32wAH/Z2pBAPrkYh1H+mhn", "CipherFixture!43859"), "authenticated secret rejects altered ciphertext");
            const string original = " {\"x\":9007199254740993,\"data\":[{\"ApiKey\":\"a\\\"b\\n中\",\"n\":1.030e+9}],\"flag\":true} ";
            Assert.Equal(original, JsonText.TransformStringProperties(original, (k, v) => v), "JSON no-op preserves exact source");
            string changed = JsonText.TransformStringProperties(original, (k, v) => k == "ApiKey" ? "rekeyed" : v);
            Assert.True(changed.Contains("\"ApiKey\":\"rekeyed\"") && changed.Contains("1.030e+9"), "JSON rewrite preserves nonsecret tokens");
            foreach (string bad in new[] { "{\"x\":\"bad\\q\"}", "{\"x\":01}", "[1,]", "{} garbage", "{\"x\":\"unfinished}" })
                Reject(() => JsonText.TransformStringProperties(bad, (k, v) => v), "invalid JSON cannot be partially rewritten");
        }
        private static string Quote(string value) => "\"" + value.Replace("\"", "\\\"") + "\"";
        private static void Reject(Action action, string message)
        {
            bool rejected = false; try { action(); } catch { rejected = true; } Assert.True(rejected, message);
        }
        private static Dictionary<string, byte[]> Snapshot(string root) => MasterPasswordFileTransaction.Paths.Where(p => File.Exists(Path.Combine(root, p))).ToDictionary(p => p, p => File.ReadAllBytes(Path.Combine(root, p)));
        private static void Unchanged(string root, Dictionary<string, byte[]> snapshot, string reason)
        {
            foreach (string path in MasterPasswordFileTransaction.Paths)
                Assert.True(snapshot.ContainsKey(path) ? File.Exists(Path.Combine(root, path)) && snapshot[path].SequenceEqual(File.ReadAllBytes(Path.Combine(root, path))) : !File.Exists(Path.Combine(root, path)), reason + ": " + path);
        }
        private static void WithWorkspace(Action<string, SecurityManager, KeePassService> check, string initialPassword = Old)
        {
            string root = Path.Combine(Path.GetTempPath(), "gdterm-password-change-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(root, "config"));
            bool completed = false;
            try
            {
                using (var security = new SecurityManager(passwordConfig: SecurityManager.CreatePasswordConfig(initialPassword)))
                using (var vault = new KeePassService(Path.Combine(root, "gdterm.kdbx")))
                {
                    security.Unlock(initialPassword); MasterPasswordStore.Save(root, security.GetPasswordConfig()); vault.UnlockAsync(initialPassword).GetAwaiter().GetResult();
                    var config = security.GetPasswordConfig();
                    File.WriteAllText(Path.Combine(root, "master-password.json"), "{\"passwordHash\":\"" + config.PasswordHash + "\",\"salt\":\"" + config.Salt + "\",\"algorithm\":\"pbkdf2\",\"iterations\":100000}");
                    vault.CreateEntry(new KeePassEntry { Title = "kept", Password = "credential-test" });
                    File.WriteAllText(Path.Combine(root, "connections.json"), "{\"unknown\":9007199254740993,\"host\":\"gdh2:" + PasswordCipher.Encrypt("host.test", initialPassword, false) + "\",\"proxy\":{\"password\":\"" + Gdterm.Connections.ProxyPasswordProtection.Protect("proxy-test-value", initialPassword) + "\"}}");
                    var otpStore = new Gdterm.Security.Otp.OtpStoreJson(Path.Combine(root, "otp-entries.json"), () => initialPassword);
                    var otpEntries = new List<Gdterm.Security.Otp.OtpEntry>();
                    for (int i = 0; i < 3; i++) otpEntries.Add(new Gdterm.Security.Otp.OtpEntry { Id = "otp" + i, Account = "OTP" + i, Secret = Gdterm.Security.Otp.Base32.Encode(System.Text.Encoding.ASCII.GetBytes("12345678901234567890")), Digits = 6, Period = 30, IsTotp = true });
                    otpStore.SaveAll(otpEntries);
                    int secretIndex = 0;
                    string otpPath = Path.Combine(root, "otp-entries.json");
                    File.WriteAllText(otpPath, JsonText.TransformStringProperties(File.ReadAllText(otpPath), (key, value) => {
                        if (key != "secret") return value;
                        string plain = Gdterm.Security.Otp.OtpSecretProtection.Unprotect(value, initialPassword);
                        switch (secretIndex++) { case 0: return "gdo1:" + PasswordCipher.Encrypt(plain, initialPassword, false); case 1: return plain; default: return value; }
                    }));
                    File.WriteAllText(Path.Combine(root, "config/ai-models.json"), "[{\"ApiKey\":\"gdk2:" + PasswordCipher.Encrypt("api-test-value", initialPassword, false) + "\"},{\"ApiKey\":\"gdk3:" + PasswordCipher.Encrypt("api-test-value", initialPassword) + "\"}]");
                    check(root, security, vault);
                }
                completed = true;
            }
            finally
            {
                var cleanup = Stopwatch.StartNew();
                while (true)
                {
                    try { Directory.Delete(root, true); break; }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        // Windows scanners can briefly retain a handle after process
                        // exit. Cleanup must also preserve any original test failure.
                        if (cleanup.ElapsedMilliseconds < 5000) { Thread.Sleep(100); continue; }
                        if (completed) throw;
                        Console.WriteLine("[password-interrupt] cleanup after failure: " + ex.Message);
                        break;
                    }
                }
            }
        }
    }
}
