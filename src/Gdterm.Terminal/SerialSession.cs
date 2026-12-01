using System;
using System.Collections.Generic;
using System.IO.Ports;
using System.Text;
using System.Threading;
using Gdterm.Core;
using Gdterm.Core.Models;
using Gdterm.Terminal.Diagnostics;
using Gdterm.Terminal.Models;

namespace Gdterm.Terminal
{
    public class SerialSession : ITerminalSession
    {
        private readonly object stateLock = new object(), writeLock = new object(), outputLock = new object();
        private readonly List<string> output = new List<string>();
        private readonly StringBuilder current = new StringBuilder();
        private SerialPort port;
        private volatile bool connected, disposed;
        private int disconnectRaised;
        public string ConnectionId { get; private set; }
        public string Hostname { get; private set; }
        public string OsType => "Serial";
        public bool IsConnected => connected && !disposed;
        public object TryGetSshClient() => null;
        public event EventHandler<TerminalOutputEventArgs> OutputReceived;
        public event EventHandler Disconnected;

        public void Connect(ConnectionConfig config, CredentialPayload credential, int rows = 24, int columns = 80)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));
            if (config.Serial == null) throw new ArgumentException(L10n.T("串口配置不能为空，请设置 ConnectionConfig.Serial"));
            config.Serial.Validate();
            var settings = config.Serial;
            var textEncoding = Encoding.GetEncoding(TerminalProfile.FromMetadata(config.Metadata).Encoding);
            var device = new SerialPort {
                PortName = settings.PortName, BaudRate = settings.BaudRate, DataBits = settings.DataBits,
                StopBits = settings.StopBits, Parity = settings.Parity, Handshake = settings.Handshake,
                ReadTimeout = settings.ReadTimeout, WriteTimeout = settings.WriteTimeout,
                DtrEnable = settings.DtrEnable, RtsEnable = settings.RtsEnable, Encoding = textEncoding, NewLine = settings.NewLine
            };
            lock (stateLock)
            {
                if (disposed) { device.Dispose(); throw new ObjectDisposedException(nameof(SerialSession)); }
                if (port != null) { device.Dispose(); throw new InvalidOperationException("A serial connection is already in progress."); }
                port = device; disconnectRaised = 0;
            }
            try
            {
                device.Open();
                lock (stateLock)
                {
                    if (disposed || port != device) throw new ObjectDisposedException(nameof(SerialSession));
                    ConnectionId = config.Id; Hostname = settings.PortName; connected = true;
                }
                new Thread(() => ReadLoop(device, textEncoding)) { IsBackground = true, Name = "Serial-" + settings.PortName }.Start();
            }
            catch
            {
                device.Dispose();
                lock (stateLock) { if (port == device) { port = null; connected = false; } }
                throw;
            }
        }
        public void ConnectViaTunnel(ConnectionConfig config, CredentialPayload credential, TunnelEndpoint tunnelEndpoint, int rows = 24, int columns = 80)
            => throw new NotSupportedException(L10n.T("串口连接不支持隧道模式"));
        public void SendInput(string text)
        {
            if (!IsConnected) throw new InvalidOperationException(L10n.T("串口未连接"));
            if (!string.IsNullOrEmpty(text))
            {
                var device = port;
                if (device == null) throw new InvalidOperationException(L10n.T("串口未连接"));
                SendBytes(device.Encoding.GetBytes(text));
            }
        }
        public void SendBytes(byte[] data)
        {
            if (!IsConnected) throw new InvalidOperationException(L10n.T("串口未连接"));
            if (data == null || data.Length == 0) return;
            var device = port;
            try
            {
                lock (writeLock)
                {
                    if (!IsConnected || device == null) throw new InvalidOperationException(L10n.T("串口未连接"));
                    device.Write(data, 0, data.Length);
                }
            }
            catch { DisconnectTransport(device); throw; }
        }
        public void Resize(int columns, int rows) { }
        public bool IsZmodemReceiving => false;
        public void StartZmodemReceive(string saveDirectory) => throw new NotSupportedException(L10n.T("Zmodem 接收仅支持 SSH 会话（当前：串口）。"));
        public void SendBreak(int durationMs = 100)
        {
            if (durationMs < 1 || durationMs > 10000) throw new ArgumentOutOfRangeException(nameof(durationMs));
            var device = port;
            if (!IsConnected || device == null) throw new InvalidOperationException(L10n.T("串口未连接"));
            device.BreakState = true;
            ThreadPool.QueueUserWorkItem(_ => {
                try { Thread.Sleep(durationMs); if (device.IsOpen) device.BreakState = false; }
                catch (Exception ex) { TerminalLog.Swallowed("Serial.Break", ex); }
            });
        }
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
        private void DisconnectTransport(SerialPort expected = null)
        {
            SerialPort device;
            lock (stateLock) { if (expected != null && port != expected) return; connected = false; device = port; port = null; }
            try { device?.Dispose(); } catch (Exception ex) { TerminalLog.Swallowed("Serial.Close", ex); }
            if (Interlocked.Exchange(ref disconnectRaised, 1) == 0)
                try { Disconnected?.Invoke(this, EventArgs.Empty); } catch (Exception ex) { TerminalLog.Swallowed("Serial.Disconnected", ex); }
        }
        private void ReadLoop(SerialPort device, Encoding textEncoding)
        {
            var decoder = textEncoding.GetDecoder();
            var buffer = new byte[4096]; var chars = new char[textEncoding.GetMaxCharCount(buffer.Length)];
            try
            {
                while (IsConnected)
                {
                    int count;
                    try { count = device.Read(buffer, 0, buffer.Length); } catch (TimeoutException) { continue; }
                    if (count <= 0) break;
                    int length = decoder.GetChars(buffer, 0, count, chars, 0, false);
                    if (length > 0 && IsConnected) ProcessOutput(new string(chars, 0, length));
                }
            }
            catch (Exception ex) { if (!disposed) TerminalLog.Swallowed("Serial.Read", ex); }
            finally { DisconnectTransport(device); }
        }
        private void ProcessOutput(string text)
        {
            lock (outputLock)
            {
                foreach (char value in text)
                {
                    if (value == '\n') { output.Add(current.ToString()); current.Clear(); if (output.Count > 500) output.RemoveAt(0); }
                    else if (value != '\r') { current.Append(value); if (current.Length > 65536) current.Remove(0, current.Length - 65536); }
                }
            }
            try { OutputReceived?.Invoke(this, new TerminalOutputEventArgs { Text = text, Timestamp = DateTime.UtcNow }); }
            catch (Exception ex) { TerminalLog.Swallowed("Serial.Output", ex); }
        }
    }
}
