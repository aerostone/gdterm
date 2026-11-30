using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Gdterm.Tools.Modules;

namespace Gdterm.Tests.Tools
{
    public static class NetworkDiagnosticsExecutionTests
    {
        public static void Run()
        {
            string previousRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
            try
            {
                // A DLL launched by `dotnet file.dll` reports dotnet as MainModule.
                // Relaunch the built apphost and point it at that same runtime.
                string processPath = Process.GetCurrentProcess().MainModule.FileName;
                if (Path.GetFileNameWithoutExtension(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(previousRoot))
                    Environment.SetEnvironmentVariable("DOTNET_ROOT", Path.GetDirectoryName(processPath));
                RunAsync().GetAwaiter().GetResult();
            }
            finally { Environment.SetEnvironmentVariable("DOTNET_ROOT", previousRoot); }
        }
        private static async Task RunAsync()
        {
            string executable = Process.GetCurrentProcess().MainModule.FileName;
            if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            {
                string assembly = Assembly.GetEntryAssembly().Location;
                executable = Path.Combine(Path.GetDirectoryName(assembly), Path.GetFileNameWithoutExtension(assembly) +
                    (Environment.OSVersion.Platform == PlatformID.Win32NT ? ".exe" : ""));
                if (!File.Exists(executable)) throw new FileNotFoundException("Diagnostic fixture apphost missing", executable);
            }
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
            if (args[0] == "--diagnostic-fixture-large")
            {
                Console.Out.Write(new string('o', 100000)); Console.Error.Write(new string('e', 100000));
            }
            Console.WriteLine("diagnostic marker");
            if (args[0] == "--diagnostic-fixture-wait") Thread.Sleep(10000);
            return true;
        }
    }
}
