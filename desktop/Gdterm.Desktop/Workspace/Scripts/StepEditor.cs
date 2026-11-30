using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Gdterm.Core;
using Gdterm.Core.Models;

namespace Gdterm.Desktop;

internal static class StepEditor
{
    public static async Task<LogonStep> Show(Window owner, LogonStep step, WorkspaceSecurity security)
    {
        var window = new Window { Title = L10n.T("脚本步骤"), Width = 500, Height = 460, MinWidth = 360, MinHeight = 340,
            WindowStartupLocation = WindowStartupLocation.CenterOwner }; security.Track(window);
        var kind = new ComboBox { ItemsSource = Enum.GetValues<LogonStepType>(), SelectedItem = step?.Type ?? LogonStepType.Send, HorizontalAlignment = HorizontalAlignment.Stretch };
        var value = new TextBox { Text = step?.Value ?? "", AcceptsReturn = true, MinHeight = 85 };
        var timeout = new TextBox { Text = (step?.TimeoutMs ?? 10000).ToString() };
        var description = new TextBox { Text = step?.Description ?? "" };
        var fields = new StackPanel { Spacing = 8 };
        WorkspaceUi.Field(fields, L10n.T("类型"), kind); WorkspaceUi.Field(fields, L10n.T("文本"), value);
        WorkspaceUi.Field(fields, L10n.T("等待/延时（毫秒）"), timeout); WorkspaceUi.Field(fields, L10n.T("说明"), description);
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap }; fields.Children.Add(error);
        var footer = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        var cancel = WorkspaceUi.Button(L10n.T("取消"), () => { window.Close(); return Task.CompletedTask; }, ex => error.Text = ex.Message);
        cancel.IsCancel = true; footer.Children.Add(cancel);
        var save = WorkspaceUi.Button(L10n.T("保存"), () => {
            if (security.IsLocked) return Task.CompletedTask;
            var type = (LogonStepType)kind.SelectedItem;
            if (!int.TryParse(timeout.Text, out int duration) || duration < 0 || duration > 600000 ||
                (type != LogonStepType.Delay && string.IsNullOrWhiteSpace(value.Text))) throw new ArgumentException(L10n.T("请填写步骤文本及有效等待时间。"));
            window.Close(new LogonStep { Type = type, Value = value.Text, TimeoutMs = duration, Description = description.Text });
            return Task.CompletedTask;
        }, ex => error.Text = ex.Message); save.IsDefault = true; footer.Children.Add(save);
        WorkspaceUi.SaveShortcut(window, save);
        var layout = new DockPanel { Margin = new Thickness(20) }; DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(footer); layout.Children.Add(new ScrollViewer { Content = fields }); window.Content = layout;
        void Locked() { if (security.IsLocked) window.Close(); }
        security.Changed += Locked; window.Opened += (_, _) => kind.Focus();
        try { return await window.ShowDialog<LogonStep>(owner); } finally { security.Changed -= Locked; }
    }
}
