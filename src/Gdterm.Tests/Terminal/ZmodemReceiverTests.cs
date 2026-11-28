using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Gdterm.Terminal.Transfer;

namespace Gdterm.Tests.Terminal
{
    public static class ZmodemReceiverTests
    {
        public static void Run()
        {
            var vector = Encoding.ASCII.GetBytes("123456789");
            Assert.Equal((ushort)0x31c3, ZmodemReceiver.Crc16(vector, 0, vector.Length), "ZMODEM CRC16 known vector");
            Assert.Equal(0xcbf43926u, ZmodemProtocol.Crc32(vector, 0, vector.Length), "ZMODEM CRC32 known vector");
            Roundtrip(false); Roundtrip(true);
            IntegrityAndCleanup();
            RoutingAndCancellation();
        }

        private static byte[] Header(byte type, uint position = 0, bool crc32 = false)
        {
            var body = new List<byte> { type, (byte)position, (byte)(position >> 8), (byte)(position >> 16), (byte)(position >> 24) };
            AddCrc(body, crc32);
            var wire = new List<byte> { 0x2a, 0x18, crc32 ? (byte)0x43 : (byte)0x41 };
            foreach (byte b in body) Escape(wire, b);
            return wire.ToArray();
        }

        private static void AddCrc(List<byte> body, bool crc32)
        {
            byte[] data = body.ToArray();
            if (crc32)
            {
                uint crc = ZmodemProtocol.Crc32(data, 0, data.Length);
                for (int i = 0; i < 4; i++) body.Add((byte)(crc >> (i * 8)));
            }
            else
            {
                ushort crc = ZmodemReceiver.Crc16(data, 0, data.Length);
                body.Add((byte)(crc >> 8)); body.Add((byte)crc);
            }
        }

        private static void Escape(List<byte> bytes, byte b)
        {
            if ((b & 0x60) == 0 || b == 0x7f || b == 0xff)
            { bytes.Add(24); bytes.Add(b == 0x7f ? (byte)0x6c : b == 0xff ? (byte)0x6d : (byte)(b ^ 0x40)); }
            else bytes.Add(b);
        }

        private static byte[] Packet(byte[] data, byte ending, bool crc32 = false, bool corrupt = false)
        {
            var body = new List<byte>(data); body.Add(ending); AddCrc(body, crc32);
            if (corrupt) body[body.Count - 1] ^= 1;
            var wire = new List<byte>();
            for (int i = 0; i < data.Length; i++) Escape(wire, body[i]);
            wire.Add(24); wire.Add(ending);
            for (int i = data.Length + 1; i < body.Count; i++) Escape(wire, body[i]);
            return wire.ToArray();
        }

        private static void Feed(ZmodemReceiver rx, byte[] bytes)
        {
            // Every header, escape and CRC is split at each possible boundary.
            foreach (byte b in bytes) rx.Feed(new[] { b }, 0, 1);
        }

        private static void FileHeader(ZmodemReceiver rx, string name, int size, bool crc32 = false)
        {
            Feed(rx, Header(4, 0, crc32));
            Feed(rx, Packet(Encoding.UTF8.GetBytes(name + "\0" + size + " 0 0\0"), 0x6b, crc32));
        }

        private static string Temp()
        {
            string path = Path.Combine(Path.GetTempPath(), "gdterm-zmodem-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path); return path;
        }

        private static void Roundtrip(bool crc32)
        {
            string root = Temp();
            try
            {
                using (var rx = new ZmodemReceiver())
                {
                    rx.Start(root);
                    var allBytes = new byte[256]; for (int i = 0; i < 256; i++) allBytes[i] = (byte)i;
                    FileHeader(rx, "../目录/中文 空格.bin", 768, crc32);
                    Assert.Equal("中文 空格.bin", rx.CurrentFileName, "UTF8 basename prevents directory traversal");
                    Assert.True(!File.Exists(Path.Combine(root, rx.CurrentFileName)), "incomplete file is not published");
                    Feed(rx, Header(10, 0, crc32));
                    Feed(rx, Packet(allBytes, 0x69, crc32)); // streaming, no next header
                    Feed(rx, Packet(allBytes, 0x6a, crc32)); // streaming + ACK
                    Feed(rx, Packet(allBytes, 0x68, crc32)); // end frame
                    Feed(rx, Header(11, 768, crc32));
                    byte[] saved = File.ReadAllBytes(rx.SavedPath);
                    bool identical = saved.Length == 768;
                    for (int i = 0; i < saved.Length; i++) identical &= saved[i] == i % 256;
                    Assert.True(identical, "continuous subpackets preserve all binary values CRC32=" + crc32);
                    FileHeader(rx, "中文 空格.bin", 0, crc32);
                    Feed(rx, Header(11, 0, crc32));
                    Assert.True(rx.SavedPath.EndsWith(" (1).bin"), "same-name file never overwrites first file");
                    Assert.Equal(0L, new FileInfo(rx.SavedPath).Length, "empty file completes");
                    Feed(rx, ZmodemReceiver.BuildHexReply(8, 0));
                    Feed(rx, Encoding.ASCII.GetBytes("OO$ shell"));
                    Assert.Equal(ZmodemReceiver.RecvState.Done, rx.State, "FIN/OO handshake completes");
                    Assert.Equal("$ shell", Encoding.ASCII.GetString(rx.TakeTrailingOutput()), "same-packet shell output survives");
                    Assert.Equal(0, Directory.GetFiles(root, "*.part").Length, "completed batch leaves no temporary files");
                }
                Assert.Equal("_CON.txt", ZmodemReceiver.SafeFileName("CON.txt"), "Windows device name escaped");
                Assert.Equal("secret_key.txt", ZmodemReceiver.SafeFileName("../../secret:key.txt"), "NTFS stream separator escaped");
            }
            finally { Directory.Delete(root, true); }
        }

        private static void IntegrityAndCleanup()
        {
            string root = Temp();
            try
            {
                using (var rx = new ZmodemReceiver())
                {
                    rx.Start(root); FileHeader(rx, "partial.txt", 6);
                    byte[] abc = Encoding.ASCII.GetBytes("abc");
                    Feed(rx, Header(10)); Feed(rx, Packet(abc, 0x6b, false, true));
                    Assert.Equal(0L, rx.BytesReceived, "bad data CRC is never written");
                    Feed(rx, Header(10)); Feed(rx, Packet(abc, 0x6b));
                    Feed(rx, Header(10)); Feed(rx, Packet(abc, 0x6b)); // stale offset
                    Assert.Equal(3L, rx.BytesReceived, "retransmitted prefix is not appended twice");
                    Feed(rx, Header(11, 6));
                    Assert.True(!File.Exists(Path.Combine(root, "partial.txt")), "wrong EOF offset does not publish file");
                    Feed(rx, Header(10, 3)); Feed(rx, Packet(abc, 0x6b));
                    Feed(rx, Header(11, 6));
                    Assert.Equal("abcabc", File.ReadAllText(rx.SavedPath), "retry from verified offset succeeds");
                    FileHeader(rx, "unfinished.txt", 100);
                    rx.Abort("cancel test");
                    Assert.Equal(ZmodemReceiver.RecvState.Aborted, rx.State, "cancel changes state");
                    Assert.Equal(0, Directory.GetFiles(root, "*.part").Length, "cancel deletes partial files");
                }
                using (var rx = new ZmodemReceiver()) { rx.Start(root); FileHeader(rx, "disconnect.txt", 100); }
                Assert.Equal(0, Directory.GetFiles(root, "*.part").Length, "dispose deletes partial files");
                using (var rx = new ZmodemReceiver())
                {
                    rx.Start(root); FileHeader(rx, "bad.txt", 2);
                    Feed(rx, Header(10)); Feed(rx, Packet(new byte[] { 1, 2, 3 }, 0x6b));
                    Assert.Equal(ZmodemReceiver.RecvState.Aborted, rx.State, "data exceeding declared size aborts");
                    Assert.True(!File.Exists(Path.Combine(root, "bad.txt")), "oversized file is not published");
                }
            }
            finally { Directory.Delete(root, true); }
        }

        private static void RoutingAndCancellation()
        {
            string root = Temp();
            var output = new List<byte>(); var replies = new List<byte>(); int prompts = 0;
            try
            {
                using (var transfer = new ZmodemTransfer(b => output.AddRange(b), b => replies.AddRange(b), _ => { }))
                {
                    transfer.ReceiveRequested += (s, e) => prompts++;
                    byte[] invalid = ZmodemReceiver.BuildHexReply(0, 0); invalid[8] = (byte)'1';
                    transfer.Feed(invalid);
                    Assert.Equal(0, prompts, "invalid CRC cannot open file dialog");
                    Assert.Equal(Encoding.ASCII.GetString(invalid), Encoding.ASCII.GetString(output.ToArray()), "non-protocol text preserved");
                    output.Clear();
                    byte[] request = ZmodemReceiver.BuildHexReply(0, 0);
                    foreach (byte b in request) transfer.Feed(new[] { b });
                    transfer.Feed(request);
                    Assert.Equal(1, prompts, "fragmented/repeated ZRQINIT opens one dialog");
                    Assert.True(transfer.IsWaiting && transfer.IsBusy, "waiting for directory holds terminal input");
                    Assert.Equal(0, output.Count, "request bytes never render");
                    transfer.Cancel("cancel selection");
                    Assert.True(!transfer.IsBusy && replies.Contains(24), "directory cancellation cancels remote sender");
                    transfer.Feed(request);
                    Assert.Equal(2, prompts, "next transfer can prompt again");
                    transfer.Start(root);
                    transfer.Feed(Header(4)); transfer.Feed(Packet(Encoding.UTF8.GetBytes("test.txt\0" + "100 0 0\0"), 0x6b));
                    Assert.Equal(0, output.Count, "protocol remains hidden during reception");
                    transfer.CheckTimeout(DateTime.UtcNow.AddSeconds(61));
                    Assert.True(!transfer.IsBusy, "receive inactivity timeout releases session");
                    Assert.Equal(0, Directory.GetFiles(root, "*.part").Length, "timeout removes partial file");
                    transfer.Feed(request);
                    transfer.CheckTimeout(DateTime.UtcNow.AddMinutes(6));
                    Assert.True(!transfer.IsBusy, "unanswered directory prompt expires");
                    transfer.Start(root);
                    transfer.Feed(Header(4)); transfer.Feed(Packet(Encoding.UTF8.GetBytes("disconnect.txt\0" + "100 0 0\0"), 0x6b));
                    transfer.Disconnect();
                    Assert.True(!transfer.IsBusy, "disconnect clears transfer state");
                    Assert.Equal(0, Directory.GetFiles(root, "*.part").Length, "disconnect removes partial file");
                }
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
