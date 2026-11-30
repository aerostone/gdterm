using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Gdterm.Core;

namespace Gdterm.Tools.Modules
{
    /// <summary>
    /// 网络诊断（P2：ping / traceroute / DNS 查询）。
    ///
    /// 设计取舍：
    /// 1) **直接跑系统命令**，不用 .NET 的 Ping 类自己拼。理由是现场排障要的正是
    ///    "和我在 cmd 里敲出来一样"的证据——用户能把输出原样贴给同事/工单，
    ///    程序自己实现的 ICMP 输出格式和系统工具不一致，反而增加沟通成本。
    /// 2) 命令名按平台解析（<see cref="ResolveCommand"/>）：Windows 是 ping/tracert/nslookup，
    ///    Linux 是 ping/traceroute/dig。找不到可执行文件时**明确报"没装"**，不静默失败。
    /// 3) 输出**流式**追加（OutputDataReceived），不是等进程结束才一次性贴出来：
    ///    traceroute 一跑十几跳、ping 要等 4 秒，阻塞式读取会让用户以为卡死。
    /// 4) 一次只允许一个诊断在跑（<see cref="_running"/>），再点就提示先停——避免
    ///    用户连点五下平白起五个 ping 进程。
    /// </summary>
    public class NetworkDiagnosticsTool : IToolModule
    {
        private NetworkDiagnosticsConfig _config = new NetworkDiagnosticsConfig();
        private readonly object sync = new object();
        private readonly Func<DiagnosticKind, string> commandResolver;
        private CancellationTokenSource cancellation;
        private bool _running, disposed;

        public NetworkDiagnosticsTool(Func<DiagnosticKind, string> commandResolver = null)
        {
            this.commandResolver = commandResolver ?? (kind => ResolveCommand(kind, CommandExists));
        }

        public int PingCount { get { return _config.PingCount > 0 ? _config.PingCount : 4; } }

        public string ToolId { get { return "network-diagnostics"; } }
        public string DisplayName { get { return L10n.T("网络诊断"); } }
        public string Description { get { return L10n.T("ping / traceroute / DNS 查询（跑系统命令，输出原样可贴）"); } }
        public string Category { get { return L10n.T("网络"); } }

        public void LoadConfig() { _config.LoadFromFile(); }
        public void SaveConfig() { _config.SaveToFile(); }

        /// <summary>
        /// 平台命令解析：同一诊断在不同系统的可执行文件不同，且 unix 上 ping 常在
        /// /bin 而非 PATH（某些精简发行版）。返回 null 表示这台机器上没有。
        /// </summary>
        internal static string ResolveCommand(DiagnosticKind kind, Func<string, bool> exists)
        {
            string[] candidates;
            switch (kind)
            {
                case DiagnosticKind.Ping:
                    candidates = new[] { "ping" };
                    break;
                case DiagnosticKind.Traceroute:
                    candidates = new[] { "tracert", "traceroute" };
                    break;
                default:
                    candidates = new[] { "nslookup", "dig", "host" };
                    break;
            }
            if (exists == null) return candidates[0];
            foreach (var c in candidates)
            {
                try { if (exists(c)) return c; }
                catch { }
            }
            return null;
        }

        /// <summary>
        /// 参数拼装。**刻意不做 shell 字符串拼接**（不用 cmd /c）：目标名进参数列表而不是
        /// 一条命令行，注入面直接消失；同时保留 -n/-d 这类纯数字输出选项，避免 DNS 反解拖慢排障。
        /// 平台判定按"Windows 语义"显式传入：unix 上 `ping -n` 是"不反解"而不是"次数"，
        /// 靠 exe 名字猜会在 unix 上把次数选项变成数字输出选项——这是必须传参的原因。
        /// </summary>
        internal static List<string> BuildArguments(DiagnosticKind kind, string exe, string target, int count, bool isWindows)
        {
            var args = new List<string>();
            if (string.IsNullOrEmpty(target)) return args;
            if (count <= 0) count = 4;

            switch (kind)
            {
                case DiagnosticKind.Ping:
                    args.Add(isWindows ? "-n" : "-c");
                    args.Add(count.ToString());
                    args.Add(target);
                    break;
                case DiagnosticKind.Traceroute:
                    // tracert/traceroute 的"不反解"选项同为 -d/-n，但 Windows 的 tracert 没有 -n
                    args.Add(isWindows ? "-d" : "-n");
                    args.Add(target);
                    break;
                default:
                    args.Add(target);
                    break;
            }
            return args;
        }

        /// <summary>Run one diagnostic, streaming output independently of a desktop framework.</summary>
        public async Task<int> RunAsync(DiagnosticKind kind, string target, int count, Action<string> output,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            if (string.IsNullOrWhiteSpace(target)) throw new ArgumentException(L10n.T("请输入主机或域名"), nameof(target));
            string executable = commandResolver(kind);
            if (string.IsNullOrEmpty(executable))
            {
                string missing = kind == DiagnosticKind.Traceroute ? "tracert/traceroute" : kind == DiagnosticKind.Dns ? "nslookup/dig" : "ping";
                throw new FileNotFoundException(string.Format(L10n.T("[缺失] 本机没找到 {0}，无法执行该诊断"), missing));
            }
            CancellationTokenSource current;
            lock (sync)
            {
                if (disposed) throw new ObjectDisposedException(nameof(NetworkDiagnosticsTool));
                if (_running) throw new InvalidOperationException(L10n.T("[跳过] 上一次诊断还在跑，先点“停止”"));
                current = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cancellation = current; _running = true;
            }
            try
            {
                _config.PingCount = count > 0 ? count : 4;
                try { _config.SaveToFile(); } catch { }
                var args = BuildArguments(kind, executable, target.Trim(), count, Environment.OSVersion.Platform == PlatformID.Win32NT);
                Emit(output, "> " + executable + " " + string.Join(" ", args));
                return await Task.Run(() =>
                {
                    current.Token.ThrowIfCancellationRequested();
                    using (var process = new Process())
                    {
                        process.StartInfo = new ProcessStartInfo
                        {
                            FileName = executable,
                            Arguments = string.Join(" ", args.Select(QuoteArgument)),
                            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                            CreateNoWindow = true, StandardOutputEncoding = EncodingForOutput()
                        };
                        process.OutputDataReceived += (_, e) => { if (e.Data != null) Emit(output, e.Data); };
                        process.ErrorDataReceived += (_, e) => { if (e.Data != null) Emit(output, e.Data); };
                        process.Start();
                        using (current.Token.Register(() => { try { if (!process.HasExited) process.Kill(); } catch { } }))
                        {
                            process.BeginOutputReadLine(); process.BeginErrorReadLine();
                            process.WaitForExit();
                            current.Token.ThrowIfCancellationRequested();
                            return process.ExitCode;
                        }
                    }
                });
            }
            finally
            {
                lock (sync) { if (cancellation == current) { cancellation = null; _running = false; } }
                current.Dispose();
            }
        }

        private static void Emit(Action<string> output, string text)
        {
            try { output?.Invoke(text); } catch { /* A detached view must not kill the process reader. */ }
        }

        private static string QuoteArgument(string value)
        {
            var result = new StringBuilder(); result.Append('"'); int slashes = 0;
            foreach (char character in value)
            {
                if (character == '\\') { slashes++; continue; }
                if (character == '"') result.Append('\\', slashes * 2 + 1);
                else result.Append('\\', slashes);
                result.Append(character); slashes = 0;
            }
            return result.Append('\\', slashes * 2).Append('"').ToString();
        }

        private static Encoding EncodingForOutput()
        {
            try
            {
                if (Environment.OSVersion.Platform == PlatformID.Win32NT)
                    return Encoding.GetEncoding(System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
            }
            catch { }
            return Encoding.UTF8;
        }

        /// <summary>可执行文件是否存在于 PATH（或绝对路径存在）。</summary>
        internal static bool CommandExists(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            try
            {
                if (name.IndexOf('/') >= 0 || name.IndexOf('\\') >= 0) return System.IO.File.Exists(name);
                var path = Environment.GetEnvironmentVariable("PATH") ?? "";
                foreach (var dir in path.Split(new[] { System.IO.Path.PathSeparator }, StringSplitOptions.RemoveEmptyEntries))
                {
                    foreach (var ext in new[] { "", ".exe" })
                    {
                        try
                        {
                            if (System.IO.File.Exists(System.IO.Path.Combine(dir.Trim('"'), name + ext))) return true;
                        }
                        catch { }
                    }
                }
            }
            catch { }
            return false;
        }

        public void StopCurrent()
        {
            CancellationTokenSource current;
            lock (sync) current = cancellation;
            try { current?.Cancel(); } catch (ObjectDisposedException) { }
        }

        public void Dispose()
        {
            lock (sync) disposed = true;
            StopCurrent();
        }
    }

    /// <summary>诊断类型</summary>
    public enum DiagnosticKind
    {
        Ping,
        Traceroute,
        Dns
    }

    /// <summary>网络诊断配置（只存一个小整数：上次用的次数）</summary>
    public class NetworkDiagnosticsConfig : ToolConfigBase
    {
        public int PingCount { get; set; }

        public override void ResetDefaults() { PingCount = 4; }

        protected override void LoadFromJson(string json)
        {
            PingCount = ExtractInt(json, "pingCount", 4);
            if (PingCount <= 0) PingCount = 4;
        }

        protected override string ToJson()
        {
            return "{\"pingCount\":" + PingCount + "}";
        }
    }
}
