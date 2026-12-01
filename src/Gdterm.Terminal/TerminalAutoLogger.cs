using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Gdterm.Terminal
{
    /// <summary>Opt-in readable terminal log. Output events are chunks, not lines.</summary>
    public sealed class TerminalAutoLogger : IDisposable
    {
        private readonly object sync = new object();
        private readonly StringBuilder line = new StringBuilder();
        private readonly Queue<string> files = new Queue<string>();
        private StreamWriter writer;
        private bool disposed, carriage;
        private int escape;
        private string prefix, currentPath;
        private long bytes;
        public bool IsRecording { get { lock (sync) return writer != null; } }
        public string CurrentLogPath { get { lock (sync) return currentPath; } }
        public long BytesWritten { get { lock (sync) return bytes; } }
        public string LogDirectory { get; set; }
        public long MaxFileSizeBytes { get; set; } = 10 * 1024 * 1024;
        public int MaxFileCount { get; set; } = 3;
        public bool EnableTimestamp { get; set; } = true;
        public string DateFormat { get; set; } = "yyyy-MM-dd HH:mm:ss.fff";
        public event Action<string> LogFileRotated;
        public event Action<int> DataWritten;
        public TerminalAutoLogger(string directory) { LogDirectory = directory; }

        public void StartRecording(string hostName, string connectionName = null)
        {
            lock (sync)
            {
                if (disposed) throw new ObjectDisposedException(nameof(TerminalAutoLogger));
                StopRecording(); files.Clear(); line.Clear(); escape = 0; carriage = false;
                Directory.CreateDirectory(LogDirectory);
                prefix = SafeName(connectionName ?? hostName) + "_" + SafeName(hostName);
                OpenFile();
                writer.WriteLine("# gdterm terminal log");
                writer.WriteLine("# Host: " + (hostName ?? "").Replace('\r', ' ').Replace('\n', ' '));
                writer.WriteLine("# Started: " + DateTime.Now.ToString(DateFormat, CultureInfo.InvariantCulture));
            }
        }

        private void OpenFile()
        {
            string path = Path.Combine(LogDirectory, prefix + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture)
                + "_" + Guid.NewGuid().ToString("N") + ".log");
            writer = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read), new UTF8Encoding(false)) { AutoFlush = true };
            currentPath = path; bytes = 0; files.Enqueue(path);
            // Only this session's segments are eligible. Never delete another host's logs.
            while (files.Count > Math.Max(1, MaxFileCount)) File.Delete(files.Dequeue());
        }

        public void LogOutput(string text)
        {
            lock (sync)
            {
                if (writer == null || disposed || string.IsNullOrEmpty(text)) return;
                foreach (char ch in text)
                {
                    if (escape != 0)
                    {
                        if (escape == 1) escape = ch == '[' ? 2 : (ch == ']' || ch == 'P' || ch == '_' || ch == '^') ? 3 : 0;
                        else if (escape == 2) { if (ch >= '@' && ch <= '~') escape = 0; }
                        else if (escape == 3) { if (ch == '\x07') escape = 0; else if (ch == '\x1b') escape = 4; }
                        else escape = ch == '\\' ? 0 : 3;
                        continue;
                    }
                    if (ch == '\x1b') { escape = 1; continue; }
                    if (ch == '\n') { WriteLine(); carriage = false; continue; }
                    if (ch == '\r') { carriage = true; continue; }
                    if (carriage) { line.Clear(); carriage = false; }
                    if (ch == '\b') { if (line.Length > 0) line.Length--; }
                    else if (!char.IsControl(ch) || ch == '\t') line.Append(ch);
                    if (line.Length >= 65536) WriteLine(); // Bound output without a newline.
                }
                DataWritten?.Invoke(text.Length);
            }
        }

        private void WriteLine()
        {
            string text = (EnableTimestamp ? "[" + DateTime.Now.ToString(DateFormat, CultureInfo.InvariantCulture) + "] " : "") + line;
            writer.WriteLine(text); bytes += Encoding.UTF8.GetByteCount(text + writer.NewLine); line.Clear();
            if (MaxFileSizeBytes > 0 && bytes >= MaxFileSizeBytes)
            {
                writer.Dispose(); writer = null; OpenFile(); LogFileRotated?.Invoke(currentPath);
            }
        }

        public void StopRecording()
        {
            lock (sync)
            {
                if (writer == null) return;
                try
                {
                    if (line.Length > 0) WriteLine();
                    writer.WriteLine("# Ended: " + DateTime.Now.ToString(DateFormat, CultureInfo.InvariantCulture));
                }
                finally { writer?.Dispose(); writer = null; currentPath = null; line.Clear(); escape = 0; carriage = false; }
            }
        }
        internal static string SafeName(string value)
        {
            var safe = new StringBuilder();
            foreach (char c in value ?? "session")
            {
                if (safe.Length == 60) break;
                safe.Append(char.IsControl(c) || " \\/:*?\"<>|".IndexOf(c) >= 0 ? '_' : c);
            }
            string name = safe.ToString().Trim('.', '_');
            return name.Length == 0 ? "session" : name;
        }
        public void Dispose() { lock (sync) { if (disposed) return; disposed = true; StopRecording(); } }
    }
}
