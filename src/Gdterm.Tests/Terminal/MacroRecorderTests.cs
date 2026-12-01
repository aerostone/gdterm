using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Gdterm.Core.Models;
using Gdterm.Terminal;
using Gdterm.Terminal.Models;
using Gdterm.ApplicationServices;
using Gdterm.Security;

namespace Gdterm.Tests.Terminal
{
    /// <summary>
    /// MacroRecorder 单测：录制步数/Delay/Save-Load roundtrip/回放序列（Fake 会话，零连接）。
    /// </summary>
    public static class MacroRecorderTests
    {
        private sealed class FakeSession : ITerminalSession
        {
            public readonly List<string> Inputs = new List<string>();
            public string ConnectionId { get { return "fake"; } }
            public string Hostname { get { return "fake"; } }
            public string OsType { get { return "Linux"; } }
            public bool Connected = true;
            public bool Receiving;
            public Action Sent;
            public bool FailSend;
            public bool IsConnected { get { return Connected; } }
            public void Connect(ConnectionConfig c, CredentialPayload p, int rows, int cols) { }
            public void ConnectViaTunnel(ConnectionConfig c, CredentialPayload p, TunnelEndpoint t, int rows, int cols) { }
            public IList<string> GetRecentOutput(int n) { return new List<string>(); }
            public string GetSelection() { return ""; }
            public void SendInput(string text) { if (FailSend) throw new IOException("send failed"); Inputs.Add(text); Sent?.Invoke(); }
            public void SendBytes(byte[] data) { Inputs.Add(System.Text.Encoding.UTF8.GetString(data)); }
            public void Resize(int cols, int rows) { }
            public bool IsZmodemReceiving { get { return Receiving; } }
            public void StartZmodemReceive(string d) { throw new NotSupportedException(); }
            public event EventHandler<TerminalOutputEventArgs> OutputReceived { add { } remove { } }
            public event EventHandler Disconnected;
            public void Disconnect() { Connected = false; Disconnected?.Invoke(this, EventArgs.Empty); }
            public object TryGetSshClient() { return null; }
            public void Dispose() { }
        }

        public static void Run()
        {
            RecordSteps();
            SaveLoadRoundtrip();
            ReplaySequence();
            ReplayWorkflowGate();
            CorruptLoadKeepsCurrentMacro();
            RejectMalformedSteps();
            ReplaySnapshotAndCancellation().GetAwaiter().GetResult();
            SaveReplacementAndFailureCleanup();
            MacroSessionLifecycle().GetAwaiter().GetResult();
        }

        private static async Task MacroSessionLifecycle()
        {
            var target = new FakeSession();
            var observed = new List<string>();
            bool access = true;
            using (var controller = new TerminalMacroSession(target, (text, source) => {
                Assert.Equal(InputSource.Macro, source, "macro-session-confirm-source");
                return Task.FromResult(true);
            }, () => access, observed.Add))
            {
                controller.StartRecording(); controller.RecordInput("first\r");
                using (var macro = controller.StopRecording())
                {
                    Assert.Equal("first\r", macro.GetReplayText(), "macro-session-recorded-success-input");
                    Assert.Equal(false, controller.IsRecording, "macro-session-stop-recording");
                    Assert.Equal(true, await controller.ReplayAsync(macro, 4, CancellationToken.None), "macro-session-replay");
                    Assert.Equal("first\r", string.Join("", target.Inputs), "macro-session-fixed-target");
                    Assert.Equal("first\r", string.Join("", observed), "macro-session-success-observer");
                    Assert.Equal(false, controller.IsReplaying, "macro-session-replay-finished");
                    target.FailSend = true;
                    bool failed = false;
                    try { await controller.ReplayAsync(macro, 1, CancellationToken.None); } catch (IOException) { failed = true; }
                    Assert.Equal(true, failed, "macro-session-send-failure-visible");
                    Assert.Equal(1, observed.Count, "macro-session-failed-send-not-observed");
                    target.FailSend = false;
                }
                controller.StartRecording(); controller.RecordInput("discard");
                controller.Suspend(); controller.Resume();
                Assert.Equal(false, controller.IsRecording, "macro-session-lock-does-not-resume-recording");
                Assert.Equal(0, controller.StepCount, "macro-session-lock-clears-secret-input");
                access = false;
                bool denied = false;
                try { controller.StartRecording(); } catch (InvalidOperationException) { denied = true; }
                Assert.Equal(true, denied, "macro-session-locked-record-denied");
                access = true; controller.StartRecording(); target.Disconnect();
                Assert.Equal(false, controller.IsRecording, "macro-session-disconnect-stops-recording");
                Assert.Equal(0, controller.StepCount, "macro-session-disconnect-discards");
            }
            target = new FakeSession();
            var prompt = new TaskCompletionSource<bool>();
            using (var macro = new MacroRecorder())
            using (var controller = new TerminalMacroSession(target, (_, source) => prompt.Task, () => true, null))
            {
                macro.StartRecording(); macro.RecordInput("must-not-send\r"); macro.StopRecording();
                var running = controller.ReplayAsync(macro, 1, CancellationToken.None);
                Assert.Equal(true, controller.IsReplaying, "macro-session-pending-confirmation-busy");
                Assert.Equal(false, await controller.ReplayAsync(macro, 1, CancellationToken.None), "macro-session-concurrent-replay-denied");
                controller.Suspend(); controller.Resume(); prompt.SetResult(true);
                bool canceled = false;
                try { await running; } catch (OperationCanceledException) { canceled = true; }
                Assert.Equal(true, canceled, "macro-session-fast-unlock-cannot-revive-replay");
                Assert.Equal(0, target.Inputs.Count, "macro-session-stale-confirmation-zero-send");
            }
            foreach (var reason in new[] { "cancel", "lock", "disconnect", "dispose", "transfer" })
            {
                string path = Path.GetTempFileName();
                try
                {
                    File.WriteAllText(path, "{\"version\":1,\"steps\":[{\"delay\":0,\"type\":0,\"input\":\"first\"},{\"delay\":800,\"type\":0,\"input\":\"forbidden\"}]}");
                    target = new FakeSession();
                    using (var cancel = new CancellationTokenSource())
                    using (var macro = MacroRecorder.FromFile(path))
                    using (var controller = new TerminalMacroSession(target, (_, source) => Task.FromResult(true), () => true, null))
                    {
                        target.Sent = () => {
                            if (reason == "cancel") cancel.Cancel();
                            else if (reason == "lock") { controller.Suspend(); controller.Resume(); }
                            else if (reason == "disconnect") target.Disconnect();
                            else if (reason == "dispose") controller.Dispose();
                            else target.Receiving = true;
                        };
                        try { await controller.ReplayAsync(macro, 1, cancel.Token); } catch (OperationCanceledException) { }
                        Assert.Equal("first", string.Join("", target.Inputs), "macro-session-no-delayed-input-" + reason);
                        Assert.Equal(false, controller.IsReplaying, "macro-session-no-stale-busy-" + reason);
                    }
                }
                finally { File.Delete(path); }
            }
        }

        private static void RecordSteps()
        {
            var rec = new MacroRecorder();
            Assert.Equal(false, rec.IsRecording, "macro-not-rec");
            rec.StartRecording();
            Assert.Equal(true, rec.IsRecording, "macro-is-rec");
            rec.RecordInput("l");
            rec.RecordInput("s");
            Assert.Equal(2, rec.StepCount, "macro-steps");
            rec.StopRecording();
            Assert.Equal(false, rec.IsRecording, "macro-stopped");
            Assert.True(rec.Duration.TotalMilliseconds >= 0, "macro-dur");
        }

        private static void SaveLoadRoundtrip()
        {
            var tmp = Path.Combine(Path.GetTempPath(), "gdterm_macrotest_" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                var rec = new MacroRecorder();
                rec.StartRecording();
                rec.RecordInput("ls -la ] [ { }\n");
                rec.RecordInput("\x1b[A");
                rec.StopRecording();
                rec.SaveToFile(tmp);
                var back = MacroRecorder.FromFile(tmp);
                Assert.Equal(2, back.StepCount, "macro-rt-steps");
                Assert.Equal("ls -la ] [ { }\n\x1b[A", back.GetReplayText(), "macro-bracket-roundtrip");
                Assert.Equal((long)rec.Duration.TotalMilliseconds, (long)back.Duration.TotalMilliseconds, "macro-duration-roundtrip");
            }
            finally { try { File.Delete(tmp); } catch { } }
        }

        private static void ReplaySequence()
        {
            var rec = new MacroRecorder();
            rec.StartRecording();
            rec.RecordInput("echo hi");
            rec.RecordInput("\r");
            rec.StopRecording();
            var fake = new FakeSession();
            rec.ReplayAsync(fake, 1000.0, CancellationToken.None).GetAwaiter().GetResult();
            Assert.Equal(2, fake.Inputs.Count, "macro-replay-count");
            Assert.Equal("echo hi", fake.Inputs[0], "macro-replay-0");
            Assert.Equal("\r", fake.Inputs[1], "macro-replay-1");
        }

        private static void ReplayWorkflowGate()
        {
            var rec = new MacroRecorder();
            rec.StartRecording(); rec.RecordInput("rm -rf /tmp/example"); rec.RecordInput("\r"); rec.StopRecording();
            var denied = new FakeSession();
            InputSource source = InputSource.Keyboard;
            string inspected = null;
            bool accepted = new MacroWorkflow().ReplayAsync(rec, denied,
                (text, inputSource) => { inspected = text; source = inputSource; return System.Threading.Tasks.Task.FromResult(false); },
                () => true, 1.0, CancellationToken.None).GetAwaiter().GetResult();
            Assert.Equal(false, accepted, "macro-workflow-denied");
            Assert.Equal(0, denied.Inputs.Count, "macro-workflow-no-send-on-deny");
            Assert.Equal("rm -rf /tmp/example\r", inspected, "macro-workflow-full-preflight");
            Assert.Equal(InputSource.Macro, source, "macro-workflow-source");

            var interrupted = new FakeSession();
            accepted = new MacroWorkflow().ReplayAsync(rec, interrupted,
                (text, inputSource) => System.Threading.Tasks.Task.FromResult(true),
                () => interrupted.Inputs.Count == 0, 1000.0, CancellationToken.None).GetAwaiter().GetResult();
            Assert.Equal(false, accepted, "macro-workflow-stops-on-session-invalid");
            Assert.Equal(1, interrupted.Inputs.Count, "macro-workflow-no-following-step");

            bool invalidSpeedRejected = false;
            try
            {
                new MacroWorkflow().ReplayAsync(rec, new FakeSession(), (text, inputSource) =>
                    System.Threading.Tasks.Task.FromResult(true), () => true, double.NaN, CancellationToken.None).GetAwaiter().GetResult();
            }
            catch (ArgumentOutOfRangeException) { invalidSpeedRejected = true; }
            Assert.True(invalidSpeedRejected, "macro-workflow-invalid-speed");
        }

        private static void CorruptLoadKeepsCurrentMacro()
        {
            var tmp = Path.Combine(Path.GetTempPath(), "gdterm_macro_bad_" + Guid.NewGuid().ToString("N") + ".json");
            var rec = new MacroRecorder(); rec.StartRecording(); rec.RecordInput("preserve"); rec.StopRecording();
            try
            {
                File.WriteAllText(tmp, "{\"version\":1,\"steps\":[{\"delay\":-1,\"type\":0,\"input\":\"bad\"}]}");
                bool rejected = false;
                try { rec.LoadFromFile(tmp); } catch (InvalidDataException) { rejected = true; }
                Assert.True(rejected, "macro-corrupt-rejected");
                Assert.Equal("preserve", rec.GetReplayText(), "macro-corrupt-load-preserves-recording");
            }
            finally { try { File.Delete(tmp); } catch { } }
        }

        private static void RejectMalformedSteps()
        {
            string path = Path.Combine(Path.GetTempPath(), "gdterm-macro-malformed-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                foreach (string content in new[] {
                    "{\"version\":1,\"steps\":[42]}",
                    "{\"version\":1,\"steps\":[{\"delay\":0.5,\"type\":0,\"input\":\"a\"}]}",
                    "{\"version\":4294967297,\"steps\":[]}",
                    "{\"version\":1,\"steps\":\"pretend [ ]\"}",
                    "{\"version\":1,\"version\":1,\"steps\":[]}",
                    "{\"version\":1,\"steps\":[null]}",
                    "{\"version\":1,\"duration\":-1,\"steps\":[]}",
                    "{\"version\":1,\"steps\":[{\"delay\":0,\"type\":0}]}",
                    "{\"version\":1,\"steps\":[{\"delay\":0,\"type\":99,\"input\":\"a\"}]}",
                    "{\"version\":1,\"steps\":[{\"delay\":0,\"input\":\"a\"}]}",
                    "{\"version\":1,\"steps\":[{\"delay\":0,\"type\":0,\"input\":\"a\"}"
                })
                {
                    File.WriteAllText(path, content);
                    bool rejected = false;
                    try { using (var macro = MacroRecorder.FromFile(path)) { } }
                    catch (InvalidDataException) { rejected = true; }
                    Assert.True(rejected, "macro-malformed-steps-rejected: " + content);
                }
            }
            finally { File.Delete(path); }
        }

        private static async Task ReplaySnapshotAndCancellation()
        {
            using (var rec = new MacroRecorder())
            {
                rec.StartRecording(); rec.RecordInput("original"); rec.RecordInput("\r"); rec.StopRecording();
                var flow = new MacroWorkflow(); var target = new FakeSession();
                var permission = new TaskCompletionSource<bool>();
                string inspected = null;
                var playing = flow.ReplayAsync(rec, target, (text, source) => { inspected = text; return permission.Task; }, () => true, 1000, CancellationToken.None);
                rec.StartRecording(); rec.RecordInput("changed"); rec.StopRecording();
                permission.SetResult(true);
                Assert.True(await playing, "macro-snapshot-completed");
                Assert.Equal(inspected, string.Concat(target.Inputs), "macro-executes-exactly-inspected-snapshot");

                target = new FakeSession();
                Assert.Equal(false, await flow.ReplayAsync(rec, target, null, () => true, 1, CancellationToken.None), "macro-no-gate-fails-closed");
                Assert.Equal(0, target.Inputs.Count, "macro-no-gate-zero-send");
                bool unlocked = true;
                Assert.Equal(false, await flow.ReplayAsync(rec, target, (t, s) => { unlocked = false; return Task.FromResult(true); }, () => unlocked, 1, CancellationToken.None), "macro-lock-during-confirm");
                Assert.Equal(0, target.Inputs.Count, "macro-lock-during-confirm-zero-send");
                foreach (double speed in new[] { 0.0, -1.0, double.PositiveInfinity, double.NegativeInfinity })
                {
                    bool rejected = false;
                    try { await flow.ReplayAsync(rec, target, (t, s) => Task.FromResult(true), () => true, speed, CancellationToken.None); }
                    catch (ArgumentOutOfRangeException) { rejected = true; }
                    Assert.True(rejected, "macro-reject-speed-" + speed);
                }
                using (var cancel = new CancellationTokenSource())
                {
                    cancel.Cancel(); bool inspectedCanceled = false, canceled = false;
                    try { await flow.ReplayAsync(rec, target, (t, s) => { inspectedCanceled = true; return Task.FromResult(true); }, () => true, 1, cancel.Token); }
                    catch (OperationCanceledException) { canceled = true; }
                    Assert.True(canceled && !inspectedCanceled, "macro-cancel-before-confirm");
                }
                using (var cancel = new CancellationTokenSource())
                {
                    bool canceled = false;
                    try { await flow.ReplayAsync(rec, target, (t, s) => { cancel.Cancel(); return Task.FromResult(true); }, () => true, 1, cancel.Token); }
                    catch (OperationCanceledException) { canceled = true; }
                    Assert.True(canceled && target.Inputs.Count == 0, "macro-cancel-during-confirm-zero-send");
                }
            }
            string path = Path.Combine(Path.GetTempPath(), "macro-delayed-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                File.WriteAllText(path, "{\"version\":1,\"steps\":[{\"delay\":0,\"type\":0,\"input\":\"first\"},{\"delay\":500,\"type\":0,\"input\":\"last\"}]}");
                using (var rec = MacroRecorder.FromFile(path))
                {
                    foreach (bool disconnect in new[] { true, false })
                    {
                        var target = new FakeSession();
                        target.Sent = () => { if (disconnect) target.Connected = false; else target.Receiving = true; };
                        Assert.Equal(false, await new MacroWorkflow().ReplayAsync(rec, target, (t, s) => Task.FromResult(true), () => true, 1000, CancellationToken.None), "macro-disconnect-or-transfer-stops");
                        Assert.Equal(1, target.Inputs.Count, "macro-no-send-after-disconnect-or-transfer");
                    }
                    using (var cancel = new CancellationTokenSource())
                    {
                        var target = new FakeSession(); target.Sent = () => cancel.CancelAfter(20);
                        bool canceled = false;
                        try { await new MacroWorkflow().ReplayAsync(rec, target, (t, s) => Task.FromResult(true), () => true, 1, cancel.Token); }
                        catch (OperationCanceledException) { canceled = true; }
                        Assert.True(canceled && target.Inputs.Count == 1, "macro-cancel-in-delay-no-following-input");
                    }
                }
            }
            finally { File.Delete(path); }
        }

        private static void SaveReplacementAndFailureCleanup()
        {
            string dir = Path.Combine(Path.GetTempPath(), "macro-write-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                using (var rec = new MacroRecorder())
                {
                    string path = Path.Combine(dir, "recording.json");
                    rec.StartRecording(); rec.RecordInput("old"); rec.StopRecording(); rec.SaveToFile(path);
                    rec.StartRecording(); rec.RecordInput("new\u001b[A\r"); rec.StopRecording(); rec.SaveToFile(path);
                    using (var loaded = MacroRecorder.FromFile(path)) Assert.Equal("new\u001b[A\r", loaded.GetReplayText(), "macro-atomic-overwrite");
                    string blocked = Path.Combine(dir, "blocked.json"); Directory.CreateDirectory(blocked);
                    string sentinel = Path.Combine(blocked, "preserved"); File.WriteAllText(sentinel, "original");
                    bool failed = false;
                    try { rec.SaveToFile(blocked); } catch (IOException) { failed = true; }
                    Assert.True(failed && File.ReadAllText(sentinel) == "original", "macro-failed-save-preserves-destination");
                    Assert.Equal(0, Directory.GetFiles(dir, "*.tmp").Length, "macro-save-cleans-temporary-files");
                }
            }
            finally { Directory.Delete(dir, true); }
        }
    }
}
