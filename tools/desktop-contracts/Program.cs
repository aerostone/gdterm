using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Gdterm.Desktop;

internal static class Program
{
    // Test host only: cause a real lock while an OS-native modal picker owns
    // keyboard focus. The product has no automation flags or shortened timers.
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length < 2) return 2;
        var bridge = args[0]; Directory.CreateDirectory(bridge);
        using var stop = new CancellationTokenSource();
        var observer = Task.Run(async () => {
            while (!stop.IsCancellationRequested)
            {
                if (File.Exists(Path.Combine(bridge, "lock")))
                {
                    File.Delete(Path.Combine(bridge, "lock"));
                    await Dispatcher.UIThread.InvokeAsync(() => {
                        var window = (Application.Current.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow as WorkspaceWindow;
                        if (window == null) throw new InvalidOperationException("No real workspace window");
                        var field = typeof(WorkspaceWindow).GetField("security", BindingFlags.Instance | BindingFlags.NonPublic);
                        var security = (WorkspaceSecurity)field.GetValue(window);
                        if (security.IsLocked) throw new InvalidOperationException("Workspace was already locked before the scenario");
                        security.Lock();
                        File.WriteAllText(Path.Combine(bridge, "locked"), "locked");
                    });
                }
                await Task.Delay(50, stop.Token);
            }
        });
        try { return App.Main(args.Skip(1).ToArray()); }
        finally
        {
            stop.Cancel();
            try { observer.GetAwaiter().GetResult(); } catch (OperationCanceledException) { }
        }
    }
}
