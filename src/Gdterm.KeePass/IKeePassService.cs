using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Gdterm.Core.Models;
using Gdterm.KeePass.Models;

namespace Gdterm.KeePass
{
    /// <summary>
    /// KeePass 密码库服务接口——提供密码库解锁、条目管理、凭据获取、智能匹配能力
    /// </summary>
    public interface IKeePassService : IDisposable
    {
        /// <summary>
        /// 解锁密码库
        /// </summary>
        Task<bool> UnlockAsync(string masterPassword);

        /// <summary>
        /// 确保密码库存在并解锁；不存在时用主密码自动创建。
        /// 首次使用向导与启动后首次连接都用它初始化 kdbx。
        /// </summary>
        Task<bool> EnsureDatabaseAsync(string masterPassword);

        /// <summary>
        /// 修改密码库主密码：用 oldPw 解锁已存在 kdbx，再用 newPw 重新加密并保存。
        /// 同步调用方负责更新 SecurityManager 的主密码哈希与 master-password.ini。
        /// </summary>
        /// <returns>true 成功（旧密码错误或 kdbx 损坏返回 false）</returns>
        Task<bool> ChangeMasterPasswordAsync(string oldMasterPassword, string newMasterPassword);

        /// <summary>
        /// 锁定密码库，清除内存中的明文
        /// </summary>
        void Lock();

        /// <summary>
        /// 是否已解锁
        /// </summary>
        bool IsUnlocked { get; }

        /// <summary>
        /// 根据 CredentialRefId 获取凭据
        /// </summary>
        CredentialPayload GetCredential(string credentialRefId);

        /// <summary>
        /// 创建密码条目
        /// </summary>
        KeePassEntry CreateEntry(KeePassEntry entry);

        /// <summary>
        /// 更新密码条目
        /// </summary>
        void UpdateEntry(KeePassEntry entry);

        /// <summary>
        /// 仅验证密码强度但不抛异常——返回违反的规则列表（空列表表示通过）。
        /// 用于 UI 层在创建/更新条目前警告用户：远端密码强度不足时可能远端策略限制，
        /// 本地只提示不阻断、交由用户决定是否仍保存。
        /// </summary>
        /// <param name="password">待验证的密码（空字符串跳过，返回空列表）</param>
        IList<string> ValidatePasswordStrength(string password);

        /// <summary>
        /// 删除密码条目
        /// </summary>
        void DeleteEntry(string entryId);

        /// <summary>
        /// 列出所有条目（不含密码明文）
        /// </summary>
        IList<KeePassEntrySummary> ListEntries();

        /// <summary>
        /// 按 Id 读取完整条目（含密码与密钥元数据，仅在已解锁时可用）
        /// </summary>
        KeePassEntry GetEntry(string entryId);

        // ===== 智能匹配 =====

        /// <summary>
        /// 根据连接配置智能匹配 KeePass 条目
        /// 匹配规则：URL（host:port）> 标题（包含 host）> 备注（包含 host）
        /// </summary>
        /// <param name="config">连接配置</param>
        /// <returns>匹配的条目（含凭据），未匹配返回 null</returns>
        KeePassEntry FindEntryByConnection(ConnectionConfig config);

        // ===== SSH 密钥 =====

        /// <summary>
        /// 获取 SSH 私钥数据（PEM 格式）
        /// </summary>
        /// <param name="entryId">条目 ID</param>
        /// <returns>私钥字节数组，无私钥返回 null</returns>
        byte[] GetSshPrivateKey(string entryId);

        /// <summary>
        /// 获取 SSH 私钥密码短语
        /// </summary>
        string GetSshPrivateKeyPassphrase(string entryId);

        /// <summary>
        /// 分析密码库健康状况
        /// 检测：弱密码、重复密码、空密码、过期密码
        /// </summary>
        PasswordHealthReport AnalyzeHealth();
    }
}
