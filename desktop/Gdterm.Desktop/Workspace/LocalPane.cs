using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Gdterm.Core;
using Gdterm.Core.Models;
using Gdterm.Logging;
using Gdterm.Platform;
using Gdterm.Security;
using Gdterm.UI.Services;

namespace Gdterm.Desktop;

internal sealed class LocalPane : UserControl, ISessionPane
{
    private readonly WorkspaceSecurity security;
    private readonly AuditLogger audit;
    private readonly CommandGate gate;
    private readonly ContentControl body = new();
    private readonly TextBlock status = new() { Margin = new Thickness(12, 6), TextWrapping = TextWrapping.Wrap };
    private PtyTerminalSession session;
    private TerminalView terminal;
    private bool closed, connecting, initialized;
    private bool Allowed => !closed && !security.IsLocked;
    private Window Owner => TopLevel.GetTopLevel(this) as Window;
    public TerminalView CaptureTerminal => terminal;
    public bool HasSession => connecting || session?.IsConnected == true;

    public LocalPane(DangerousCommandDetector detector, AuditLogger audit, WorkspaceSecurity security)
    {
        this.audit = audit; this.security = security; gate = new CommandGate(detector);
        var actions = new WrapPanel { Margin = new Thickness(6) };
        actions.Children.Add(WorkspaceUi.Button(L10n.T("本地终端"), Start, ex => status.Text = ex.Message));
        actions.Children.Add(WorkspaceUi.Button(L10n.T("断开连接"), () => { Disconnect(); return Task.CompletedTask; }, ex => status.Text = ex.Message));
        actions.Children.Add(WorkspaceUi.Button(L10n.T("搜索/导出缓冲"), ShowBuffer, ex => status.Text = ex.Message));
        TerminalCaptureActions.Add(actions, () => terminal, security);
        var layout = new DockPanel(); DockPanel.SetDock(actions, Dock.Top); DockPanel.SetDock(status, Dock.Bottom);
        layout.Children.Add(actions); layout.Children.Add(status); layout.Children.Add(body); Content = layout;
        status.Text = L10n.T("本地终端") + " · " + PtyTerminalSession.DefaultShell;
        AttachedToVisualTree += async (_, _) => {
            if (initialized) return;
            initialized = true;
            try { await Start(); } catch (Exception ex) { status.Text = ex.Message; }
        };
    }

    private async Task Start()
    {
        if (!Allowed || connecting || session?.IsConnected == true) return;
        Disconnect(); connecting = true;
        var local = new PtyTerminalSession();
        var config = new ConnectionConfig { Id = Guid.NewGuid().ToString("N"), Name = L10n.T("本地终端"), Host = "localhost" };
        session = local;
        var view = new TerminalView(local, Confirm, message => status.Text = message,
            command => audit.LogCommand(config.Id, command), new TerminalProfile(), () => Allowed && session == local);
        view.ConfigureCapture(config, security.DataRoot);
        terminal = view; body.Content = view;
        view.FindRequested += async () => { try { await ShowBuffer(); } catch (Exception ex) { status.Text = ex.Message; } };
        local.Disconnected += (_, _) => Dispatcher.UIThread.Post(() => {
            if (!closed && session == local) status.Text = L10n.T("已断开") + " · " + L10n.Tf("命令退出码：{0}", local.ExitCode);
        });
        bool started = false;
        try
        {
            status.Text = L10n.T("正在连接") + " · localhost";
            await Task.Run(() => local.Connect(config, null, view.Engine.Rows, view.Engine.Columns));
            started = true;
            if (closed || session != local) return;
            if (!Allowed) { Disconnect(); return; }
            local.Resize(view.Engine.Columns, view.Engine.Rows);
            status.Text = local.IsConnected ? L10n.T("本地终端") + " · localhost · " + local.OsType
                : L10n.T("已断开") + " · " + L10n.Tf("命令退出码：{0}", local.ExitCode);
            view.Focus();
        }
        finally
        {
            connecting = false;
            if (!started || session != local)
            {
                local.Dispose();
                if (session == local) { session = null; terminal = null; body.Content = null; view.Dispose(); }
            }
        }
    }

    private async Task<bool> Confirm(string text, InputSource source)
    {
        var target = session;
        if (!Allowed || target?.IsConnected != true) return false;
        bool allowed = await DangerousCommandPrompt.ConfirmAsync(decision => Dialogs.ConfirmCommand(Owner, decision),
            message => status.Text = message, null, gate, text, source, audit, target.Hostname);
        return allowed && Allowed && session == target && target.IsConnected;
    }
    private Task ShowBuffer()
    {
        var view = terminal;
        if (!Allowed || view == null) return Task.CompletedTask;
        return new TerminalBufferWindow(view.Engine, "localhost", security,
            () => { if (Allowed && terminal == view) view.InvalidateVisual(); }).ShowDialog(Owner);
    }
    private void Disconnect()
    {
        var old = session; session = null;
        terminal?.Dispose(); terminal = null; body.Content = null;
        old?.Dispose();
        if (!closed) status.Text = L10n.T("已断开");
    }
    public void SetLocked(bool locked) { IsEnabled = !locked; if (locked) terminal?.Capture.Stop(); }
    public void FocusInput() => terminal?.Focus();
    public void Dispose() { if (closed) return; closed = true; Disconnect(); }
}
