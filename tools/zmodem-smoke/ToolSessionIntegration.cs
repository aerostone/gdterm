using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Gdterm.Core.Security;
using Gdterm.Tools;
using Gdterm.Tunnel;
using Renci.SshNet;
using Gdterm.Tools.Modules;
using Gdterm.Tools.Models;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

internal static class ToolSessionIntegration
{
    internal static int Run(string[] args)
    {
        string folder = args[1]; int port = int.Parse(args[2]);
        var store = new KnownHostsStore(Path.Combine(folder, "known-hosts.json"));
        string[] host = File.ReadAllText(Path.Combine(folder, "host_key.pub")).Split(' ');
        store.Save("127.0.0.1", port, host[0], host[1]); SshHostKeyGuard.Configure(store, null);
        using (var key = new PrivateKeyFile(Path.Combine(folder, "client_key")))
        using (var client = SshHostKeyGuard.CreateClient(new ConnectionInfo("127.0.0.1", port, Environment.UserName,
            new PrivateKeyAuthenticationMethod(Environment.UserName, key)), "127.0.0.1", port))
        {
            client.Connect();
            var remote = new SshNetRemoteSession(client);
            if (remote.RunCommand("printf tools-ready").Stdout != "tools-ready") throw new Exception("Remote command failed.");
            using (var time = new TimeSyncTool())
            {
                time.SetSshSession(remote);
                var queried = time.QueryRemoteTime();
                if (!queried.IsSuccess || string.IsNullOrWhiteSpace(queried.Stdout)) throw new Exception("Remote time query fails when optional NTP daemons are absent.");
            }
            using (var cancellation = new CancellationTokenSource())
            {
                var scoped = new SshNetRemoteSession(client, cancellation.Token); cancellation.CancelAfter(300);
                var clock = Stopwatch.StartNew(); bool canceled = false;
                string marker = Path.Combine(folder, "should-not-run-after-cancel");
                try { scoped.RunCommand("sleep 2; touch " + ShellArgument.ShellQuote(marker)); } catch (OperationCanceledException) { canceled = true; }
                if (!canceled || clock.Elapsed.TotalSeconds > 5) throw new Exception("Remote cancellation did not stop promptly.");
                Thread.Sleep(2200);
                if (File.Exists(marker)) throw new Exception("Remote command continued after cancellation.");
                Console.WriteLine("PASS real SSH command cancellation: " + clock.ElapsedMilliseconds + " ms");
            }
            if (remote.RunCommand("printf still-connected").Stdout != "still-connected") throw new Exception("Cancellation disposed the owning SSH client.");
            byte[] bytes = new byte[1024 * 1024 + 3]; new Random(42).NextBytes(bytes);
            using (var transfer = remote.CreateFileTransfer())
            {
                string path = transfer.UploadToTemp(bytes, "tools.bin");
                try
                {
                    string local = Path.Combine(folder, "download.bin"); transfer.DownloadToFile(path, local);
                    if (!System.Linq.Enumerable.SequenceEqual(bytes, File.ReadAllBytes(local))) throw new Exception("Tool SFTP bytes mismatch.");
                }
                finally { transfer.CleanupTemp(path); }
                if (remote.RunCommand("test ! -e " + ShellArgument.ShellQuote(path)).ExitCode != 0) throw new Exception("Tool temporary file was not cleaned.");
            }
            using (var cancellation = new CancellationTokenSource())
            using (var transfer = new SshNetRemoteSession(client, cancellation.Token).CreateFileTransfer())
            {
                // Warm the SFTP connection, then cancel it and verify no later operation is accepted.
                string path = transfer.UploadToTemp(new byte[] { 1 }, "cancel.bin");
                cancellation.Cancel(); transfer.CleanupTemp(path);
                if (remote.RunCommand("test ! -e " + ShellArgument.ShellQuote(path)).ExitCode != 0) throw new Exception("Canceled transfer leaked its temporary file.");
                bool blocked = false;
                try { transfer.UploadToTemp(bytes, "blocked.bin"); } catch (OperationCanceledException) { blocked = true; }
                if (!blocked) throw new Exception("Canceled tool transfer accepted another upload.");
            }
            if (!client.IsConnected) throw new Exception("Tool transfer canceled the terminal connection.");
            Console.WriteLine("PASS tool SFTP upload/download bytes, temporary cleanup, cancellation and owning SSH session preservation");
            VerifyRepositories(remote, folder);
            VerifyCertificates(remote, folder);
        }
        return 0;
    }

    private static void VerifyCertificates(ISshRemoteSession remote, string folder)
    {
        string root = Path.Combine(folder, "certificate-sandbox"), bin = Path.Combine(root, "bin");
        Directory.CreateDirectory(bin); Directory.CreateDirectory(Path.Combine(root, "trust"));
        foreach (string name in new[] { "sh", "openssl", "install", "rm" })
            if (remote.RunCommand("ln -s \"$(command -v " + name + ")\" " + ShellArgument.ShellQuote(Path.Combine(bin, name))).ExitCode != 0)
                throw new Exception("Certificate sandbox setup failed.");
        string update = Path.Combine(bin, "update-ca-certificates");
        File.WriteAllText(Path.Combine(bin, "id"), "#!/bin/sh\nprintf '0\\n'\n");
        File.WriteAllText(update, "#!/bin/sh\nprintf updated\\n\n");
        remote.RunCommand("chmod +x " + ShellArgument.ShellQuote(update) + " " + ShellArgument.ShellQuote(Path.Combine(bin, "id")));
        using (var rsa = RSA.Create(2048))
        using (var cert = new CertificateRequest("CN=gdterm isolated test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1)))
        using (var tool = new CertificateInstallerTool())
        {
            tool.SetSshSession(new SandboxRemote(remote, root));
            foreach (string format in new[] { "pem", "der" })
            {
                string input = Path.Combine(root, "test." + format);
                if (format == "pem") File.WriteAllText(input, cert.ExportCertificatePem());
                else File.WriteAllBytes(input, cert.Export(X509ContentType.Cert));
                var installed = tool.InstallRemote(input, true);
                if (!installed.IsSuccess) throw new Exception("Remote " + format + " certificate normalization failed: " + installed.Stdout + installed.Stderr);
            }
            if (Directory.GetFiles(Path.Combine(root, "trust")).Length != 2) throw new Exception("Expected two normalized trust anchors.");
            File.WriteAllText(update, "#!/bin/sh\necho update-failed >&2\nexit 23\n");
            var failed = tool.InstallRemote(Path.Combine(root, "test.pem"), true);
            if (failed.ExitCode != 23 || !failed.Stderr.Contains("update-failed")) throw new Exception("Certificate trust update failure was hidden.");
            if (Directory.GetFiles(Path.Combine(root, "trust")).Length != 2) throw new Exception("Failed trust update left a newly installed certificate.");
            int before = Directory.GetFiles(Path.Combine(root, "trust")).Length;
            string pfx = Path.Combine(root, "private.pfx"); File.WriteAllBytes(pfx, cert.Export(X509ContentType.Pfx, "password"));
            if (tool.InstallRemote(pfx, true).IsSuccess || tool.InstallRemote(Path.Combine(root, "test.pem"), false).IsSuccess ||
                Directory.GetFiles(Path.Combine(root, "trust")).Length != before) throw new Exception("Unsupported personal/private certificate modified trust.");
        }
        Console.WriteLine("PASS remote certificate scripts in isolated trust store: PEM/DER normalization, update failure and private certificate rejection");
    }

    private static void VerifyRepositories(ISshRemoteSession remote, string folder)
    {
        string root = Path.Combine(folder, "repository-sandbox"), bin = Path.Combine(root, "bin");
        Directory.CreateDirectory(bin);
        foreach (string path in new[] { "apt/sources.list.d", "yum.repos.d", "zypp/repos.d" }) Directory.CreateDirectory(Path.Combine(root, "etc", path));
        File.WriteAllText(Path.Combine(root, "etc/os-release"), "VERSION_CODENAME=bookworm\n");
        File.WriteAllText(Path.Combine(root, "etc/apt/sources.list"), "original-global-sources\n");
        File.WriteAllText(Path.Combine(root, "etc/apt/sources.list.d/gdterm-demo-other.list"), "unrelated\n");
        File.WriteAllText(Path.Combine(bin, "id"), "#!/bin/sh\nprintf '0\\n'\n");
        File.WriteAllText(Path.Combine(bin, "apt-get"), "#!/bin/sh\nexit 0\n");
        string setup = "chmod +x " + ShellArgument.ShellQuote(Path.Combine(bin, "id")) + " " + ShellArgument.ShellQuote(Path.Combine(bin, "apt-get")) + "; ";
        foreach (string command in new[] { "sh", "mktemp", "cp", "mv", "rm", "chmod" })
            setup += "ln -s \"$(command -v " + command + ")\" " + ShellArgument.ShellQuote(Path.Combine(bin, command)) + "; ";
        if (remote.RunCommand(setup).ExitCode != 0) throw new Exception("Repository sandbox setup failed.");
        using (var tool = new RepoConfigTool())
        {
            tool.SetSshSession(new SandboxRemote(remote, root));
            var added = tool.AddRepo("demo", "https://example.invalid/repository");
            string active = Path.Combine(root, "etc/apt/sources.list.d/gdterm-demo.list");
            if (!added.IsSuccess || File.ReadAllText(active) != "deb https://example.invalid/repository bookworm main\n")
                throw new Exception("APT repository creation failed: " + added.Stdout + added.Stderr);
            if (!tool.AddRepo("demo", "https://example.invalid/repository", false).IsSuccess || File.Exists(active) || !File.Exists(active + ".disabled"))
                throw new Exception("Disabling an existing APT source left it active.");
            if (!tool.RemoveRepo("demo").IsSuccess || File.Exists(active + ".disabled")) throw new Exception("Exact repository removal failed.");
            if (File.ReadAllText(Path.Combine(root, "etc/apt/sources.list")) != "original-global-sources\n" ||
                File.ReadAllText(Path.Combine(root, "etc/apt/sources.list.d/gdterm-demo-other.list")) != "unrelated\n")
                throw new Exception("Repository removal changed unrelated sources.");
            File.Delete(Path.Combine(bin, "apt-get"));
            File.WriteAllText(Path.Combine(bin, "dnf"), "#!/bin/sh\nexit 0\n");
            remote.RunCommand("chmod +x " + ShellArgument.ShellQuote(Path.Combine(bin, "dnf")));
            var rpm = tool.AddRepo("demo", "https://example.invalid/rpm");
            if (!rpm.IsSuccess || !File.ReadAllText(Path.Combine(root, "etc/yum.repos.d/gdterm-demo.repo")).Contains("gpgcheck=1\n"))
                throw new Exception("RPM repository disabled signature validation or did not save: " + rpm.Stdout + rpm.Stderr);
            if (tool.AddRepo("../escape", "https://example.invalid").IsSuccess) throw new Exception("Invalid repository name was accepted.");
        }
        using (var time = new TimeSyncTool())
        {
            string arguments = Path.Combine(root, "ntp-arguments");
            File.WriteAllText(Path.Combine(bin, "ntpdate"), "#!/bin/sh\nprintf '%s\\n' \"$@\" > " + ShellArgument.ShellQuote(arguments) + "\n");
            remote.RunCommand("chmod +x " + ShellArgument.ShellQuote(Path.Combine(bin, "ntpdate")));
            time.SetSshSession(new SandboxRemote(remote, root));
            var synced = time.SyncRemoteTime("ntp.example.invalid");
            if (!synced.IsSuccess || File.ReadAllText(arguments) != "ntp.example.invalid\n") throw new Exception("Time sync ignored the provided NTP server.");
        }
        Console.WriteLine("PASS real POSIX repository scripts in isolated filesystem: APT add/disable/remove, exact ownership, backup and RPM signature validation");
    }

    private sealed class SandboxRemote : ISshRemoteSession
    {
        private readonly ISshRemoteSession inner; private readonly string root;
        internal SandboxRemote(ISshRemoteSession inner, string root) { this.inner = inner; this.root = root; }
        public bool IsConnected => inner.IsConnected;
        public RemoteCommandResult RunCommand(string command) => RunCommand(command, 10);
        public RemoteCommandResult RunCommand(string command, int timeout) => inner.RunCommand(
            "PATH=" + ShellArgument.ShellQuote(Path.Combine(root, "bin")) + "; export PATH; " + command.Replace("/etc/", root + "/etc/")
                .Replace("/usr/local/share/ca-certificates/", root + "/trust/"), timeout);
        public IRemoteFileTransfer CreateFileTransfer() => inner.CreateFileTransfer();
    }
}
