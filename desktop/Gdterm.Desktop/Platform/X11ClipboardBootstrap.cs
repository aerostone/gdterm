using System;
using System.Runtime.InteropServices;

namespace Gdterm.Desktop;

// Avalonia 11.3.10 caches only existing X11 atoms. A fresh X server may not
// have CLIPBOARD yet, leaving its cached selection id at zero for the process.
// Intern the standard clipboard atoms before Avalonia opens its display. Keep
// this connection alive so an otherwise idle server cannot reset the atoms.
internal sealed class X11ClipboardBootstrap : IDisposable
{
    private IntPtr display;
    private X11ClipboardBootstrap(IntPtr display) => this.display = display;

    public static X11ClipboardBootstrap Open()
    {
        if (!OperatingSystem.IsLinux() || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))) return null;
        IntPtr connection = IntPtr.Zero;
        try
        {
            connection = XOpenDisplay(IntPtr.Zero);
            if (connection == IntPtr.Zero) return null;
            foreach (string atom in new[] { "CLIPBOARD", "CLIPBOARD_MANAGER", "SAVE_TARGETS", "TARGETS", "MULTIPLE", "ATOM_PAIR", "INCR", "UTF8_STRING", "UTF16_STRING", "OEMTEXT", "UNICODETEXT" })
                XInternAtom(connection, atom, false);
            return new X11ClipboardBootstrap(connection);
        }
        catch (DllNotFoundException) { if (connection != IntPtr.Zero) XCloseDisplay(connection); return null; }
        catch (EntryPointNotFoundException) { if (connection != IntPtr.Zero) XCloseDisplay(connection); return null; }
    }

    public void Dispose()
    {
        if (display == IntPtr.Zero) return;
        XCloseDisplay(display); display = IntPtr.Zero;
    }

    [DllImport("libX11.so.6")] private static extern IntPtr XOpenDisplay(IntPtr displayName);
    [DllImport("libX11.so.6")] private static extern IntPtr XInternAtom(IntPtr display, string name, [MarshalAs(UnmanagedType.Bool)] bool onlyIfExists);
    [DllImport("libX11.so.6")] private static extern int XCloseDisplay(IntPtr display);
}
