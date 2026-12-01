using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Gdterm.Terminal.Transfer;

internal static class Program
{
    private static int RunContracts()
    {
        Gdterm.Tests.Security.OtpTests.Run();
        Gdterm.Tests.Security.SshKeyAuthenticationTests.Run();
        Gdterm.Tests.ApplicationServices.VaultPersistenceTests.Run();
        Gdterm.Tests.ApplicationServices.MasterPasswordStoreTests.Run();
        Gdterm.Tests.ApplicationServices.MasterPasswordChangeTests.Run();
        Gdterm.Tests.ApplicationServices.PlatformCredentialTests.Run();
        Gdterm.Tests.Tools.NetworkDiagnosticsExecutionTests.Run();
        Gdterm.Tests.Tools.NetworkDiagnosticsToolTests.Run();
        Gdterm.Tests.Tools.ToolWorkflowTests.Run();
        Gdterm.Tests.ApplicationServices.CredentialResolverTests.Run();
        Gdterm.Tests.ApplicationServices.SessionLockWorkflowTests.Run();
        Gdterm.Tests.ApplicationServices.LogonScriptWorkflowTests.Run();
        Gdterm.Tests.Connections.JsonRoundTripTests.Run();
        Gdterm.Tests.Connections.ConnectionWorkspaceTests.Run();
        Gdterm.Tests.Connections.LogonScriptStoreTests.Run();
        Gdterm.Tests.Connections.ConnectionHostProtectionTests.Run();
        Gdterm.Tests.Connections.ConnectionStoreJsonTests.Run();
        Gdterm.Tests.Connections.ExternalFormatImporterTests.Run();
        Gdterm.Tests.Terminal.ZmodemReceiverTests.Run();
        Gdterm.Tests.Terminal.PortableDownloadTests.Run();
        Gdterm.Tests.Terminal.DeviceSessionTests.Run();
        Gdterm.Tests.Terminal.MacroRecorderTests.Run();
        Gdterm.Tests.Terminal.TerminalCaptureTests.Run();
        Gdterm.Tests.Core.SessionRecordingTests.Run();
        Gdterm.Tests.Terminal.SessionTransferTests.Run();
        Gdterm.Tests.Terminal.VtTerminalEngineTests.Run();
        Gdterm.Tests.Terminal.ReverseVideoTests.Run();
        Gdterm.Tests.Terminal.TerminalSelectionTests.Run();
        Gdterm.Tests.Terminal.TerminalSearchEngineTests.Run();
        Gdterm.Tests.Terminal.TerminalPasteContentTests.Run();
        Gdterm.Tests.Core.TerminalProfileTests.Run();
        Gdterm.Tests.Security.CommandGateTests.Run();
        Gdterm.Tests.Security.CommandPromptPolicyTests.Run();
        Gdterm.Tests.Core.L10nDictionaryTests.Run();
        Gdterm.Tests.Security.HostKeyVerificationTests.Run();
        if (Gdterm.Tests.Assert.Failures != 0) return 1;
        Console.WriteLine("PASS shared terminal assertions: " + Gdterm.Tests.Assert.Passes);
        return 0;
    }

    private static async Task<int> Main(string[] args)
    {
        if (Gdterm.Tests.Tools.NetworkDiagnosticsExecutionTests.RunFixture(args)) return 0;
        if (Gdterm.Tests.ApplicationServices.MasterPasswordChangeTests.RunFixture(args)) return 0;
        if (Gdterm.Tests.ApplicationServices.ProxyPasswordTests.RunFixture(args)) return 0;
        if (Gdterm.Tests.Security.OtpTests.RunFixture(args)) return 0;
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        if (args.Length > 0 && args[0] == "--vault-interop") return Gdterm.Tests.ApplicationServices.VaultInteropFixture.Run(args);
        if (args.Length > 0 && args[0] == "--tools-integration") return ToolSessionIntegration.Run(args);
        if (args.Length == 0) return 2;
        if (args[0] == "ssh") return SshRoundtrip.Run(args);
        // Shared contracts have their own CI steps. Transfer invocations must
        // reach the actual sender within the transport watchdog's time budget.
        if (args[0] == "--contracts") return RunContracts();
        if (args[0] == "--recording-contracts")
        {
            Gdterm.Tests.Core.SessionRecordingTests.Run();
            Gdterm.Tests.Terminal.TerminalCaptureTests.Run();
            Console.WriteLine("Recording assertions: " + Gdterm.Tests.Assert.Passes + " passed / " + Gdterm.Tests.Assert.Failures + " failed");
            return Gdterm.Tests.Assert.Failures == 0 ? 0 : 1;
        }
        if (args[0] == "--macro-contracts")
        {
            Gdterm.Tests.Terminal.MacroRecorderTests.Run();
            Console.WriteLine("Macro assertions: " + Gdterm.Tests.Assert.Passes + " passed / " + Gdterm.Tests.Assert.Failures + " failed");
            return Gdterm.Tests.Assert.Failures == 0 ? 0 : 1;
        }
        string root = Path.Combine(Path.GetTempPath(), "gdterm-sz-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string source = Path.Combine(root, "source");
            string target = Path.Combine(root, "target");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(target);
            var bytes = new byte[4 * 1024 * 1024 + 193];
            new Random(314159).NextBytes(bytes);
            File.WriteAllBytes(Path.Combine(source, "binary.bin"), bytes);
            File.WriteAllText(Path.Combine(source, "中文 空格.txt"), "完整文件\r\n" + new string('文', 10000));
            File.WriteAllBytes(Path.Combine(source, "empty.txt"), new byte[0]);
            using (var rx = new ZmodemReceiver())
            using (var sender = new Process())
            {
                sender.StartInfo = new ProcessStartInfo(args[0])
                {
                    UseShellExecute = false, RedirectStandardInput = true,
                    RedirectStandardOutput = true, RedirectStandardError = true,
                    WorkingDirectory = source
                };
                sender.StartInfo.ArgumentList.Add("-b");
                if (args.Length > 1) sender.StartInfo.ArgumentList.Add(args[1]);
                foreach (string path in Directory.GetFiles(source)) sender.StartInfo.ArgumentList.Add(path);
                sender.Start();
                var stderr = sender.StandardError.ReadToEndAsync();
                rx.Error += (s, e) => Console.WriteLine("receiver error: " + e.Error);
                rx.FileCompleted += (s, e) => Console.WriteLine("received " + e.FileName + " " + e.FileSize);
                rx.Start(target);
                using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
                {
                    try
                    {
                        var buffer = new byte[4096];
                        while (!timeout.IsCancellationRequested)
                        {
                            byte[] reply;
                            while ((reply = rx.TakeReply()) != null)
                            {
                                await sender.StandardInput.BaseStream.WriteAsync(reply, timeout.Token);
                                await sender.StandardInput.BaseStream.FlushAsync(timeout.Token);
                            }
                            int count = await sender.StandardOutput.BaseStream.ReadAsync(buffer, timeout.Token);
                            if (count == 0) break;
                            rx.Feed(buffer, 0, count);
                        }
                        await sender.WaitForExitAsync(timeout.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        sender.Kill(true);
                        throw new Exception("sz timed out: state=" + rx.State + ", bytes=" + rx.BytesReceived);
                    }
                }
                if (sender.ExitCode != 0) throw new Exception("sz exit " + sender.ExitCode + ": " + await stderr);
                foreach (string path in Directory.GetFiles(source))
                {
                    string output = Path.Combine(target, Path.GetFileName(path));
                    if (!File.Exists(output) || !SHA256.HashData(File.ReadAllBytes(path)).SequenceEqual(SHA256.HashData(File.ReadAllBytes(output))))
                        throw new Exception("SHA-256 mismatch: " + Path.GetFileName(path));
                }
                Console.WriteLine("PASS real sz: binary + UTF-8 filename/text + empty file; SHA-256 identical");
            }
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
        finally { Directory.Delete(root, true); }
    }
}
