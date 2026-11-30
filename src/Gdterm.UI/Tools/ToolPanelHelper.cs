using Gdterm.UI.Diagnostics;
using System;
using System.Drawing;
using System.Windows.Forms;
using Gdterm.Core;

namespace Gdterm.UI.Tools
{
    /// <summary>
    /// 通用工具面板工厂——为没有专用 UI 的工具生成暗色操作面板
    /// </summary>
    public static class ToolPanelHelper
    {
        public static Func<Control, float> DpiFactor { get; set; } = control =>
        {
            using (var g = control.CreateGraphics()) return g.DpiX / 96f;
        };

        internal static int V(Control control, int value) { return (int)Math.Round(value * DpiFactor(control)); }

        internal static void StyleActionButton(Button button)
        {
            void Apply()
            {
                button.Padding = new Padding(V(button, 12), V(button, 5), V(button, 12), V(button, 5));
                button.Margin = new Padding(V(button, 4));
                button.MinimumSize = new Size(V(button, 64), V(button, 32));
            }
            button.ParentChanged += (s, e) => Apply();
            Apply();
        }

        internal static void WrapLabel(Control host, Label label)
        {
            void Apply() { label.MaximumSize = new Size(Math.Max(1, host.ClientSize.Width - host.Padding.Horizontal), 0); }
            host.SizeChanged += (s, e) => Apply();
            label.AutoSize = true;
            Apply();
        }

        public static Control CreateActionPanel(
            string title,
            string description,
            Action<TextBox, RichTextBox> onBuildInputs,
            Action<TextBox[], RichTextBox, Label> onRun)
        {
            var root = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = GdtermColorTable.Surface,
                Padding = new Padding(10)
            };

            var lblTitle = new Label
            {
                Text = title,
                Dock = DockStyle.Top,
                AutoSize = true,
                // 工具面板在界面层跟随主窗体环境字体；
                // 标题强调用相对写法（规范规则③），构造时字体尚未挂到父链，延迟到 ParentChanged 生效
                ForeColor = GdtermColorTable.Foreground
            };
            lblTitle.ParentChanged += (s, e) =>
            {
                var c = (Control)s;
                try { c.Font = new Font(c.Font.FontFamily, c.Font.Size + 3f, FontStyle.Bold); }
                catch { }
            };

            var lblDesc = new Label
            {
                Text = description ?? "",
                Dock = DockStyle.Top,
                AutoSize = true,
                ForeColor = GdtermColorTable.Muted
            };

            var inputHost = new Panel
            {
                Dock = DockStyle.Top,
                Height = V(lblTitle, 90),
                BackColor = GdtermColorTable.Surface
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
                Font = new Font("Consolas", 9f),
                ReadOnly = true,
                BorderStyle = BorderStyle.None
            };

            var inputs = new System.Collections.Generic.List<TextBox>();
            if (onBuildInputs != null)
            {
                // 提供一个可追加输入框的容器
                var flow = new FlowLayoutPanel
                {
                    Dock = DockStyle.Fill,
                    FlowDirection = FlowDirection.TopDown,
                    WrapContents = false
                };
                inputHost.Controls.Add(flow);

                // finding-16：移除孤儿 dummy TextBox（原 new TextBox { Visible = false } 未挂到任何父容器）；
                // 现存 5 个调用方均传 null，此分支仅保留扩展点语义（null 占位）
                onBuildInputs(null, output);

                // 简化：标准两行输入
            }

            // 标准：Host / Args
            var hostBox = MakeTextBox(L10n.T("目标/参数"));
            hostBox.Dock = DockStyle.Top;
            inputHost.Controls.Add(hostBox);
            inputs.Add(hostBox);

            var runBtn = new Button
            {
                Text = L10n.T("执行"),
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                                FlatStyle = FlatStyle.Flat,
                BackColor = GdtermColorTable.Accent,
                ForeColor = GdtermColorTable.Foreground
            };
            StyleActionButton(runBtn);
            WrapLabel(root, lblDesc);
            runBtn.Click += (s, e) =>
            {
                try
                {
                    status.Text = L10n.T("执行中...");
                    status.ForeColor = GdtermColorTable.Warning;
                    onRun?.Invoke(inputs.ToArray(), output, status);
                }
                catch (Exception ex)
                {
                    status.Text = L10n.T("失败: ") + ex.Message;
                    status.ForeColor = GdtermColorTable.Danger;
                    output.AppendText(ex.Message + Environment.NewLine);
                }
            };

            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(4), WrapContents = true };
            bar.Controls.Add(runBtn);

            root.Padding = new Padding(V(root, 10));
            inputHost.Height = V(root, 90);
            root.Controls.Add(output);
            root.Controls.Add(status);
            root.Controls.Add(bar);
            root.Controls.Add(inputHost);
            root.Controls.Add(lblDesc);
            root.Controls.Add(lblTitle);
            return root;
        }

        public static TextBox MakeTextBox(string placeholder)
        {
            var box = new TextBox
            {
                BackColor = GdtermColorTable.Surface2,
                ForeColor = GdtermColorTable.Foreground,
                BorderStyle = BorderStyle.FixedSingle,
                Text = placeholder
            };
            box.Width = V(box, 400);
            box.Margin = new Padding(0, V(box, 4), 0, V(box, 4));
            return box;
        }

        public static void AppendLine(RichTextBox box, string text)
        {
            if (box == null || box.IsDisposed || box.Disposing) return;
            if (box.InvokeRequired)
            {
                try { box.BeginInvoke(new Action(() => AppendLine(box, text))); }
                catch (InvalidOperationException) { /* View was closed while output was queued. */ }
                return;
            }
            box.AppendText(text + Environment.NewLine);
            box.ScrollToCaret();
        }
    }
}
