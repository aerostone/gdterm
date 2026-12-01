using System;

namespace Gdterm.Desktop;

internal interface ISessionPane : IDisposable
{
    TerminalView CaptureTerminal { get; }
    bool HasSession { get; }
    void SetLocked(bool locked);
    void FocusInput();
}
