using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Gdterm.Security;
using Gdterm.Terminal;

namespace Gdterm.ApplicationServices
{
    /// <summary>
    /// 共用宏回放编排。宿主只提供危险命令确认和当前会话有效性，
    /// 不得自行绕过 CommandGate 直接把整批输入送进会话。
    /// </summary>
    public sealed class MacroWorkflow
    {
        public Task<bool> ReplayAsync(MacroRecorder macro, ITerminalSession session,
            Func<string, InputSource, Task<bool>> confirm,
            Func<bool> canSend, double speed, CancellationToken cancellationToken)
        {
            return ReplayAsync(macro, session, confirm, canSend, speed, cancellationToken, null);
        }

        public async Task<bool> ReplayAsync(MacroRecorder macro, ITerminalSession session,
            Func<string, InputSource, Task<bool>> confirm,
            Func<bool> canSend, double speed, CancellationToken cancellationToken, Action<string> inputSent)
        {
            if (macro == null) throw new ArgumentNullException("macro");
            if (session == null) throw new ArgumentNullException("session");
            MacroRecorder.ValidateSpeed(speed);
            cancellationToken.ThrowIfCancellationRequested();
            if (canSend != null && !canSend()) return false;
            if (!session.IsConnected) return false;

            var steps = macro.SnapshotSteps();
            MacroRecorder.ValidateSteps(steps);
            var replay = new StringBuilder();
            foreach (var step in steps)
                if (step.StepType == MacroStepType.Input && !string.IsNullOrEmpty(step.Input)) replay.Append(step.Input);
            if (replay.Length > 0 && (confirm == null ||
                !await confirm(replay.ToString(), InputSource.Macro))) return false;
            cancellationToken.ThrowIfCancellationRequested();
            if (!CanContinue(session, canSend)) return false;

            foreach (var step in steps)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await MacroRecorder.DelayAsync(step.DelayMs, speed, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (!CanContinue(session, canSend)) return false;
                if (step.StepType == MacroStepType.Input)
                {
                    session.SendInput(step.Input);
                    inputSent?.Invoke(step.Input);
                }
            }
            return true;
        }

        private static bool CanContinue(ITerminalSession session, Func<bool> canSend)
        {
            return session.IsConnected && !session.IsZmodemReceiving && (canSend == null || canSend());
        }
    }
}
