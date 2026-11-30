using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Threading;
using Gdterm.Core;
using Gdterm.Core.Security;
using Gdterm.Tools.Models;

namespace Gdterm.Tools.Modules
{
    /// <summary>
    /// 证书安装工具——本地+远程证书安装（PEM/DER/PFX/P12）
    /// </summary>
    public class CertificateInstallerTool : IRemoteToolModule
    {
        private ISshRemoteSession _session;
        private CertificateInstallerConfig _config;

        public string ToolId { get { return "cert-installer"; } }
        public string DisplayName { get { return L10n.T("证书安装器"); } }
        public string Description { get { return L10n.T("本地和远程证书安装（PEM/DER/PFX/P12）"); } }
        public string Category { get { return L10n.T("安全"); } }
        public bool HasRemoteSession { get { return _session != null && _session.IsConnected; } }

        public event EventHandler<string> OutputReceived;

        public CertificateInstallerTool()
        {
            _config = new CertificateInstallerConfig();
        }

        public void SetSshSession(ISshRemoteSession session) { _session = session; }
        public void ClearSshSession() { _session = null; }
        public void LoadConfig() { _config.LoadFromFile(); }
        public void SaveConfig() { _config.SaveToFile(); }

        /// <summary>安装本地证书</summary>
        public RemoteCommandResult InstallLocal(string certPath, bool isTrustedRoot, CancellationToken cancellationToken = default(CancellationToken))
        {
            // SEC-01: 本地路径走 Windows 进程，certutil 本身不解析 shell 元字符，但仍校验避免意外执行
            try
            {
                ShellArgument.ValidateLocalPath(certPath, "certPath");
            }
            catch (ArgumentException ex)
            {
                return new RemoteCommandResult { Command = "local-certutil", ExitCode = -1, Stderr = ex.Message };
            }
            if (!File.Exists(certPath))
                return new RemoteCommandResult { Command = "local-certutil", ExitCode = -1, Stderr = L10n.T("证书文件不存在: ") + certPath };

            RemoteCommandResult result;
            if (Environment.OSVersion.Platform == PlatformID.Win32NT)
                result = LocalToolProcess.Run("certutil", new[] { "-addstore", isTrustedRoot ? "Root" : "My", certPath }, cancellationToken);
            else if (File.Exists("/System/Library/CoreServices/SystemVersion.plist"))
                result = isTrustedRoot
                    ? LocalToolProcess.Run("security", new[] { "add-trusted-cert", "-d", "-r", "trustRoot", "-k", "/Library/Keychains/System.keychain", certPath }, cancellationToken)
                    : LocalToolProcess.Run("security", new[] { "import", certPath }, cancellationToken);
            else if (!isTrustedRoot)
                result = new RemoteCommandResult { Command = "local-cert", ExitCode = -1, Stderr = L10n.T("Linux 系统证书安装仅支持信任根证书；个人证书请配置到对应应用。") };
            else
            {
                // Validate and normalize PEM/DER before touching the system trust directory.
                string temporary = Path.Combine(Path.GetTempPath(), "gdterm-ca-" + Guid.NewGuid().ToString("N") + ".crt");
                try
                {
                    result = LocalToolProcess.Run("openssl", new[] { "x509", "-in", certPath, "-out", temporary }, cancellationToken);
                    if (!result.IsSuccess)
                        result = LocalToolProcess.Run("openssl", new[] { "x509", "-inform", "DER", "-in", certPath, "-out", temporary }, cancellationToken);
                    if (!result.IsSuccess) return result;
                    string command;
                    if (NetworkDiagnosticsTool.CommandExists("update-ca-certificates"))
                        command = InstallAndUpdate(temporary, "/usr/local/share/ca-certificates/gdterm-" + Path.GetFileName(temporary), "update-ca-certificates");
                    else if (NetworkDiagnosticsTool.CommandExists("update-ca-trust"))
                        command = InstallAndUpdate(temporary, "/etc/pki/ca-trust/source/anchors/gdterm-" + Path.GetFileName(temporary), "update-ca-trust extract");
                    else return new RemoteCommandResult { Command = "local-cert", ExitCode = -1, Stderr = L10n.T("未找到系统证书信任更新工具。") };
                    // Noninteractive privilege request fails visibly rather than waiting for an invisible password prompt.
                    result = LocalToolProcess.Run("sudo", new[] { "-n", "sh", "-c", command }, cancellationToken);
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
            OnOutput(L10n.T("本地证书安装") + (result.IsSuccess ? L10n.T("成功") : L10n.T("失败")) + ": " + certPath);
            return result;
        }

        /// <summary>安装远程证书（Linux）</summary>
        public RemoteCommandResult InstallRemote(string localCertPath, bool isTrustedRoot)
        {
            if (!HasRemoteSession)
                return new RemoteCommandResult { Command = "remote-cert", ExitCode = -1, Stderr = L10n.T("未连接远程SSH") };

            if (!File.Exists(localCertPath))
                return new RemoteCommandResult { Command = "remote-cert", ExitCode = -1, Stderr = L10n.T("本地证书文件不存在") };

            if (!isTrustedRoot)
                return new RemoteCommandResult { Command = "remote-cert", ExitCode = -1, Stderr = L10n.T("Linux 系统证书安装仅支持信任根证书；个人证书请配置到对应应用。") };
            try
            {
                using (var transfer = _session.CreateFileTransfer())
                {
                    var remotePath = transfer.UploadToTemp(localCertPath);
                    string normalized = remotePath + ".crt";
                    try
                    {
                        // Normalize on the target before granting privileges. PFX/private keys must never enter a root trust store.
                        string source = ShellArgument.ShellQuote(remotePath), pem = ShellArgument.ShellQuote(normalized);
                        string destinationName = "gdterm-" + Guid.NewGuid().ToString("N") + ".crt";
                        string install = "set -e; if command -v update-ca-certificates >/dev/null 2>&1; then " +
                            InstallAndUpdate(normalized, "/usr/local/share/ca-certificates/" + destinationName, "update-ca-certificates") + "; " +
                            "elif command -v update-ca-trust >/dev/null 2>&1; then " +
                            InstallAndUpdate(normalized, "/etc/pki/ca-trust/source/anchors/" + destinationName, "update-ca-trust extract") + "; " +
                            "else echo 'No system trust update tool found.' >&2; exit 1; fi";
                        string command = "set -e; umask 077; trap " + ShellArgument.ShellQuote("rm -f -- " + pem) + " EXIT HUP INT TERM; " +
                            "openssl x509 -in " + source + " -out " + pem + " 2>/dev/null || openssl x509 -inform DER -in " + source + " -out " + pem + "; " +
                            "if [ \"$(id -u)\" = 0 ]; then sh -c " + ShellArgument.ShellQuote(install) +
                            "; else sudo -n sh -c " + ShellArgument.ShellQuote(install) + "; fi";
                        var result = ExecuteRemote(command);
                        OnOutput(L10n.T("远程证书安装") + (result.IsSuccess ? L10n.T("成功") : L10n.T("失败")) + ": " + localCertPath);
                        return result;
                    }
                    finally { transfer.CleanupTemp(normalized); transfer.CleanupTemp(remotePath); }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { return new RemoteCommandResult { Command = "remote-cert-install", ExitCode = -1, Stderr = ex.Message }; }
        }

        private static string InstallAndUpdate(string pem, string destination, string update)
        {
            return "install -m 0644 " + ShellArgument.ShellQuote(pem) + " " + ShellArgument.ShellQuote(destination) +
                " && { if " + update + "; then :; else code=$?; rm -f -- " + ShellArgument.ShellQuote(destination) +
                "; " + update + " >/dev/null 2>&1 || :; exit \"$code\"; fi; }";
        }

        /// <summary>查看证书信息</summary>
        public RemoteCommandResult InspectCert(string certPath, CancellationToken cancellationToken = default(CancellationToken))
        {
            // SEC-01: 路径元字符拦截
            try
            {
                ShellArgument.ValidateLocalPath(certPath, "certPath");
            }
            catch (ArgumentException ex)
            {
                return new RemoteCommandResult { Command = "openssl", ExitCode = -1, Stderr = ex.Message };
            }
            if (!File.Exists(certPath))
                return new RemoteCommandResult { Command = "openssl", ExitCode = -1, Stderr = L10n.T("文件不存在") };

            if (Environment.OSVersion.Platform == PlatformID.Win32NT)
                return LocalToolProcess.Run("certutil", new[] { "-dump", certPath }, cancellationToken);
            var result = LocalToolProcess.Run("openssl", new[] { "x509", "-in", certPath, "-text", "-noout" }, cancellationToken);
            return result.IsSuccess ? result : LocalToolProcess.Run("openssl", new[] { "x509", "-inform", "DER", "-in", certPath, "-text", "-noout" }, cancellationToken);
        }

        private RemoteCommandResult ExecuteRemote(string command)
        {
            if (_session == null)
                return new RemoteCommandResult { Command = command, ExitCode = -1, Stderr = L10n.T("SSH 未连接") };
            return _session.RunCommand(command);
        }

        private void OnOutput(string msg) { OutputReceived?.Invoke(this, msg); }

        public void Dispose()
        {
            _session = null;
        }
    }

    /// <summary>证书工具配置</summary>
    public class CertificateInstallerConfig : ToolConfigBase
    {
        public List<string> TrustedCertPaths { get; set; }
        public bool AutoVerifyChain { get; set; }

        public override void ResetDefaults()
        {
            TrustedCertPaths = new List<string>();
            AutoVerifyChain = true;
        }

        protected override void LoadFromJson(string json)
        {
            TrustedCertPaths = ExtractStringList(json, "trustedCertPaths");
            AutoVerifyChain = ExtractBool(json, "autoVerifyChain", true);
        }

        protected override string ToJson()
        {
            var sb = new StringBuilder();
            sb.Append("{\"autoVerifyChain\":").Append(AutoVerifyChain ? "true" : "false");
            sb.Append(",\"trustedCertPaths\":[");
            for (int i = 0; i < TrustedCertPaths.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append('"').Append(Esc(TrustedCertPaths[i])).Append('"');
            }
            sb.Append("]}");
            return sb.ToString();
        }
    }
}
