using System;
using System.IO;
using System.Linq;
using System.Text;
using Gdterm.KeePass;
using Gdterm.KeePass.Models;

namespace Gdterm.Tests.ApplicationServices
{
    /// <summary>Run the same fixture in the classic and modern processes, across an actual KDBX file.</summary>
    public static class VaultInteropFixture
    {
        public static int Run(string[] args)
        {
            if (args.Length != 3) return 2;
            string password = args[1] == "write-weak" ? "old" : "InteropFixture!372648";
            string path = Path.GetFullPath(args[2]);
            var attachment = Encoding.UTF8.GetBytes("跨运行时私钥附件\r\ninterop attachment");
            using (var vault = new KeePassService(path))
            {
                if (args[1] == "write" || args[1] == "write-weak")
                {
                    if (File.Exists(path)) throw new IOException("Fixture refuses to overwrite an existing vault.");
                    if (!vault.EnsureDatabaseAsync(password).GetAwaiter().GetResult()) return 1;
                    var entry = vault.CreateEntry(new KeePassEntry { Title = "interop 中文", Username = "fixture-user",
                        Password = "fixture-secret", Hostname = "localhost", Port = 2222, Protocol = "SSH",
                        GroupPath = "team/nested", SshPrivateKeyData = attachment, SshPrivateKeyPassphrase = "fixture-phrase" });
                    File.WriteAllText(path + ".id", entry.Id);
                }
                else if (args[1] == "read-update")
                {
                    if (!vault.UnlockAsync(password).GetAwaiter().GetResult()) return 1;
                    var entry = vault.GetEntry(File.ReadAllText(path + ".id"));
                    if (entry == null || entry.Title != "interop 中文" || entry.Username != "fixture-user" ||
                        entry.Password != "fixture-secret" || entry.Hostname != "localhost" || entry.Port != 2222 ||
                        entry.GroupPath != "/team/nested" || entry.SshPrivateKeyPassphrase != "fixture-phrase" ||
                        !attachment.SequenceEqual(entry.SshPrivateKeyData)) return 1;
                    entry.Notes = (entry.Notes ?? "") + "roundtrip\n";
                    vault.UpdateEntry(entry);
                }
                else return 2;
                vault.Lock();
                if (!vault.UnlockAsync(password).GetAwaiter().GetResult() || vault.ListEntries().Count != 1) return 1;
            }
            Console.WriteLine("PASS vault interop " + args[1] + ": " + path);
            return 0;
        }
    }
}
