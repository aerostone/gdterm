using System;
using System.IO;
using System.Text;
using Gdterm.Terminal.Transfer;

namespace Gdterm.Tests.Terminal
{
    public static class SessionTransferTests
    {
        public static void Run()
        {
            using (var transfer = new SessionFileTransfer(b => { }, b => { }))
            {
                string command = transfer.LaunchCommand(false);
                Assert.True(Encoding.UTF8.GetByteCount(command) < 4000, "session bootstrap bounded by PTY line limit");
                Assert.True(command.Contains("python3"), "session helper uses Python standard library");
            }
            string root = Path.Combine(Path.GetTempPath(), "gdterm-session-unit-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                bool rejected = false;
                try { SessionTransferFiles.Child(root, "../outside"); } catch (IOException) { rejected = true; }
                Assert.True(rejected, "session transfer rejects traversal");
                rejected = false;
                try { SessionTransferFiles.Child(root, "CON.txt"); } catch (IOException) { rejected = true; }
                Assert.True(rejected, "session transfer rejects Windows devices");
                File.WriteAllText(Path.Combine(root, "same.txt"), "existing");
                File.WriteAllText(Path.Combine(root, "partial"), "new");
                string saved = SessionTransferFiles.Publish(Path.Combine(root, "partial"), Path.Combine(root, "same.txt"));
                Assert.True(saved.EndsWith("same (1).txt"), "session transfer preserves same-name file");
                Assert.True(File.ReadAllText(Path.Combine(root, "same.txt")) == "existing", "existing contents intact");
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
