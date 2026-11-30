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
using Avalonia.Platform.Storage;
using Gdterm.Core;
using Gdterm.Terminal;
using Gdterm.Terminal.Rendering.Vt;

namespace Gdterm.Desktop;

// A stable snapshot avoids live-output races while navigating or choosing a save path.
internal sealed class TerminalBufferWindow : Window
{
    public TerminalBufferWindow(VtTerminalEngine engine, string host, WorkspaceSecurity security, Action repaint)
    {
        Title = L10n.T("终端缓冲快照"); Width = 900; Height = 650; MinWidth = 460; MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; security.Track(this);
        var lines = new List<string>(engine.GetHistoryLines());
        Gdterm.Terminal.Diagnostics.TerminalLog.Info("TerminalBuffer.Snapshot", "lines=" + lines.Count + " nonempty=" + lines.Count(l => !string.IsNullOrWhiteSpace(l)) + " grid=" + engine.Columns + "x" + engine.Rows);
        var search = new TerminalSearchEngine(lines);
        bool searching = false;
        var query = new TextBox { Watermark = L10n.T("搜索"), MinWidth = 180 };
        var regex = new CheckBox { Content = L10n.T("正则表达式") };
        var matchCase = new CheckBox { Content = L10n.T("区分大小写") };
        var text = new TextBox { Text = string.Join("\n", lines), IsReadOnly = true, AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap, FontFamily = new FontFamily("Cascadia Mono, DejaVu Sans Mono, Menlo, monospace"), Margin = new Thickness(3, 8) };
        var status = new TextBlock { Margin = new Thickness(3, 8), TextWrapping = TextWrapping.Wrap,
            Text = L10n.T("这是打开时的终端缓冲快照；不代表完整远端文件。") };
        bool closed = false;
        bool Allowed() => !closed && !security.IsLocked;
        void SelectMatch(SearchResult result)
        {
            if (result == null || !Allowed()) return;
            int offset = lines.Take(result.LineIndex).Sum(l => l.Length + 1) + result.StartIndex;
            text.CaretIndex = offset; text.SelectionStart = offset; text.SelectionEnd = offset + result.Length;
            status.Text = (search.CurrentIndex + 1) + " / " + search.TotalMatches;
            engine.ScrollToHistoryLine(result.LineIndex); repaint();
        }
        async Task Search()
        {
            if (!Allowed() || searching) return;
            string pattern = query.Text; bool re = regex.IsChecked == true, sensitive = matchCase.IsChecked == true;
            var next = new TerminalSearchEngine(lines);
            int count;
            searching = true;
            try { count = await Task.Run(() => next.Search(pattern, sensitive, re)); }
            finally { searching = false; }
            if (!Allowed()) return;
            search = next;
            status.Text = search.LastError ?? count.ToString(); SelectMatch(search.Current);
        }
        async Task Export(bool html)
        {
            if (!Allowed()) return;
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions {
                Title = L10n.T("导出"), SuggestedFileName = html ? "terminal.html" : "terminal.txt" });
            if (file == null || !Allowed()) return;
            var path = file.TryGetLocalPath() ?? throw new System.IO.IOException(L10n.T("需要本地文件路径。"));
            string content = html ? TerminalBufferExport.ExportAsHtml(lines, host) : TerminalBufferExport.ExportAsText(lines, host);
            await Task.Run(() => TerminalBufferExport.SaveToFile(content, path));
            if (Allowed()) status.Text = L10n.T("已保存");
        }
        var toolbar = new WrapPanel(); toolbar.Children.Add(query); toolbar.Children.Add(regex); toolbar.Children.Add(matchCase);
        toolbar.Children.Add(WorkspaceUi.Button(L10n.T("搜索"), Search, ex => status.Text = ex.Message));
        toolbar.Children.Add(WorkspaceUi.Button(L10n.T("上一个"), () => { SelectMatch(search.Previous()); return Task.CompletedTask; }, ex => status.Text = ex.Message));
        toolbar.Children.Add(WorkspaceUi.Button(L10n.T("下一个"), () => { SelectMatch(search.Next()); return Task.CompletedTask; }, ex => status.Text = ex.Message));
        var footer = new WrapPanel();
        footer.Children.Add(WorkspaceUi.Button(L10n.T("导出文本"), () => Export(false), ex => status.Text = ex.Message));
        footer.Children.Add(WorkspaceUi.Button(L10n.T("导出 HTML"), () => Export(true), ex => status.Text = ex.Message));
        var layout = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(toolbar, Dock.Top); DockPanel.SetDock(footer, Dock.Bottom); DockPanel.SetDock(status, Dock.Bottom);
        layout.Children.Add(toolbar); layout.Children.Add(footer); layout.Children.Add(status); layout.Children.Add(text); Content = layout;
        query.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; try { await Search(); } catch (Exception ex) { status.Text = ex.Message; } } };
        AddHandler(InputElement.KeyDownEvent, async (_, e) => {
            if (!IsActive) return;
            if (e.Key == Key.Escape) { e.Handled = true; Close(); }
            else if (e.Key == Key.S && (e.KeyModifiers == KeyModifiers.Control || e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift)))
            {
                e.Handled = true;
                try { await Export(e.KeyModifiers.HasFlag(KeyModifiers.Shift)); } catch (Exception ex) { status.Text = ex.Message; }
            }
        }, RoutingStrategies.Tunnel);
        Opened += (_, _) => query.Focus();
        void Locked() { if (security.IsLocked) Close(); }
        security.Changed += Locked; Closed += (_, _) => { closed = true; security.Changed -= Locked; };
    }
}
