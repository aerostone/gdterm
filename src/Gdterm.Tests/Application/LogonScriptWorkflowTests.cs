using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Gdterm.ApplicationServices;
using Gdterm.Core.Models;
using Gdterm.Terminal;
using Gdterm.Terminal.Models;

namespace Gdterm.Tests.ApplicationServices
{
    public static class LogonScriptWorkflowTests
    {
        public static void Run() { RunAsync().GetAwaiter().GetResult(); }
        private static async Task RunAsync()
        {
            var session = new TestSession();
            var config = new ConnectionConfig { Id = "connection", Host = "host" };
            var script = new LogonScript { AssociatedConnectionId = "connection", Steps = new List<LogonStep> { new LogonStep { Type = LogonStepType.Send, Value = "echo marker" } } };
            var workflow = new LogonScriptWorkflow();
            bool asked = false;
            await workflow.RunAsync(new[] { script }, config, session, text => { asked = true; return Task.FromResult(false); });
            Assert.True(asked && session.Input.Count == 0, "canceling script review sends no command");
            asked = false; script.Enabled = false;
            await workflow.RunAsync(new[] { script }, config, session, text => { asked = true; return Task.FromResult(true); });
            Assert.True(!asked && session.Input.Count == 0, "disabled scripts are not reviewed or executed");
            script.Enabled = true;
            await workflow.RunAsync(new[] { script }, config, session, text =>
            {
                Assert.Equal("echo marker\n", text, "batch review contains actual script input");
                script.Steps[0].Value = "unreviewed change";
                return Task.FromResult(true);
            });
            Assert.Equal("echo marker\r", string.Join("", session.Input), "only the reviewed snapshot executes");
            session.Input.Clear();
            await workflow.RunAsync(new[] { script }, config, session, text => { session.Connected = false; return Task.FromResult(true); });
            Assert.Equal(0, session.Input.Count, "disconnect during confirmation prevents script execution");
            session.Connected = true;
            bool allowed = true;
            script.Steps = new List<LogonStep> {
                new LogonStep { Type = LogonStepType.Send, Value = "first" },
                new LogonStep { Type = LogonStepType.Send, Value = "second" } };
            session.AfterSend = () => allowed = false;
            await workflow.RunAsync(new[] { script }, config, session, text => Task.FromResult(true), () => allowed);
            Assert.Equal("first\r", string.Join("", session.Input), "revoking host authorization stops remaining script steps");
            session.Input.Clear(); session.AfterSend = () => session.Connected = false;
            await workflow.RunAsync(new[] { script }, config, session, text => Task.FromResult(true));
            Assert.Equal("first\r", string.Join("", session.Input), "disconnect stops the rest of a running script");
        }

        private sealed class TestSession : ITerminalSession
        {
            public readonly List<string> Input = new List<string>();
            public bool Connected = true;
            public Action AfterSend;
            public string ConnectionId { get { return "connection"; } }
            public string Hostname { get { return "host"; } }
            public string OsType { get { return "linux"; } }
            public bool IsConnected { get { return Connected; } }
            public bool IsZmodemReceiving { get { return false; } }
            public event EventHandler<TerminalOutputEventArgs> OutputReceived { add { } remove { } }
            public event EventHandler Disconnected { add { } remove { } }
            public void SendInput(string text) { Input.Add(text); AfterSend?.Invoke(); }
            public void SendBytes(byte[] data) { throw new NotSupportedException(); }
            public void Resize(int columns, int rows) { }
            public void Connect(ConnectionConfig c, CredentialPayload p, int rows = 24, int columns = 80) { }
            public void ConnectViaTunnel(ConnectionConfig c, CredentialPayload p, TunnelEndpoint t, int rows = 24, int columns = 80) { }
            public IList<string> GetRecentOutput(int count) { return new List<string>(); }
            public string GetSelection() { return ""; }
            public object TryGetSshClient() { return null; }
            public void StartZmodemReceive(string directory) { throw new NotSupportedException(); }
            public void Dispose() { Connected = false; }
        }
    }
}
