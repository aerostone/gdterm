using Gdterm.UI.Diagnostics;
using System;
using System.Drawing;
using System.Windows.Forms;
using System.Linq;
using System.Threading.Tasks;
using Gdterm.Core;
using Gdterm.Core.Security;
using Gdterm.Tools;
using Gdterm.Tools.Modules;

namespace Gdterm.UI.Tools
{
    internal static class NetworkDiagnosticsToolPanel
    {
        public static Control Create(NetworkDiagnosticsTool tool)
        {
            var root = new Panel { Dock = DockStyle.Fill, BackColor = GdtermColorTable.Surface, Padding = new Padding(0) };

            var title = new Label
            {
                Text = tool.DisplayName,
                Dock = DockStyle.Top,
                AutoSize = true,
                ForeColor = GdtermColorTable.Foreground
            };
            title.ParentChanged += (s, e) =>
            {
                var c = (Control)s;
                try { c.Font = new Font(c.Font.FontFamily, c.Font.Size + 3f, FontStyle.Bold); } catch { }
            };

            var desc = new Label
            {
                Text = tool.Description,
                Dock = DockStyle.Top,
                AutoSize = true,
                ForeColor = GdtermColorTable.Muted
            };

            var status = new Label
            {
                Dock = DockStyle.Bottom,
                AutoSize = true,
                ForeColor = GdtermColorTable.Success,
                Text = L10n.T("就绪")
            };

            var output = new RichTextBox
            {
                Dock = DockStyle.Fill,
                BackColor = GdtermColorTable.Background,
                ForeColor = GdtermColorTable.Foreground,
                ReadOnly = true,
                BorderStyle = BorderStyle.None,
                WordWrap = false
            };

            var targetBox = ToolPanelHelper.MakeTextBox(L10n.T("主机 / 域名，例：example.com 或 10.0.0.8"));
            targetBox.Dock = DockStyle.Top;

            var countBox = new NumericUpDown
            {
                Minimum = 1,
                Maximum = 30,
                Value = Math.Max(1, Math.Min(30, tool.PingCount)),
                Anchor = AnchorStyles.Left,
                BackColor = GdtermColorTable.Surface2,
                ForeColor = GdtermColorTable.Foreground,
                BorderStyle = BorderStyle.FixedSingle
            };

            var bar = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = true
            };
            bar.Controls.Add(MakeButton(L10n.T("Ping"), () => Run(tool, DiagnosticKind.Ping, targetBox, countBox, output, status)));
            bar.Controls.Add(MakeButton(L10n.T("路由追踪"), () => Run(tool, DiagnosticKind.Traceroute, targetBox, countBox, output, status)));
            bar.Controls.Add(MakeButton(L10n.T("DNS 查询"), () => Run(tool, DiagnosticKind.Dns, targetBox, countBox, output, status)));
            bar.Controls.Add(MakeButton(L10n.T("停止"), () => { tool.StopCurrent(); SetStatus(status, L10n.T("已停止"), false); }));
            bar.Controls.Add(countBox);

            ToolPanelHelper.WrapLabel(root, desc);
            countBox.Width = ToolPanelHelper.V(root, 60);
            root.Controls.Add(output);
            root.Controls.Add(bar);
            root.Controls.Add(targetBox);
            root.Controls.Add(desc);
            root.Controls.Add(title);
            root.Controls.Add(status);
            return root;
        }

        private static Button MakeButton(string text, Action onClick)
        {
            var btn = new Button
            {
                Text = text,
                AutoSize = true,
                FlatStyle = FlatStyle.Flat,
                BackColor = GdtermColorTable.Accent,
                ForeColor = GdtermColorTable.Foreground,
            };
            ToolPanelHelper.StyleActionButton(btn);
            btn.Click += (s, e) => { try { onClick(); } catch (Exception) { /* 按钮回调内部已各自兜底，这里只防炸 UI 线程 */ } };
            return btn;
        }

        private static async void Run(NetworkDiagnosticsTool tool, DiagnosticKind kind, TextBox targetBox,
            NumericUpDown countBox, RichTextBox output, Label status)
        {
            try
            {
                SetStatus(status, L10n.T("执行中..."), true);
                int code = await tool.RunAsync(kind, (targetBox.Text ?? "").Trim(), (int)countBox.Value,
                    text => ToolPanelHelper.AppendLine(output, text));
                SetStatus(status, code == 0 ? L10n.T("完成") : L10n.T("结束（退出码 ") + code + "）", code == 0);
            }
            catch (OperationCanceledException) { SetStatus(status, L10n.T("已停止"), false); }
            catch (Exception ex) { ToolPanelHelper.AppendLine(output, ex.Message); SetStatus(status, L10n.T("失败"), false); }
        }

        private static void SetStatus(Label status, string text, bool ok)
        {
            if (status == null) return;
            Action apply = () =>
            {
                status.Text = text;
                status.ForeColor = ok ? GdtermColorTable.Success : GdtermColorTable.Warning;
            };
            try
            {
                if (status.IsHandleCreated) status.BeginInvoke(apply); else apply();
            }
            catch { }
        }

    }
}
