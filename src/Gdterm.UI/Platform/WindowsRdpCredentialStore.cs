using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.ComponentModel;
using Gdterm.ApplicationServices;

namespace Gdterm.UI.Platform
{
    /// <summary>Windows session credentials; one instance is shared by all RDP tabs and shutdown paths.</summary>
    public sealed class WindowsRdpCredentialStore : IRdpCredentialStore
    {
        private readonly object sync = new object();
        private readonly HashSet<string> hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Func<string, string, byte[], bool> write;
        private readonly Action<string> delete;
        private bool disposed;

        public WindowsRdpCredentialStore() : this(WriteNative, DeleteNative) { }
        public WindowsRdpCredentialStore(Func<string, string, byte[], bool> write, Action<string> delete)
        {
            this.write = write ?? throw new ArgumentNullException(nameof(write));
            this.delete = delete ?? throw new ArgumentNullException(nameof(delete));
        }

        public bool InjectRdpCredential(string host, string username, string password)
        {
            if (string.IsNullOrWhiteSpace(host) || string.IsNullOrEmpty(username)) return false;
            byte[] bytes = null;
            try
            {
                string target = Target(host);
                bytes = Encoding.Unicode.GetBytes(password ?? "");
                lock (sync)
                {
                    if (disposed || !write(target, username, bytes)) return false;
                    hosts.Add(host.Trim());
                    return true;
                }
            }
            catch { return false; }
            finally { if (bytes != null) Array.Clear(bytes, 0, bytes.Length); }
        }

        public void CleanupRdpCredential(string host)
        {
            if (string.IsNullOrWhiteSpace(host)) return;
            lock (sync)
            {
                if (!hosts.Contains(host.Trim())) return;
                try { delete(Target(host)); hosts.Remove(host.Trim()); }
                catch { /* Keep ownership so process-exit cleanup can retry. */ }
            }
        }

        public void CleanupAllRdpCredentials()
        {
            lock (sync)
                foreach (string host in hosts.ToArray()) CleanupRdpCredential(host);
        }

        public void Dispose()
        {
            lock (sync) { disposed = true; CleanupAllRdpCredentials(); }
        }

        private static string Target(string host)
        {
            string value = host.Trim();
            if (value.Length == 0 || value.Any(char.IsControl)) throw new ArgumentException("invalid host", nameof(host));
            return "TERMSRV/" + value;
        }

        private static bool WriteNative(string target, string username, byte[] bytes)
        {
            IntPtr blob = IntPtr.Zero;
            try
            {
                blob = Marshal.AllocHGlobal(bytes.Length);
                Marshal.Copy(bytes, 0, blob, bytes.Length);
                var credential = new Credential { Type = 1, TargetName = target, UserName = username,
                    CredentialBlobSize = bytes.Length, CredentialBlob = blob, Persist = 1, Comment = "gdterm RDP" };
                return CredWrite(ref credential, 0);
            }
            finally
            {
                if (blob != IntPtr.Zero)
                {
                    for (int index = 0; index < bytes.Length; index++) Marshal.WriteByte(blob, index, 0);
                    Marshal.FreeHGlobal(blob);
                }
            }
        }

        private static void DeleteNative(string target)
        {
            if (CredDelete(target, 1, 0)) return;
            int error = Marshal.GetLastWin32Error();
            if (error != 1168) throw new Win32Exception(error); // Already absent is a successful cleanup.
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct Credential
        {
            public int Flags, Type;
            public string TargetName, Comment;
            public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
            public int CredentialBlobSize;
            public IntPtr CredentialBlob;
            public int Persist, AttributeCount;
            public IntPtr Attributes;
            public string TargetAlias, UserName;
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CredWrite(ref Credential credential, uint flags);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CredDelete(string target, int type, int flags);
    }
}
