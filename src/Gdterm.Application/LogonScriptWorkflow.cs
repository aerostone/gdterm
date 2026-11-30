using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Gdterm.Core.Models;
using Gdterm.Logging;
using Gdterm.Logging.Models;
using Gdterm.Terminal;

namespace Gdterm.ApplicationServices
{
    public sealed class LogonScriptWorkflow
    {
        private readonly IAuditLogger audit;
        private readonly Action<string, Exception> log;
        public LogonScriptWorkflow(IAuditLogger audit = null, Action<string, Exception> log = null) { this.audit = audit; this.log = log; }

        public async Task RunAsync(IEnumerable<LogonScript> scripts, ConnectionConfig config, ITerminalSession session,
            Func<string, Task<bool>> confirm, Func<bool> canContinue = null)
        {
            if (config == null || string.IsNullOrEmpty(config.Id) || session == null || !session.IsConnected || scripts == null) return;
            if (canContinue != null && !canContinue()) return;
            var selected = scripts.FirstOrDefault(s => s != null && s.Enabled && string.Equals(s.AssociatedConnectionId, config.Id, StringComparison.OrdinalIgnoreCase));
            if (selected?.Steps == null || selected.Steps.Count == 0) return;
            // Confirm and execute the same snapshot, even if the settings are edited while awaiting consent.
            var script = new LogonScript { Id = selected.Id, Name = selected.Name,
                Steps = selected.Steps.Where(s => s != null).Select(s => new LogonStep { Type = s.Type, Value = s.Value, TimeoutMs = s.TimeoutMs, Description = s.Description }).ToList() };
            try
            {
                var input = new StringBuilder();
                foreach (var step in script.Steps)
                    if (step.Type == LogonStepType.Send && !string.IsNullOrEmpty(step.Value)) input.Append(step.Value).Append('\n');
                if (input.Length > 0 && (confirm == null || !await confirm(input.ToString()))) return;
                if (!session.IsConnected || (canContinue != null && !canContinue())) return;
                using (var engine = new LogonScriptEngine())
                {
                    engine.Completed += (success, message) =>
                    {
                        if (!success && message != Gdterm.Core.L10n.T("脚本已取消"))
                            Report(config.Host, new InvalidOperationException(message));
                    };
                    await Task.Run(() => engine.ExecuteAsync(script, session, canContinue));
                }
            }
            catch (Exception exception) { Report(config.Host, exception); }
        }

        private void Report(string host, Exception exception)
        {
            try { log?.Invoke("LogonScriptWorkflow", exception); } catch { }
            try { audit?.LogSecurityEvent(SecurityEvent.ApplicationError, "logon script failed on " + host + ": " + exception.Message); } catch { }
        }
    }
}
