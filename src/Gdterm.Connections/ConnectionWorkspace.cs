using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using Gdterm.Core;
using Gdterm.Core.Enums;
using Gdterm.Core.Models;

namespace Gdterm.Connections
{
    public enum ConnectionImportFormat { Native, Xshell, MobaXterm, WindTerm }

    /// <summary>Connection editing and import rules, independent of either desktop toolkit.</summary>
    public sealed class ConnectionWorkspace
    {
        private readonly IConnectionStore _store;
        public ConnectionWorkspace(IConnectionStore store) { _store = store ?? throw new ArgumentNullException(nameof(store)); }
        public IList<ConnectionConfig> LoadAll() { return _store.LoadAll(); }
        public IList<GroupNode> GetGroupTree()
        {
            var groups = _store.GetGroupTree().ToList();
            var ungrouped = _store.LoadAll().Where(c => string.IsNullOrWhiteSpace(c.GroupPath) || c.GroupPath.Trim('/').Length == 0).ToList();
            if (ungrouped.Count > 0) groups.Add(new GroupNode { Name = "", FullPath = "", Connections = ungrouped });
            return groups;
        }
        public void Delete(string id) { _store.Delete(id); }

        public ConnectionConfig SaveTerminalProfile(string id, TerminalProfile profile)
        {
            if (profile == null || string.IsNullOrWhiteSpace(profile.TerminalType) || HasControl(profile.TerminalType) ||
                HasControl(profile.FontName) || profile.FontSize < 0 || profile.FontSize > 48 ||
                profile.ScrollbackLines < 0 || profile.ScrollbackLines > Gdterm.Core.Constants.TerminalLimits.MaxScrollback ||
                !new[] { "Block", "Underline", "Bar" }.Contains(profile.CursorStyle) ||
                !new[] { "ContextMenu", "Remote", "Paste" }.Contains(profile.RightClickMode))
                throw new ArgumentException(L10n.T("终端设置无效。"));
            System.Text.Encoding.GetEncoding(profile.Encoding);
            var saved = _store.GetById(id);
            if (saved == null) throw new KeyNotFoundException(L10n.T("连接已不存在，请刷新后重试。"));
            if (saved.Metadata == null) saved.Metadata = new Dictionary<string, string>();
            saved.Metadata["terminalProfile"] = profile.ToJson();
            // These existing shorthand keys take precedence over profile JSON.
            saved.Metadata["term"] = profile.TerminalType;
            saved.Metadata["locale"] = profile.Locale ?? "";
            saved.Metadata["scrollback"] = profile.ScrollbackLines.ToString(System.Globalization.CultureInfo.InvariantCulture);
            saved.Metadata["autoLog"] = profile.AutoLog ? "true" : "false";
            saved.Metadata["renderer"] = profile.Renderer;
            _store.Update(saved);
            return saved;
        }

        public ConnectionConfig SaveSsh(ConnectionConfig draft, bool updateCredential = false, bool updateRoute = false)
        {
            if (draft == null) throw new ArgumentNullException(nameof(draft));
            var saved = string.IsNullOrEmpty(draft.Id) ? new ConnectionConfig { Protocol = ProtocolType.SSH } : _store.GetById(draft.Id);
            if (saved == null) throw new KeyNotFoundException(L10n.T("连接已不存在，请刷新后重试。"));
            if (saved.Protocol != ProtocolType.SSH) throw new ArgumentException(L10n.T("此编辑器仅支持 SSH；其他协议的导入配置会保留。"));
            // Read a separate object from the store, preserving fields outside this editor.
            saved.Name = draft.Name?.Trim(); saved.Host = draft.Host?.Trim(); saved.Port = draft.Port;
            saved.Username = draft.Username?.Trim(); saved.GroupPath = draft.GroupPath?.Trim().Trim('/');
            if (updateCredential) saved.CredentialRefId = draft.CredentialRefId;
            if (updateRoute)
            {
                ValidateRoute(draft.JumpChain, draft.Proxy);
                saved.JumpChain = draft.JumpChain == null ? null : new JumpChainConfig { Hops = draft.JumpChain.Hops.Select(h => new JumpHop {
                    Host = h.Host.Trim(), Port = h.Port, Username = h.Username?.Trim(), CredentialRefId = h.CredentialRefId }).ToList() };
                saved.Proxy = draft.Proxy?.Kind == ProxyKind.None ? null : draft.Proxy?.Clone();
                if (saved.Proxy != null) { saved.Proxy.Host = saved.Proxy.Host.Trim(); saved.Proxy.Username = saved.Proxy.Username?.Trim(); }
            }
            Validate(saved);
            if (string.IsNullOrEmpty(saved.Id)) return _store.Add(saved);
            _store.Update(saved);
            return saved;
        }

        public ConnectionConfig SaveDevice(ConnectionConfig draft)
        {
            if (draft == null || (draft.Protocol != ProtocolType.Telnet && draft.Protocol != ProtocolType.Serial))
                throw new ArgumentException(L10n.T("连接配置无效。"));
            var saved = string.IsNullOrEmpty(draft.Id) ? new ConnectionConfig { Protocol = draft.Protocol } : _store.GetById(draft.Id);
            if (saved == null) throw new KeyNotFoundException(L10n.T("连接已不存在，请刷新后重试。"));
            if (saved.Protocol != draft.Protocol) throw new ArgumentException(L10n.T("连接配置无效。"));
            saved.Name = draft.Name?.Trim(); saved.GroupPath = draft.GroupPath?.Trim().Trim('/');
            if (draft.Protocol == ProtocolType.Serial)
                saved.Serial = ConnectionConfigCopy.Clone(draft, draft.Name).Serial;
            else
            {
                saved.Host = draft.Host?.Trim(); saved.Port = draft.Port; saved.Username = draft.Username?.Trim();
                saved.CredentialRefId = draft.CredentialRefId;
                ValidateRoute(draft.JumpChain, draft.Proxy);
                saved.JumpChain = draft.JumpChain == null ? null : new JumpChainConfig
                {
                    Hops = draft.JumpChain.Hops.Select(h => new JumpHop
                    {
                        Host = h.Host.Trim(), Port = h.Port, Username = h.Username?.Trim(), CredentialRefId = h.CredentialRefId
                    }).ToList()
                };
                saved.Proxy = draft.Proxy?.Kind == ProxyKind.None ? null : draft.Proxy?.Clone();
                if (saved.Proxy != null) { saved.Proxy.Host = saved.Proxy.Host.Trim(); saved.Proxy.Username = saved.Proxy.Username?.Trim(); }
            }
            Validate(saved);
            if (string.IsNullOrEmpty(saved.Id)) return _store.Add(saved);
            _store.Update(saved); return saved;
        }

        public static void ValidateRoute(JumpChainConfig chain, ProxyConfig proxy)
        {
            if (chain != null)
            {
                if (chain.Hops == null || chain.Hops.Count == 0) throw new ArgumentException(L10n.T("已启用跳板，请至少添加一台跳板机。"));
                foreach (var hop in chain.Hops)
                    if (hop == null || InvalidRouteHost(hop.Host) || hop.Port < 1 || hop.Port > 65535 || HasControl(hop.Username) ||
                        IsOpaque(hop.Username) || string.IsNullOrWhiteSpace(hop.CredentialRefId))
                        throw new ArgumentException(L10n.T("跳板配置无效，请检查主机、端口和凭据。"));
            }
            if (proxy != null && (!Enum.IsDefined(typeof(ProxyKind), proxy.Kind) || (proxy.Kind != ProxyKind.None &&
                (InvalidRouteHost(proxy.Host) || proxy.Port < 1 || proxy.Port > 65535 || HasControl(proxy.Username) || IsOpaque(proxy.Username) || IsOpaque(proxy.Password)))))
                throw new ArgumentException(L10n.T("代理配置无效，请检查地址、端口和认证信息。"));
        }

        private static bool InvalidRouteHost(string host)
        {
            return string.IsNullOrWhiteSpace(host) || host.Any(char.IsWhiteSpace) || HasControl(host) || IsOpaque(host);
        }

        public IList<ConnectionConfig> ReadImport(string path, ConnectionImportFormat format)
        {
            IList<ConnectionConfig> rows;
            switch (format)
            {
                case ConnectionImportFormat.Native: rows = _store is ConnectionStoreJson source ? source.ReadFile(path) : new ConnectionStoreJson(path).LoadAll(); break;
                case ConnectionImportFormat.Xshell: rows = ExternalFormatImporter.ImportXshell(path); break;
                case ConnectionImportFormat.MobaXterm: rows = ExternalFormatImporter.ImportMobaXterm(path); break;
                case ConnectionImportFormat.WindTerm: rows = ExternalFormatImporter.ImportWindTerm(path); break;
                default: throw new ArgumentOutOfRangeException(nameof(format));
            }
            foreach (var row in rows) Validate(row);
            return rows;
        }

        public int Merge(IList<ConnectionConfig> imported)
        {
            if (imported == null) throw new ArgumentNullException(nameof(imported));
            // Validate the complete batch before any write or modification.
            foreach (var row in imported) Validate(row);
            var all = _store.LoadAll().ToList();
            var ids = new HashSet<string>(all.Where(c => !string.IsNullOrEmpty(c.Id)).Select(c => c.Id), StringComparer.Ordinal);
            var content = new HashSet<string>(all.Select(Signature), StringComparer.Ordinal);
            int added = 0;
            foreach (var row in imported)
            {
                if ((!string.IsNullOrEmpty(row.Id) && ids.Contains(row.Id)) || !content.Add(Signature(row))) continue;
                if (string.IsNullOrEmpty(row.Id)) row.Id = Guid.NewGuid().ToString();
                ids.Add(row.Id); all.Add(row); added++;
            }
            if (added > 0) _store.SaveAll(all);
            return added;
        }

        public void Export(string path)
        {
            path = Path.GetFullPath(path);
            if (_store is ConnectionStoreJson store && store.UsesPath(path))
                throw new IOException(L10n.T("请导出到其他文件，不能覆盖当前连接库。"));
            string directory = Path.GetDirectoryName(path);
            Directory.CreateDirectory(directory);
            string temporary = Path.Combine(directory, ".gdterm-export-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                new ConnectionStoreJson(temporary).SaveAll(_store.LoadAll(), false);
                // Replace the directory entry, rather than truncating a possible
                // hard link to the live store. Failed exports leave the old file intact.
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        public static bool IsOpaque(string value)
        {
            return value != null && (value.StartsWith("gdh1:", StringComparison.Ordinal) || value.StartsWith("gdh2:", StringComparison.Ordinal) || value.StartsWith(ProxyPasswordProtection.Prefix, StringComparison.Ordinal));
        }

        private static void Validate(ConnectionConfig row)
        {
            if (row == null || !Enum.IsDefined(typeof(ProtocolType), row.Protocol)) throw new ArgumentException(L10n.T("连接配置无效。"));
            if (string.IsNullOrWhiteSpace(row.Name) || HasControl(row.Name) || HasControl(row.GroupPath))
                throw new ArgumentException(L10n.T("请填写有效的连接名称和分组。"));
            if (row.Protocol == ProtocolType.Serial)
            {
                if (row.Serial == null) throw new ArgumentException(L10n.T("串口配置无效。"));
                row.Serial.Validate(); return;
            }
            if (string.IsNullOrWhiteSpace(row.Host) || HasControl(row.Host) || HasControl(row.Username) || row.Port < 1 || row.Port > 65535)
                throw new ArgumentException(L10n.T("请填写主机、端口和用户名。"));
            if (IsOpaque(row.Host) || IsOpaque(row.Username))
                throw new ArgumentException(L10n.T("连接字段尚未解锁或已损坏，请先在经典端解锁并导出配置。"));
            if (row.Proxy != null && IsOpaque(row.Proxy.Password))
                throw new ArgumentException(L10n.T("代理配置无效，请检查地址、端口和认证信息。"));
        }
        private static bool HasControl(string text) { return text != null && text.Any(char.IsControl); }
        private static string Signature(ConnectionConfig row)
        {
            return ConnectionStoreJson.SerializeConnections(new[] { row }, false);
        }
    }
}
