using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Gdterm.Core;
using Gdterm.Core.Models;
using Gdterm.Core.Security;
using Gdterm.Logging;
using Gdterm.Security;
using Gdterm.Terminal;
using Gdterm.Terminal.Transfer;
using Gdterm.UI.Services;

namespace Gdterm.Desktop;

internal sealed class SshWindow : Window, IHostKeyPrompt
{
    private readonly TextBox host = new(), port = new() { Text = "22" }, user = new();
    private readonly TextBox password = new() { PasswordChar = '●' }, key = new();
    private readonly Button browseKey = new() { Content = "…", Width = 52 };
    private readonly StackPanel login = new() { Width = 390, Spacing = 9, Margin = new Thickness(24) };
    private readonly TextBlock status = new() { Margin = new Thickness(12, 6), TextWrapping = TextWrapping.Wrap };
    private readonly ContentControl body = new();
    private readonly WrapPanel actions = new() { IsVisible = false, Margin = new Thickness(6, 0) };
    private readonly ScrollViewer form;
    private CommandGate gate;
    private readonly AuditLogger audit;
    private TerminalSession session;
    private TerminalView terminal;
    private SessionFileTransfer transfer;
    private bool closed, connecting, choosingZmodem;

    public SshWindow(string root)
    {
        Title = "gdterm · SSH"; Width = 900; Height = 620; MinWidth = 470; MinHeight = 350;
        string config = Path.Combine(root, "config");
        Directory.CreateDirectory(config);
        gate = new CommandGate(new DangerousCommandDetector(Path.Combine(config, "dangerous-commands.json")));
        audit = new AuditLogger(Path.Combine(root, "logs"));
        login.Children.Add(new TextBlock { Text = "SSH", FontSize = 22 });
        Field(L10n.T("主机"), host); Field(L10n.T("端口"), port); Field(L10n.T("用户名"), user);
        Field(L10n.T("私钥文件（可选）"), key);
        browseKey.Click += async (_, _) =>
        {
            try {
                var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = L10n.T("选择 SSH 私钥"), AllowMultiple = false });
                if (files.Count > 0) key.Text = files[0].TryGetLocalPath() ?? "";
            } catch (Exception ex) { status.Text = ex.Message; }
        };
        login.Children.Add(browseKey);
        Field(L10n.T("密码或私钥口令"), password);
        Add(login, L10n.T("连接到主机"), Connect);
        Add(actions, L10n.T("上传"), () => Transfer(SessionTransferOperation.Upload));
        Add(actions, L10n.T("下载"), () => Transfer(SessionTransferOperation.Download));
        Add(actions, L10n.T("免安装下载"), DownloadRemote);
        Add(actions, L10n.T("取消传输"), () => {
            if (transfer != null) transfer.Cancel(false);
            else if (session?.IsZmodemReceiving == true) session.CancelZmodemReceive();
            return Task.CompletedTask;
        });
        Add(actions, L10n.T("断开连接"), () => { Disconnect(); return Task.CompletedTask; });
        form = new ScrollViewer { Content = login, HorizontalContentAlignment = HorizontalAlignment.Center };
        var layout = new DockPanel();
        DockPanel.SetDock(actions, Dock.Top); DockPanel.SetDock(status, Dock.Bottom);
        layout.Children.Add(actions); layout.Children.Add(status); layout.Children.Add(body);
        Content = layout; body.Content = form;
        Opened += (_, _) => host.Focus();
        Closed += (_, _) => { closed = true; Disconnect(); audit.Dispose(); };
    }

    private void Field(string label, TextBox editor)
    {
        login.Children.Add(new TextBlock { Text = label });
        login.Children.Add(editor);
    }

    private void Add(Panel panel, string label, Func<Task> execute)
    {
        var button = new Button { Content = label, Margin = new Thickness(3), Padding = new Thickness(14, 6) };
        button.Click += async (_, _) => {
            try { await execute(); } catch (Exception ex) { status.Text = ex.Message; }
        };
        panel.Children.Add(button);
    }

    private async Task Connect()
    {
        if (session != null || closed || connecting) return;
        if (string.IsNullOrWhiteSpace(host.Text) || string.IsNullOrWhiteSpace(user.Text) ||
            !int.TryParse(port.Text, out int n) || n < 1 || n > 65535)
        { status.Text = L10n.T("请填写主机、端口和用户名。"); return; }
        var config = new ConnectionConfig { Id = Guid.NewGuid().ToString(), Host = host.Text.Trim(), Port = n, Username = user.Text.Trim() };
        var credential = new CredentialPayload { Username = config.Username };
        string privateKey = key.Text?.Trim();
        string secret = password.Text;
        password.Text = "";
        try
        {
            if (string.IsNullOrEmpty(privateKey)) credential.Password = secret;
            else { credential.SshPrivateKey = File.ReadAllBytes(privateKey); credential.SshPrivateKeyPassphrase = secret; }
            secret = null;
        }
        catch
        {
            secret = null;
            credential.ClearSecrets();
            throw;
        }
        gate = new CommandGate(gate.Detector);
        var ssh = SshSessionFactory.Create(new TerminalEndpoint { Host = config.Host, Port = n });
        var view = new TerminalView(ssh, Confirm, msg => status.Text = msg,
            command => audit.LogCommand(config.Id, command), TerminalProfile.FromMetadata(config.Metadata));
        session = ssh; terminal = view; connecting = true;
        ssh.ZmodemReceiveRequested += (_, _) => Dispatcher.UIThread.Post(() => PickTransferFiles(ssh, false));
        ssh.ZmodemSendRequested += (_, _) => Dispatcher.UIThread.Post(() => PickTransferFiles(ssh, true));
        ssh.Disconnected += (_, _) => Dispatcher.UIThread.Post(() => { if (session == ssh && !connecting) Disconnect(); });
        body.Content = view; actions.IsVisible = true;
        status.Text = L10n.T("正在连接") + " " + config.Host;
        bool connected = false;
        try
        {
            int rows = view.Engine.Rows, columns = view.Engine.Columns;
            await Task.Run(() => ssh.Connect(config, credential, rows, columns));
            if (closed || session != ssh) return;
            ssh.Resize(view.Engine.Columns, view.Engine.Rows);
            connected = ssh.IsConnected;
            if (connected) { status.Text = config.Username + "@" + config.Host + ":" + n; view.Focus(); }
        }
        finally
        {
            connecting = false;
            credential.ClearSecrets();
            if (!connected)
            {
                if (session == ssh) Disconnect();
                // Connect may have acquired resources after the window was closed.
                ssh.Dispose();
            }
        }
    }

    private void Disconnect()
    {
        var old = session; session = null;
        transfer?.Disconnect(); transfer = null;
        terminal?.Dispose(); terminal = null;
        // Connect owns the instance until it returns. Avoid Dispose racing SSH.NET's Connect.
        if (!connecting) old?.Dispose();
        if (!closed) { actions.IsVisible = false; body.Content = form; status.Text = L10n.T("已断开"); host.Focus(); }
    }

    public HostKeyDecision Ask(HostKeyPromptInfo info)
    {
        async Task<HostKeyDecision> Show()
        {
            var target = session;
            if (closed || target == null) return HostKeyDecision.Reject;
            string previous = info.Situation == HostKeySituation.Changed ? "\n" + L10n.T("原指纹：") + info.PreviousSha256Fingerprint : "";
            int choice = await Dialogs.Choose(this, info.Situation == HostKeySituation.Changed ? L10n.T("主机密钥已更改") : L10n.T("确认主机密钥"),
                info.Target + "\n" + info.KeyType + "  " + info.Sha256Fingerprint + previous, L10n.T("仅本次信任"), L10n.T("信任并保存"));
            if (closed || session != target) return HostKeyDecision.Reject;
            return choice == 2 ? HostKeyDecision.AcceptAndSave : choice == 1 ? HostKeyDecision.AcceptOnce : HostKeyDecision.Reject;
        }
        return Dispatcher.UIThread.InvokeAsync(Show).GetAwaiter().GetResult();
    }

    private async Task<bool> Confirm(string text, InputSource source)
    {
        var target = session;
        if (closed || target?.IsConnected != true) return false;
        bool allowed = await DangerousCommandPrompt.ConfirmAsync(decision => Dialogs.ConfirmCommand(this, decision),
            message => status.Text = message, null, gate, text, source, audit, session?.Hostname);
        return allowed && !closed && session == target && target.IsConnected;
    }

    private async void PickTransferFiles(TerminalSession ssh, bool upload)
    {
        if (closed || session != ssh || !ssh.IsConnected || choosingZmodem ||
            (upload ? !ssh.IsZmodemSendPending : !ssh.IsZmodemReceivePending)) return;
        choosingZmodem = true;
        try
        {
            if (upload)
            {
                var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = true, Title = L10n.T("上传") });
                if (session != ssh || !ssh.IsZmodemSendPending) return;
                if (files.Count > 0) { ssh.StartZmodemSend(files.Select(f => f.TryGetLocalPath() ?? throw new IOException(L10n.T("需要本地文件路径。"))).ToArray()); return; }
            }
            else
            {
                var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = L10n.T("选择下载目录") });
                if (session != ssh || !ssh.IsZmodemReceivePending) return;
                if (folders.Count > 0 && folders[0].TryGetLocalPath() is string dir) { ssh.StartZmodemReceive(dir); return; }
            }
            ssh.CancelZmodemReceive();
        }
        catch (Exception ex) { if (session == ssh) { ssh.CancelZmodemReceive(); status.Text = ex.Message; } }
        finally { choosingZmodem = false; terminal?.Focus(); }
    }

    private async Task DownloadRemote()
    {
        var ssh = session;
        if (ssh == null || !ssh.IsConnected || transfer != null || ssh.IsZmodemReceiving || selecting || choosingZmodem) return;
        selecting = true;
        try
        {
            string path = await Dialogs.Path(this, L10n.T("下载远端文件（免安装）"), "");
            if (string.IsNullOrWhiteSpace(path) || session != ssh || !ssh.IsConnected) return;
            string command = PortableDownloadCommand.Build(path);
            if (!await Confirm(command, InputSource.Programmatic) || session != ssh || !ssh.IsConnected) return;
            ssh.SendInput(command);
            status.Text = L10n.T("正在通过当前 SSH 会话下载；请等待传输完成。");
        }
        catch (Exception ex) { if (session == ssh) status.Text = ex.Message; }
        finally { selecting = false; terminal?.Focus(); }
    }

    private bool selecting;
    private async Task Transfer(SessionTransferOperation op)
    {
        var ssh = session;
        if (ssh == null || !ssh.IsConnected || transfer != null || ssh.IsZmodemReceiving || selecting || choosingZmodem) return;
        selecting = true;
        SessionFileTransfer current = null;
        try
        {
            var request = new SessionTransferRequest { Operation = op };
            if (op == SessionTransferOperation.Upload)
            {
                var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = true, Title = L10n.T("上传") });
                if (files.Count == 0) return;
                request.LocalPaths = files.Select(f => f.TryGetLocalPath() ?? throw new IOException(L10n.T("需要本地文件路径。"))).ToArray();
            }
            else
            {
                var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = L10n.T("选择下载目录") });
                if (folders.Count == 0) return;
                request.LocalDirectory = folders[0].TryGetLocalPath() ?? throw new IOException(L10n.T("需要本地文件路径。"));
            }
            if (closed || session != ssh || !ssh.IsConnected || ssh.IsZmodemReceiving) return;
            request.RemotePath = await Dialogs.Path(this, op == SessionTransferOperation.Upload ? L10n.T("远端目录") : L10n.T("远端文件路径"), op == SessionTransferOperation.Upload ? "." : "");
            if (string.IsNullOrWhiteSpace(request.RemotePath) || session != ssh || !ssh.IsConnected || ssh.IsZmodemReceiving) return;
            current = ssh.PrepareFileTransfer(); transfer = current;
            string launch = current.LaunchCommand(false);
            if (!await Confirm(launch, InputSource.Programmatic) || session != ssh || !ssh.IsConnected) return;
            ssh.SendInput(launch);
            current.Progress += (_, p) => Dispatcher.UIThread.Post(() => { if (transfer == current) status.Text = p.Path + "  " + p.Bytes + "/" + p.Total; });
            var result = await current.RunAsync(request, context => Dispatcher.UIThread.InvokeAsync(async () =>
                session == ssh && !closed && await Dialogs.Choose(this, L10n.T("确认当前远端位置"),
                    context + "\n" + (op == SessionTransferOperation.Upload ? string.Join("\n", request.LocalPaths) + " → " + request.RemotePath : request.RemotePath + " → " + request.LocalDirectory),
                    L10n.T("确定")) == 1 && session == ssh && !closed && ssh.IsConnected).GetAwaiter().GetResult());
            if (session == ssh) status.Text = L10n.T("传输完成") + "  " + string.Join(", ", result.SavedPaths);
        }
        catch (OperationCanceledException) { if (session == ssh) status.Text = L10n.T("已取消"); }
        finally
        {
            if (current != null) ssh.FinishFileTransfer(current);
            if (transfer == current) transfer = null;
            selecting = false; terminal?.Focus();
        }
    }
}
