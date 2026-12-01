using System;
using System.IO;
using System.Text;
using System.Threading;
using Gdterm.Core.Recording;

namespace Gdterm.Terminal
{
    /// <summary>Shared opt-in capture, bounded flushing, and lifecycle for both desktop hosts.</summary>
    public sealed class TerminalCapture : IDisposable
    {
        private readonly object sync = new object();
        private SessionRecordingWriter recording;
        private TerminalAutoLogger logger;
        private Timer flush;
        private bool disposed;
        public event Action<Exception> Failed;
        public bool IsRecording { get { lock (sync) return recording != null; } }
        public bool IsLogging { get { lock (sync) return logger?.IsRecording == true; } }
        public string RecordingPath { get { lock (sync) return recording?.Path; } }
        public string LogPath { get { lock (sync) return logger?.CurrentLogPath; } }

        public string StartRecording(string directory, SessionRecordingHeader header)
        {
            lock (sync)
            {
                if (disposed) throw new ObjectDisposedException(nameof(TerminalCapture));
                if (recording != null) return recording.Path;
                if (header == null) throw new ArgumentNullException(nameof(header));
                string path = Path.Combine(directory, TerminalAutoLogger.SafeName(header.ConnectionName) + "_"
                    + TerminalAutoLogger.SafeName(header.Host) + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss")
                    + "_" + Guid.NewGuid().ToString("N") + ".gtr");
                recording = new SessionRecordingWriter(path, header);
                flush = new Timer(_ => Flush(), null, 1000, 1000);
                return path;
            }
        }
        public void StartLog(string directory, string host, string name)
        {
            lock (sync)
            {
                if (disposed) throw new ObjectDisposedException(nameof(TerminalCapture));
                if (logger != null) return;
                var candidate = new TerminalAutoLogger(directory);
                try { candidate.StartRecording(host, name); logger = candidate; }
                catch { candidate.Dispose(); throw; }
            }
        }
        public void Output(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            lock (sync)
            {
                Write(SessionFrameKind.Output, Encoding.UTF8.GetBytes(text));
                try { logger?.LogOutput(text); }
                catch (Exception ex) { StopLog(); Report(ex); }
            }
        }
        public void Input(byte[] bytes) { lock (sync) Write(SessionFrameKind.Input, bytes); }
        public void Input(string text) { if (!string.IsNullOrEmpty(text)) Input(Encoding.UTF8.GetBytes(text)); }
        private void Write(SessionFrameKind kind, byte[] bytes)
        {
            try { recording?.Append(kind, bytes); }
            catch (Exception ex) { StopRecording(); Report(ex); }
        }
        private void Flush()
        {
            lock (sync)
            {
                try { recording?.Flush(); }
                catch (Exception ex) { StopRecording(); Report(ex); }
            }
        }
        public void StopRecording()
        {
            lock (sync)
            {
                var old = recording; recording = null;
                flush?.Dispose(); flush = null;
                try { old?.Dispose(); } catch (Exception ex) { Report(ex); }
            }
        }
        public void StopLog()
        {
            lock (sync)
            {
                var old = logger; logger = null;
                try { old?.Dispose(); } catch (Exception ex) { Report(ex); }
            }
        }
        public void Stop() { lock (sync) { StopRecording(); StopLog(); } }
        private void Report(Exception error) { try { Failed?.Invoke(error); } catch { } }
        public void Dispose() { lock (sync) { if (disposed) return; disposed = true; Stop(); } }
    }
}
