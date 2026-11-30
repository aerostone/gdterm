using System;
using System.Diagnostics;
using System.Text;
using System.Threading.Tasks;
using System.Threading;
using System.IO;
using Gdterm.Core;
using Gdterm.Core.Security;
using Gdterm.Tools.Models;

namespace Gdterm.Tools.Modules
{
    /// <summary>
    /// 时间同步工具——本地+远程NTP时间同步
    /// </summary>
    public class TimeSyncTool : IRemoteToolModule
    {
        private ISshRemoteSession _session;
        private TimeSyncConfig _config;

        public string ToolId { get { return "time-sync"; } }
        public string DisplayName { get { return L10n.T("时间同步"); } }
        public string Description { get { return L10n.T("本地和远程NTP时间同步"); } }
        public string Category { get { return L10n.T("系统"); } }
        public bool HasRemoteSession { get { return _session != null && _session.IsConnected; } }

        public event EventHandler<string> OutputReceived;

        public TimeSyncTool()
        {
            _config = new TimeSyncConfig();
        }

        public void SetSshSession(ISshRemoteSession session) { _session = session; }
        public void ClearSshSession() { _session = null; }
        public void LoadConfig() { _config.LoadFromFile(); }
        public void SaveConfig() { _config.SaveToFile(); }

        /// <summary>同步本地时间</summary>
        public RemoteCommandResult SyncLocalTime(string ntpServer, CancellationToken cancellationToken = default(CancellationToken))
        {
            // SEC-01: NTP 服务器白名单
            try
            {
                ntpServer = ShellArgument.ValidateNtpServer(ntpServer);
            }
            catch (ArgumentException ex)
            {
                return new RemoteCommandResult { Command = "w32tm", ExitCode = -1, Stderr = ex.Message };
            }
            OnOutput(L10n.T("本地同步: ") + ntpServer);
            if (Environment.OSVersion.Platform == PlatformID.Win32NT)
            {
                var configure = LocalToolProcess.Run("w32tm", new[] { "/config", "/manualpeerlist:" + ntpServer, "/syncfromflags:manual", "/update" }, cancellationToken);
                if (!configure.IsSuccess) return configure;
                return LocalToolProcess.Run("w32tm", new[] { "/resync" }, cancellationToken);
            }
            if (File.Exists("/System/Library/CoreServices/SystemVersion.plist"))
                return LocalToolProcess.Run("sntp", new[] { "-sS", ntpServer }, cancellationToken);
            if (NetworkDiagnosticsTool.CommandExists("ntpdate"))
                return LocalToolProcess.Run("ntpdate", new[] { ntpServer }, cancellationToken);
            if (NetworkDiagnosticsTool.CommandExists("chronyd"))
                return LocalToolProcess.Run("chronyd", new[] { "-q", "server " + ntpServer + " iburst" }, cancellationToken);
            return new RemoteCommandResult { Command = "local-time-sync", ExitCode = -1,
                Stderr = L10n.T("需要 ntpdate 或 chronyd，且同步时间需要系统权限。") };
        }

        /// <summary>查询本地时间状态</summary>
        public RemoteCommandResult QueryLocalTime(CancellationToken cancellationToken = default(CancellationToken))
        {
            return Environment.OSVersion.Platform == PlatformID.Win32NT
                ? LocalToolProcess.Run("w32tm", new[] { "/query", "/status" }, cancellationToken)
                : LocalToolProcess.Run("date", new[] { "+%Y-%m-%d %H:%M:%S %Z" }, cancellationToken);
        }

        /// <summary>同步远程时间</summary>
        public RemoteCommandResult SyncRemoteTime(string ntpServer)
        {
            if (!HasRemoteSession)
                return new RemoteCommandResult { Command = "remote-time", ExitCode = -1, Stderr = L10n.T("未连接远程SSH") };
            // SEC-01: NTP 服务器白名单 + shell 引号
            try
            {
                ntpServer = ShellArgument.ValidateNtpServer(ntpServer);
            }
            catch (ArgumentException ex)
            {
                return new RemoteCommandResult { Command = "remote-time", ExitCode = -1, Stderr = ex.Message };
            }

            var sw = Stopwatch.StartNew();
            var sb = new StringBuilder();
            int exitCode = -1;

            try
            {
                // 获取同步前时间
                var beforeResult = ExecuteRemote("date '+%Y-%m-%d %H:%M:%S' && timedatectl status 2>/dev/null | grep -i 'synchronized\\|NTP'");
                sb.AppendLine(L10n.T("=== 同步前 ===")).AppendLine(beforeResult.Stdout);

                // 检测并执行时间同步——ntpServer 已用 ShellQuote 包裹为 POSIX 安全单引号
                var syncResult = ExecuteRemote(
                    "if command -v ntpdate >/dev/null 2>&1; then ntpdate " + ShellArgument.ShellQuote(ntpServer) +
                    "; elif command -v chronyd >/dev/null 2>&1; then chronyd -q " + ShellArgument.ShellQuote("server " + ntpServer + " iburst") +
                    "; elif command -v sntp >/dev/null 2>&1; then sntp -sS " + ShellArgument.ShellQuote(ntpServer) +
                    "; else printf '%s\\n' 'ntpdate/chronyd/sntp required' >&2; exit 69; fi");
                sb.AppendLine(syncResult.Stdout).AppendLine(syncResult.Stderr);
                exitCode = syncResult.ExitCode;

                // 获取同步后时间
                var afterResult = ExecuteRemote("date '+%Y-%m-%d %H:%M:%S'");
                sb.AppendLine(L10n.T("=== 同步后 ===")).AppendLine(afterResult.Stdout);
                sb.AppendLine(L10n.T("=== NTP服务器 ===")).AppendLine(ntpServer);

                OnOutput(L10n.T("远程时间同步") + (syncResult.ExitCode == 0 ? L10n.T("成功") : L10n.T("尝试完成")));
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                exitCode = -1;
                sb.AppendLine(L10n.T("异常: ") + ex.Message);
            }

            sw.Stop();
            return new RemoteCommandResult { Command = "remote-time-sync", ExitCode = exitCode, Stdout = sb.ToString(), Duration = sw.Elapsed };
        }

        /// <summary>查询远程时间状态</summary>
        public RemoteCommandResult QueryRemoteTime()
        {
            if (!HasRemoteSession)
                return new RemoteCommandResult { Command = "remote-time-query", ExitCode = -1, Stderr = L10n.T("未连接远程SSH") };

            return ExecuteRemote("date '+%Y-%m-%d %H:%M:%S %Z' || exit; " +
                "if command -v timedatectl >/dev/null 2>&1; then timedatectl status 2>&1 || true; fi; " +
                "if command -v chronyc >/dev/null 2>&1; then chronyc tracking 2>&1 || true; fi; " +
                "if command -v ntpstat >/dev/null 2>&1; then ntpstat 2>&1 || true; fi; true");
        }

        private RemoteCommandResult ExecuteRemote(string command)
        {
            if (_session == null)
                return new RemoteCommandResult { Command = command, ExitCode = -1, Stderr = L10n.T("SSH 未连接") };
            return _session.RunCommand(command);
        }

        private void OnOutput(string msg) { OutputReceived?.Invoke(this, msg); }

        public void Dispose() { _session = null; }
    }

    /// <summary>时间同步配置</summary>
    public class TimeSyncConfig : ToolConfigBase
    {
        public string[] NtpServers { get; set; }

        public override void ResetDefaults()
        {
            NtpServers = new[] { "ntp.aliyun.com", "cn.pool.ntp.org", "time.windows.com" };
        }

        protected override void LoadFromJson(string json)
        {
            NtpServers = ExtractStringList(json, "ntpServers").ToArray();
            if (NtpServers.Length == 0) ResetDefaults();
        }

        protected override string ToJson()
        {
            var sb = new StringBuilder();
            sb.Append("{\"ntpServers\":[");
            for (int i = 0; i < NtpServers.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append('"').Append(Esc(NtpServers[i])).Append('"');
            }
            sb.Append("]}");
            return sb.ToString();
        }
    }
}
