using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Gdterm.Tools.Modules;

namespace Gdterm.Tests.Tools
{
    public static class NetworkDiagnosticsExecutionTests
    {
        public static void Run() { RunAsync().GetAwaiter().GetResult(); }
        private static async Task RunAsync()
        {
            string executable = Process.GetCurrentProcess().MainModule.FileName;
            var lines = new List<string>();
            using (var tool = new NetworkDiagnosticsTool(kind => executable))
            {
                int code = await tool.RunAsync(DiagnosticKind.Dns, "--diagnostic-fixture", 1, text => { lock (lines) lines.Add(text); });
                Assert.Equal(0, code, "diagnostic process exits successfully without a UI host");
                Assert.True(lines.Contains("diagnostic marker"), "diagnostic stdout streams to callback");
                var ready = new TaskCompletionSource<bool>();
                Task<int> pending = tool.RunAsync(DiagnosticKind.Dns, "--diagnostic-fixture-wait", 1, text => { if (text == "diagnostic marker") ready.TrySetResult(true); });
                Assert.True(await Task.WhenAny(ready.Task, Task.Delay(8000)) == ready.Task, "long diagnostic starts and streams output");
                bool busy = false;
                try { await tool.RunAsync(DiagnosticKind.Dns, "--diagnostic-fixture", 1, null); }
                catch (InvalidOperationException) { busy = true; }
                Assert.True(busy, "one tool instance never runs concurrent diagnostics");
                tool.StopCurrent();
                bool canceled = false;
                try { await pending; } catch (OperationCanceledException) { canceled = true; }
                Assert.True(canceled, "stopping diagnostic cancels the executing process");
                Assert.Equal(0, await tool.RunAsync(DiagnosticKind.Dns, "--diagnostic-fixture", 1, null), "tool runs again after cancellation");
            }
            using (var tool = new NetworkDiagnosticsTool(kind => null))
            {
                bool missing = false;
                try { await tool.RunAsync(DiagnosticKind.Ping, "host", 1, null); }
                catch (System.IO.FileNotFoundException) { missing = true; }
                Assert.True(missing, "missing system executable is reported to the host");
            }
        }

        public static bool RunFixture(string[] args)
        {
            if (args.Length == 0 || !args[0].StartsWith("--diagnostic-fixture", StringComparison.Ordinal)) return false;
            Console.WriteLine("diagnostic marker");
            if (args[0] == "--diagnostic-fixture-wait") Thread.Sleep(10000);
            return true;
        }
    }
}
