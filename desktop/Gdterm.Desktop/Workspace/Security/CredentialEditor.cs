using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Input;
using Avalonia.Interactivity;
using Gdterm.Core;
using Gdterm.KeePass.Models;
using Gdterm.Tunnel;

namespace Gdterm.Desktop;

internal static class CredentialEditor
{
    public static async Task<bool> Show(Window owner, WorkspaceSecurity security, string id = null)
    {
        if (security.IsLocked) return false;
        var existing = id == null ? null : security.Vault.GetEntry(id);
        var dialog = new Window { Title = id == null ? L10n.T("新建凭据") : L10n.T("编辑凭据"), Width = 510, Height = 650,
            MinWidth = 380, MinHeight = 420, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var fields = new StackPanel { Spacing = 8 };
        security.Track(dialog);
        var title = new TextBox { Text = existing?.Title ?? "" };
        var username = new TextBox { Text = existing?.Username ?? "" };
        var password = new TextBox { PasswordChar = '●', Watermark = existing == null ? "" : L10n.T("留空保留原密码") };
        var clearPassword = new CheckBox { Content = L10n.T("清除已保存密码"), IsVisible = !string.IsNullOrEmpty(existing?.Password) };
        var host = new TextBox { Text = existing?.Hostname ?? "" };
        var port = new TextBox { Text = (existing?.Port > 0 ? existing.Port : 22).ToString() };
        var group = new TextBox { Text = existing?.GroupPath ?? "" };
        var notes = new TextBox { Text = existing?.Notes ?? "", AcceptsReturn = true, MinHeight = 70 };
        var auth = new ComboBox { ItemsSource = new[] { L10n.T("密码"), L10n.T("SSH 私钥") }, SelectedIndex = existing?.SshPrivateKeyData?.Length > 0 ? 1 : 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var key = new TextBox { Watermark = existing?.SshPrivateKeyData?.Length > 0 ? L10n.T("已保存私钥，选择文件可替换") : L10n.T("请选择有效的私钥文件。") };
        var passphrase = new TextBox { PasswordChar = '●', Watermark = existing == null ? "" : L10n.T("留空保留原口令") };
        var clearPassphrase = new CheckBox { Content = L10n.T("清除已保存密钥口令"), IsVisible = !string.IsNullOrEmpty(existing?.SshPrivateKeyPassphrase) };
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
        WorkspaceUi.Field(fields, L10n.T("名称"), title);
        WorkspaceUi.Field(fields, L10n.T("用户名"), username);
        fields.Children.Add(auth);
        var passwords = new StackPanel { Spacing = 8 };
        WorkspaceUi.Field(passwords, L10n.T("密码"), password); passwords.Children.Add(clearPassword); fields.Children.Add(passwords);
        var keys = new StackPanel { Spacing = 8 };
        WorkspaceUi.Field(keys, L10n.T("私钥文件（可选）"), key);
        keys.Children.Add(WorkspaceUi.Button(L10n.T("选择 SSH 私钥"), async () => {
            var files = await dialog.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = false });
            if (!security.IsLocked && files.Count > 0) key.Text = files[0].TryGetLocalPath() ?? "";
        }, ex => error.Text = ex.Message));
        WorkspaceUi.Field(keys, L10n.T("密钥口令"), passphrase); keys.Children.Add(clearPassphrase); fields.Children.Add(keys);
        void SetAuth() { passwords.IsVisible = auth.SelectedIndex == 0; keys.IsVisible = auth.SelectedIndex == 1; }
        auth.SelectionChanged += (_, _) => SetAuth(); SetAuth();
        WorkspaceUi.Field(fields, L10n.T("主机"), host); WorkspaceUi.Field(fields, L10n.T("端口"), port);
        WorkspaceUi.Field(fields, L10n.T("分组"), group); WorkspaceUi.Field(fields, L10n.T("备注"), notes); fields.Children.Add(error);
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        var cancel = WorkspaceUi.Button(L10n.T("取消"), () => { dialog.Close(false); return Task.CompletedTask; }, ex => error.Text = ex.Message);
        cancel.IsCancel = true; buttons.Children.Add(cancel);
        var save = WorkspaceUi.Button(L10n.T("保存"), async () => {
            if (security.IsLocked) return;
            if (string.IsNullOrWhiteSpace(title.Text)) throw new ArgumentException(L10n.T("请填写有效的连接名称和分组。"));
            if (!int.TryParse(port.Text, out int number) || number < 1 || number > 65535) throw new ArgumentException(L10n.T("端口必须为 1–65535。"));
            byte[] bytes = null;
            try
            {
                string phrase = null;
                bool clearSavedPhrase = clearPassphrase.IsChecked == true && string.IsNullOrEmpty(passphrase.Text) && string.IsNullOrWhiteSpace(key.Text);
                if (auth.SelectedIndex == 1)
                {
                    if (!string.IsNullOrWhiteSpace(key.Text)) bytes = File.ReadAllBytes(key.Text.Trim());
                    else if (existing?.SshPrivateKeyData?.Length > 0 && (!string.IsNullOrEmpty(passphrase.Text) || clearPassphrase.IsChecked == true)) bytes = (byte[])existing.SshPrivateKeyData.Clone();
                    else if (existing?.SshPrivateKeyData?.Length > 0) { }
                    else throw new ArgumentException(L10n.T("请选择有效的私钥文件。"));
                    if (bytes != null)
                    {
                        phrase = clearSavedPhrase ? "" : passphrase.Text ?? "";
                        string validationPhrase = clearSavedPhrase ? existing?.SshPrivateKeyPassphrase ?? "" : phrase;
                        if (!SshPrivateKeyValidator.TryValidate(bytes, validationPhrase, out string message)) throw new ArgumentException(message);
                    }
                }
                else
                {
                    bytes = Array.Empty<byte>();
                    if (id == null || !string.IsNullOrEmpty(password.Text))
                    {
                        var violations = security.Vault.ValidatePasswordStrength(password.Text);
                        if (violations.Count > 0 && await Dialogs.Choose(dialog, L10n.T("弱密码"), string.Join("\n", violations), L10n.T("仍然保存")) != 1) return;
                    }
                }
                if (security.IsLocked) return;
                var entry = new KeePassEntry { Id = id, Title = title.Text.Trim(), Username = username.Text ?? "", Hostname = host.Text?.Trim(),
                    Port = number, Protocol = existing?.Protocol ?? "SSH", GroupPath = group.Text ?? "", Notes = notes.Text ?? "",
                    Password = auth.SelectedIndex == 0 ? (!string.IsNullOrEmpty(password.Text) ? password.Text : clearPassword.IsChecked == true ? "" : id != null ? null : "") : "",
                    SshPrivateKeyData = bytes, SshPrivateKeyPassphrase = phrase ?? (clearSavedPhrase ? "" : null) };
                if (id == null) security.Vault.CreateEntry(entry); else security.Vault.UpdateEntry(entry);
                dialog.Close(true);
            }
            finally { if (bytes != null) Array.Clear(bytes); }
        }, ex => error.Text = ex.Message);
        save.IsDefault = true; buttons.Children.Add(save);
        var layout = new DockPanel { Margin = new Thickness(20) }; DockPanel.SetDock(buttons, Dock.Bottom);
        layout.Children.Add(buttons); layout.Children.Add(new ScrollViewer { Content = fields }); dialog.Content = layout;
        void Locked() { if (security.IsLocked) dialog.Close(false); }
        security.Changed += Locked;
        dialog.Opened += (_, _) => title.Focus();
        dialog.AddHandler(InputElement.KeyDownEvent, (_, e) => {
            if (e.Key == Key.Escape) { e.Handled = true; dialog.Close(false); }
            else if (e.Key == Key.L && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift)) { e.Handled = true; security.Lock(); }
        }, RoutingStrategies.Tunnel);
        try { return await dialog.ShowDialog<bool>(owner); }
        finally
        {
            security.Changed -= Locked; password.Text = ""; passphrase.Text = "";
            if (existing?.SshPrivateKeyData != null) Array.Clear(existing.SshPrivateKeyData);
            if (existing != null) { existing.Password = null; existing.SshPrivateKeyPassphrase = null; }
        }
    }
}
