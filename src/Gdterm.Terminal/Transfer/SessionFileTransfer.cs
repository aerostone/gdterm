using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Gdterm.Terminal.Transfer
{
    public enum SessionTransferOperation { Upload, Download, Command }
    public sealed class SessionTransferRequest
    {
        public SessionTransferOperation Operation;
        public string[] LocalPaths;
        public string RemotePath;
        public string LocalDirectory;
        public string Command;
        public bool UseSudo;
    }
    public sealed class SessionTransferContext
    {
        public string Host, User, Directory, Multiplexer;
        public string UserId;
        public override string ToString() { return User + "@" + Host + " : " + Directory + " (" + Multiplexer + ")"; }
    }
    public sealed class SessionTransferProgress
    {
        public string Path, SavedPath;
        public long Bytes, Total, Resumed;
    }
    public sealed class SessionTransferResult
    {
        public readonly List<string> SavedPaths = new List<string>();
        public int CommandExitCode;
        public long ResumedBytes;
        public SessionTransferContext Context;
    }

    /// <summary>One nonce-scoped operation over the existing terminal. No extra connection or credentials.</summary>
    public sealed class SessionFileTransfer : IDisposable
    {
        private readonly Action<byte[]> _send, _output;
        private readonly string _token = Guid.NewGuid().ToString("N");
        private readonly byte[] _prefix;
        private readonly List<byte> _probe = new List<byte>();
        private readonly BlockingCollection<string[]> _messages = new BlockingCollection<string[]>(128);
        private readonly object _sync = new object(), _write = new object();
        private bool _frame, _disposed;
        private volatile bool _ready, _disconnected;
        private volatile bool _remoteEnded;
        private int _cancel;
        private string _launch;
        private volatile bool _started;
        private string _partial;
        private DateTime _lastProgress;
        public bool IsBusy { get { return _started && !_disposed; } }
        public bool KeepsPartialOnCancel { get { return Volatile.Read(ref _cancel) == 2 || _disconnected; } }
        internal bool ClaimLaunch(string input)
        {
            if (_started || _launch == null || input != _launch) return false;
            _started = true; return true;
        }
        public event EventHandler<SessionTransferProgress> Progress;
        public SessionFileTransfer(Action<byte[]> send, Action<byte[]> output)
        {
            _send = send; _output = output;
            _prefix = Encoding.ASCII.GetBytes("\x1b]9;GDT1;" + _token + ";");
        }
        private static string Quote(string value) { return "'" + value.Replace("'", "'\"'\"'") + "'"; }
        private static string Resource(string name)
        {
            using (var s = typeof(SessionFileTransfer).Assembly.GetManifestResourceStream(name))
            {
                if (s == null) throw new InvalidOperationException("Missing resource: " + name);
                using (var r = new StreamReader(s)) return r.ReadToEnd();
            }
        }
        private static string Compressed(string source)
        {
            using (var m = new MemoryStream())
            {
                using (var gz = new GZipStream(m, CompressionMode.Compress, true))
                { byte[] b = Encoding.UTF8.GetBytes(source); gz.Write(b, 0, b.Length); }
                return Convert.ToBase64String(m.ToArray());
            }
        }
        public string LaunchCommand(bool sudo)
        {
            string py = "import sys;sys.path=[p for p in sys.path if p];import base64,zlib;exec(zlib.decompress(base64.b64decode('" + Compressed(Resource("Gdterm.SessionLoader")) + "'),31))";
            string inner = "python3 -ES -c " + Quote(py) + " " + Quote(_token)
                + " \"${TMUX-}\" \"${STY-}\" \"${TMUX_PANE-}\"";
            string failed = Convert.ToBase64String(Encoding.UTF8.GetBytes("Python 3 unavailable or helper could not start."));
            string command = inner + " || printf '\\033]9;GDT1;" + _token + ";E|" + failed + "\\007'\r";
            if (Encoding.UTF8.GetByteCount(command) > 4000) throw new InvalidOperationException("Bootstrap exceeds PTY line limit");
            _launch = command;
            return command;
        }
        public void Feed(byte[] bytes)
        {
            lock (_sync)
            {
                if (_disposed) { _output(bytes); return; }
                var plain = new List<byte>();
                foreach (byte b in bytes)
                {
                    if (_frame)
                    {
                        if (b == 7)
                        {
                            string raw = Encoding.ASCII.GetString(_probe.ToArray());
                            _probe.Clear(); _frame = false;
                            try
                            {
                                AcceptFrame(raw);
                            }
                            catch (FormatException) { _disconnected = true; }
                        }
                        else if (_probe.Count >= 131072) { _disconnected = true; _probe.Clear(); _frame = false; }
                        else _probe.Add(b);
                        continue;
                    }
                    _probe.Add(b);
                    while (_probe.Count > 0)
                    {
                        bool matches = _probe.Count <= _prefix.Length;
                        for (int i = 0; matches && i < _probe.Count; i++) matches = _probe[i] == _prefix[i];
                        if (matches)
                        {
                            if (_probe.Count == _prefix.Length) { _probe.Clear(); _frame = true; }
                            break;
                        }
                        plain.Add(_probe[0]); _probe.RemoveAt(0);
                    }
                }
                if (plain.Count > 0) _output(plain.ToArray());
            }
        }
        private void AcceptFrame(string raw)
        {
            string[] parts = raw.Split('|');
            for (int i = 1; i < parts.Length; i++) parts[i] = Encoding.UTF8.GetString(Convert.FromBase64String(parts[i]));
            if (parts[0] == "R") _ready = true;
            if (parts[0] == "E" || parts[0] == "S" || parts[0] == "Z") _remoteEnded = true;
            if (!_messages.TryAdd(parts)) _disconnected = true;
        }
        private void Write(string text)
        {
            lock (_write)
            {
                if (_disconnected) throw new IOException("SSH connection closed; retry from the same remote host to resume");
                _send(Encoding.ASCII.GetBytes(text));
            }
        }
        private void Send(string kind, params string[] values)
        {
            if (Volatile.Read(ref _cancel) != 0) throw new OperationCanceledException();
            var text = new StringBuilder(kind);
            foreach (string v in values) text.Append('|').Append(Convert.ToBase64String(Encoding.UTF8.GetBytes(v ?? "")));
            text.Append('\n');
            if (text.Length >= 131072) throw new IOException("Request exceeds protocol input limit");
            Write(text.ToString());
        }
        private string[] Receive(string expected = null, int seconds = 60)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(seconds);
            while (DateTime.UtcNow < deadline)
            {
                if (_disconnected) throw new IOException("SSH connection closed; partial file retained for verified resume");
                if (Volatile.Read(ref _cancel) != 0) throw new OperationCanceledException();
                string[] message;
                if (!_messages.TryTake(out message, 100)) continue;
                if (message[0] == "W") { deadline = DateTime.UtcNow.AddSeconds(seconds); continue; }
                if (message[0] == "E") throw new IOException(message.Length > 1 ? message[1] : "Remote operation failed");
                if (message[0] == "S") throw new OperationCanceledException();
                if (expected != null && message[0] != expected) throw new IOException("Expected " + expected + ", got " + message[0]);
                return message;
            }
            throw new TimeoutException("Remote operation timed out");
        }
        public Task<SessionTransferResult> RunAsync(SessionTransferRequest request, Func<SessionTransferContext, bool> confirm)
        { return Task.Run(() => Run(request, confirm)); }
        private SessionTransferResult Run(SessionTransferRequest request, Func<SessionTransferContext, bool> confirm)
        {
            try
            {
                Receive("R", 300);
                string payload = Compressed(Resource("Gdterm.SessionFiles"));
                for (int i = 0; i < payload.Length; i += 512)
                { Write(payload.Substring(i, Math.Min(512, payload.Length - i)) + "\n"); Receive("A"); }
                Write(".\n");
                string[] h = Receive("H");
                var result = new SessionTransferResult { Context = new SessionTransferContext { Host = h[1], User = h[2], Directory = h[3], UserId = h[4], Multiplexer = h[5] } };
                if (confirm != null && !confirm(result.Context)) { Cancel(false); throw new OperationCanceledException(); }
                if (request.Operation == SessionTransferOperation.Upload) Upload(request, result);
                else if (request.Operation == SessionTransferOperation.Download) Download(request, result);
                else if (!request.UseSudo) Capture(request, result);
                else throw new IOException("sudo is available for selected files only");
                Receive("Z");
                Receive("B");
                return result;
            }
            catch
            {
                // Keep disconnect/failure partials, delete only explicit cancellation.
                if (!_disconnected && _ready && !_remoteEnded && Volatile.Read(ref _cancel) == 0) Cancel(true);
                DrainStop();
                if ((Volatile.Read(ref _cancel) == 1 || request.Operation == SessionTransferOperation.Command) && _partial != null)
                { try { File.Delete(_partial); } catch (IOException) { } }
                throw;
            }
        }
        private void Report(string path, long bytes, long total, long resumed = 0, string saved = null)
        {
            if (saved == null && bytes != total && (DateTime.UtcNow - _lastProgress).TotalMilliseconds < 100) return;
            _lastProgress = DateTime.UtcNow;
            Progress?.Invoke(this, new SessionTransferProgress { Path = path, Bytes = bytes, Total = total, Resumed = resumed, SavedPath = saved });
        }
        private void Upload(SessionTransferRequest request, SessionTransferResult result)
        {
            Send(request.UseSudo ? "SU" : "U", request.RemotePath); Receive("T"); int count = 0;
            foreach (string source in request.LocalPaths)
                foreach (string[] item in SessionTransferFiles.Walk(source, Path.GetFileName(source.TrimEnd(Path.DirectorySeparatorChar))))
                {
                    if (++count > 100000) throw new IOException("Too many files");
                    if (item[0] == "M") { Send("M", item[2]); Receive("A"); continue; }
                    using (var f = new FileStream(item[1], FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        long size = f.Length; string hash = Hash(f);
                        Send("F", item[2], size.ToString(CultureInfo.InvariantCulture), hash);
                        string[] offset = Receive();
                        if (offset[0] == "K") { result.SavedPaths.Add(offset[1]); continue; }
                        if (offset[0] != "O") throw new IOException("Invalid resume response");
                        long position = long.Parse(offset[1], CultureInfo.InvariantCulture);
                        if (position < 0 || position > size) throw new IOException("Invalid resume offset");
                        if (Hash(f, position) != offset[2]) position = 0;
                        long resumed = position; result.ResumedBytes += resumed;
                        Send("O", position.ToString(CultureInfo.InvariantCulture)); f.Position = position;
                        var buffer = new byte[result.Context.Multiplexer == "shell" ? 49152 : 1536];
                        while (position < size)
                        {
                            int n = f.Read(buffer, 0, (int)Math.Min(buffer.Length, size - position));
                            if (n == 0) throw new IOException("Source file changed");
                            Send("D", Convert.ToBase64String(buffer, 0, n)); position += n;
                            if (long.Parse(Receive("A")[1], CultureInfo.InvariantCulture) != position) throw new IOException("Invalid acknowledgement");
                            Report(item[2], position, size, resumed);
                        }
                        if (f.Length != size || Hash(f) != hash) throw new IOException("Source file changed");
                        Send("V"); string saved = Receive("K")[1]; result.SavedPaths.Add(saved);
                        Report(item[2], size, size, resumed, saved);
                    }
                }
            Send("Q");
        }
        private void Download(SessionTransferRequest request, SessionTransferResult result)
        {
            SessionTransferFiles.NoLinks(request.LocalDirectory); Directory.CreateDirectory(request.LocalDirectory);
            Send(request.UseSudo ? "SG" : "G", request.RemotePath); int count = 0;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (true)
            {
                string[] m = Receive(); if (m[0] == "Q") break;
                if (++count > 100000) throw new IOException("Too many files");
                if (m[0] != "M" && m[0] != "F") throw new IOException("Invalid file metadata");
                string target = SessionTransferFiles.Child(request.LocalDirectory, m[1]);
                if (!names.Add(target)) throw new IOException("Target name collision: " + m[1]);
                if (m[0] == "M") { Directory.CreateDirectory(target); Send("A"); continue; }
                long size = long.Parse(m[2], CultureInfo.InvariantCulture); string hash = m[3];
                if (size < 0 || hash.Length != 64) throw new IOException("Invalid file size/hash");
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                if (File.Exists(target))
                    using (var existing = File.OpenRead(target))
                        if (existing.Length == size && Hash(existing) == hash)
                        { Send("K"); result.SavedPaths.Add(target); continue; }
                _partial = SessionTransferFiles.Partial(target, result.Context.Host + "\0" + result.Context.UserId + "\0" + m[4]);
                SessionTransferFiles.NoLinks(_partial);
                using (var f = new FileStream(_partial, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                {
                    if (f.Length > size) f.SetLength(0);
                    Send("O", f.Length.ToString(CultureInfo.InvariantCulture), Hash(f));
                    long position = long.Parse(Receive("O")[1], CultureInfo.InvariantCulture);
                    if (position < 0 || position > f.Length) throw new IOException("Invalid resume offset");
                    long resumed = position; result.ResumedBytes += resumed; f.SetLength(position); f.Position = position;
                    while (position < size)
                    {
                        byte[] b = Convert.FromBase64String(Receive("D")[1]);
                        if (b.Length == 0 || b.Length > 49152 || position + b.Length > size) throw new IOException("Invalid data block");
                        f.Write(b, 0, b.Length); position += b.Length; Send("A", position.ToString(CultureInfo.InvariantCulture));
                        Report(m[1], position, size, resumed);
                    }
                    string finalHash = Receive("V")[1]; f.Flush(true);
                    if (finalHash != hash || Hash(f) != hash) throw new IOException("SHA-256 mismatch");
                }
                string saved = SessionTransferFiles.Publish(_partial, target); _partial = null; result.SavedPaths.Add(saved);
                Send("K"); Report(m[1], size, size, 0, saved);
            }
        }
        private void Capture(SessionTransferRequest request, SessionTransferResult result)
        {
            SessionTransferFiles.NoLinks(request.LocalDirectory); Directory.CreateDirectory(request.LocalDirectory);
            string target = SessionTransferFiles.Child(request.LocalDirectory, "command-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".log");
            _partial = target + "." + _token + ".part";
            Send("C", request.Command);
            using (var f = new FileStream(_partial, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                long position = 0;
                while (true)
                {
                    string[] m = Receive(null, 300);
                    if (m[0] == "V")
                    {
                        f.Flush(true);
                        if (long.Parse(m[1], CultureInfo.InvariantCulture) != position || m[2] != Hash(f)) throw new IOException("Command output SHA-256 mismatch");
                        result.CommandExitCode = int.Parse(m[3], CultureInfo.InvariantCulture); break;
                    }
                    if (m[0] != "D") throw new IOException("Invalid command stream");
                    byte[] bytes = Convert.FromBase64String(m[1]);
                    if (bytes.Length > 24576) throw new IOException("Command output block too large");
                    f.Write(bytes, 0, bytes.Length); position += bytes.Length; Send("A"); Report("stdout + stderr", position, -1);
                }
            }
            string saved = SessionTransferFiles.Publish(_partial, target); _partial = null; result.SavedPaths.Add(saved); Send("K");
        }
        public void Cancel(bool keepPartial)
        {
            if (Interlocked.CompareExchange(ref _cancel, keepPartial ? 2 : 1, 0) != 0) return;
            if (_remoteEnded) return;
            try { Write(_ready ? (keepPartial ? "P\n" : "X\n") : "\x03"); } catch (IOException) { }
        }
        private void DrainStop()
        {
            if (_disconnected || !_ready) return;
            DateTime until = DateTime.UtcNow.AddSeconds(4);
            while (DateTime.UtcNow < until)
            {
                string[] m;
                if (_messages.TryTake(out m, 100) && m[0] == "B") return;
            }
        }
        private string Hash(Stream stream, long count = -1)
        {
            return SessionTransferFiles.Hash(stream, count, () =>
            {
                if (_disconnected) throw new IOException("SSH connection closed");
                if (Volatile.Read(ref _cancel) != 0) throw new OperationCanceledException();
            });
        }
        public void Disconnect() { _disconnected = true; }
        public void Dispose()
        {
            lock (_sync) { if (_disposed) return; _disposed = true; _ready = false; _probe.Clear(); }
        }
    }
}
