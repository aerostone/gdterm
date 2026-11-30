using System;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Threading.Tasks;
using Gdterm.Logging;
using Gdterm.Logging.Models;
using Gdterm.Security;
using Gdterm.Core;

namespace Gdterm.UI.Services
{
    /// <summary>
    /// 危险命令确认的唯一 UI 出口。
    ///
    /// 2026-11 审计：判定的 4 个入口各写了一份 `Check → new Dialog → AddToWhitelist`，
    /// 于是每次改语义都要改 4 处，且粘贴/宏/键位/登录脚本 4 条路根本没接。
    /// 所有宿主共用判定、豁免落盘和审计；平台只提供确认回调。
    /// </summary>
    public static partial class DangerousCommandPrompt
    {
        /// <summary>日志里保留的命令长度上限（粘贴 20 行不该把审计日志撑爆）。</summary>
        private const int LogTextLimit = 400;

        /// <summary>
        /// 判定并（必要时）向用户确认。
        /// </summary>
        /// <param name="gate">命令闸门；null 视为未启用检测，直接放行</param>
        /// <param name="text">待发送文本（单行命令或多行整批）</param>
        /// <param name="source">入口来源，写进弹窗与审计</param>
        /// <param name="audit">审计记录器，可为 null</param>
        /// <param name="host">目标主机（审计用），可为 null</param>
        /// <returns>true = 允许发送；false = 用户取消或检测失败（fail-closed）</returns>
        public static async Task<bool> ConfirmAsync(
            Func<GateDecision, Task<Answer>> ask, Action<string> showError, Action<string, Exception> diagnostics,
            CommandGate gate,
            string text,
            InputSource source,
            IAuditLogger audit,
            string host)
        {
            if (gate == null) return true;
            if (string.IsNullOrWhiteSpace(text)) return true;

            GateDecision decision;
            try
            {
                decision = gate.Inspect(text, source);
            }
            catch (Exception ex)
            {
                // 判定本身炸了：不能“放过去”，否则任何构造出来的输入都能靠触发异常绕过闸门
                Log(audit, SecurityEvent.DangerousCommandBlocked,
                    "detector error via " + source + " on " + Describe(host) + ": " + ex.Message, diagnostics);
                showError(L10n.T("危险命令检测失败，已阻止发送该命令。\n") + ex.Message);
                return false;
            }

            if (decision.Error != null)
            {
                Log(audit, SecurityEvent.DangerousCommandBlocked,
                    "detector error via " + source + " on " + Describe(host) + ": " + decision.Error.Message, diagnostics);
                showError(L10n.T("危险命令检测失败，已阻止发送该命令。\n") + decision.Error.Message);
                return false;
            }

            if (!decision.NeedsConfirm)
            {
                if (decision.Exempted.Count > 0)
                {
                    Log(audit, SecurityEvent.DangerousCommandWhitelisted,
                        "session-exempt rules [" + string.Join(",", decision.Exempted.Select(h => h.RuleId).Distinct()) +
                        "] via " + source + " on " + Describe(host) + ": " + Summarize(decision.Text), diagnostics);
                }
                return true;
            }

            bool confirmed;
            var ruleIds = decision.Hits.Select(h => h.RuleId).Where(id => !string.IsNullOrEmpty(id))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            try
            {
                var answer = await ask(decision);
                confirmed = answer != null && answer.Confirmed;
                if (confirmed && decision.HighestLevel != Gdterm.Core.Models.DangerLevel.Critical)
                {
                    if (answer.SessionRules != null) ApplySessionExemption(gate, answer.SessionRules.Intersect(ruleIds, StringComparer.OrdinalIgnoreCase).ToList(), audit, host, diagnostics);
                    if (answer.PermanentRules != null) ApplyPermanentExemption(gate, answer.PermanentRules.Intersect(ruleIds, StringComparer.OrdinalIgnoreCase).ToList(), audit, host, diagnostics);
                }
            }
            catch (Exception ex)
            {
                Log(audit, SecurityEvent.DangerousCommandBlocked,
                    "dialog failed via " + source + " on " + Describe(host) + ": " + ex.Message, diagnostics);
                return false;
            }

            if (!confirmed)
            {
                Log(audit, SecurityEvent.DangerousCommandBlocked,
                    "declined via " + source + " on " + Describe(host) +
                    " rules [" + string.Join(",", ruleIds) + "]: " + Summarize(decision.Text), diagnostics);
                return false;
            }

            // 确认执行也要留痕：事后追“这条 rm -rf 是谁在哪天点过去的”，只有 Blocked 日志是查不出来的
            Log(audit, SecurityEvent.DangerousCommandConfirmed,
                "confirmed via " + source + " on " + Describe(host) +
                " rules [" + string.Join(",", ruleIds) + "] lines " +
                decision.Hits.Count + "/" + decision.LineCount + ": " + Summarize(decision.Text), diagnostics);
            return true;
        }

        private static void ApplySessionExemption(CommandGate gate, System.Collections.Generic.IReadOnlyList<string> ruleIds,
            IAuditLogger audit, string host, Action<string, Exception> diagnostics)
        {
            foreach (var id in ruleIds) gate.ExemptRuleForSession(id);
            if (ruleIds.Count == 0) return;
            Log(audit, SecurityEvent.DangerousCommandWhitelisted,
                "session-exempt rules [" + string.Join(",", ruleIds) + "] on " + Describe(host), diagnostics);
        }

        private static void ApplyPermanentExemption(CommandGate gate, System.Collections.Generic.IReadOnlyList<string> ruleIds,
            IAuditLogger audit, string host, Action<string, Exception> diagnostics)
        {
            if (gate.Detector == null) return;
            foreach (var id in ruleIds)
            {
                try { gate.Detector.AddRuleToWhitelist(id); }
                catch (Exception ex) { diagnostics?.Invoke("DangerousCommandPrompt.Whitelist", ex); }
            }
            if (ruleIds.Count == 0) return;
            Log(audit, SecurityEvent.DangerousCommandWhitelisted,
                "permanent-exempt rules [" + string.Join(",", ruleIds) + "] on " + Describe(host) +
                (string.IsNullOrEmpty(gate.Detector.LastSaveError) ? "" : " (save failed: " + gate.Detector.LastSaveError + ")"), diagnostics);
        }

        /// <summary>审计/弹窗里的命令摘要：多行折叠成一行并截断。</summary>
        public static string Summarize(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var oneLine = new StringBuilder();
            foreach (var ch in text)
            {
                if (ch == '\r') continue;
                oneLine.Append(ch == '\n' ? '⏎' : ch);
                if (oneLine.Length >= LogTextLimit) { oneLine.Append("…"); break; }
            }
            return oneLine.ToString();
        }

        private static string Describe(string host)
        {
            return string.IsNullOrEmpty(host) ? "?" : host;
        }

        private static void Log(IAuditLogger audit, SecurityEvent evt, string detail, Action<string, Exception> diagnostics)
        {
            if (audit == null) return;
            try { audit.LogSecurityEvent(evt, detail); }
            catch (Exception ex) { diagnostics?.Invoke("DangerousCommandPrompt.Log", ex); }
        }

        public sealed class Answer
        {
            public bool Confirmed;
            public IReadOnlyList<string> SessionRules;
            public IReadOnlyList<string> PermanentRules;
        }
    }
}
