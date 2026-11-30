using System;

namespace Gdterm.Desktop;

internal interface ISessionPane : IDisposable
{
    bool HasSession { get; }
    void SetLocked(bool locked);
    void FocusInput();
}
