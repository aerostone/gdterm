using Gdterm.Connections;
namespace Gdterm.Tests.Connections
{
    public static class ConnectionHostProtectionTests
    {
        public static void Run()
        {
            Assert.True(ConnectionHostProtection.Protect(null) == null, "null host unchanged");
            Assert.Equal("plain", ConnectionHostProtection.Unprotect("plain"), "legacy plain host readable");
            var stored = ConnectionHostProtection.Protect("server-中文");
            Assert.True(stored.StartsWith("gdh1:"), "same classic host prefix");
            Assert.Equal("server-中文", ConnectionHostProtection.Unprotect(stored), "shared host field roundtrip");
            Assert.Equal(stored, ConnectionHostProtection.Protect(stored), "host encoding idempotent");
            Assert.Equal("gdh2:opaque", ConnectionHostProtection.Unprotect("gdh2:opaque"), "locked AES value preserved");
            Assert.Equal("gdh1:invalid!", ConnectionHostProtection.Unprotect("gdh1:invalid!"), "corrupt value preserved");
        }
    }
}
