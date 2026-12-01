using System;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Input;
using Gdterm.Core;
using Gdterm.Core.Security;
using Gdterm.Tunnel;

namespace Gdterm.Desktop;

internal sealed class App : Application
{
    private static StartupOptions options;

    [STAThread]
    public static int Main(string[] args)
    {
        if (!StartupOptions.TryParse(args, out options, out string error))
        {
            Console.Error.WriteLine(error);
            return 2;
        }
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        Gdterm.Terminal.Diagnostics.TerminalLog.Initialize((source, message) =>
            Console.Error.WriteLine(source + ": " + message));
        using var clipboardBootstrap = X11ClipboardBootstrap.Open();
        return AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
    }

    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = ThemeVariant.Dark;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            L10n.Load(options.Language ?? "zh");
            string root = options.DataDirectory ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "gdterm");
            Directory.CreateDirectory(root);
            Window window;
            if (options.RenderSmoke)
                window = new TerminalShowcaseWindow();
            else
            {
                var sshWindow = new WorkspaceWindow(root);
                SshHostKeyGuard.Configure(new KnownHostsStore(Path.Combine(root, "config", "known_hosts"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh", "known_hosts")), sshWindow);
                window = sshWindow;
            }
            desktop.MainWindow = window;
        }
        base.OnFrameworkInitializationCompleted();
    }
}

internal sealed class StartupOptions
{
    public string DataDirectory { get; private set; }
    public string Language { get; private set; }
    public bool RenderSmoke { get; private set; }

    public static bool TryParse(string[] args, out StartupOptions options, out string error)
    {
        options = new StartupOptions();
        error = null;
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg == "--ui-smoke") options.RenderSmoke = true;
            else if (arg == "--data-dir" || arg == "--language")
            {
                if (++i >= args.Length || string.IsNullOrWhiteSpace(args[i]))
                {
                    error = "Missing value for " + arg;
                    return false;
                }
                if (arg == "--data-dir") options.DataDirectory = Path.GetFullPath(args[i]);
                else if (string.Equals(args[i], "zh", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(args[i], "en", StringComparison.OrdinalIgnoreCase))
                    options.Language = args[i];
                else
                {
                    error = "Language must be zh or en.";
                    return false;
                }
            }
            else
            {
                error = "Unknown argument: " + arg + "\nUsage: gdterm [--data-dir PATH] [--language zh|en] [--ui-smoke]";
                return false;
            }
        }
        return true;
    }
}

internal sealed class TerminalShowcaseWindow : Window
{
    public TerminalShowcaseWindow()
    {
        Title = "gdterm · VT rendering smoke"; Width = 800; Height = 420;
        var engine = new Gdterm.Terminal.Rendering.Vt.VtTerminalEngine(80, 24, 300);
        engine.SetCursorProfile("Block", false);
        engine.Feed("SSH cross-platform preview\r\n");
        engine.Feed("CJK cursor check: 中A😀B\r\n");
        engine.Feed("\u001b[38;2;255;90;90mtrue color 24-bit\u001b[0m\r\n");
        engine.Feed("\u001b[38;5;214m256-color palette\u001b[0m\r\n");
        // Reference marker at column 6; the next line must put its cursor directly below it.
        engine.Feed("      \u001b[48;2;17;211;103m \u001b[0m\r\n中A😀B\u001b[2 q");
        var canvas = new TerminalCanvas(engine);
        Closed += (_, _) => { Console.Error.WriteLine("RendererSmoke.Closed"); canvas.Dispose(); engine.Dispose(); };
        Content = new Border { Padding = new Thickness(12), Child = canvas };
        KeyDown += async (_, e) =>
        {
            // Ordinary scene keys avoid function-key bindings owned by the window manager.
            // These keys exist only in --ui-smoke.
            Console.Error.WriteLine("RendererSmoke.Scene: " + e.Key + " modifiers=" + e.KeyModifiers);
            switch (e.Key)
            {
                case Key.D1:
                    await System.Threading.Tasks.Task.Run(() =>
                    {
                        engine.FullReset(); engine.Feed("\u001b[?25l\u001b[6;6H");
                        FeedPixel(engine, 101, 13, 151, 243);
                        engine.Feed("\u001b[6;16H");
                        byte[] png = {137,80,78,71,13,10,26,10,0,0,0,13,73,72,68,82,0,0,0,2,0,0,0,2,8,6,0,0,0,114,182,13,36,0,0,0,17,73,68,65,84,120,156,99,120,109,124,244,63,8,51,192,24,0,102,62,11,137,120,202,13,138,0,0,0,0,73,69,78,68,174,66,96,130};
                        engine.Feed("\u001b_Ga=T,f=100,i=102,c=4,r=2;" + Convert.ToBase64String(png) + "\u001b\\");
                        engine.Feed("\u001b[6;26H");
                        engine.Feed("\u001bPq#1;2;20;80;20!24~\u001b\\");
                        engine.Feed("\u001b[6;36H"); FeedPixel(engine, 103, 240, 80, 160, alpha: 128);
                    });
                    break;
                case Key.D2:
                    engine.Feed("\u001b[" + engine.Rows + ";1H\r\n\r\n"); break;
                case Key.D3: engine.ScrollViewport(-2); break;
                case Key.D4:
                    engine.Feed("\u001b[6;6H"); FeedPixel(engine, 101, 241, 133, 19); break;
                case Key.D5: engine.Feed("\u001b_Ga=d,i=101;\u001b\\"); break;
                case Key.D6: engine.Feed("\u001b_Ga=d;\u001b\\"); break;
                case Key.D7:
                    engine.Feed("\u001b_Ga=T,f=100,i=110;AQID\u001b\\");
                    engine.Feed("\u001b[6;6H"); FeedPixel(engine, 111, 13, 151, 243); break;
                case Key.D8:
                    canvas.ClearImages();
                    for (int i = 0; i < 25; i++)
                    {
                        engine.Feed("\u001b[6;" + (i + 1) + "H");
                        if (i == 0) FeedPixel(engine, 200, 13, 151, 243, 1, 1);
                        else FeedPixel(engine, 200 + i, 235, 51, 197, 1, 1);
                    }
                    break;
                case Key.D9:
                    engine.Feed("\u001b[6;25H");
                    for (int i = 0; i < 30; i++) FeedPixel(engine, 224, 241, 133, 19, 1, 1);
                    break;
                case Key.A:
                    // Events queued before a playback reset must not resurrect stale images.
                    System.Threading.Tasks.Task.Run(() => FeedPixel(engine, 300, 13, 151, 243)).GetAwaiter().GetResult();
                    canvas.ClearImages(); engine.FullReset(); engine.Feed("\u001b[?25l"); break;
                case Key.B:
                    canvas.Dispose();
                    await System.Threading.Tasks.Task.Run(() => FeedPixel(engine, 301, 13, 151, 243)); break;
                default: return;
            }
            canvas.InvalidateVisual(); e.Handled = true;
        };
    }

    private static void FeedPixel(Gdterm.Terminal.Rendering.Vt.VtTerminalEngine engine, int id, byte red, byte green, byte blue,
        int columns = 4, int rows = 2, byte alpha = 255) =>
        engine.Feed("\u001b_Ga=T,f=32,s=1,v=1,i=" + id + ",c=" + columns + ",r=" + rows + ";" +
            Convert.ToBase64String(new byte[] { red, green, blue, alpha }) + "\u001b\\");
}
