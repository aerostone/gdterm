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
    internal static class RepoConfigToolPanel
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

            System.Threading.Tasks.Task.Run(() =>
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

        public static System.Windows.Forms.Control Create(RepoConfigTool tool)
        {
            return ToolPanelHelper.CreateActionPanel(
                tool.DisplayName,
                L10n.T("列出远程软件源（需已绑定 SSH）。参数可填 'list'。"),
                null,
                (inputs, output, status) =>
                {
                    if (!tool.HasRemoteSession)
                    {
                        status.Text = L10n.T("未绑定远程 SSH");
                        ToolPanelHelper.AppendLine(output, L10n.T("请先在活跃 SSH 会话上使用远程工具"));
                        return;
                    }
                    // finding-05：远程 apt/yum 查询可耗时，后台执行防 UI 冻结
                    RunBackground(output, status, tool.ListRepos,
                        r => { ToolPanelHelper.AppendLine(output, r.Stdout ?? r.Stderr ?? ""); return r.IsSuccess ? L10n.T("完成") : L10n.T("失败"); });
                });
        }

    }
}
