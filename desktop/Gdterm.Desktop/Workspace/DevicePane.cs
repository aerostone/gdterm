using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Gdterm.ApplicationServices;
using Gdterm.Connections;
using Gdterm.Core;
using Gdterm.Core.Enums;
using Gdterm.Core.Models;
using Gdterm.Logging;
using Gdterm.Security;
using Gdterm.Terminal;
using Gdterm.Terminal.Models;
using Gdterm.Tunnel;
using Gdterm.UI.Services;

namespace Gdterm.Desktop;

internal sealed class DevicePane : UserControl, ISessionPane
{
    private readonly DangerousCommandDetector detector;
    private readonly AuditLogger audit;
    private readonly WorkspaceSecurity security;
    private readonly ConnectionConfig config;
    private readonly CommandGate gate;
    private readonly ContentControl body = new();
    private readonly TextBlock status = new() { Margin = new Thickness(12, 6), TextWrapping = TextWrapping.Wrap };
    private readonly WrapPanel actions = new() { IsVisible = false, Margin = new Thickness(6) };
    private readonly StackPanel form = new() { Width = 430, Spacing = 9, Margin = new Thickness(24) };
    private ITerminalSession session;
    private TerminalView terminal;
    private TunnelManager tunnel;
    private bool closed, connecting;
    private bool Allowed => !closed && !security.IsLocked;
    private Window Owner => TopLevel.GetTopLevel(this) as Window;
    public TerminalView CaptureTerminal => terminal;
    public bool HasSession => connecting || session?.IsConnected == true;

    public DevicePane(DangerousCommandDetector detector, AuditLogger audit, ConnectionConfig config, WorkspaceSecurity security)
    {
        this.detector = detector; this.audit = audit; this.config = config; this.security = security; gate = new CommandGate(detector);
        var layout = new DockPanel(); DockPanel.SetDock(actions, Dock.Top); DockPanel.SetDock(status, Dock.Bottom);
        layout.Children.Add(actions); layout.Children.Add(status); layout.Children.Add(body); Content = layout;
        Add(actions, L10n.T("断开连接"), () => { Disconnect(); return Task.CompletedTask; });
        if (config.Protocol == ProtocolType.Serial) Add(actions, L10n.T("发送 Break"), () => { (session as SerialSession)?.SendBreak(); return Task.CompletedTask; });
        Add(actions, L10n.T("搜索/导出缓冲"), ShowBuffer);
        TerminalCaptureActions.Add(actions, () => terminal, security);
        body.Content = form;
        form.Children.Add(new TextBlock { Text = config.Protocol == ProtocolType.Serial ? L10n.T("串口设备") : "Telnet", FontSize = 22 });
        form.Children.Add(new TextBlock { Text = config.Protocol == ProtocolType.Serial ? config.Serial?.PortName : config.Host, TextWrapping = TextWrapping.Wrap });
        Add(form, L10n.T("连接到设备"), Connect);
        status.Text = config.Protocol == ProtocolType.Serial ? config.Serial?.PortName : config.Host + ":" + config.Port;
        AttachedToVisualTree += async (_, _) => { if (!closed && session == null) try { await Connect(); } catch (Exception ex) { status.Text = ex.Message; } };
    }

    private void Add(Panel panel, string label, Func<Task> action)
    {
        panel.Children.Add(WorkspaceUi.Button(label, action, ex => status.Text = ex.Message));
    }

    private async Task Connect()
    {
        if (!Allowed || connecting || session != null) return;
        connecting = true;
        var target = DeviceSessionFactory.Create(config.Protocol);
        CredentialPayload credential = null;
        bool connected = false;
        try
        {
            if (config.Protocol == ProtocolType.Telnet)
            {
                credential = security.Credentials.Resolve(config) ?? new CredentialPayload { Username = config.Username };
                security.Credentials.PopulateHopCredentials(config, credential);
            }
            var view = new TerminalView(target, Confirm, message => status.Text = message,
                command => audit.LogCommand(config.Id, command), TerminalProfile.FromMetadata(config.Metadata), () => Allowed && session == target);
            view.ConfigureCapture(config, security.DataRoot);
            view.FindRequested += async () => { try { await ShowBuffer(); } catch (Exception ex) { status.Text = ex.Message; } };
            target.Disconnected += (_, _) => Dispatcher.UIThread.Post(() => { if (!closed && session == target) status.Text = L10n.T("已断开"); });
            session = target; terminal = view; body.Content = view; actions.IsVisible = true;
            status.Text = L10n.T("正在连接") + " · " + (config.Host ?? config.Serial?.PortName);
            if (config.Protocol == ProtocolType.Telnet && config.RequiresTunnel)
            {
                tunnel = new TunnelManager();
                var endpoint = await tunnel.EstablishAsync(config, credential, CancellationToken.None);
                if (!Allowed || session != target) return;
                await Task.Run(() => target.ConnectViaTunnel(config, credential, endpoint, view.Engine.Rows, view.Engine.Columns));
            }
            else await Task.Run(() => target.Connect(config, credential, view.Engine.Rows, view.Engine.Columns));
            if (!Allowed || session != target) return;
            target.Resize(view.Engine.Columns, view.Engine.Rows); connected = target.IsConnected;
            status.Text = config.Protocol == ProtocolType.Telnet ? config.Host : config.Serial.PortName; view.Focus();
        }
        catch
        {
            if (session == target) Disconnect();
            else target.Dispose();
            throw;
        }
        finally
        {
            connecting = false; credential?.ClearSecrets();
            if (!connected)
            {
                if (session == target) { session = null; terminal?.Dispose(); terminal = null; body.Content = form; actions.IsVisible = false; }
                target.Dispose(); tunnel?.Dispose(); tunnel = null;
            }
        }
    }

    private async Task<bool> Confirm(string text, InputSource source)
    {
        var target = session;
        if (!Allowed || target?.IsConnected != true) return false;
        bool accepted = await DangerousCommandPrompt.ConfirmAsync(decision => Dialogs.ConfirmCommand(Owner, decision),
            message => status.Text = message, null, gate, text, source, audit, target.Hostname);
        return accepted && Allowed && session == target && target.IsConnected;
    }

    private Task ShowBuffer()
    {
        var view = terminal; if (!Allowed || view == null) return Task.CompletedTask;
        return new TerminalBufferWindow(view.Engine, config.Host ?? config.Serial?.PortName, security,
            () => { if (Allowed && terminal == view) view.InvalidateVisual(); }).ShowDialog(Owner);
    }

    private void Disconnect()
    {
        var old = session; session = null; terminal?.Dispose(); terminal = null; body.Content = form;
        tunnel?.Dispose(); tunnel = null; if (!connecting) old?.Dispose(); actions.IsVisible = false;
        if (!closed) status.Text = L10n.T("已断开");
    }

    public void SetLocked(bool locked) { IsEnabled = !locked; if (locked) Disconnect(); }
    public void FocusInput() => terminal?.Focus();
    public void Dispose() { if (closed) return; closed = true; Disconnect(); }
}
