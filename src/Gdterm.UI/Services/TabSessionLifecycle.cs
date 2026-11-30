using Gdterm.ApplicationServices;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Forms;
using Gdterm.Core.Models;
using Gdterm.Logging;
using Gdterm.Logging.Models;
using Gdterm.Terminal;
using Gdterm.Tunnel;
using Gdterm.UI.Controls;
using TerminalControl = Gdterm.UI.Controls.TerminalControl;
using Gdterm.Connections;
using Gdterm.UI.Diagnostics;

namespace Gdterm.UI.Services
{
    /// <summary>
    /// 标签会话生命周期辅助——登录脚本、健康监控、隧道最后用户关闭（finding-10）。
    /// TabContainer 仍持有 TabSession 字典与 UI 控件，业务策略集中到此处。
    /// </summary>
    public sealed class TabSessionLifecycle
    {
        private readonly IAuditLogger _auditLogger;
        private readonly AutoReconnectWatchdog _reconnectWatchdog;
        private LogonScriptStore _logonScriptStore;
        private readonly Func<bool> _canRunLogonScripts;

        public TabSessionLifecycle(
            IAuditLogger auditLogger,
            AutoReconnectWatchdog reconnectWatchdog, Func<bool> canRunLogonScripts = null)
        {
            _auditLogger = auditLogger;
            _reconnectWatchdog = reconnectWatchdog;
            _canRunLogonScripts = canRunLogonScripts;
        }

        public async void TryRunLogonScript(TerminalControl terminal, ConnectionConfig config)
        {
            if (terminal == null || config == null) return;
            try
            {
                if (_logonScriptStore == null)
                    _logonScriptStore = new LogonScriptStore(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data", "config", "logon-scripts.json"));
                var session = terminal.Session;
                await new LogonScriptWorkflow(_auditLogger, DiagLog.Swallowed).RunAsync(_logonScriptStore.Load(), config, session,
                    text => Task.FromResult(ReferenceEquals(terminal.Session, session) && DangerousCommandPrompt.Confirm(
                        terminal.FindForm(), terminal.Gate, text, Gdterm.Security.InputSource.LogonScript, _auditLogger, config.Host)),
                    () => !terminal.IsDisposed && ReferenceEquals(terminal.Session, session) && (_canRunLogonScripts == null || _canRunLogonScripts()));
            }
            catch (Exception ex) { DiagLog.Swallowed("TabSessionLifecycle.LogonScript", ex); }
        }

        /// <summary>
        /// 为会话挂健康监控与自动重连 Watch。
        /// onLost 可选，默认 NotifyConnectionLost(sessionId)。
        /// </summary>
        public ConnectionHealthMonitor WireHealthAndReconnect(
            string sessionId,
            ITerminalSession session,
            ConnectionHealthMonitor previous,
            Action<string> onLost = null)
        {
            if (session == null) return null;
            try { previous?.Dispose(); } catch (System.Exception exSwallowed) { try { DiagLog.Swallowed("TabSessionLifecycle", exSwallowed); } catch { } }

            var monitor = new ConnectionHealthMonitor(session)
            {
                MaxHistoryEntries = 120,
                IsPaused = false
            };
            monitor.ConnectionLost += host =>
            {
                if (onLost != null) onLost(sessionId);
                else _reconnectWatchdog?.NotifyConnectionLost(sessionId);
            };
            // go-live P1-05：会话层断开事件驱动健康/看门狗，不单靠 5s 轮询
            try
            {
                session.Disconnected += (s, e) =>
                {
                    try
                    {
                        try { DiagLog.Info("TabSessionLifecycle", "session disconnected id=" + sessionId); } catch { }
                        if (onLost != null) onLost(sessionId);
                        else _reconnectWatchdog?.NotifyConnectionLost(sessionId);
                    }
                    catch (System.Exception exSwallowed) { try { DiagLog.Swallowed("TabSessionLifecycle", exSwallowed); } catch { } }
                };
            }
            catch (System.Exception exSwallowed) { try { DiagLog.Swallowed("TabSessionLifecycle", exSwallowed); } catch { } }
            monitor.Start(5000);
            _reconnectWatchdog?.Watch(sessionId, session);
            return monitor;
        }

        /// <summary>重连成功后重新武装健康监控（P0-02）。</summary>
        public static void MarkReconnected(ConnectionHealthMonitor monitor)
        {
            try { monitor?.RecordReconnect(); } catch (System.Exception exSwallowed) { try { DiagLog.Swallowed("TabSessionLifecycle", exSwallowed); } catch { } }
        }

        /// <summary>锁屏解锁后重新武装所有监控（P1-03）。</summary>
        public static void RearmMonitor(ConnectionHealthMonitor monitor)
        {
            try { monitor?.Rearm(); } catch (System.Exception exSwallowed) { try { DiagLog.Swallowed("TabSessionLifecycle", exSwallowed); } catch { } }
        }

        /// <summary>
        /// 若 connectionId 已无其他标签使用，则关闭隧道。
        /// remainingConnectionIds 为关闭当前标签后仍存活的连接 Id 集合。
        /// </summary>
        public void CloseTunnelIfLastUser(
            ITunnelManager tunnelManager,
            string connectionId,
            IEnumerable<string> remainingConnectionIds)
        {
            if (tunnelManager == null || string.IsNullOrEmpty(connectionId)) return;
            var stillUsing = false;
            if (remainingConnectionIds != null)
            {
                foreach (var id in remainingConnectionIds)
                {
                    if (id == connectionId)
                    {
                        stillUsing = true;
                        break;
                    }
                }
            }
            if (stillUsing) return;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                tunnelManager.CloseAsync(connectionId).GetAwaiter().GetResult();
            }
            catch (Exception ex) { DiagLog.Swallowed("TabSessionLifecycle.CloseTunnel", ex); }
            finally
            {
                sw.Stop();
                // 慢清理观测（A3）：>2s 说明同步 Dispose 卡在远端超时——为"是否改异步(案B)"提供实证
                if (sw.ElapsedMilliseconds > 2000)
                    DiagLog.Info("TabSessionLifecycle", "slow tunnel close conn=" + connectionId + " " + sw.ElapsedMilliseconds + "ms");
            }
        }

        public void LogConnectionClose(string connectionId, string host, string protocol)
        {
            try
            {
                _auditLogger?.LogConnection(connectionId, host, protocol, ConnectionAction.Close);
            }
            catch (System.Exception exSwallowed) { try { DiagLog.Swallowed("TabSessionLifecycle", exSwallowed); } catch { } }
        }
    }
}
