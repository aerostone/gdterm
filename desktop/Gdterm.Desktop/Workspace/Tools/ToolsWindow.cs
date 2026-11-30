using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.Input;
using Avalonia.VisualTree;
using Gdterm.Core;
using Gdterm.Tools;
using Gdterm.Tools.Models;
using Gdterm.Tools.Modules;

namespace Gdterm.Desktop;

internal sealed class ToolsWindow : Window
{
    private readonly WorkspaceSecurity security;
    private readonly Func<CancellationToken, ISshRemoteSession> remoteTarget;
    private readonly string targetLabel;
    private readonly CancellationTokenSource lifetime = new();
    private readonly List<IToolModule> modules = new();
    private readonly TextBox output = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, MinHeight = 140, Margin = new Thickness(3, 10) };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(3, 8) };
    private readonly TabControl tabs = new();
    private CancellationTokenSource operation;
    private PortScannerTool ports;
    private bool closed;
    private bool Allowed => !closed && !security.IsLocked;

    public ToolsWindow(WorkspaceSecurity security, SshPane source)
    {
        this.security = security; remoteTarget = source?.CaptureToolTarget(); targetLabel = source?.TargetLabel;
        Title = L10n.T("工具箱"); Width = 950; Height = 720; MinWidth = 660; MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; security.Track(this);
        var pages = new List<TabItem>();
        void Page(string title, Control control) => pages.Add(new TabItem { Header = title, Content = new ScrollViewer { Content = control, MaxHeight = 300 } });
        Page(L10n.T("网络诊断"), Diagnostics()); Page(L10n.T("端口扫描"), PortScan());
        Page(L10n.T("网络扫描"), NetworkScan()); Page(L10n.T("时间同步"), Time());
        Page(L10n.T("证书安装器"), Certificates()); Page(L10n.T("仓库配置"), Repositories());
        tabs.ItemsSource = pages;
        void FocusTarget() => this.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => !t.IsReadOnly && t.IsVisible)?.Focus();
        Opened += (_, _) => FocusTarget();
        KeyDown += (_, e) => {
            if (e.Key == Key.Escape && operation == null) { e.Handled = true; Close(); }
            else if (e.KeyModifiers == KeyModifiers.Control && e.Key >= Key.D1 && e.Key <= Key.D6)
            { e.Handled = true; tabs.SelectedIndex = (int)e.Key - (int)Key.D1; Dispatcher.UIThread.Post(FocusTarget); }
        };
        var actions = new WrapPanel();
        actions.Children.Add(WorkspaceUi.Button(L10n.T("停止"), () => { operation?.Cancel(); ports?.CancelScan(); return Task.CompletedTask; }, ex => status.Text = ex.Message));
        actions.Children.Add(WorkspaceUi.Button(L10n.T("清空"), () => { output.Text = ""; return Task.CompletedTask; }, ex => status.Text = ex.Message));
        actions.Children.Add(WorkspaceUi.Button(L10n.T("复制输出"), CopyOutput, ex => status.Text = ex.Message));
        actions.Children.Add(WorkspaceUi.Button(L10n.T("导出"), Export, ex => status.Text = ex.Message));
        var target = new TextBlock { Margin = new Thickness(3, 8), TextWrapping = TextWrapping.Wrap,
            Text = L10n.T("远程工具连接配置目标；不跟随终端内手动跳转。") + "\n" + (targetLabel ?? L10n.T("未连接远程SSH")) };
        var layout = new DockPanel { Margin = new Thickness(16) };
        foreach (var control in new Control[] { target, tabs, actions }) { DockPanel.SetDock(control, Dock.Top); layout.Children.Add(control); }
        DockPanel.SetDock(status, Dock.Bottom); layout.Children.Add(status); layout.Children.Add(output); Content = layout;
        void Locked() { if (security.IsLocked) Close(); }
        security.Changed += Locked;
        Closed += (_, _) => {
            closed = true; lifetime.Cancel(); operation?.Cancel(); ports?.CancelScan();
            security.Changed -= Locked;
            foreach (var module in modules) module.Dispose();
            // The active task releases its own token after the worker has stopped.
            lifetime.Dispose();
        };
    }

    private T Use<T>(T module) where T : IToolModule { module.LoadConfig(); modules.Add(module); return module; }
    private StackPanel Fields() => new() { Spacing = 8, Margin = new Thickness(8) };
    private void Add(Panel panel, string text, Func<CancellationToken, Task> action, Func<string> confirmation = null)
        => panel.Children.Add(WorkspaceUi.Button(text, () => Run(action, confirmation), ex => status.Text = ex.Message));
    private void Print(string text)
    {
        Dispatcher.UIThread.Post(() => {
            if (!Allowed) return;
            string combined = (output.Text ?? "") + text + Environment.NewLine;
            output.Text = combined.Length > 250000 ? combined.Substring(combined.Length - 250000) : combined;
            output.CaretIndex = output.Text.Length;
        });
    }
    private void Print(RemoteCommandResult result) => Print(result.Command + "\n" + result.Stdout + "\n" + result.Stderr + "\nexit=" + result.ExitCode);
    private async Task Run(Func<CancellationToken, Task> action, Func<string> confirmation)
    {
        if (!Allowed || operation != null) return;
        using (var current = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token))
        {
            operation = current; tabs.IsEnabled = false;
            try
            {
                if (confirmation != null && await Dialogs.Choose(this, L10n.T("确认系统变更"), confirmation(), L10n.T("继续")) != 1) return;
                if (!Allowed) return;
                await action(current.Token); current.Token.ThrowIfCancellationRequested();
                if (Allowed) status.Text = L10n.T("已完成");
            }
            catch (OperationCanceledException) { if (Allowed) status.Text = L10n.T("已取消"); }
            catch (Exception ex) { if (Allowed) status.Text = ex.Message; }
            finally { operation = null; if (!closed) tabs.IsEnabled = true; }
        }
    }
    private void Bind(IRemoteToolModule module, CancellationToken token)
    {
        var remote = remoteTarget?.Invoke(token);
        if (remote == null || !remote.IsConnected) throw new InvalidOperationException(L10n.T("未连接远程SSH"));
        module.SetSshSession(remote);
    }
    private async Task Execute(Func<RemoteCommandResult> execute, CancellationToken token)
    {
        var result = await Task.Run(execute, token); token.ThrowIfCancellationRequested(); Print(result);
        if (!result.IsSuccess) throw new InvalidOperationException(result.Stderr ?? ("exit=" + result.ExitCode));
    }
    private async Task Export()
    {
        if (!Allowed) return;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = L10n.T("导出"), SuggestedFileName = "tools.txt" });
        if (file != null && Allowed) await System.IO.File.WriteAllTextAsync(file.TryGetLocalPath() ?? throw new System.IO.IOException(L10n.T("需要本地文件路径。")), output.Text ?? "");
    }
    private async Task CopyOutput()
    {
        if (!Allowed) return;
        var clipboard = Clipboard ?? throw new InvalidOperationException(L10n.T("剪贴板不可用。"));
        await clipboard.SetTextAsync(output.SelectedText is { Length: > 0 } selected ? selected : output.Text ?? "");

    }
    private Control Diagnostics()
    {
        var tool = Use(new NetworkDiagnosticsTool()); var panel = Fields();
        var target = new TextBox { Text = "localhost" };
        var kind = new ComboBox { ItemsSource = Enum.GetValues<DiagnosticKind>(), SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var count = new TextBox { Text = "4" };
        WorkspaceUi.Field(panel, L10n.T("目标"), target); WorkspaceUi.Field(panel, L10n.T("类型"), kind); WorkspaceUi.Field(panel, L10n.T("次数"), count);
        Add(panel, L10n.T("执行"), async ct => {
            if (!int.TryParse(count.Text, out int n) || n < 1 || n > 100) throw new ArgumentException(L10n.T("请输入有效参数。"));
            int code = await tool.RunAsync((DiagnosticKind)kind.SelectedItem, target.Text, n, Print, ct);
            if (code != 0) throw new InvalidOperationException("exit=" + code);
        }); return panel;
    }
    private Control PortScan()
    {
        ports = Use(new PortScannerTool()); var panel = Fields();
        var host = new TextBox { Text = "127.0.0.1" }; var start = new TextBox { Text = "22" }; var end = new TextBox { Text = "22" };
        WorkspaceUi.Field(panel, L10n.T("主机"), host); WorkspaceUi.Field(panel, L10n.T("起始端口"), start); WorkspaceUi.Field(panel, L10n.T("结束端口"), end);
        Add(panel, L10n.T("扫描"), async ct => {
            if (string.IsNullOrWhiteSpace(host.Text) || !int.TryParse(start.Text, out int from) || !int.TryParse(end.Text, out int to) || from < 1 || to > 65535 || from > to)
                throw new ArgumentException(L10n.T("请输入有效参数。"));
            using (ct.Register(ports.CancelScan))
            {
                var results = await ports.ScanAsync(host.Text.Trim(), from, to); ct.ThrowIfCancellationRequested();
                foreach (var result in results) Print(result.Host + ":" + result.Port + " " + (result.IsOpen ? "OPEN" : "CLOSED") + " " + result.Service);
            }
        }); return panel;
    }
    private Control NetworkScan()
    {
        var tool = Use(new NetworkScannerTool()); var panel = Fields();
        var target = new TextBox { Text = "127.0.0.1" }; WorkspaceUi.Field(panel, L10n.T("目标"), target);
        var row = new WrapPanel(); panel.Children.Add(row);
        Add(row, "DNS", async ct => { string host = target.Text; var r = await tool.QueryDnsAsync(host, ct); if (!r.IsSuccess) throw new InvalidOperationException(r.Error); Print(string.Join("\n", r.IPAddresses)); });
        Add(row, "WHOIS", async ct => { string host = target.Text; Print(await tool.WhoisQueryAsync(host, ct, true)); });
        Add(row, L10n.T("子网计算"), ct => { var r = tool.CalculateSubnet(target.Text) ?? throw new ArgumentException(L10n.T("请输入有效参数。")); Print(r.CIDR + "\n" + r.NetworkAddress + " / " + r.SubnetMask + "\n" + r.FirstHost + "–" + r.LastHost + "\n" + r.HostCount); return Task.CompletedTask; });
        Add(row, L10n.T("扫描"), async ct => { var results = await tool.ScanSubnetAsync(target.Text, cancellationToken: ct); foreach (var r in results.Where(r => r.IsAlive)) Print(r.IP + " " + r.HostName + " " + r.LatencyMs + "ms"); });
        Add(row, "Traceroute", async ct => { string host = target.Text; var results = await Task.Run(() => tool.TracerouteAsync(host, 30, ct), ct); foreach (var r in results) Print(r.Hop + " " + r.Address + " " + r.LatencyMs + "ms"); });
        Add(row, "Ping", ct => tool.PingMonitorAsync(target.Text, 10, 1000, r => Print(r.Address + " " + r.Status + " " + r.LatencyMs + "ms"), ct));
        return panel;
    }
    private Control Time()
    {
        var tool = Use(new TimeSyncTool()); var panel = Fields(); var server = new TextBox { Text = "pool.ntp.org" };
        WorkspaceUi.Field(panel, "NTP", server); var row = new WrapPanel(); panel.Children.Add(row);
        Add(row, L10n.T("查询本机时间"), ct => Execute(() => tool.QueryLocalTime(ct), ct));
        Add(row, L10n.T("同步本机时间"), ct => { string target = server.Text; return Execute(() => tool.SyncLocalTime(target, ct), ct); }, () => L10n.T("同步本机时间") + "\n" + Environment.MachineName + "\nNTP: " + server.Text);
        Add(row, L10n.T("查询远端时间"), ct => { Bind(tool, ct); return Execute(tool.QueryRemoteTime, ct); });
        Add(row, L10n.T("同步远端时间"), ct => { Bind(tool, ct); string target = server.Text; return Execute(() => tool.SyncRemoteTime(target), ct); }, () => L10n.T("同步远端时间") + "\n" + targetLabel + "\nNTP: " + server.Text);
        return panel;
    }
    private Control Certificates()
    {
        var tool = Use(new CertificateInstallerTool()); var panel = Fields(); var path = new TextBox();
        WorkspaceUi.Field(panel, L10n.T("证书路径"), path); var root = new CheckBox { Content = L10n.T("信任根证书") }; panel.Children.Add(root);
        panel.Children.Add(WorkspaceUi.Button(L10n.T("选择文件"), async () => {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = false });
            if (Allowed && files.Count > 0) path.Text = files[0].TryGetLocalPath() ?? "";
        }, ex => status.Text = ex.Message));
        var row = new WrapPanel(); panel.Children.Add(row);
        string Detail(string action, string host) => action + "\n" + host + "\n" + path.Text + "\n" + L10n.T("信任根证书") + ": " + (root.IsChecked == true);
        Add(row, L10n.T("查看证书"), ct => { string file = path.Text; return Execute(() => tool.InspectCert(file, ct), ct); });
        Add(row, L10n.T("安装到本机"), ct => { string file = path.Text; bool trusted = root.IsChecked == true; return Execute(() => tool.InstallLocal(file, trusted, ct), ct); }, () => Detail(L10n.T("安装到本机"), Environment.MachineName));
        Add(row, L10n.T("安装到远端"), ct => { Bind(tool, ct); string file = path.Text; bool trusted = root.IsChecked == true; return Execute(() => tool.InstallRemote(file, trusted), ct); }, () => Detail(L10n.T("安装到远端"), targetLabel));
        return panel;
    }
    private Control Repositories()
    {
        var tool = Use(new RepoConfigTool()); var panel = Fields(); var name = new TextBox(); var url = new TextBox();
        WorkspaceUi.Field(panel, L10n.T("名称"), name); WorkspaceUi.Field(panel, "URL", url);
        var enabled = new CheckBox { Content = L10n.T("启用"), IsChecked = true }; panel.Children.Add(enabled);
        var row = new WrapPanel(); panel.Children.Add(row);
        Add(row, L10n.T("列出仓库"), ct => { Bind(tool, ct); return Execute(tool.ListRepos, ct); });
        Add(row, L10n.T("添加仓库"), ct => { Bind(tool, ct); string title = name.Text, address = url.Text; bool on = enabled.IsChecked == true; return Execute(() => tool.AddRepo(title, address, on), ct); }, () => L10n.T("添加仓库") + "\n" + targetLabel + "\n" + name.Text + "\n" + url.Text + "\n" + L10n.T("启用") + ": " + (enabled.IsChecked == true));
        Add(row, L10n.T("删除仓库"), ct => { Bind(tool, ct); string title = name.Text; return Execute(() => tool.RemoveRepo(title), ct); }, () => L10n.T("删除仓库") + "\n" + targetLabel + "\n" + name.Text);
        return panel;
    }
}
