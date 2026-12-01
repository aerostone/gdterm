using System;
using System.IO;
using System.Linq;
using Gdterm.Connections;
using Gdterm.Core;
using Gdterm.Core.Enums;
using Gdterm.Core.Models;
using Gdterm.Tunnel;

namespace Gdterm.Tests.ApplicationServices
{
    public static class ProxyPasswordTests
    {
        public static bool RunFixture(string[] args)
        {
            if ((args.Length != 4 && args.Length != 5) || args[0] != "--proxy-secret-fixture") return false;
            var store = new ConnectionStoreJson(args[2], () => args[3]);
            const string secret = "proxy-native-test-value";
            if (args[1] == "write") store.SaveAll(new[] { new ConnectionConfig { Id = "proxy-fixture", Name = "proxy-fixture", Protocol = ProtocolType.SSH,
                Host = "target.invalid", Port = 22, Proxy = new ProxyConfig { Kind = ProxyKind.Http, Host = "proxy.invalid", Port = 8080, Password = secret } } });
            else if (args[1] == "check")
            {
                if (store.LoadAll().Single().Proxy.Password != secret) throw new InvalidDataException("Proxy secret mismatch.");
            }
            else if (args[1] == "upgrade") store.SaveAll(store.LoadAll());
            else if (args[1] == "ssh" && args.Length == 5)
            {
                var config = store.LoadAll().Single();
                var credential = new CredentialPayload { Username = config.Username, SshPrivateKey = File.ReadAllBytes(Path.Combine(args[4], "client_key")) };
                try
                {
                    string expected = File.ReadAllText(Path.Combine(args[4], "host_key.pub")).Split(' ')[1];
                    using (var client = new Renci.SshNet.SshClient(SshConnectionInfoFactory.Create(config.Host, config.Port, config.Username, credential, 10, config.Proxy)))
                    {
                        client.HostKeyReceived += (_, e) => e.CanTrust = Convert.ToBase64String(e.HostKey) == expected;
                        client.Connect();
                        using (var command = client.CreateCommand("printf proxy-roundtrip"))
                        {
                            command.CommandTimeout = TimeSpan.FromSeconds(10);
                            if (command.Execute() != "proxy-roundtrip" || command.ExitStatus != 0) throw new IOException("Proxy SSH command failed.");
                        }
                    }
                }
                finally { credential.ClearSecrets(); }
            }
            else throw new ArgumentException("Invalid proxy fixture action.");
            return true;
        }

        public static void Run()
        {
            string root = Path.Combine(Path.GetTempPath(), "gdterm-proxy-secret-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            string path = Path.Combine(root, "connections.json");
            const string password = "ProxyTests!43859", secret = "proxy-test-中文-\"value";
            string master = password;
            var store = new ConnectionStoreJson(path, () => master);
            var connection = new ConnectionConfig { Id = "one", Name = "one", Protocol = ProtocolType.SSH, Host = "target.test", Port = 22,
                Proxy = new ProxyConfig { Kind = ProxyKind.Socks5, Host = "proxy.test", Port = 1080, Username = "user", Password = secret } };
            try
            {
                store.SaveAll(new[] { connection });
                string stored = JsonText.ExtractString(File.ReadAllText(path), "password");
                Assert.True(stored.StartsWith("gdp1:") && !File.ReadAllText(path).Contains("proxy-test-"), "proxy password has authenticated ciphertext on disk");
                Assert.Equal(secret, store.LoadAll().Single().Proxy.Password, "actual connection store decrypts proxy password");
                Assert.Equal(secret, new ConnectionWorkspace(store).ReadImport(path, ConnectionImportFormat.Native).Single().Proxy.Password, "native import uses the same store password provider");
                master = null;
                Assert.Equal(stored, store.LoadAll().Single().Proxy.Password, "locked connection reads preserve proxy ciphertext");
                store.SaveAll(store.LoadAll());
                Assert.Equal(stored, JsonText.ExtractString(File.ReadAllText(path), "password"), "locked metadata save preserves existing proxy ciphertext");
                byte[] before = File.ReadAllBytes(path);
                Reject(() => store.SaveAll(new[] { connection }), "locked new proxy password save rejected");
                Assert.True(before.SequenceEqual(File.ReadAllBytes(path)), "locked rejection never truncates connection file");
                Reject(() => new ConnectionWorkspace(store).ReadImport(path, ConnectionImportFormat.Native), "locked proxy ciphertext cannot be imported as a password");
                Reject(() => SshConnectionInfoFactory.Create("target.test", 22, "user", new CredentialPayload { Username = "user", Password = "test" }, 5,
                    store.LoadAll().Single().Proxy), "locked ciphertext cannot be sent to network proxy authentication");
                master = "wrong";
                Reject(() => store.LoadAll(), "wrong proxy password reported");
                Assert.True(before.SequenceEqual(File.ReadAllBytes(path)), "wrong password never rewrites proxy file");
                master = password;
                var exported = Path.Combine(root, "export.json"); new ConnectionWorkspace(store).Export(exported);
                Assert.True(!File.ReadAllText(exported).Contains("gdp1:") && !File.ReadAllText(exported).Contains("password"), "export omits proxy credentials entirely");
                foreach (string legacy in new[] { secret, ConnectionHostProtection.Protect(secret), "gdh2:" + PasswordCipher.Encrypt(secret, password, false) })
                {
                    File.WriteAllText(path, "{\"connections\":[{\"id\":\"one\",\"name\":\"one\",\"protocol\":\"SSH\",\"host\":\"target.test\",\"port\":22,\"proxy\":{\"kind\":\"Socks5\",\"host\":\"proxy.test\",\"port\":1080,\"password\":\"" + JsonText.Escape(legacy) + "\"}}]}");
                    var loaded = store.LoadAll();
                    Assert.Equal(secret, loaded.Single().Proxy.Password, "legacy proxy plaintext/XOR/AES remains readable");
                    store.SaveAll(loaded);
                    Assert.True(JsonText.ExtractString(File.ReadAllText(path), "password").StartsWith("gdp1:"), "next save upgrades legacy proxy secret");
                }
                before = File.ReadAllBytes(path);
                File.Move(path, path + ".saved"); Directory.CreateDirectory(path);
                Reject(() => store.SaveAll(new[] { connection }), "actual proxy destination IO failure reported");
                Assert.True(before.SequenceEqual(File.ReadAllBytes(path + ".saved")) && !Directory.GetFiles(root, "*.tmp").Any(), "IO failure preserves original file and cleans temporary");
                Directory.Delete(path); File.Move(path + ".saved", path);
                var bytes = Convert.FromBase64String(stored.Substring(5)); bytes[bytes.Length - 1] ^= 1;
                foreach (string invalid in new[] { "gdh1:invalid!", "gdp1:damaged", "gdp1:" + Convert.ToBase64String(bytes) })
                {
                    File.WriteAllText(path, "{\"connections\":[{\"proxy\":{\"kind\":\"Socks5\",\"host\":\"proxy.test\",\"port\":1080,\"password\":\"" + invalid + "\"}}]}");
                    before = File.ReadAllBytes(path);
                    Reject(() => store.LoadAll(), "damaged proxy password is reported");
                    Assert.True(before.SequenceEqual(File.ReadAllBytes(path)), "damaged proxy file remains intact");
                }
                Reject(() => new ConnectionStoreJson(Path.Combine(root, "unconfigured.json")).SaveAll(new[] { connection }), "unconfigured secret writer cannot fall back to plaintext");
                Assert.True(!File.Exists(Path.Combine(root, "unconfigured.json")), "unconfigured writer creates no plaintext file");
            }
            finally { Directory.Delete(root, true); }
        }

        private static void Reject(Action action, string message)
        {
            bool rejected = false; try { action(); } catch { rejected = true; }
            Assert.True(rejected, message);
        }
    }
}
