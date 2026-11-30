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
    internal static class NetworkScannerToolPanel
    {
        /// <summary>
        /// finding-05 共用后台执行骨架：任务在 Task.Run 中跑，AppendLine 自带封送；
        /// 完成后把状态文本封送回 UI 线程。异常落到输出区而非冻住/崩溃 UI。
        /// </summary>
        private static void RunBackground<T>(
            System.Windows.Forms.RichTextBox output,
            System.Windows.Forms.Label status,
            Func<Task<T>> work,
            Func<T, string> render)
        {
            var root = output.Parent as System.Windows.Forms.Control;
            Action setRunning = () =>
            {
                status.Text = L10n.T("执行中...");
                status.ForeColor = GdtermColorTable.Warning;
            };
            if (root != null && root.IsHandleCreated) root.BeginInvoke(setRunning); else setRunning();

            Task.Run(async () =>
            {
                try
                {
                    var data = await work();
                    var doneText = render(data);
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

        public static System.Windows.Forms.Control Create(NetworkScannerTool tool)
        {
            return ToolPanelHelper.CreateActionPanel(
                tool.DisplayName,
                L10n.T("子网扫描 例: 192.168.1.0/24  | DNS 例: dns example.com  | 路由跟踪 例: tr 8.8.8.8"),
                null,
                (inputs, output, status) =>
                {
                    var text = (inputs[0].Text ?? "").Trim();
                    if (string.IsNullOrEmpty(text) || text.StartsWith(L10n.T("目标")))
                    {
                        status.Text = L10n.T("请输入参数");
                        return;
                    }
                    var parts = text.Split(new[] { ' ' }, 2, StringSplitOptions.RemoveEmptyEntries);
                    if (parts[0].Equals("dns", StringComparison.OrdinalIgnoreCase) && parts.Length > 1)
                    {
                        // DNS 查询通常毫秒级，保留同步路径
                        var dns = tool.QueryDns(parts[1]);
                        ToolPanelHelper.AppendLine(output,
                            (dns.IsSuccess ? "OK" : "FAIL") + " " + dns.HostName +
                            " v4=" + (dns.IPv4 ?? "-") + " v6=" + (dns.IPv6 ?? "-") +
                            (string.IsNullOrEmpty(dns.Error) ? "" : " err=" + dns.Error));
                        status.Text = L10n.T("DNS 完成");
                        return;
                    }
                    if ((parts[0].Equals("tr", StringComparison.OrdinalIgnoreCase) ||
                         parts[0].Equals("traceroute", StringComparison.OrdinalIgnoreCase)) && parts.Length > 1)
                    {
                        // finding-05：traceroute 最多 30 跳×5s，后台执行防 UI 冻结
                        RunBackground(output, status, () => tool.TracerouteAsync(parts[1]), hops =>
                        {
                            foreach (var h in hops)
                                ToolPanelHelper.AppendLine(output,
                                    h.Hop + " " + (h.Address ?? "*") + " " + (h.HostName ?? "") + " " + h.LatencyMs + "ms");
                            return L10n.T("traceroute 完成（") + hops.Count + L10n.T(" 跳）");
                        });
                        return;
                    }
                    // finding-05：子网扫描逐 IP ping，同样后台执行
                    var cidr = parts[0];
                    RunBackground(output, status, () => tool.ScanSubnetAsync(cidr), hosts =>
                    {
                        foreach (var h in hosts)
                            if (h.IsAlive)
                                ToolPanelHelper.AppendLine(output, h.IP + " " + (h.HostName ?? "") + " " + h.LatencyMs + "ms");
                        return L10n.T("存活 ") + hosts.Count(h => h.IsAlive) + " / " + hosts.Count;
                    });
                });
        }

    }
}
