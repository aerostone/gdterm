using System;
using System.Text;
using Gdterm.Terminal.Transfer;

namespace Gdterm.Tests.Terminal
{
    public static class PortableDownloadTests
    {
        public static void Run()
        {
            string command = PortableDownloadCommand.Build("/tmp/中文 ' $HOME;file.txt");
            Assert.True(Encoding.UTF8.GetByteCount(command) <= 4000, "portable command fits Linux canonical PTY line");
            Assert.True(command.EndsWith("\r") && command.IndexOf('\n') < 0, "one executed shell command");
            string language = Gdterm.Core.L10n.Language;
            try
            {
                Gdterm.Core.L10n.Load("en");
                Assert.True(Encoding.UTF8.GetByteCount(PortableDownloadCommand.Build("~/中文 file.bin")) <= 4000,
                    "English command also fits PTY line");
            }
            finally { Gdterm.Core.L10n.Load(language); }
            foreach (string value in new[] { "", "a\nb", "a\rb", "a\0b", "a\u001bb", new string('文', 2000) })
            {
                bool rejected = false;
                try { PortableDownloadCommand.Build(value); }
                catch (ArgumentException) { rejected = true; }
                Assert.True(rejected, "invalid/oversized path rejected before sending");
            }
        }
    }
}
