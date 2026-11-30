using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Gdterm.Core.Models;
using Gdterm.Terminal;
using Gdterm.Terminal.Diagnostics;
using Gdterm.Terminal.Models;
using Porta.Pty;

namespace Gdterm.Platform;

/// <summary>OS process/PTY adapter. Input, VT, security and logging policies belong to shared services.</summary>
public sealed class PtyTerminalSession : ITerminalSession
{
    private readonly object sync = new();
    private readonly string shell, directory;
    private readonly string[] arguments;
    private readonly Queue<string> recent = new();
    private IPtyConnection connection;
    private Process child;
    private bool disposed, started, exited;
    private int notified;

    public PtyTerminalSession(string shell = null, string workingDirectory = null, string[] arguments = null)
    {
        this.shell = shell ?? DefaultShell;
        directory = workingDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        this.arguments = arguments ?? (OperatingSystem.IsWindows() ? new[] { "/Q", "/K" } : new[] { "-i" });
    }

    public static string DefaultShell => OperatingSystem.IsWindows()
        ? Environment.GetEnvironmentVariable("COMSPEC") ?? Path.Combine(Environment.SystemDirectory, "cmd.exe")
        : Environment.GetEnvironmentVariable("SHELL") is { Length: > 0 } value && Path.IsPathFullyQualified(value) && File.Exists(value)
            ? value : OperatingSystem.IsMacOS() ? "/bin/zsh" : "/bin/bash";
    public string ConnectionId { get; private set; }
    public string Hostname => "localhost";
    public string OsType => OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "macOS" : "Linux";
    public bool IsConnected { get { lock (sync) return !disposed && !exited && connection != null; } }
    public bool IsZmodemReceiving => false;
    public int ProcessId { get; private set; }
    public int? ExitCode { get; private set; }
    public Task Completion { get; private set; } = Task.CompletedTask;
    public event EventHandler<TerminalOutputEventArgs> OutputReceived;
    public event EventHandler Disconnected;

    public void Connect(ConnectionConfig config, CredentialPayload credential, int rows = 24, int columns = 80)
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (started) throw new InvalidOperationException("A PTY session can only be started once.");
            started = true;
        }
        IPtyConnection acquired = null;
        try
        {
            if (Path.IsPathFullyQualified(shell) && !File.Exists(shell)) throw new FileNotFoundException("Shell executable not found.", shell);
            var profile = TerminalProfile.FromMetadata(config?.Metadata);
            var environment = new Dictionary<string, string> {
                ["TERM"] = string.IsNullOrWhiteSpace(profile.TerminalType) ? "xterm-256color" : profile.TerminalType,
                ["COLORTERM"] = "truecolor", ["TERM_PROGRAM"] = "gdterm" };
            // The blocking backend supports older Linux kernels such as RHEL 8.
            bool asyncIo = !OperatingSystem.IsLinux() || Environment.OSVersion.Version >= new Version(5, 3);
            // The library starts Unix PTYs with OPOST disabled, which makes plain
            // LF output climb diagonally across the screen. Restore conventional
            // terminal output processing before exec; shell/arguments stay separate.
            string app = shell;
            string[] command = arguments;
            if (!OperatingSystem.IsWindows())
            {
                app = "/bin/sh";
                command = new[] { "-c", "stty opost onlcr || exit; exec \"$@\"", "gdterm-shell", shell }.Concat(arguments).ToArray();
            }
            acquired = PtyProvider.SpawnAsync(new PtyOptions { Name = "gdterm", App = app, CommandLine = command,
                Cwd = directory, Cols = Math.Clamp(columns, 1, 32767), Rows = Math.Clamp(rows, 1, 32767),
                Environment = environment, UseAsyncIo = asyncIo }, CancellationToken.None).GetAwaiter().GetResult();
            try { child = Process.GetProcessById(acquired.Pid); _ = child.SafeHandle; }
            catch (ArgumentException) { child = null; } // A short command may already have exited.
            lock (sync)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                connection = acquired; ConnectionId = config?.Id ?? Guid.NewGuid().ToString("N"); ProcessId = acquired.Pid;
                acquired.ProcessExited += ChildExited;
                if (acquired.WaitForExit(0)) { ExitCode = acquired.ExitCode; exited = true; }
                Completion = Task.Run(() => ReadOutput(acquired));
            }
            TerminalLog.Info("PtySession.Start", "os=" + OsType + " pid=" + ProcessId + " asyncIo=" + asyncIo);
        }
        catch
        {
            if (acquired != null) Release(acquired);
            throw;
        }
    }

    private void ChildExited(object sender, PtyExitedEventArgs e)
    {
        lock (sync) { if (ReferenceEquals(connection, sender)) { exited = true; ExitCode = e.ExitCode; } }
        // Read through EOF before notifying the UI, so the last screen is retained.
    }

    private async Task ReadOutput(IPtyConnection target)
    {
        var bytes = new byte[16384]; var chars = new char[16386]; var decoder = Encoding.UTF8.GetDecoder();
        try
        {
            while (Current(target))
            {
                int count = await target.ReaderStream.ReadAsync(bytes.AsMemory()).ConfigureAwait(false);
                if (count == 0) break;
                int length = decoder.GetChars(bytes, 0, count, chars, 0, false);
                if (length != 0) Publish(target, new string(chars, 0, length));
            }
        }
        catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException || ex is OperationCanceledException)
        {
            // Unix PTYs report EIO at slave EOF; Windows reports a broken pipe.
            if (Current(target) && !target.WaitForExit(2000)) TerminalLog.Swallowed("PtySession.Read", ex);
        }
        catch (Exception ex) { TerminalLog.Swallowed("PtySession.Read", ex); }
        finally
        {
            int tail = decoder.GetChars(Array.Empty<byte>(), 0, 0, chars, 0, true);
            if (tail != 0) Publish(target, new string(chars, 0, tail));
            bool owns;
            lock (sync)
            {
                owns = ReferenceEquals(connection, target);
                if (owns) { connection = null; exited = true; }
            }
            if (owns)
            {
                if (target.WaitForExit(2000)) ExitCode = target.ExitCode;
                Release(target);
                TerminalLog.Info("PtySession.Exit", "pid=" + ProcessId + " exitCode=" + ExitCode);
                NotifyDisconnected();
            }
        }
    }

    private bool Current(IPtyConnection target) { lock (sync) return !disposed && ReferenceEquals(connection, target); }
    private void Publish(IPtyConnection target, string text)
    {
        lock (sync)
        {
            if (disposed || !ReferenceEquals(connection, target)) return;
            recent.Enqueue(text); while (recent.Count > 500) recent.Dequeue();
        }
        try { OutputReceived?.Invoke(this, new TerminalOutputEventArgs { Text = text }); }
        catch (Exception ex) { TerminalLog.Swallowed("PtySession.Output", ex); }
    }

    public void SendInput(string text) { if (!string.IsNullOrEmpty(text)) SendBytes(Encoding.UTF8.GetBytes(text)); }
    public void SendBytes(byte[] data)
    {
        if (data == null || data.Length == 0) return;
        lock (sync)
        {
            if (!IsConnected) return;
            connection.WriterStream.Write(data, 0, data.Length); connection.WriterStream.Flush();
        }
    }
    public void Resize(int columns, int rows)
    {
        lock (sync) { if (IsConnected) connection.Resize(Math.Clamp(columns, 1, 32767), Math.Clamp(rows, 1, 32767)); }
    }
    public IList<string> GetRecentOutput(int lineCount) { lock (sync) return recent.TakeLast(Math.Max(0, lineCount)).ToArray(); }
    public string GetSelection() => "";
    public object TryGetSshClient() => null;
    public void ConnectViaTunnel(ConnectionConfig config, CredentialPayload credential, TunnelEndpoint endpoint, int rows = 24, int columns = 80)
        => throw new NotSupportedException("Local PTY sessions do not use SSH tunnels.");
    public void StartZmodemReceive(string directory) => throw new NotSupportedException("Use an SSH session for file transfer.");
    public void Disconnect() => Dispose();
    public void Dispose()
    {
        IPtyConnection old;
        lock (sync)
        {
            if (disposed) return;
            disposed = true; old = connection; connection = null; recent.Clear();
        }
        if (old != null) Release(old);
        NotifyDisconnected();
    }
    private void Release(IPtyConnection target)
    {
        target.ProcessExited -= ChildExited;
        var process = Interlocked.Exchange(ref child, null);
        try
        {
            // Porta's Unix Kill sends only SIGHUP. Shells and foreground jobs may
            // ignore it; close must terminate the process tree before closing the PTY.
            if (!target.WaitForExit(0))
            {
                if (process != null && !process.HasExited) process.Kill(entireProcessTree: true);
                else target.Kill();
            }
        }
        catch (Exception ex) { TerminalLog.Swallowed("PtySession.Kill", ex); }
        try { target.Dispose(); } catch (Exception ex) { TerminalLog.Swallowed("PtySession.Dispose", ex); }
        process?.Dispose();
    }
    private void NotifyDisconnected()
    {
        if (Interlocked.Exchange(ref notified, 1) != 0) return;
        try { Disconnected?.Invoke(this, EventArgs.Empty); } catch (Exception ex) { TerminalLog.Swallowed("PtySession.Disconnected", ex); }
    }
}
