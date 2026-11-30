using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Gdterm.ApplicationServices;

namespace Gdterm.Tests.ApplicationServices
{
    public static class SessionLockWorkflowTests
    {
        public static void Run() { RunAsync().GetAwaiter().GetResult(); }

        private static async Task RunAsync()
        {
            var vault = new TestVault();
            var actions = new Actions(vault.Events);
            var workflow = new SessionLockWorkflow(vault, actions);
            Assert.True(workflow.IsLocked, "workflow starts locked until a successful unlock");
            workflow.Lock("manual");
            Assert.Equal("vault-lock,clear,pause", string.Join(",", vault.Events), "lock clears vault and caches before pausing reconnect");
            Assert.True(workflow.IsLocked, "workflow enters locked state");
            vault.Events.Clear(); vault.UnlockResult = false;
            Assert.True(!await workflow.UnlockAsync("wrong", "manual"), "failed vault unlock is rejected");
            Assert.True(workflow.IsLocked, "failed vault unlock remains locked");
            Assert.Equal("vault-unlock,vault-lock", string.Join(",", vault.Events), "failed unlock explicitly relocks and never resumes reconnect");
            vault.Events.Clear(); vault.UnlockResult = true;
            Assert.True(await workflow.UnlockAsync("correct", "manual"), "successful vault unlock completes");
            Assert.Equal("vault-unlock,resume,rearm", string.Join(",", vault.Events), "successful unlock resumes and rearms after vault completion");
            Assert.True(!workflow.IsLocked, "successful unlock clears locked state");
            workflow.Lock("manual"); vault.Events.Clear();
            vault.UnlockGate = new TaskCompletionSource<bool>();
            Task<bool> pending = workflow.UnlockAsync("correct", "manual");
            Assert.True(!pending.IsCompleted, "async vault unlock is awaited");
            workflow.Lock("idle");
            vault.UnlockGate.SetResult(true);
            Assert.True(!await pending, "new lock invalidates older unlock result");
            Assert.True(workflow.IsLocked && !vault.IsUnlocked, "stale unlock relocks vault");
            Assert.True(!vault.Events.Contains("resume"), "stale unlock never resumes sessions");
            vault.UnlockGate = null; vault.Events.Clear();
            Assert.True(!await workflow.UnlockAsync(null, "manual"), "configured vault cannot unlock without password");
            actions.ThrowOnClear = true; vault.Events.Clear();
            workflow.Lock("manual");
            Assert.True(vault.Events.Contains("pause"), "cache failure does not prevent pausing reconnect");
            actions.ThrowOnClear = false;
            actions.ThrowOnResume = true;
            vault.Events.Clear();
            Assert.True(!await workflow.UnlockAsync("correct", "manual"), "session resume failure rejects unlock");
            Assert.True(workflow.IsLocked && !vault.IsUnlocked && vault.Events.Contains("pause"), "resume failure relocks vault and pauses sessions");
            actions.ThrowOnResume = false;
            vault.ThrowOnUnlock = true;
            Assert.True(!await workflow.UnlockAsync("correct", "manual"), "vault exceptions reject unlock");
            Assert.True(workflow.IsLocked && !vault.IsUnlocked, "vault exceptions keep the session locked");
            vault.ThrowOnUnlock = false;
            vault.UnlockGate = new TaskCompletionSource<bool>();
            var first = workflow.UnlockAsync("correct", "manual");
            var second = workflow.UnlockAsync("correct", "manual");
            vault.UnlockGate.SetResult(true);
            Assert.True(!await first && await second, "only the latest queued unlock can restore sessions");
            Assert.True(!workflow.IsLocked && vault.IsUnlocked, "latest unlock leaves vault and session state consistent");
        }

        private sealed class Actions : ISessionLockActions
        {
            private readonly List<string> events;
            public bool ThrowOnClear;
            public bool ThrowOnResume;
            public Actions(List<string> events) { this.events = events; }
            public void ClearCachedCredentials() { events.Add("clear"); if (ThrowOnClear) throw new InvalidOperationException("test"); }
            public void PauseReconnect() { events.Add("pause"); }
            public void ResumeReconnect() { events.Add("resume"); if (ThrowOnResume) throw new InvalidOperationException("test resume"); }
            public void RearmHealthMonitors() { events.Add("rearm"); }
        }
    }
}
