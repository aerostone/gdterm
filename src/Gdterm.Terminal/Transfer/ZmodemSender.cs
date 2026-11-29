using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace Gdterm.Terminal.Transfer
{
    /// <summary>Stop-and-wait ZMODEM sender, interoperable with lrzsz rz. CRC16 and 32-bit offsets.</summary>
    internal sealed class ZmodemSender : IDisposable
    {
        private readonly Action<byte[]> _send;
        private readonly List<byte> _header = new List<byte>();
        private readonly BlockingCollection<uint[]> _replies = new BlockingCollection<uint[]>(64);
        private volatile bool _cancelled;
        internal volatile bool Done;
        private int _cancels;
        internal ZmodemSender(Action<byte[]> send) { _send = send; }
        internal void Feed(byte[] data)
        {
            foreach (byte b in data)
            {
                _cancels = b == 24 ? _cancels + 1 : 0;
                if (_cancels >= 5) { _cancelled = true; return; }
                _header.Add(b);
                while (_header.Count > 0)
                {
                    int used; byte type; uint offset; bool crc32;
                    int parsed = ZmodemProtocol.Header(_header, 0, out used, out type, out offset, out crc32);
                    if (parsed < 0 && _header.Count <= 64) break;
                    if (parsed == 1)
                    {
                        if (type == 7 || type == 16 || type == 19) _cancelled = true;
                        if (!_replies.TryAdd(new[] { (uint)type, offset })) _cancelled = true;
                        _header.RemoveRange(0, used);
                    }
                    else _header.RemoveAt(0);
                }
            }
        }
        private uint[] Reply()
        {
            DateTime until = DateTime.UtcNow.AddSeconds(60);
            while (!_cancelled && DateTime.UtcNow < until)
            { uint[] reply; if (_replies.TryTake(out reply, 100)) return reply; }
            if (_cancelled) throw new OperationCanceledException("ZMODEM upload cancelled");
            throw new TimeoutException("ZMODEM receiver timeout");
        }
        private void Header(byte kind, uint offset = 0) { _send(ZmodemProtocol.Hex(kind, offset)); }
        private void Packet(byte[] payload, int count)
        {
            var crcData = new byte[count + 1]; Buffer.BlockCopy(payload, 0, crcData, 0, count); crcData[count] = 0x6b;
            ushort crc = ZmodemProtocol.Crc16(crcData, 0, crcData.Length);
            using (var wire = new MemoryStream())
            {
                for (int i = 0; i < count; i++) Escape(wire, payload[i]);
                wire.WriteByte(24); wire.WriteByte(0x6b); Escape(wire, (byte)(crc >> 8)); Escape(wire, (byte)crc);
                _send(wire.ToArray());
            }
        }
        private static void Escape(Stream stream, byte b)
        {
            if ((b & 0x60) == 0 || b == 127 || b == 255)
            { stream.WriteByte(24); stream.WriteByte(b == 127 ? (byte)108 : b == 255 ? (byte)109 : (byte)(b ^ 64)); }
            else stream.WriteByte(b);
        }
        internal void Run(string[] files, Action<string, long, long> progress)
        {
            foreach (string path in files)
            {
                SessionTransferFiles.NoLinks(path);
                if (!File.Exists(path) || new FileInfo(path).Length > uint.MaxValue) throw new IOException("ZMODEM requires regular files smaller than 4 GiB");
            }
            Header(0);
            if (Reply()[0] != 1) throw new IOException("Expected ZRINIT");
            foreach (string path in files)
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    long size = file.Length; var name = Encoding.UTF8.GetBytes(Path.GetFileName(path) + "\0" + size + " 0 0 0\0");
                    Header(4); Packet(name, name.Length);
                    uint[] reply;
                    do { reply = Reply(); } while (reply[0] == 1);
                    if (reply[0] == 5) continue;
                    if (reply[0] != 9) throw new IOException("Receiver rejected file metadata");
                    long position = reply[1]; int retries = 0;
                    while (true)
                    {
                        if (position < 0 || position > size) throw new IOException("Invalid receiver position");
                        if (position < size)
                        {
                            file.Position = position; var buffer = new byte[(int)Math.Min(8192, size - position)];
                            int n = file.Read(buffer, 0, buffer.Length);
                            if (n == 0) throw new IOException("Source file shortened");
                            Header(10, (uint)position); Packet(buffer, n); reply = Reply();
                            if (reply[0] == 3 && reply[1] == position + n)
                            { position += n; retries = 0; progress?.Invoke(path, position, size); continue; }
                        }
                        else { Header(11, (uint)position); reply = Reply(); if (reply[0] == 1) break; }
                        if (reply[0] != 9 || ++retries > 20) throw new IOException("Receiver rejected data");
                        position = reply[1];
                    }
                    progress?.Invoke(path, size, size);
                }
            Header(8);
            if (Reply()[0] != 8) throw new IOException("Expected ZFIN");
            Done = true;
            _send(Encoding.ASCII.GetBytes("OO"));
        }
        public void Dispose() { _cancelled = true; }
    }
}
