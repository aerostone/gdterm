using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Gdterm.Core;
using Gdterm.Core.Models;
using Gdterm.Terminal.Diagnostics;
using Gdterm.Terminal.Models;

namespace Gdterm.Terminal
{
    /// <summary>Streaming minimal NVT client. Unsupported positive options are refused.</summary>
    public class TelnetSession : ITerminalSession
    {
        private readonly object stateLock = new object(), writeLock = new object(), outputLock = new object();
        private readonly List<string> output = new List<string>();
        private readonly StringBuilder current = new StringBuilder();
        private TcpClient tcp;
        private NetworkStream stream;
        private Encoding encoding = Encoding.UTF8;
        private volatile bool connected, disposed;
        private int disconnectRaised;
        public string ConnectionId { get; private set; }
        public string Hostname { get; private set; }
        public string OsType => "Unknown";
        public bool IsConnected => connected && !disposed;
        public object TryGetSshClient() => null;
        public event EventHandler<TerminalOutputEventArgs> OutputReceived;
        public event EventHandler Disconnected;

        public void Connect(ConnectionConfig config, CredentialPayload credential, int rows = 24, int columns = 80)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));
            if (config.Proxy != null && config.Proxy.Kind != ProxyKind.None)
                throw new NotSupportedException(L10n.T("Telnet 代理需要通过 SSH 跳板，不能直接连接。"));
            string host = (config.Host ?? "").Trim();
            if (host.Length == 0) throw new ArgumentException(L10n.T("Telnet 主机地址不能为空"));
            int port = config.Port > 0 ? config.Port : 23;
            if (port > 65535) throw new ArgumentOutOfRangeException(nameof(config.Port));
            var client = new TcpClient();
            lock (stateLock)
            {
                if (disposed) { client.Dispose(); throw new ObjectDisposedException(nameof(TelnetSession)); }
                if (tcp != null) { client.Dispose(); throw new InvalidOperationException("A Telnet connection is already in progress."); }
                tcp = client; disconnectRaised = 0;
            }
            try
            {
                encoding = Encoding.GetEncoding(TerminalProfile.FromMetadata(config.Metadata).Encoding);
                var pending = client.BeginConnect(host, port, null, null);
                using (var wait = pending.AsyncWaitHandle)
                    if (!wait.WaitOne(TimeSpan.FromSeconds(15))) throw new TimeoutException(L10n.T("Telnet 连接超时: ") + host + ":" + port);
                client.EndConnect(pending); client.ReceiveTimeout = 500; client.SendTimeout = 5000; client.NoDelay = true;
                var channel = client.GetStream();
                lock (stateLock)
                {
                    if (disposed || tcp != client) throw new ObjectDisposedException(nameof(TelnetSession));
                    ConnectionId = config.Id; Hostname = host; stream = channel; connected = true;
                }
                new Thread(() => ReadLoop(client, channel, encoding)) { IsBackground = true, Name = "Telnet-" + host }.Start();
            }
            catch
            {
                client.Dispose();
                lock (stateLock) { if (tcp == client) { tcp = null; stream = null; connected = false; } }
                throw;
            }
        }
        public void ConnectViaTunnel(ConnectionConfig config, CredentialPayload credential, TunnelEndpoint tunnelEndpoint, int rows = 24, int columns = 80)
        {
            if (tunnelEndpoint == null) throw new ArgumentNullException(nameof(tunnelEndpoint));
            var local = config == null ? new ConnectionConfig() : ConnectionConfigCopy.Clone(config, config.Name);
            local.Proxy = null; local.JumpChain = null; local.Tunnel = null;
            local.Id = config?.Id; local.Host = tunnelEndpoint.LocalHost; local.Port = tunnelEndpoint.LocalPort;
            Connect(local, credential, rows, columns);
            Hostname = config?.Host ?? local.Host;
        }
        public void SendInput(string text)
        {
            if (!IsConnected) throw new InvalidOperationException(L10n.T("Telnet 未连接"));
            if (!string.IsNullOrEmpty(text)) SendBytes(encoding.GetBytes(text));
        }
        public void SendBytes(byte[] data)
        {
            if (!IsConnected) throw new InvalidOperationException(L10n.T("Telnet 未连接"));
            if (data == null || data.Length == 0) return;
            var escaped = new List<byte>(data.Length);
            foreach (byte value in data) { escaped.Add(value); if (value == 255) escaped.Add(value); }
            try { Write(escaped.ToArray()); }
            catch { DisconnectTransport(); throw; }
        }
        private void Write(byte[] data)
        {
            lock (writeLock)
            {
                var channel = stream;
                if (!IsConnected || channel == null) throw new InvalidOperationException(L10n.T("Telnet 未连接"));
                channel.Write(data, 0, data.Length);
            }
        }
        public void Resize(int columns, int rows) { }
        public bool IsZmodemReceiving => false;
        public void StartZmodemReceive(string saveDirectory) => throw new NotSupportedException(L10n.T("Zmodem 接收仅支持 SSH 会话（当前：Telnet）。"));
        public IList<string> GetRecentOutput(int lineCount)
        {
            lock (outputLock)
            {
                var lines = new List<string>(output); if (current.Length > 0) lines.Add(current.ToString());
                int start = Math.Max(0, lines.Count - Math.Max(0, lineCount)); return lines.GetRange(start, lines.Count - start);
            }
        }
        public string GetSelection() => string.Empty;
        public void Dispose() { disposed = true; DisconnectTransport(); }
        private void DisconnectTransport(TcpClient expected = null)
        {
            TcpClient client;
            lock (stateLock) { if (expected != null && tcp != expected) return; connected = false; client = tcp; tcp = null; stream = null; }
            try { client?.Close(); } catch (Exception ex) { TerminalLog.Swallowed("Telnet.Close", ex); }
            if (Interlocked.Exchange(ref disconnectRaised, 1) == 0)
                try { Disconnected?.Invoke(this, EventArgs.Empty); } catch (Exception ex) { TerminalLog.Swallowed("Telnet.Disconnected", ex); }
        }
        private void ReadLoop(TcpClient client, NetworkStream channel, Encoding textEncoding)
        {
            var protocol = new TelnetProtocol(); var decoder = textEncoding.GetDecoder();
            var buffer = new byte[4096]; var chars = new char[textEncoding.GetMaxCharCount(buffer.Length)];
            try
            {
                while (IsConnected)
                {
                    int count;
                    try { count = channel.Read(buffer, 0, buffer.Length); }
                    catch (IOException ex) when (ex.InnerException is SocketException socket &&
                        (socket.SocketErrorCode == SocketError.TimedOut || socket.SocketErrorCode == SocketError.WouldBlock)) { continue; }
                    if (count == 0) break;
                    byte[] data = protocol.Decode(buffer, 0, count, out var reply);
                    if (reply.Length > 0) Write(reply);
                    int length = decoder.GetChars(data, 0, data.Length, chars, 0, false);
                    if (length > 0 && IsConnected) ProcessOutput(new string(chars, 0, length));
                }
            }
            catch (Exception ex) { if (!disposed) TerminalLog.Swallowed("Telnet.Read", ex); }
            finally
            {
                // Do not let an old reader close a newer attempted connection.
                DisconnectTransport(client);
            }
        }
        private void ProcessOutput(string text)
        {
            lock (outputLock)
            {
                foreach (char value in text)
                {
                    if (value == '\n') { output.Add(current.ToString()); current.Clear(); if (output.Count > 500) output.RemoveAt(0); }
                    else if (value != '\r' && value != '\0') { current.Append(value); if (current.Length > 65536) current.Remove(0, current.Length - 65536); }
                }
            }
            try { OutputReceived?.Invoke(this, new TerminalOutputEventArgs { Text = text, Timestamp = DateTime.UtcNow }); }
            catch (Exception ex) { TerminalLog.Swallowed("Telnet.Output", ex); }
        }
    }

    internal sealed class TelnetProtocol
    {
        private enum State { Data, Command, Option, Subnegotiation, Subcommand }
        private State state;
        private byte command;
        public byte[] Decode(byte[] buffer, int offset, int count, out byte[] reply)
        {
            var output = new List<byte>(count); var replies = new List<byte>();
            for (int i = offset; i < offset + count; i++)
            {
                byte value = buffer[i];
                switch (state)
                {
                    case State.Data:
                        if (value == 255) state = State.Command; else output.Add(value);
                        break;
                    case State.Command:
                        if (value == 255) { output.Add(255); state = State.Data; }
                        else if (value == 250) state = State.Subnegotiation;
                        else if (value >= 251 && value <= 254) { command = value; state = State.Option; }
                        else state = State.Data;
                        break;
                    case State.Option:
                        if (command == 253 || command == 251) { replies.Add(255); replies.Add(command == 253 ? (byte)252 : (byte)254); replies.Add(value); }
                        state = State.Data; break;
                    case State.Subnegotiation:
                        if (value == 255) state = State.Subcommand;
                        break;
                    case State.Subcommand:
                        state = value == 240 ? State.Data : State.Subnegotiation;
                        break;
                }
            }
            reply = replies.ToArray(); return output.ToArray();
        }
    }
}
