using System;
using System.Linq;
using System.Threading.Tasks;
using Gdterm.Security;
using Gdterm.UI.Services;

namespace Gdterm.Tests.Security
{
    public static class CommandPromptPolicyTests
    {
        public static void Run()
        {
            var gate = new CommandGate(new DangerousCommandDetector());
            Func<GateDecision, Task<DangerousCommandPrompt.Answer>> reject = d => Task.FromResult<DangerousCommandPrompt.Answer>(null);
            Assert.True(Check(gate, "pwd", reject), "safe command needs no dialog");
            Assert.True(!Check(gate, "rm -rf /", reject), "closing dialog rejects critical command");
            Assert.True(!Check(gate, "rm -rf /", d => { throw new Exception("dialog unavailable"); }), "failed UI rejects command");
            bool source = false;
            Assert.True(Check(gate, "rm -rf /", d => {
                source = d.Source == InputSource.Paste && d.ConfirmCount == 3;
                return Task.FromResult(new DangerousCommandPrompt.Answer { Confirmed = true,
                    SessionRules = d.Hits.Select(h => h.RuleId).ToList(),
                    PermanentRules = d.Hits.Select(h => h.RuleId).ToList() });
            }), "explicit confirmation permits critical command");
            Assert.True(source, "shared decision retains source and critical confirmation count");
            Assert.True(gate.Inspect("rm -rf /", InputSource.Paste).NeedsConfirm, "critical command cannot be exempted by an adapter");
            Assert.True(Check(gate, "rm -rf /tmp/example", d =>
                Task.FromResult(new DangerousCommandPrompt.Answer { Confirmed = true,
                    SessionRules = d.Hits.Select(h => h.RuleId).ToList() })), "non-critical rule can be confirmed and exempted");
            Assert.True(!gate.Inspect("rm -rf /tmp/next", InputSource.Paste).NeedsConfirm, "session exemption shared across entries");
        }

        private static bool Check(CommandGate gate, string text, Func<GateDecision, Task<DangerousCommandPrompt.Answer>> ask)
        {
            return DangerousCommandPrompt.ConfirmAsync(ask, _ => { }, null, gate, text, InputSource.Paste, null, "fixture")
                .GetAwaiter().GetResult();
        }
    }
}
