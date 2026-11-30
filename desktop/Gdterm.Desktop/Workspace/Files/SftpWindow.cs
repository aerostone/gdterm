using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Gdterm.ApplicationServices;
using Gdterm.Core;
using Gdterm.Core.Models;
using Gdterm.Sftp;
using Gdterm.Sftp.Models;
using Gdterm.Tunnel;

namespace Gdterm.Desktop;

/// <summary>Native controls and dialogs over the shared SFTP operations.</summary>
internal sealed class SftpWindow : Window
{
    private readonly WorkspaceSecurity security;
    private readonly ConnectionConfig config;
    private readonly ISftpService service = new SftpServiceFactory().Create();
    private readonly TunnelManager tunnel = new();
    private readonly TextBox path = new() { Text = ".", Margin = new Thickness(3) };
    private readonly TextBox username = new(), password = new() { PasswordChar = '●' }, key = new();
    private readonly ListBox files = new();
    private readonly WrapPanel actions = new();
    private readonly TextBlock status = new() { Margin = new Thickness(3, 8), TextWrapping = TextWrapping.Wrap };
    private CancellationTokenSource operation;
    private bool closed;
    public bool HasSession => !closed && (operation != null || service.IsConnected);
    private bool Allowed => !closed && !security.IsLocked;
    private SftpFileInfo Selected => (files.SelectedItem as ListBoxItem)?.Tag as SftpFileInfo;

    public SftpWindow(ConnectionConfig config, WorkspaceSecurity security)
    {
        this.config = config; this.security = security;
        Title = "SFTP · " + config.Name; Width = 940; Height = 660; MinWidth = 620; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        username.Text = config.Username;
        var auth = new StackPanel { Spacing = 6 };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*") };
        username.Watermark = L10n.T("用户名"); password.Watermark = L10n.T("密码或私钥口令"); key.Watermark = L10n.T("私钥文件（可选）");
        foreach (var editor in new[] { username, password, key }) { editor.Margin = new Thickness(3); Grid.SetColumn(editor, row.Children.Count); row.Children.Add(editor); }
        auth.Children.Add(row);
        var connect = new WrapPanel();
        connect.Children.Add(WorkspaceUi.Button(L10n.T("连接到主机"), () => Run(Connect), ex => status.Text = ex.Message));
        connect.Children.Add(WorkspaceUi.Button(L10n.T("选择 SSH 私钥"), async () => {
            var selected = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = false });
            if (Allowed && selected.Count > 0) key.Text = selected[0].TryGetLocalPath() ?? "";
        }, ex => status.Text = ex.Message));
        connect.Children.Add(WorkspaceUi.Button(L10n.T("取消传输"), () => { operation?.Cancel(); return Task.CompletedTask; }, ex => status.Text = ex.Message));
        connect.Children.Add(WorkspaceUi.Button(L10n.T("断开连接"), () => { operation?.Cancel(); service.Disconnect(); return Task.CompletedTask; }, ex => status.Text = ex.Message));
        auth.Children.Add(connect);
        Add(L10n.T("刷新"), Refresh);
        Add(L10n.T("上级目录"), ct => Navigate(Child(path.Text, ".."), ct));
        Add(L10n.T("上传"), Upload);
        Add(L10n.T("下载"), Download);
        Add(L10n.T("同步上传目录"), ct => Sync(true, ct));
        Add(L10n.T("同步下载目录"), ct => Sync(false, ct));
        Add(L10n.T("新建目录"), MakeDirectory);
        Add(L10n.T("重命名"), Rename);
        Add(L10n.T("权限"), Chmod);
        Add(L10n.T("预览"), Preview);
        Add(L10n.T("删除"), Delete);
        var address = new DockPanel();
        var go = WorkspaceUi.Button(L10n.T("打开"), () => Run(Refresh), ex => status.Text = ex.Message);
        DockPanel.SetDock(go, Dock.Right); address.Children.Add(go); address.Children.Add(path);
        var layout = new DockPanel { Margin = new Thickness(16) };
        foreach (var control in new Control[] { auth, actions, address }) { DockPanel.SetDock(control, Dock.Top); layout.Children.Add(control); }
        DockPanel.SetDock(status, Dock.Bottom); layout.Children.Add(status); layout.Children.Add(files); Content = layout;
        files.DoubleTapped += async (_, _) => { if (Selected is { IsDirectory: true, IsSymbolicLink: false } item) await Run(ct => Navigate(item.FullPath, ct)); };
        path.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await Run(Refresh); } };
        AddHandler(InputElement.KeyDownEvent, async (_, e) => {
            if (e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift))
            {
                if (e.Key == Key.F) { e.Handled = true; path.Focus(); path.SelectAll(); }
                else if (e.Key == Key.U) { e.Handled = true; await Run(Upload); }
                else if (e.Key == Key.D) { e.Handled = true; await Run(Download); }
                else if (e.Key == Key.N) { e.Handled = true; await Run(MakeDirectory); }
                else if (e.Key == Key.M) { e.Handled = true; await Run(Chmod); }
                else if (e.Key == Key.L) { e.Handled = true; security.Lock(); }
            }
            else if (e.Key == Key.F2) { e.Handled = true; await Run(Rename); }
            else if (e.Key == Key.Delete && files.IsKeyboardFocusWithin) { e.Handled = true; await Run(Delete); }
        }, RoutingStrategies.Tunnel);
        AddHandler(InputElement.KeyDownEvent, (_, _) => security.Activity(), RoutingStrategies.Tunnel);
        AddHandler(InputElement.PointerPressedEvent, (_, _) => security.Activity(), RoutingStrategies.Tunnel);
        Opened += (_, _) => username.Focus();
        security.Changed += OnSecurityChanged;
        Closed += (_, _) => { closed = true; operation?.Cancel(); service.Dispose(); tunnel.Dispose(); password.Text = ""; security.Changed -= OnSecurityChanged; };
        status.Text = L10n.T("SFTP 浏览配置目标主机；手动跳转后的主机请使用终端内传输。");
    }

    private void OnSecurityChanged() { if (security.IsLocked) { operation?.Cancel(); Close(); } }
    private static string Child(string directory, string name) => (directory ?? ".").TrimEnd('/') + "/" + name;
    private void Add(string text, Func<CancellationToken, Task> action) => actions.Children.Add(WorkspaceUi.Button(text, () => Run(action), ex => status.Text = ex.Message));
    private async Task Run(Func<CancellationToken, Task> action)
    {
        if (!Allowed || operation != null) return;
        using (var current = new CancellationTokenSource())
        {
            operation = current; actions.IsEnabled = false;
            try { await action(current.Token); }
            catch (OperationCanceledException) { if (!closed) status.Text = L10n.T("已取消"); }
            catch (Exception ex) { if (!closed) status.Text = ex.Message; }
            finally { operation = null; if (!closed) actions.IsEnabled = true; }
        }
    }
    private void RequireConnected(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!Allowed || !service.IsConnected) throw new InvalidOperationException(L10n.T("请先连接到主机。"));
    }
    private async Task Connect(CancellationToken ct)
    {
        if (service.IsConnected) { await Refresh(ct); return; }
        string secret = password.Text; password.Text = "";
        CredentialPayload credential;
        try { credential = string.IsNullOrEmpty(secret) && string.IsNullOrWhiteSpace(key.Text) ? security.Credentials.Resolve(config) : null;
            credential ??= CredentialResolver.CreateRuntimeCredential(username.Text?.Trim(), secret, key.Text); }
        finally { secret = null; }
        try
        {
            if (config.RequiresTunnel)
            {
                var endpoint = await tunnel.EstablishAsync(config, credential, ct);
                if (!Allowed) return;
                await service.ConnectViaTunnelAsync(config, credential, endpoint, ct);
            }
            else await service.ConnectAsync(config, credential, ct);
            if (!Allowed) { service.Disconnect(); return; }
            await Refresh(ct);
        }
        finally { credential.ClearSecrets(); }
    }
    private Task Refresh(CancellationToken ct) => Navigate(path.Text, ct);
    private async Task Navigate(string directory, CancellationToken ct)
    {
        RequireConnected(ct);
        var entries = await service.ListDirectoryAsync(directory, ct);
        RequireConnected(ct);
        path.Text = entries.Count > 0 ? entries[0].FullPath.Substring(0, entries[0].FullPath.LastIndexOf('/') + 1).TrimEnd('/') : directory;
        if (string.IsNullOrEmpty(path.Text)) path.Text = "/";
        files.ItemsSource = entries.Select(e => new ListBoxItem { Tag = e, Content = (e.IsDirectory ? "▸ " : "  ") + e.Name
            + "    " + e.SizeBytes + " B    " + e.Permissions + "    " + e.LastModified.ToString("yyyy-MM-dd HH:mm") }).ToArray();
        status.Text = L10n.Tf("共 {0} 项", entries.Count);
    }
    private async Task<int> Conflict(string destination)
    {
        return await Dialogs.Choose(this, L10n.T("目标已存在"), destination, L10n.T("覆盖"), L10n.T("断点续传"));
    }
    private IProgress<FileTransferProgress> Progress => new Progress<FileTransferProgress>(p => { if (!closed) status.Text = p.BytesTransferred + "/" + p.TotalBytes + " B"; });
    private async Task Upload(CancellationToken ct)
    {
        RequireConnected(ct);
        var selected = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = true, Title = L10n.T("上传") });
        foreach (var file in selected)
        {
            RequireConnected(ct);
            string local = file.TryGetLocalPath() ?? throw new IOException(L10n.T("需要本地文件路径。"));
            string remote = Child(path.Text, Path.GetFileName(local));
            var existing = await service.GetEntryAsync(remote, ct);
            int choice = existing == null ? 1 : await Conflict(remote);
            RequireConnected(ct);
            if (choice == 2) await service.UploadResumeAsync(local, remote, Progress, ct);
            else if (choice == 1) await service.UploadAsync(local, remote, Progress, ct);
        }
        await Refresh(ct);
    }
    private async Task Download(CancellationToken ct)
    {
        RequireConnected(ct);
        var item = Selected;
        if (item == null) return;
        if (item.IsDirectory) { await Sync(false, ct); return; }
        if (item.IsSymbolicLink) throw new IOException(L10n.T("传输不能跟随符号链接：") + item.FullPath);
        SftpPathSafety.ValidateName(item.Name);
        var selected = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = L10n.T("下载"), SuggestedFileName = item.Name, ShowOverwritePrompt = false });
        if (selected == null) return;
        RequireConnected(ct);
        string local = selected.TryGetLocalPath() ?? throw new IOException(L10n.T("需要本地文件路径。"));
        SftpPathSafety.EnsureNoReparsePoints(local);
        int choice = File.Exists(local) ? await Conflict(local) : 1;
        RequireConnected(ct);
        if (choice == 2) await service.DownloadResumeAsync(item.FullPath, local, Progress, ct);
        else if (choice == 1) await service.DownloadAsync(item.FullPath, local, Progress, ct);
    }
    private async Task Sync(bool upload, CancellationToken ct)
    {
        RequireConnected(ct);
        string remote = !upload && Selected is { IsDirectory: true, IsSymbolicLink: false } selected ? selected.FullPath : path.Text;
        var start = await StorageProvider.TryGetFolderFromPathAsync(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        RequireConnected(ct);
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions {
            Title = upload ? L10n.T("同步上传目录") : L10n.T("选择下载目录"), SuggestedStartLocation = start });
        if (folders.Count == 0) return;
        RequireConnected(ct);
        string local = folders[0].TryGetLocalPath() ?? throw new IOException(L10n.T("需要本地文件路径。"));
        var entries = await SftpSyncRunner.ListRemoteTreeAsync(service, remote, ct);
        var plan = upload ? SftpSyncPlanner.PlanUpload(local, remote, entries) : SftpSyncPlanner.PlanDownload(entries, local, remote);
        string preview = string.Join("\n", plan.Take(30).Select(p => p.Action + " · " + p.RelativePath));
        if (await Dialogs.Choose(this, L10n.T("确认同步"), L10n.Tf("共 {0} 项", plan.Count) + "\n" + preview, L10n.T("开始")) != 1) return;
        RequireConnected(ct);
        var result = upload ? await SftpSyncRunner.RunUploadAsync(service, plan, Progress, ct) : await SftpSyncRunner.RunDownloadAsync(service, plan, Progress, ct);
        if (result.Failed > 0) throw new IOException(string.Join("\n", result.Errors));
        await Refresh(ct);
    }
    private async Task MakeDirectory(CancellationToken ct)
    {
        RequireConnected(ct);
        string name = await Dialogs.Path(this, L10n.T("新建目录"), "");
        if (string.IsNullOrWhiteSpace(name)) return;
        SftpPathSafety.ValidateName(name); RequireConnected(ct);
        await service.CreateDirectoryAsync(Child(path.Text, name), ct); await Refresh(ct);
    }
    private async Task Rename(CancellationToken ct)
    {
        RequireConnected(ct); var item = Selected; if (item == null) return;
        string name = await Dialogs.Path(this, L10n.T("重命名"), item.Name);
        if (string.IsNullOrWhiteSpace(name) || name == item.Name) return;
        SftpPathSafety.ValidateName(name); RequireConnected(ct);
        await service.RenameAsync(item.FullPath, Child(path.Text, name), ct); await Refresh(ct);
    }
    private async Task Delete(CancellationToken ct)
    {
        RequireConnected(ct); var item = Selected; if (item == null) return;
        if (await Dialogs.Choose(this, L10n.T("删除"), item.FullPath + (item.IsDirectory ? "\n" + L10n.T("目录及其内容将被删除。") : ""), L10n.T("删除")) != 1) return;
        RequireConnected(ct); await service.DeleteAsync(item.FullPath, item.IsDirectory, ct); await Refresh(ct);
    }
    private async Task Chmod(CancellationToken ct)
    {
        RequireConnected(ct); var item = Selected; if (item == null) return;
        string mode = await Dialogs.Path(this, L10n.T("权限"), SftpEnhancements.ParsePermissionToOctal(item.Permissions).ToString());
        if (mode == null) return;
        if (!int.TryParse(mode, out int number)) throw new ArgumentException(L10n.T("权限格式无效。"));
        RequireConnected(ct); await service.ChmodAsync(item.FullPath, number, ct); await Refresh(ct);
    }
    private async Task Preview(CancellationToken ct)
    {
        RequireConnected(ct); var item = Selected; if (item == null || item.IsDirectory) return;
        string text = await SftpEnhancements.PreviewTextFileAsync(service, item.FullPath, 100, ct);
        RequireConnected(ct);
        await Dialogs.Choose(this, L10n.T("预览"), text, L10n.T("关闭"));
    }
}
