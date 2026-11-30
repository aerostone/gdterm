using System;
using System.Collections.Generic;
using System.Windows.Forms;
using Gdterm.ApplicationServices;
using Gdterm.Core;
using Gdterm.KeePass;

namespace Gdterm.UI.Platform
{
    public sealed class WindowsAutoType
    {
        private readonly IKeePassService vault;
        public WindowsAutoType(IKeePassService vault) { this.vault = vault ?? throw new ArgumentNullException(nameof(vault)); }
        public void Perform(string entryId, string customSequence = null)
        {
            var entry = vault.GetEntry(entryId);
            if (entry == null) throw new KeyNotFoundException(L10n.Tf("未找到 ID 为 {0} 的密码条目", entryId));
            try { SendKeys.SendWait(AutoTypeSequence.Build(entry, customSequence)); }
            finally
            {
                entry.Password = null; entry.SshPrivateKeyPassphrase = null;
                if (entry.SshPrivateKeyData != null) Array.Clear(entry.SshPrivateKeyData, 0, entry.SshPrivateKeyData.Length);
            }
        }
    }
}
