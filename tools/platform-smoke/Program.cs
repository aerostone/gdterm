using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Gdterm.Core.Models;
using Gdterm.Platform;

string temp = Path.Combine(Path.GetTempPath(), "gdterm-pty-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(temp);
Environment.SetEnvironmentVariable("HISTFILE", Path.Combine(temp, ".history"));
try
{
    Console.WriteLine("PTY shell: " + PtyTerminalSession.DefaultShell);
    using var session = new PtyTerminalSession(workingDirectory: temp);
    var output = new StringBuilder(); var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    int exits = 0;
    session.OutputReceived += (_, e) => { lock (output) output.Append(e.Text); };
    session.Disconnected += (_, _) => { Interlocked.Increment(ref exits); exited.TrySetResult(); };
    string Text() { lock (output) return output.ToString(); }
    async Task Expect(string value)
    {
        var deadline = Stopwatch.StartNew();
        while (!Text().Contains(value, StringComparison.Ordinal))
        {
            if (deadline.Elapsed > TimeSpan.FromSeconds(15)) throw new Exception("PTY output missing " + value + "\n" + Text());
            await Task.Delay(30);
        }
    }
    session.Connect(new ConnectionConfig(), null, 29, 97);
    if (!session.IsConnected || session.ProcessId <= 0) throw new Exception("PTY did not start");
    if (OperatingSystem.IsWindows())
    {
        session.SendInput("echo platform-%COMSPEC%\r"); await Expect("cmd.exe");
        session.SendInput("echo terminal-%COLORTERM%\r"); await Expect("terminal-truecolor");
        session.Resize(121, 37);
        session.SendInput("echo final-%COLORTERM% & exit 7\r");
    }
    else
    {
        session.SendInput("test -t 0 && test -t 1 && printf 'tty-%s\\r\\n' yes; stty size\r");
        await Expect("tty-yes"); await Expect("29 97");
        session.SendInput("printf 'line-one\\nline-two\\n'\r"); await Expect("line-one\r\nline-two\r\n");
        session.Resize(121, 37); session.SendInput("stty size; printf 'color-%s\\r\\n' \"$COLORTERM\"\r");
        await Expect("37 121"); await Expect("color-truecolor");
        // Separate writes force the decoder to retain an incomplete UTF-8 sequence.
        session.SendInput("printf '\\344'; sleep .15; printf '\\270\\255'; sleep .15; printf '\\360\\237'; sleep .15; printf '\\230\\200\\r\\n'\r");
        await Expect("中😀");
        if (Text().Contains('\uFFFD')) throw new Exception("PTY decoder corrupted split UTF-8");
        // zsh continues a semicolon list after SIGINT while bash aborts it.
        // Assert that the foreground command was interrupted, independently of
        // shell list semantics; the success marker requires sleep to finish.
        session.SendInput("printf ready > interrupt-ready; sleep 20 && printf bad > blocked\r");
        var interruptReady = Stopwatch.StartNew();
        while (!File.Exists(Path.Combine(temp, "interrupt-ready")))
        { if (interruptReady.Elapsed > TimeSpan.FromSeconds(10)) throw new Exception("Interrupt fixture did not start\n" + Text()); await Task.Delay(20); }
        await Task.Delay(150); session.SendBytes(new byte[] { 3 });
        session.SendInput("printf 'resumed-%s\\r\\n' yes\r"); await Expect("resumed-yes");
        if (File.Exists(Path.Combine(temp, "blocked"))) throw new Exception("Ctrl+C failed to interrupt the foreground command");
        session.SendInput("printf 'final-%s\\r\\n' truecolor; exit 7\r");
    }
    await exited.Task.WaitAsync(TimeSpan.FromSeconds(15));
    await session.Completion.WaitAsync(TimeSpan.FromSeconds(5));
    if (!Text().Contains("final-truecolor") || session.ExitCode != 7 || session.IsConnected || exits != 1)
        throw new Exception("PTY lost trailing output or exit status: " + session.ExitCode + "\n" + Text());
    session.Dispose();
    if (exits != 1) throw new Exception("PTY notified disconnection more than once");

    using var blocked = new PtyTerminalSession(workingDirectory: temp);
    blocked.Connect(null, null);
    int pid = blocked.ProcessId;
    blocked.SendInput(OperatingSystem.IsWindows() ? "echo ready > closing-ready & ping -t 127.0.0.1\r" : "trap '' HUP; printf ready > closing-ready; while :; do sleep 30; done\r");
    var ready = Stopwatch.StartNew();
    while (!File.Exists(Path.Combine(temp, "closing-ready")))
    { if (ready.Elapsed > TimeSpan.FromSeconds(10)) throw new Exception("Close fixture did not start its foreground command"); await Task.Delay(20); }
    var closing = Task.Run(blocked.Dispose);
    await closing.WaitAsync(TimeSpan.FromSeconds(5));
    await blocked.Completion.WaitAsync(TimeSpan.FromSeconds(5));
    bool alive;
    try { using var process = Process.GetProcessById(pid); alive = !process.HasExited; } catch (ArgumentException) { alive = false; }
    if (alive) throw new Exception("Disposing a PTY left its shell running");

    using var invalid = new PtyTerminalSession(Path.Combine(temp, "missing-shell"));
    bool rejected = false;
    try { invalid.Connect(null, null); } catch { rejected = true; }
    if (!rejected || invalid.IsConnected) throw new Exception("Invalid executable reported a connected PTY");
    Console.WriteLine("PASS real PTY: tty, initial/resize dimensions, control bytes, UTF-8, trailing output, exit status, close and spawn failure (" + session.OsType + ")");
}
finally
{
    // Windows terminates job descendants asynchronously. Require the working
    // directory to become removable within a fixed deadline, including failure
    // paths, rather than reporting success while a child still owns it.
    var cleanup = Stopwatch.StartNew();
    while (true)
    {
        try { Directory.Delete(temp, true); break; }
        catch (IOException) when (OperatingSystem.IsWindows() && cleanup.Elapsed < TimeSpan.FromSeconds(5)) { await Task.Delay(50); }
    }
}
