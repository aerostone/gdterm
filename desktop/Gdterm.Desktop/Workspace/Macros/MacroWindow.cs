using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Gdterm.Core;
using Gdterm.Terminal;

namespace Gdterm.Desktop;

internal sealed class MacroWindow : Window
{
    private sealed class MacroItem
    {
        public string Path;
        public string Name;
        public int Steps;
        public string Duration;
        public override string ToString() => Name + " · " + Steps + " " + L10n.T("步") + " · " + Duration;
    }

    private readonly string directory;
    private readonly WorkspaceSecurity security;
    private readonly Func<SshPane> activePane;
    private readonly ListBox list = new() { MinHeight = 180, Focusable = true };
    private readonly TextBox name = new() { Watermark = L10n.T("宏名称（存于 data/macros/）：") };
    private readonly ComboBox speed = new() { ItemsSource = new[] { "1x", "2x", "4x" }, SelectedIndex = 0, Width = 90 };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 8) };
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private MacroRecorder pending;
    private SshPane recordSource;
    private SshPane pendingSource;
    private object recordIdentity;
    private CancellationTokenSource replay;
    private bool closed, busy;
    private readonly List<(Button Button, Func<bool> Enabled)> actions = new();
    private bool Allowed => !closed && !security.IsLocked;

    public MacroWindow(string directory, WorkspaceSecurity security, Func<SshPane> activePane)
    {
        this.directory = directory ?? throw new ArgumentNullException(nameof(directory));
        this.security = security ?? throw new ArgumentNullException(nameof(security));
        this.activePane = activePane ?? throw new ArgumentNullException(nameof(activePane));
        Directory.CreateDirectory(directory);
        Title = L10n.T("宏管理"); Width = 760; Height = 560; MinWidth = 520; MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; security.Track(this);

        var warning = new TextBlock { Text = L10n.T("宏会记录实际发送到终端的输入，可能包含密码；宏文件未加密并保存在本机。"),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 2, 4, 10) };
        var toolbar = new WrapPanel();
        Add(toolbar, L10n.T("● 录制"), StartRecording, () => !busy && recordSource == null && activePane()?.IsConnected == true);
        Add(toolbar, L10n.T("■ 停止"), StopRecording, () => recordSource != null);
        Add(toolbar, L10n.T("▶ 回放"), ReplaySelected, () => !busy && recordSource == null && list.SelectedItem != null && activePane()?.IsConnected == true);
        Add(toolbar, L10n.T("取消回放"), () => { replay?.Cancel(); return Task.CompletedTask; }, () => busy);
        Add(toolbar, L10n.T("导入"), Import);
        Add(toolbar, L10n.T("导出"), Export, () => list.SelectedItem != null);
        Add(toolbar, L10n.T("删除"), DeleteSelected, () => !busy && list.SelectedItem != null);

        var save = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Margin = new Thickness(0, 8, 0, 0) };
        name.VerticalAlignment = speed.VerticalAlignment = VerticalAlignment.Center;
        name.Margin = new Thickness(4); speed.Margin = new Thickness(4);
        save.Children.Add(name); Grid.SetColumn(speed, 1); save.Children.Add(speed);
        var saveButton = WorkspaceUi.Button(L10n.T("保存录制"), SavePending, ex => status.Text = ex.Message);
        Grid.SetColumn(saveButton, 2); save.Children.Add(saveButton);
        actions.Add((saveButton, () => pending?.StepCount > 0));

        var layout = new DockPanel { Margin = new Thickness(16) };
        foreach (var control in new Control[] { status, save, toolbar, warning })
        { DockPanel.SetDock(control, Dock.Bottom); layout.Children.Add(control); }
        layout.Children.Add(list); Content = layout;

        timer.Tick += (_, _) => { UpdateRecordingStatus(); UpdateButtons(); }; timer.Start();
        list.SelectionChanged += (_, _) => UpdateButtons();
        Opened += (_, _) => { Refresh(); list.Focus(); };
        AddHandler(InputElement.KeyDownEvent, async (_, e) =>
        {
            if (!Allowed || !IsActive) return;
            try
            {
                if (e.Key == Key.Escape && !busy) { e.Handled = true; Close(); }
                else if (e.Key == Key.Delete && list.IsKeyboardFocusWithin) { e.Handled = true; await DeleteSelected(); }
                else if (e.Key == Key.Enter && list.IsKeyboardFocusWithin) { e.Handled = true; await ReplaySelected(); }
                else if (e.Key == Key.S && e.KeyModifiers == KeyModifiers.Control) { e.Handled = true; await SavePending(); }
                else if (e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift))
                {
                    if (e.Key == Key.R) { e.Handled = true; if (recordSource == null) await StartRecording(); else await StopRecording(); }
                    else if (e.Key == Key.X) { e.Handled = true; replay?.Cancel(); }
                    else if (e.Key == Key.I) { e.Handled = true; await Import(); }
                    else if (e.Key == Key.E) { e.Handled = true; await Export(); }
                    else if (e.Key == Key.F) { e.Handled = true; name.Focus(); name.SelectAll(); }
                }
            }
            catch (Exception ex) { status.Text = ex.Message; }
        }, RoutingStrategies.Tunnel);
        Closed += (_, _) =>
        {
            closed = true; timer.Stop(); replay?.Cancel();
            recordSource?.StopMacroRecording()?.Dispose(); recordSource = null;
            pending?.Dispose(); pending = null;
        };
        Refresh();
    }

    private void Add(Panel panel, string label, Func<Task> action, Func<bool> enabled = null)
    {
        var button = WorkspaceUi.Button(label, async () => { await action(); UpdateButtons(); }, ex => status.Text = ex.Message);
        panel.Children.Add(button); actions.Add((button, enabled ?? (() => true)));
    }

    private void UpdateButtons()
    {
        foreach (var action in actions) action.Button.IsEnabled = Allowed && action.Enabled();
        speed.IsEnabled = Allowed && !busy;
    }

    private void Refresh(string selectedPath = null)
    {
        if (!Allowed) return;
        selectedPath ??= (list.SelectedItem as MacroItem)?.Path;
        var items = new List<MacroItem>();
        foreach (var path in Directory.GetFiles(directory, "*.json").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            var item = new MacroItem { Path = path, Name = Path.GetFileNameWithoutExtension(path), Steps = 0, Duration = L10n.T("损坏") };
            try
            {
                using (var macro = MacroRecorder.FromFile(path))
                { item.Steps = macro.StepCount; item.Duration = macro.Duration.TotalSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "s"; }
            }
            catch { }
            items.Add(item);
        }
        list.ItemsSource = items;
        list.SelectedItem = items.FirstOrDefault(i => string.Equals(i.Path, selectedPath, StringComparison.OrdinalIgnoreCase));
        status.Text = items.Count == 0 ? L10n.T("还没有保存的宏") : L10n.Tf("共 {0} 个宏", items.Count);
    }

    private void UpdateRecordingStatus()
    {
        if (!Allowed) return;
        if ((recordSource != null && (!recordSource.IsConnected || recordSource.MacroSessionIdentity != recordIdentity)) ||
            (pendingSource != null && (!pendingSource.IsConnected || pendingSource.MacroSessionIdentity != recordIdentity)))
        {
            recordSource?.StopMacroRecording()?.Dispose(); recordSource = null;
            pending?.Dispose(); pending = null; pendingSource = null;
            status.Text = L10n.T("录制源已断开或录制已结束。"); return;
        }
        if (recordSource?.IsMacroRecording == true)
            status.Text = L10n.T("正在录制… ") + recordSource.MacroStepCount + L10n.T(" 步");
    }

    private async Task StartRecording()
    {
        var pane = activePane();
        if (!Allowed || busy || recordSource?.IsMacroRecording == true) return;
        if (pane?.IsConnected != true) { status.Text = L10n.T("当前终端未连接。"); return; }
        if (await Dialogs.Choose(this, L10n.T("开始录制"), L10n.T("宏会记录实际发送到终端的输入，可能包含密码；宏文件未加密并保存在本机。") +
            (pending != null ? "\n" + L10n.T("未保存的宏将被丢弃。是否继续？") : ""), L10n.T("开始录制")) != 1) return;
        if (!Allowed || activePane() != pane || !pane.IsConnected) return;
        pending?.Dispose(); pending = null;
        pane.StartMacroRecording();
        recordSource = pane; recordIdentity = pane.MacroSessionIdentity; pendingSource = null;
        Owner?.Activate();
        pane.FocusInput();
        status.Text = L10n.T("正在录制… 录制源锁定为当前标签页；切换标签不影响录制。");
    }

    private Task StopRecording()
    {
        if (!Allowed) return Task.CompletedTask;
        var completed = recordSource?.StopMacroRecording();
        pendingSource = recordSource;
        recordSource = null;
        if (completed == null) { status.Text = L10n.T("录制源已断开或录制已结束。"); return Task.CompletedTask; }
        pending?.Dispose(); pending = completed;
        status.Text = pending.StepCount == 0 ? L10n.T("本次录制为空（未捕获到按键）。")
            : L10n.T("录制完成：") + pending.StepCount + L10n.T(" 步 / ") + pending.Duration.TotalSeconds.ToString("0.0") + L10n.T("s。点「保存」存为文件。");
        return Task.CompletedTask;
    }

    private async Task SavePending()
    {
        UpdateRecordingStatus();
        if (!Allowed || pending == null || pending.StepCount == 0) { status.Text = L10n.T("没有可保存的录制。"); return; }
        string fileName = SafeFileName(name.Text);
        if (fileName.Length == 0) { status.Text = L10n.T("请填写宏名称。"); name.Focus(); return; }
        string path = Path.Combine(directory, fileName + ".json");
        if (File.Exists(path) && await Dialogs.Choose(this, L10n.T("保存宏"), L10n.T("已存在同名宏，覆盖？"), L10n.T("覆盖")) != 1) return;
        UpdateRecordingStatus();
        if (!Allowed || pending == null) return;
        pending.SaveToFile(path);
        pending.Dispose(); pending = null; pendingSource = null; name.Text = "";
        Refresh(path); status.Text = L10n.T("已保存：") + fileName;
    }

    private async Task Import()
    {
        if (!Allowed) return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = L10n.T("载入宏文件"), AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType(L10n.T("宏文件 (*.json)|*.json")) { Patterns = new[] { "*.json" } } } });
        if (!Allowed || files.Count == 0) return;
        string source = files[0].TryGetLocalPath() ?? throw new IOException(L10n.T("需要本地文件路径。"));
        using var validation = MacroRecorder.FromFile(source);
        string fileName = SafeFileName(Path.GetFileNameWithoutExtension(source));
        if (fileName.Length == 0) throw new InvalidDataException(L10n.T("宏名称无效。"));
        string destination = Path.Combine(directory, fileName + ".json");
        if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase))
        { Refresh(destination); return; }
        if (File.Exists(destination) && await Dialogs.Choose(this, L10n.T("载入宏"), L10n.T("已存在同名宏，覆盖？"), L10n.T("覆盖")) != 1) return;
        if (!Allowed) return;
        validation.SaveToFile(destination); Refresh(destination); status.Text = L10n.T("已载入：") + fileName;
    }

    private async Task Export()
    {
        var selected = list.SelectedItem as MacroItem;
        if (!Allowed || selected == null) { status.Text = L10n.T("请先选择宏。"); return; }
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = L10n.T("导出宏"), SuggestedFileName = Path.GetFileName(selected.Path),
            DefaultExtension = "json", ShowOverwritePrompt = true });
        if (!Allowed || file == null) return;
        string target = file.TryGetLocalPath() ?? throw new IOException(L10n.T("需要本地文件路径。"));
        if (!string.Equals(Path.GetFullPath(selected.Path), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) File.Copy(selected.Path, target, true);
        status.Text = L10n.T("宏已导出。");
    }

    private async Task DeleteSelected()
    {
        var selected = list.SelectedItem as MacroItem;
        if (!Allowed || selected == null) { status.Text = L10n.T("请先选择宏。"); return; }
        if (await Dialogs.Choose(this, L10n.T("删除宏"), L10n.T("删除宏「") + selected.Name + L10n.T("」？"), L10n.T("删除")) != 1 || !Allowed) return;
        File.Delete(selected.Path); Refresh(); status.Text = L10n.T("已删除 ") + "1" + L10n.T(" 个宏。");
    }

    private async Task ReplaySelected()
    {
        var selected = list.SelectedItem as MacroItem;
        var pane = activePane();
        if (!Allowed || selected == null) { status.Text = L10n.T("请先选择宏。"); return; }
        if (pane?.IsConnected != true) { status.Text = L10n.T("当前终端未连接。"); return; }
        if (busy || recordSource?.IsMacroRecording == true) return;
        var current = new CancellationTokenSource(); replay = current; busy = true;
        UpdateButtons();
        try
        {
            using (var macro = MacroRecorder.FromFile(selected.Path))
            {
                bool completed = await pane.ReplayMacroAsync(macro, SelectedSpeed(), current.Token);
                if (Allowed) status.Text = completed ? L10n.T("回放完成。") : L10n.T("回放已取消或目标会话已变化。");
            }
        }
        catch (OperationCanceledException) { if (Allowed) status.Text = L10n.T("已取消"); }
        catch (Exception ex) { if (Allowed) status.Text = L10n.T("回放失败：") + ex.Message; }
        finally { busy = false; if (replay == current) replay = null; current.Dispose(); UpdateButtons(); }
    }

    private double SelectedSpeed() => speed.SelectedIndex == 1 ? 2.0 : speed.SelectedIndex == 2 ? 4.0 : 1.0;

    private static string SafeFileName(string value)
    {
        var result = (value ?? "").Trim();
        foreach (char invalid in "<>:\"/\\|?*".Concat(Path.GetInvalidFileNameChars()).Distinct()) result = result.Replace(invalid, '_');
        return result.Trim().TrimEnd('.');
    }
}
