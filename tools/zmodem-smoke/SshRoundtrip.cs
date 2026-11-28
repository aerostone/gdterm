using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Gdterm.Core.Models;
using Gdterm.Core.Security;
using Gdterm.Terminal;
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
        }
        return 0;
    }
}
