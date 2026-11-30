using System.Linq;
using Avalonia.Controls;
using Avalonia.Layout;
using Gdterm.Core;

namespace Gdterm.Desktop;

internal static class CredentialPicker
{
    public static ComboBox Create(WorkspaceSecurity security, string selected)
    {
        var items = new[] { new ComboBoxItem { Content = L10n.T("自动匹配或继承分组凭据"), Tag = (string)null } }
            .Concat(security.Vault.ListEntries().Select(e => new ComboBoxItem { Content = e.Title + " · " + e.Username, Tag = e.Id })).ToList();
        // Keep dangling references visible; opening and saving a form must not silently erase them.
        if (!string.IsNullOrEmpty(selected) && items.All(i => (string)i.Tag != selected))
            items.Add(new ComboBoxItem { Content = L10n.T("凭据已不存在") + " · " + selected, Tag = selected });
        return new ComboBox { ItemsSource = items, SelectedItem = items.FirstOrDefault(i => (string)i.Tag == selected) ?? items[0], HorizontalAlignment = HorizontalAlignment.Stretch };
    }
    public static string Selected(ComboBox picker) => (picker.SelectedItem as ComboBoxItem)?.Tag as string;
}
