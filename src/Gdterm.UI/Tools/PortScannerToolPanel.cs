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
    internal static class PortScannerToolPanel
    {
        public static System.Windows.Forms.Control Create(PortScannerTool tool)
        {
            return ToolPanelHelper.CreateActionPanel(
                tool.DisplayName,
                tool.Description + L10n.T("  格式: host startPort endPort  例: 192.168.1.1 1 1024"),
                null,
                (inputs, output, status) =>
                {
                    var parts = (inputs[0].Text ?? "").Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length < 1)
                    {
                        status.Text = L10n.T("请输入主机");
                        return;
                    }
                    var host = parts[0];
                    int start = 1, end = 1024;
                    if (parts.Length >= 3)
                    {
                        int.TryParse(parts[1], out start);
                        int.TryParse(parts[2], out end);
                    }

                    // finding-05：扫描在后台线程执行，禁止同步阻塞 UI（此前 GetAwaiter().GetResult()
                    // 会冻住主窗体直到上千端口全部探完）。AppendLine 自带封送，可安全跨线程调用；
                    // status/按钮状态经 output 所在面板 BeginInvoke 封送回 UI 线程。
                    var root = output.Parent as System.Windows.Forms.Control;
                    Action ui = () =>
                    {
                        status.Text = L10n.T("扫描中...");
                        status.ForeColor = GdtermColorTable.Warning;
                    };
                    if (root != null && root.IsHandleCreated) root.BeginInvoke(ui); else ui();

                    Task.Run(async () =>
                    {
                        try
                        {
                            var results = parts.Length >= 3
                                ? await tool.ScanAsync(host, start, end)
                                : await tool.ScanCommonPortsAsync(host);
                            foreach (var r in results)
                                if (r.IsOpen) ToolPanelHelper.AppendLine(output, r.Host + ":" + r.Port + " open " + r.Service);
                            ToolPanelHelper.AppendLine(output, string.Format(L10n.T("完成：开放 {0} / 扫描 {1} 个端口"), results.Count(r => r.IsOpen), results.Count));
                            Action doneUi = () =>
                            {
                                status.Text = L10n.T("完成，开放 ") + results.Count(r => r.IsOpen) + L10n.T(" 个端口");
                                status.ForeColor = GdtermColorTable.Success;
                            };
                            if (root != null && root.IsHandleCreated) root.BeginInvoke(doneUi); else doneUi();
                        }
                        catch (Exception ex)
                        {
                            ToolPanelHelper.AppendLine(output, L10n.T("扫描失败: ") + ex.Message);
                            Action failUi = () =>
                            {
                                status.Text = L10n.T("失败: ") + ex.Message;
                                status.ForeColor = GdtermColorTable.Danger;
                            };
                            if (root != null && root.IsHandleCreated) root.BeginInvoke(failUi); else failUi();
                        }
                    });
                });
        }

    }
}
