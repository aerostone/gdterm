using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Gdterm.ApplicationServices
{
    /// <summary>Recovery journal of original bytes; no passwords or decrypted secrets.</summary>
    internal sealed class MasterPasswordFileTransaction : IDisposable
    {
        internal static readonly string[] Paths = { "gdterm.kdbx", "master-password.ini", "master-password.json",
            "connections.json", "otp-entries.json", "config/ai-models.json" };
        private readonly string root, journal;
        private readonly FileStream owner;
        private readonly byte[][] originals = new byte[Paths.Length][];
        private bool committed, restored;

        internal MasterPasswordFileTransaction(string root)
        {
            this.root = root; journal = Path.Combine(root, ".master-password-change");
            owner = Acquire(root);
            try
            {
                RecoverCore(root, journal);
                Directory.CreateDirectory(journal);
#if NETCOREAPP
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(journal, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
#endif
                var manifest = new StringBuilder();
                for (int i = 0; i < Paths.Length; i++)
                {
                    string path = Path.Combine(root, Paths[i]);
                    if (Directory.Exists(path)) throw new IOException("A password data file is a directory: " + Paths[i]);
                    if (File.Exists(path))
                    {
                        originals[i] = File.ReadAllBytes(path);
                        WriteAtomic(Path.Combine(journal, i + ".bak"), originals[i]);
                    }
                    manifest.AppendLine(originals[i] == null ? "-" : Digest(originals[i]));
                }
                WriteAtomic(Path.Combine(journal, "prepared"), Encoding.UTF8.GetBytes(manifest.ToString()));
            }
            catch { owner.Dispose(); throw; }
        }

        internal string OriginalText(string path)
        {
            var bytes = originals[Array.IndexOf(Paths, path)];
            if (bytes == null) return null;
            return new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF');
        }
        internal void WriteText(string path, string text) => WriteAtomic(Path.Combine(root, path), new UTF8Encoding(false).GetBytes(text));
        internal void Commit()
        {
            WriteAtomic(Path.Combine(journal, "committed"), new byte[] { 1 }); committed = true;
        }
        internal void Rollback()
        {
            Restore(root, journal); restored = true;
        }
        internal static void Recover(string root)
        {
            string journal = Path.Combine(root, ".master-password-change");
            if (!Directory.Exists(journal)) return;
            using (Acquire(root)) RecoverCore(root, journal);
        }
        private static FileStream Acquire(string root)
        {
            Directory.CreateDirectory(root);
            return new FileStream(Path.Combine(root, ".master-password-change.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        private static void RecoverCore(string root, string journal)
        {
            if (!Directory.Exists(journal)) return;
            if (File.Exists(Path.Combine(journal, "prepared")) && !File.Exists(Path.Combine(journal, "committed"))) Restore(root, journal);
            Directory.Delete(journal, true);
        }
        private static void Restore(string root, string journal)
        {
            string[] manifest = File.ReadAllLines(Path.Combine(journal, "prepared"));
            if (manifest.Length != Paths.Length) throw new InvalidDataException("Invalid password recovery journal.");
            var snapshots = new byte[Paths.Length][];
            // Validate every backup before changing any live file.
            for (int i = 0; i < Paths.Length; i++)
            {
                if (manifest[i] == "-") continue;
                snapshots[i] = File.ReadAllBytes(Path.Combine(journal, i + ".bak"));
                if (Digest(snapshots[i]) != manifest[i]) throw new InvalidDataException("Password recovery backup is damaged.");
            }
            for (int i = 0; i < Paths.Length; i++)
            {
                string path = Path.Combine(root, Paths[i]);
                if (snapshots[i] == null) { if (File.Exists(path)) File.Delete(path); }
                else if (!File.Exists(path) || !File.ReadAllBytes(path).SequenceEqual(snapshots[i])) WriteAtomic(path, snapshots[i]);
            }
        }
        private static string Digest(byte[] bytes)
        {
            using (var hash = SHA256.Create()) return Convert.ToBase64String(hash.ComputeHash(bytes));
        }
        internal static void WriteAtomic(string path, byte[] bytes)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
#if NETCOREAPP
                    if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
#endif
                    stream.Write(bytes, 0, bytes.Length); stream.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        public void Dispose()
        {
            try
            {
                // A failed rollback deliberately keeps its journal for startup.
                if (committed || restored)
                    try { Directory.Delete(journal, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
            finally { owner.Dispose(); }
        }
    }
}
