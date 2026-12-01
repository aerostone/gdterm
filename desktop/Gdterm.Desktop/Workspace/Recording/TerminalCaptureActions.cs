using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using Gdterm.Core;

namespace Gdterm.Desktop;

internal static class TerminalCaptureActions
{
    public static void Add(Panel panel, Func<TerminalView> view, WorkspaceSecurity security)
    {
        bool busy = false;
        async Task Execute(bool record)
        {
            if (busy || security.IsLocked) return;
            busy = true;
            try
            {
                var target = view(); var owner = TopLevel.GetTopLevel(panel) as Window;
                if (target != null) { if (record) await target.ToggleRecording(owner); else await target.ToggleLog(owner); }
            }
            finally { busy = false; }
        }
        var recording = WorkspaceUi.Button(L10n.T("录制会话"), () => Execute(true),
            ex => _ = Dialogs.Choose(TopLevel.GetTopLevel(panel) as Window, L10n.T("错误"), ex.Message, L10n.T("确定")));
        var logging = WorkspaceUi.Button(L10n.T("文本日志"), () => Execute(false),
            ex => _ = Dialogs.Choose(TopLevel.GetTopLevel(panel) as Window, L10n.T("错误"), ex.Message, L10n.T("确定")));
        panel.Children.Add(recording); panel.Children.Add(logging);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        void Refresh()
        {
            recording.IsEnabled = logging.IsEnabled = !busy && !security.IsLocked && view()?.CanCapture == true;
            recording.Content = L10n.T(view()?.Capture.IsRecording == true ? "停止录制" : "录制会话");
            logging.Content = L10n.T(view()?.Capture.IsLogging == true ? "停止文本日志" : "文本日志");
        }
        timer.Tick += (_, _) => Refresh();
        panel.AttachedToVisualTree += (_, _) => { Refresh(); timer.Start(); };
        panel.DetachedFromVisualTree += (_, _) => timer.Stop();
    }
}
