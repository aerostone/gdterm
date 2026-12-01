using System;
using Gdterm.Core;

namespace Gdterm.Security.Otp
{
    /// <summary>
    /// 一条 OTP 凭据（支持 TOTP 和 HOTP）。Secret 为 Base32 明文（内存态）；
    /// 落盘由 OtpStoreJson 的 protector 处理（gdo2: 认证加密）。
    /// </summary>
    public sealed class OtpEntry
    {
        public string Id { get; set; }
        /// <summary>发行方（如 GitHub、某云平台）。</summary>
        public string Issuer { get; set; }
        /// <summary>账户名（如 user@example.com）。</summary>
        public string Account { get; set; }
        /// <summary>Base32 密钥。</summary>
        public string Secret { get; set; }
        /// <summary>动态码位数（6-8）。</summary>
        public int Digits { get; set; }
        /// <summary>TOTP 周期秒数（常用 30）。</summary>
        public int Period { get; set; }
        public OtpAlgorithm Algorithm { get; set; }
        /// <summary>false = HOTP（Counter 手动推进）。</summary>
        public bool IsTotp { get; set; }
        public long Counter { get; set; }

        /// <summary>展示名：发行方 + 账户（缺省项省略）。</summary>
        public string Title
        {
            get
            {
                if (string.IsNullOrEmpty(Issuer)) return Account ?? "";
                if (string.IsNullOrEmpty(Account)) return Issuer;
                return Issuer + " " + Account;
            }
        }

        /// <summary>当前（或指定时刻）的动态码。Secret 未解密（gdo1/gdo2 前缀）时返回 null。</summary>
        public string CodeAt(DateTimeOffset? atUtc = null)
        {
            if (string.IsNullOrEmpty(Secret)) return null;
            if (OtpSecretProtection.IsProtected(Secret)) return null; // 未解锁
            try
            {
                if (IsTotp)
                    return OtpGenerator.Totp(Secret, atUtc, Period, Digits, Algorithm);
                return OtpGenerator.Hotp(Base32.Decode(Secret), Counter, Digits, Algorithm);
            }
            catch
            {
                return null; // 密钥损坏
            }
        }

        public void Validate()
        {
            if (Digits < 6 || Digits > 8 || Period < 1 || Period > 300 || Counter < 0 || !Enum.IsDefined(typeof(OtpAlgorithm), Algorithm))
                throw new FormatException(L10n.T("OTP 参数无效"));
            if (OtpSecretProtection.IsProtected(Secret)) return;
            if (string.IsNullOrWhiteSpace(Secret) || Base32.Decode(Secret).Length < 10)
                throw new FormatException(L10n.T("密钥太短（Base32 解码后需 ≥10 字节，常见为 20）"));
        }

        public static OtpEntry FromInput(string input, string issuer, string account, string digits, string period)
        {
            string text = (input ?? "").Trim();
            var entry = text.StartsWith("otpauth://", StringComparison.OrdinalIgnoreCase)
                ? FromUri(OtpAuthUri.Parse(text)) : new OtpEntry { Secret = text, IsTotp = true, Algorithm = OtpAlgorithm.Sha1 };
            if (!int.TryParse(digits, out int parsedDigits) || !int.TryParse(period, out int parsedPeriod))
                throw new FormatException(L10n.T("OTP 参数无效"));
            entry.Issuer = issuer; entry.Account = account; entry.Digits = parsedDigits; entry.Period = parsedPeriod;
            if (string.IsNullOrWhiteSpace(entry.Title)) throw new FormatException(L10n.T("请填写发行方或账户（至少一项），便于日后识别。"));
            if (OtpSecretProtection.IsProtected(entry.Secret)) throw new FormatException(L10n.T("OTP 参数无效"));
            entry.Validate(); return entry;
        }

        /// <summary>从解析后的 otpauth URI 建条目（Id 由 store 分配）。</summary>
        public static OtpEntry FromUri(OtpAuthUri uri)
        {
            if (uri == null) throw new ArgumentNullException(nameof(uri));
            return new OtpEntry
            {
                Issuer = uri.Issuer,
                Account = uri.Account,
                Secret = uri.Secret,
                Digits = uri.Digits,
                Period = uri.Period,
                Algorithm = uri.Algorithm,
                IsTotp = uri.Type != "hotp",
                Counter = uri.Counter ?? 0
            };
        }
    }
}
