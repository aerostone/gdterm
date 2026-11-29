using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Gdterm.Core;
using Gdterm.Terminal.Transfer;
using Gdterm.UI.Diagnostics;
using Gdterm.UI.Services;

namespace Gdterm.UI.Controls
{
    public sealed class SessionTransferDialog : AntdUI.Window
    {
        private readonly SessionTransferOperation _operation;
        private readonly AntdUI.Input _remote, _local;
        private readonly AntdUI.Checkbox _sudo;
        private string[] _paths = new string[0];
        public SessionTransferRequest Request { get; private set; }
        public bool AuthenticateSudo { get; private set; }

        public SessionTransferDialog(SessionTransferOperation operation)
        {
            _operation = operation;
            Font = FormFontPolicy.UiFont();
            Text = operation == SessionTransferOperation.Upload ? L10n.T("上传到当前 SSH 主机") :
                operation == SessionTransferOperation.Download ? L10n.T("下载文件或目录") : L10n.T("保存命令完整输出");
            AutoHandDpi = false; Resizable = true; StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            BackColor = GdtermColorTable.Background; ForeColor = GdtermColorTable.Foreground;
            int initialWidth = 680, initialHeight = 580; // logical form size; PerMonitorV2 scales the window
            ClientSize = new Size(initialWidth, initialHeight);
            var body = new TableLayoutPanel { Name = "SessionTransferBody", Dock = DockStyle.Top,
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1, Padding = DpiScale.Pad(this, 16, 16, 16, 8) };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            Add(body, Label(L10n.T("沿当前 SSH 会话传输，支持手动跳板、tmux 和 screen。")));
            Add(body, Label(operation == SessionTransferOperation.Command ? L10n.T("命令（stdout 和 stderr 保存到同一文件）：") :
                operation == SessionTransferOperation.Upload ? L10n.T("远端目标目录（不加引号）：") : L10n.T("远端文件或目录（不加引号）：")));
            _remote = new AntdUI.Input { Name = "SessionRemotePath", Dock = DockStyle.Fill,
                Multiline = operation == SessionTransferOperation.Command,
                Height = operation == SessionTransferOperation.Command ? FormFontPolicy.FieldHeight(this) * 3 : FormFontPolicy.FieldHeight(this),
                Text = operation == SessionTransferOperation.Upload ? "." : "" };
            Add(body, _remote);
            Add(body, Label(operation == SessionTransferOperation.Upload ? L10n.T("本机文件或目录：") : L10n.T("本机保存目录：")));
            _local = new AntdUI.Input { Name = "SessionLocalPath", Dock = DockStyle.Fill, ReadOnly = true, Height = FormFontPolicy.FieldHeight(this) };
            Add(body, _local);
            var choose = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
            var select = Button(operation == SessionTransferOperation.Upload ? L10n.T("选择文件…") : L10n.T("选择保存目录…"));
            select.Click += (s, e) => Choose(false); choose.Controls.Add(select);
            if (operation == SessionTransferOperation.Upload)
            {
                var directory = Button(L10n.T("选择目录…")); directory.Click += (s, e) => Choose(true); choose.Controls.Add(directory);
            }
            Add(body, choose);
            _sudo = new AntdUI.Checkbox { Name = "SessionUseSudo", Text = L10n.T("使用 sudo 权限（仅本次操作）"), AutoSize = true };
            if (operation != SessionTransferOperation.Command) Add(body, _sudo);
            var auth = Button(L10n.T("在终端验证 sudo"));
            auth.Click += (s, e) => { AuthenticateSudo = true; DialogResult = DialogResult.Cancel; Close(); };
            if (operation != SessionTransferOperation.Command) Add(body, auth);
            Add(body, Label(L10n.T("需要 Python 3.3 或更高版本；单文件可用远端 rz 兼容上传。sudo 需先验证。同名文件保留，重试会校验续传。")));
            var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true,
                FlowDirection = FlowDirection.RightToLeft, Padding = DpiScale.Pad(this, 12, 10, 12, 12) };
            var start = Button(L10n.T("连接并确认位置")); start.Name = "SessionStart"; start.Type = AntdUI.TTypeMini.Primary;
            start.Click += (s, e) => Accept(); footer.Controls.Add(start);
            var cancel = Button(L10n.T("取消")); cancel.Name = "SessionCancel"; cancel.Click += (s, e) => Close(); footer.Controls.Add(cancel);
            FormFontPolicy.StyleDialogActions(this, footer);
            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            scroll.Controls.Add(body);
            Controls.Add(scroll); Controls.Add(footer); CancelButton = cancel;
            body.Layout += (s, e) =>
            {
                int available = Math.Max(1, body.ClientSize.Width - body.Padding.Horizontal);
                foreach (Control control in body.Controls)
                {
                    var label = control as AntdUI.Label;
                    if (label == null) continue;
                    int height = Math.Max(FormFontPolicy.LineBox(this), TextRenderer.MeasureText(label.Text, label.Font,
                        new Size(available, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPadding).Height + DpiScale.V(this, 6));
                    var row = body.RowStyles[body.GetRow(label)];
                    if (row.Height != height + label.Margin.Vertical) row.Height = height + label.Margin.Vertical;
                }
            };
            Shown += (s, e) =>
            {
                PerformLayout(); body.PerformLayout();
                int desired = body.GetPreferredSize(new Size(scroll.ClientSize.Width, 0)).Height + footer.Height;
                ClientSize = new Size(ClientSize.Width, Math.Min(Screen.FromControl(this).WorkingArea.Height - DpiScale.V(this, 80),
                    Math.Max(ClientSize.Height, desired)));
            };
            // Enter in a multiline command edits the command; it must never execute it.
            if (operation != SessionTransferOperation.Command) AcceptButton = start;
            UiA11y.AutoName(this);
        }
        private AntdUI.Label Label(string text)
        {
            return new AntdUI.Label { Text = text, TextMultiLine = true, Dock = DockStyle.Fill, Height = FormFontPolicy.LineBox(this),
                TextAlign = ContentAlignment.MiddleLeft, ForeColor = GdtermColorTable.Foreground };
        }
        private AntdUI.Button Button(string text)
        {
            var b = new AntdUI.Button { Text = text };
            FormFontPolicy.SizeActionButton(this, b, 12, 4);
            b.Margin = DpiScale.Pad(this, 4, 4, 4, 4); return b;
        }
        private void Add(TableLayoutPanel body, Control control)
        {
            control.Margin = DpiScale.Pad(this, 0, 4, 0, 4);
            int row = body.RowCount++;
            body.RowStyles.Add(control is AntdUI.Input || control is AntdUI.Label
                ? new RowStyle(SizeType.Absolute, control.Height + control.Margin.Vertical)
                : new RowStyle(SizeType.AutoSize));
            body.Controls.Add(control, 0, row);
        }
        private void Choose(bool directory)
        {
            if (_operation == SessionTransferOperation.Upload && !directory)
            {
                using (var dialog = new OpenFileDialog { Multiselect = true, CheckFileExists = true, RestoreDirectory = true })
                    if (dialog.ShowDialog(this) == DialogResult.OK) SelectPaths(dialog.FileNames);
            }
            else
            {
                using (var dialog = new FolderBrowserDialog())
                    if (dialog.ShowDialog(this) == DialogResult.OK) SelectPaths(new[] { dialog.SelectedPath });
            }
        }
        public void SelectPaths(string[] paths)
        {
            _paths = _operation == SessionTransferOperation.Upload
                ? _paths.Concat(paths).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() : paths;
            _local.Text = string.Join("; ", _paths);
        }
        private void Accept()
        {
            string value = _remote.Text ?? "";
            if (string.IsNullOrWhiteSpace(value) || _paths.Length == 0)
            { MessageBox.Show(this, L10n.T("请填写远端路径或命令，并选择本机位置。")); return; }
            if (_operation != SessionTransferOperation.Command)
                foreach (char ch in value)
                    if (char.IsControl(ch)) { MessageBox.Show(this, L10n.T("文件路径不能包含换行或控制字符。")); return; }
            Request = new SessionTransferRequest { Operation = _operation, LocalPaths = _paths, LocalDirectory = _paths[0],
                RemotePath = value, Command = value, UseSudo = _sudo.Checked };
            DialogResult = DialogResult.OK; Close();
        }
    }
}
