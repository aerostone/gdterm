using System;
using Gdterm.Core.Enums;

namespace Gdterm.Terminal
{
    public static class DeviceSessionFactory
    {
        public static ITerminalSession Create(ProtocolType protocol)
        {
            switch (protocol)
            {
                case ProtocolType.Serial: return new SerialSession();
                case ProtocolType.Telnet: return new TelnetSession();
                default: throw new ArgumentOutOfRangeException(nameof(protocol));
            }
        }
    }
}
