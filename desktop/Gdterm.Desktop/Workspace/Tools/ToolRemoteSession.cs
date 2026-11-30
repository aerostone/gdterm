using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using Gdterm.Tools;
using Gdterm.Tools.Models;

namespace Gdterm.Desktop;

/// <summary>Host authorization around the existing SSH.NET tool adapter.</summary>
internal sealed class ToolRemoteSession : ISshRemoteSession
{
    private readonly ISshRemoteSession inner;
    private readonly Func<bool> allowed;
    private readonly Func<string, Task<bool>> confirm;
    private readonly CancellationToken cancellation;
    public ToolRemoteSession(ISshRemoteSession inner, Func<bool> allowed, Func<string, Task<bool>> confirm, CancellationToken cancellation)
    { this.inner = inner; this.allowed = allowed; this.confirm = confirm; this.cancellation = cancellation; }
    public bool IsConnected => !cancellation.IsCancellationRequested && allowed() && inner.IsConnected;
    public RemoteCommandResult RunCommand(string command) => RunCommand(command, 60);
    public RemoteCommandResult RunCommand(string command, int timeoutSeconds)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!IsConnected || !Dispatcher.UIThread.InvokeAsync(() => confirm(command)).GetAwaiter().GetResult() || !IsConnected)
            throw new OperationCanceledException();
        return inner.RunCommand(command, timeoutSeconds > 0 ? timeoutSeconds : 60);
    }
    public IRemoteFileTransfer CreateFileTransfer()
    {
        cancellation.ThrowIfCancellationRequested();
        if (!IsConnected) throw new OperationCanceledException();
        return inner.CreateFileTransfer();
    }
}
