using System;
using System.Diagnostics;
using System.Threading;
using Gdterm.Tools.Models;
using Renci.SshNet;
using Gdterm.Core;

namespace Gdterm.Tools
{
    /// <summary>
    /// SSH.NET 适配器——唯一允许持有 SshClient 的 Tools 实现类。
    /// </summary>
    public sealed class SshNetRemoteSession : ISshRemoteSession
    {
        private readonly SshClient _client;
        private readonly CancellationToken cancellationToken;

        public SshNetRemoteSession(SshClient client, CancellationToken cancellationToken = default(CancellationToken))
        {
            _client = client;
            this.cancellationToken = cancellationToken;
        }

        /// <summary>从已有 SshClient 包装；client 为 null 时返回 null。</summary>
        internal static ISshRemoteSession Wrap(SshClient client)
        {
            return client == null ? null : new SshNetRemoteSession(client);
        }

        /// <summary>
        /// 从 ITerminalSession.TryGetSshClient() 的 object 桥接（finding-11）。
        /// 刻意不叫 Wrap：同名重载会让编译器去加载 Wrap(SshClient) 的签名，
        /// 从而把 Renci.SshNet 变成调用方的编译期依赖（CI 0.1.369 CS0012）。
        /// </summary>
        public static ISshRemoteSession FromClientObject(object client)
        {
            return Wrap(client as SshClient);
        }
        public static ISshRemoteSession FromClientObject(object client, CancellationToken cancellationToken)
        {
            return client is SshClient ssh ? new SshNetRemoteSession(ssh, cancellationToken) : null;
        }

        public bool IsConnected
        {
            get { return _client != null && _client.IsConnected; }
        }

        public RemoteCommandResult RunCommand(string command)
        {
            return RunCommand(command, 0);
        }

        public RemoteCommandResult RunCommand(string command, int timeoutSeconds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sw = Stopwatch.StartNew();
            if (_client == null || !_client.IsConnected)
            {
                sw.Stop();
                return new RemoteCommandResult
                {
                    Command = command,
                    ExitCode = -1,
                    Stderr = L10n.T("SSH 未连接"),
                    Duration = sw.Elapsed
                };
            }

            try
            {
                if (timeoutSeconds <= 0 && !cancellationToken.CanBeCanceled)
                {
                    using (var cmd = _client.RunCommand(command ?? ""))
                    {
                    sw.Stop();
                    return new RemoteCommandResult
                    {
                        Command = command,
                        // SSH.NET 2024: ExitStatus 为 int?
                        ExitCode = cmd.ExitStatus.HasValue ? cmd.ExitStatus.Value : -1,
                        Stdout = cmd.Result,
                        Stderr = cmd.Error,
                        Duration = sw.Elapsed
                    };
                    }
                }

                // 带超时执行：SSH.NET 同步 Execute 不响应 CommandTimeout，
                // 用 BeginExecute + WaitOne 超时后 CancelAsync 中断。
                var scoped = _client.CreateCommand(command ?? "");
                try
                {
                    var asyncResult = scoped.BeginExecute();
                    int timeout = timeoutSeconds > 0 ? checked(timeoutSeconds * 1000) : Timeout.Infinite;
                    int completed = WaitHandle.WaitAny(new[] { asyncResult.AsyncWaitHandle, cancellationToken.WaitHandle }, timeout);
                    if (completed != 0)
                    {
                        try { scoped.CancelAsync(); } catch { /* 中断失败不掩盖超时本身 */ }
                        cancellationToken.ThrowIfCancellationRequested();
                        sw.Stop();
                        return new RemoteCommandResult
                        {
                            Command = command,
                            ExitCode = -1,
                            Stderr = L10n.T("远端命令超时（") + timeoutSeconds + L10n.T(" 秒），已中断"),
                            Duration = sw.Elapsed
                        };
                    }
                    scoped.EndExecute(asyncResult);
                    sw.Stop();
                    return new RemoteCommandResult
                    {
                        Command = command,
                        ExitCode = scoped.ExitStatus.HasValue ? scoped.ExitStatus.Value : -1,
                        Stdout = scoped.Result,
                        Stderr = scoped.Error,
                        Duration = sw.Elapsed
                    };
                }
                finally
                {
                    try { scoped.Dispose(); } catch { /* 释放失败不影响返回 */ }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                sw.Stop();
                return new RemoteCommandResult
                {
                    Command = command,
                    ExitCode = -1,
                    Stderr = ex.Message,
                    Duration = sw.Elapsed
                };
            }
        }

        public IRemoteFileTransfer CreateFileTransfer()
        {
            if (_client == null) throw new InvalidOperationException(L10n.T("SSH 客户端为空"));
            cancellationToken.ThrowIfCancellationRequested();
            return new SshRemoteFileTransfer(_client, cancellationToken);
        }

        /// <summary>供仍需 SshClient 的遗留桥接（端口转发）。调用方不得 Dispose。</summary>
        internal SshClient UnderlyingClient { get { return _client; } }
    }
}
