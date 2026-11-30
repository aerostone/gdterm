using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Gdterm.Terminal.Transfer
{
    internal static class SessionTransferFiles
    {
        internal static void NoLinks(string path)
        {
            for (string p = Path.GetFullPath(path); !string.IsNullOrEmpty(p); p = Path.GetDirectoryName(p))
                if ((File.Exists(p) || Directory.Exists(p)) && (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
                {
#if NET8_0_OR_GREATER
                    // macOS exposes these root directories through /private. Only accept
                    // the exact system mapping; links inside a transfer remain forbidden.
                    if (OperatingSystem.IsMacOS() && (p == "/var" || p == "/tmp" || p == "/etc"))
                    {
                        var target = new DirectoryInfo(p).ResolveLinkTarget(false);
                        if (target != null && target.FullName == "/private" + p)
                        {
                            NoLinks(target.FullName);
                            continue;
                        }
                    }
#endif
                    throw new IOException("Symbolic link/reparse point rejected: " + p);
                }
        }

        internal static string Child(string root, string name)
        {
            if (string.IsNullOrEmpty(name) || name.IndexOf('\\') >= 0 || name.StartsWith("/") || name.Split('/').Length > 128)
                throw new IOException("Unsafe relative filename");
            foreach (string part in name.Split('/'))
            {
                if (part == "." || part == ".." || part.Length == 0 || part != ZmodemReceiver.SafeFileName(part))
                    throw new IOException("Filename cannot be represented safely on Windows: " + name);
            }
            string full = Path.GetFullPath(Path.Combine(root, name.Replace('/', Path.DirectorySeparatorChar)));
            string prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) throw new IOException("Path escapes destination");
            NoLinks(full);
            return full;
        }

        internal static string Hash(Stream stream, long count = -1, Action checkpoint = null)
        {
            stream.Position = 0;
            using (var hash = SHA256.Create())
            {
                var buffer = new byte[65536];
                while (count != 0)
                {
                    int n = stream.Read(buffer, 0, count < 0 ? buffer.Length : (int)Math.Min(buffer.Length, count));
                    if (n == 0) { if (count > 0) throw new IOException("File shortened"); break; }
                    hash.TransformBlock(buffer, 0, n, buffer, 0);
                    checkpoint?.Invoke();
                    if (count > 0) count -= n;
                }
                hash.TransformFinalBlock(new byte[0], 0, 0);
                return BitConverter.ToString(hash.Hash).Replace("-", "").ToLowerInvariant();
            }
        }

        internal static string Partial(string target, string identity)
        {
            using (var memory = new MemoryStream(Encoding.UTF8.GetBytes(identity)))
                return Path.Combine(Path.GetDirectoryName(target), ".gdterm-" + Hash(memory).Substring(0, 32) + ".part");
        }

        internal static string Publish(string temporary, string target)
        {
            NoLinks(target);
            string stem = Path.Combine(Path.GetDirectoryName(target), Path.GetFileNameWithoutExtension(target));
            string ext = Path.GetExtension(target);
            for (int i = 0; i <= 10000; i++)
            {
                string path = i == 0 ? target : stem + " (" + i + ")" + ext;
                if (File.Exists(path) || Directory.Exists(path)) continue;
                try { File.Move(temporary, path); return path; }
                catch (IOException) { if (!File.Exists(path) && !Directory.Exists(path)) throw; }
            }
            throw new IOException("Too many filename collisions");
        }

        internal static IEnumerable<string[]> Walk(string source, string relative, int depth = 0)
        {
            if (depth > 128) throw new IOException("Directory too deep");
            NoLinks(source);
            if (Directory.Exists(source))
            {
                yield return new[] { "M", source, relative };
                foreach (string item in Directory.EnumerateFileSystemEntries(source))
                    foreach (string[] entry in Walk(item, relative + "/" + Path.GetFileName(item), depth + 1)) yield return entry;
            }
            else if (File.Exists(source)) yield return new[] { "F", source, relative };
            else throw new IOException("Source does not exist: " + source);
        }
    }
}
