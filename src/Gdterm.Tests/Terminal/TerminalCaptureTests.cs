using System;
using System.IO;
using System.Text;
using Gdterm.Core.Recording;
using Gdterm.Terminal;

namespace Gdterm.Tests.Terminal
{
    public static class TerminalCaptureTests
    {
        public static void Run()
        {
            string dir = Path.Combine(Path.GetTempPath(), "gdterm-capture-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string path = Path.Combine(dir, "keep.gtr");
                File.WriteAllText(path, "previous evidence");
                bool rejected = false;
                try { using (var writer = new SessionRecordingWriter(path, new SessionRecordingHeader())) { } }
                catch (IOException) { rejected = true; }
                Assert.True(rejected && File.ReadAllText(path) == "previous evidence", "recording never overwrites existing evidence");
                string[] badHeaders = { "not-json", "[]", "{\"v\":-1}", "{\"v\":1.5}", "{\"v\":4294967297}", "{\"v\":1,\"cols\":2147483647}" };
                foreach (string header in badHeaders)
                {
                    File.WriteAllText(path, "GTR1\n" + header + "\n");
                    string error;
                    Assert.True(SessionRecording.TryLoad(path, out error) == null, "unsafe recording header rejected: " + header);
                }
                File.WriteAllText(path, "GTR1\n{\"v\":1}\no 20 YQ==\no 10 Yg==\no 30 Yw==\n");
                var rec = SessionRecording.Load(path);
                Assert.Equal(2, rec.Frames.Count, "backwards timestamp skipped");
                Assert.Equal(1, rec.SkippedLines, "backwards timestamp reported");
                using (var logger = new TerminalAutoLogger(dir) { EnableTimestamp = false })
                {
                    logger.StartRecording("host", "one");
                    path = logger.CurrentLogPath;
                    logger.LogOutput("hel\x1b[3"); logger.LogOutput("1mlo\x1b[0m\r"); logger.LogOutput("\nworld");
                    logger.StopRecording();
                    string content = File.ReadAllText(path);
                    Assert.Contains(content.Replace("\r\n", "\n"), "hello\nworld", "log joins chunks and strips split ANSI");
                    Assert.NotContains(content, "\x1b", "log has no raw ANSI");
                    logger.StartRecording("host", "one");
                    Assert.True(logger.CurrentLogPath != path, "text logs have unique names");
                }
                using (var capture = new TerminalCapture())
                {
                    Assert.True(!capture.IsRecording && !capture.IsLogging, "capture defaults off");
                    capture.Output("no consent");
                    path = capture.StartRecording(dir, new SessionRecordingHeader { ConnectionName = "a/b:c", Host = "h" });
                    capture.Output("\x1b[31m中文\x1b[0m"); capture.Input("secret\r"); capture.Input(new byte[] { 0x1b, 0xff, 0x80 }); capture.Stop();
                    rec = SessionRecording.Load(path);
                    Assert.Equal(3, rec.Frames.Count, "capture preserves output and audit input");
                    Assert.Equal((byte)0xff, rec.Frames[2].Data[1], "byte input capture never decodes invalid UTF-8");
                    Assert.True(rec.EndedUtc.HasValue, "capture stop writes footer");
                    string previous = File.ReadAllText(path);
                    capture.Output("after stop"); capture.Input("after stop");
                    Assert.Equal(previous, File.ReadAllText(path), "stop prevents all later writes");
                    Assert.True(capture.StartRecording(dir, new SessionRecordingHeader()) != path, "restart has distinct evidence");
                    capture.Stop();
                }
                string unrelated = Path.Combine(dir, "other-host.log"); File.WriteAllText(unrelated, "keep");
                using (var logger = new TerminalAutoLogger(dir) { EnableTimestamp = false, MaxFileSizeBytes = 2, MaxFileCount = 2 })
                {
                    logger.StartRecording("rotating-host", "rotation");
                    for (int i = 0; i < 6; i++) logger.LogOutput("ab\n");
                    logger.StopRecording();
                }
                Assert.Equal("keep", File.ReadAllText(unrelated), "rotation never removes other sessions' logs");
                Assert.True(Directory.GetFiles(dir, "rotation_*.log").Length <= 2, "rotation respects current session segment limit");
                using (var capture = new TerminalCapture())
                {
                    string invalidDirectory = Path.Combine(dir, "directory-is-file"); File.WriteAllText(invalidDirectory, "keep");
                    bool failed = false;
                    try { capture.StartRecording(invalidDirectory, new SessionRecordingHeader()); } catch (IOException) { failed = true; }
                    Assert.True(failed && !capture.IsRecording, "failed start leaves capture off");
                    capture.StartRecording(dir, new SessionRecordingHeader()); capture.Dispose();
                    Assert.True(!capture.IsRecording, "dispose finalizes capture");
                    bool disposed = false; try { capture.StartRecording(dir, new SessionRecordingHeader()); } catch (ObjectDisposedException) { disposed = true; }
                    Assert.True(disposed, "disposed capture cannot restart");
                }
                Playback();
            }
            finally { Directory.Delete(dir, true); }
        }

        private static void Playback()
        {
            var rec = new SessionRecording();
            rec.Frames.Add(new SessionFrame(0, SessionFrameKind.Output, Encoding.UTF8.GetBytes("a")));
            rec.Frames.Add(new SessionFrame(100, SessionFrameKind.Input, Encoding.UTF8.GetBytes("touch NEVER_EXECUTE\r")));
            rec.Frames.Add(new SessionFrame(200, SessionFrameKind.Output, Encoding.UTF8.GetBytes("中")));
            var output = new StringBuilder(); int resets = 0;
            var playback = new SessionPlayback(rec, bytes => output.Append(Encoding.UTF8.GetString(bytes)), () => { output.Clear(); resets++; });
            playback.Play(); Assert.Equal("a", output.ToString(), "zero-offset output displayed immediately");
            playback.Advance(50); playback.Pause(); playback.Advance(1000);
            Assert.Equal(50L, playback.PositionMs, "pause stops time");
            playback.Speed = 2; playback.Play(); playback.Advance(75);
            Assert.Equal("a中", output.ToString(), "input audit frames never displayed or sent");
            Assert.True(!playback.IsPlaying, "playback stops at end");
            playback.Seek(0); Assert.Equal("a", output.ToString(), "backward seek resets VT state");
            playback.Seek(long.MaxValue); Assert.Equal(200L, playback.PositionMs, "seek clamps to end");
            Assert.Equal("a中", output.ToString(), "seek rebuilds all preceding output");
            playback.Play(true); Assert.True(playback.IsPlaying && playback.PositionMs == 0, "restart rewinds");
            Assert.True(resets >= 3, "seek invokes local reset");
            foreach (double speed in new[] { 0, -1, double.NaN, double.PositiveInfinity, 17 })
            {
                bool rejected = false; try { playback.Speed = speed; } catch (ArgumentOutOfRangeException) { rejected = true; }
                Assert.True(rejected, "invalid playback speed rejected");
            }
        }
    }
}
