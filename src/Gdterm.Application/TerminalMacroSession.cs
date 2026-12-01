using System;
using System.Threading;
using System.Threading.Tasks;
using Gdterm.Core;
using Gdterm.Security;
using Gdterm.Terminal;

namespace Gdterm.ApplicationServices
{
    /// <summary>Input macro lifetime bound to one terminal, independent of its protocol and UI.</summary>
    public sealed class TerminalMacroSession : IDisposable
    {
        private readonly object sync = new object();
        private readonly ITerminalSession session;
        private readonly Func<string, InputSource, Task<bool>> confirm;
        private readonly Func<bool> canInteract;
        private readonly Action<string> inputSent;
        private MacroRecorder recorder = new MacroRecorder();
        private CancellationTokenSource replay;
        private bool disposed, suspended;

        public TerminalMacroSession(ITerminalSession session, Func<string, InputSource, Task<bool>> confirm,
            Func<bool> canInteract, Action<string> inputSent)
        {
            this.session = session ?? throw new ArgumentNullException(nameof(session));
            this.confirm = confirm;
            this.canInteract = canInteract ?? throw new ArgumentNullException(nameof(canInteract));
            this.inputSent = inputSent;
            session.Disconnected += Disconnected;
        }

        private bool Available { get { return !disposed && !suspended && canInteract() && session.IsConnected && !session.IsZmodemReceiving; } }
        public bool IsConnected { get { lock (sync) return Available; } }
        public bool IsRecording { get { lock (sync) return !disposed && recorder.IsRecording; } }
        public bool IsReplaying { get { lock (sync) return replay != null; } }
        public int StepCount { get { lock (sync) return recorder.StepCount; } }

        public void StartRecording()
        {
            lock (sync)
            {
                if (!Available || replay != null) throw new InvalidOperationException(L10n.T("当前终端未连接或正在回放。"));
                recorder.StartRecording();
            }
        }

        // Call only after a user input was successfully sent. Protocol replies
        // and macro replay use the separate inputSent observer, never this path.
        public void RecordInput(string input)
        {
            lock (sync) if (Available && replay == null) recorder.RecordInput(input);
        }

        public MacroRecorder StopRecording()
        {
            lock (sync)
            {
                if (disposed || !recorder.IsRecording) return null;
                recorder.StopRecording();
                var completed = recorder; recorder = new MacroRecorder();
                return completed;
            }
        }

        public async Task<bool> ReplayAsync(MacroRecorder macro, double speed, CancellationToken cancellation)
        {
            CancellationTokenSource current;
            lock (sync)
            {
                if (!Available || replay != null || recorder.IsRecording) return false;
                current = CancellationTokenSource.CreateLinkedTokenSource(cancellation); replay = current;
            }
            try
            {
                return await new MacroWorkflow().ReplayAsync(macro, session, confirm,
                    () => { lock (sync) return Available && replay == current; }, speed, current.Token, inputSent);
            }
            finally
            {
                lock (sync) { if (replay == current) replay = null; current.Dispose(); }
            }
        }

        public void Suspend()
        {
            lock (sync)
            {
                if (disposed) return;
                suspended = true;
                replay?.Cancel();
                recorder.Dispose(); recorder = new MacroRecorder();
            }
        }

        // Only permits a new operation; a cancelled replay's token remains cancelled.
        public void Resume() { lock (sync) if (!disposed) suspended = false; }
        private void Disconnected(object sender, EventArgs args) { Suspend(); }
        public void Dispose()
        {
            lock (sync)
            {
                if (disposed) return;
                disposed = true; session.Disconnected -= Disconnected;
                replay?.Cancel(); recorder.Dispose();
            }
        }
    }
}
