using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Gdterm.Terminal.Transfer
{
    /// <summary>Streaming ZMODEM receiver. All calls are serialized by the owning transfer channel.</summary>
    public sealed class ZmodemReceiver : IDisposable
    {
        public enum RecvState { Idle, Ready, Receiving, FileDone, Finishing, Done, Aborted }
        private readonly List<byte> _header = new List<byte>();
        private readonly List<byte> _packet = new List<byte>();
        private readonly List<byte> _tail = new List<byte>();
        private readonly Queue<byte[]> _replies = new Queue<byte[]>();
        private FileStream _file;
        private string _saveDir, _temporary;
        private long _fileSize = -1, _received;
        private bool _data, _crc32, _escaped, _disposed;
        private byte _dataType, _ending;
        private int _crcRemaining, _cancels, _finishOs, _errors;
        public RecvState State { get; private set; }
        public string CurrentFileName { get; private set; }
        public string SavedPath { get; private set; }
        public long CurrentFileSize { get { return _fileSize; } }
        public long BytesReceived { get { return _received; } }
        public bool HasReply { get { return _replies.Count != 0; } }
        public event EventHandler<ZmodemFileEventArgs> FileStarted;
        public event EventHandler<ZmodemProgressEventArgs> Progress;
        public event EventHandler<ZmodemFileEventArgs> FileCompleted;
        public event EventHandler<ZmodemErrorEventArgs> Error;

        public static ushort Crc16(byte[] data, int offset, int count) { return ZmodemProtocol.Crc16(data, offset, count); }
        public static byte[] BuildHexReply(byte type, uint position) { return ZmodemProtocol.Hex(type, position); }
        public byte[] TakeReply() { return HasReply ? _replies.Dequeue() : null; }
        public byte[] TakeTrailingOutput() { byte[] result = _tail.ToArray(); _tail.Clear(); return result; }
        private void Reply(byte type, uint position = 0) { _replies.Enqueue(BuildHexReply(type, position)); }
        // CANFDX | CANOVIO | CANFC32 | ESCCTL; ZMODEM flags occupy the fourth position byte.
        private void Ready() { Reply(1, 0x63000000); }

        public void Start(string saveDirectory)
        {
            if (_disposed || State != RecvState.Idle) throw new InvalidOperationException("Receiver already started");
            if (string.IsNullOrWhiteSpace(saveDirectory)) throw new ArgumentNullException("saveDirectory");
            _saveDir = Path.GetFullPath(saveDirectory);
            Directory.CreateDirectory(_saveDir);
            State = RecvState.Ready;
            Ready();
        }

        // Once reception starts every byte belongs to the protocol, including fragmented headers.
        public bool Feed(byte[] data, int offset, int count)
        {
            if (_disposed || State == RecvState.Idle || data == null || count == 0) return false;
            for (int i = offset; i < offset + count; i++)
            {
                byte b = data[i];
                if (State == RecvState.Done) { _tail.Add(b); continue; }
                if (State == RecvState.Aborted) continue;
                if (b == 24) _cancels++; else _cancels = 0;
                if (_cancels >= 5) { Abort("Sender cancelled the transfer", false); continue; }
                if (State == RecvState.Finishing)
                {
                    if (b == 'O') { if (++_finishOs == 2) State = RecvState.Done; }
                    else if (b == 13 || b == 10 || b == 0x8a || ZmodemProtocol.IsFlow(b)) { }
                    else { State = RecvState.Done; _tail.Add(b); }
                    continue;
                }
                if (_data) ReadData(b); else ReadHeader(b);
            }
            return true;
        }

        private void ReadHeader(byte b)
        {
            if (_header.Count == 0 && b != ZmodemProtocol.Pad) return;
            _header.Add(b);
            while (_header.Count > 0)
            {
                if (_header[0] != ZmodemProtocol.Pad) { _header.RemoveAt(0); continue; }
                int used; byte type; uint position; bool crc32;
                int result = ZmodemProtocol.Header(_header, 0, out used, out type, out position, out crc32);
                if (result < 0 && _header.Count <= 64) return;
                if (result != 1) { _header.RemoveAt(0); continue; }
                _header.Clear();
                _crc32 = crc32;
                HandleHeader(type, position);
                return;
            }
        }

        private void HandleHeader(byte type, uint position)
        {
            switch (type)
            {
                case 0: Ready(); break; // ZRQINIT
                case 2: case 4: BeginData(type); break; // ZSINIT / ZFILE
                case 10: // ZDATA
                    if (_file == null || position != _received) { Retry(); break; }
                    BeginData(type); break;
                case 11: // ZEOF
                    if (_file == null) { Ready(); break; }
                    if (position != _received || (_fileSize >= 0 && _received != _fileSize)) { Retry(); break; }
                    CompleteFile(); break;
                case 8: // ZFIN
                    if (_file != null) { Abort("Sender finished before file was complete"); break; }
                    Reply(8); State = RecvState.Finishing; break;
                case 7: case 16: case 19: Abort("Sender aborted the transfer", false); break;
                case 6: if (_file == null) Ready(); else Reply(9, (uint)_received); break;
            }
        }

        private void BeginData(byte type)
        {
            _data = true; _dataType = type; _packet.Clear(); _escaped = false; _ending = 0; _crcRemaining = 0;
        }

        private void ReadData(byte b)
        {
            if (ZmodemProtocol.IsFlow(b)) return;
            if (!_escaped && b == 24) { _escaped = true; return; }
            if (_escaped)
            {
                _escaped = false;
                if (_crcRemaining == 0 && b >= 0x68 && b <= 0x6b)
                {
                    _ending = b; _packet.Add(b); _crcRemaining = _crc32 ? 4 : 2; return;
                }
                byte value;
                if (!ZmodemProtocol.Unescape(b, out value)) { Retry(); return; }
                b = value;
            }
            _packet.Add(b);
            if (_crcRemaining > 0)
            {
                if (--_crcRemaining > 0) return;
                byte[] packet = _packet.ToArray();
                int length = packet.Length - (_crc32 ? 4 : 2) - 1;
                if (!ZmodemProtocol.ValidCrc(packet, length + 1, _crc32)) { Retry(); return; }
                byte ending = _ending, type = _dataType;
                _data = ending == 0x69 || ending == 0x6a;
                _packet.Clear(); _ending = 0; _errors = 0;
                if (type == 4) OpenFile(packet, length);
                else if (type == 2) Reply(3, 1);
                else if (_file != null)
                {
                    if (_received + length > uint.MaxValue || (_fileSize >= 0 && _received + length > _fileSize))
                    { Abort("File exceeds declared size or ZMODEM 4 GiB limit"); return; }
                    try { _file.Write(packet, 0, length); _received += length; }
                    catch (Exception ex) { Abort(ex.Message); return; }
                    Progress?.Invoke(this, new ZmodemProgressEventArgs { FileName = CurrentFileName, FileSize = _fileSize,
                        BytesTransferred = _received, Percentage = _fileSize > 0 ? 100.0 * _received / _fileSize : 0 });
                    if (ending == 0x6a || ending == 0x6b) Reply(3, (uint)_received);
                }
            }
            else if (_packet.Count > 65536) Abort("ZMODEM subpacket exceeds 64 KiB");
        }

        private void Retry()
        {
            _data = false; _packet.Clear(); _header.Clear(); _escaped = false;
            if (++_errors > 20) { Abort("Too many invalid ZMODEM packets"); return; }
            if (_file == null) Reply(6); else Reply(9, (uint)_received);
        }

        private void OpenFile(byte[] payload, int count)
        {
            try
            {
                int end = Array.IndexOf(payload, (byte)0, 0, count);
                if (end <= 0) { Abort("Missing ZMODEM filename"); return; }
                string name = SafeFileName(new UTF8Encoding(false, true).GetString(payload, 0, end));
                string meta = Encoding.ASCII.GetString(payload, end + 1, count - end - 1).TrimEnd('\0');
                string sizeText = meta.Split(' ')[0];
                long size = -1;
                if (sizeText.Length > 0 && (!long.TryParse(sizeText, NumberStyles.None, CultureInfo.InvariantCulture, out size) || size > uint.MaxValue))
                { Abort("Invalid file size or file exceeds ZMODEM 4 GiB limit"); return; }
                CleanupFile();
                CurrentFileName = name; _fileSize = size; _received = 0; SavedPath = null;
                _temporary = Path.Combine(_saveDir, ".gdterm-zmodem-" + Guid.NewGuid().ToString("N") + ".part");
                _file = new FileStream(_temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                State = RecvState.Receiving;
                FileStarted?.Invoke(this, new ZmodemFileEventArgs { FileName = name, FileSize = size });
                Reply(9);
            }
            catch (Exception ex) { Abort(ex.Message); }
        }

        private void CompleteFile()
        {
            try
            {
                _file.Flush(); _file.Dispose(); _file = null;
                string stem = Path.GetFileNameWithoutExtension(CurrentFileName), extension = Path.GetExtension(CurrentFileName);
                for (int n = 0; n <= 10000; n++)
                {
                    string path = Path.Combine(_saveDir, n == 0 ? CurrentFileName : stem + " (" + n + ")" + extension);
                    if (File.Exists(path) || Directory.Exists(path)) continue;
                    try { File.Move(_temporary, path); SavedPath = path; break; }
                    catch (IOException) { if (!File.Exists(path) && !Directory.Exists(path)) throw; }

                }
                if (SavedPath == null) throw new IOException("Too many filename collisions");
                _temporary = null; State = RecvState.FileDone;
                FileCompleted?.Invoke(this, new ZmodemFileEventArgs { FileName = CurrentFileName, FileSize = _received });
                Ready();
            }
            catch (Exception ex) { Abort(ex.Message); }
        }

        internal static string SafeFileName(string name)
        {
            name = name.Replace('\\', '/');
            name = name.Substring(name.LastIndexOf('/') + 1);
            var safe = new StringBuilder();
            foreach (char ch in name)
                safe.Append(char.IsControl(ch) || "<>:\"/\\|?*".IndexOf(ch) >= 0 ? '_' : ch);
            name = safe.ToString().TrimEnd(' ', '.');
            if (name.Length == 0) name = "zmodem.bin";
            if (name.Length > 180) name = name.Substring(0, 180).TrimEnd(' ', '.');
            string reserved = name.Split('.')[0].ToUpperInvariant();
            if (reserved == "CON" || reserved == "PRN" || reserved == "AUX" || reserved == "NUL"
                || (reserved.Length == 4 && (reserved.StartsWith("COM") || reserved.StartsWith("LPT"))
                    && (char.IsDigit(reserved[3]) || "¹²³".IndexOf(reserved[3]) >= 0))) name = "_" + name;
            return name;
        }

        public void Abort(string reason, bool notifySender = true)
        {
            if (State == RecvState.Aborted || _disposed) return;
            State = RecvState.Aborted; _data = false; _replies.Clear();
            CleanupFile();
            if (notifySender) _replies.Enqueue(ZmodemProtocol.CancelBytes());
            Error?.Invoke(this, new ZmodemErrorEventArgs { FileName = CurrentFileName, Error = reason });
        }

        private void CleanupFile()
        {
            try { if (_file != null) _file.Dispose(); }
            finally
            {
                _file = null;
                if (_temporary != null)
                {
                    try { File.Delete(_temporary); }
                    catch (IOException) { } catch (UnauthorizedAccessException) { }
                    _temporary = null;
                }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true; CleanupFile(); _header.Clear(); _packet.Clear(); _replies.Clear();
        }
    }
}
