using Gdterm.ApplicationServices;
using System;
using System.Windows.Forms;
using Gdterm.KeePass;
using Gdterm.Logging;
using Gdterm.Logging.Models;
using Gdterm.Security;
using Gdterm.Security.Models;
using Gdterm.Terminal;
using Gdterm.UI.Controls;
using Gdterm.UI.Diagnostics;

namespace Gdterm.UI.Services
{
    /// <summary>
    /// 锁屏/解锁协调：遮罩、KeePass 锁库/解锁、擦除会话明文凭据、审计（P1-08）、重武装健康监控（P1-03）。
    /// </summary>
    public sealed class LockStateCoordinator
    {
        private readonly SessionLockWorkflow _workflow;
        private int _visualRevision;
        private readonly Control _uiSync;
        private readonly ISecurityManager _security;
        private readonly LockOverlayControl _overlay;
        private readonly Control[] _lockableStrips;

        public LockStateCoordinator(
            Control uiSync,
            ISecurityManager security,
            IKeePassService keepass,
            LockOverlayControl overlay,
            TabContainerControl tabs = null,
            AutoReconnectWatchdog watchdog = null,
            IAuditLogger audit = null,
            params Control[] lockableStrips)
        {
            _uiSync = uiSync ?? throw new ArgumentNullException(nameof(uiSync));
            _security = security ?? throw new ArgumentNullException(nameof(security));
            _overlay = overlay;
            _lockableStrips = lockableStrips ?? new Control[0];
            _workflow = new SessionLockWorkflow(keepass, new SessionActions(tabs, watchdog), audit, DiagLog.Swallowed, security.IsLocked);
        }

        public event Action Unlocked;
        public bool IsLocked { get { return _security.IsLocked || _workflow.IsLocked; } }

        public void CancelPendingUnlock()
        {
            ++_visualRevision;
            _workflow.Lock("shutdown");
        }

        public void InitializeLockedState()
        {
            if (!_security.IsLocked) return;
            SetStripsEnabled(false);
            _workflow.Lock("startup");
            if (_overlay != null) { _overlay.SetUnlocking(false); _overlay.Visible = true; _overlay.BringToFront(); }
        }

        public async void Handle(object sender, LockStateChangedEventArgs e)
        {
            if (e == null || _uiSync.IsDisposed || _uiSync.Disposing) return;

            if (_uiSync.InvokeRequired)
            {
                try
                {
                    _uiSync.Invoke(new Action(() => Handle(sender, e)));
                }
                catch (Exception ex) { DiagLog.Swallowed("LockState.Invoke", ex); }
                return;
            }

            int revision = ++_visualRevision;
            if (e.IsLocked)
            {
                SetStripsEnabled(false);
                _workflow.Lock(e.Reason);
                if (_overlay != null) { _overlay.SetUnlocking(false); _overlay.Visible = true; _overlay.BringToFront(); }
                return;
            }
            SetStripsEnabled(false);
            if (_overlay != null) { _overlay.Visible = true; _overlay.BringToFront(); _overlay.SetUnlocking(true); }
            bool unlocked = await _workflow.UnlockAsync(_security.GetMasterPassword(), e.Reason);
            if (revision != _visualRevision || _uiSync.IsDisposed || _uiSync.Disposing) return;
            _overlay?.SetUnlocking(false);
            if (!unlocked) { _security.LockNow(); _overlay?.ShowUnlockFailure(); return; }
            if (_overlay != null) _overlay.Visible = false;
            SetStripsEnabled(true);
            Unlocked?.Invoke();
        }

        private sealed class SessionActions : ISessionLockActions
        {
            private readonly TabContainerControl tabs;
            private readonly AutoReconnectWatchdog watchdog;
            public SessionActions(TabContainerControl tabs, AutoReconnectWatchdog watchdog) { this.tabs = tabs; this.watchdog = watchdog; }
            public void ClearCachedCredentials() { tabs?.ClearCachedCredentials(); }
            public void PauseReconnect() { watchdog?.PauseAll(); }
            public void ResumeReconnect() { watchdog?.ResumeAll(); }
            public void RearmHealthMonitors() { tabs?.RearmAllHealthMonitors(); }
        }

        /// <summary>锁定态禁用菜单栏/状态栏（遮罩只盖 ClientArea，ToolStrip 顶栏需单独禁用）。</summary>
        private void SetStripsEnabled(bool enabled)
        {
            foreach (var strip in _lockableStrips)
            {
                if (strip == null || strip.IsDisposed) continue;
                try { strip.Enabled = enabled; } catch (Exception ex) { DiagLog.Swallowed("LockState.Strip", ex); }
            }
        }
    }
}
