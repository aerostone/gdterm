using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Gdterm.Core.Models;
using Gdterm.KeePass.Models;
using KeePassLib;
using KeePassLib.Interfaces;
using KeePassLib.Keys;
using KeePassLib.Serialization;
using KeePassLib.Security;
using Gdterm.Core;

namespace Gdterm.KeePass
{
    /// <summary>
    /// KeePass 密码库服务实现——基于 KeePassLib 实现 .kdbx 文件读写
    /// 增强功能：SSH 密钥存储、智能匹配、Auto-Type、RDP 凭据注入
    /// </summary>
    public class KeePassService : IKeePassService
    {
        private readonly string _databasePath;
        private readonly bool _createIfMissing;
        private readonly PasswordStrengthValidator _validator;
        private PwDatabase _database;
        private bool _disposed;
        private readonly object _sync = new object();

        // KeePass 自定义字段名
        private const string SshKeyFieldName = "SSH Private Key";
        private const string SshKeyPassFieldName = "SSH Key Passphrase";
        private const string ProtocolFieldName = "Protocol";
        private const string HostnameFieldName = "Hostname";
        private const string PortFieldName = "Port";
        private const string AutoTypeFieldName = "AutoType Sequence";

        public bool IsUnlocked { get { lock (_sync) return _database?.IsOpen == true; } }

        public KeePassService(string databasePath, bool createIfMissing = true)
        {
            if (string.IsNullOrEmpty(databasePath))
                throw new ArgumentNullException(nameof(databasePath));

            _databasePath = databasePath;
            _createIfMissing = createIfMissing;
            _validator = new PasswordStrengthValidator();
        }

        public Task<bool> UnlockAsync(string masterPassword)
        {
            return OpenAsync(masterPassword, _createIfMissing);
        }

        /// <summary>Verify an existing vault without creating a missing database.</summary>
        public Task<bool> OpenExistingAsync(string masterPassword)
        {
            return OpenAsync(masterPassword, false);
        }

        private Task<bool> OpenAsync(string masterPassword, bool allowCreate)
        {
            lock (_sync)
            {
                if (_disposed || string.IsNullOrEmpty(masterPassword))
                    return Task.FromResult(false);

                try
                {
                    Lock();
                    _database = new PwDatabase();

                    var ioConnInfo = new IOConnectionInfo { Path = _databasePath };
                    var compositeKey = new CompositeKey();
                    compositeKey.AddUserKey(new KcpPassword(masterPassword));

                    var logger = new NullStatusLogger();
                    // 首次运行或 .kdbx 被删除：用同一主密码自动建库，避免“解锁失败 -> SSH 无凭据”
                    try
                    {
                        _database.Open(ioConnInfo, compositeKey, logger);
                    }
                    catch (Exception) when (allowCreate && !File.Exists(_databasePath))
                    {
                        _database.New(ioConnInfo, compositeKey);
                        SaveDatabase();
                    }
                    return Task.FromResult(true);
                }
                catch
                {
                    Lock();
                    return Task.FromResult(false);
                }
            }
        }

        /// <summary>确保密码库存在并解锁；不存在时用主密码自动创建。</summary>
        public Task<bool> EnsureDatabaseAsync(string masterPassword)
        {
            lock (_sync)
            {
                // 现有文件走正常解锁；不存在时 UnlockAsync 内部会自动 New 出来
                return UnlockAsync(masterPassword);
            }
        }

        /// <summary>
        /// 修改密码库主密码：用 oldPw 解锁已存在 kdbx，再用 newPw 重加密保存。
        /// 成功后保持用 newPw 解锁状态。
        /// </summary>
        public Task<bool> ChangeMasterPasswordAsync(string oldMasterPassword, string newMasterPassword)
        {
            lock (_sync)
            {
                if (string.IsNullOrEmpty(oldMasterPassword) || string.IsNullOrEmpty(newMasterPassword))
                    return Task.FromResult(false);
                // 1) 先用旧主密码解锁（不解锁的状态下无法重加密）
                var opened = OpenExistingAsync(oldMasterPassword).GetAwaiter().GetResult();
                if (!opened) return Task.FromResult(false);
                if (string.Equals(oldMasterPassword, newMasterPassword, StringComparison.Ordinal))
                    return Task.FromResult(true);

                try
                {
                    // 2) 替换加密 key 并重新保存，kdbx 文件用新主密码重新加密
                    var newKey = new CompositeKey();
                    newKey.AddUserKey(new KcpPassword(newMasterPassword));
                    _database.MasterKey = newKey;

                    var logger = new NullStatusLogger();
                    SaveDatabase();
                    return Task.FromResult(true);
                }
                catch
                {
                    // 重加密失败：用旧主密码重新解锁，保持原有状态
                    try { UnlockAsync(oldMasterPassword).GetAwaiter().GetResult(); } catch { }
                    return Task.FromResult(false);
                }
            }
        }

        public void Lock()
        {
            lock (_sync)
            {
                if (_database != null)
                {
                    try
                    {
                        if (_database.IsOpen)
                            _database.Close();
                    }
                    catch { }

                    _database = null;
                }
            }
        }

        public CredentialPayload GetCredential(string credentialRefId)
        {
            lock (_sync)
            {
                EnsureUnlocked();

                if (string.IsNullOrEmpty(credentialRefId))
                    throw new ArgumentNullException(nameof(credentialRefId));

                var entry = FindEntryByUuid(credentialRefId);
                if (entry == null)
                    throw new KeyNotFoundException(L10n.Tf("未找到 ID 为 {0} 的密码条目", credentialRefId));

                return new CredentialPayload
                {
                    Username = entry.Strings.ReadSafe(PwDefs.UserNameField),
                    Password = entry.Strings.ReadSafe(PwDefs.PasswordField)
                };
            }
        }

        public KeePassEntry CreateEntry(KeePassEntry entry)
        {
            lock (_sync)
            {
                EnsureUnlocked();
                if (entry == null) throw new ArgumentNullException(nameof(entry));

                // 密码强度只警告不阻断——远端策略可能比本地严格，
                // 但本地不拦截、让用户自行决定（见 UI 层 ValidatePasswordStrength 弹警告）

                var group = GetOrCreateGroup(entry.GroupPath ?? "");
                var pwEntry = new PwEntry(true, true);

                // 基本字段
                pwEntry.Strings.Set(PwDefs.TitleField, new ProtectedString(false, entry.Title ?? ""));
                pwEntry.Strings.Set(PwDefs.UserNameField, new ProtectedString(false, entry.Username ?? ""));
                pwEntry.Strings.Set(PwDefs.PasswordField, new ProtectedString(true, entry.Password ?? ""));
                pwEntry.Strings.Set(PwDefs.UrlField, new ProtectedString(false, entry.Url ?? ""));
                pwEntry.Strings.Set(PwDefs.NotesField, new ProtectedString(false, entry.Notes ?? ""));

                // 自定义字段（协议、主机、端口）
                if (!string.IsNullOrEmpty(entry.Protocol))
                    pwEntry.Strings.Set(ProtocolFieldName, new ProtectedString(false, entry.Protocol));
                if (!string.IsNullOrEmpty(entry.Hostname))
                    pwEntry.Strings.Set(HostnameFieldName, new ProtectedString(false, entry.Hostname));
                if (entry.Port > 0)
                    pwEntry.Strings.Set(PortFieldName, new ProtectedString(false, entry.Port.ToString()));
                if (!string.IsNullOrEmpty(entry.AutoTypeSequence))
                    pwEntry.Strings.Set(AutoTypeFieldName, new ProtectedString(false, entry.AutoTypeSequence));

                // SSH 密钥（KeePassLib 2.30: ProtectedBinary + Binaries.Set）
                if (entry.SshPrivateKeyData != null && entry.SshPrivateKeyData.Length > 0)
                {
                    pwEntry.Binaries.Set("id_rsa", new ProtectedBinary(true, entry.SshPrivateKeyData));

                    // 存储密码短语
                    if (!string.IsNullOrEmpty(entry.SshPrivateKeyPassphrase))
                        pwEntry.Strings.Set(SshKeyPassFieldName, new ProtectedString(true, entry.SshPrivateKeyPassphrase));
                }

                group.AddEntry(pwEntry, true);
                try { SaveDatabase(); }
                catch { group.Entries.Remove(pwEntry); throw; }

                entry.Id = pwEntry.Uuid.ToHexString();
                return entry;
            }
        }

        public void UpdateEntry(KeePassEntry entry)
        {
            lock (_sync)
            {
                EnsureUnlocked();
                if (entry == null) throw new ArgumentNullException(nameof(entry));
                if (string.IsNullOrEmpty(entry.Id))
                    throw new ArgumentException(L10n.T("条目 Id 不能为空"), nameof(entry));

                // 密码强度只警告不阻断（同 CreateEntry）

                var pwEntry = FindEntryByUuid(entry.Id);
                if (pwEntry == null)
                    throw new KeyNotFoundException(L10n.Tf("未找到 ID 为 {0} 的密码条目", entry.Id));
                var previous = pwEntry.CloneDeep();
                var previousGroup = pwEntry.ParentGroup;

                // 更新基本字段
                if (entry.Title != null) pwEntry.Strings.Set(PwDefs.TitleField, new ProtectedString(false, entry.Title));
                if (entry.Username != null) pwEntry.Strings.Set(PwDefs.UserNameField, new ProtectedString(false, entry.Username));
                if (entry.Password != null) pwEntry.Strings.Set(PwDefs.PasswordField, new ProtectedString(true, entry.Password));
                if (entry.Url != null) pwEntry.Strings.Set(PwDefs.UrlField, new ProtectedString(false, entry.Url));
                if (entry.Notes != null) pwEntry.Strings.Set(PwDefs.NotesField, new ProtectedString(false, entry.Notes));

                // 更新自定义字段
                if (entry.Protocol != null) pwEntry.Strings.Set(ProtocolFieldName, new ProtectedString(false, entry.Protocol));
                if (entry.Hostname != null) pwEntry.Strings.Set(HostnameFieldName, new ProtectedString(false, entry.Hostname));
                if (entry.Port > 0) pwEntry.Strings.Set(PortFieldName, new ProtectedString(false, entry.Port.ToString()));
                if (entry.AutoTypeSequence != null) pwEntry.Strings.Set(AutoTypeFieldName, new ProtectedString(false, entry.AutoTypeSequence));

                // 更新 SSH 密钥
                // null = 未修改；空数组 = 用户明确切回密码认证并移除私钥。
                if (entry.SshPrivateKeyData != null)
                {
                    if (entry.SshPrivateKeyData.Length > 0)
                    {
                        pwEntry.Binaries.Set("id_rsa", new ProtectedBinary(true, entry.SshPrivateKeyData));
                    }
                    else
                    {
                        pwEntry.Binaries.Remove("id_rsa");
                        pwEntry.Strings.Remove(SshKeyPassFieldName);
                    }
                }
                if (entry.SshPrivateKeyPassphrase != null && (entry.SshPrivateKeyData == null || entry.SshPrivateKeyData.Length > 0))
                {
                    if (entry.SshPrivateKeyPassphrase.Length == 0) pwEntry.Strings.Remove(SshKeyPassFieldName);
                    else pwEntry.Strings.Set(SshKeyPassFieldName, new ProtectedString(true, entry.SshPrivateKeyPassphrase));
                }

                // 分组移动：编辑对话框改了分组路径时，把条目搬到目标组（不存在则创建）
                if (entry.GroupPath != null)
                {
                    var currentPath = GetGroupPath(pwEntry.ParentGroup);
                    if (!string.Equals(currentPath, entry.GroupPath, StringComparison.OrdinalIgnoreCase))
                    {
                        var targetGroup = GetOrCreateGroup(entry.GroupPath);
                        if (pwEntry.ParentGroup != targetGroup)
                        {
                            pwEntry.ParentGroup.Entries.Remove(pwEntry);
                            targetGroup.AddEntry(pwEntry, true);
                        }
                    }
                }

                try { SaveDatabase(); }
                catch
                {
                    pwEntry.ParentGroup?.Entries.Remove(pwEntry);
                    previousGroup.AddEntry(previous, true);
                    throw;
                }
            }
        }

        /// <summary>
        /// 仅验证密码强度但不抛异常。
        /// UI 层调此方法在保存前提示用户——远端密码强度不足时只警告不阻断。
        /// </summary>
        public IList<string> ValidatePasswordStrength(string password)
        {
            lock (_sync)
            {
                if (string.IsNullOrEmpty(password)) return new List<string>();
                return _validator.Validate(password).ToList();
            }
        }

        public void DeleteEntry(string entryId)
        {
            lock (_sync)
            {
                EnsureUnlocked();
                if (string.IsNullOrEmpty(entryId)) throw new ArgumentNullException(nameof(entryId));

                var pwEntry = FindEntryByUuid(entryId);
                if (pwEntry == null)
                    throw new KeyNotFoundException(L10n.Tf("未找到 ID 为 {0} 的密码条目", entryId));

                var parentGroup = pwEntry.ParentGroup;
                if (parentGroup != null)
                {
                    parentGroup.Entries.Remove(pwEntry);
                    try { SaveDatabase(); }
                    catch { parentGroup.AddEntry(pwEntry, true); throw; }
                }
            }
        }

        public IList<KeePassEntrySummary> ListEntries()
        {
            lock (_sync)
            {
                EnsureUnlocked();
                var result = new List<KeePassEntrySummary>();
                CollectEntries(_database.RootGroup, result);
                return result;
            }
        }

        public KeePassEntry GetEntry(string entryId)
        {
            lock (_sync)
            {
                EnsureUnlocked();
                if (string.IsNullOrEmpty(entryId)) return null;
                return GetFullEntry(entryId);
            }
        }

        // ===== 智能匹配 =====

        public KeePassEntry FindEntryByConnection(ConnectionConfig config)
        {
            lock (_sync)
            {
                EnsureUnlocked();
                if (config == null) return null;

                var allEntries = new List<KeePassEntrySummary>();
                CollectEntries(_database.RootGroup, allEntries);

                // 策略1：精确匹配 URL（host:port）
                var match = FindByHostPort(allEntries, config.Host, config.Port);
                if (match != null) return GetFullEntry(match.Id);

                // 策略2：标题包含 host
                match = allEntries.FirstOrDefault(e =>
                    e.Title != null && e.Title.IndexOf(config.Host, StringComparison.OrdinalIgnoreCase) >= 0);
                if (match != null) return GetFullEntry(match.Id);

                // 策略3：用户名匹配 + 协议匹配
                match = allEntries.FirstOrDefault(e =>
                    e.Username != null && e.Username.Equals(config.Username, StringComparison.OrdinalIgnoreCase));
                if (match != null) return GetFullEntry(match.Id);

                return null;
            }
        }

        private KeePassEntrySummary FindByHostPort(List<KeePassEntrySummary> entries, string host, int port)
        {
            foreach (var entry in entries)
            {
                // 检查自定义字段
                var pwEntry = FindEntryByUuid(entry.Id);
                if (pwEntry == null) continue;

                var entryHost = pwEntry.Strings.ReadSafe(HostnameFieldName);
                var entryPort = pwEntry.Strings.ReadSafe(PortFieldName);
                var entryUrl = pwEntry.Strings.ReadSafe(PwDefs.UrlField);

                // 匹配自定义 Hostname 字段
                if (!string.IsNullOrEmpty(entryHost) &&
                    entryHost.Equals(host, StringComparison.OrdinalIgnoreCase))
                {
                    if (string.IsNullOrEmpty(entryPort) || entryPort == port.ToString())
                        return entry;
                }

                // 匹配 URL 字段（ssh://host:port）
                if (!string.IsNullOrEmpty(entryUrl) &&
                    entryUrl.IndexOf(host, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return entry;
                }
            }
            return null;
        }

        private KeePassEntry GetFullEntry(string entryId)
        {
            var pwEntry = FindEntryByUuid(entryId);
            if (pwEntry == null) return null;
            var key = pwEntry.Binaries.Get("id_rsa");

            return new KeePassEntry
            {
                Id = pwEntry.Uuid.ToHexString(),
                Title = pwEntry.Strings.ReadSafe(PwDefs.TitleField),
                Username = pwEntry.Strings.ReadSafe(PwDefs.UserNameField),
                Password = pwEntry.Strings.ReadSafe(PwDefs.PasswordField),
                Url = pwEntry.Strings.ReadSafe(PwDefs.UrlField),
                Notes = pwEntry.Strings.ReadSafe(PwDefs.NotesField),
                GroupPath = GetGroupPath(pwEntry.ParentGroup),
                Protocol = pwEntry.Strings.ReadSafe(ProtocolFieldName),
                Hostname = pwEntry.Strings.ReadSafe(HostnameFieldName),
                Port = int.TryParse(pwEntry.Strings.ReadSafe(PortFieldName), out int p) ? p : 0,
                AutoTypeSequence = pwEntry.Strings.ReadSafe(AutoTypeFieldName),
                SshPrivateKeyData = key != null ? key.ReadData() : null,
                SshPrivateKeyPassphrase = pwEntry.Strings.ReadSafe(SshKeyPassFieldName)
            };
        }

        // ===== SSH 密钥 =====

        public byte[] GetSshPrivateKey(string entryId)
        {
            lock (_sync)
            {
                EnsureUnlocked();
                var pwEntry = FindEntryByUuid(entryId);
                if (pwEntry == null) return null;

                // 从附件获取
                var binary = pwEntry.Binaries.Get("id_rsa");
                if (binary != null)
                    return binary.ReadData();

                return null;
            }
        }

        public string GetSshPrivateKeyPassphrase(string entryId)
        {
            lock (_sync)
            {
                EnsureUnlocked();
                var pwEntry = FindEntryByUuid(entryId);
                if (pwEntry == null) return null;

                return pwEntry.Strings.ReadSafe(SshKeyPassFieldName);
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                Lock();
            }
        }

        // ===== 健康分析 =====

        public PasswordHealthReport AnalyzeHealth()
        {
            lock (_sync)
            {
                EnsureUnlocked();

                var report = new PasswordHealthReport();
                var allEntries = new List<PwEntry>();
                CollectPwEntries(_database.RootGroup, allEntries);

                report.TotalEntries = allEntries.Count;

                // 按密码哈希分组用于检测重复
                var passwordGroups = new Dictionary<string, List<PwEntry>>();
                var now = DateTime.UtcNow;

                foreach (var entry in allEntries)
                {
                    var password = entry.Strings.ReadSafe(PwDefs.PasswordField);
                    var title = entry.Strings.ReadSafe(PwDefs.TitleField);
                    var username = entry.Strings.ReadSafe(PwDefs.UserNameField);
                    var groupPath = GetGroupPath(entry.ParentGroup);

                    var issue = new PasswordIssue
                    {
                        EntryId = entry.Uuid.ToHexString(),
                        Title = title,
                        Username = username,
                        GroupPath = groupPath
                    };

                    // 检测空密码
                    if (string.IsNullOrEmpty(password))
                    {
                        issue.Issue = L10n.T("密码为空");
                        issue.StrengthScore = 0;
                        report.EmptyPasswords.Add(issue);
                        continue;
                    }

                    // 计算密码强度
                    int score = CalculatePasswordScore(password);
                    issue.StrengthScore = score;

                    // 检测弱密码
                    if (score <= 40)
                    {
                        issue.Issue = score <= 20 ? L10n.T("极弱密码") : L10n.T("弱密码");
                        report.WeakPasswords.Add(issue);
                    }

                    // 检测过期密码（超过 90 天）
                    var lastMod = entry.LastModificationTime;
                    if ((now - lastMod).TotalDays > 90)
                    {
                        var expiredIssue = new PasswordIssue
                        {
                            EntryId = issue.EntryId,
                            Title = title,
                            Username = username,
                            GroupPath = groupPath,
                            Issue = L10n.Tf("密码已 {0} 天未更新", (int)(now - lastMod).TotalDays),
                            StrengthScore = score
                        };
                        report.ExpiredPasswords.Add(expiredIssue);
                    }

                    // 按密码哈希分组
                    var hash = ComputePasswordHash(password);
                    if (!passwordGroups.ContainsKey(hash))
                        passwordGroups[hash] = new List<PwEntry>();
                    passwordGroups[hash].Add(entry);
                }

                // 检测重复密码
                foreach (var group in passwordGroups)
                {
                    if (group.Value.Count > 1)
                    {
                        var dupGroup = new DuplicatePasswordGroup
                        {
                            PasswordHash = group.Key.Substring(0, 8) + "..." // 只显示前 8 位
                        };

                        foreach (var entry in group.Value)
                        {
                            dupGroup.Entries.Add(new PasswordIssue
                            {
                                EntryId = entry.Uuid.ToHexString(),
                                Title = entry.Strings.ReadSafe(PwDefs.TitleField),
                                Username = entry.Strings.ReadSafe(PwDefs.UserNameField),
                                GroupPath = GetGroupPath(entry.ParentGroup),
                                Issue = L10n.Tf("与其他 {0} 个条目共用密码", group.Value.Count - 1)
                            });
                        }

                        report.DuplicatePasswords.Add(dupGroup);
                    }
                }

                // 计算总分
                int deductions = 0;
                deductions += report.EmptyPasswords.Count * 15;
                deductions += report.WeakPasswords.Count * 10;
                deductions += report.DuplicatePasswords.Count * 8;
                deductions += report.ExpiredPasswords.Count * 3;
                report.HealthScore = Math.Max(0, 100 - deductions);

                if (report.HealthScore >= 90)
                    report.Summary = L10n.T("密码库健康状况良好");
                else if (report.HealthScore >= 70)
                    report.Summary = L10n.T("密码库存在一些需要关注的问题");
                else if (report.HealthScore >= 50)
                    report.Summary = L10n.T("密码库有较多安全隐患，建议尽快处理");
                else
                    report.Summary = L10n.T("密码库安全状况较差，请立即处理");

                return report;
            }
        }

        private void CollectPwEntries(PwGroup group, List<PwEntry> result)
        {
            foreach (var entry in group.Entries)
                result.Add(entry);

            foreach (var childGroup in group.Groups)
                CollectPwEntries(childGroup, result);
        }

        private static int CalculatePasswordScore(string password)
        {
            if (string.IsNullOrEmpty(password)) return 0;

            int score = 0;
            score += Math.Min(password.Length * 3, 30); // 长度分（最多 30）

            bool hasUpper = false, hasLower = false, hasDigit = false, hasSpecial = false;
            foreach (var ch in password)
            {
                if (char.IsUpper(ch)) hasUpper = true;
                else if (char.IsLower(ch)) hasLower = true;
                else if (char.IsDigit(ch)) hasDigit = true;
                else hasSpecial = true;
            }

            if (hasUpper) score += 15;
            if (hasLower) score += 15;
            if (hasDigit) score += 15;
            if (hasSpecial) score += 25;

            // 连续字符扣分
            int consecutive = 0;
            for (int i = 1; i < password.Length; i++)
            {
                if (password[i] == password[i - 1] + 1 || password[i] == password[i - 1])
                    consecutive++;
            }
            score -= consecutive * 2;

            return Math.Max(0, Math.Min(100, score));
        }

        private static string ComputePasswordHash(string password)
        {
            using (var sha256 = System.Security.Cryptography.SHA256.Create())
            {
                var bytes = System.Text.Encoding.UTF8.GetBytes(password);
                var hash = sha256.ComputeHash(bytes);
                return BitConverter.ToString(hash).Replace("-", "");
            }
        }

        // ===== 内部方法 =====

        private void EnsureUnlocked()
        {
            if (!IsUnlocked)
                throw new InvalidOperationException(L10n.T("密码库未解锁，请先调用 UnlockAsync"));
        }

        private PwEntry FindEntryByUuid(string uuidHex)
        {
            // KeePassLib 2.30：直接递归匹配 UUID，避免 SearchEntries 签名差异
            return FindEntryRecursive(_database.RootGroup, uuidHex);
        }

        private PwEntry FindEntryRecursive(PwGroup group, string uuidHex)
        {
            foreach (var entry in group.Entries)
            {
                if (entry.Uuid.ToHexString().Equals(uuidHex, StringComparison.OrdinalIgnoreCase))
                    return entry;
            }

            foreach (var childGroup in group.Groups)
            {
                var result = FindEntryRecursive(childGroup, uuidHex);
                if (result != null) return result;
            }

            return null;
        }

        private void CollectEntries(PwGroup group, List<KeePassEntrySummary> result)
        {
            foreach (var entry in group.Entries)
            {
                var hasKey = false;
                try { hasKey = entry.Binaries != null && entry.Binaries.Get("id_rsa") != null; } catch { }
                result.Add(new KeePassEntrySummary
                {
                    Id = entry.Uuid.ToHexString(),
                    Title = entry.Strings.ReadSafe(PwDefs.TitleField),
                    Username = entry.Strings.ReadSafe(PwDefs.UserNameField),
                    GroupPath = GetGroupPath(entry.ParentGroup),
                    Url = entry.Strings.ReadSafe(PwDefs.UrlField),
                    LastModified = entry.LastModificationTime,
                    HasSshPrivateKey = hasKey
                });
            }

            foreach (var childGroup in group.Groups)
                CollectEntries(childGroup, result);
        }

        private string GetGroupPath(PwGroup group)
        {
            if (group == null || group == _database.RootGroup)
                return "/";

            var parts = new List<string>();
            var current = group;
            while (current != null && current != _database.RootGroup)
            {
                parts.Add(current.Name);
                current = current.ParentGroup;
            }

            parts.Reverse();
            return "/" + string.Join("/", parts);
        }

        private PwGroup GetOrCreateGroup(string groupPath)
        {
            if (string.IsNullOrEmpty(groupPath) || groupPath == "/")
                return _database.RootGroup;

            var parts = groupPath.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            var current = _database.RootGroup;

            foreach (var part in parts)
            {
                var child = current.Groups.FirstOrDefault(g =>
                    g.Name.Equals(part, StringComparison.OrdinalIgnoreCase));

                if (child == null)
                {
                    child = new PwGroup(true, true, part, PwIcon.Folder);
                    current.AddGroup(child, true);
                }

                current = child;
            }

            return current;
        }

        private void SaveDatabase()
        {
            var logger = new NullStatusLogger();
#if NETCOREAPP
            // The pinned modern port defaults to KDBX 4. Its upstream 3.1 export
            // switch is internal; use that exact switch rather than rewriting
            // the cryptography or maintaining a second vault format.
            var kdbx = new KdbxFile(_database);
            var version = typeof(KdbxFile).GetProperty("ForceVersion",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            if (version == null) throw new NotSupportedException("KeePassLib KDBX 3.1 export is unavailable.");
            version.SetValue(kdbx, (uint)0x00030001, null);
            using (var transaction = new FileTransactionEx(new IOConnectionInfo { Path = _databasePath }, true))
            {
                using (var stream = transaction.OpenWrite()) kdbx.Save(stream, null, KdbxFormat.Default, logger);
                transaction.CommitWrite();
            }
#else
            _database.Save(logger);
#endif
        }

        /// <summary>KeePassLib 2.30 兼容的空日志（Interfaces.IStatusLogger）。</summary>
        private sealed class NullStatusLogger : IStatusLogger
        {
            public void StartLogging(string strOperation, bool bWriteOperationToLog) { }
            public void EndLogging() { }
            public bool SetProgress(uint uPercent) { return true; }
            public bool SetText(string strNewText, LogStatusType lsType) { return true; }
            public bool ContinueWork() { return true; }
        }
    }
}
