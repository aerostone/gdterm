using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Gdterm.Connections;
using Gdterm.Core;
using Gdterm.Core.Models;

namespace Gdterm.Desktop;

internal static class TerminalProfileEditor
{
    public static async Task Show(Window owner, ConnectionWorkspace workspace, ConnectionConfig config, WorkspaceSecurity security)
    {
        if (security.IsLocked) return;
        var profile = TerminalProfile.FromMetadata(config.Metadata);
        var window = new Window { Title = L10n.T("终端设置") + " · " + config.Name, Width = 530, Height = 650,
            MinWidth = 380, MinHeight = 420, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        security.Track(window);
        var fields = new StackPanel { Spacing = 8 };
        var term = new TextBox { Text = profile.TerminalType };
        var encoding = new TextBox { Text = profile.Encoding };
        var font = new TextBox { Text = profile.FontName };
        var size = new TextBox { Text = profile.FontSize.ToString() };
        var scrollback = new TextBox { Text = profile.ScrollbackLines.ToString() };
        var locale = new TextBox { Text = profile.Locale };
        ComboBox Choose(string[] values, string selected) => new() { ItemsSource = values,
            SelectedIndex = Math.Max(0, Array.IndexOf(values, selected)), HorizontalAlignment = HorizontalAlignment.Stretch };
        var cursor = Choose(new[] { "Block", "Underline", "Bar" }, profile.CursorStyle);
        var rightClick = Choose(new[] { "ContextMenu", "Remote", "Paste" }, profile.RightClickMode);
        var blink = new CheckBox { Content = L10n.T("光标闪烁"), IsChecked = profile.CursorBlink };
        var copy = new CheckBox { Content = L10n.T("选中即复制"), IsChecked = profile.CopyOnSelect };
        var trim = new CheckBox { Content = L10n.T("复制时去除尾部空白"), IsChecked = profile.TrimTrailingWhitespace };
        var autoLog = new CheckBox { Content = L10n.T("连接后自动记录文本日志（明文，默认关闭）"), IsChecked = profile.AutoLog };
        var hide = new CheckBox { Content = L10n.T("输入时隐藏鼠标指针"), IsChecked = profile.HideMousePointerWhileTyping };
        WorkspaceUi.Field(fields, "TERM", term); WorkspaceUi.Field(fields, L10n.T("编码"), encoding);
        WorkspaceUi.Field(fields, L10n.T("字体"), font); WorkspaceUi.Field(fields, L10n.T("字体大小（0 为默认）"), size);
        WorkspaceUi.Field(fields, L10n.T("回滚行数"), scrollback); WorkspaceUi.Field(fields, "Locale", locale);
        WorkspaceUi.Field(fields, L10n.T("光标样式"), cursor); fields.Children.Add(blink);
        WorkspaceUi.Field(fields, L10n.T("右键行为"), rightClick); fields.Children.Add(copy); fields.Children.Add(trim); fields.Children.Add(hide); fields.Children.Add(autoLog);
        fields.Children.Add(new TextBlock { Text = L10n.T("保存后新建会话生效；已有会话继续使用原设置。"), TextWrapping = TextWrapping.Wrap });
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap }; fields.Children.Add(error);
        var footer = new WrapPanel { Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = WorkspaceUi.Button(L10n.T("取消"), () => { window.Close(); return Task.CompletedTask; }, ex => error.Text = ex.Message);
        cancel.IsCancel = true; footer.Children.Add(cancel);
        var save = WorkspaceUi.Button(L10n.T("保存"), () => {
            if (security.IsLocked) return Task.CompletedTask;
            if (!int.TryParse(size.Text, out int fontSize) || !int.TryParse(scrollback.Text, out int lines))
                throw new ArgumentException(L10n.T("终端设置无效。"));
            profile.TerminalType = term.Text?.Trim(); profile.Encoding = encoding.Text?.Trim(); profile.FontName = font.Text?.Trim();
            profile.FontSize = fontSize; profile.ScrollbackLines = lines; profile.Locale = locale.Text?.Trim();
            profile.CursorStyle = cursor.SelectedItem as string; profile.RightClickMode = rightClick.SelectedItem as string;
            profile.CursorBlink = blink.IsChecked == true; profile.CopyOnSelect = copy.IsChecked == true; profile.TrimTrailingWhitespace = trim.IsChecked == true;
            profile.HideMousePointerWhileTyping = hide.IsChecked == true; profile.AutoLog = autoLog.IsChecked == true;
            workspace.SaveTerminalProfile(config.Id, profile); window.Close(); return Task.CompletedTask;
        }, ex => error.Text = ex.Message);
        save.IsDefault = true; footer.Children.Add(save);
        WorkspaceUi.SaveShortcut(window, save);
        var layout = new DockPanel { Margin = new Thickness(20) }; DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(footer); layout.Children.Add(new ScrollViewer { Content = fields }); window.Content = layout;
        void Locked() { if (security.IsLocked) window.Close(); }
        security.Changed += Locked; window.Opened += (_, _) => term.Focus();
        try { await window.ShowDialog(owner); } finally { security.Changed -= Locked; }
    }
}
