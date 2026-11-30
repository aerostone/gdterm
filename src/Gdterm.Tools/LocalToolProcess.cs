using System;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using Gdterm.Tools.Models;

namespace Gdterm.Tools
{
    // Shared by both hosts: no shell, concurrent pipe reads, bounded execution and cancellation.
    internal static class LocalToolProcess
    {
        internal static RemoteCommandResult Run(string executable, string[] arguments, CancellationToken token = default(CancellationToken))
        {
            token.ThrowIfCancellationRequested();
            var clock = Stopwatch.StartNew();
            string command = executable + " " + string.Join(" ", arguments.Select(Quote));
            try
            {
                using (var process = new Process { StartInfo = new ProcessStartInfo(executable, string.Join(" ", arguments.Select(Quote))) {
                    UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true } })
                {
                    process.Start();
                    var stdout = process.StandardOutput.ReadToEndAsync();
                    var stderr = process.StandardError.ReadToEndAsync();
                    using (token.Register(() => Stop(process)))
                    {
                        if (!process.WaitForExit(30000))
                        {
                            Stop(process);
                            return new RemoteCommandResult { Command = command, ExitCode = -1, Stderr = "Process exceeded 30 seconds.", Duration = clock.Elapsed };
                        }
                        token.ThrowIfCancellationRequested();
                        return new RemoteCommandResult { Command = command, ExitCode = process.ExitCode,
                            Stdout = stdout.GetAwaiter().GetResult(), Stderr = stderr.GetAwaiter().GetResult(), Duration = clock.Elapsed };
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { return new RemoteCommandResult { Command = command, ExitCode = -1, Stderr = ex.Message, Duration = clock.Elapsed }; }
        }

        private static void Stop(Process process)
        {
            try
            {
#if NET8_0_OR_GREATER
                process.Kill(true);
#else
                process.Kill();
#endif
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }

        private static string Quote(string value)
        {
            var result = new StringBuilder("\""); int slashes = 0;
            foreach (char c in value ?? "")
            {
                if (c == '\\') { slashes++; continue; }
                result.Append('\\', c == '"' ? slashes * 2 + 1 : slashes); result.Append(c); slashes = 0;
            }
            return result.Append('\\', slashes * 2).Append('"').ToString();
        }
    }
}
