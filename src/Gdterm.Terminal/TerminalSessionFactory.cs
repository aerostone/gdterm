using System;
using Gdterm.Core.Models;

namespace Gdterm.Terminal
{
    /// <summary>
    /// 终端会话工厂——按协议创建 SSH / Serial / Local 会话。
    /// </summary>
    public class TerminalSessionFactory : ITerminalSessionFactory
    {
        public ITerminalSession Create(TerminalEndpoint endpoint)
        {
            return SshSessionFactory.Create(endpoint);
        }

        public ITerminalSession CreateSerial()
        {
            return new SerialSession();
        }

        public ITerminalSession CreateTelnet()
        {
            return new TelnetSession();
        }

        public ITerminalSession CreateLocal(string shellPath = null, string workingDirectory = null)
        {
            return new LocalTerminalSession(shellPath, workingDirectory);
        }

        /// <summary>兼容旧静态调用</summary>
        public static SerialSession CreateSerialStatic()
        {
            return new SerialSession();
        }

        /// <summary>兼容旧静态调用</summary>
        public static LocalTerminalSession CreateLocalStatic(string shellPath = null, string workingDirectory = null)
        {
            return new LocalTerminalSession(shellPath, workingDirectory);
        }
    }
}
