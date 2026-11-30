using System;

namespace Gdterm.ApplicationServices
{
    /// <summary>Platform-owned credentials used by an RDP backend, separate from the password vault.</summary>
    public interface IRdpCredentialStore : IDisposable
    {
        bool InjectRdpCredential(string host, string username, string password);
        void CleanupRdpCredential(string host);
        void CleanupAllRdpCredentials();
    }
}
