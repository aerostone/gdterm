using System;
using System.Collections.Generic;
using System.Threading;
using Gdterm.Core;

namespace Gdterm.Terminal.Transfer
{
    /// <summary>Owns byte routing, directory-confirmation state, timeout and receiver lifetime.</summary>
    internal sealed class ZmodemTransfer : IDisposable
    {
        internal readonly object SyncRoot = new object();
        private readonly Action<byte[]> _output, _send;
        private readonly Action<string> _notice;
        private readonly List<byte> _probe = new List<byte>();
        private ZmodemReceiver _receiver;
        private ZmodemSender _sender;
        private bool _waitingSend;
        private Timer _timer;
        private bool _waiting, _disposed;
        private DateTime _lastData, _waitingSince, _lastProgress;
        internal event EventHandler ReceiveRequested;
        internal event EventHandler SendRequested;
        internal bool IsBusy { get { lock (SyncRoot) return _waiting || _waitingSend || _receiver != null || _sender != null; } }
        internal bool IsWaiting { get { lock (SyncRoot) return _waiting; } }
        internal bool IsWaitingSend { get { lock (SyncRoot) return _waitingSend; } }

        internal ZmodemTransfer(Action<byte[]> output, Action<byte[]> send, Action<string> notice)
        { _output = output; _send = send; _notice = notice; }

        internal void Feed(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return;
            lock (SyncRoot)
            {
                if (_disposed) return;
                _lastData = DateTime.UtcNow;
                if (_waiting) return; // sz is waiting for ZRINIT; repeated requests are not terminal text.
                if (_waitingSend) return;
                if (_sender != null) { if (_sender.Done) _output(bytes); else _sender.Feed(bytes); return; }
                if (_receiver != null) { Receive(bytes, 0, bytes.Length); return; }
                var text = new List<byte>();
                for (int i = 0; i < bytes.Length; i++)
                {
                    _probe.Add(bytes[i]);
                    while (_probe.Count > 0)
                    {
                        int used = 0; byte type = 0; uint position = 0; bool crc32 = false;
                        int result = _probe[0] == ZmodemProtocol.Pad
                            ? ZmodemProtocol.Header(_probe, 0, out used, out type, out position, out crc32) : 0;
                        // Keep only a bounded possible header. Require a CRC-valid ZRQINIT.
                        if (result < 0 && _probe.Count <= 64) break;
                        if (result == 1)
                        {
                            if (type == 1)
                            {
                                _probe.Clear(); _waitingSend = true; _waitingSince = DateTime.UtcNow;
                                EnsureTimer();
                                if (text.Count > 0) _output(text.ToArray());
                                SendRequested?.Invoke(this, EventArgs.Empty);
                                return;
                            }
                            if (type == 0)
                            {
                                _probe.Clear(); _waiting = true; _waitingSince = DateTime.UtcNow;
                                EnsureTimer();
                                if (text.Count > 0) _output(text.ToArray());
                                ReceiveRequested?.Invoke(this, EventArgs.Empty);
                                // A synchronous handler can confirm immediately (headless integration tests).
                                if (_receiver != null && i + 1 < bytes.Length) Receive(bytes, i + 1, bytes.Length - i - 1);
                                return;
                            }
                        }
                        text.Add(_probe[0]); _probe.RemoveAt(0);
                    }
                }
                if (_probe.Count > 0) EnsureTimer();
                if (text.Count > 0) _output(text.ToArray());
            }
        }

        internal void StartSend(string[] paths)
        {
            lock (SyncRoot)
            {
                if (_disposed || _receiver != null || _sender != null || _waiting) throw new InvalidOperationException("Transfer already active");
                if (paths == null || paths.Length == 0) throw new ArgumentException("Select files to upload");
                var sender = new ZmodemSender(bytes => { lock (SyncRoot) _send(bytes); });
                _sender = sender; _waitingSend = false; _probe.Clear(); _lastData = DateTime.UtcNow; EnsureTimer();
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try
                    {
                        sender.Run(paths, (path, bytes, total) =>
                        {
                            if (bytes != total && (DateTime.UtcNow - _lastProgress).TotalSeconds < 2) return;
                            _lastProgress = DateTime.UtcNow;
                            _notice(path + ": " + bytes + " / " + total);
                        });
                        _notice(L10n.T("文件上传完成。"));
                    }
                    catch (Exception ex)
                    {
                        lock (SyncRoot)
                            if (ReferenceEquals(_sender, sender))
                            { try { _send(ZmodemProtocol.CancelBytes()); } catch { } _notice(ex.Message); }
                    }
                    finally { lock (SyncRoot) { if (ReferenceEquals(_sender, sender)) Reset(); sender.Dispose(); } }
                });
            }
        }

        internal void Start(string directory)
        {
            lock (SyncRoot)
            {
                if (_disposed) throw new ObjectDisposedException("ZmodemTransfer");
                if (_receiver != null) throw new InvalidOperationException(L10n.T("已有接收在进行中"));
                var receiver = new ZmodemReceiver();
                try { receiver.Start(directory); }
                catch { receiver.Dispose(); throw; }
                _receiver = receiver; _waiting = false; _probe.Clear();
                _lastData = DateTime.UtcNow; _lastProgress = DateTime.MinValue;
                receiver.FileStarted += (s, e) => _notice(L10n.Tf("开始接收：{0}（{1} 字节）", e.FileName, e.FileSize));
                receiver.Progress += (s, e) =>
                {
                    if ((DateTime.UtcNow - _lastProgress).TotalSeconds < 2) return;
                    _lastProgress = DateTime.UtcNow;
                    _notice(L10n.Tf("已接收：{0}，{1} / {2} 字节", e.FileName, e.BytesTransferred, e.FileSize));
                };
                receiver.FileCompleted += (s, e) => _notice(L10n.Tf("文件已保存：{0}（{1} 字节）", receiver.SavedPath, e.FileSize));
                receiver.Error += (s, e) => _notice(L10n.Tf("文件接收失败：{0}", e.Error));
                EnsureTimer();
                try { SendReplies(); }
                catch { Reset(); throw; }
            }
        }

        private void Receive(byte[] data, int offset, int count)
        {
            try
            {
                _receiver.Feed(data, offset, count);
                SendReplies();
                if (_receiver.State == ZmodemReceiver.RecvState.Done || _receiver.State == ZmodemReceiver.RecvState.Aborted)
                {
                    byte[] tail = _receiver.TakeTrailingOutput();
                    Reset();
                    if (tail.Length > 0) Feed(tail);
                }
            }
            catch (Exception ex)
            {
                Cancel(L10n.Tf("文件接收失败：{0}", ex.Message));
            }
        }

        private void SendReplies()
        {
            byte[] bytes;
            while (_receiver != null && (bytes = _receiver.TakeReply()) != null) _send(bytes);
        }

        internal void Cancel(string reason)
        {
            lock (SyncRoot)
            {
                if (_disposed || !IsBusy) return;
                try { _send(ZmodemProtocol.CancelBytes()); }
                finally { Reset(); _notice(reason); }
            }
        }

        private void EnsureTimer()
        {
            if (_timer == null) _timer = new Timer(CheckTimeout, null, 1000, 1000);
        }

        private void CheckTimeout(object state) { CheckTimeout(DateTime.UtcNow); }

        internal void CheckTimeout(DateTime now)
        {
            lock (SyncRoot)
            {
                if (_disposed) return;
                try
                {
                    if ((_waiting || _waitingSend) && (now - _waitingSince).TotalMinutes >= 5
                        || (_receiver != null || _sender != null) && (now - _lastData).TotalSeconds >= 60)
                        Cancel(L10n.T("文件接收超时，已取消。"));
                    else if (_receiver != null && _receiver.State == ZmodemReceiver.RecvState.Finishing && (now - _lastData).TotalSeconds >= 3)
                        Reset(); // file was already verified; some senders omit the final OO.
                    else if (!IsBusy && _probe.Count > 0 && (now - _lastData).TotalSeconds >= 2)
                    { byte[] text = _probe.ToArray(); _probe.Clear(); _output(text); }
                    if (!IsBusy && _probe.Count == 0 && _timer != null) { _timer.Dispose(); _timer = null; }
                }
                catch (Exception ex)
                {
                    Reset();
                    Gdterm.Terminal.Diagnostics.TerminalLog.Swallowed("ZmodemTransfer.Timeout", ex);
                }
            }
        }

        private void Reset()
        {
            if (_receiver != null) _receiver.Dispose();
            if (_sender != null) _sender.Dispose();
            _sender = null; _receiver = null; _waiting = false; _waitingSend = false; _probe.Clear();
        }

        internal void Disconnect()
        {
            lock (SyncRoot)
            {
                bool active = IsBusy;
                Reset();
                if (active) _notice(L10n.T("连接已断开，未完成的接收已取消。"));
            }
        }

        public void Dispose()
        {
            lock (SyncRoot)
            {
                if (_disposed) return;
                _disposed = true; Reset();
                if (_timer != null) _timer.Dispose();
                _timer = null;
            }
        }
    }
}
