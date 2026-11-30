using System;
using System.Threading.Tasks;
using System.Linq;
using Gdterm.Security;
using Gdterm.Core.Models;
using Gdterm.UI.Services;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Gdterm.Core;

namespace Gdterm.Desktop;

internal static class Dialogs
{
    public static async Task<DangerousCommandPrompt.Answer> ConfirmCommand(Window owner, GateDecision decision)
    {
        int count = Math.Max(1, decision.ConfirmCount);
        var once = new CheckBox { Content = L10n.T("本次运行内不再提示命中的规则") };
        var always = new CheckBox { Content = L10n.T("永久豁免命中的规则（写入配置）") };
        bool exempt = decision.HighestLevel != DangerLevel.Critical;
        var rules = decision.Hits.Select(h => h.RuleId).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        for (int step = 1; step <= count; step++)
        {
            var panel = new StackPanel { Spacing = 8, MaxWidth = 490 };
            panel.Children.Add(new TextBlock { Text = string.Join(", ", decision.Hits.Select(h => h.RuleName).Distinct()) +
                "\n" + decision.Text, TextWrapping = TextWrapping.Wrap });
            if (exempt && step == count) { panel.Children.Add(once); panel.Children.Add(always); }
            int result = await Show(owner, L10n.Tf("⚠️ {0} - 第 {1}/{2} 次确认", decision.HighestLevel, step, count),
                panel, L10n.Tf("确认 ({0}/{1})", step, count));
            if (result == 0) return new DangerousCommandPrompt.Answer();
        }
        return new DangerousCommandPrompt.Answer { Confirmed = true,
            SessionRules = exempt && once.IsChecked == true ? rules : null,
            PermanentRules = exempt && always.IsChecked == true ? rules : null };
    }
    // Closing the window, including through the window manager, returns the default (reject).
    public static Task<int> Choose(Window owner, string title, string message, params string[] actions)
    {
        var content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 510 };
        return Show(owner, title, content, actions);
    }

    public static async Task<string> Path(Window owner, string title, string initial)
    {
        var box = new TextBox { Text = initial, MinWidth = 320 };
        return await Show(owner, title, box, L10n.T("确定")) == 1 ? box.Text : null;
    }

    private static Task<int> Show(Window owner, string title, Control content, params string[] actions)
    {
        var dialog = new Window { Title = title, MinWidth = 350, MaxWidth = 600,
            SizeToContent = SizeToContent.WidthAndHeight, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        dialog.AddHandler(InputElement.KeyDownEvent, (_, e) => {
            if (e.Key == Key.Escape) { e.Handled = true; dialog.Close(0); }
        }, RoutingStrategies.Tunnel);
        var row = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        void Add(string label, int result)
        {
            var button = new Button { Content = label, Margin = new Thickness(4), Padding = new Thickness(14, 6), IsCancel = result == 0 };
            button.Click += (_, _) => dialog.Close(result);
            row.Children.Add(button);
            if (result == 0) dialog.Opened += (_, _) => { if (content is TextBox input) input.Focus(); else button.Focus(); };
        }
        Add(L10n.T("取消"), 0);
        for (int i = 0; i < actions.Length; i++) Add(actions[i], i + 1);
        dialog.Content = new StackPanel { Spacing = 16, Margin = new Thickness(20), Children = {
            new ScrollViewer { MaxHeight = 340, Content = content }, row } };
        return dialog.ShowDialog<int>(owner);
    }
}
