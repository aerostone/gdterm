using System;
using System.Windows.Forms;
using Gdterm.Core;
using Gdterm.Security;
using Gdterm.Terminal;
using Gdterm.Terminal.Transfer;
using Gdterm.UI.Diagnostics;

namespace Gdterm.UI.Controls
{
    public partial class TerminalControl
    {
        private void RequestPortableDownload()
        {
            var ssh = _session as TerminalSession;
            if (_disposed || ssh == null || !ssh.IsConnected || ssh.IsZmodemReceiving || _sendingPaste || _zmodemDialogOpen) return;
            string path;
            _zmodemDialogOpen = true;
            try
            {
                using (var dialog = CreatePortableDownloadDialog())
                    path = dialog.ShowDialog(FindForm()) == DialogResult.OK ? dialog.Value : null;
            }
            catch (Exception ex) { DiagLog.Swallowed("TerminalControl.PortableDownloadPrompt", ex); return; }
            finally { _zmodemDialogOpen = false; }
            if (_disposed || !ReferenceEquals(_session, ssh) || !ssh.IsConnected) return;
            // A real sender may have requested a download while the modal path prompt was open.
            if (ssh.IsZmodemReceivePending) { RequestZmodemReceiveCore(ssh, true); return; }
            if (path == null || ssh.IsZmodemReceiving || _sendingPaste) return;
            try
            {
                TrySendInput(PortableDownloadCommand.Build(path), isCommandLine: true, source: InputSource.Programmatic);
                // The existing ZRQINIT handler owns the directory choice, progress and cancellation.
            }
            catch (Exception ex)
            {
                DiagLog.Swallowed("TerminalControl.PortableDownload", ex);
                MessageBox.Show(FindForm(), ex.Message, L10n.T("下载远端文件（免安装）"),
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private static TextPromptDialog CreatePortableDownloadDialog()
        {
            return new TextPromptDialog(L10n.T("下载远端文件（免安装）"),
                L10n.T("远端文件路径（不加引号）："), "",
                L10n.T("普通 shell 空提示符；需 sz 或 Python 3。"));
        }
    }
}
