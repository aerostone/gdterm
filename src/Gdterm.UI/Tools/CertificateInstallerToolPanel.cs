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
    internal static class CertificateInstallerToolPanel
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

        public static System.Windows.Forms.Control Create(CertificateInstallerTool tool)
        {
            return ToolPanelHelper.CreateActionPanel(
                tool.DisplayName,
                L10n.T("输入本地证书路径；勾选远程需先绑定 SSH。默认安装到本机受信任根。"),
                null,
                (inputs, output, status) =>
                {
                    var path = (inputs[0].Text ?? "").Trim();
                    if (string.IsNullOrEmpty(path) || path.StartsWith(L10n.T("目标")))
                    {
                        status.Text = L10n.T("请输入证书路径");
                        return;
                    }
                    // finding-05：certutil 外部进程 + 远程 SSH 可能耗时，后台执行防 UI 冻结
                    RunBackground(output, status, () =>
                    {
                        var local = tool.InstallLocal(path, true);
                        ToolPanelHelper.AppendLine(output, L10n.T("[本地] ") + (local.Stdout ?? "") + (local.Stderr ?? ""));
                        if (tool.HasRemoteSession)
                        {
                            var remote = tool.InstallRemote(path, true);
                            ToolPanelHelper.AppendLine(output, L10n.T("[远程] ") + (remote.Stdout ?? "") + (remote.Stderr ?? ""));
                        }
                        return true;
                    }, _ => L10n.T("完成"));
                });
        }

    }
}
