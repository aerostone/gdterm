using System;
using System.Collections.Generic;
using System.Linq;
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

internal static class RouteEditor
{
    public static async Task<ConnectionConfig> Show(Window owner, ConnectionConfig source, WorkspaceSecurity security)
    {
        if (security.IsLocked) return null;
        var window = new Window { Title = L10n.T("SSH 路由"), Width = 620, Height = 710, MinWidth = 410, MinHeight = 440,
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        security.Track(window);
        var fields = new StackPanel { Spacing = 9 };
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var enabled = new CheckBox { Content = L10n.T("使用 SSH 隧道（跳板机）"), IsChecked = source?.JumpChain != null };
        var hops = source?.JumpChain?.Hops?.Select(Copy).ToList() ?? new List<JumpHop>();
        var list = new ListBox { MinHeight = 130, Focusable = true };
        void Refresh(int index = -1)
        {
            list.ItemsSource = hops.Select((h, i) => (i + 1) + ". " + h.Username + "@" + h.Host + ":" + h.Port).ToArray();
            list.SelectedIndex = index;
        }
        async Task Edit(bool create)
        {
            int index = list.SelectedIndex; if (!create && (index < 0 || index >= hops.Count)) return;
            var draft = await HopEditor(window, create ? null : hops[index], security);
            if (draft == null || security.IsLocked) return;
            if (create) { hops.Add(draft); index = hops.Count - 1; } else hops[index] = draft;
            Refresh(index); list.Focus();
        }
        Task Move(int delta)
        {
            int index = list.SelectedIndex, next = index + delta;
            if (index >= 0 && next >= 0 && next < hops.Count) { (hops[index], hops[next]) = (hops[next], hops[index]); Refresh(next); list.Focus(); }
            return Task.CompletedTask;
        }
        var actions = new WrapPanel();
        void Add(string label, Func<Task> action) => actions.Children.Add(WorkspaceUi.Button(label, action, ex => error.Text = ex.Message));
        Add(L10n.T("添加跳板"), () => Edit(true)); Add(L10n.T("编辑"), () => Edit(false));
        Add(L10n.T("删除"), () => { int index = list.SelectedIndex; if (index >= 0) { hops.RemoveAt(index); Refresh(Math.Min(index, hops.Count - 1)); } return Task.CompletedTask; });
        Add(L10n.T("上移"), () => Move(-1)); Add(L10n.T("下移"), () => Move(1));
        fields.Children.Add(enabled); fields.Children.Add(actions); fields.Children.Add(list);
        fields.Children.Add(new TextBlock { Text = L10n.T("跳板按顺序连接；凭据请先在凭据管理中保存。"), TextWrapping = TextWrapping.Wrap });
        var proxy = source?.Proxy?.Clone();
        var kind = new ComboBox { ItemsSource = Enum.GetValues<ProxyKind>(), SelectedItem = proxy?.Kind ?? ProxyKind.None, HorizontalAlignment = HorizontalAlignment.Stretch };
        var host = new TextBox { Text = proxy?.Host ?? "" };
        var port = new TextBox { Text = (proxy?.Port > 0 ? proxy.Port : 1080).ToString() };
        var user = new TextBox { Text = proxy?.Username ?? "" };
        var password = new TextBox { Text = proxy?.Password ?? "", PasswordChar = '●' };
        WorkspaceUi.Field(fields, L10n.T("代理"), kind); WorkspaceUi.Field(fields, L10n.T("主机"), host);
        WorkspaceUi.Field(fields, L10n.T("端口"), port); WorkspaceUi.Field(fields, L10n.T("用户名"), user); WorkspaceUi.Field(fields, L10n.T("密码"), password);
        kind.SelectionChanged += (_, _) => { var selected = (ProxyKind)kind.SelectedItem; if (selected != ProxyKind.None) port.Text = ProxyConfig.DefaultPort(selected).ToString(); };
        fields.Children.Add(error);
        var footer = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var cancel = WorkspaceUi.Button(L10n.T("取消"), () => { window.Close(); return Task.CompletedTask; }, ex => error.Text = ex.Message); cancel.IsCancel = true; footer.Children.Add(cancel);
        var save = WorkspaceUi.Button(L10n.T("保存"), () => {
            if (security.IsLocked) return Task.CompletedTask;
            var selected = (ProxyKind)kind.SelectedItem;
            if (selected != ProxyKind.None && !int.TryParse(port.Text, out _)) throw new ArgumentException(L10n.T("端口必须为 1–65535。"));
            var result = new ConnectionConfig { JumpChain = enabled.IsChecked == true ? new JumpChainConfig { Hops = hops.Select(Copy).ToList() } : null,
                Proxy = selected == ProxyKind.None ? null : new ProxyConfig { Kind = selected, Host = host.Text?.Trim(), Port = int.Parse(port.Text), Username = user.Text, Password = password.Text } };
            ConnectionWorkspace.ValidateRoute(result.JumpChain, result.Proxy); window.Close(result); return Task.CompletedTask;
        }, ex => error.Text = ex.Message); save.IsDefault = true; footer.Children.Add(save); WorkspaceUi.SaveShortcut(window, save);
        window.AddHandler(InputElement.KeyDownEvent, async (_, e) => {
            if (!window.IsActive || security.IsLocked) return;
            try
            {
                if (e.Key == Key.N && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift)) { e.Handled = true; await Edit(true); }
                else if (e.Key == Key.F2 && list.IsKeyboardFocusWithin) { e.Handled = true; await Edit(false); }
                else if (e.KeyModifiers == KeyModifiers.Alt && (e.Key == Key.Up || e.Key == Key.Down)) { e.Handled = true; await Move(e.Key == Key.Up ? -1 : 1); }
            }
            catch (Exception ex) { error.Text = ex.Message; }
        }, RoutingStrategies.Tunnel);
        var layout = new DockPanel { Margin = new Thickness(20) }; DockPanel.SetDock(footer, Dock.Bottom); layout.Children.Add(footer); layout.Children.Add(new ScrollViewer { Content = fields }); window.Content = layout;
        void Locked() { if (security.IsLocked) window.Close(); }
        security.Changed += Locked; Refresh(); window.Opened += (_, _) => enabled.Focus();
        try { return await window.ShowDialog<ConnectionConfig>(owner); }
        finally { security.Changed -= Locked; password.Text = ""; if (proxy != null) proxy.Password = null; }
    }

    private static JumpHop Copy(JumpHop h) => new() { Host = h.Host, Port = h.Port, Username = h.Username, CredentialRefId = h.CredentialRefId };

    private static async Task<JumpHop> HopEditor(Window owner, JumpHop source, WorkspaceSecurity security)
    {
        var window = new Window { Title = L10n.T("跳板主机"), Width = 490, Height = 490, MinWidth = 360, MinHeight = 360, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        security.Track(window);
        var host = new TextBox { Text = source?.Host ?? "" }; var port = new TextBox { Text = (source?.Port ?? 22).ToString() };
        var user = new TextBox { Text = source?.Username ?? "" }; var credential = CredentialPicker.Create(security, source?.CredentialRefId);
        var fields = new StackPanel { Spacing = 8 }; var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
        WorkspaceUi.Field(fields, L10n.T("主机"), host); WorkspaceUi.Field(fields, L10n.T("端口"), port); WorkspaceUi.Field(fields, L10n.T("用户名"), user); WorkspaceUi.Field(fields, L10n.T("凭据"), credential); fields.Children.Add(error);
        var footer = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        var cancel = WorkspaceUi.Button(L10n.T("取消"), () => { window.Close(); return Task.CompletedTask; }, ex => error.Text = ex.Message); cancel.IsCancel = true; footer.Children.Add(cancel);
        var save = WorkspaceUi.Button(L10n.T("保存"), () => {
            if (security.IsLocked) return Task.CompletedTask;
            if (!int.TryParse(port.Text, out int number)) throw new ArgumentException(L10n.T("端口必须为 1–65535。"));
            var hop = new JumpHop { Host = host.Text?.Trim(), Port = number, Username = user.Text?.Trim(), CredentialRefId = CredentialPicker.Selected(credential) };
            ConnectionWorkspace.ValidateRoute(new JumpChainConfig { Hops = new List<JumpHop> { hop } }, null); window.Close(hop); return Task.CompletedTask;
        }, ex => error.Text = ex.Message); save.IsDefault = true; footer.Children.Add(save); WorkspaceUi.SaveShortcut(window, save);
        var layout = new DockPanel { Margin = new Thickness(20) }; DockPanel.SetDock(footer, Dock.Bottom); layout.Children.Add(footer); layout.Children.Add(new ScrollViewer { Content = fields }); window.Content = layout;
        void Locked() { if (security.IsLocked) window.Close(); } security.Changed += Locked; window.Opened += (_, _) => host.Focus();
        try { return await window.ShowDialog<JumpHop>(owner); } finally { security.Changed -= Locked; }
    }
}
