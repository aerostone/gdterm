using Gdterm.UI.Diagnostics;
using System;
using System.Linq;
using System.Threading.Tasks;
using Gdterm.Core;
using Gdterm.Core.Security;
using Gdterm.Tools;
using Gdterm.Tools.Modules;

namespace Gdterm.UI.Tools
{
    internal static class TimeSyncToolPanel
    {
        /// <summary>finding-05 共用后台执行骨架（同 NetworkScannerTool.RunBackground）。</summary>
        private static void RunBackground<T>(
            System.Windows.Forms.RichTextBox output,
            System.Windows.Forms.Label status,
            Func<T> work,
            Func<T, string> render)
        {
            var root = output.Parent as System.Windows.Forms.Control;
            Action setRunning = () => { status.Text = L10n.T("执行中..."); status.ForeColor = GdtermColorTable.Warning; };
            if (root != null && root.IsHandleCreated) root.BeginInvoke(setRunning); else setRunning();

            Task.Run(() =>
            {
                try
                {
                    var doneText = render(work());
                    SetStatus(root, status, doneText, GdtermColorTable.Success);
                }
                catch (Exception ex)
                {
                    ToolPanelHelper.AppendLine(output, L10n.T("失败: ") + ex.Message);
                    SetStatus(root, status, L10n.T("失败: ") + ex.Message, GdtermColorTable.Danger);
                }
            });
        }

        private static void SetStatus(System.Windows.Forms.Control root, System.Windows.Forms.Label status, string text, System.Drawing.Color color)
        {
            Action ui = () => { status.Text = text; status.ForeColor = color; };
            if (root != null && root.IsHandleCreated) root.BeginInvoke(ui); else ui();
        }

        public static System.Windows.Forms.Control Create(TimeSyncTool tool)
        {
            return ToolPanelHelper.CreateActionPanel(
                tool.DisplayName,
                L10n.T("输入 NTP 服务器后点执行；空则用默认阿里云 NTP。远程需先绑定 SSH 会话。"),
                null,
                (inputs, output, status) =>
                {
                    var ntp = string.IsNullOrWhiteSpace(inputs[0].Text) || inputs[0].Text.StartsWith(L10n.T("目标"))
                        ? "ntp.aliyun.com" : inputs[0].Text.Trim();
                    // SEC-01: 入口处提前拒绝非法 NTP 服务器名
                    try { ShellArgument.ValidateNtpServer(ntp); }
                    catch (ArgumentException ex)
                    {
                        status.Text = L10n.T("无效 NTP 服务器");
                        ToolPanelHelper.AppendLine(output, L10n.T("错误: ") + ex.Message);
                        return;
                    }
                    // finding-05：w32tm/远程 SSH 同步可能耗时，后台执行防 UI 冻结
                    RunBackground(output, status, () =>
                    {
                        var local = tool.SyncLocalTime(ntp);
                        ToolPanelHelper.AppendLine(output, L10n.T("[本地] exit=") + local.ExitCode + " " + local.Stdout + local.Stderr);
                        if (tool.HasRemoteSession)
                        {
                            var remote = tool.SyncRemoteTime(ntp);
                            ToolPanelHelper.AppendLine(output, L10n.T("[远程] exit=") + remote.ExitCode + " " + remote.Stdout + remote.Stderr);
                        }
                        return true;
                    }, _ => L10n.T("完成"));
                });
        }

    }
}
