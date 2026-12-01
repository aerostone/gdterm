using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Gdterm.Core;

namespace Gdterm.Desktop;

internal sealed class LockScreen : Border
{
    private readonly WorkspaceSecurity security;
    private readonly TextBox password = new() { PasswordChar = '●' };
    private readonly TextBox confirmation = new() { PasswordChar = '●' };
    private readonly TextBlock error = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock description = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel fields = new() { MaxWidth = 430, Spacing = 12, Margin = new Thickness(28), VerticalAlignment = VerticalAlignment.Center };

    public LockScreen(WorkspaceSecurity security)
    {
        this.security = security;
        fields.Children.Add(new TextBlock { Text = "gdterm", FontSize = 30 });
        fields.Children.Add(description);
        WorkspaceUi.Field(fields, L10n.T("主密码"), password);
        WorkspaceUi.Field(fields, L10n.T("确认主密码"), confirmation);
        fields.Children.Add(error);
        var submit = WorkspaceUi.Button(L10n.T("解锁"), Unlock, ex => error.Text = ex.Message);
        submit.IsDefault = true; fields.Children.Add(submit);
        Child = new ScrollViewer { Content = fields, HorizontalContentAlignment = HorizontalAlignment.Center };
        security.Changed += Refresh;
        Refresh();
    }

    public void Refresh()
    {
        IsVisible = security.IsLocked;
        confirmation.IsVisible = security.IsFirstUse && !security.IsRecoveringExistingVault;
        fields.Children[4].IsVisible = confirmation.IsVisible;
        description.Text = security.IsRecoveringExistingVault ? L10n.T("请输入已有密码库的主密码以恢复配置。") : L10n.T("主密码保护凭据，闲时自动锁定。");
        password.Text = ""; confirmation.Text = "";
        error.Text = security.ConfigurationError == null ? "" : L10n.T("安全数据恢复或配置读取失败：") + security.ConfigurationError;
        if (IsVisible) Avalonia.Threading.Dispatcher.UIThread.Post(() => password.Focus());
    }

    private async Task Unlock()
    {
        if (security.IsFirstUse && !security.IsRecoveringExistingVault && password.Text != confirmation.Text)
        { error.Text = L10n.T("两次输入的密码不一致。"); return; }
        string secret = password.Text;
        password.Text = ""; confirmation.Text = "";
        try
        {
            if (!await security.Unlock(secret)) error.Text = L10n.T("密码错误或密码库文件损坏。");
        }
        finally { secret = null; }
    }
}
