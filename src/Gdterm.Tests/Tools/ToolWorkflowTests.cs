using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Gdterm.Tools;
using Gdterm.Tools.Modules;

namespace Gdterm.Tests.Tools
{
    public static class ToolWorkflowTests
    {
        public static void Run()
        {
            using (var tool = new NetworkScannerTool())
            {
                var dns = tool.QueryDnsAsync("localhost").GetAwaiter().GetResult();
                Assert.True(dns.IsSuccess && dns.IPAddresses.Count > 0, "real DNS result is available through shared workflow");
                Assert.Equal((uint)2, tool.CalculateSubnet("192.0.2.0/31").HostCount, "point-to-point IPv4 network includes both endpoints");
                Assert.Equal((uint)1, tool.CalculateSubnet("192.0.2.7/32").HostCount, "host network includes its only address");
                Assert.True(tool.CalculateSubnet("::1/64") == null && tool.CalculateSubnet("not-an-address/24") == null,
                    "IPv4 calculator rejects unsupported and malformed input");
                using (var canceled = new CancellationTokenSource())
                {
                    canceled.Cancel(); bool refused = false;
                    try { tool.ScanSubnetAsync("127.0.0.1/32", cancellationToken: canceled.Token).GetAwaiter().GetResult(); }
                    catch (OperationCanceledException) { refused = true; }
                    Assert.True(refused, "network scan honors cancellation before starting work");
                }
                bool whoisRejected = false;
                try { tool.WhoisQueryAsync("example.com\r\nextra").GetAwaiter().GetResult(); }
                catch (ArgumentException) { whoisRejected = true; }
                Assert.True(whoisRejected, "WHOIS rejects protocol line injection before connecting");
            }
            using (var tool = new TimeSyncTool())
            {
                Assert.True(!tool.SyncLocalTime("bad\nserver").IsSuccess, "time sync rejects malformed server without a process");
                if (Environment.OSVersion.Platform != PlatformID.Win32NT)
                {
                    var time = tool.QueryLocalTime();
                    Assert.True(time.IsSuccess && !string.IsNullOrWhiteSpace(time.Stdout), "Unix time query uses native date and returns output");
                }
            }
            using (var tool = new CertificateInstallerTool())
                Assert.True(!tool.InspectCert(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".crt")).IsSuccess,
                    "missing local certificate does not report success");
            PortScanLifecycle().GetAwaiter().GetResult();
            ProcessCancellation();
        }

        private static async Task PortScanLifecycle()
        {
            using (var tool = new PortScannerTool())
            {
                var pending = tool.ScanAsync("192.0.2.1", 1, 1000);
                bool busy = false;
                try { await tool.ScanAsync("127.0.0.1", 22, 22); } catch (InvalidOperationException) { busy = true; }
                Assert.True(busy, "concurrent port scan is rejected instead of replacing the cancellation source");
                tool.CancelScan(); bool canceled = false;
                try { await pending; } catch (OperationCanceledException) { canceled = true; }
                Assert.True(canceled, "port scan propagates cancellation and releases pending workers");
                var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); listener.Start();
                try
                {
                    int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
                    var result = await tool.ScanAsync("127.0.0.1", port, port);
                    Assert.True(result.Count == 1 && result[0].IsOpen, "scanner is reusable and detects a real listening port after cancellation");
                }
                finally { listener.Stop(); }
            }
        }

        private static void ProcessCancellation()
        {
            string executable = Process.GetCurrentProcess().MainModule.FileName;
            string previous = Environment.GetEnvironmentVariable("DOTNET_ROOT");
            if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrEmpty(previous)) Environment.SetEnvironmentVariable("DOTNET_ROOT", Path.GetDirectoryName(executable));
                string assembly = Assembly.GetEntryAssembly().Location;
                executable = Path.Combine(Path.GetDirectoryName(assembly), Path.GetFileNameWithoutExtension(assembly) +
                    (Environment.OSVersion.Platform == PlatformID.Win32NT ? ".exe" : ""));
            }
            try
            {
                var both = LocalToolProcess.Run(executable, new[] { "--diagnostic-fixture-large" });
                Assert.True(both.IsSuccess && both.Stdout.Length > 65536 && both.Stderr.Length > 65536,
                    "shared local runner drains both pipes without deadlocking");
                using (var cancellation = new CancellationTokenSource())
                {
                    cancellation.CancelAfter(500); bool canceled = false; var clock = Stopwatch.StartNew();
                    try { LocalToolProcess.Run(executable, new[] { "--diagnostic-fixture-wait" }, cancellation.Token); }
                    catch (OperationCanceledException) { canceled = true; }
                    Assert.True(canceled && clock.Elapsed.TotalSeconds < 5, "local process cancellation stops a running command promptly");
                }
            }
            finally { Environment.SetEnvironmentVariable("DOTNET_ROOT", previous); }
        }
    }
}
