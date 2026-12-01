using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Gdterm.Core;
using Gdterm.Security.Otp;

namespace Gdterm.Desktop;

internal sealed class OtpWindow : Window
{
    private readonly WorkspaceSecurity security;
    private readonly OtpStoreJson store;
    private readonly ListBox list = new();
    private readonly TextBox search = new() { Watermark = L10n.T("搜索"), Margin = new Thickness(3, 8) };
    private readonly TextBlock error = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 10) };
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private IList<OtpEntry> entries = new List<OtpEntry>();
    private readonly Dictionary<string, TextBlock> codes = new();
    private bool closed;

    public OtpWindow(OtpStoreJson store, WorkspaceSecurity security)
    {
        this.store = store; this.security = security;
        Title = L10n.T("OTP 动态码管理"); Width = 720; Height = 500; MinWidth = 420; MinHeight = 340;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; security.Track(this);
        var toolbar = new WrapPanel();
        void Add(string label, Func<Task> action) => toolbar.Children.Add(WorkspaceUi.Button(label, action, ex => error.Text = ex.Message));
        Add(L10n.T("添加条目"), AddEntry); Add(L10n.T("复制代码"), Copy); Add(L10n.T("下一码"), Advance); Add(L10n.T("删除"), Delete);
        var close = WorkspaceUi.Button(L10n.T("关闭"), () => { Close(); return Task.CompletedTask; }, ex => error.Text = ex.Message);
        close.IsCancel = true; toolbar.Children.Add(close);
        var layout = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(toolbar, Dock.Top); DockPanel.SetDock(search, Dock.Top); DockPanel.SetDock(error, Dock.Bottom);
        layout.Children.Add(toolbar); layout.Children.Add(search); layout.Children.Add(error); layout.Children.Add(list); Content = layout;
        search.TextChanged += (_, _) => Render(); timer.Tick += (_, _) => Tick();
        list.DoubleTapped += async (_, _) => await Run(Copy);
        AddHandler(InputElement.KeyDownEvent, async (_, e) => {
            if (!IsActive || security.IsLocked) return;
            if (e.Key == Key.N && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift)) { e.Handled = true; await Run(AddEntry); }
            else if (e.Key == Key.C && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift)) { e.Handled = true; await Run(Copy); }
            else if (e.Key == Key.F && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift)) { e.Handled = true; search.Focus(); search.SelectAll(); }
            else if (e.Key == Key.H && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift)) { e.Handled = true; await Run(Advance); }
            else if (e.Key == Key.Delete && list.IsKeyboardFocusWithin) { e.Handled = true; await Run(Delete); }
        }, RoutingStrategies.Tunnel);
        security.Changed += Locked;
        Opened += (_, _) => { Reload(); search.Focus(); timer.Start(); };
        Closed += (_, _) => { closed = true; timer.Stop(); security.Changed -= Locked; foreach (var entry in entries) entry.Secret = null; entries.Clear(); codes.Clear(); list.ItemsSource = null; };
    }
    private void Locked() { if (security.IsLocked) Close(); }
    private async Task Run(Func<Task> action) { try { if (!closed && !security.IsLocked) await action(); } catch (Exception ex) { error.Text = ex.Message; } }
    private OtpEntry Selected => (list.SelectedItem as ListBoxItem)?.Tag as OtpEntry;
    private void Reload(string selected = null)
    {
        try
        {
            if (security.IsLocked) return;
            selected ??= Selected?.Id;
            entries = store.LoadAll(); error.Text = ""; Render(selected);
        }
        catch (Exception ex) { entries = new List<OtpEntry>(); list.ItemsSource = null; codes.Clear(); error.Text = ex.Message; }
    }
    private void Render(string selected = null)
    {
        selected ??= Selected?.Id; codes.Clear();
        var rows = entries.Where(e => e.Title.Contains(search.Text ?? "", StringComparison.OrdinalIgnoreCase)).Select(e => {
            var code = new TextBlock { FontFamily = FontFamily.Default, FontSize = 20, TextWrapping = TextWrapping.Wrap };
            codes[e.Id] = code;
            var panel = new StackPanel { Spacing = 4, Margin = new Thickness(8) };
            panel.Children.Add(new TextBlock { Text = e.Title, TextWrapping = TextWrapping.Wrap }); panel.Children.Add(code);
            return new ListBoxItem { Content = panel, Tag = e };
        }).ToArray();
        list.ItemsSource = rows;
        list.SelectedItem = rows.FirstOrDefault(row => ((OtpEntry)row.Tag).Id == selected) ?? rows.FirstOrDefault();
        if (entries.Count == 0 && error.Text == "") error.Text = L10n.T("暂无 OTP 条目"); Tick();
    }
    private void Tick()
    {
        if (closed || security.IsLocked) { if (!closed) Close(); return; }
        foreach (var entry in entries)
            if (codes.TryGetValue(entry.Id, out var code)) code.Text = (entry.CodeAt() ?? L10n.T("密钥无效")) + "  ·  " +
                (entry.IsTotp ? OtpGenerator.SecondsRemaining(entry.Period) + "s" : "HOTP · " + entry.Counter);
    }
    private async Task AddEntry()
    {
        var entry = await OtpEditor.Show(this, security, store.Add);
        if (entry != null && !closed && !security.IsLocked) { Reload(entry.Id); list.Focus(); }
    }
    private async Task Copy()
    {
        if (security.IsLocked || Selected == null) return;
        string code = Selected.CodeAt() ?? throw new InvalidOperationException(L10n.T("该条目的动态码当前不可用（应用未解锁或密钥无效）。"));
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard == null) throw new InvalidOperationException(L10n.T("剪贴板不可用"));
        await clipboard.SetTextAsync(code);
        // Clear only this copied value, preserving any newer clipboard contents.
        var clear = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        clear.Tick += async (_, _) => {
            clear.Stop();
            try { if (await clipboard.TryGetTextAsync() == code) await clipboard.ClearAsync(); } catch { }
            code = null;
        };
        clear.Start();
    }
    private async Task Delete()
    {
        var entry = Selected; if (entry == null || security.IsLocked) return;
        if (await Dialogs.Choose(this, L10n.T("删除"), entry.Title, L10n.T("删除")) != 1 || closed || security.IsLocked) return;
        store.Delete(entry.Id); Reload(); list.Focus();
    }
    private async Task Advance()
    {
        var entry = Selected; if (entry == null || entry.IsTotp || security.IsLocked) return;
        if (await Dialogs.Choose(this, L10n.T("下一码"), L10n.T("推进 HOTP 计数器后无法撤销，继续吗？"), L10n.T("下一码")) != 1 || closed || security.IsLocked) return;
        store.AdvanceCounter(entry.Id); Reload(entry.Id); list.Focus();
    }
}
