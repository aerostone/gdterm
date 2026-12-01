using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Text;
using Gdterm.AI.Models;
using Gdterm.Core;

namespace Gdterm.AI
{
    /// <summary>
    /// AI 模型配置持久化。ApiKey 落盘强制 gdk3（主密码派生 AES-CBC + HMAC-SHA256 认证加密）。
    /// 无主密码时拒绝写入新密钥（finding-09）；读取仍兼容 gdk2/gdk1/明文以便迁移。
    /// </summary>
    public class AiModelStore
    {
        private readonly string _filePath;
        private readonly object _lock = new object();
        private List<AiModelConfig> _models;
        private Func<string> _masterPasswordProvider;

        public AiModelStore(string filePath)
        {
            _filePath = filePath;
            _models = new List<AiModelConfig>();
            Load();
        }

        /// <summary>
        /// 注入主密码提供者（解锁后返回明文；锁定返回 null）。
        /// Save writes new keys as gdk3 only with an unlocked master password.
        /// </summary>
        public void SetMasterPasswordProvider(Func<string> provider)
        {
            lock (_lock)
            {
                var previous = _masterPasswordProvider;
                try { _masterPasswordProvider = provider; Load(); }
                catch { _masterPasswordProvider = previous; throw; }
            }
        }

        public IReadOnlyList<AiModelConfig> Models
        {
            get { lock (_lock) return _models.Select(Clone).ToList().AsReadOnly(); }
        }

        public AiModelConfig GetDefault()
        {
            lock (_lock) return Clone(_models.FirstOrDefault(m => m.IsDefault) ?? _models.FirstOrDefault());
        }

        public AiModelConfig GetById(string id)
        {
            lock (_lock) return Clone(_models.FirstOrDefault(m => m.Id == id));
        }

        public void SetDefault(string id)
        {
            Change(() => {
                foreach (var m in _models) m.IsDefault = m.Id == id;
            });
        }

        public void Add(AiModelConfig config)
        {
            Change(() => {
                if (string.IsNullOrEmpty(config.Id))
                    config.Id = Guid.NewGuid().ToString("N").Substring(0, 8);
                if (!_models.Any())
                    config.IsDefault = true;
                _models.Add(Clone(config));
            });
        }

        public void Update(AiModelConfig config)
        {
            Change(() => {
                var existing = _models.FirstOrDefault(m => m.Id == config.Id);
                if (existing != null)
                {
                    var idx = _models.IndexOf(existing);
                    _models[idx] = Clone(config);
                }
            });
        }

        public void Remove(string id)
        {
            Change(() => {
                _models.RemoveAll(m => m.Id == id);
                if (_models.Any() && !_models.Any(m => m.IsDefault))
                    _models[0].IsDefault = true;
            });
        }

        public void RecordUsage(string id, long tokens)
        {
            Change(() => {
                var m = _models.FirstOrDefault(x => x.Id == id);
                if (m != null)
                {
                    m.TotalTokensUsed += tokens;
                    m.LastUsedAt = DateTime.Now;
                }
            });
        }

        /// <summary>
        /// Upgrade readable legacy keys to gdk3. Password changes use the shared transaction.
        /// </summary>
        public int UpgradeSecretsToMasterKey()
        {
            lock (_lock)
            {
                var mp = TryGetMasterPassword();
                if (string.IsNullOrEmpty(mp)) return 0;
                // Save writes readable keys as gdk3.
                Save();
                return _models.Count(m => !string.IsNullOrEmpty(m.ApiKey));
            }
        }

        private static AiModelConfig Clone(AiModelConfig m) => m == null ? null : new AiModelConfig {
            Id = m.Id, Name = m.Name, Endpoint = m.Endpoint, ApiKey = m.ApiKey, Model = m.Model,
            MaxTokens = m.MaxTokens, Temperature = m.Temperature, IsDefault = m.IsDefault,
            LastUsedAt = m.LastUsedAt, TotalTokensUsed = m.TotalTokensUsed };

        private void Change(Action action)
        {
            lock (_lock)
            {
                var previous = _models.Select(Clone).ToList();
                try { action(); Save(); } catch { _models = previous; throw; }
            }
        }

        private void Load()
        {
            if (!File.Exists(_filePath)) { _models = new List<AiModelConfig>(); return; }
            _models = ParseModels(File.ReadAllText(_filePath, Encoding.UTF8));
        }

        private void Save()
        {
            string temporary = _filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var dir = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);
                // Serialize first: a locked/corrupt secret must not truncate the file.
                string text = SerializeModels(_models);
                File.WriteAllText(temporary, text, Encoding.UTF8);
                if (File.Exists(_filePath)) File.Replace(temporary, _filePath, null);
                else File.Move(temporary, _filePath);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        private string SerializeModels(List<AiModelConfig> models)
        {
            var sb = new StringBuilder();
            sb.Append("[");
            for (int i = 0; i < models.Count; i++)
            {
                if (i > 0) sb.Append(",");
                sb.Append("{");
                sb.AppendFormat("\"Id\":\"{0}\"", Escape(models[i].Id));
                sb.AppendFormat(",\"Name\":\"{0}\"", Escape(models[i].Name));
                sb.AppendFormat(",\"Endpoint\":\"{0}\"", Escape(models[i].Endpoint));
                sb.AppendFormat(",\"ApiKey\":\"{0}\"", Escape(ProtectSecret(models[i].ApiKey)));
                sb.AppendFormat(",\"Model\":\"{0}\"", Escape(models[i].Model));
                if (models[i].MaxTokens.HasValue) sb.AppendFormat(",\"MaxTokens\":{0}", models[i].MaxTokens.Value);
                if (models[i].Temperature.HasValue) sb.AppendFormat(",\"Temperature\":{0}", models[i].Temperature.Value.ToString("R", CultureInfo.InvariantCulture));
                sb.AppendFormat(",\"IsDefault\":{0}", models[i].IsDefault ? "true" : "false");
                sb.AppendFormat(",\"LastUsedAt\":\"{0}\"", models[i].LastUsedAt.ToString("o"));
                sb.AppendFormat(",\"TotalTokensUsed\":{0}", models[i].TotalTokensUsed);
                sb.Append("}");
            }
            sb.Append("]");
            return sb.ToString();
        }

        private List<AiModelConfig> ParseModels(string json)
        {
            var result = new List<AiModelConfig>();
            json = json.Trim();
            JsonText.TransformStringProperties(json, (key, value) => value);
            if (!json.StartsWith("[")) throw new FormatException("AI model configuration must be a JSON array.");
            for (int position = 1; position < json.Length - 1;)
            {
                if (char.IsWhiteSpace(json[position]) || json[position] == ',') { position++; continue; }
                if (json[position] != '{') throw new FormatException("AI model entries must be JSON objects.");
                int end = JsonText.FindMatchingBracket(json, position);
                result.Add(ParseModel(json.Substring(position, end - position + 1)));
                position = end + 1;
            }
            return result;
        }

        private AiModelConfig ParseModel(string obj)
        {
            var m = new AiModelConfig();
            m.Id = ExtractString(obj, "Id") ?? "";
            m.Name = ExtractString(obj, "Name") ?? "";
            m.Endpoint = ExtractString(obj, "Endpoint") ?? "";
            m.ApiKey = UnprotectSecret(ExtractString(obj, "ApiKey") ?? "");
            m.Model = ExtractString(obj, "Model") ?? "";
            var maxTok = ExtractRawValue(obj, "MaxTokens"); if (maxTok != null && maxTok != "null") m.MaxTokens = int.Parse(maxTok, CultureInfo.InvariantCulture);
            var temp = ExtractRawValue(obj, "Temperature"); if (temp != null && temp != "null") m.Temperature = double.Parse(temp, CultureInfo.InvariantCulture);
            m.IsDefault = ExtractRawValue(obj, "IsDefault") == "true";
            m.TotalTokensUsed = long.TryParse(ExtractRawValue(obj, "TotalTokensUsed"), out var t) ? t : 0;
            if (DateTime.TryParse(ExtractString(obj, "LastUsedAt"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var used)) m.LastUsedAt = used;
            return m;
        }

        private static string ExtractString(string json, string key)
        {
            string raw = ExtractRawValue(json, key);
            if (raw == null || raw == "null") return null;
            if (raw.Length < 2 || raw[0] != '"') throw new FormatException("AI model string field has an invalid type: " + key);
            return JsonText.Unescape(raw.Substring(1, raw.Length - 2));
        }

        private static string ExtractRawValue(string json, string key)
        {
            for (int position = 1; position < json.Length - 1;)
            {
                if (char.IsWhiteSpace(json[position]) || json[position] == ',') { position++; continue; }
                int nameEnd = JsonText.SkipString(json, position);
                string name = JsonText.Unescape(json.Substring(position + 1, nameEnd - position - 1));
                position = nameEnd + 1;
                while (char.IsWhiteSpace(json[position])) position++;
                position++; // colon; ParseModels has already validated the complete JSON.
                while (char.IsWhiteSpace(json[position])) position++;
                int start = position;
                if (json[position] == '"') position = JsonText.SkipString(json, position) + 1;
                else if (json[position] == '{' || json[position] == '[') position = JsonText.FindMatchingBracket(json, position) + 1;
                else while (position < json.Length && json[position] != ',' && json[position] != '}' && !char.IsWhiteSpace(json[position])) position++;
                if (name == key) return json.Substring(start, position - start);
            }
            return null;
        }

        private static string Escape(string s) { return Gdterm.Core.JsonText.Escape(s ?? ""); } // 审计 F1：统一转义契约

        private string TryGetMasterPassword()
        {
            try
            {
                var p = _masterPasswordProvider != null ? _masterPasswordProvider() : null;
                return string.IsNullOrEmpty(p) ? null : p;
            }
            catch { return null; }
        }

        // gdk3: PBKDF2(主密码, 100000) + AES-CBC + HMAC-SHA256 (Encrypt-then-MAC)；gdk2: PBKDF2(10000) + AES-CBC（旧）；gdk1: 固定密钥 XOR；兼容旧明文
        private const string PrefixV3 = "gdk3:";
        private const string PrefixV2 = "gdk2:";
        private const string PrefixV1 = "gdk1:";
        private static readonly byte[] FixedXorKey = Encoding.UTF8.GetBytes("gdterm-ai-model-key-v1");

        private string ProtectSecret(string plain)
        {
            if (string.IsNullOrEmpty(plain)) return "";
            // 已是密文：不二次加密
            if (plain.StartsWith(PrefixV3, StringComparison.Ordinal) ||
                plain.StartsWith(PrefixV2, StringComparison.Ordinal))
                return plain;
            // finding-09：禁止新写 gdk1；已有 gdk1 串原样保留直到 UpgradeSecretsToMasterKey
            if (plain.StartsWith(PrefixV1, StringComparison.Ordinal))
                return plain;

            var master = TryGetMasterPassword();
            if (string.IsNullOrEmpty(master))
            {
                throw new InvalidOperationException(L10n.T("应用已锁定，请先解锁"));
            }
            return PrefixV3 + ProtectAes(plain, master);
        }

        private string UnprotectSecret(string stored)
        {
            if (string.IsNullOrEmpty(stored)) return "";

            if (stored.StartsWith(PrefixV3, StringComparison.Ordinal))
            {
                var master = TryGetMasterPassword();
                if (string.IsNullOrEmpty(master))
                    return stored; // Preserve the encrypted value until the provider is attached.
                return UnprotectAesV3(stored.Substring(PrefixV3.Length), master);
            }

            if (stored.StartsWith(PrefixV2, StringComparison.Ordinal))
            {
                var master = TryGetMasterPassword();
                if (string.IsNullOrEmpty(master))
                    return stored;
                return UnprotectAesV2(stored.Substring(PrefixV2.Length), master);
            }

            if (stored.StartsWith(PrefixV1, StringComparison.Ordinal))
            {
                return UnprotectXor(stored.Substring(PrefixV1.Length));
            }

            // 兼容旧明文
            return stored;
        }

        private static string UnprotectXor(string b64)
        {
            var x = Convert.FromBase64String(b64);
            var data = new byte[x.Length];
            for (int i = 0; i < x.Length; i++)
                data[i] = (byte)(x[i] ^ FixedXorKey[i % FixedXorKey.Length]);
            return Encoding.UTF8.GetString(data);
        }

        private static string ProtectAes(string plain, string masterPassword)
            => PasswordCipher.Encrypt(plain, masterPassword);

        private static string UnprotectAesV3(string b64, string masterPassword)
            => PasswordCipher.Decrypt(b64, masterPassword);

        private static string UnprotectAesV2(string b64, string masterPassword)
            => PasswordCipher.Decrypt(b64, masterPassword, false);
    }
}
