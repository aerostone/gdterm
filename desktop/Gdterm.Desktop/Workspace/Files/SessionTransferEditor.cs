using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Gdterm.Core;
using Gdterm.Terminal.Transfer;

namespace Gdterm.Desktop;

internal sealed class SessionTransferChoice
{
    public SessionTransferRequest Request;
    public bool AuthenticateSudo;
}

internal static class SessionTransferEditor
{
    public static async Task<SessionTransferChoice> Show(Window owner, SessionTransferOperation operation, WorkspaceSecurity security)
    {
        if (security.IsLocked) return null;
        bool upload = operation == SessionTransferOperation.Upload, command = operation == SessionTransferOperation.Command;
        var window = new Window { Title = upload ? L10n.T("上传到当前 SSH 主机") : command ? L10n.T("保存命令完整输出") : L10n.T("下载文件或目录"),
            Width = 650, Height = 590, MinWidth = 410, MinHeight = 400, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        security.Track(window);
        bool closed = false;
        bool Allowed() => !closed && !security.IsLocked;
        var paths = new List<string>();
        var remote = new TextBox { Text = upload ? "." : "", AcceptsReturn = command, MinHeight = command ? 90 : 32, TextWrapping = command ? TextWrapping.Wrap : TextWrapping.NoWrap };
        var local = new TextBox { AcceptsReturn = upload, MinHeight = 65 };
        var sudo = new CheckBox { Content = L10n.T("使用 sudo 权限（仅本次操作）"), IsVisible = !command };
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var fields = new StackPanel { Spacing = 9 };
        fields.Children.Add(new TextBlock { Text = L10n.T("沿当前 SSH 会话传输，支持手动跳板、tmux 和 screen。"), TextWrapping = TextWrapping.Wrap });
        WorkspaceUi.Field(fields, command ? L10n.T("命令（stdout 和 stderr 保存到同一文件）：") : upload ? L10n.T("远端目标目录（不加引号）：") : L10n.T("远端文件或目录（不加引号）："), remote);
        WorkspaceUi.Field(fields, upload ? L10n.T("本机文件或目录（每行一个路径）：") : L10n.T("本机保存目录："), local);
        void ReadPaths()
        {
            paths.Clear();
            foreach (var value in (local.Text ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (!Path.IsPathFullyQualified(value)) throw new IOException(L10n.T("请填写本机绝对路径。"));
                string path = Path.GetFullPath(value);
                if (upload ? !File.Exists(path) && !Directory.Exists(path) : !Directory.Exists(path))
                    throw new IOException(L10n.T("本机文件或目录不存在。"));
                if (!paths.Contains(path, OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)) paths.Add(path);
            }
        }
        async Task Choose(bool directory)
        {
            if (!Allowed()) return;
            IReadOnlyList<IStorageItem> picked;
            if (directory)
            {
                var current = (local.Text ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
                var start = Directory.Exists(current) ? current : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                var folder = await window.StorageProvider.TryGetFolderFromPathAsync(start);
                if (!Allowed()) return;
                picked = await window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions {
                    Title = L10n.T("选择目录…"), AllowMultiple = false, SuggestedStartLocation = folder });
            }
            else picked = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = L10n.T("选择文件…"), AllowMultiple = true });
            if (!Allowed() || picked.Count == 0) return;
            paths.Clear();
            if (upload) paths.AddRange((local.Text ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries));
            foreach (var item in picked)
            {
                string path = item.TryGetLocalPath() ?? throw new IOException(L10n.T("需要本地文件路径。"));
                if (!paths.Contains(path, OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)) paths.Add(path);
            }
            local.Text = string.Join("\n", paths);
        }
        var pickers = new WrapPanel();
        if (upload) pickers.Children.Add(WorkspaceUi.Button(L10n.T("选择文件…"), () => Choose(false), ex => error.Text = ex.Message));
        pickers.Children.Add(WorkspaceUi.Button(upload ? L10n.T("选择目录…") : L10n.T("选择保存目录…"), () => Choose(true), ex => error.Text = ex.Message));
        pickers.Children.Add(WorkspaceUi.Button(L10n.T("清空"), () => { paths.Clear(); local.Text = ""; return Task.CompletedTask; }, ex => error.Text = ex.Message));
        fields.Children.Add(pickers); fields.Children.Add(sudo);
        var auth = WorkspaceUi.Button(L10n.T("在终端验证 sudo"), () => { if (Allowed()) window.Close(new SessionTransferChoice { AuthenticateSudo = true }); return Task.CompletedTask; }, ex => error.Text = ex.Message);
        auth.IsVisible = !command; fields.Children.Add(auth);
        fields.Children.Add(new TextBlock { Text = L10n.T("需要 Python 3.3 或更高版本；单文件可用远端 rz 兼容上传。sudo 需先验证。同名文件保留，重试会校验续传。"), TextWrapping = TextWrapping.Wrap });
        fields.Children.Add(error);
        var footer = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        var cancel = WorkspaceUi.Button(L10n.T("取消"), () => { window.Close(); return Task.CompletedTask; }, ex => error.Text = ex.Message); cancel.IsCancel = true; footer.Children.Add(cancel);
        var start = WorkspaceUi.Button(L10n.T("连接并确认位置"), () => {
            if (!Allowed()) return Task.CompletedTask;
            ReadPaths();
            if (string.IsNullOrWhiteSpace(remote.Text) || paths.Count == 0) throw new ArgumentException(L10n.T("请填写远端路径或命令，并选择本机位置。"));
            if (!command && remote.Text.Any(char.IsControl)) throw new ArgumentException(L10n.T("文件路径不能包含换行或控制字符。"));
            window.Close(new SessionTransferChoice { Request = new SessionTransferRequest { Operation = operation, RemotePath = remote.Text, Command = remote.Text,
                LocalPaths = paths.ToArray(), LocalDirectory = paths[0], UseSudo = !command && sudo.IsChecked == true } });
            return Task.CompletedTask;
        }, ex => error.Text = ex.Message); start.IsDefault = !command; footer.Children.Add(start); WorkspaceUi.SaveShortcut(window, start);
        window.AddHandler(InputElement.KeyDownEvent, async (_, e) => {
            if (!window.IsActive || !Allowed()) return;
            if (e.Key == Key.L && e.KeyModifiers == KeyModifiers.Control) { e.Handled = true; local.Focus(); local.SelectAll(); }
            else if (e.Key == Key.O && e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                e.Handled = true;
                try { await Choose(!upload || e.KeyModifiers.HasFlag(KeyModifiers.Shift)); } catch (Exception ex) { error.Text = ex.Message; }
            }
        }, RoutingStrategies.Tunnel);
        var layout = new DockPanel { Margin = new Thickness(20) }; DockPanel.SetDock(footer, Dock.Bottom); layout.Children.Add(footer); layout.Children.Add(new ScrollViewer { Content = fields }); window.Content = layout;
        void Locked() { if (security.IsLocked) window.Close(); }
        security.Changed += Locked; window.Opened += (_, _) => remote.Focus(); window.Closed += (_, _) => closed = true;
        try { return await window.ShowDialog<SessionTransferChoice>(owner); } finally { security.Changed -= Locked; }
    }
}
