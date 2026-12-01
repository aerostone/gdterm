using System;
using System.Text;
using System.IO;
using Gdterm.Core.Recording;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Input.Platform;
using Gdterm.Core.Models;
using Avalonia.Threading;
using Gdterm.Core;
using Gdterm.Security;
using Gdterm.Terminal;
using Gdterm.Terminal.Rendering.Vt;
using Gdterm.ApplicationServices;

namespace Gdterm.Desktop;

internal sealed class TerminalView : TerminalCanvas, IDisposable
{
    private readonly ITerminalSession session;
    private readonly Func<string, InputSource, Task<bool>> confirm;
    private readonly Action<string> status, recordCommand;
    private readonly StringBuilder line = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly MouseWheelDeltaAccumulator wheel = new();
    private readonly TerminalProfile profile;
    private readonly TerminalImeClient ime;
    private readonly Func<bool> canInteract;
    private bool disposed, waiting, selecting, reporting;
    private int reportButton;
    private bool receivedOutput;
    public event Action FindRequested;
    public bool CanCapture => Available;
    public TerminalCapture Capture { get; } = new();
    public TerminalMacroSession Macros { get; }
    public void SetLocked(bool locked)
    {
        if (locked) { Macros.Suspend(); Capture.Stop(); line.Clear(); }
        else Macros.Resume();
    }
    private ConnectionConfig captureConfig;
    private string captureRoot;
    private bool capturePrompt;
    public void ConfigureCapture(ConnectionConfig config, string root)
    {
        captureConfig = config; captureRoot = root;
        if (profile.AutoLog)
            try { Capture.StartLog(Path.Combine(root, "logs", "terminal"), config.Host, config.Name); }
            catch (Exception ex) { status(L10n.T("终端记录已停止：") + ex.Message); }
    }
    public async Task ToggleRecording(Window owner)
    {
        if (disposed || !canInteract() || capturePrompt) return;
        if (Capture.IsRecording) { string path = Capture.RecordingPath; Capture.StopRecording(); status(L10n.T("录制已保存：") + path); return; }
        if (!Available || captureRoot == null) return;
        if (!await ConfirmCapture(owner, L10n.T("开始录制"),
            L10n.T("会话录制包含终端输入和输出，可能含密码；文件未加密并保存在本机。继续？")) || !Available) return;
        string saved = Capture.StartRecording(Path.Combine(captureRoot, "recordings"), new SessionRecordingHeader {
            Columns = Engine.Columns, Rows = Engine.Rows, Host = captureConfig?.Host ?? session.Hostname,
            ConnectionName = captureConfig?.Name, StartedUtc = DateTime.UtcNow });
        if (!Available) { Capture.StopRecording(); return; }
        status(L10n.T("开始录制：") + Path.GetFileName(saved)); owner.Activate(); Focus();
    }
    public async Task ToggleLog(Window owner)
    {
        if (disposed || !canInteract() || capturePrompt) return;
        if (Capture.IsLogging) { string path = Capture.LogPath; Capture.StopLog(); status(L10n.T("日志已保存：") + path); return; }
        if (!Available || captureRoot == null) return;
        if (!await ConfirmCapture(owner, L10n.T("开始文本日志"), L10n.T("文本日志会将终端输出以明文保存在本机，可能包含敏感内容。继续？")) || !Available) return;
        Capture.StartLog(Path.Combine(captureRoot, "logs", "terminal"), captureConfig?.Host ?? session.Hostname, captureConfig?.Name);
        if (!Available) { Capture.StopLog(); return; }
        status(L10n.T("文本日志已开启")); owner.Activate(); Focus();
    }
    private async Task<bool> ConfirmCapture(Window owner, string title, string message)
    {
        if (capturePrompt) return false;
        capturePrompt = true;
        try { return await Dialogs.Choose(owner, title, message, L10n.T("确定")) == 1; }
        finally { capturePrompt = false; }
    }
    private void CaptureDisconnected(object sender, EventArgs args) => Capture.Stop();

    public TerminalView(ITerminalSession session, Func<string, InputSource, Task<bool>> confirm,
        Action<string> status, Action<string> recordCommand, TerminalProfile profile, Func<bool> canInteract = null)
        : base(new VtTerminalEngine(80, 24, profile.ScrollbackLines), profile)
    {
        this.session = session; this.confirm = confirm; this.status = status; this.recordCommand = recordCommand;
        this.profile = profile;
        this.canInteract = canInteract ?? (() => true);
        Macros = new TerminalMacroSession(session, confirm, () => !disposed && this.canInteract(), text => Capture.Input(text));
        ime = new TerminalImeClient(this);
        AddHandler(TextInputMethodClientRequestedEvent, (_, e) => e.Client = ime);
        Engine.TerminalName = profile.TerminalType;
        Engine.SetCursorProfile(profile.CursorStyle, profile.CursorBlink);
        Focusable = true;
        Engine.SendToHost += (_, bytes) => {
            if (disposed || !this.canInteract() || !session.IsConnected) return;
            try { session.SendBytes(bytes); Capture.Input(bytes); }
            catch (Exception ex) { status(ex.Message); }
        };
        Capture.Failed += ex => Dispatcher.UIThread.Post(() => { if (!disposed) status(L10n.T("终端记录已停止：") + ex.Message); });
        session.OutputReceived += Output;
        session.Disconnected += CaptureDisconnected;
        timer.Tick += (_, _) => { if (!disposed) { ime.UpdateCursor(); InvalidateVisual(); } };
        AttachedToVisualTree += (_, _) => { if (!disposed) timer.Start(); };
        DetachedFromVisualTree += (_, _) => timer.Stop();
        GotFocus += (_, _) => { Engine.ReportFocus(true); InvalidateVisual(); };
        LostFocus += (_, _) => { Engine.ReportFocus(false); InvalidateVisual(); };
        SizeChanged += (_, _) => { ResizeGrid(); if (session.IsConnected) session.Resize(Engine.Columns, Engine.Rows); };
        KeyDown += async (_, e) => { try { await HandleKey(e); } catch (Exception ex) { status(ex.Message); } };
        TextInput += (_, e) => {
            if (!Available || string.IsNullOrEmpty(e.Text)) return;
            Preedit = "";
            foreach (var ch in e.Text) if (char.IsControl(ch)) { e.Handled = true; return; }
            line.Append(e.Text);
            HidePointer();
            Send(e.Text); e.Handled = true;
        };
        PointerPressed += async (_, e) => {
            try { await Press(e); } catch (Exception ex) { status(ex.Message); }
        };
        PointerMoved += (_, e) => {
            Cursor = new Cursor(StandardCursorType.Ibeam);
            var p = Cell(e.GetPosition(this));
            if (reporting && Available) Engine.MouseMove(p.X, p.Y, reportButton, Ctrl(e), Shift(e));
            if (selecting) { SelectionEnd = p; InvalidateVisual(); }
        };
        PointerReleased += (_, e) => {
            if (reporting && Available) { var p = Cell(e.GetPosition(this)); Engine.MouseRelease(p.X, p.Y, Ctrl(e), Shift(e)); }
            bool copy = selecting && profile.CopyOnSelect;
            reporting = selecting = false; e.Pointer.Capture(null);
            if (copy) _ = CopySafely();
        };
        PointerCaptureLost += (_, _) => { reporting = selecting = false; };
        PointerWheelChanged += (_, e) => {
            int steps = wheel.Add((int)Math.Round(e.Delta.Y * 120));
            var p = Cell(e.GetPosition(this));
            if (Available && Engine.IsMouseTrackingEnabled && !Shift(e))
                for (int i = 0; i < Math.Abs(steps); i++) Engine.MouseWheel(p.X, p.Y, steps > 0 ? 0 : 1, Ctrl(e), false);
            else { Engine.ScrollViewport(-steps * 3); SelectionStart = null; }
            InvalidateVisual(); e.Handled = true;
        };
    }

    private static bool Ctrl(PointerEventArgs e) => e.KeyModifiers.HasFlag(KeyModifiers.Control);
    private static bool Shift(PointerEventArgs e) => e.KeyModifiers.HasFlag(KeyModifiers.Shift);
    private void Output(object sender, Gdterm.Terminal.Models.TerminalOutputEventArgs e)
    {
        if (disposed) return;
        Capture.Output(e.Text);
        Engine.Feed(e.Text);
        if (!receivedOutput)
        {
            receivedOutput = true;
            Gdterm.Terminal.Diagnostics.TerminalLog.Info("TerminalView.FirstOutput", "chars=" + e.Text.Length + " grid=" + Engine.Columns + "x" + Engine.Rows);
        }
        Dispatcher.UIThread.Post(() => { if (!disposed) InvalidateVisual(); });
    }
    private bool Available => !disposed && canInteract() && !waiting && !Macros.IsReplaying && session.IsConnected && !session.IsZmodemReceiving;
    private bool Send(string text)
    {
        if (!Available) return false;
        try { session.SendInput(text); RecordSent(text); return true; }
        catch (Exception ex) { status(ex.Message); return false; }
    }
    private void RecordSent(string text)
    {
        Capture.Input(text);
        try { Macros.RecordInput(text); }
        catch (Exception ex) { status(L10n.T("宏输入记录失败：") + ex.Message); }
    }
    private async Task<bool> Inspect(string text, InputSource source)
    {
        waiting = true;
        try { return await confirm(text, source); }
        finally { waiting = false; }
    }
    private async Task HandleKey(KeyEventArgs e)
    {
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift), ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control), alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        if (ctrl && shift && e.Key == Key.B) { e.Handled = true; if (canInteract()) FindRequested?.Invoke(); return; }
        if (ctrl && shift && e.Key == Key.C) { e.Handled = true; await Copy(); return; }
        if (ctrl && shift && e.Key == Key.V) { e.Handled = true; await Paste(); return; }
        if (!Available) { e.Handled = true; return; }
        HidePointer();
        if (!string.IsNullOrEmpty(Preedit)) return;
        if (shift && e.Key is Key.PageUp or Key.PageDown) {
            Engine.ScrollViewport((e.Key == Key.PageUp ? -1 : 1) * Engine.Rows); InvalidateVisual(); e.Handled = true; return;
        }
        if (e.Key == Key.Enter) {
            e.Handled = true;
            // Match the classic VT input path: inspect tracked keyboard text, never
            // infer a command from screen output (which may contain a prompt or TUI).
            string command = line.ToString();
            line.Clear();
            if (await Inspect(command, InputSource.Keyboard) && Available)
            {
                bool sent = Send(XtermKeys.Enter);
                if (sent && !string.IsNullOrWhiteSpace(command))
                {
                    try { recordCommand(command); } catch (Exception ex) { status(ex.Message); }
                }
            }
            else Send("\x03");
            return;
        }
        if (e.Key == Key.Back && line.Length > 0) line.Length--;
        if (ctrl && e.Key >= Key.A && e.Key <= Key.Z) {
            char c = (char)('a' + (int)e.Key - (int)Key.A);
            if (c == 'c' || c == 'u') line.Clear();
            Send(Engine.ModifyOtherKeys > 0 ? XtermKeys.ModifiedKey(shift ? char.ToUpperInvariant(c) : c, true, shift, alt) : (alt ? XtermKeys.Escape : "") + XtermKeys.ControlChar(c));
            e.Handled = true; return;
        }
        if (ctrl && e.Key == Key.Space) { Send(XtermKeys.Null); e.Handled = true; return; }
        if (alt && !ctrl && e.Key >= Key.A && e.Key <= Key.Z) {
            char c = (char)((shift ? 'A' : 'a') + (int)e.Key - (int)Key.A); Send(XtermKeys.Escape + c); e.Handled = true; return;
        }
        string name = e.Key >= Key.F1 && e.Key <= Key.F24
            ? "F" + ((int)e.Key - (int)Key.F1 + 1) : e.Key.ToString();
        string sequence = XtermKeys.IsArrowKey(name) && Engine.ApplicationCursorKeys && !ctrl && !shift && !alt
            ? XtermKeys.CursorKeyApplication(name) : XtermKeys.For(name, ctrl, shift, alt);
        // Printable characters are sent exactly once through TextInput (including IME commits).
        if (sequence != null && e.Key != Key.Space) {
            if (e.Key is Key.Up or Key.Down) line.Clear();
            Send(sequence); e.Handled = true;
        }
    }
    private async Task Copy()
    {
        if (disposed || !canInteract()) return;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard != null && SelectionStart != null) await clipboard.SetTextAsync(SelectedText());
    }
    private async Task CopySafely() { try { if (canInteract()) await Copy(); } catch (Exception ex) { status(ex.Message); } }
    private async Task Paste()
    {
        if (!Available) return;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard == null) return;
        string text = await clipboard.TryGetTextAsync();
        if (string.IsNullOrEmpty(text) || !Available) return;
        text = TerminalPasteContent.Prepare(text, false, PasteNewLineMode.Preserve);
        if (!await Inspect(text, InputSource.Paste) || !Available) return;
        if (TerminalPasteContent.RequiresPreview(text)) {
            waiting = true;
            try { if (await Dialogs.Choose((Window)TopLevel.GetTopLevel(this), L10n.T("粘贴预览"), text, L10n.T("确定")) != 1) return; }
            finally { waiting = false; }
        }
        if (!Available) return;
        if (text.IndexOf('\r') >= 0 || text.IndexOf('\n') >= 0) line.Clear();
        else line.Append(text);
        Send(Engine.IsBracketedPasteEnabled ? "\x1b[200~" + text + "\x1b[201~" : text);
    }
    private async Task Press(PointerPressedEventArgs e)
    {
        if (disposed || !canInteract()) { e.Handled = true; return; }
        Focus(); var p = Cell(e.GetPosition(this)); var props = e.GetCurrentPoint(this).Properties;
        if (props.IsRightButtonPressed && profile.ShouldPasteOnRightClick(Shift(e), Available)) { await Paste(); }
        else if (props.IsRightButtonPressed ? profile.ShouldForwardRightClick(Shift(e), Engine.IsMouseTrackingEnabled, Available)
                : Available && Engine.IsMouseTrackingEnabled && !Shift(e)) {
            reportButton = props.IsRightButtonPressed ? 2 : props.IsMiddleButtonPressed ? 1 : 0;
            Engine.MousePress(p.X, p.Y, reportButton, Ctrl(e), false); reporting = true; e.Pointer.Capture(this);
        }
        else if (props.IsLeftButtonPressed) {
            SelectionStart = SelectionEnd = p; selecting = true; e.Pointer.Capture(this);
        }
        else if (props.IsRightButtonPressed) {
            var menu = new ContextMenu();
            var copy = new MenuItem { Header = L10n.T("复制"), IsEnabled = SelectionStart != null };
            copy.Click += async (_, _) => { try { await Copy(); } catch (Exception ex) { status(ex.Message); } };
            var paste = new MenuItem { Header = L10n.T("粘贴"), IsEnabled = Available };
            paste.Click += async (_, _) => { try { await Paste(); } catch (Exception ex) { status(ex.Message); } };
            menu.Items.Add(copy); menu.Items.Add(paste); menu.Open(this);
        }
        e.Handled = true; InvalidateVisual(); await Task.CompletedTask;
    }
    private void HidePointer() { if (profile.HideMousePointerWhileTyping) Cursor = new Cursor(StandardCursorType.None); }
    public override void Dispose() { disposed = true; Macros.Dispose(); timer.Stop(); session.OutputReceived -= Output; session.Disconnected -= CaptureDisconnected; Capture.Dispose(); base.Dispose(); Engine.Dispose(); }
}
