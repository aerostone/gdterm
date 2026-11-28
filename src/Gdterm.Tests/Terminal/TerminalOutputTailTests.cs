using System;
using System.Linq;
using System.Reflection;
using Gdterm.Terminal;
namespace Gdterm.Tests.Terminal
{
    public static class TerminalOutputTailTests
    {
        public static void Run()
        {
            using (var session = new TerminalSession())
            {
                var process = typeof(TerminalSession).GetMethod("ProcessOutput", BindingFlags.NonPublic | BindingFlags.Instance);
                process.Invoke(session, new object[] { "prior line\r\nuser@host:~$ " });
                Assert.Equal("user@host:~$ ", session.GetRecentOutput(1).Single(), "unterminated prompt included in recent output");
                Assert.True(TerminalReadyDetector.IsReady(session.GetRecentOutput(5)), "real session prompt recognized before newline");
                Assert.Equal(0, session.GetRecentOutput(0).Count, "zero output request remains empty");
            }
        }
    }
}
