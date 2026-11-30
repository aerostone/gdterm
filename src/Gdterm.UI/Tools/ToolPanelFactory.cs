using System;
using System.Linq;
using System.Threading.Tasks;
using Gdterm.Core;
using Gdterm.Core.Security;
using Gdterm.Tools;
using Gdterm.Tools.Modules;

namespace Gdterm.UI.Tools
{
    internal static class ToolPanelFactory
    {
        public static System.Windows.Forms.Control Create(IToolModule tool)
        {
            if (tool is RepoConfigTool typedRepoConfig) return RepoConfigToolPanel.Create(typedRepoConfig);
            if (tool is TimeSyncTool typedTimeSync) return TimeSyncToolPanel.Create(typedTimeSync);
            if (tool is CertificateInstallerTool typedCertificateInstaller) return CertificateInstallerToolPanel.Create(typedCertificateInstaller);
            if (tool is NetworkScannerTool typedNetworkScanner) return NetworkScannerToolPanel.Create(typedNetworkScanner);
            if (tool is PortScannerTool typedPortScanner) return PortScannerToolPanel.Create(typedPortScanner);
            if (tool is NetworkDiagnosticsTool typedNetworkDiagnostics) return NetworkDiagnosticsToolPanel.Create(typedNetworkDiagnostics);
            throw new NotSupportedException(tool?.ToolId);
        }
    }
}
