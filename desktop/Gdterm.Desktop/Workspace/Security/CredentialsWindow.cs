using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Input;
using Avalonia.Interactivity;
using Gdterm.Core;
using Gdterm.KeePass.Models;

namespace Gdterm.Desktop;

internal sealed class CredentialsWindow : Window
{
    public CredentialsWindow(WorkspaceSecurity security)
    {
        Title = L10n.T("凭据管理"); Width = 720; Height = 500; MinWidth = 420; MinHeight = 340;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        security.Track(this);
        var list = new ListBox();
        var search = new TextBox { Watermark = L10n.T("搜索"), Margin = new Thickness(3, 8) };
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 10) };
        void Refresh()
        {
            if (security.IsLocked) return;
            list.ItemsSource = security.Vault.ListEntries().Where(e => (e.Title + " " + e.Username + " " + e.GroupPath)
                .Contains(search.Text ?? "", StringComparison.OrdinalIgnoreCase)).Select(e => new ListBoxItem { Tag = e,
                Content = e.Title + " · " + e.Username + " · " + e.GroupPath + (e.HasSshPrivateKey ? " · " + L10n.T("SSH 私钥") : "") }).ToArray();
        }
        var toolbar = new WrapPanel();
        void Add(string text, Func<Task> action) => toolbar.Children.Add(WorkspaceUi.Button(text, action, ex => error.Text = ex.Message));
        Add(L10n.T("新建凭据"), async () => { if (await CredentialEditor.Show(this, security)) Refresh(); });
        Add(L10n.T("编辑"), async () => { if (list.SelectedItem is ListBoxItem item && item.Tag is KeePassEntrySummary entry && await CredentialEditor.Show(this, security, entry.Id)) Refresh(); });
        Add(L10n.T("删除"), async () => {
            if (list.SelectedItem is not ListBoxItem item || item.Tag is not KeePassEntrySummary entry) return;
            if (await Dialogs.Choose(this, L10n.T("删除"), entry.Title, L10n.T("删除")) == 1 && !security.IsLocked)
            { security.Vault.DeleteEntry(entry.Id); Refresh(); }
        });
        Add(L10n.T("密码健康"), async () => {
            if (security.IsLocked) return;
            var report = security.Vault.AnalyzeHealth();
            await Dialogs.Choose(this, L10n.T("密码健康"), report.HealthScore + "/100 · " + report.Summary, L10n.T("关闭"));
        });
        Add(L10n.T("修改主密码"), () => security.IsLocked ? Task.CompletedTask : new PasswordChangeWindow(security).ShowDialog(this));
        var layout = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(toolbar, Dock.Top); DockPanel.SetDock(search, Dock.Top); DockPanel.SetDock(error, Dock.Bottom);
        layout.Children.Add(toolbar); layout.Children.Add(search); layout.Children.Add(error); layout.Children.Add(list); Content = layout;
        search.TextChanged += (_, _) => Refresh();
        AddHandler(InputElement.KeyDownEvent, async (_, e) => {
            if (e.Key == Key.Escape) { e.Handled = true; Close(); }
            else if (e.Key == Key.N && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift))
            { e.Handled = true; if (await CredentialEditor.Show(this, security)) Refresh(); }
            else if (e.Key == Key.M && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift))
            { e.Handled = true; if (!security.IsLocked) await new PasswordChangeWindow(security).ShowDialog(this); }
        }, RoutingStrategies.Tunnel);
        Opened += (_, _) => search.Focus();
        void Locked() { if (security.IsLocked) Close(); }
        security.Changed += Locked; Closed += (_, _) => security.Changed -= Locked;
        Refresh();
    }
}
