using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Gdterm.Connections;
using Gdterm.Core;
using Gdterm.Core.Models;

namespace Gdterm.Desktop;

internal sealed class ScriptsWindow : Window
{
    public ScriptsWindow(LogonScriptStore store, IList<ConnectionConfig> connections, WorkspaceSecurity security)
    {
        Title = L10n.T("登录脚本"); Width = 720; Height = 500; MinWidth = 430; MinHeight = 340;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; security.Track(this);
        var list = new ListBox { Focusable = true };
        var status = new TextBlock { Margin = new Thickness(4, 10), TextWrapping = TextWrapping.Wrap };
        void Refresh(string selectedId = null)
        {
            if (security.IsLocked) return;
            bool restoreFocus = list.IsKeyboardFocusWithin;
            selectedId ??= Selected()?.Id;
            var items = store.Load(true).Select(s => new ListBoxItem { Tag = s, Content =
                (s.Enabled ? "✓ " : "○ ") + s.Name + " · " + (connections.FirstOrDefault(c => c.Id == s.AssociatedConnectionId)?.Name ?? s.AssociatedConnectionId ?? "") }).ToArray();
            list.ItemsSource = items;
            list.SelectedItem = items.FirstOrDefault(i => ((LogonScript)i.Tag).Id == selectedId) ?? items.FirstOrDefault();
            if (restoreFocus) list.Focus();
        }
        LogonScript Selected() => (list.SelectedItem as ListBoxItem)?.Tag as LogonScript;
        async Task Edit(bool create)
        {
            var selected = create ? null : Selected(); if (!create && selected == null) return;
            var draft = await ScriptEditor.Show(this, selected, connections, security, result => {
                if (security.IsLocked) throw new InvalidOperationException(L10n.T("已锁定"));
                var rows = store.Load(true); int index = rows.FindIndex(s => s.Id == result.Id);
                if (index >= 0) rows[index] = result; else rows.Add(result);
                store.Save(rows);
            });
            if (draft != null && !security.IsLocked) { Refresh(draft.Id); list.Focus(); }
        }
        async Task Delete()
        {
            var script = Selected(); if (script == null) return;
            if (await Dialogs.Choose(this, L10n.T("删除"), script.Name, L10n.T("删除")) != 1 || security.IsLocked) return;
            var rows = store.Load(true); rows.RemoveAll(s => s.Id == script.Id); store.Save(rows); Refresh();
        }
        Task Toggle()
        {
            if (security.IsLocked || Selected() is not { } selected) return Task.CompletedTask;
            var rows = store.Load(true); var script = rows.FirstOrDefault(s => s.Id == selected.Id);
            if (script != null) { script.Enabled = !script.Enabled; store.Save(rows); Refresh(); }
            return Task.CompletedTask;
        }
        var toolbar = new WrapPanel();
        var createButton = WorkspaceUi.Button(L10n.T("新建脚本"), () => Edit(true), ex => status.Text = ex.Message);
        toolbar.Children.Add(createButton);
        toolbar.Children.Add(WorkspaceUi.Button(L10n.T("编辑"), () => Edit(false), ex => status.Text = ex.Message));
        toolbar.Children.Add(WorkspaceUi.Button(L10n.T("删除"), Delete, ex => status.Text = ex.Message));
        toolbar.Children.Add(WorkspaceUi.Button(L10n.T("启用/禁用"), Toggle, ex => status.Text = ex.Message));
        var layout = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(toolbar, Dock.Top); DockPanel.SetDock(status, Dock.Bottom);
        layout.Children.Add(toolbar); layout.Children.Add(status); layout.Children.Add(list); Content = layout;
        AddHandler(InputElement.KeyDownEvent, async (_, e) => {
            if (!IsActive) return;
            try
            {
                if (e.Key == Key.Escape) { e.Handled = true; Close(); }
                else if (e.Key == Key.N && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift)) { e.Handled = true; await Edit(true); }
                else if (e.Key == Key.F2 && list.IsKeyboardFocusWithin) { e.Handled = true; await Edit(false); }
                else if (e.Key == Key.Delete && list.IsKeyboardFocusWithin) { e.Handled = true; await Delete(); }
                else if (e.Key == Key.Space && list.IsKeyboardFocusWithin) { e.Handled = true; await Toggle(); }
            }
            catch (Exception ex) { status.Text = ex.Message; }
        }, RoutingStrategies.Tunnel);
        void Locked() { if (security.IsLocked) Close(); }
        security.Changed += Locked; Closed += (_, _) => security.Changed -= Locked;
        Opened += (_, _) => createButton.Focus();
        try { Refresh(); } catch (Exception ex) { status.Text = ex.Message; toolbar.IsEnabled = false; }
    }
}
