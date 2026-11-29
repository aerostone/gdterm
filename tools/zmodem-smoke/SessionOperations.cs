using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Gdterm.Terminal;
using Gdterm.Terminal.Transfer;

internal static class SessionOperations
{
    private static string Quote(string s) { return "'" + s.Replace("'", "'\"'\"'") + "'"; }
    private static string HashText(string value)
    { using (var sha = SHA256.Create()) return string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(value)).Select(b => b.ToString("x2"))); }
    private static void Check(bool ok, string name) { if (!ok) throw new Exception(name); Console.WriteLine("PASS session " + name); }
    private static SessionTransferResult Run(TerminalSession session, SessionTransferRequest request, Action<SessionFileTransfer> configure = null, Func<SessionTransferContext, bool> confirm = null)
    {
        var transfer = session.PrepareFileTransfer();
        try
        {
            configure?.Invoke(transfer);
            session.SendInput(transfer.LaunchCommand(request.UseSudo));
            var task = transfer.RunAsync(request, context =>
            { Console.WriteLine("remote context: " + context); return confirm == null || confirm(context); });
            if (!task.Wait(TimeSpan.FromSeconds(120))) throw new TimeoutException("session file operation");
            return task.GetAwaiter().GetResult();
        }
        finally { session.FinishFileTransfer(transfer); Thread.Sleep(150); }
    }
    private static void Shell(TerminalSession session, string command)
    {
        string marker = "_GDT_READY_" + Guid.NewGuid().ToString("N"); var text = new StringBuilder(); var done = new ManualResetEventSlim();
        EventHandler<Gdterm.Terminal.Models.TerminalOutputEventArgs> handler = (s, e) =>
        { lock (text) { text.Append(e.Text); if (text.ToString().Contains(marker)) done.Set(); } };
        session.OutputReceived += handler;
        try
        {
            session.SendInput(command + "; printf '%s%s\\n' " + Quote(marker.Substring(0, 11)) + " " + Quote(marker.Substring(11)) + "\r");
            if (!done.Wait(15000)) { lock (text) throw new Exception("shell did not recover: " + text); }
        }
        finally { session.OutputReceived -= handler; done.Dispose(); }
    }
    private static void Enter(TerminalSession session, string prefix)
    {
        string marker = "__GDT_ENTER_" + Guid.NewGuid().ToString("N");
        var seen = new StringBuilder(); var done = new ManualResetEventSlim();
        EventHandler<Gdterm.Terminal.Models.TerminalOutputEventArgs> handler = (s, e) =>
        { lock (seen) { seen.Append(e.Text); if (seen.ToString().Contains(marker)) done.Set(); } };
        session.OutputReceived += handler;
        try
        {
            session.SendInput(prefix + " /bin/sh -c " + Quote("printf '%s%s\\n' __GDT_ENTER_ " + marker.Substring(12) + "; exec /bin/sh") + "\r");
            if (!done.Wait(15000)) { lock (seen) throw new Exception("multiplexer did not start: " + seen); }
        }
        finally { session.OutputReceived -= handler; done.Dispose(); }
    }
    internal static void Verify(TerminalSession session, string root)
    {
        string local = Path.Combine(root, "session-local"), remote = Path.Combine(root, "session-remote"), down = Path.Combine(root, "session-down");
        Directory.CreateDirectory(local); Directory.CreateDirectory(remote); Directory.CreateDirectory(down);
        var bytes = new byte[5 * 1024 * 1024 + 17]; new Random(29).NextBytes(bytes);
        string file = Path.Combine(local, "binary.bin"); File.WriteAllBytes(file, bytes);
        File.WriteAllText(Path.Combine(local, "中文 ' $(literal).txt"), "literal names\n");
        File.WriteAllBytes(Path.Combine(local, "empty"), new byte[0]); Directory.CreateDirectory(Path.Combine(local, "empty-dir"));
        Shell(session, "export PATH=/usr/local/bin:/usr/bin:/bin:" + Quote(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "/.local/bin") + "; cd " + Quote(root));
        string ttyBefore = Path.Combine(root, "session-tty-before"), ttyAfter = Path.Combine(root, "session-tty-after");
        Shell(session, "/bin/stty -g > " + Quote(ttyBefore));
        var request = new SessionTransferRequest { Operation = SessionTransferOperation.Upload, LocalPaths = new[] { local }, RemotePath = remote };
        string declinedPath = Path.Combine(root, "declined-upload"); bool declined = false;
        try { Run(session, new SessionTransferRequest { Operation = SessionTransferOperation.Upload, LocalPaths = new[] { file }, RemotePath = declinedPath }, confirm: _ => false); }
        catch (AggregateException ex) when (ex.GetBaseException() is OperationCanceledException) { declined = true; }
        Check(declined && !Directory.Exists(declinedPath), "declining actual remote destination confirmation performs no operation");
        var upload = Run(session, request);
        Check(upload.SavedPaths.Count == 3 && Directory.Exists(Path.Combine(remote, "session-local/empty-dir")), "directory upload including empty directories");
        Check(SHA256.HashData(File.ReadAllBytes(Path.Combine(remote, "session-local/binary.bin"))).SequenceEqual(SHA256.HashData(bytes)), "upload SHA-256");
        string linkArea = Path.Combine(remote, "link-area"); Directory.CreateDirectory(linkArea);
        File.CreateSymbolicLink(Path.Combine(linkArea, "linked-file"), Path.Combine(remote, "session-local/binary.bin"));
        bool rejectedLink = false;
        try { Run(session, new SessionTransferRequest { Operation = SessionTransferOperation.Download, RemotePath = linkArea, LocalDirectory = Path.Combine(down, "link") }); }
        catch (AggregateException ex) when (ex.GetBaseException() is IOException) { rejectedLink = true; }
        Check(rejectedLink, "remote directory download rejects symbolic links"); Directory.Delete(linkArea, true);
        var download = Run(session, new SessionTransferRequest { Operation = SessionTransferOperation.Download, RemotePath = Path.Combine(remote, "session-local"), LocalDirectory = down });
        Check(download.SavedPaths.Count == 3 && File.ReadAllBytes(Path.Combine(down, "session-local/binary.bin")).SequenceEqual(bytes), "directory download SHA-256");
        string changingRemote = Path.Combine(remote, "changing.bin"), changingLocal = Path.Combine(down, "changing");
        var original = new byte[2 * 1024 * 1024]; new Random(71).NextBytes(original); File.WriteAllBytes(changingRemote, original);
        Directory.CreateDirectory(changingLocal); var mutated = new byte[original.Length]; new Random(72).NextBytes(mutated);
        bool changedSource = false, rejectedChanged = false;
        try
        {
            Run(session, new SessionTransferRequest { Operation = SessionTransferOperation.Download, RemotePath = changingRemote, LocalDirectory = changingLocal },
                transfer => transfer.Progress += (s, e) => { if (e.Bytes > 0 && !changedSource) { changedSource = true; File.WriteAllBytes(changingRemote, mutated); } });
        }
        catch (AggregateException ex) when (ex.GetBaseException() is IOException) { rejectedChanged = true; }
        Check(changedSource && rejectedChanged && !File.Exists(Path.Combine(changingLocal, "changing.bin")), "source mutation cannot be published as an intact download");
        download = Run(session, new SessionTransferRequest { Operation = SessionTransferOperation.Download, RemotePath = changingRemote, LocalDirectory = changingLocal });
        Check(File.ReadAllBytes(download.SavedPaths.Single()).SequenceEqual(mutated), "changed source retries from a verified prefix");
        string sparseSize = ((long)uint.MaxValue + 37).ToString(System.Globalization.CultureInfo.InvariantCulture);
        string sparseSource = Path.Combine(local, "sparse-64.bin"), sparseRemote = Path.Combine(remote, "sparse-64");
        long sparseLength = (long)uint.MaxValue + 37;
        using (var sparse = new FileStream(sparseSource, FileMode.Create, FileAccess.ReadWrite)) sparse.SetLength(sparseLength);
        Directory.CreateDirectory(sparseRemote);
        string sparseTarget = Path.Combine(sparseRemote, Path.GetFileName(sparseSource));
        string sparsePart = Path.Combine(sparseRemote, ".gdterm-" + HashText(sparseTarget).Substring(0, 32) + ".part");
        Shell(session, "truncate -s " + sparseSize + " " + Quote(sparsePart));
        upload = Run(session, new SessionTransferRequest { Operation = SessionTransferOperation.Upload, LocalPaths = new[] { sparseSource }, RemotePath = sparseRemote });
        Check(upload.ResumedBytes == sparseLength && new FileInfo(sparseTarget).Length == sparseLength,
            "64-bit resume offset beyond 4 GiB is preserved and verified");
        File.Delete(sparseSource); File.Delete(sparseTarget); Directory.Delete(sparseRemote);
        Run(session, request); Check(Directory.GetFiles(Path.Combine(remote, "session-local")).Length == 3, "same content skips duplicate safely");
        var capture = Run(session, new SessionTransferRequest { Operation = SessionTransferOperation.Command, Command = "i=0; while [ $i -lt 2000 ]; do echo complete-output-$i; i=$((i+1)); done; echo stderr-line >&2; exit 7", LocalDirectory = down });
        Check(capture.CommandExitCode == 7 && File.ReadAllText(capture.SavedPaths[0]).Contains("complete-output-1999") && File.ReadAllText(capture.SavedPaths[0]).Contains("stderr-line"), "complete command output, stderr and nonzero exit");
        string resumed = Path.Combine(remote, "resume"); Directory.CreateDirectory(resumed); request.LocalPaths = new[] { file }; request.RemotePath = resumed;
        bool paused = false;
        try { Run(session, request, transfer => transfer.Progress += (s, e) => { if (e.Bytes > 0) transfer.Cancel(true); }); }
        catch (Exception ex) when (ex is OperationCanceledException || ex is AggregateException) { paused = true; }
        Check(paused && Directory.GetFiles(resumed, "*.part").Length == 1 && !File.Exists(Path.Combine(resumed, "binary.bin")), "pause keeps only partial");
        upload = Run(session, request);
        Check(upload.ResumedBytes > 0 && File.ReadAllBytes(Path.Combine(resumed, "binary.bin")).SequenceEqual(bytes), "upload resumes verified prefix");
        string damaged = Path.Combine(remote, "damaged"); Directory.CreateDirectory(damaged); request.RemotePath = damaged;
        try { Run(session, request, transfer => transfer.Progress += (s, e) => transfer.Cancel(true)); }
        catch (AggregateException ex) when (ex.GetBaseException() is OperationCanceledException) { }
        using (var f = File.OpenWrite(Directory.GetFiles(damaged, "*.part").Single())) f.WriteByte((byte)(bytes[0] ^ 255));
        upload = Run(session, request);
        Check(upload.ResumedBytes == 0 && File.ReadAllBytes(upload.SavedPaths.Single()).SequenceEqual(bytes), "damaged prefix restarts without publishing corrupt bytes");
        var get = new SessionTransferRequest { Operation = SessionTransferOperation.Download, RemotePath = file, LocalDirectory = down };
        try { Run(session, get, transfer => transfer.Progress += (s, e) => { if (e.Bytes > 0) transfer.Cancel(true); }); } catch (AggregateException) { } catch (OperationCanceledException) { }
        download = Run(session, get);
        Check(download.ResumedBytes > 0 && File.ReadAllBytes(Path.Combine(down, "binary.bin")).SequenceEqual(bytes), "download resumes verified prefix");
        Console.WriteLine("PASS session current manual C host and working directory: " + upload.Context);
        Shell(session, "true");
        string cancelDir = Path.Combine(remote, "cancel"); Directory.CreateDirectory(cancelDir);
        request.RemotePath = cancelDir;
        try { Run(session, request, transfer => transfer.Progress += (s, e) => transfer.Cancel(false)); } catch (AggregateException) { } catch (OperationCanceledException) { }
        Check(Directory.GetFiles(cancelDir, "*.part").Length == 0 && !File.Exists(Path.Combine(cancelDir, "binary.bin")), "cancel removes incomplete destination");
        string rz = Environment.GetEnvironmentVariable("GDT_RZ");
        if (string.IsNullOrEmpty(rz)) rz = Path.Combine(Path.GetDirectoryName(Environment.GetEnvironmentVariable("GDT_SZ") ?? "/usr/bin/sz"), "rz");
        string rzDir = Path.Combine(remote, "rz"); Directory.CreateDirectory(rzDir);
        string rzUnicode = Path.Combine(local, "rz 中文 空格.txt"); File.WriteAllText(rzUnicode, "ZMODEM UTF-8 upload\n");
        int requests = 0;
        EventHandler receive = (s, e) => { Interlocked.Increment(ref requests); session.StartZmodemSend(new[] { file, Path.Combine(local, "empty"), rzUnicode }); };
        session.ZmodemSendRequested += receive;
        try
        {
            Shell(session, "cd " + Quote(rzDir) + "; " + Quote(rz) + " -b; cd " + Quote(root));
            Check(requests == 1 && File.ReadAllBytes(Path.Combine(rzDir, "binary.bin")).SequenceEqual(bytes)
                && new FileInfo(Path.Combine(rzDir, "empty")).Length == 0
                && File.ReadAllText(Path.Combine(rzDir, Path.GetFileName(rzUnicode))) == "ZMODEM UTF-8 upload\n",
                "real rz upload: binary, empty file and UTF-8 filename/content");
        }
        finally { session.ZmodemSendRequested -= receive; }
        string tmux = Environment.GetEnvironmentVariable("GDT_TMUX") ?? "tmux";
        Enter(session, Quote(tmux) + " -L gdterm-" + Path.GetFileName(root) + " -f /dev/null new-session -s gdterm");
        string tmuxBefore = Path.Combine(root, "tmux-before"), tmuxAfter = Path.Combine(root, "tmux-after");
        Shell(session, "tmux show -wqv allow-passthrough > " + Quote(tmuxBefore) + " 2>/dev/null");
        capture = Run(session, new SessionTransferRequest { Operation = SessionTransferOperation.Command, Command = "printf tmux-output", LocalDirectory = down });
        Check(capture.Context.Multiplexer == "tmux" && File.ReadAllText(capture.SavedPaths[0]) == "tmux-output", "real tmux output passthrough");
        get.LocalDirectory = Path.Combine(down, "tmux"); Directory.CreateDirectory(get.LocalDirectory);
        download = Run(session, get);
        Check(File.ReadAllBytes(download.SavedPaths[0]).SequenceEqual(bytes), "tmux binary download SHA-256");
        request.RemotePath = Path.Combine(remote, "tmux"); Directory.CreateDirectory(request.RemotePath);
        Run(session, request);
        Check(File.ReadAllBytes(Path.Combine(request.RemotePath, "binary.bin")).SequenceEqual(bytes), "tmux binary upload SHA-256");
        Shell(session, "tmux show -wqv allow-passthrough > " + Quote(tmuxAfter) + " 2>/dev/null");
        Check(File.ReadAllText(tmuxBefore) == File.ReadAllText(tmuxAfter), "tmux passthrough option restored after transfer");
        session.SendInput("exit\r"); Thread.Sleep(400); Shell(session, "true");
        string screen = Environment.GetEnvironmentVariable("GDT_SCREEN");
        if (!string.IsNullOrEmpty(screen))
        {
            string socketDir = Path.Combine(root, "screen-sockets"); Directory.CreateDirectory(socketDir);
            Shell(session, "chmod 700 " + Quote(socketDir) + "; export SCREENDIR=" + Quote(socketDir));
            Enter(session, Quote(screen) + " -c /dev/null -S gdterm");
            capture = Run(session, new SessionTransferRequest { Operation = SessionTransferOperation.Command, Command = "printf screen-output", LocalDirectory = down });
            Check(capture.Context.Multiplexer == "screen" && File.ReadAllText(capture.SavedPaths[0]) == "screen-output", "real screen output passthrough");
            get.LocalDirectory = Path.Combine(down, "screen"); Directory.CreateDirectory(get.LocalDirectory);
            download = Run(session, get);
            Check(File.ReadAllBytes(download.SavedPaths[0]).SequenceEqual(bytes), "screen binary download SHA-256");
            request.RemotePath = Path.Combine(remote, "screen"); Directory.CreateDirectory(request.RemotePath);
            Run(session, request);
            Check(File.ReadAllBytes(Path.Combine(request.RemotePath, "binary.bin")).SequenceEqual(bytes), "screen binary upload SHA-256");
            session.SendInput("exit\r"); Thread.Sleep(400); Shell(session, "true");
        }
        string privileged = Path.Combine(root, "root-only");
        Shell(session, "sudo -n mkdir " + Quote(privileged) + " && sudo -n chmod 700 " + Quote(privileged));
        try
        {
            request.RemotePath = privileged; request.UseSudo = true;
            upload = Run(session, request);
            Check(upload.Context.User == Environment.UserName, "sudo upload leaves transfer helper unprivileged");
            get.RemotePath = Path.Combine(privileged, "binary.bin"); get.UseSudo = false;
            bool denied = false;
            try { Run(session, get); } catch (AggregateException ex) { denied = ex.GetBaseException() is IOException; }
            Check(denied, "ordinary read of root-only file denied");
            get.UseSudo = true; get.LocalDirectory = Path.Combine(down, "privileged");
            download = Run(session, get);
            Check(download.Context.User == Environment.UserName && File.ReadAllBytes(download.SavedPaths[0]).SequenceEqual(bytes), "sudo file read only, downloaded SHA-256 identical");
            string sudoTree = Path.Combine(privileged, "nested");
            Shell(session, "sudo -n mkdir -p " + Quote(Path.Combine(sudoTree, "empty-dir")));
            File.WriteAllText(Path.Combine(local, "sudo-tree-file.txt"), "sudo recursive tree\n");
            Shell(session, "sudo -n cp -- " + Quote(Path.Combine(local, "sudo-tree-file.txt")) + " " + Quote(Path.Combine(sudoTree, "file.txt")));
            get.RemotePath = sudoTree; get.LocalDirectory = Path.Combine(down, "sudo-tree");
            download = Run(session, get);
            Check(File.ReadAllText(Path.Combine(get.LocalDirectory, "nested/file.txt")) == "sudo recursive tree\n"
                && Directory.Exists(Path.Combine(get.LocalDirectory, "nested/empty-dir")), "sudo directory download including empty directories");
        }
        finally { Shell(session, "sudo -n rm -rf -- " + Quote(privileged)); }
        for (int i = 0; i < 3; i++) CancelCommand(session, root);
        CancelCommand(session, root, true);
        Shell(session, "/bin/stty -g > " + Quote(ttyAfter));
        Check(File.ReadAllText(ttyBefore) == File.ReadAllText(ttyAfter), "session transfers and cancelled commands restore terminal attributes");
        Shell(session, "export PATH=" + Quote(Path.Combine(root, "no-sender")));
        bool missingTool = false;
        try { Run(session, new SessionTransferRequest { Operation = SessionTransferOperation.Download, RemotePath = file, LocalDirectory = down }); }
        catch (AggregateException ex) when (ex.GetBaseException() is IOException) { missingTool = true; }
        Check(missingTool, "missing Python returns explicit failure without hanging shell");
        Shell(session, "export PATH=/usr/local/bin:/usr/bin:/bin");
    }

    private static void CancelCommand(TerminalSession session, string root, bool closedOutput = false)
    {
        string pidfile = Path.Combine(root, "capture-child.pid"), cancelled = Path.Combine(root, "capture-cancelled");
        bool stopped = false; System.Threading.Tasks.Task canceller = null;
        try
        {
            Run(session, new SessionTransferRequest { Operation = SessionTransferOperation.Command,
                Command = "echo $$ > " + Quote(pidfile) + (closedOutput ? "; echo ready; exec >/dev/null 2>&1; exec sleep 60" : "; echo ready; exec sleep 60"), LocalDirectory = cancelled },
                transfer => transfer.Progress += (s, e) =>
                {
                    if (!closedOutput) transfer.Cancel(false);
                    else if (canceller == null) canceller = System.Threading.Tasks.Task.Run(() => { Thread.Sleep(500); transfer.Cancel(false); });
                });
        }
        catch (AggregateException ex) when (ex.GetBaseException() is OperationCanceledException) { stopped = true; }
        finally { canceller?.GetAwaiter().GetResult(); }
        Check(stopped, "command cancellation reported");
        Check(Directory.GetFiles(cancelled).Length == 0, "cancelled output not published");
        string pid = File.ReadAllText(pidfile).Trim();
        if (Directory.Exists("/proc/" + pid)) Console.WriteLine(File.ReadAllText("/proc/" + pid + "/status"));
        Check(int.TryParse(pid, out _) && !Directory.Exists("/proc/" + pid), "cancelled command process reaped: " + pid);
        if (closedOutput) Check(stopped, "command that closes stdout can still be cancelled and reaped");
        Shell(session, "true");
    }

    internal static void DisconnectResume(Func<TerminalSession> reconnect, string root)
    {
        string source = Path.Combine(root, "session-local/binary.bin"), dir = Path.Combine(root, "reconnected");
        Directory.CreateDirectory(dir);
        var get = new SessionTransferRequest { Operation = SessionTransferOperation.Download, RemotePath = source, LocalDirectory = dir };
        using (var first = reconnect())
        {
            try { Run(first, get, transfer => transfer.Progress += (s, e) => first.UnderlyingClient.Disconnect()); }
            catch (AggregateException) { }
            Check(!first.IsConnected && Directory.GetFiles(dir, "*.part").Length == 1 && !File.Exists(Path.Combine(dir, "binary.bin")), "actual SSH disconnect retains only uncommitted partial");
        }
        using (var second = reconnect())
        {
            var result = Run(second, get);
            Check(result.ResumedBytes > 0 && File.ReadAllBytes(result.SavedPaths.Single()).SequenceEqual(File.ReadAllBytes(source)), "new connection and two new interactive jumps resume interrupted file");
        }
    }
}
