using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Timers;
using Gdterm.Security.Models;
using Gdterm.Core;

namespace Gdterm.Security
{
    /// <summary>
    /// 安全管理器实现——闲时锁定、手动锁定/解锁、主密码哈希存储
    /// 主密码在解锁期间保留在内存中，用于传递给 KeePass 解锁
    /// 锁定时立即清除明文
    /// </summary>
    public class SecurityManager : ISecurityManager
    {
        private static readonly TimeSpan MaxIdleTimeout = TimeSpan.FromMinutes(30);

        private readonly Timer _idleTimer;
        private DateTime _lastActivity;
        /// <summary>PBKDF2 默认迭代（finding-03；与便携 U 盘弱密码抗撞库对齐）</summary>
        public const int DefaultPbkdf2Iterations = 100000;

        private MasterPasswordConfig _passwordConfig;
        private string _masterPassword; // 解锁时保留在内存，锁定时清除
        private bool _disposed;
        private readonly object _passwordSync = new object();
        private bool _changingPassword;

        /// <summary>解锁时若从旧 SHA256 升级为 PBKDF2，为 true，组合根应落盘新配置后清零</summary>
        public bool PasswordConfigUpgraded { get; set; }

        public bool IsLocked { get; private set; } = true;

        /// <summary>
        /// 闲时超时时间，硬上限 30 分钟
        /// </summary>
        public TimeSpan IdleTimeout
        {
            get => TimeSpan.FromMilliseconds(_idleTimer.Interval);
            set
            {
                // 硬上限 30 分钟
                if (value > MaxIdleTimeout) value = MaxIdleTimeout;
                if (value < TimeSpan.FromSeconds(30)) value = TimeSpan.FromSeconds(30);
                _idleTimer.Interval = value.TotalMilliseconds;
            }
        }

        public event EventHandler<LockStateChangedEventArgs> LockStateChanged;

        /// <param name="idleTimeout">闲时超时时间（默认 5 分钟，最大 30 分钟）</param>
        /// <param name="passwordConfig">已保存的主密码配置（null 表示首次使用）</param>
        public SecurityManager(TimeSpan? idleTimeout = null, MasterPasswordConfig passwordConfig = null)
        {
            _passwordConfig = passwordConfig;
            _lastActivity = DateTime.UtcNow;

            _idleTimer = new Timer();
            // 应用硬上限
            var timeout = idleTimeout ?? TimeSpan.FromMinutes(5);
            if (timeout > MaxIdleTimeout) timeout = MaxIdleTimeout;
            _idleTimer.Interval = timeout.TotalMilliseconds;
            _idleTimer.AutoReset = true;
            _idleTimer.Elapsed += OnIdleTimerElapsed;
            _idleTimer.Start();
        }

        public void ResetIdleTimer()
        {
            _lastActivity = DateTime.UtcNow;
        }

        public void LockNow()
        {
            Lock("manual");
        }

        private void Lock(string reason)
        {
            bool changed;
            lock (_passwordSync)
            {
                changed = !IsLocked;
                IsLocked = true;
                _masterPassword = null;
            }
            if (changed) OnLockStateChanged(new LockStateChangedEventArgs(true, reason));
        }

        public bool Unlock(string masterPassword)
        {
            lock (_passwordSync)
            {
                if (_disposed || _changingPassword) return false;
                if (string.IsNullOrEmpty(masterPassword))
                    return false;

                // 如果没有设置过主密码，首次解锁即设置
                if (_passwordConfig == null)
                {
                    SetMasterPassword(null, masterPassword);
                    _masterPassword = masterPassword;
                    IsLocked = false;
                    OnLockStateChanged(new LockStateChangedEventArgs(false, "unlock"));
                    return true;
                }

                // 验证密码（含旧版 SHA256 → PBKDF2 透明升级）
                if (VerifyPassword(masterPassword, _passwordConfig))
                {
                    if (_passwordConfig != null && _passwordConfig.IsLegacySha256)
                    {
                        // finding-03：成功验证旧哈希后立刻升级为 PBKDF2（不重验强度，避免弱密码无法迁移）
                        ApplyPbkdf2Hash(masterPassword);
                        PasswordConfigUpgraded = true;
                    }

                    _masterPassword = masterPassword;
                    IsLocked = false;
                    OnLockStateChanged(new LockStateChangedEventArgs(false, "unlock"));
                    return true;
                }

                return false;
            }
        }

        public void SetMasterPassword(string oldPassword, string newPassword)
        {
            ChangeMasterPassword(oldPassword, newPassword, null);
        }

        public void ChangeMasterPassword(string oldPassword, string newPassword, Action<MasterPasswordConfig> persist)
        {
            lock (_passwordSync)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(SecurityManager));
                if (_changingPassword) throw new InvalidOperationException("A password change is already in progress.");
                // 如果已设置主密码，需要验证旧密码
                if (_passwordConfig != null)
                {
                    if (string.IsNullOrEmpty(oldPassword))
                        throw new ArgumentException(L10n.T("必须提供旧密码"));

                    if (!VerifyPassword(oldPassword, _passwordConfig))
                        throw new ArgumentException(L10n.T("旧密码不正确"));
                }

                // 校验新密码强度
                var violations = ValidatePasswordStrength(newPassword);
                if (violations.Count > 0)
                    throw new WeakPasswordException(violations);

                _changingPassword = true;
            }
            try
            {
                var candidate = CreatePasswordConfig(newPassword);
                persist?.Invoke(candidate);
                lock (_passwordSync)
                {
                    _passwordConfig = candidate;
                    if (!_disposed && !IsLocked) _masterPassword = newPassword;
                    PasswordConfigUpgraded = false;
                }
            }
            finally { lock (_passwordSync) _changingPassword = false; }
        }

        /// <summary>写入 PBKDF2 哈希（不校验强度；迁移/SetMasterPassword 共用）</summary>
        private void ApplyPbkdf2Hash(string password)
        {
            _passwordConfig = CreatePasswordConfig(password);
        }

        /// <summary>Hash a password for storage; this does not authenticate or unlock a session.</summary>
        public static MasterPasswordConfig CreatePasswordConfig(string password)
        {
            if (string.IsNullOrEmpty(password)) throw new ArgumentException(nameof(password));
            var salt = GenerateSalt();
            var hash = HashPasswordPbkdf2(password, salt, DefaultPbkdf2Iterations);
            return new MasterPasswordConfig
            {
                PasswordHash = Convert.ToBase64String(hash),
                Salt = Convert.ToBase64String(salt),
                Algorithm = "pbkdf2",
                Iterations = DefaultPbkdf2Iterations,
                LastChanged = DateTime.UtcNow
            };
        }

        /// <summary>
        /// 获取主密码明文（仅用于传递给 KeePass 解锁）
        /// 已锁定时返回 null
        /// </summary>
        public string GetMasterPassword()
        {
            lock (_passwordSync) return IsLocked || _disposed ? null : _masterPassword;
        }

        /// <summary>
        /// 获取当前主密码配置（用于持久化保存哈希+盐）
        /// </summary>
        public MasterPasswordConfig GetPasswordConfig()
        {
            return _passwordConfig;
        }

        /// <summary>
        /// 验证主密码是否正确（不改变锁定状态）
        /// 用于凭据管理等敏感操作的二次验证
        /// </summary>
        public bool VerifyMasterPassword(string password)
        {
            if (string.IsNullOrEmpty(password) || _passwordConfig == null)
                return false;

            return VerifyPassword(password, _passwordConfig);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            lock (_passwordSync) { _masterPassword = null; IsLocked = true; }
            _idleTimer?.Stop();
            _idleTimer?.Dispose();
        }

        private void OnIdleTimerElapsed(object sender, ElapsedEventArgs e)
        {
            if (IsLocked) return;

            var idleTime = DateTime.UtcNow - _lastActivity;
            if (idleTime >= IdleTimeout)
            {
                Lock("idle");
            }
        }

        private void OnLockStateChanged(LockStateChangedEventArgs e)
        {
            LockStateChanged?.Invoke(this, e);
        }

        private static bool VerifyPassword(string password, MasterPasswordConfig config)
        {
            if (config == null || string.IsNullOrEmpty(config.PasswordHash) || string.IsNullOrEmpty(config.Salt))
                return false;

            var salt = Convert.FromBase64String(config.Salt);
            var expectedHash = Convert.FromBase64String(config.PasswordHash);
            byte[] actualHash;

            if (config.IsLegacySha256)
            {
                // 旧版：单次 SHA256(salt‖password)，仅用于迁移读路径
                actualHash = HashPasswordLegacySha256(password, salt);
            }
            else
            {
                var iterations = config.Iterations > 0 ? config.Iterations : DefaultPbkdf2Iterations;
                actualHash = HashPasswordPbkdf2(password, salt, iterations);
            }

            return ConstantTimeEquals(expectedHash, actualHash);
        }

        /// <summary>PBKDF2-HMAC-SHA256（finding-03）</summary>
        private static byte[] HashPasswordPbkdf2(string password, byte[] salt, int iterations)
        {
            using (var derive = new Rfc2898DeriveBytes(password, salt, iterations))
            {
                return derive.GetBytes(32);
            }
        }

        /// <summary>旧版单次 SHA256，仅兼容已有 master-password.json</summary>
        private static byte[] HashPasswordLegacySha256(string password, byte[] salt)
        {
            using (var sha256 = SHA256.Create())
            {
                var passwordBytes = Encoding.UTF8.GetBytes(password);
                var combined = new byte[salt.Length + passwordBytes.Length];
                Buffer.BlockCopy(salt, 0, combined, 0, salt.Length);
                Buffer.BlockCopy(passwordBytes, 0, combined, salt.Length, passwordBytes.Length);
                return sha256.ComputeHash(combined);
            }
        }

        private static byte[] GenerateSalt()
        {
            var salt = new byte[32];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(salt);
            }
            return salt;
        }

        private static bool ConstantTimeEquals(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;

            var result = 0;
            for (int i = 0; i < a.Length; i++)
            {
                result |= a[i] ^ b[i];
            }
            return result == 0;
        }

        public static IList<string> ValidatePasswordStrength(string password)
        {
            var violations = new List<string>();

            if (string.IsNullOrEmpty(password))
            {
                violations.Add(L10n.T("密码不能为空"));
                return violations;
            }

            if (password.Length < 12)
                violations.Add(L10n.T("密码长度不得少于12个字符"));

            if (!password.Any(char.IsUpper))
                violations.Add(L10n.T("密码必须包含至少一个大写字母"));

            if (!password.Any(char.IsLower))
                violations.Add(L10n.T("密码必须包含至少一个小写字母"));

            if (!password.Any(char.IsDigit))
                violations.Add(L10n.T("密码必须包含至少一个数字"));

            if (!password.Any(ch => !char.IsLetterOrDigit(ch)))
                violations.Add(L10n.T("密码必须包含至少一个特殊字符"));

            return violations;
        }
    }

    /// <summary>
    /// 密码强度不足异常
    /// </summary>
    public class WeakPasswordException : Exception
    {
        public IList<string> Violations { get; set; }

        public WeakPasswordException(IList<string> violations)
            : base(L10n.Tf("密码强度不足，违反 {0} 条规则", violations.Count))
        {
            Violations = violations;
        }
    }
}
