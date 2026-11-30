using System;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using Gdterm.Security.Models;

namespace Gdterm.Security
{
    /// <summary>The portable master-password configuration, shared by both hosts.</summary>
    public static class MasterPasswordStore
    {
        public static MasterPasswordConfig Load(string root)
        {
            string path = Path.Combine(root, "master-password.ini");
            if (!File.Exists(path)) path = Path.Combine(root, "master-password.json");
            return File.Exists(path) ? Parse(File.ReadAllText(path)) : null;
        }

        public static MasterPasswordConfig Parse(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) throw new InvalidDataException("Invalid master-password configuration.");
            bool json = text.TrimStart().StartsWith("{", StringComparison.Ordinal);
            string Value(string key)
            {
                var pattern = json ? "\"" + key + "\"\\s*:\\s*(?:\"([^\"]*)\"|([0-9]+))"
                    : "^\\s*" + key + "\\s*=\\s*([^\\r\\n]*)";
                var match = Regex.Match(text, pattern, RegexOptions.Multiline | RegexOptions.IgnoreCase);
                return match.Success ? (match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value).Trim() : null;
            }
            try
            {
                string algorithm = Value("algorithm")?.ToLowerInvariant();
                if (string.IsNullOrEmpty(algorithm)) algorithm = "sha256";
                if (algorithm != "sha256" && algorithm != "pbkdf2") throw new FormatException();
                string hash = Value("passwordHash"), salt = Value("salt");
                if (Convert.FromBase64String(hash).Length != 32 || Convert.FromBase64String(salt).Length < 16) throw new FormatException();
                int iterations = SecurityManager.DefaultPbkdf2Iterations;
                string count = Value("iterations");
                if (count != null && (!int.TryParse(count, out iterations) || iterations < 0 || iterations > 10000000)) throw new FormatException();
                if (iterations == 0) iterations = SecurityManager.DefaultPbkdf2Iterations;
                DateTime changed;
                return new MasterPasswordConfig { PasswordHash = hash, Salt = salt, Algorithm = algorithm, Iterations = iterations,
                    LastChanged = DateTime.TryParse(Value("lastChanged"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out changed) ? changed : (DateTime?)null };
            }
            catch (Exception ex) when (ex is FormatException || ex is ArgumentException)
            { throw new InvalidDataException("Invalid master-password configuration.", ex); }
        }

        public static void Save(string root, MasterPasswordConfig config)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));
            string text = string.Format(CultureInfo.InvariantCulture,
                "[master]\r\npasswordHash={0}\r\nsalt={1}\r\nalgorithm={2}\r\niterations={3}\r\nlastChanged={4:O}\r\n",
                config.PasswordHash, config.Salt, config.Algorithm ?? "sha256", config.Iterations, config.LastChanged);
            Parse(text);
            Directory.CreateDirectory(root);
            string path = Path.Combine(root, "master-password.ini"), temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, text);
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }
}
