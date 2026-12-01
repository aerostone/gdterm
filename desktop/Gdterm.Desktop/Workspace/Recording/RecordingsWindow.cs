using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Gdterm.Core;
using Gdterm.Core.Recording;
using Gdterm.Terminal.Rendering.Vt;

namespace Gdterm.Desktop;

internal sealed class RecordingsWindow : Window
{
    private sealed class Item
    {
        public string Path;
        public bool Log;
        public override string ToString() => (Log ? "LOG · " : "GTR · ") + System.IO.Path.GetFileName(Path);
    }
    private readonly string directory, logs;
    private readonly WorkspaceSecurity security;
    private readonly Func<TerminalView> activeView;
    private readonly Func<IEnumerable<string>> activePaths;
    private readonly TextBox filter = new() { Watermark = L10n.T("过滤录制和日志…"), Margin = new Thickness(3, 6) };
    private readonly ListBox list = new() { Focusable = true, MinHeight = 85 };
    private readonly ContentControl stage = new();
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 8) };
    private readonly TextBlock progress = new() { Text = "00:00 / 00:00", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6) };
    private readonly ComboBox speed = new() { ItemsSource = new[] { "0.5x", "1x", "2x", "4x", "8x" }, SelectedIndex = 1, Width = 90, Margin = new Thickness(4) };
    private readonly Slider seek = new() { Minimum = 0, Maximum = 1000, Margin = new Thickness(4) };
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private readonly Stopwatch clock = new();
    private Button play;
    private VtTerminalEngine engine;
    private TerminalCanvas canvas;
    private SessionPlayback playback;
    private bool closed, updatingSeek, busy;
    private int loadVersion;
    private Item loaded;
    private bool Allowed => !closed && !security.IsLocked;
    private bool Active(string path) => activePaths().Any(p => string.Equals(System.IO.Path.GetFullPath(p), System.IO.Path.GetFullPath(path),
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));

    public RecordingsWindow(string root, WorkspaceSecurity security, Func<TerminalView> activeView, Func<IEnumerable<string>> activePaths)
    {
        directory = System.IO.Path.Combine(root, "recordings"); logs = System.IO.Path.Combine(root, "logs", "terminal");
        this.security = security; this.activeView = activeView; this.activePaths = activePaths;
        Title = L10n.T("录制与日志"); Width = 960; Height = 720; MinWidth = 560; MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; security.Track(this);
        var toolbar = new WrapPanel();
        Add(toolbar, L10n.T("录制/停止当前会话"), ToggleRecording);
        Add(toolbar, L10n.T("文本日志开关"), ToggleLog);
        Add(toolbar, L10n.T("刷新"), Reload);
        Add(toolbar, L10n.T("导入录制"), Import);
        Add(toolbar, L10n.T("导出"), Export);
        Add(toolbar, L10n.T("删除"), Delete);
        var controls = new WrapPanel();
        play = Add(controls, L10n.T("播放"), Play);
        Add(controls, L10n.T("重新开始"), () => PlayFrom(true));
        controls.Children.Add(speed); controls.Children.Add(progress);
        var hint = new TextBlock { Text = L10n.T("回放仅在本机显示输出，不会执行录制中的输入。文件可能包含敏感内容。"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 6) };
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,130,Auto,*,Auto,Auto") };
        void Row(Control c, int row) { Grid.SetRow(c, row); grid.Children.Add(c); }
        Row(toolbar, 0); Row(hint, 1); Row(filter, 2); Row(list, 3); Row(controls, 4); Row(stage, 5); Row(seek, 6); Row(status, 7);
        Content = new Border { Padding = new Thickness(12), Child = grid };
        filter.TextChanged += async (_, _) => await Run(Reload);
        list.SelectionChanged += async (_, _) => await Run(LoadSelected);
        seek.PropertyChanged += (_, e) => {
            if (e.Property == Slider.ValueProperty && !updatingSeek && playback != null && Allowed)
            { playback.Seek((long)(seek.Value / 1000 * playback.DurationMs)); clock.Restart(); UpdatePlayback(); }
        };
        speed.SelectionChanged += (_, _) => {
            if (playback != null) { Tick(); playback.Speed = SelectedSpeed; }
        };
        timer.Tick += (_, _) => Tick();
        Opened += async (_, _) => { await Run(Reload); filter.Focus(); timer.Start(); };
        Activated += (_, _) => Dispatcher.UIThread.Post(RestoreFocus);
        Closed += (_, _) => { closed = true; loadVersion++; timer.Stop(); playback?.Pause(); engine?.Dispose(); };
        AddHandler(InputElement.KeyDownEvent, async (_, e) => {
            if (!IsActive || !Allowed) return;
            Func<Task> action = null;
            bool ctrl = e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift);
            if (e.Key == Key.Escape) { e.Handled = true; Close(); return; }
            if (ctrl) action = e.Key switch { Key.R => ToggleRecording, Key.Y => ToggleLog, Key.F => () => { filter.Focus(); filter.SelectAll(); return Task.CompletedTask; },
                Key.I => Import, Key.E => Export, _ => null };
            else if (e.Key == Key.F5) action = Reload;
            else if (list.IsKeyboardFocusWithin && e.Key == Key.Delete) action = Delete;
            else if (e.Key == Key.Enter && list.IsKeyboardFocusWithin) action = Play;
            else if (e.Key == Key.Home && e.KeyModifiers == KeyModifiers.Control) action = () => PlayFrom(true);
            else if (e.Key == Key.End && e.KeyModifiers == KeyModifiers.Control) action = () => {
                playback?.Pause(); playback?.Seek(playback.DurationMs); UpdatePlayback(); return Task.CompletedTask;
            };
            if (action != null) { e.Handled = true; await Run(action); }
        }, RoutingStrategies.Tunnel);
    }
    private void RestoreFocus()
    {
        if (!IsActive || !Allowed) return;
        var focused = FocusManager?.GetFocusedElement() as Control;
        if (focused == null || TopLevel.GetTopLevel(focused) != this || !focused.IsEffectivelyEnabled) filter.Focus();
    }
    private double SelectedSpeed => new[] { .5, 1, 2, 4, 8 }[Math.Clamp(speed.SelectedIndex, 0, 4)];
    private Button Add(Panel panel, string label, Func<Task> action)
    {
        var button = WorkspaceUi.Button(label, () => Run(action), ex => status.Text = ex.Message); panel.Children.Add(button); return button;
    }
    private async Task Run(Func<Task> action)
    {
        if (!Allowed) return;
        try { await action(); } catch (Exception ex) { if (Allowed) status.Text = ex.Message; }
    }
    private async Task ToggleRecording()
    {
        var view = activeView(); if (view == null) { status.Text = L10n.T("当前没有活动的终端会话"); return; }
        await view.ToggleRecording(Owner as Window); if (Allowed) await Reload();
    }
    private async Task ToggleLog()
    {
        var view = activeView(); if (view == null) { status.Text = L10n.T("当前没有活动的终端会话"); return; }
        await view.ToggleLog(Owner as Window); if (Allowed) await Reload();
    }
    private Task Reload()
    {
        string selected = (list.SelectedItem as Item)?.Path;
        var items = new List<Item>();
        foreach (var source in new[] { (directory, "*.gtr", false), (logs, "*.log", true) })
            if (Directory.Exists(source.Item1)) items.AddRange(Directory.GetFiles(source.Item1, source.Item2)
                .Where(p => string.IsNullOrEmpty(filter.Text) || System.IO.Path.GetFileName(p).Contains(filter.Text, StringComparison.OrdinalIgnoreCase))
                .Select(p => new Item { Path = p, Log = source.Item3 }));
        list.ItemsSource = items.OrderByDescending(p => p.Path, StringComparer.Ordinal).ToArray();
        list.SelectedItem = items.FirstOrDefault(p => p.Path == selected);
        Dispatcher.UIThread.Post(RestoreFocus);
        status.Text = items.Count == 0 ? L10n.T("没有录制或日志；可在终端工具条中显式开始。") : L10n.Tf("共 {0} 个文件", items.Count);
        return Task.CompletedTask;
    }
    private void ClearStage()
    {
        playback?.Pause(); playback = null; loaded = null; canvas?.Dispose(); canvas = null;
        engine?.Dispose(); engine = null; stage.Content = null; UpdatePlayback();
    }
    private async Task LoadSelected()
    {
        int version = ++loadVersion; var item = list.SelectedItem as Item; ClearStage();
        if (item == null) return;
        if (Active(item.Path)) { status.Text = L10n.T("文件正在记录；停止后可回放、导出或删除。"); return; }
        if (item.Log)
        {
            string text = await Task.Run(() => {
                using var file = new FileStream(item.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                if (file.Length > 1024 * 1024) file.Seek(-1024 * 1024, SeekOrigin.End);
                using var reader = new StreamReader(file); return reader.ReadToEnd();
            });
            if (!Allowed || version != loadVersion) return;
            loaded = item;
            stage.Content = new TextBox { Text = text, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, FontFamily = new FontFamily("monospace") };
            status.Text = L10n.T("文本日志预览（最多显示末尾 1 MiB；导出保留完整文件）"); return;
        }
        var recording = await Task.Run(() => SessionRecording.Load(item.Path));
        if (!Allowed || version != loadVersion) return;
        loaded = item; engine = new VtTerminalEngine(recording.Header.Columns, recording.Header.Rows, 300);
        // No SendToHost subscriber: terminal queries in untrusted recordings cannot reach a live host.
        canvas = new TerminalCanvas(engine) { AutoResizeGrid = false };
        canvas.Width = recording.Header.Columns * canvas.CellWidth; canvas.Height = recording.Header.Rows * canvas.CellHeight;
        stage.Content = new ScrollViewer { Content = canvas, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
        playback = new SessionPlayback(recording, bytes => engine.Feed(bytes), () => { canvas.ClearImages(); engine.FullReset(); }) { Speed = SelectedSpeed };
        playback.Seek(0); UpdatePlayback();
        status.Text = System.IO.Path.GetFileName(item.Path) + " · " + recording.Header.Columns + "×" + recording.Header.Rows + " · " + recording.Frames.Count
            + (recording.SkippedLines > 0 ? " · " + L10n.Tf("已跳过 {0} 个损坏帧", recording.SkippedLines) : "");
    }
    private Task Play()
    {
        if (playback == null) return Task.CompletedTask;
        if (playback.IsPlaying) playback.Pause(); else { playback.Play(); clock.Restart(); }
        UpdatePlayback(); return Task.CompletedTask;
    }
    private Task PlayFrom(bool restart)
    {
        if (playback != null) { playback.Play(restart); clock.Restart(); UpdatePlayback(); }
        return Task.CompletedTask;
    }
    private void Tick()
    {
        if (!Allowed || playback?.IsPlaying != true) return;
        try { double elapsed = clock.Elapsed.TotalMilliseconds; clock.Restart(); playback.Advance(elapsed); UpdatePlayback(); }
        catch (Exception ex) { playback.Pause(); status.Text = ex.Message; }
    }
    private void UpdatePlayback()
    {
        play.IsEnabled = speed.IsEnabled = seek.IsEnabled = playback != null;
        play.Content = L10n.T(playback?.IsPlaying == true ? "暂停" : "播放");
        progress.Text = Format(playback?.PositionMs ?? 0) + " / " + Format(playback?.DurationMs ?? 0);
        updatingSeek = true; seek.Value = playback?.DurationMs > 0 ? 1000.0 * playback.PositionMs / playback.DurationMs : 0; updatingSeek = false;
        canvas?.InvalidateVisual();
    }
    private static string Format(long ms) { var t = TimeSpan.FromMilliseconds(ms); return ((int)t.TotalHours).ToString("00") + ":" + t.Minutes.ToString("00") + ":" + t.Seconds.ToString("00"); }
    private async Task Import()
    {
        if (busy) return; busy = true;
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = L10n.T("导入录制"), AllowMultiple = false });
            if (!Allowed || files.Count == 0) return;
            string source = files[0].TryGetLocalPath() ?? throw new IOException(L10n.T("需要本地文件路径。"));
            SessionRecording.Load(source); Directory.CreateDirectory(directory);
            string destination = System.IO.Path.Combine(directory, System.IO.Path.GetFileNameWithoutExtension(source) + "_" + Guid.NewGuid().ToString("N") + ".gtr");
            string temporary = destination + ".tmp";
            try
            {
                File.Copy(source, temporary, false); SessionRecording.Load(temporary);
                if (!Allowed) return;
                File.Move(temporary, destination);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
            await Reload(); list.SelectedItem = ((IEnumerable<Item>)list.ItemsSource).FirstOrDefault(i => i.Path == destination);
        }
        finally { busy = false; }
    }
    private async Task Export()
    {
        var item = list.SelectedItem as Item;
        if (busy || item == null || Active(item.Path)) return; busy = true;
        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = L10n.T("导出录制或日志"), SuggestedFileName = System.IO.Path.GetFileName(item.Path) });
            if (!Allowed || file == null || Active(item.Path)) return;
            string destination = file.TryGetLocalPath() ?? throw new IOException(L10n.T("需要本地文件路径。"));
            if (Active(destination)) throw new IOException(L10n.T("文件正在记录；停止后可回放、导出或删除。"));
            if (System.IO.Path.GetFullPath(destination) != System.IO.Path.GetFullPath(item.Path))
            {
                string temporary = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(destination), ".gdterm-recording-export-" + Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    File.Copy(item.Path, temporary, false);
                    // Replace the directory entry; do not truncate an alias of the original evidence.
                    if (File.Exists(destination)) File.Replace(temporary, destination, null); else File.Move(temporary, destination);
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
            status.Text = L10n.T("已保存");
        }
        finally { busy = false; }
    }
    private async Task Delete()
    {
        var item = list.SelectedItem as Item;
        if (busy || item == null || Active(item.Path)) return;
        if (await Dialogs.Choose(this, L10n.T("删除录制或日志"), System.IO.Path.GetFileName(item.Path) + "\n" + L10n.T("此操作不可撤销。"), L10n.T("删除")) != 1 || !Allowed || Active(item.Path)) return;
        if (loaded?.Path == item.Path) { loadVersion++; ClearStage(); }
        File.Delete(item.Path); await Reload();
    }
}
