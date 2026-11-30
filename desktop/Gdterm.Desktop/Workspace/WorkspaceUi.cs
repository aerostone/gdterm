using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Gdterm.Desktop;

internal static class WorkspaceUi
{
    public static void SaveShortcut(Window window, Button save)
    {
        window.AddHandler(InputElement.KeyDownEvent, (_, e) => {
            if (window.IsActive && e.Key == Key.S && e.KeyModifiers == KeyModifiers.Control && save.IsEnabled)
            { e.Handled = true; save.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent)); }
        }, RoutingStrategies.Tunnel);
    }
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

    public static void Field(StackPanel panel, string label, Control editor)
    {
        AutomationProperties.SetName(editor, label);
        panel.Children.Add(new TextBlock { Text = label });
        panel.Children.Add(editor);
    }
}
