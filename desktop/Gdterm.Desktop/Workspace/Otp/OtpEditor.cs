using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Gdterm.Core;
using Gdterm.Security.Otp;

namespace Gdterm.Desktop;

internal static class OtpEditor
{
    public static async Task<OtpEntry> Show(Window owner, WorkspaceSecurity security, Func<OtpEntry, OtpEntry> persist)
    {
        if (security.IsLocked) return null;
        var window = new Window { Title = L10n.T("添加 OTP 条目"), Width = 520, Height = 580, MinWidth = 400, MinHeight = 400,
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        security.Track(window);
        var input = new TextBox { PasswordChar = '●' };
        var issuer = new TextBox(); var account = new TextBox(); var digits = new TextBox { Text = "6" }; var period = new TextBox { Text = "30" };
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var fields = new StackPanel { Spacing = 8 };
        WorkspaceUi.Field(fields, L10n.T("otpauth:// URI 或 Base32 密钥"), input);
        WorkspaceUi.Field(fields, L10n.T("发行方"), issuer); WorkspaceUi.Field(fields, L10n.T("账户"), account);
        WorkspaceUi.Field(fields, L10n.T("位数(6-8)"), digits); WorkspaceUi.Field(fields, L10n.T("周期(秒)"), period); fields.Children.Add(error);
        input.TextChanged += (_, _) => {
            if (!(input.Text ?? "").StartsWith("otpauth://", StringComparison.OrdinalIgnoreCase)) return;
            try { var uri = OtpAuthUri.Parse(input.Text); issuer.Text = uri.Issuer; account.Text = uri.Account; digits.Text = uri.Digits.ToString(); period.Text = uri.Period.ToString(); }
            catch (FormatException) { }
        };
        var footer = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        var cancel = WorkspaceUi.Button(L10n.T("取消"), () => { window.Close(); return Task.CompletedTask; }, ex => error.Text = ex.Message);
        cancel.IsCancel = true; footer.Children.Add(cancel);
        var save = WorkspaceUi.Button(L10n.T("保存"), () => {
            if (security.IsLocked) return Task.CompletedTask;
            var entry = OtpEntry.FromInput(input.Text, issuer.Text?.Trim(), account.Text?.Trim(), digits.Text, period.Text);
            persist(entry); window.Close(entry); return Task.CompletedTask;
        }, ex => error.Text = ex.Message);
        save.IsDefault = true; footer.Children.Add(save); WorkspaceUi.SaveShortcut(window, save);
        var layout = new DockPanel { Margin = new Thickness(20) }; DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(footer); layout.Children.Add(new ScrollViewer { Content = fields }); window.Content = layout;
        void Locked() { if (security.IsLocked) window.Close(); }
        security.Changed += Locked; window.Opened += (_, _) => input.Focus();
        try { return await window.ShowDialog<OtpEntry>(owner); }
        finally { security.Changed -= Locked; input.Text = null; }
    }
}
