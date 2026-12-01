using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Gdterm.Core;
using Gdterm.Security;

namespace Gdterm.Desktop;

internal sealed class PasswordChangeWindow : Window
{
    public PasswordChangeWindow(WorkspaceSecurity security)
    {
        Title = L10n.T("修改主密码"); Width = 620; Height = 510; MinWidth = 420; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        security.Track(this);
        var current = new TextBox { PasswordChar = '●' };
        var replacement = new TextBox { PasswordChar = '●' };
        var confirmation = new TextBox { PasswordChar = '●' };
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 10) };
        var fields = new StackPanel { Spacing = 8 };
        fields.Children.Add(new TextBlock { Text = L10n.T("修改后，KeePass 密码库 (gdterm.kdbx) 将用新主密码重新加密。\n请妥善保管新密码，丢失将无法找回。"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        void Field(string title, TextBox input)
        {
            fields.Children.Add(new TextBlock { Text = title }); fields.Children.Add(input);
        }
        Field(L10n.T("当前密码"), current); Field(L10n.T("新密码"), replacement); Field(L10n.T("确认新密码"), confirmation);
        var show = new CheckBox { Content = L10n.T("显示密码") };
        show.IsCheckedChanged += (_, _) => current.PasswordChar = replacement.PasswordChar = confirmation.PasswordChar = show.IsChecked == true ? '\0' : '●';
        fields.Children.Add(show);
        bool busy = false, closed = false;
        Button save = null, cancel = null;
        async Task Save()
        {
            if (busy || closed || security.IsLocked) return;
            error.Text = "";
            if (string.IsNullOrEmpty(current.Text)) { error.Text = L10n.T("请输入当前密码"); current.Focus(); return; }
            if (replacement.Text != confirmation.Text) { error.Text = L10n.T("两次输入的新密码不一致"); confirmation.Focus(); return; }
            var violations = SecurityManager.ValidatePasswordStrength(replacement.Text);
            if (violations.Count > 0) { error.Text = L10n.T("新密码不符合要求：") + string.Join("; ", violations); replacement.Focus(); return; }
            busy = true; save.IsEnabled = cancel.IsEnabled = fields.IsEnabled = false;
            try
            {
                await security.ChangePassword(current.Text, replacement.Text);
                busy = false;
                if (!closed) Close();
            }
            catch (Exception ex) { if (!closed) error.Text = L10n.T("修改失败：") + ex.Message; }
            finally
            {
                busy = false;
                if (!closed) save.IsEnabled = cancel.IsEnabled = fields.IsEnabled = true;
            }
        }
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        save = WorkspaceUi.Button(L10n.T("确认修改"), Save, ex => error.Text = ex.Message);
        cancel = WorkspaceUi.Button(L10n.T("取消"), () => { if (!busy) Close(); return Task.CompletedTask; }, ex => error.Text = ex.Message);
        actions.Children.Add(save); actions.Children.Add(cancel);
        var layout = new DockPanel { Margin = new Thickness(20) };
        DockPanel.SetDock(actions, Dock.Bottom); DockPanel.SetDock(error, Dock.Bottom);
        layout.Children.Add(actions); layout.Children.Add(error); layout.Children.Add(new ScrollViewer { Content = fields }); Content = layout;
        AddHandler(InputElement.KeyDownEvent, async (_, e) => {
            if (e.Key == Key.Escape) { e.Handled = true; if (!busy) Close(); }
            else if (e.Key == Key.Enter) { e.Handled = true; await Save(); }
        }, RoutingStrategies.Tunnel);
        Opened += (_, _) => current.Focus();
        Closing += (_, e) => { if (busy && !security.IsLocked) e.Cancel = true; };
        void Locked() { if (security.IsLocked && !closed) Close(); }
        security.Changed += Locked;
        Closed += (_, _) => { closed = true; security.Changed -= Locked; current.Text = replacement.Text = confirmation.Text = ""; };
    }
}
