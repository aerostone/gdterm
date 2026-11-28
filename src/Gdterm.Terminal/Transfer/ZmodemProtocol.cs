using System;
using System.Collections.Generic;
using System.Text;

namespace Gdterm.Terminal.Transfer
{
    // ZMODEM wire format shared by the stream detector and receiver. No file I/O here.
    internal static class ZmodemProtocol
    {
        internal const byte Pad = 0x2a, Escape = 0x18;
        internal static bool IsFlow(byte b) { return b == 0x11 || b == 0x13 || b == 0x91 || b == 0x93; }

        internal static ushort Crc16(byte[] data, int offset, int count)
        {
            int crc = 0;
            for (int i = offset; i < offset + count; i++)
            {
                crc ^= data[i] << 8;
                for (int bit = 0; bit < 8; bit++) crc = (crc & 0x8000) != 0 ? (crc << 1) ^ 0x1021 : crc << 1;
            }
            return (ushort)crc;
        }

        internal static uint Crc32(byte[] data, int offset, int count)
        {
            uint crc = 0xffffffff;
            for (int i = offset; i < offset + count; i++)
            {
                crc ^= data[i];
                for (int bit = 0; bit < 8; bit++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xedb88320 : crc >> 1;
            }
            return ~crc;
        }

        internal static uint Position(byte[] data, int i)
        { return (uint)(data[i] | data[i + 1] << 8 | data[i + 2] << 16 | data[i + 3] << 24); }

        internal static bool ValidCrc(byte[] bytes, int count, bool crc32)
        {
            return crc32 ? Crc32(bytes, 0, count) == Position(bytes, count)
                : Crc16(bytes, 0, count) == (bytes[count] << 8 | bytes[count + 1]);
        }

        internal static byte[] Hex(byte type, uint position)
        {
            var header = new byte[] { type, (byte)position, (byte)(position >> 8), (byte)(position >> 16), (byte)(position >> 24) };
            var text = new StringBuilder("**\x18" + "B");
            foreach (byte b in header) text.Append(b.ToString("x2"));
            text.Append(Crc16(header, 0, 5).ToString("x4"));
            text.Append("\r\n");
            if (type != 3 && type != 8) text.Append('\x11');
            return Encoding.ASCII.GetBytes(text.ToString());
        }

        // Return 1=valid, 0=invalid, -1=incomplete. start must point at ZPAD.
        internal static int Header(IList<byte> input, int start, out int used, out byte type, out uint position, out bool crc32)
        {
            used = 0; type = 0; position = 0; crc32 = false;
            int i = start;
            while (i < input.Count && input[i] == Pad) i++;
            if (i == input.Count) return i - start > 8 ? 0 : -1;
            if (input[i++] != Escape) return 0;
            if (i == input.Count) return -1;
            byte kind = input[i++];
            if (kind != 0x41 && kind != 0x42 && kind != 0x43) return 0;
            crc32 = kind == 0x43;
            var decoded = new byte[crc32 ? 9 : 7];
            if (kind == 0x42)
            {
                if (input.Count - i < 16) return -1;
                for (int n = 0; n < 7; n++)
                {
                    int hi = HexDigit(input[i++]), lo = HexDigit(input[i++]);
                    if (hi < 0 || lo < 0) return 0;
                    decoded[n] = (byte)(hi * 16 + lo);
                }
                if ((input[i++] & 0x7f) != 13 || (input[i++] & 0x7f) != 10) return 0;
            }
            else
            {
                for (int n = 0; n < decoded.Length; n++)
                {
                    while (i < input.Count && IsFlow(input[i])) i++;
                    if (i == input.Count) return -1;
                    byte b = input[i++];
                    if (b == Escape)
                    {
                        while (i < input.Count && IsFlow(input[i])) i++;
                        if (i == input.Count) return -1;
                        if (!Unescape(input[i++], out b)) return 0;
                    }
                    decoded[n] = b;
                }
            }
            if (!ValidCrc(decoded, 5, crc32)) return 0;
            used = i - start; type = decoded[0]; position = Position(decoded, 1);
            return 1;
        }

        internal static bool Unescape(byte b, out byte value)
        {
            value = b == 0x6c ? (byte)0x7f : b == 0x6d ? (byte)0xff : (byte)(b ^ 0x40);
            return b == 0x6c || b == 0x6d || (b & 0x60) == 0x40;
        }

        private static int HexDigit(byte b)
        {
            if (b >= '0' && b <= '9') return b - '0';
            if (b >= 'a' && b <= 'f') return b - 'a' + 10;
            if (b >= 'A' && b <= 'F') return b - 'A' + 10;
            return -1;
        }

        internal static byte[] CancelBytes()
        { return new byte[] { 24, 24, 24, 24, 24, 24, 24, 24, 8, 8, 8, 8, 8, 8, 8, 8 }; }
    }
}
