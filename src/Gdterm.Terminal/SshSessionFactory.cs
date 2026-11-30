using System;

namespace Gdterm.Terminal
{
    public static class SshSessionFactory
    {
        public static TerminalSession Create(TerminalEndpoint endpoint)
        {
            if (endpoint == null) throw new ArgumentNullException(nameof(endpoint));
            return new TerminalSession();
        }
    }
}
