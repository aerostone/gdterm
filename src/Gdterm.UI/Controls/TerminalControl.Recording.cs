using System;
using Gdterm.Core;
using Gdterm.Core.Recording;
using Gdterm.Terminal;
using Gdterm.UI.Diagnostics;
using Gdterm.UI.Services;

namespace Gdterm.UI.Controls
{
    /// <summary>WinForms adapter for the same capture service used by the modern desktop.</summary>
    public partial class TerminalControl
    {
        private readonly TerminalCapture _capture = new TerminalCapture();
        public bool IsSessionRecording { get { return _capture.IsRecording; } }
        public string SessionRecordingPath { get { return _capture.RecordingPath; } }
        private void InitializeCapture()
        {
            _capture.Failed += ex => {
                DiagLog.Swallowed("TerminalControl.Capture", ex);
                try { if (!_disposed) BeginInvoke(new Action(() => ToastNotifier.Warning(L10n.T("终端记录已停止：") + ex.Message))); }
                catch (Exception) { }
            };
        }
        public string StartSessionRecording(string directory)
        {
            if (_disposed || !IsConnected || string.IsNullOrEmpty(directory)) return null;
            try
            {
                return _capture.StartRecording(directory, new SessionRecordingHeader {
                    Columns = _cellRenderer != null ? _cellRenderer.Columns : (_renderer != null ? _renderer.Columns : 80),
                    Rows = _cellRenderer != null ? _cellRenderer.Rows : (_renderer != null ? _renderer.Rows : 24),
                    Host = _config?.Host, ConnectionName = _config?.Name, StartedUtc = DateTime.UtcNow
                });
            }
            catch (Exception ex) { DiagLog.Swallowed("TerminalControl.StartSessionRecording", ex); return null; }
        }
        public void StopSessionRecording() { _capture.StopRecording(); }
        private void RecordOutput(string text) { _capture.Output(text); }
        private void RecordInput(string text) { _capture.Input(text); }
        private void RecordInputBytes(byte[] data) { _capture.Input(data); }
    }
}
