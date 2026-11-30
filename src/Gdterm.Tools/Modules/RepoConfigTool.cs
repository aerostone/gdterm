using System;
using System.Diagnostics;
using System.Text;
using Gdterm.Core;
using Gdterm.Core.Security;
using Gdterm.Tools.Models;

namespace Gdterm.Tools.Modules
{
    /// <summary>
    /// 软件仓库配置工具——远程yum/apt/zypper仓库配置
    /// </summary>
    public class RepoConfigTool : IRemoteToolModule
    {
        private ISshRemoteSession _session;

        public string ToolId { get { return "repo-config"; } }
        public string DisplayName { get { return L10n.T("仓库配置"); } }
        public string Description { get { return L10n.T("远程yum/apt/zypper软件仓库配置管理"); } }
        public string Category { get { return L10n.T("系统"); } }
        public bool HasRemoteSession { get { return _session != null && _session.IsConnected; } }

        public event EventHandler<string> OutputReceived;

        public void SetSshSession(ISshRemoteSession session) { _session = session; }
        public void ClearSshSession() { _session = null; }
        public void LoadConfig() { }
        public void SaveConfig() { }

        /// <summary>列出远程仓库；缺少包管理器明确返回非零。</summary>
        public RemoteCommandResult ListRepos()
        {
            return ExecuteRemote("if command -v dnf >/dev/null 2>&1; then dnf repolist all; " +
                "elif command -v yum >/dev/null 2>&1; then yum repolist all; " +
                "elif command -v apt-cache >/dev/null 2>&1; then apt-cache policy; " +
                "elif command -v zypper >/dev/null 2>&1; then zypper repos; " +
                "else printf '%s\\n' 'No supported package manager' >&2; exit 69; fi");
        }

        /// <summary>创建独立、可按名称移除的 gdterm 仓库文件；始终保留签名验证。</summary>
        public RemoteCommandResult AddRepo(string name, string url, bool enabled = true)
        {
            try { ShellArgument.ValidateRepoName(name); ShellArgument.ValidateRepoUrl(url); }
            catch (ArgumentException ex) { return new RemoteCommandResult { Command = "repo-add", ExitCode = -1, Stderr = ex.Message }; }
            // APT sources need a suite. Derive only the host's validated codename,
            // never infer a package manager by searching words inside its URL.
            string script = "set -eu; name=" + ShellArgument.ShellQuote(name) + "; url=" + ShellArgument.ShellQuote(url) + "; " +
                "if command -v apt-get >/dev/null 2>&1; then " +
                ". /etc/os-release; suite=${VERSION_CODENAME:-}; case \"$suite\" in ''|*[!a-zA-Z0-9_.-]*) echo 'Missing valid VERSION_CODENAME' >&2; exit 65;; esac; " +
                "dir=/etc/apt/sources.list.d; dest=\"$dir/gdterm-$name.list" + (enabled ? "" : ".disabled") + "\"; " +
                "other=\"$dir/gdterm-$name.list" + (enabled ? ".disabled" : "") + "\"; " +
                "content=\"deb $url $suite main\"; kind=apt; " +
                "elif command -v dnf >/dev/null 2>&1 || command -v yum >/dev/null 2>&1; then " +
                "dir=/etc/yum.repos.d; dest=\"$dir/gdterm-$name.repo\"; kind=rpm; " +
                "elif command -v zypper >/dev/null 2>&1; then dir=/etc/zypp/repos.d; dest=\"$dir/gdterm-$name.repo\"; kind=suse; " +
                "else echo 'No supported package manager' >&2; exit 69; fi; " +
                "[ -d \"$dir\" ] || { echo 'Repository directory missing' >&2; exit 72; }; " +
                "tmp=$(mktemp \"$dir/.gdterm.XXXXXX\"); trap 'rm -f -- \"$tmp\"' EXIT HUP INT TERM; " +
                "if [ \"$kind\" = apt ]; then printf '%s\\n' \"$content\" > \"$tmp\"; " +
                "else printf '%s\\n' \"[$name]\" \"name=$name\" \"baseurl=$url\" 'enabled=" + (enabled ? "1" : "0") + "' 'gpgcheck=1' > \"$tmp\"; fi; " +
                "if [ -e \"$dest\" ]; then backup=$(mktemp \"$dest.gdterm-backup.XXXXXX\"); cp -p -- \"$dest\" \"$backup\"; printf 'Backup: %s\\n' \"$backup\"; fi; " +
                "if [ \"$kind\" = apt ] && [ -e \"$other\" ]; then backup=$(mktemp \"$other.gdterm-backup.XXXXXX\"); cp -p -- \"$other\" \"$backup\"; rm -- \"$other\"; fi; " +
                "chmod 0644 \"$tmp\"; mv -f -- \"$tmp\" \"$dest\"; printf 'Saved: %s\\n' \"$dest\"; " +
                (enabled ? "" : "exit 0; ") +
                "if [ \"$kind\" = apt ]; then apt-get update; elif [ \"$kind\" = suse ]; then zypper --non-interactive refresh; " +
                "elif command -v dnf >/dev/null 2>&1; then dnf makecache; else yum makecache; fi";
            return ExecuteRemote(Privileged(script));
        }

        /// <summary>仅删除该工具创建的精确文件名，绝不 sed 全局 sources.list 或 glob 同名前缀。</summary>
        public RemoteCommandResult RemoveRepo(string name)
        {
            try { ShellArgument.ValidateRepoName(name); }
            catch (ArgumentException ex) { return new RemoteCommandResult { Command = "repo-remove", ExitCode = -1, Stderr = ex.Message }; }
            string script = "set -eu; name=" + ShellArgument.ShellQuote(name) + "; found=0; " +
                "for path in \"/etc/yum.repos.d/gdterm-$name.repo\" \"/etc/zypp/repos.d/gdterm-$name.repo\" " +
                "\"/etc/apt/sources.list.d/gdterm-$name.list\" \"/etc/apt/sources.list.d/gdterm-$name.list.disabled\"; do " +
                "if [ -e \"$path\" ]; then backup=$(mktemp \"$path.gdterm-backup.XXXXXX\"); cp -p -- \"$path\" \"$backup\"; " +
                "rm -- \"$path\"; printf 'Removed: %s; backup: %s\\n' \"$path\" \"$backup\"; found=1; fi; done; " +
                "[ \"$found\" -eq 1 ] || { echo 'No gdterm-managed repository with this name' >&2; exit 66; }";
            return ExecuteRemote(Privileged(script));
        }

        private static string Privileged(string script)
        {
            string quoted = ShellArgument.ShellQuote(script);
            return "if [ \"$(id -u)\" -eq 0 ]; then sh -c " + quoted + "; else sudo -n sh -c " + quoted + "; fi";
        }

        private RemoteCommandResult ExecuteRemote(string command)
        {
            if (!HasRemoteSession)
                return new RemoteCommandResult { Command = command, ExitCode = -1, Stderr = L10n.T("SSH 未连接") };
            return _session.RunCommand(command);
        }

        private void OnOutput(string msg) { OutputReceived?.Invoke(this, msg); }

        public void Dispose() { _session = null; }
    }
}
