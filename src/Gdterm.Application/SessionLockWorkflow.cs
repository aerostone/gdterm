using System;
using System.Threading;
using System.Threading.Tasks;
using Gdterm.KeePass;
using Gdterm.Logging;
using Gdterm.Logging.Models;

namespace Gdterm.ApplicationServices
{
    public interface ISessionLockActions
    {
        void ClearCachedCredentials();
        void PauseReconnect();
        void ResumeReconnect();
        void RearmHealthMonitors();
    }

    /// <summary>Shared security side effects. Hosts own dispatching and the lock overlay.</summary>
    public sealed class SessionLockWorkflow
    {
        private readonly IKeePassService vault;
        private readonly ISessionLockActions actions;
        private readonly IAuditLogger audit;
        private readonly Action<string, Exception> log;
        private readonly SemaphoreSlim unlocking = new SemaphoreSlim(1, 1);
        private readonly object stateSync = new object();
        private int revision, locked;

        public SessionLockWorkflow(IKeePassService vault, ISessionLockActions actions,
            IAuditLogger audit = null, Action<string, Exception> log = null, bool initiallyLocked = true)
        {
            this.vault = vault;
            this.actions = actions ?? throw new ArgumentNullException(nameof(actions));
            this.audit = audit; this.log = log;
            locked = initiallyLocked ? 1 : 0;
        }

        public bool IsLocked { get { return Volatile.Read(ref locked) != 0; } }

        public void Lock(string reason)
        {
            lock (stateSync)
            {
                ++revision;
                Volatile.Write(ref locked, 1);
                Try("SessionLock.Vault", () => vault?.Lock());
                Try("SessionLock.Clear", actions.ClearCachedCredentials);
                Try("SessionLock.Pause", actions.PauseReconnect);
                Try("SessionLock.Audit", () => audit?.LogSecurityEvent(SecurityEvent.IdleLock, "reason=" + (reason ?? "lock")));
            }
        }

        public async Task<bool> UnlockAsync(string password, string reason)
        {
            int ticket;
            lock (stateSync) { ticket = ++revision; Volatile.Write(ref locked, 1); }
            await unlocking.WaitAsync();
            try
            {
                if (ticket != Volatile.Read(ref revision)) return false;
                if (vault != null && (string.IsNullOrEmpty(password) || !await vault.UnlockAsync(password)))
                {
                    Try("SessionLock.RejectedUnlock", () => vault.Lock());
                    return false;
                }
                lock (stateSync)
                {
                    if (ticket != revision)
                    {
                        Try("SessionLock.StaleUnlock", () => vault?.Lock());
                        return false;
                    }
                    actions.ResumeReconnect();
                    if (ticket != revision) return false;
                    actions.RearmHealthMonitors();
                    if (ticket != revision) return false;
                    Try("SessionLock.Audit", () => audit?.LogSecurityEvent(SecurityEvent.Unlock, "reason=" + (reason ?? "unlock")));
                    Volatile.Write(ref locked, 0);
                    return true;
                }
            }
            catch (Exception exception)
            {
                Try("SessionLock.UnlockFailed", () => { throw exception; });
                Lock("unlock-failed");
                return false;
            }
            finally { password = null; unlocking.Release(); }
        }

        private void Try(string source, Action action)
        {
            try { action(); }
            catch (Exception exception) { try { log?.Invoke(source, exception); } catch { } }
        }
    }
}
