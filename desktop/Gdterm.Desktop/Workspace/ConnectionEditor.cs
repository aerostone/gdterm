using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Gdterm.Connections;
using Gdterm.Core;
using Gdterm.Core.Models;

namespace Gdterm.Desktop;

internal static class ConnectionEditor
{
    public static Task<ConnectionConfig> Show(Window owner, ConnectionWorkspace workspace, ConnectionConfig existing, WorkspaceSecurity security)
    {
        var dialog = new Window { Title = existing == null ? L10n.T("新建连接") : L10n.T("编辑连接"), Width = 480,
            MinWidth = 380, MaxHeight = 720, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var name = new TextBox { Text = existing?.Name ?? "" };
        security.Track(dialog);
        var host = new TextBox { Text = existing?.Host ?? "" };
        var port = new TextBox { Text = (existing?.Port ?? 22).ToString() };
        var user = new TextBox { Text = existing?.Username ?? "" };
        var group = new TextBox { Text = existing?.GroupPath ?? "", Watermark = "team/lab" };
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var fields = new StackPanel { Spacing = 8 };
        WorkspaceUi.Field(fields, L10n.T("名称"), name);
        WorkspaceUi.Field(fields, L10n.T("主机"), host);
        WorkspaceUi.Field(fields, L10n.T("端口"), port);
        WorkspaceUi.Field(fields, L10n.T("用户名"), user);
        WorkspaceUi.Field(fields, L10n.T("分组"), group);
        fields.Children.Add(new TextBlock { Text = L10n.T("凭据" ) });
        var credential = CredentialPicker.Create(security, existing?.CredentialRefId);
        fields.Children.Add(credential);
        fields.Children.Add(new TextBlock { Text = L10n.T("留空使用凭据库；临时密码或私钥可在连接时输入。"), TextWrapping = TextWrapping.Wrap });
        fields.Children.Add(error);
        ConnectionConfig route = existing;
        bool routeChanged = false;
        async Task EditRoute() {
            var selected = await RouteEditor.Show(dialog, route, security);
            if (selected != null && !security.IsLocked) { if (routeChanged && route?.Proxy != null) route.Proxy.Password = null; route = selected; routeChanged = true; }
        }
        fields.Children.Add(WorkspaceUi.Button(L10n.T("SSH 路由"), EditRoute, ex => error.Text = ex.Message));
        dialog.AddHandler(InputElement.KeyDownEvent, async (_, e) => {
            if (dialog.IsActive && e.Key == Key.R && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift))
            { e.Handled = true; try { await EditRoute(); } catch (Exception ex) { error.Text = ex.Message; } }
        }, RoutingStrategies.Tunnel);
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = WorkspaceUi.Button(L10n.T("取消"), () => { dialog.Close(); return Task.CompletedTask; }, ex => error.Text = ex.Message);
        cancel.IsCancel = true; buttons.Children.Add(cancel);
        var save = WorkspaceUi.Button(L10n.T("保存"), () =>
        {
            if (security.IsLocked) return Task.CompletedTask;
            if (!int.TryParse(port.Text, out int number)) throw new ArgumentException(L10n.T("端口必须为 1–65535。"));
            var result = workspace.SaveSsh(new ConnectionConfig { Id = existing?.Id, Name = name.Text,
                Host = host.Text, Port = number, Username = user.Text, GroupPath = group.Text,
                CredentialRefId = CredentialPicker.Selected(credential), JumpChain = route?.JumpChain, Proxy = route?.Proxy }, true, routeChanged);
            dialog.Close(result);
            return Task.CompletedTask;
        }, ex => error.Text = ex.Message);
        save.IsDefault = true; buttons.Children.Add(save);
        WorkspaceUi.SaveShortcut(dialog, save);
        var layout = new DockPanel { Margin = new Thickness(20) };
        buttons.Margin = new Thickness(0, 16, 0, 0); DockPanel.SetDock(buttons, Dock.Bottom);
        layout.Children.Add(buttons); layout.Children.Add(new ScrollViewer { Content = fields });
        dialog.Content = layout;
        dialog.Opened += (_, _) => name.Focus();
        dialog.AddHandler(InputElement.KeyDownEvent, (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; dialog.Close(); } }, RoutingStrategies.Tunnel);
        void Locked() { if (security.IsLocked) dialog.Close(); }
        security.Changed += Locked; dialog.Closed += (_, _) => { security.Changed -= Locked; if (routeChanged && route?.Proxy != null) route.Proxy.Password = null; };
        return dialog.ShowDialog<ConnectionConfig>(owner);
    }
}
