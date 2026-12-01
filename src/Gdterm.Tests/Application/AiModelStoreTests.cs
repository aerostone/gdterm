using System;
using System.Globalization;
using System.IO;
using System.Linq;
using Gdterm.AI;
using Gdterm.AI.Models;
using Gdterm.Core;

namespace Gdterm.Tests.ApplicationServices
{
    public static class AiModelStoreTests
    {
        public static void Run()
        {
            string root = Path.Combine(Path.GetTempPath(), "gdterm-ai-secrets-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            string path = Path.Combine(root, "models.json");
            const string password = "AiStorePassword!43859", key = "api-test-\"value\n中文";
            var culture = CultureInfo.CurrentCulture;
            try
            {
                foreach (bool authenticated in new[] { false, true })
                {
                    string encrypted = (authenticated ? "gdk3:" : "gdk2:") + PasswordCipher.Encrypt(key, password, authenticated);
                    File.WriteAllText(path, "[{\"Id\":\"original\",\"ApiKey\":\"" + encrypted + "\"}]");
                    var store = new AiModelStore(path);
                    Assert.Equal(encrypted, store.GetDefault().ApiKey, "load before password injection preserves encrypted AI key");
                    Assert.Equal(0, store.UpgradeSecretsToMasterKey(), "locked upgrade performs no write");
                    store.SetDefault("original");
                    Assert.Equal(encrypted, JsonText.ExtractString(File.ReadAllText(path), "ApiKey"), "locked metadata save preserves encrypted AI key");
                    store.SetMasterPasswordProvider(() => password);
                    Assert.Equal(key, store.GetDefault().ApiKey, "password injection reloads and decrypts real AI store");
                    store.UpgradeSecretsToMasterKey();
                    Assert.True(JsonText.ExtractString(File.ReadAllText(path), "ApiKey").StartsWith("gdk3:"), "legacy/current key saves authenticated payload");
                    var reopened = new AiModelStore(path);
                    reopened.SetMasterPasswordProvider(() => password);
                    Assert.Equal(key, reopened.GetDefault().ApiKey, "repeated AI settings opening preserves original key");
                    byte[] before = File.ReadAllBytes(path);
                    Reject(() => reopened.SetMasterPasswordProvider(() => "wrong"), "wrong AI password is reported");
                    Assert.True(before.SequenceEqual(File.ReadAllBytes(path)), "wrong AI password never overwrites file");
                    Assert.Equal(key, reopened.GetDefault().ApiKey, "failed provider change keeps existing model");
                    reopened.RecordUsage("original", 7);
                    Assert.Equal(7L, reopened.GetDefault().TotalTokensUsed, "failed provider attachment restores previous provider");
                }

                File.Delete(path);
                string current = password;
                var writable = new AiModelStore(path);
                writable.SetMasterPasswordProvider(() => current);
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
                var config = new AiModelConfig { Id = "one", Name = "Name\"\\\n中文", Endpoint = "https://example.invalid/v1", Model = "test",
                    ApiKey = key, Temperature = 0.75, MaxTokens = 4321, LastUsedAt = new DateTime(2026, 12, 1, 12, 34, 56, DateTimeKind.Utc), TotalTokensUsed = 123456 };
                writable.Add(config);
                config.Name = "external mutation";
                var copy = writable.GetDefault(); copy.ApiKey = "external mutation";
                Assert.Equal(key, writable.GetDefault().ApiKey, "returned AI models cannot mutate store without saving");
                var reload = new AiModelStore(path); reload.SetMasterPasswordProvider(() => password);
                Assert.True(reload.GetDefault().Temperature == 0.75 && reload.GetDefault().MaxTokens == 4321, "AI numeric settings survive comma-decimal culture");
                Assert.Equal(new DateTime(2026, 12, 1, 12, 34, 56, DateTimeKind.Utc), reload.GetDefault().LastUsedAt, "last-used timestamp round trips");
                Assert.True(reload.GetDefault().Name.Contains("中文") && !reload.GetDefault().Name.Contains("external mutation"), "store owns model and preserves escaped text");
                Assert.True(!File.ReadAllText(path).Contains("api-test-"), "AI key is never stored as plaintext");
                byte[] original = File.ReadAllBytes(path);
                current = null;
                Reject(() => writable.Add(new AiModelConfig { Id = "locked", ApiKey = "new-key" }), "locked new secret save rejected");
                Assert.True(writable.Models.Count == 1 && original.SequenceEqual(File.ReadAllBytes(path)), "locked failed save rolls back memory and disk");
                current = password;
                File.Move(path, path + ".saved"); Directory.CreateDirectory(path);
                Reject(() => writable.Remove("one"), "actual destination IO failure reported");
                Assert.True(writable.Models.Count == 1 && original.SequenceEqual(File.ReadAllBytes(path + ".saved")), "actual IO failure preserves models and original bytes");
                Assert.True(!Directory.GetFiles(root, "*.tmp").Any(), "failed AI save cleans temporary file");
                Directory.Delete(path); File.Move(path + ".saved", path);

                foreach (string invalid in new[] { "", "[", "{}", "[1]", "[null]", "[{\"ApiKey\":123}]", "[{\"ApiKey\":\"gdk1:invalid!\"}]" })
                {
                    File.WriteAllText(path, invalid);
                    Reject(() => new AiModelStore(path), "invalid AI configuration is reported");
                    Assert.Equal(invalid, File.ReadAllText(path), "invalid AI configuration remains intact");
                }
                File.WriteAllText(path, "[{\"ApiKey\":\"gdk3:damaged\"}]");
                var corrupt = new AiModelStore(path);
                Reject(() => corrupt.SetMasterPasswordProvider(() => password), "corrupt encrypted AI key is reported");
                Assert.True(File.ReadAllText(path).Contains("gdk3:damaged"), "corrupt encrypted key cannot become empty then overwrite");
                File.WriteAllText(path, "[ { \"unknown\" : {\"Name\":\"nested\",\"Temperature\":9}, \"Id\" : \"spaced\", \"Name\" : \"real\", \"Temperature\" : 0.25, \"MaxTokens\" : 12, \"IsDefault\" : true } ]");
                var formatted = new AiModelStore(path).GetDefault();
                Assert.True(formatted.Name == "real" && formatted.Temperature == 0.25 && formatted.MaxTokens == 12 && formatted.IsDefault, "formatted JSON and nested unknown fields do not shadow AI settings");
            }
            finally { CultureInfo.CurrentCulture = culture; Directory.Delete(root, true); }
        }

        private static void Reject(Action action, string message)
        {
            bool rejected = false; try { action(); } catch { rejected = true; }
            Assert.True(rejected, message);
        }
    }
}
