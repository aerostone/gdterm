using System;
using System.IO;
using System.Threading.Tasks;
using System.Threading;
using Avalonia.Threading;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Gdterm.ApplicationServices;
using Gdterm.Connections;
using Gdterm.KeePass;
using Gdterm.Logging;
using Gdterm.Security;

namespace Gdterm.Desktop;

/// <summary>Desktop lifetime/dispatch adapter for the shared security services.</summary>
internal sealed class WorkspaceSecurity : IDisposable, ISessionLockActions
{
    private readonly string root;
    private SecurityManager manager;
    private readonly SessionLockWorkflow workflow;
    private MasterPasswordChange passwordChange;
    private readonly Action clear;
    private bool disposed, unlocking;
    private int revision;
    public KeePassService Vault { get; }
    public CredentialResolver Credentials { get; }
    public FolderCredentialStoreJson Folders { get; }
    public bool IsLocked => disposed || manager.IsLocked || workflow.IsLocked;
    public bool IsFirstUse { get; private set; }
    public bool IsRecoveringExistingVault { get; private set; }
    public string ConfigurationError { get; }
    public event Action Changed;

    public string DataRoot { get; private set; }
    public WorkspaceSecurity(string root, AuditLogger audit, Action clear)
    {
        DataRoot = root;
        this.root = root; this.clear = clear;
        Gdterm.Security.Models.MasterPasswordConfig config = null;
        try { MasterPasswordChange.RecoverInterrupted(root); config = MasterPasswordStore.Load(root); }
        catch (Exception ex) { ConfigurationError = ex.Message; }
        IsFirstUse = config == null;
        IsRecoveringExistingVault = IsFirstUse && File.Exists(Path.Combine(root, "gdterm.kdbx"));
        manager = CreateManager(config);
        Vault = new KeePassService(Path.Combine(root, "gdterm.kdbx"), !IsRecoveringExistingVault);
        Folders = new FolderCredentialStoreJson(Path.Combine(root, "folder-credentials.json"));
        Credentials = new CredentialResolver(Vault, Folders);
        workflow = new SessionLockWorkflow(Vault, this, audit);
        passwordChange = new MasterPasswordChange(root, manager, Vault);
    }

    private SecurityManager CreateManager(Gdterm.Security.Models.MasterPasswordConfig config)
    {
        var result = new SecurityManager(TimeSpan.FromMinutes(10), config);
        result.LockStateChanged += (_, e) => {
            if (e.IsLocked)
            {
                Interlocked.Increment(ref revision);
                workflow.Lock(e.Reason);
                Dispatcher.UIThread.Post(() => { if (!disposed) Changed?.Invoke(); });
            }
        };
        return result;
    }

    public string MasterPassword => manager.GetMasterPassword();
    public void Activity() { if (!disposed) manager.ResetIdleTimer(); }
    public void Lock() { if (!disposed) { Interlocked.Increment(ref revision); workflow.Lock("manual"); manager.LockNow(); Changed?.Invoke(); } }
    public void Track(Window window)
    {
        window.AddHandler(InputElement.KeyDownEvent, (_, e) => {
            Activity();
            if (e.Key == Key.L && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift))
            { e.Handled = true; Lock(); }
        }, RoutingStrategies.Tunnel);
        window.AddHandler(InputElement.PointerPressedEvent, (_, _) => Activity(), RoutingStrategies.Tunnel);
    }

    public async Task<bool> Unlock(string password)
    {
        if (disposed || unlocking || ConfigurationError != null) return false;
        unlocking = true;
        int ticket = Volatile.Read(ref revision);
        try
        {
            if (IsRecoveringExistingVault)
            {
                var restored = await Task.Run(() => MasterPasswordRecovery.VerifyExistingVaultAsync(Path.Combine(root, "gdterm.kdbx"), password));
                if (disposed || ticket != Volatile.Read(ref revision) || restored == null) return false;
                var replacement = CreateManager(restored);
                manager.Dispose(); manager = replacement;
                // Recovery replaces the manager, so the transaction must use it too.
                passwordChange = new MasterPasswordChange(root, manager, Vault);
            }
            else if (IsFirstUse)
            {
                var violations = SecurityManager.ValidatePasswordStrength(password);
                if (violations.Count > 0) throw new ArgumentException(string.Join("\n", violations));
            }
            // Validate the hash before attempting to create a missing database.
            if (!IsFirstUse && !manager.VerifyMasterPassword(password)) return false;
            bool opened = await Task.Run(() => workflow.UnlockAsync(password, "desktop"));
            if (disposed || ticket != Volatile.Read(ref revision) || !opened) { workflow.Lock("stale-unlock"); return false; }
            if (!manager.Unlock(password)) { workflow.Lock("rejected"); return false; }
            try { MasterPasswordStore.Save(root, manager.GetPasswordConfig()); }
            catch { manager.LockNow(); throw; }
            IsFirstUse = IsRecoveringExistingVault = false; Activity(); Changed?.Invoke(); return true;
        }
        catch { workflow.Lock("unlock-failed"); manager.LockNow(); throw; }
        finally { password = null; unlocking = false; }
    }

    public async Task ChangePassword(string current, string replacement)
    {
        if (IsLocked || unlocking) throw new InvalidOperationException(Gdterm.Core.L10n.T("应用已锁定，请先解锁"));
        await passwordChange.ChangeAsync(current, replacement);
        if (!disposed) Activity();
    }

    void ISessionLockActions.ClearCachedCredentials() => Dispatcher.UIThread.Post(clear);
    // Modern hosts have no automatic reconnect/watchdog yet. Shared lock state
    // still gates every operation; no second reconnection policy is introduced.
    void ISessionLockActions.PauseReconnect() { }
    void ISessionLockActions.ResumeReconnect() { }
    void ISessionLockActions.RearmHealthMonitors() { }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true; Interlocked.Increment(ref revision); workflow.Lock("shutdown"); manager.Dispose(); Vault.Dispose();
    }
}
