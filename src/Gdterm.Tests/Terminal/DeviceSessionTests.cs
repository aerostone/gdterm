using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using ProtocolType = Gdterm.Core.Enums.ProtocolType;
using Gdterm.Core.Models;
using Gdterm.Terminal;

namespace Gdterm.Tests.Terminal
{
    public static class DeviceSessionTests
    {
        public static void Run()
        {
            byte[] stream = { 65, 255, 253, 1, 255, 251, 3, 255, 254, 1, 255, 252, 3,
                255, 250, 24, 0, 255, 255, 65, 255, 240, 255, 241, 66, 255, 255, 67 };
            for (int split = 0; split <= stream.Length; split++)
            {
                var protocol = new TelnetProtocol(); var output = new List<byte>(); var reply = new List<byte>();
                output.AddRange(protocol.Decode(stream, 0, split, out var first)); reply.AddRange(first);
                output.AddRange(protocol.Decode(stream, split, stream.Length - split, out var second)); reply.AddRange(second);
                Assert.True(System.Linq.Enumerable.SequenceEqual(new byte[] { 65, 66, 255, 67 }, output), "Telnet data survives split at " + split);
                Assert.True(System.Linq.Enumerable.SequenceEqual(new byte[] { 255, 252, 1, 255, 254, 3 }, reply), "Telnet refuses positive offers without acknowledging negative offers at " + split);
            }
            var incremental = new TelnetProtocol(); var bytes = new List<byte>();
            foreach (byte value in stream) bytes.AddRange(incremental.Decode(new[] { value }, 0, 1, out var reply));
            Assert.True(System.Linq.Enumerable.SequenceEqual(new byte[] { 65, 66, 255, 67 }, bytes), "Telnet retains all state across single-byte packets");
            CheckNetwork();
#if NET8_0_OR_GREATER
            if (!OperatingSystem.IsWindows()) CheckSerialPty();
#endif
        }
        private static void CheckNetwork()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
            try
            {
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                using (var received = new ManualResetEventSlim())
                using (var disconnected = new ManualResetEventSlim())
                using (var session = new TelnetSession())
                {
                    var output = new StringBuilder(); int disconnects = 0;
                    session.OutputReceived += (_, e) => { lock (output) { output.Append(e.Text); if (output.ToString().Contains("中文 tail")) received.Set(); } };
                    session.Disconnected += (sender, args) => { Interlocked.Increment(ref disconnects); disconnected.Set(); };
                    Exception peerFailure = null;
                    var peer = Task.Run(() => {
                        try
                        {
                            using (var client = listener.AcceptTcpClient())
                            using (var channel = client.GetStream())
                            {
                                client.NoDelay = true; channel.ReadTimeout = 5000;
                                channel.Write(new byte[] { 255 }, 0, 1); Thread.Sleep(60);
                                channel.Write(new byte[] { 253, 1 }, 0, 2);
                                var reply = new byte[3]; ReadExactly(channel, reply);
                                if (!System.Linq.Enumerable.SequenceEqual(new byte[] { 255, 252, 1 }, reply)) throw new Exception("real Telnet split Telnet DO receives WONT");
                                byte[] text = Encoding.UTF8.GetBytes("中文 tail");
                                for (int i = 0; i < text.Length; i++) { channel.Write(text, i, 1); Thread.Sleep(20); }
                                var input = new byte[4]; ReadExactly(channel, input);
                                if (!System.Linq.Enumerable.SequenceEqual(new byte[] { 65, 255, 255, 66 }, input)) throw new Exception("real Telnet escapes IAC in outgoing raw data");
                            }
                        }
                        catch (Exception ex) { peerFailure = ex; }
                    });
                    session.Connect(new ConnectionConfig { Id = "telnet", Host = "127.0.0.1", Port = port, Protocol = ProtocolType.Telnet }, null);
                    Assert.True(received.Wait(5000), "real TCP incrementally decodes split Chinese text");
                    session.SendBytes(new byte[] { 65, 255, 66 });
                    Assert.True(disconnected.Wait(5000), "remote EOF disconnects Telnet");
                    if (!peer.Wait(7000)) throw new TimeoutException("Telnet fixture did not complete.");
                    Assert.True(peerFailure == null, peerFailure == null ? "real Telnet peer exchange" : peerFailure.Message);
                    Assert.True(!session.IsConnected && disconnects == 1, "Telnet EOF state and notification agree");
                    session.Dispose(); Assert.Equal(1, disconnects, "disposing Telnet after EOF does not double-notify");
                    Reject(() => session.SendInput("after EOF"), "disconnected Telnet send fails");
                }
            }
            finally { listener.Stop(); }
        }

#if NET8_0_OR_GREATER
        private static void CheckSerialPty()
        {
            if (!OperatingSystem.IsLinux()) return;
            int fd = PosixOpenPty(2 | 0x100); // O_RDWR | O_NOCTTY
            if (fd < 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "posix_openpt failed");
            var pathBytes = new byte[256];
            try
            {
                if (GrantPty(fd) != 0 || UnlockPty(fd) != 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "PTY setup failed");
                int pathError = PtyName(fd, pathBytes, (UIntPtr)pathBytes.Length);
                if (pathError != 0) throw new Win32Exception(pathError, "ptsname_r failed");
                string path = Encoding.UTF8.GetString(pathBytes, 0, Array.IndexOf(pathBytes, (byte)0));
                using (var peer = new FileStream(new SafeFileHandle(new IntPtr(fd), true), FileAccess.ReadWrite, 4096, false))
                using (var session = new SerialSession())
                using (var received = new ManualResetEventSlim())
                {
                    var text = new StringBuilder();
                    session.OutputReceived += (_, e) => { lock (text) { text.Append(e.Text); if (text.ToString().Contains("串口中文")) received.Set(); } };
                    session.Connect(new ConnectionConfig { Id = "serial-pty", Protocol = ProtocolType.Serial,
                        Serial = new SerialConfig { PortName = path, BaudRate = 9600, ReadTimeout = 500, WriteTimeout = 1000 } }, null);
                    byte[] utf8 = Encoding.UTF8.GetBytes("串口中文\r\n");
                    for (int i = 0; i < utf8.Length; i++) { peer.WriteByte(utf8[i]); peer.Flush(); Thread.Sleep(10); }
                    Assert.True(received.Wait(5000), "real PTY incrementally decodes split serial UTF-8");
                    var readTask = Task.Run(() => {
                        var echoed = new byte[5]; int count = 0;
                        while (count < echoed.Length) { int value = peer.ReadByte(); if (value < 0) break; echoed[count++] = (byte)value; }
                        return Encoding.ASCII.GetString(echoed, 0, count);
                    });
                    session.SendInput("ping\n");
                    Assert.True(readTask.Wait(5000) && readTask.Result == "ping\n", "real PTY receives exact serial input bytes");
                }
            }
            finally { /* SafeFileHandle above owns the master descriptor once wrapped. */ }
        }

        [DllImport("libc", EntryPoint = "posix_openpt", SetLastError = true)] private static extern int PosixOpenPty(int flags);
        [DllImport("libc", EntryPoint = "grantpt", SetLastError = true)] private static extern int GrantPty(int fd);
        [DllImport("libc", EntryPoint = "unlockpt", SetLastError = true)] private static extern int UnlockPty(int fd);
        [DllImport("libc", EntryPoint = "ptsname_r", SetLastError = true)] private static extern int PtyName(int fd, byte[] buffer, UIntPtr length);
#endif
        private static void ReadExactly(Stream stream, byte[] bytes)
        {
            int count = 0;
            while (count < bytes.Length) { int read = stream.Read(bytes, count, bytes.Length - count); if (read == 0) throw new EndOfStreamException(); count += read; }
        }
        private static void Reject(Action action, string label)
        {
            bool rejected = false; try { action(); } catch { rejected = true; } Assert.True(rejected, label);
        }
    }
}
