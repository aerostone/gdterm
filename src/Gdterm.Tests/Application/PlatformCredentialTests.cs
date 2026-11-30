using System;
using System.Collections.Generic;
using System.Text;
using Gdterm.ApplicationServices;
using Gdterm.KeePass.Models;
using Gdterm.UI.Platform;

namespace Gdterm.Tests.ApplicationServices
{
    public static class PlatformCredentialTests
    {
        public static void Run()
        {
            var deleted = new List<string>();
            byte[] delivered = null;
            var store = new WindowsRdpCredentialStore((target, username, bytes) =>
            {
                Assert.Equal("TERMSRV/host", target, "RDP adapter preserves TERMSRV target");
                Assert.Equal("user", username, "RDP adapter delivers username");
                Assert.Equal("password", Encoding.Unicode.GetString(bytes), "RDP adapter uses Unicode secret bytes");
                delivered = bytes; return true;
            }, target => deleted.Add(target));
            Assert.True(store.InjectRdpCredential(" host ", "user", "password"), "successful native write is tracked");
            Assert.True(Array.TrueForAll(delivered, b => b == 0), "managed native-call buffer is wiped");
            Assert.True(!store.InjectRdpCredential("host\nother", "user", "password"), "invalid host cannot create a native credential");
            store.Dispose(); store.Dispose();
            Assert.Equal("TERMSRV/host", string.Join(",", deleted), "disposing shared adapter cleans tracked targets exactly once");
            Assert.True(!store.InjectRdpCredential("host", "user", "password"), "disposed store cannot inject new credentials");
            var failed = new WindowsRdpCredentialStore((target, user, bytes) => false, target => deleted.Add(target));
            Assert.True(!failed.InjectRdpCredential("failed", "user", "password"), "failed writes are not tracked as injected");
            failed.Dispose();
            Assert.Equal(1, deleted.Count, "cleanup does not claim ownership of failed writes");
            int attempts = 0;
            var retry = new WindowsRdpCredentialStore((target, user, bytes) => true,
                target => { if (++attempts == 1) throw new InvalidOperationException("native cleanup failed"); });
            retry.InjectRdpCredential("retry", "user", "password");
            retry.CleanupAllRdpCredentials();
            retry.Dispose();
            Assert.Equal(2, attempts, "failed native cleanup retains ownership for shutdown retry");
            var entry = new KeePassEntry { Username = "a+{}", Password = "p%~()", Protocol = "RDP" };
            var sequence = AutoTypeSequence.Build(entry);
            Assert.Equal("a{+}{{}{}}{TAB}p{%}{~}{(}{)}{ENTER}", sequence, "SendKeys metacharacters in secrets remain literal");
            Assert.Equal("literal {ENTER}", AutoTypeSequence.Build(entry, "literal {ENTER}"), "custom sequence preserves control tokens");
        }
    }
}
