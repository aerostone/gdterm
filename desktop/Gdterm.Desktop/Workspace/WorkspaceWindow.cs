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
using Avalonia.Threading;
using Gdterm.Connections;
using Gdterm.Logging;
using Gdterm.Security;
using Gdterm.Core;
using Gdterm.Core.Enums;
using Gdterm.Core.Models;
using Gdterm.Core.Security;

namespace Gdterm.Desktop;

internal sealed class WorkspaceWindow : Window, IHostKeyPrompt
{
    private readonly string root;
    private readonly ConnectionWorkspace workspace;
    private readonly DangerousCommandDetector detector;
    private readonly AuditLogger audit;
    private readonly WorkspaceSecurity security;
    private readonly TreeView tree = new();
    private readonly TextBox search = new() { Margin = new Thickness(8), Watermark = L10n.T("搜索连接") };
    private readonly TextBlock status = new() { Margin = new Thickness(12, 6), TextWrapping = TextWrapping.Wrap };
    private readonly TabControl tabs = new();
    private readonly List<TabItem> tabItems = new();
    private readonly Dictionary<TabItem, ISessionPane> pages = new();
    private MacroWindow macroWindow;
    private RecordingsWindow recordingsWindow;
    private readonly ComboBox importFormat = new() { SelectedIndex = 0, ItemsSource = new[] { "gdterm JSON", "Xshell (.xsh)", "MobaXterm (.ini)", "WindTerm (user.sessions)" }, Margin = new Thickness(8), HorizontalAlignment = HorizontalAlignment.Stretch };
    private bool closing, closed, askingClose;

    public WorkspaceWindow(string root)
    {
        this.root = root;
        detector = new DangerousCommandDetector(Path.Combine(root, "config", "dangerous-commands.json"));
        audit = new AuditLogger(Path.Combine(root, "logs"));
        security = new WorkspaceSecurity(root, audit, () => {
            foreach (var pane in pages.Values) pane.SetLocked(true);
            foreach (var window in OwnedWindows.ToArray()) window.Close();
        });
        Title = "gdterm"; Width = 1150; Height = 720; MinWidth = 780; MinHeight = 460;
        ConnectionStoreJson.SetHostProtector(ConnectionHostProtection.Protect, s => ConnectionHostProtection.Unprotect(s, security.MasterPassword));
        workspace = new ConnectionWorkspace(new ConnectionStoreJson(Path.Combine(root, "connections.json"), () => security.MasterPassword));
        ScrollViewer.SetHorizontalScrollBarVisibility(tree, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        var toolbar = new WrapPanel { Margin = new Thickness(5) };
        Add(toolbar, L10n.T("新建连接"), NewConnection);
        Add(toolbar, L10n.T("新建设备连接"), NewDeviceConnection);
        Add(toolbar, L10n.T("快速连接"), () => { Open(null); return Task.CompletedTask; });
        Add(toolbar, L10n.T("本地终端"), () => { OpenLocal(); return Task.CompletedTask; });
        Add(toolbar, L10n.T("打开连接"), ConnectSelected);
        Add(toolbar, L10n.T("编辑"), EditSelected);
        Add(toolbar, L10n.T("删除"), DeleteSelected);
        Add(toolbar, L10n.T("凭据管理"), () => new CredentialsWindow(security).ShowDialog(this));
        Add(toolbar, L10n.T("分组凭据"), SetFolderCredential);
        Add(toolbar, "SFTP", OpenSftp);
        Add(toolbar, L10n.T("登录脚本"), OpenScripts);
        Add(toolbar, L10n.T("终端设置"), OpenTerminalSettings);
        Add(toolbar, L10n.T("工具箱"), OpenTools);
        Add(toolbar, L10n.T("宏管理"), OpenMacros);
        Add(toolbar, L10n.T("录制与日志"), OpenRecordings);
        Add(toolbar, L10n.T("OTP 管理器"), OpenOtp);
        Add(toolbar, L10n.T("锁定"), () => { security.Lock(); return Task.CompletedTask; });
        var imports = new WrapPanel { Margin = new Thickness(5) };
        Add(imports, L10n.T("导入"), Import);
        Add(imports, L10n.T("导出"), Export);
        var side = new DockPanel();
        foreach (var control in new Control[] { search, importFormat, imports })
        { DockPanel.SetDock(control, Dock.Top); side.Children.Add(control); }
        side.Children.Add(tree);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("280,5,*") };
        grid.Children.Add(side);
        var splitter = new GridSplitter { HorizontalAlignment = HorizontalAlignment.Stretch, ResizeDirection = GridResizeDirection.Columns };
        Grid.SetColumn(splitter, 1); grid.Children.Add(splitter);
        Grid.SetColumn(tabs, 2); grid.Children.Add(tabs);
        var layout = new DockPanel(); DockPanel.SetDock(status, Dock.Bottom); DockPanel.SetDock(toolbar, Dock.Top);
        layout.Children.Add(status); layout.Children.Add(toolbar); layout.Children.Add(grid);
        var lockScreen = new LockScreen(security);
        var screen = new Grid(); screen.Children.Add(layout); screen.Children.Add(lockScreen); Content = screen;
        layout.IsVisible = !security.IsLocked;
        security.Changed += () => {
            layout.IsVisible = !security.IsLocked;
            foreach (var pane in pages.Values) pane.SetLocked(security.IsLocked);
            if (!security.IsLocked)
            {
                Refresh();
                Dispatcher.UIThread.Post(() => { if (tabs.SelectedItem is TabItem tab && pages.TryGetValue(tab, out var pane)) pane.FocusInput(); });
            }
        };
        AddHandler(InputElement.PointerPressedEvent, (_, _) => security.Activity(), RoutingStrategies.Tunnel);
        AddHandler(InputElement.KeyDownEvent, (_, _) => security.Activity(), RoutingStrategies.Tunnel);
        search.TextChanged += (_, _) => Refresh();
        tree.DoubleTapped += async (_, _) => await Run(ConnectSelected);
        tree.AddHandler(InputElement.KeyDownEvent, async (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; await Run(ConnectSelected); }
            else if (e.Key == Key.F2) { e.Handled = true; await Run(EditSelected); }
            else if (e.Key == Key.Delete) { e.Handled = true; await Run(DeleteSelected); }
        }, RoutingStrategies.Tunnel);
        AddHandler(InputElement.KeyDownEvent, async (_, e) =>
        {
            // Owned dialogs have their own shortcuts. Owner tunneling must not
            // turn their "new script" action into a new connection dialog.
            if (!IsActive) return;
            if (security.IsLocked) return;
            if (e.KeyModifiers != (KeyModifiers.Control | KeyModifiers.Shift)) return;
            if (e.Key == Key.L) { e.Handled = true; security.Lock(); }
            else if (e.Key == Key.F) { e.Handled = true; search.Focus(); search.SelectAll(); }
            else if (e.Key == Key.I) { e.Handled = true; await Run(Import); }
            else if (e.Key == Key.E) { e.Handled = true; await Run(Export); }
            else if (e.Key == Key.N) { e.Handled = true; await Run(NewConnection); }
            else if (e.Key == Key.O) { e.Handled = true; await Run(OpenSftp); }
            else if (e.Key == Key.K) { e.Handled = true; await Run(() => new CredentialsWindow(security).ShowDialog(this)); }
            else if (e.Key == Key.J) { e.Handled = true; await Run(OpenScripts); }
            else if (e.Key == Key.P) { e.Handled = true; await Run(OpenTerminalSettings); }
            else if (e.Key == Key.G) { e.Handled = true; await Run(OpenOtp); }
            else if (e.Key == Key.U) { e.Handled = true; await Run(OpenTools); }
            else if (e.Key == Key.Q) { e.Handled = true; await Run(OpenRecordings); }
            else if (e.Key == Key.M) { e.Handled = true; await Run(OpenMacros); }
            else if (e.Key == Key.PageUp || e.Key == Key.PageDown)
            {
                e.Handled = true;
                int index = tabItems.IndexOf(tabs.SelectedItem as TabItem);
                tabs.SelectedItem = tabItems[(index + (e.Key == Key.PageDown ? 1 : tabItems.Count - 1)) % tabItems.Count];
            }
            else if (e.Key == Key.T) { e.Handled = true; Open(null); }
            else if (e.Key == Key.H) { e.Handled = true; OpenLocal(); }
            else if (e.Key == Key.W && tabs.SelectedItem is TabItem item) { e.Handled = true; await Run(() => CloseTab(item)); }
        }, RoutingStrategies.Tunnel);
        Closing += OnClosing;
        Closed += (_, _) => { closed = true; security.Dispose(); foreach (var pane in pages.Values) pane.Dispose(); pages.Clear(); audit.Dispose(); detector.Dispose(); };
        Refresh(); Open(null);
    }

    private void Add(Panel panel, string label, Func<Task> action) => panel.Children.Add(WorkspaceUi.Button(label, () => Run(action), ex => status.Text = ex.Message));
    private async Task Run(Func<Task> action) { if (security.IsLocked) return; try { await action(); } catch (Exception ex) { status.Text = ex.Message; } }
    private ConnectionConfig Selected => (tree.SelectedItem as TreeViewItem)?.Tag as ConnectionConfig;

    private void Refresh(string selectedId = null)
    {
        try
        {
            selectedId = selectedId ?? Selected?.Id;
            TreeViewItem selected = null;
            string query = search.Text?.Trim() ?? "";
            bool Matches(ConnectionConfig c) => query.Length == 0 || (c.Name + " " + c.Host + " " + c.Username + " " + c.GroupPath).IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
            var nodes = new List<TreeViewItem>();
            TreeViewItem Leaf(ConnectionConfig c)
            {
                var text = new TextBlock { Text = c.Name + "  [" + c.Protocol + "]", TextTrimming = TextTrimming.CharacterEllipsis };
                ToolTip.SetTip(text, c.Name + "\n" + c.Username + "@" + c.Host + ":" + c.Port);
                var leaf = new TreeViewItem { Header = text, Tag = c };
                if (c.Id == selectedId) selected = leaf;
                return leaf;
            }
            TreeViewItem Group(GroupNode group)
            {
                var children = group.Children.Select(Group).Where(g => g != null).Concat(group.Connections.Where(Matches).Select(Leaf)).ToList();
                if (children.Count == 0) return null;
                return new TreeViewItem { Header = group.Name, Tag = group.FullPath, ItemsSource = children, IsExpanded = true };
            }
            // GetGroupTree returns the root's groups plus an optional ungrouped node.
            foreach (var group in workspace.GetGroupTree())
            {
                if (string.IsNullOrEmpty(group.FullPath)) nodes.AddRange(group.Connections.Where(Matches).Select(Leaf));
                else { var node = Group(group); if (node != null) nodes.Add(node); }
            }
            tree.ItemsSource = nodes;
            if (selected != null) tree.SelectedItem = selected;
            status.Text = L10n.Tf("共 {0} 条连接", workspace.LoadAll().Count) + (nodes.Count == 0 ? " · " + L10n.T("暂无匹配连接，可新建或导入。") : "");
        }
        catch (Exception ex) { status.Text = ex.Message; }
    }

    private void FocusSelection()
    {
        Dispatcher.UIThread.Post(() => (tree.SelectedItem as TreeViewItem)?.Focus(), DispatcherPriority.Background);
    }

    private async Task NewConnection()
    {
        var saved = await ConnectionEditor.Show(this, workspace, null, security);
        if (saved != null) { Refresh(saved.Id); FocusSelection(); }
    }
    private async Task NewDeviceConnection()
    {
        var saved = await DeviceConnectionEditor.Show(this, workspace, null, security);
        if (saved != null) { Refresh(saved.Id); FocusSelection(); }
    }
    private async Task EditSelected()
    {
        var config = Selected;
        if (config == null) { status.Text = L10n.T("请先选择连接。"); return; }
        if (config.Protocol == ProtocolType.Telnet || config.Protocol == ProtocolType.Serial)
        {
            var device = await DeviceConnectionEditor.Show(this, workspace, config, security);
            if (device != null) { Refresh(device.Id); FocusSelection(); }
            return;
        }
        if (config.Protocol != ProtocolType.SSH) { status.Text = L10n.T("此编辑器仅支持 SSH；其他协议的导入配置会保留。"); return; }
        if (ConnectionWorkspace.IsOpaque(config.Host) || ConnectionWorkspace.IsOpaque(config.Username))
        { status.Text = L10n.T("连接字段尚未解锁或已损坏，请先在经典端解锁并导出配置。"); return; }
        var saved = await ConnectionEditor.Show(this, workspace, config, security);
        if (saved != null) { Refresh(saved.Id); FocusSelection(); }
    }
    private async Task DeleteSelected()
    {
        var config = Selected;
        if (config == null) { status.Text = L10n.T("请先选择连接。"); return; }
        if (await Dialogs.Choose(this, L10n.T("删除连接"), config.Name, L10n.T("删除")) != 1) return;
        if (closed || security.IsLocked) return;
        workspace.Delete(config.Id); Refresh();
    }
    private async Task SetFolderCredential()
    {
        string group = (tree.SelectedItem as TreeViewItem)?.Tag as string ?? Selected?.GroupPath;
        if (string.IsNullOrEmpty(group)) { status.Text = L10n.T("请先选择分组或分组内连接。"); return; }
        var dialog = new Window { Title = L10n.T("分组凭据"), Width = 440, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var picker = CredentialPicker.Create(security, security.Folders.ResolveByInheritance(group));
        var panel = new StackPanel { Margin = new Thickness(20), Spacing = 12 };
        panel.Children.Add(new TextBlock { Text = group }); panel.Children.Add(picker);
        panel.Children.Add(WorkspaceUi.Button(L10n.T("保存"), () => {
            if (!security.IsLocked)
            {
                string reference = CredentialPicker.Selected(picker);
                if (reference == null) security.Folders.RemoveCredential(group); else security.Folders.SetCredential(group, reference);
                dialog.Close();
            }
            return Task.CompletedTask;
        }, ex => status.Text = ex.Message));
        security.Track(dialog); dialog.Content = panel; await dialog.ShowDialog(this);
    }
    private Task OpenSftp()
    {
        var config = Selected;
        if (config == null) status.Text = L10n.T("请先选择连接。");
        else if (config.Protocol != ProtocolType.SSH)
            status.Text = L10n.T("SFTP 需要 SSH 连接配置。");
        else new SftpWindow(config, security).Show(this);
        return Task.CompletedTask;
    }
    private Task OpenScripts() => new ScriptsWindow(new LogonScriptStore(Path.Combine(root, "config", "logon-scripts.json")), workspace.LoadAll(), security).ShowDialog(this);
    private Task OpenOtp() => new OtpWindow(new Gdterm.Security.Otp.OtpStoreJson(Path.Combine(root, "otp-entries.json"), () => security.MasterPassword), security).ShowDialog(this);
    private Task OpenTools()
    {
        var pane = tabs.SelectedItem is TabItem item && pages.TryGetValue(item, out var selected) ? selected : null;
        new ToolsWindow(security, pane as SshPane).Show(this); return Task.CompletedTask;
    }
    private Task OpenRecordings()
    {
        if (recordingsWindow?.IsVisible == true) { recordingsWindow.Activate(); return Task.CompletedTask; }
        recordingsWindow = new RecordingsWindow(root, security,
            () => tabs.SelectedItem is TabItem tab && pages.TryGetValue(tab, out var pane) ? pane.CaptureTerminal : null,
            () => pages.Values.SelectMany(pane => new[] { pane.CaptureTerminal?.Capture.RecordingPath, pane.CaptureTerminal?.Capture.LogPath }).Where(path => path != null).ToArray());
        recordingsWindow.Closed += (_, _) => recordingsWindow = null;
        recordingsWindow.Show(this); return Task.CompletedTask;
    }
    private Task OpenMacros()
    {
        if (macroWindow?.IsVisible == true) { macroWindow.Activate(); return Task.CompletedTask; }
        macroWindow = new MacroWindow(Path.Combine(root, "macros"), security, () =>
            tabs.SelectedItem is TabItem tab && pages.TryGetValue(tab, out var pane) ? pane.CaptureTerminal : null);
        macroWindow.Closed += (_, _) => macroWindow = null;
        macroWindow.Show(this);
        return Task.CompletedTask;
    }
    private async Task OpenTerminalSettings()
    {
        var config = Selected;
        if (config == null) { status.Text = L10n.T("请先选择连接。"); return; }
        await TerminalProfileEditor.Show(this, workspace, config, security); Refresh(config.Id); FocusSelection();
    }
    private Task ConnectSelected()
    {
        var config = Selected;
        if (config == null) status.Text = L10n.T("请先选择连接。");
        else if (config.Protocol == ProtocolType.Telnet || config.Protocol == ProtocolType.Serial)
        {
            if (config.Protocol == ProtocolType.Telnet &&
                (ConnectionWorkspace.IsOpaque(config.Host) || ConnectionWorkspace.IsOpaque(config.Username)))
                status.Text = L10n.T("连接字段尚未解锁或已损坏，请先在经典端解锁并导出配置。");
            else OpenDevice(config);
        }
        else if (config.Protocol != ProtocolType.SSH) status.Text = L10n.T("现代工作区暂不支持打开此协议配置。");
        else if (ConnectionWorkspace.IsOpaque(config.Host) || ConnectionWorkspace.IsOpaque(config.Username)) status.Text = L10n.T("连接字段尚未解锁或已损坏，请先在经典端解锁并导出配置。");
        else Open(config);
        return Task.CompletedTask;
    }
    private void Open(ConnectionConfig config)
    {
        var pane = new SshPane(detector, audit, config, new LogonScriptStore(Path.Combine(root, "config", "logon-scripts.json")), security);
        AddPage(pane, config?.Name ?? L10n.T("快速连接"));
    }
    private void OpenLocal()
    {
        if (!closed && !security.IsLocked) AddPage(new LocalPane(detector, audit, security), L10n.T("本地终端"));
    }
    private void OpenDevice(ConnectionConfig config)
    {
        if (closed || security.IsLocked) return;
        AddPage(new DevicePane(detector, audit, config, security), config.Name);
    }
    private void AddPage(ISessionPane pane, string title)
    {
        var item = new TabItem { Content = (Control)pane };
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var label = new TextBlock { Text = title, MaxWidth = 180, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(label, label.Text); header.Children.Add(label);
        var close = WorkspaceUi.Button("×", () => CloseTab(item), ex => status.Text = ex.Message);
        close.Padding = new Thickness(6, 2); close.MinHeight = 26;
        Avalonia.Automation.AutomationProperties.SetName(close, L10n.T("关闭标签页"));
        header.Children.Add(close); item.Header = header;
        tabItems.Add(item); pages.Add(item, pane); SyncTabs(item);
    }
    private void SyncTabs(TabItem selected)
    {
        tabs.ItemsSource = tabItems.ToArray(); tabs.SelectedItem = selected;
        Title = "gdterm · " + tabItems.Count;
    }
    private async Task CloseTab(TabItem item)
    {
        if (!pages.TryGetValue(item, out var pane)) return;
        if (pane.HasSession && await Dialogs.Choose(this, L10n.T("关闭活动会话"), L10n.T("关闭后将断开此标签页的连接，是否继续？"), L10n.T("关闭")) != 1) return;
        if (!pages.Remove(item)) return;
        pane.Dispose(); int index = tabItems.IndexOf(item); tabItems.Remove(item);
        SyncTabs(tabItems.Count == 0 ? null : tabItems[Math.Min(index, tabItems.Count - 1)]);
        if (tabItems.Count == 0) Open(null);
    }

    private async Task Import()
    {
        int format = importFormat.SelectedIndex;
        status.Text = L10n.T("请选择要导入的文件。");
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = L10n.T("导入连接配置"), AllowMultiple = false });
        if (closed || security.IsLocked || files.Count == 0) return;
        string path = files[0].TryGetLocalPath() ?? throw new IOException(L10n.T("需要本地文件路径。"));
        var rows = workspace.ReadImport(path, (ConnectionImportFormat)format);
        if (rows.Count == 0) { status.Text = L10n.T("未找到可导入的连接。请检查格式。"); return; }
        string preview = string.Join("\n", rows.Take(12).Select(c => c.Name + " · " + c.Protocol + " · " + c.Host));
        if (await Dialogs.Choose(this, L10n.T("确认导入连接"), L10n.Tf("找到 {0} 条连接；已有记录不会被覆盖。", rows.Count) + "\n" + preview, L10n.T("导入")) != 1) { FocusSelection(); return; }
        if (closed || security.IsLocked) return;
        int count = workspace.Merge(rows); Refresh(); FocusSelection(); status.Text = L10n.Tf("已导入 {0} 条新连接，其余重复项已跳过。", count);
    }
    private async Task Export()
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = L10n.T("导出连接配置"), SuggestedFileName = "connections.json", DefaultExtension = "json" });
        if (closed || security.IsLocked || file == null) return;
        workspace.Export(file.TryGetLocalPath() ?? throw new IOException(L10n.T("需要本地文件路径。")));
        FocusSelection();
        status.Text = L10n.T("连接配置已导出；登录密码不包含在连接文件中。");
    }

    public HostKeyDecision Ask(HostKeyPromptInfo info)
    {
        async Task<HostKeyDecision> Show()
        {
            if (closed || security.IsLocked) return HostKeyDecision.Reject;
            string previous = info.Situation == HostKeySituation.Changed ? "\n" + L10n.T("原指纹：") + info.PreviousSha256Fingerprint : "";
            int choice = await Dialogs.Choose(this, info.Situation == HostKeySituation.Changed ? L10n.T("主机密钥已更改") : L10n.T("确认主机密钥"),
                info.Target + "\n" + info.KeyType + "  " + info.Sha256Fingerprint + previous, L10n.T("仅本次信任"), L10n.T("信任并保存"));
            return closed || security.IsLocked ? HostKeyDecision.Reject : choice == 2 ? HostKeyDecision.AcceptAndSave : choice == 1 ? HostKeyDecision.AcceptOnce : HostKeyDecision.Reject;
        }
        return Dispatcher.UIThread.InvokeAsync(Show).GetAwaiter().GetResult();
    }
    private async void OnClosing(object sender, WindowClosingEventArgs e)
    {
        if (closing || (pages.Values.All(p => !p.HasSession) && !OwnedWindows.OfType<SftpWindow>().Any(w => w.HasSession))) return;
        e.Cancel = true;
        if (askingClose) return;
        askingClose = true;
        try
        {
            if (await Dialogs.Choose(this, L10n.T("关闭活动会话"), L10n.T("退出将断开所有活动连接，是否继续？"), L10n.T("关闭")) == 1)
            { closing = true; Close(); }
        }
        finally { askingClose = false; }
    }
}
