using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Gdterm.Desktop;

internal static class WorkspaceUi
{
    public static Button Button(string label, Func<Task> execute, Action<Exception> error)
    {
        var button = new Button { Content = label, Margin = new Thickness(3), Padding = new Thickness(14, 6), MinHeight = 34 };
        AutomationProperties.SetName(button, label);
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            try { await execute(); } catch (Exception ex) { error(ex); }
            finally { button.IsEnabled = true; }
        };
        return button;
    }

    public static void Field(StackPanel panel, string label, TextBox editor)
    {
        AutomationProperties.SetName(editor, label);
        panel.Children.Add(new TextBlock { Text = label });
        panel.Children.Add(editor);
    }
}
