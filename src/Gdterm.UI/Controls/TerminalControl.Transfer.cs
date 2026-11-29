using System;
using System.Threading.Tasks;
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
        private SessionFileTransfer _activeFileTransfer;
        private bool _activeTransferCanResume;
        private async void RequestSessionTransfer(SessionTransferOperation operation)
        {
            var ssh = _session as TerminalSession;
            if (_disposed || ssh == null || !ssh.IsConnected || ssh.IsZmodemReceiving || _sendingPaste || _zmodemDialogOpen || _activeFileTransfer != null) return;
            SessionTransferRequest request;
            using (var dialog = new SessionTransferDialog(operation))
            {
                _zmodemDialogOpen = true;
                try
                {
                    if (dialog.ShowDialog(FindForm()) != DialogResult.OK)
                    {
                        if (dialog.AuthenticateSudo && ReferenceEquals(_session, ssh) && ssh.IsConnected)
                        {
                            if (IsSessionRecording || IsMacroRecording)
                                MessageBox.Show(FindForm(), L10n.T("请先停止会话录制和宏录制，再验证 sudo，避免密码按键被录入。"));
                            else TrySendInput("sudo -v\r", isCommandLine: true, source: InputSource.Programmatic);
                        }
                        return;
                    }
                    request = dialog.Request;
                }
                finally { _zmodemDialogOpen = false; }
            }
            if (_disposed || !ReferenceEquals(_session, ssh) || !ssh.IsConnected || ssh.IsZmodemReceiving) return;
            if (operation == SessionTransferOperation.Command && !ConfirmDangerousCommand(request.Command, InputSource.Programmatic)) return;
            if (_disposed || !ReferenceEquals(_session, ssh) || !ssh.IsConnected || ssh.IsZmodemReceiving) return;
            SessionFileTransfer transfer = null;
            TransferProgressDialog progress = null;
            try
            {
                transfer = ssh.PrepareFileTransfer(); _activeFileTransfer = transfer;
                _activeTransferCanResume = operation != SessionTransferOperation.Command;
                if (!TrySendInput(transfer.LaunchCommand(request.UseSudo), isCommandLine: true, source: InputSource.Programmatic)) return;
                progress = new TransferProgressDialog(L10n.T("当前 SSH 会话传输"));
                var progressDialog = progress;
                progress.CancelRequested += (s, e) => transfer.Cancel(false);
                transfer.Progress += (s, e) => progressDialog.Report(e.Bytes, e.Total, e.Path + (e.Resumed > 0 ? L10n.Tf("（已续传 {0} 字节）", e.Resumed) : ""));
                progress.Show(FindForm());
                var result = await transfer.RunAsync(request, context =>
                {
                    if (_disposed || !IsHandleCreated) return false;
                    return (bool)Invoke(new Func<bool>(() =>
                    {
                        if (_disposed || !ReferenceEquals(_session, ssh) || !ssh.IsConnected) return false;
                        string destination = operation == SessionTransferOperation.Upload ? request.RemotePath : request.LocalDirectory;
                        string details = operation == SessionTransferOperation.Upload ? string.Join("\r\n", request.LocalPaths) : request.RemotePath;
                        if (operation == SessionTransferOperation.Command) details = request.Command;
                        if (request.UseSudo) details += "\r\n" + L10n.T("使用 sudo 权限（仅本次操作）");
                        return MessageBox.Show(FindForm(), context + "\r\n\r\n" + details + "\r\n\r\n" + L10n.T("目标位置：") + destination,
                            L10n.T("确认当前远端位置"), MessageBoxButtons.OKCancel, MessageBoxIcon.Information) == DialogResult.OK;
                    }));
                });
                string message = result.Context + "\r\n" + string.Join("\r\n", result.SavedPaths);
                if (operation == SessionTransferOperation.Command) message += "\r\n" + L10n.Tf("命令退出码：{0}", result.CommandExitCode);
                bool success = operation != SessionTransferOperation.Command || result.CommandExitCode == 0;
                string last = result.SavedPaths.Count == 0 ? request.RemotePath : result.SavedPaths[result.SavedPaths.Count - 1];
                progress.Complete(success, (operation == SessionTransferOperation.Command ? L10n.Tf("命令退出码：{0}", result.CommandExitCode) + " — " : "") + last);
                foreach (string saved in result.SavedPaths) TransferCenterPanel.Record(result.Context + " → " + saved);
                if (operation == SessionTransferOperation.Command) TransferCenterPanel.Record(message);
            }
            catch (OperationCanceledException)
            {
                if (progress != null)
                {
                    string stopped = operation == SessionTransferOperation.Command ? L10n.T("命令已取消，未完成的输出文件已清理。") :
                        transfer != null && transfer.KeepsPartialOnCancel ? L10n.T("已暂停；部分文件已保留，可在相同主机和目录重试续传。") :
                        L10n.T("已取消；未完成文件已清理。已完成文件保留。" );
                    progress.Complete(false, stopped, true);
                }
            }
            catch (Exception ex)
            {
                DiagLog.Swallowed("TerminalControl.SessionTransfer", ex);
                if (progress != null) progress.Complete(false, ex.Message);
                else if (!_disposed) MessageBox.Show(FindForm(), ex.Message, L10n.T("传输失败"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                if (transfer != null) ssh.FinishFileTransfer(transfer);
                _activeFileTransfer = null;
                _activeTransferCanResume = false;
            }
        }
        private void OnZmodemSendRequested(object sender, EventArgs args)
        {
            var ssh = sender as TerminalSession;
            if (_disposed || !IsHandleCreated) return;
            try { BeginInvoke(new Action(() => SelectZmodemFiles(ssh))); }
            catch (InvalidOperationException) { }
        }
        private void RequestRzUpload()
        {
            var ssh = _session as TerminalSession;
            if (_disposed || ssh == null || !ssh.IsConnected || ssh.IsZmodemReceiving || _zmodemDialogOpen || _activeFileTransfer != null) return;
            TrySendInput("rz -b\r", isCommandLine: true, source: InputSource.Programmatic);
        }
        private void SelectZmodemFiles(TerminalSession ssh)
        {
            if (_disposed || !ReferenceEquals(_session, ssh) || !ssh.IsConnected || !ssh.IsZmodemSendPending || _zmodemDialogOpen) return;
            _zmodemDialogOpen = true;
            try
            {
                using (var dialog = new OpenFileDialog { Title = L10n.T("选择上传到当前远端的文件"), Multiselect = true, CheckFileExists = true, RestoreDirectory = true })
                {
                    if (dialog.ShowDialog(FindForm()) != DialogResult.OK) { ssh.CancelZmodemReceive(); return; }
                    if (!_disposed && ReferenceEquals(_session, ssh) && ssh.IsConnected && ssh.IsZmodemSendPending) ssh.StartZmodemSend(dialog.FileNames);
                }
            }
            catch (Exception ex) { CancelZmodemReceive(ssh); DiagLog.Swallowed("TerminalControl.ZmodemSend", ex); }
            finally { _zmodemDialogOpen = false; }
        }
    }
}
