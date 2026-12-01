using Gdterm.ApplicationServices;
using System;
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
using Gdterm.Core;
using Gdterm.Connections;
using Gdterm.Core.Models;
using Gdterm.Core.Security;
using Gdterm.Logging;
using Gdterm.Security;
using Gdterm.Terminal;
using Gdterm.Terminal.Transfer;
using Gdterm.UI.Services;
using Gdterm.Tunnel;
using System.Threading;
using Gdterm.Tools;

namespace Gdterm.Desktop;

internal sealed class SshPane : UserControl, ISessionPane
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
    private SessionTransferOperation transferOperation;
    private TunnelManager tunnel;
    private MacroRecorder macroRecorder = new();
    private CancellationTokenSource macroReplay;
    private bool closed, connecting, choosingZmodem;

    private readonly LogonScriptStore logonScripts;
    private readonly ConnectionConfig savedConfig;
    private readonly WorkspaceSecurity security;
    private bool Allowed => !closed && security?.IsLocked != true;
    private Window Owner => (Window)TopLevel.GetTopLevel(this);
    private IStorageProvider StorageProvider => TopLevel.GetTopLevel(this).StorageProvider;
    public TerminalView CaptureTerminal => terminal;
    public bool HasSession => session != null || connecting;
    public bool IsConnected => Allowed && session?.IsConnected == true;
    public bool IsMacroRecording => macroRecorder?.IsRecording == true;
    public int MacroStepCount => macroRecorder?.StepCount ?? 0;
    public object MacroSessionIdentity => session;
    public string TargetLabel => session?.Hostname;
    public Func<CancellationToken, ISshRemoteSession> CaptureToolTarget()
    {
        var target = session;
        return cancellation => session == target ? ToolSession(cancellation) : null;
    }
    public ISshRemoteSession ToolSession(CancellationToken cancellation)
    {
        var target = session;
        if (!Allowed || target?.IsConnected != true) return null;
        var remote = SshNetRemoteSession.FromClientObject(target.TryGetSshClient(), cancellation);
        return remote == null ? null : new ToolRemoteSession(remote,
            () => Allowed && session == target && target.IsConnected,
            command => Confirm(command, InputSource.Programmatic), cancellation);
    }

    public SshPane(DangerousCommandDetector detector, AuditLogger audit, ConnectionConfig config = null, LogonScriptStore logonScripts = null, WorkspaceSecurity security = null)
    {
        this.security = security;
        this.logonScripts = logonScripts;
        savedConfig = config;
        if (config != null) { host.Text = config.Host; port.Text = config.Port.ToString(); user.Text = config.Username; }
        gate = new CommandGate(detector);
        this.audit = audit;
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
        login.Children.Add(new TextBlock { Text = L10n.T("留空使用凭据库；临时密码或私钥可在连接时输入。"), TextWrapping = TextWrapping.Wrap });
        Add(login, L10n.T("连接到主机"), Connect);
        Add(actions, L10n.T("上传"), () => Transfer(SessionTransferOperation.Upload));
        Add(actions, L10n.T("下载"), () => Transfer(SessionTransferOperation.Download));
        Add(actions, L10n.T("保存命令完整输出"), () => Transfer(SessionTransferOperation.Command));
        Add(actions, L10n.T("暂停传输"), () => { if (transfer != null && transferOperation != SessionTransferOperation.Command) transfer.Cancel(true); return Task.CompletedTask; });
        Add(actions, L10n.T("免安装下载"), DownloadRemote);
        Add(actions, L10n.T("搜索/导出缓冲"), ShowBuffer);
        TerminalCaptureActions.Add(actions, () => terminal, security);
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
        AddHandler(InputElement.KeyDownEvent, async (_, e) => {
            if (!Allowed || e.KeyModifiers != (KeyModifiers.Control | KeyModifiers.Alt)) return;
            SessionTransferOperation? operation = e.Key == Key.U ? SessionTransferOperation.Upload :
                e.Key == Key.D ? SessionTransferOperation.Download : e.Key == Key.E ? SessionTransferOperation.Command : null;
            if (operation == null) return;
            e.Handled = true;
            try { await Transfer(operation.Value); } catch (Exception ex) { status.Text = ex.Message; }
        }, RoutingStrategies.Tunnel);
        AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() => { if (session == null) host.Focus(); else terminal?.Focus(); });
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
        if (session != null || !Allowed || connecting) return;
        if (string.IsNullOrWhiteSpace(host.Text) ||
            !int.TryParse(port.Text, out int n) || n < 1 || n > 65535)
        { status.Text = L10n.T("请填写主机、端口和用户名。"); return; }
        if (ConnectionWorkspace.IsOpaque(host.Text) || ConnectionWorkspace.IsOpaque(user.Text))
        { status.Text = L10n.T("连接字段尚未解锁或已损坏，请先在经典端解锁并导出配置。"); return; }
        var config = savedConfig ?? new ConnectionConfig { Id = Guid.NewGuid().ToString(), Protocol = Gdterm.Core.Enums.ProtocolType.SSH };
        config.Host = host.Text.Trim(); config.Port = n; config.Username = user.Text.Trim();
        string secret = password.Text;
        password.Text = "";
        CredentialPayload credential;
        try { credential = string.IsNullOrEmpty(secret) && string.IsNullOrWhiteSpace(key.Text) ? security?.Credentials.Resolve(config) : null;
            if (credential == null)
            {
                credential = CredentialResolver.CreateRuntimeCredential(config.Username, secret, key.Text);
                security?.Credentials.PopulateHopCredentials(config, credential);
            } }
        finally { secret = null; }
        if (string.IsNullOrWhiteSpace(credential.Username))
        { credential.ClearSecrets(); status.Text = L10n.T("请填写主机、端口和用户名。"); return; }
        gate = new CommandGate(gate.Detector);
        TerminalSession ssh = null;
        bool connected = false;
        try
        {
            ssh = SshSessionFactory.Create(new TerminalEndpoint { Host = config.Host, Port = n });
            var view = new TerminalView(ssh, Confirm, msg => status.Text = msg,
                command => audit.LogCommand(config.Id, command), TerminalProfile.FromMetadata(config.Metadata), () => Allowed && macroReplay == null,
                input => { if (Allowed && session == ssh) macroRecorder?.RecordInput(input); });
            view.ConfigureCapture(config, security.DataRoot);
            view.FindRequested += async () => { try { await ShowBuffer(); } catch (Exception ex) { status.Text = ex.Message; } };
            session = ssh; terminal = view; connecting = true; login.IsEnabled = false;
            ssh.ZmodemReceiveRequested += (_, _) => Dispatcher.UIThread.Post(() => PickTransferFiles(ssh, false));
            ssh.ZmodemSendRequested += (_, _) => Dispatcher.UIThread.Post(() => PickTransferFiles(ssh, true));
            ssh.Disconnected += (_, _) => Dispatcher.UIThread.Post(() => { if (session == ssh && !connecting) Disconnect(); });
            body.Content = view; actions.IsVisible = true;
            status.Text = L10n.T("正在连接") + " " + config.Host;
            int rows = view.Engine.Rows, columns = view.Engine.Columns;
            if (config.RequiresTunnel)
            {
                tunnel = new TunnelManager();
                var endpoint = await tunnel.EstablishAsync(config, credential, CancellationToken.None);
                if (!Allowed || session != ssh) return;
                await Task.Run(() => ssh.ConnectViaTunnel(config, credential, endpoint, rows, columns));
            }
            else await Task.Run(() => ssh.Connect(config, credential, rows, columns));
            if (!Allowed || session != ssh) return;
            ssh.Resize(view.Engine.Columns, view.Engine.Rows);
            connected = ssh.IsConnected;
            if (connected) { status.Text = config.Username + "@" + config.Host + ":" + n; view.Focus(); }
        }
        finally
        {
            connecting = false; login.IsEnabled = true;
            credential.ClearSecrets();
            if (!connected)
            {
                if (ssh != null && session == ssh) Disconnect(restoreFormFocus: true);
                // Connect may have acquired resources after the window was closed.
                ssh?.Dispose();
            }
        }
        if (connected && session == ssh && logonScripts != null)
            await new LogonScriptWorkflow(audit).RunAsync(logonScripts.Load(), config, ssh,
                text => Confirm(text, InputSource.LogonScript), () => Allowed && session == ssh);
    }

    public void SetLocked(bool locked)
    {
        IsEnabled = !locked;
        if (!locked) return;
        terminal?.Capture.Stop();
        CancelMacroReplay();
        DiscardMacroRecording();
        password.Text = ""; key.Text = "";
        transfer?.Cancel(false);
        session?.CancelZmodemReceive();
    }

    public void StartMacroRecording()
    {
        if (!IsConnected || macroReplay != null) throw new InvalidOperationException(L10n.T("当前终端未连接或正在回放。"));
        DiscardMacroRecording();
        macroRecorder = new MacroRecorder();
        macroRecorder.StartRecording();
    }

    public MacroRecorder StopMacroRecording()
    {
        if (!IsMacroRecording) return null;
        macroRecorder.StopRecording();
        var completed = macroRecorder;
        macroRecorder = new MacroRecorder();
        return completed;
    }

    public async Task<bool> ReplayMacroAsync(MacroRecorder macro, double speed, CancellationToken cancellationToken)
    {
        var target = session;
        if (!Allowed || target?.IsConnected != true || macroReplay != null || IsMacroRecording) return false;
        var current = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        macroReplay = current;
        try
        {
            return await new MacroWorkflow().ReplayAsync(macro, target,
                (text, source) => Confirm(text, source),
                () => Allowed && session == target && target.IsConnected,
                speed, current.Token);
        }
        finally
        {
            if (macroReplay == current) macroReplay = null;
            current.Dispose();
        }
    }

    private void CancelMacroReplay()
    {
        try { macroReplay?.Cancel(); } catch (ObjectDisposedException) { }
    }

    private void DiscardMacroRecording()
    {
        if (macroRecorder == null) return;
        try { if (macroRecorder.IsRecording) macroRecorder.StopRecording(); } catch { }
        macroRecorder.Dispose();
        macroRecorder = new MacroRecorder();
    }
    public void FocusInput() { if (session == null) host.Focus(); else terminal?.Focus(); }
    private async Task ShowBuffer()
    {
        var current = terminal;
        if (!Allowed || current == null) return;
        await new TerminalBufferWindow(current.Engine, session?.Hostname, security,
            () => { if (Allowed && terminal == current) current.InvalidateVisual(); }).ShowDialog(Owner);
    }

    private void Disconnect(bool restoreFormFocus = false)
    {
        bool restoreFocus = restoreFormFocus || (Owner?.IsActive == true && terminal?.IsKeyboardFocusWithin == true);
        CancelMacroReplay();
        DiscardMacroRecording();
        var old = session; session = null;
        transfer?.Disconnect(); transfer = null;
        terminal?.Dispose(); terminal = null;
        tunnel?.Dispose(); tunnel = null;
        // Connect owns the instance until it returns. Avoid Dispose racing SSH.NET's Connect.
        if (!connecting) old?.Dispose();
        if (!closed)
        {
            actions.IsVisible = false; body.Content = form; status.Text = L10n.T("已断开");
            if (restoreFocus) host.Focus();
        }
    }

    public void Dispose()
    {
        if (closed) return;
        closed = true; Disconnect(); password.Text = "";
    }

    private async Task<bool> Confirm(string text, InputSource source)
    {
        var target = session;
        if (!Allowed || target?.IsConnected != true) return false;
        bool allowed = await DangerousCommandPrompt.ConfirmAsync(decision => Dialogs.ConfirmCommand(Owner, decision),
            message => status.Text = message, null, gate, text, source, audit, session?.Hostname);
        return allowed && Allowed && session == target && target.IsConnected;
    }

    private async void PickTransferFiles(TerminalSession ssh, bool upload)
    {
        if (!Allowed || session != ssh || !ssh.IsConnected || choosingZmodem ||
            (upload ? !ssh.IsZmodemSendPending : !ssh.IsZmodemReceivePending)) return;
        choosingZmodem = true;
        try
        {
            if (upload)
            {
                var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = true, Title = L10n.T("上传") });
                if (!Allowed || session != ssh || !ssh.IsZmodemSendPending) return;
                if (files.Count > 0) { ssh.StartZmodemSend(files.Select(f => f.TryGetLocalPath() ?? throw new IOException(L10n.T("需要本地文件路径。"))).ToArray()); return; }
            }
            else
            {
                var start = await StorageProvider.TryGetFolderFromPathAsync(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
                if (!Allowed || session != ssh || !ssh.IsZmodemReceivePending) return;
                var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions {
                    Title = L10n.T("选择下载目录"), SuggestedStartLocation = start });
                if (!Allowed || session != ssh || !ssh.IsZmodemReceivePending) return;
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
        if (!Allowed || ssh == null || !ssh.IsConnected || transfer != null || ssh.IsZmodemReceiving || selecting || choosingZmodem) return;
        selecting = true;
        try
        {
            string path = await Dialogs.Path(Owner, L10n.T("下载远端文件（免安装）"), "");
            if (string.IsNullOrWhiteSpace(path) || !Allowed || session != ssh || !ssh.IsConnected) return;
            string command = PortableDownloadCommand.Build(path);
            if (!await Confirm(command, InputSource.Programmatic) || !Allowed || session != ssh || !ssh.IsConnected) return;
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
        if (!Allowed || ssh == null || !ssh.IsConnected || transfer != null || ssh.IsZmodemReceiving || selecting || choosingZmodem) return;
        selecting = true;
        SessionFileTransfer current = null;
        try
        {
            var choice = await SessionTransferEditor.Show(Owner, op, security);
            if (!Allowed || session != ssh || !ssh.IsConnected || ssh.IsZmodemReceiving || choice == null) return;
            if (choice.AuthenticateSudo)
            {
                if (await Confirm("sudo -v\r", InputSource.Programmatic) && Allowed && session == ssh && ssh.IsConnected) ssh.SendInput("sudo -v\r");
                return;
            }
            var request = choice.Request; if (request == null) return;
            if (op == SessionTransferOperation.Command && (!await Confirm(request.Command, InputSource.Programmatic) || !Allowed || session != ssh || !ssh.IsConnected)) return;
            current = ssh.PrepareFileTransfer(); transfer = current; transferOperation = op;
            string launch = current.LaunchCommand(request.UseSudo);
            if (!await Confirm(launch, InputSource.Programmatic) || !Allowed || session != ssh || !ssh.IsConnected) return;
            ssh.SendInput(launch);
            current.Progress += (_, p) => Dispatcher.UIThread.Post(() => { if (transfer == current) status.Text = p.Path + "  " + p.Bytes + "/" + p.Total; });
            var result = await current.RunAsync(request, context => Dispatcher.UIThread.InvokeAsync(async () =>
                session == ssh && Allowed && await Dialogs.Choose(Owner, L10n.T("确认当前远端位置"),
                    context + "\n" + (op == SessionTransferOperation.Upload ? string.Join("\n", request.LocalPaths) + " → " + request.RemotePath : (op == SessionTransferOperation.Command ? request.Command : request.RemotePath) + " → " + request.LocalDirectory) + (request.UseSudo ? "\n" + L10n.T("使用 sudo 权限（仅本次操作）") : ""),
                    L10n.T("确定")) == 1 && session == ssh && Allowed && ssh.IsConnected).GetAwaiter().GetResult());
            if (Allowed && session == ssh) status.Text = (op == SessionTransferOperation.Command
                ? L10n.Tf("命令退出码：{0}", result.CommandExitCode) : L10n.T("传输完成")) + "  " + string.Join(", ", result.SavedPaths);
        }
        catch (OperationCanceledException) { if (Allowed && session == ssh) status.Text = current?.KeepsPartialOnCancel == true && op != SessionTransferOperation.Command
                ? L10n.T("已暂停；部分文件已保留，可在相同主机和目录重试续传。") : L10n.T("已取消；未完成文件已清理。已完成文件保留。"); }
        finally
        {
            if (current != null) ssh.FinishFileTransfer(current);
            if (transfer == current) transfer = null;
            selecting = false; terminal?.Focus();
        }
    }
}
