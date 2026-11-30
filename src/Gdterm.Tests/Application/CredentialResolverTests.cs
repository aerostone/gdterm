using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Gdterm.ApplicationServices;
using Gdterm.Connections;
using Gdterm.Core.Enums;
using Gdterm.Core.Models;
using Gdterm.KeePass;
using Gdterm.KeePass.Models;

namespace Gdterm.Tests.ApplicationServices
{
    public static class CredentialResolverTests
    {
        public static void Run()
        {
            var directory = Path.Combine(Path.GetTempPath(), "gdterm-credentials-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                var vault = new TestVault();
                vault.Entries["explicit"] = new KeePassEntry { Username = "explicit-user", Password = "explicit-password" };
                vault.Entries["folder"] = new KeePassEntry { Username = "folder-user", Password = "folder-password" };
                vault.Match = new KeePassEntry { Username = "matched", Password = "matched-password" };
                var folders = new FolderCredentialStoreJson(Path.Combine(directory, "folders.json"));
                folders.SetCredential("prod", "folder");
                var resolver = new CredentialResolver(vault, folders);
                var config = new ConnectionConfig { Protocol = ProtocolType.SSH, Host = "host", Username = "fallback", GroupPath = "prod/child", CredentialRefId = "explicit" };
                { var secret = resolver.Resolve(config); Assert.Equal("explicit-user", secret.Username, "explicit credential wins"); secret.ClearSecrets(); }
                config.CredentialRefId = "missing";
                { var secret = resolver.Resolve(config); Assert.Equal("folder-password", secret.Password, "missing explicit reference falls back to ancestor"); secret.ClearSecrets(); }
                config.GroupPath = "other";
                { var secret = resolver.Resolve(config); Assert.Equal("matched", secret.Username, "smart matching follows inheritance"); secret.ClearSecrets(); }
                vault.IsUnlocked = false;
                Assert.True(resolver.Resolve(config) == null, "locked vault cannot resolve credentials");
                vault.IsUnlocked = true;
                vault.Match = null;
                config.JumpChain = new JumpChainConfig { Hops = new List<JumpHop> { new JumpHop { Host = "hop", CredentialRefId = "explicit" } } };
                vault.Entries["explicit"].SshPrivateKeyData = new byte[] { 1, 2, 3 };
                vault.Entries["explicit"].SshPrivateKeyPassphrase = "key-passphrase";
                {
                    var secret = resolver.Resolve(config);
                    Assert.Equal("fallback", secret.Username, "missing target retains configured username");
                    Assert.Equal("explicit-password", secret.HopPasswordsByRefId["explicit"], "hop password is resolved independently");
                    Assert.Equal("key-passphrase", secret.HopPrivateKeyPassphrasesByRefId["explicit"], "hop key passphrase survives shared resolver");
                    Assert.Equal(3, secret.HopPrivateKeysByRefId["explicit"].Length, "hop private key survives shared resolver");
                    secret.ClearSecrets();
                }
                {
                    var secret = CredentialResolver.CreateRuntimeCredential("alice", "password", null);
                    Assert.Equal("password", secret.Password, "runtime password uses shared credential model");
                    secret.ClearSecrets();
                }
                string keyPath = Path.Combine(directory, "id_test"); File.WriteAllBytes(keyPath, new byte[] { 7, 8 });
                {
                    var secret = CredentialResolver.CreateRuntimeCredential("alice", "passphrase", keyPath);
                    Assert.Equal(2, secret.SshPrivateKey.Length, "runtime key file is loaded");
                    Assert.Equal("passphrase", secret.SshPrivateKeyPassphrase, "runtime key uses secret as passphrase");
                    Assert.True(secret.Password == null, "key passphrase is not also a login password");
                    secret.ClearSecrets();
                }
                bool failed = false;
                try { CredentialResolver.CreateRuntimeCredential("alice", "secret", keyPath + ".missing"); }
                catch (IOException) { failed = true; }
                Assert.True(failed, "missing runtime private key fails instead of falling back to password");
            }
            finally { Directory.Delete(directory, true); }
        }
    }

    internal sealed class TestVault : IKeePassService
    {
        public readonly Dictionary<string, KeePassEntry> Entries = new Dictionary<string, KeePassEntry>();
        public readonly List<string> Events = new List<string>();
        public KeePassEntry Match;
        public bool IsUnlocked { get; set; } = true;
        public bool UnlockResult = true;
        public bool ThrowOnUnlock;
        public TaskCompletionSource<bool> UnlockGate;
        public void Lock() { IsUnlocked = false; Events.Add("vault-lock"); }
        public async Task<bool> UnlockAsync(string password)
        {
            Events.Add("vault-unlock");
            if (ThrowOnUnlock) throw new InvalidOperationException("test vault unlock");
            bool result = UnlockGate == null ? UnlockResult : await UnlockGate.Task;
            IsUnlocked = result; return result;
        }
        public KeePassEntry GetEntry(string id) { KeePassEntry entry; Entries.TryGetValue(id, out entry); return entry; }
        public KeePassEntry FindEntryByConnection(ConnectionConfig config) { return Match; }
        public void Dispose() { Lock(); }
        public Task<bool> EnsureDatabaseAsync(string password) { return UnlockAsync(password); }
        public Task<bool> ChangeMasterPasswordAsync(string oldPassword, string newPassword) { throw new NotSupportedException(); }
        public CredentialPayload GetCredential(string id) { throw new NotSupportedException(); }
        public KeePassEntry CreateEntry(KeePassEntry entry) { throw new NotSupportedException(); }
        public void UpdateEntry(KeePassEntry entry) { throw new NotSupportedException(); }
        public IList<string> ValidatePasswordStrength(string password) { return new List<string>(); }
        public void DeleteEntry(string id) { throw new NotSupportedException(); }
        public IList<KeePassEntrySummary> ListEntries() { throw new NotSupportedException(); }
        public byte[] GetSshPrivateKey(string id) { throw new NotSupportedException(); }
        public string GetSshPrivateKeyPassphrase(string id) { throw new NotSupportedException(); }
        public PasswordHealthReport AnalyzeHealth() { throw new NotSupportedException(); }
    }
}
