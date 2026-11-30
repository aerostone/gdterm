using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Input;
using Avalonia.Interactivity;
using Gdterm.Core;
using Gdterm.Core.Models;

namespace Gdterm.Desktop;

internal static class ScriptEditor
{
    public static async Task<LogonScript> Show(Window owner, LogonScript source, IList<ConnectionConfig> connections, WorkspaceSecurity security, Action<LogonScript> persist)
    {
        if (security.IsLocked) return null;
        var window = new Window { Title = source == null ? L10n.T("新建脚本") : L10n.T("编辑脚本"), Width = 650, Height = 650,
            MinWidth = 420, MinHeight = 440, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        security.Track(window);
        var name = new TextBox { Text = source?.Name ?? "" };
        var description = new TextBox { Text = source?.Description ?? "", AcceptsReturn = true, MinHeight = 55 };
        var enabled = new CheckBox { Content = L10n.T("启用"), IsChecked = source?.Enabled != false };
        var choices = new List<ComboBoxItem> { new() { Content = L10n.T("未关联"), Tag = "" } };
        choices.AddRange(connections.Where(c => c.Protocol == Gdterm.Core.Enums.ProtocolType.SSH).Select(c => new ComboBoxItem { Content = c.Name, Tag = c.Id }));
        if (!string.IsNullOrEmpty(source?.AssociatedConnectionId) && choices.All(c => (string)c.Tag != source.AssociatedConnectionId))
            choices.Add(new ComboBoxItem { Content = source.AssociatedConnectionId, Tag = source.AssociatedConnectionId });
        var connection = new ComboBox { ItemsSource = choices, SelectedItem = choices.FirstOrDefault(c => (string)c.Tag == source?.AssociatedConnectionId) ?? choices[0], HorizontalAlignment = HorizontalAlignment.Stretch };
        var steps = source?.Steps.Select(s => new LogonStep { Type = s.Type, Value = s.Value, TimeoutMs = s.TimeoutMs, Description = s.Description }).ToList() ?? new List<LogonStep>();
        var list = new ListBox { MinHeight = 140, Focusable = true };
        void Refresh(int selected = -1)
        {
            list.ItemsSource = steps.Select((s, i) => new ListBoxItem { Content = (i + 1) + ". " + s.Type + " · " + s.Value + " · " + s.TimeoutMs + " ms" }).ToArray();
            list.SelectedIndex = selected;
        }
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var toolbar = new WrapPanel();
        void Button(string text, Func<Task> action) => toolbar.Children.Add(WorkspaceUi.Button(text, action, ex => error.Text = ex.Message));
        async Task Edit(bool create)
        {
            int index = list.SelectedIndex; if (!create && (index < 0 || index >= steps.Count)) return;
            var step = await StepEditor.Show(window, create ? null : steps[index], security);
            if (step == null || security.IsLocked) return;
            if (create) { steps.Add(step); index = steps.Count - 1; } else steps[index] = step;
            Refresh(index);
            list.Focus();
        }
        Button(L10n.T("添加步骤"), () => Edit(true)); Button(L10n.T("编辑"), () => Edit(false));
        Button(L10n.T("删除"), () => { int i = list.SelectedIndex; if (i >= 0 && i < steps.Count) { steps.RemoveAt(i); Refresh(Math.Min(i, steps.Count - 1)); } return Task.CompletedTask; });
        Task Move(int delta)
        {
            int from = list.SelectedIndex, to = from + delta;
            if (from >= 0 && to >= 0 && to < steps.Count) { (steps[from], steps[to]) = (steps[to], steps[from]); Refresh(to); }
            return Task.CompletedTask;
        }
        Button(L10n.T("上移"), () => Move(-1)); Button(L10n.T("下移"), () => Move(1));
        window.AddHandler(InputElement.KeyDownEvent, async (_, e) => {
            if (!window.IsActive || security.IsLocked) return;
            try
            {
                if (e.Key == Key.N && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift)) { e.Handled = true; await Edit(true); }
                else if (e.Key == Key.F2 && list.IsKeyboardFocusWithin) { e.Handled = true; await Edit(false); }
                else if (e.KeyModifiers == KeyModifiers.Alt && (e.Key == Key.Up || e.Key == Key.Down))
                { e.Handled = true; await Move(e.Key == Key.Up ? -1 : 1); }
            }
            catch (Exception ex) { error.Text = ex.Message; }
        }, RoutingStrategies.Tunnel);
        var fields = new StackPanel { Spacing = 8 };
        WorkspaceUi.Field(fields, L10n.T("名称"), name); WorkspaceUi.Field(fields, L10n.T("说明"), description);
        WorkspaceUi.Field(fields, L10n.T("关联连接"), connection); fields.Children.Add(enabled);
        fields.Children.Add(toolbar); fields.Children.Add(list); fields.Children.Add(error);
        var footer = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        var cancel = WorkspaceUi.Button(L10n.T("取消"), () => { window.Close(); return Task.CompletedTask; }, ex => error.Text = ex.Message);
        cancel.IsCancel = true; footer.Children.Add(cancel);
        var save = WorkspaceUi.Button(L10n.T("保存"), () => {
            if (security.IsLocked) return Task.CompletedTask;
            if (string.IsNullOrWhiteSpace(name.Text) || steps.Count == 0) throw new ArgumentException(L10n.T("请填写脚本名称并添加步骤。"));
            var result = new LogonScript { Id = source?.Id ?? Guid.NewGuid().ToString(), Name = name.Text.Trim(), Description = description.Text,
                Enabled = enabled.IsChecked == true, AssociatedConnectionId = (connection.SelectedItem as ComboBoxItem)?.Tag as string, Steps = steps };
            persist(result); window.Close(result);
            return Task.CompletedTask;
        }, ex => error.Text = ex.Message);
        footer.Children.Add(save); save.IsDefault = true;
        WorkspaceUi.SaveShortcut(window, save);
        var layout = new DockPanel { Margin = new Thickness(20) }; DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(footer); layout.Children.Add(new ScrollViewer { Content = fields }); window.Content = layout;
        void Locked() { if (security.IsLocked) window.Close(); }
        security.Changed += Locked; window.Opened += (_, _) => name.Focus(); Refresh();
        try { return await window.ShowDialog<LogonScript>(owner); } finally { security.Changed -= Locked; }
    }
}
