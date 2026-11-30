using System;
using System.Threading.Tasks;
using System.Windows.Forms;
using Gdterm.Core;
using Gdterm.Logging;
using Gdterm.Security;
using Gdterm.UI.Controls;
using Gdterm.UI.Diagnostics;

namespace Gdterm.UI.Services
{
    public static partial class DangerousCommandPrompt
    {
        public static bool Confirm(IWin32Window owner, CommandGate gate, string text,
            InputSource source, IAuditLogger audit, string host)
        {
            return ConfirmAsync(decision =>
            {
                using (var dialog = new DangerousCommandDialog(decision))
                {
                    dialog.ShowDialog(owner);
                    return Task.FromResult(new Answer {
                        Confirmed = dialog.IsConfirmed,
                        SessionRules = dialog.SessionExemptRequested ? dialog.ExemptRuleIds : null,
                        PermanentRules = dialog.PermanentExemptRequested ? dialog.ExemptRuleIds : null
                    });
                }
            }, message =>
            {
                try { MessageBox.Show(owner, message, L10n.T("安全拦截"), MessageBoxButtons.OK, MessageBoxIcon.Warning); }
                catch (Exception ex) { DiagLog.Swallowed("DangerousCommandPrompt.ShowFailClosed", ex); }
            }, DiagLog.Swallowed, gate, text, source, audit, host).GetAwaiter().GetResult();
        }
    }
}
