using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Gdterm.Core.Models;
using Gdterm.Core.Security;
using Gdterm.Terminal;
using Gdterm.Terminal.Transfer;
using Gdterm.Tunnel;

internal static class SshRoundtrip
{
    private static string Quote(string s) { return "'" + s.Replace("'", "'\"'\"'") + "'"; }
    private static void Wait(Func<bool> ready, string label, int seconds = 30)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!ready()) { if (DateTime.UtcNow >= deadline) throw new Exception("Timeout: " + label); Thread.Sleep(20); }
        Console.WriteLine("PASS " + label);
    }
    internal static int Run(string[] args)
    {
        // ssh <sz> <fixture> <portA> <portB> <portC>
        string sz = args[1], root = args[2], key = Path.Combine(root, "client_key");
        int port = int.Parse(args[3]);
        string source = Path.Combine(root, "source"), target = Path.Combine(root, "target");
        Directory.CreateDirectory(source); Directory.CreateDirectory(target);
        var binary = new byte[5 * 1024 * 1024 + 321]; new Random(1129).NextBytes(binary);
        File.WriteAllBytes(Path.Combine(source, "binary.bin"), binary);
        File.WriteAllText(Path.Combine(source, "中文 文本.txt"), new string('文', 20000));
        File.WriteAllBytes(Path.Combine(source, "empty.txt"), new byte[0]);
        var store = new KnownHostsStore(Path.Combine(root, "gdterm_known_hosts"));
        string[] host = File.ReadAllText(Path.Combine(root, "host_key.pub")).Split(' ');
        store.Save("127.0.0.1", port, host[0], host[1]);
        SshHostKeyGuard.Configure(store, null);
        using (var session = new TerminalSession())
        {
            var output = new StringBuilder(); var sync = new object(); int prompts = 0, blockedInputs = 0; bool cancelNext = false;
            session.OutputReceived += (s, e) => { lock (sync) output.Append(e.Text); };
            session.ZmodemReceiveRequested += (s, e) =>
            {
                Interlocked.Increment(ref prompts);
                try { session.SendInput("must-not-reach-remote"); }
                catch (InvalidOperationException) { Interlocked.Increment(ref blockedInputs); }
                session.SendBytes(new byte[] { 3 }); // must not cancel sz while choosing a directory
                // Delayed confirmation models the user choosing a directory; protocol must stay hidden.
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    Thread.Sleep(200);
                    if (cancelNext) { cancelNext = false; session.CancelZmodemReceive(); }
                    else session.StartZmodemReceive(target);
                });
            };
            Func<string, bool> seen = text => { lock (sync) return output.ToString().Contains(text); };
            session.Connect(new ConnectionConfig { Id = "zmodem-multihop", Host = "127.0.0.1", Port = port },
                new CredentialPayload { Username = Environment.UserName, SshPrivateKey = File.ReadAllBytes(key) });
            string options = "ssh -tt -e none -o BatchMode=yes -o IdentitiesOnly=yes -o StrictHostKeyChecking=yes -o GlobalKnownHostsFile=/dev/null -o UserKnownHostsFile="
                + Quote(Path.Combine(root, "openssh_known_hosts")) + " -i " + Quote(key) + " -p ";
            foreach (var hop in new[] { new[] { args[4], "B" }, new[] { args[5], "C" } })
            {
                string command = "printf '\\n%s%s\\n' __HOP_ " + hop[1] + "__; exec bash --noprofile --norc";
                session.SendInput(options + hop[0] + " " + Quote(Environment.UserName + "@127.0.0.1") + " " + Quote(command) + "\n");
                Wait(() => seen("__HOP_" + hop[1] + "__"), "interactive SSH hop " + hop[1]);
            }
            string files = string.Join(" ", Directory.GetFiles(source).Select(Quote));
            if (Environment.GetEnvironmentVariable("GDT_SESSION_ONLY") == "1")
            { SessionOperations.Verify(session, root); return 0; }
            session.SendInput(Quote(sz) + " -b " + files + "; printf '\\n%s%s\\n' __TRANSFER_ END1__\n");
            Wait(() => seen("__TRANSFER_END1__") && !session.IsZmodemReceiving, "C -> B -> A -> client batch completed", 60);
            foreach (string path in Directory.GetFiles(source))
            {
                string saved = Path.Combine(target, Path.GetFileName(path));
                if (!File.Exists(saved) || !SHA256.HashData(File.ReadAllBytes(path)).SequenceEqual(SHA256.HashData(File.ReadAllBytes(saved))))
                    throw new Exception("SHA-256 mismatch " + path);
            }
            Console.WriteLine("PASS SHA-256: 5 MiB binary, UTF-8 filename/text, empty file across two interactive SSH hops");
            session.SendInput(Quote(sz) + " -b " + Quote(Path.Combine(source, "empty.txt")) + "; printf '\\n%s%s\\n' __TRANSFER_ END2__\n");
            Wait(() => seen("__TRANSFER_END2__") && !session.IsZmodemReceiving, "repeat transfer completes");
            if (!File.Exists(Path.Combine(target, "empty (1).txt"))) throw new Exception("same-name download was not preserved");
            cancelNext = true;
            session.SendInput(Quote(sz) + " -b " + Quote(Path.Combine(source, "binary.bin")) + "; printf '\\n%s%s\\n' __TRANSFER_ CANCEL__\n");
            Wait(() => seen("__TRANSFER_CANCEL__") && !session.IsZmodemReceiving, "cancel directory choice stops real sz and restores shell");
            if (Directory.GetFiles(target, "*.part").Length != 0) throw new Exception("partial files leaked");
            if (prompts != 3) throw new Exception("unexpected prompt count: " + prompts);
            if (blockedInputs != 3) throw new Exception("ordinary input was not blocked while receiving");
            Console.WriteLine("PASS ordinary input and terminal byte replies cannot corrupt the transfer");
            lock (sync)
            {
                if (output.Length > 40000 || output.ToString().Contains("**\x18" + "B"))
                    throw new Exception("protocol/binary data leaked into terminal text");
            }
            var stream = (Renci.SshNet.ShellStream)typeof(TerminalSession).GetField("_shellStream",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(session);
            if (stream.Length > 65536) throw new Exception("SSH.NET retained downloaded bytes: " + stream.Length);
            Console.WriteLine("PASS SSH.NET read buffer drained: " + stream.Length + " bytes retained");
            Console.WriteLine("PASS auto detection, directory confirmation, repeat, no overwrite, cancellation, terminal text routing");
            // Switch only C's PATH: no sz, no package manager or downloader can be found.
            string portableTarget = Path.Combine(root, "portable-target");
            Directory.CreateDirectory(portableTarget);
            target = portableTarget;
            string mode = Path.Combine(root, "tty-before");
            session.SendInput("export PATH=" + Quote(Path.Combine(root, "python-only"))
                + "; /bin/stty -g > " + Quote(mode) + "; command -v sz || printf '%s%s\\n' __NO_ SZ__\r");
            Wait(() => seen("__NO_SZ__"), "C has no sz in PATH");
            string special = "引号' $(touch INJECTED);.txt";
            File.WriteAllText(Path.Combine(source, special), "safe literal file path");
            foreach (string path in Directory.GetFiles(source))
            {
                string suffix = Guid.NewGuid().ToString("N");
                session.SendInput(PortableDownloadCommand.Build(path).TrimEnd('\r')
                    + "; printf '%s%s\\n' __PORTABLE_ " + suffix + "\r");
                Wait(() => seen("__PORTABLE_" + suffix) && !session.IsZmodemReceiving, "portable " + Path.GetFileName(path), 60);
                string saved = Path.Combine(target, ZmodemReceiver.SafeFileName(Path.GetFileName(path)));
                if (!File.Exists(saved) || !SHA256.HashData(File.ReadAllBytes(path)).SequenceEqual(SHA256.HashData(File.ReadAllBytes(saved))))
                {
                    lock (sync) Console.WriteLine(output.ToString());
                    throw new Exception("Portable SHA-256 mismatch " + path);
                }
            }
            if (File.Exists(Path.Combine(source, "INJECTED")) || File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "INJECTED")))
                throw new Exception("filename executed shell code");
            Console.WriteLine("PASS portable sender: binary, UTF-8, empty, literal shell metacharacters; SHA-256 identical");
            cancelNext = true;
            session.SendInput(PortableDownloadCommand.Build(Path.Combine(source, "binary.bin")).TrimEnd('\r')
                + "; /bin/stty -g > " + Quote(Path.Combine(root, "tty-after"))
                + "; printf '%s%s\\n' __PORTABLE_ CANCEL__\r");
            Wait(() => seen("__PORTABLE_CANCEL__") && !session.IsZmodemReceiving, "portable cancel restores C shell");
            if (File.ReadAllText(mode) != File.ReadAllText(Path.Combine(root, "tty-after")))
                throw new Exception("portable sender changed terminal attributes");
            int beforeFailure = prompts;
            foreach (string invalid in new[] { Path.Combine(root, "fifo.file"), Path.Combine(root, "missing.file"),
                Path.Combine(root, "unreadable.file"), Path.Combine(root, "oversized.file"), source })
            {
                string suffix = Guid.NewGuid().ToString("N");
                session.SendInput(PortableDownloadCommand.Build(invalid).TrimEnd('\r')
                    + "; printf '%s%s\\n' __REJECTED_ " + suffix + "\r");
                Wait(() => seen("__REJECTED_" + suffix), "invalid file rejected: " + Path.GetFileName(invalid));
            }
            session.SendInput("PATH=" + Quote(Path.Combine(root, "no-sender")) + " "
                + PortableDownloadCommand.Build(Path.Combine(source, "empty.txt")).TrimEnd('\r')
                + "; printf '%s%s\\n' __MISSING_ TOOLS__\r");
            Wait(() => seen("__MISSING_TOOLS__"), "no tools: returns to shell without download prompt");
            session.SendInput("TMUX=fixture " + PortableDownloadCommand.Build(Path.Combine(source, "empty.txt")).TrimEnd('\r')
                + "; printf '%s%s\\n' __TMUX_ REJECTED__\r");
            Wait(() => seen("__TMUX_REJECTED__"), "tmux: explicit rejection");
            if (prompts != beforeFailure) throw new Exception("unsupported/missing file unexpectedly started transfer");
            session.SendInput("PATH=" + Quote(Path.Combine(root, "sz-only")) + " "
                + PortableDownloadCommand.Build(Path.Combine(source, "empty.txt")).TrimEnd('\r')
                + "; printf '%s%s\\n' __EXISTING_ SZ__\r");
            Wait(() => seen("__EXISTING_SZ__") && !session.IsZmodemReceiving, "existing sz selected without Python");
            if (!File.Exists(Path.Combine(target, "empty (1).txt"))) throw new Exception("existing sz path failed");
            File.WriteAllText(Path.Combine(source, "-dash.txt"), "leading hyphen");
            session.SendInput("cd " + Quote(source) + "; exec /bin/sh -c "
                + Quote("printf '%s%s\\n' __PLAIN_ SH__; exec /bin/sh") + "\r");
            Wait(() => seen("__PLAIN_SH__"), "plain POSIX shell prompt");
            session.SendInput(PortableDownloadCommand.Build("-dash.txt").TrimEnd('\r')
                + "; printf '%s%s\\n' __DASH_ PATH__\r");
            Wait(() => seen("__DASH_PATH__") && !session.IsZmodemReceiving, "leading hyphen in plain sh");
            if (File.ReadAllText(Path.Combine(target, "-dash.txt")) != "leading hyphen") throw new Exception("dash path failed");
            string tilde = "~/" + Path.GetRelativePath(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Path.Combine(source, "empty.txt"));
            session.SendInput(PortableDownloadCommand.Build(tilde).TrimEnd('\r')
                + "; printf '%s%s\\n' __TILDE_ PATH__\r");
            Wait(() => seen("__TILDE_PATH__") && !session.IsZmodemReceiving, "home-relative path");
            if (!File.Exists(Path.Combine(target, "empty (2).txt"))) throw new Exception("tilde path failed");
            int cancelDuringData = 1;
            session.OutputReceived += (s, e) =>
            {
                if (e.Text.Contains("已接收：") && Interlocked.CompareExchange(ref cancelDuringData, 0, 1) == 1)
                    ThreadPool.QueueUserWorkItem(_ => session.CancelZmodemReceive());
            };
            session.SendInput(PortableDownloadCommand.Build(Path.Combine(source, "binary.bin")).TrimEnd('\r')
                + "; /bin/stty -g > " + Quote(Path.Combine(root, "tty-data-cancel"))
                + "; printf '%s%s\\n' __DATA_ CANCEL__\r");
            Wait(() => seen("__DATA_CANCEL__") && !session.IsZmodemReceiving, "cancel after receiving data restores shell");
            if (cancelDuringData != 0 || File.Exists(Path.Combine(target, "binary (1).bin")))
                throw new Exception("data cancellation did not stop incomplete download");
            if (File.ReadAllText(mode) != File.ReadAllText(Path.Combine(root, "tty-data-cancel")))
                throw new Exception("data cancellation changed terminal attributes");
            if (Directory.GetFiles(target, "*.part").Length != 0) throw new Exception("portable partial files leaked");
            Console.WriteLine("PASS portable compatibility, TTY restoration, no overwrite, no installation");
            SessionOperations.Verify(session, root);
        }
        SessionOperations.DisconnectResume(() =>
        {
            var fresh = new TerminalSession();
            var text = new StringBuilder();
            fresh.OutputReceived += (s, e) => { lock (text) text.Append(e.Text); };
            fresh.Connect(new ConnectionConfig { Id = "reconnect", Host = "127.0.0.1", Port = port },
                new CredentialPayload { Username = Environment.UserName, SshPrivateKey = File.ReadAllBytes(key) });
            foreach (string hopPort in new[] { args[4], args[5] })
            {
                string marker = Guid.NewGuid().ToString("N");
                fresh.SendInput("ssh -tt -e none -o BatchMode=yes -o IdentitiesOnly=yes -o StrictHostKeyChecking=yes -o GlobalKnownHostsFile=/dev/null -o UserKnownHostsFile="
                    + Quote(Path.Combine(root, "openssh_known_hosts")) + " -i " + Quote(key) + " -p " + hopPort + " "
                    + Quote(Environment.UserName + "@127.0.0.1") + " " + Quote("printf '%s%s\\n' GDT " + marker + "; exec /bin/sh") + "\r");
                Wait(() => { lock (text) return text.ToString().Contains("GDT" + marker); }, "reconnected hop " + hopPort);
            }
            return fresh;
        }, root);
        return 0;
    }
}
