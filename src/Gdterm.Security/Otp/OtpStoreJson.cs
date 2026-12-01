using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Gdterm.Core;

namespace Gdterm.Security.Otp
{
    public interface IOtpStore
    {
        IList<OtpEntry> LoadAll();
        void SaveAll(IList<OtpEntry> entries);
        OtpEntry Add(OtpEntry entry);
        void Delete(string id);
        OtpEntry AdvanceCounter(string id);
    }

    /// <summary>Shared OTP persistence. New secrets require an unlocked master password.</summary>
    public class OtpStoreJson : IOtpStore
    {
        private readonly string filePath;
        private readonly Func<string> masterPassword;
        private static readonly object fileLock = new object();
        public OtpStoreJson(string filePath, Func<string> masterPasswordProvider = null)
        {
            this.filePath = filePath ?? throw new ArgumentNullException(nameof(filePath));
            masterPassword = masterPasswordProvider;
        }
        public IList<OtpEntry> LoadAll()
        {
            lock (fileLock)
            {
                if (!File.Exists(filePath)) return new List<OtpEntry>();
                string json = File.ReadAllText(filePath, Encoding.UTF8);
                JsonText.TransformStringProperties(json, (key, value) => value);
                var root = Properties(json);
                if (root.TryGetValue("version", out var version) && version != "1" && version != "2")
                    throw new FormatException("Unsupported OTP file version.");
                if (!root.TryGetValue("entries", out var array) || !array.StartsWith("[", StringComparison.Ordinal))
                    throw new FormatException("Invalid OTP entries array.");
                var result = new List<OtpEntry>();
                string master = masterPassword?.Invoke();
                int position = 1;
                while (position < array.Length - 1)
                {
                    while (position < array.Length - 1 && char.IsWhiteSpace(array[position])) position++;
                    if (position == array.Length - 1) break;
                    if (array[position] != '{') throw new FormatException("Invalid OTP entry.");
                    int end = JsonText.FindMatchingBracket(array, position);
                    var fields = Properties(array.Substring(position, end - position + 1));
                    string Read(string name) => fields.TryGetValue(name, out var raw) && raw.StartsWith("\"", StringComparison.Ordinal)
                        ? JsonText.Unescape(raw.Substring(1, raw.Length - 2)) : null;
                    long Number(string name, long fallback)
                    {
                        if (!fields.TryGetValue(name, out var raw)) return fallback;
                        if (!long.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number))
                            throw new FormatException("Invalid OTP numeric field: " + name);
                        return number;
                    }
                    string algorithm = Read("algorithm") ?? "Sha1";
                    if (!Enum.TryParse(algorithm, true, out OtpAlgorithm parsedAlgorithm) || !Enum.IsDefined(typeof(OtpAlgorithm), parsedAlgorithm))
                        throw new FormatException("Invalid OTP algorithm.");
                    bool totp = true;
                    if (fields.TryGetValue("totp", out var rawTotp) && !bool.TryParse(rawTotp.Trim('"'), out totp))
                        throw new FormatException("Invalid OTP type.");
                    var entry = new OtpEntry {
                        Id = Read("id"), Issuer = Read("issuer"), Account = Read("account"),
                        Secret = OtpSecretProtection.Unprotect(Read("secret"), master),
                        Digits = checked((int)Number("digits", 6)), Period = checked((int)Number("period", 30)),
                        Algorithm = parsedAlgorithm, IsTotp = totp, Counter = Number("counter", 0)
                    };
                    ValidateEntry(entry);
                    if (result.Any(e => e.Id == entry.Id)) throw new FormatException("Duplicate OTP id.");
                    result.Add(entry); position = end + 1;
                    while (position < array.Length - 1 && char.IsWhiteSpace(array[position])) position++;
                    if (position < array.Length - 1) position++; // Commas were validated above.
                }
                return result;
            }
        }
        public void SaveAll(IList<OtpEntry> entries)
        {
            if (entries == null) throw new ArgumentNullException(nameof(entries));
            lock (fileLock)
            {
                var ids = new HashSet<string>(StringComparer.Ordinal);
                var output = new StringBuilder("{\n  \"version\": 2,\n  \"entries\": [\n");
                string master = masterPassword?.Invoke();
                for (int i = 0; i < entries.Count; i++)
                {
                    var entry = entries[i]; ValidateEntry(entry);
                    if (!ids.Add(entry.Id)) throw new FormatException("Duplicate OTP id.");
                    string secret = OtpSecretProtection.Protect(entry.Secret, master);
                    string Quote(string s) => "\"" + JsonText.Escape(s) + "\"";
                    output.Append("    {\"id\": ").Append(Quote(entry.Id)).Append(", \"issuer\": ").Append(Quote(entry.Issuer))
                        .Append(", \"account\": ").Append(Quote(entry.Account)).Append(", \"secret\": ").Append(Quote(secret))
                        .Append(", \"digits\": ").Append(entry.Digits.ToString(CultureInfo.InvariantCulture))
                        .Append(", \"period\": ").Append(entry.Period.ToString(CultureInfo.InvariantCulture))
                        .Append(", \"algorithm\": ").Append(Quote(entry.Algorithm.ToString()))
                        .Append(", \"totp\": ").Append(entry.IsTotp ? "true" : "false")
                        .Append(", \"counter\": ").Append(entry.Counter.ToString(CultureInfo.InvariantCulture)).Append('}');
                    output.AppendLine(i + 1 < entries.Count ? "," : "");
                }
                string json = output.Append("  ]\n}\n").ToString();
                string directory = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                string temporary = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllText(temporary, json, new UTF8Encoding(false));
                    if (File.Exists(filePath)) File.Replace(temporary, filePath, null);
                    else File.Move(temporary, filePath);
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
        }
        public OtpEntry Add(OtpEntry entry)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            lock (fileLock)
            {
                RequireUnlocked();
                if (string.IsNullOrEmpty(entry.Id)) entry.Id = Guid.NewGuid().ToString();
                var entries = LoadAll(); entries.Add(entry); SaveAll(entries); return entry;
            }
        }
        public void Delete(string id)
        {
            lock (fileLock)
            {
                RequireUnlocked();
                var entries = LoadAll();
                var entry = entries.FirstOrDefault(e => e.Id == id) ?? throw new KeyNotFoundException(L10n.T("未找到 Id 为 ") + id + L10n.T(" 的 OTP 条目"));
                entries.Remove(entry); SaveAll(entries);
            }
        }
        public OtpEntry AdvanceCounter(string id)
        {
            lock (fileLock)
            {
                RequireUnlocked();
                var entries = LoadAll();
                var entry = entries.FirstOrDefault(e => e.Id == id) ?? throw new KeyNotFoundException("OTP entry not found.");
                if (entry.IsTotp) throw new InvalidOperationException("Only HOTP has a manual counter.");
                if (OtpSecretProtection.IsProtected(entry.Secret)) throw new InvalidOperationException(L10n.T("应用已锁定，请先解锁"));
                entry.Counter = checked(entry.Counter + 1); SaveAll(entries); return entry;
            }
        }
        private void RequireUnlocked()
        {
            if (string.IsNullOrEmpty(masterPassword?.Invoke())) throw new InvalidOperationException(L10n.T("应用已锁定，请先解锁"));
        }
        private static void ValidateEntry(OtpEntry entry)
        {
            if (entry == null || string.IsNullOrWhiteSpace(entry.Id)) throw new FormatException("Invalid OTP id.");
            entry.Validate();
        }
        // Syntax is validated before this top-level field reader runs. Nested keys
        // and text containing property names must never become OTP fields.
        private static Dictionary<string, string> Properties(string json)
        {
            json = json.Trim();
            if (!json.StartsWith("{", StringComparison.Ordinal) || !json.EndsWith("}", StringComparison.Ordinal)) throw new FormatException("Invalid OTP object.");
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            int position = 1;
            while (position < json.Length - 1)
            {
                while (position < json.Length - 1 && char.IsWhiteSpace(json[position])) position++;
                if (position == json.Length - 1) break;
                int end = JsonText.SkipString(json, position);
                string key = JsonText.Unescape(json.Substring(position + 1, end - position - 1));
                position = end + 1;
                while (char.IsWhiteSpace(json[position])) position++;
                position++; while (char.IsWhiteSpace(json[position])) position++;
                int start = position;
                if (json[position] == '"') position = JsonText.SkipString(json, position) + 1;
                else if (json[position] == '{' || json[position] == '[') position = JsonText.FindMatchingBracket(json, position) + 1;
                else while (position < json.Length - 1 && json[position] != ',') position++;
                if (fields.ContainsKey(key)) throw new FormatException("Duplicate OTP field: " + key);
                fields.Add(key, json.Substring(start, position - start).Trim());
                while (position < json.Length - 1 && char.IsWhiteSpace(json[position])) position++;
                if (position < json.Length - 1) position++;
            }
            return fields;
        }
    }
}
