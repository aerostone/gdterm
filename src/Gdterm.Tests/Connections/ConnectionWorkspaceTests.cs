using System;
using System.Collections.Generic;
using System.IO;
using Gdterm.Connections;
using Gdterm.Core.Enums;
using Gdterm.Core.Models;
namespace Gdterm.Tests.Connections
{
    public static class ConnectionWorkspaceTests
    {
        public static void Run()
        {
            string root = Path.Combine(Path.GetTempPath(), "gdterm-workspace-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var store = new ConnectionStoreJson(Path.Combine(root, "connections.json"), () => "ConnectionTests!43859");
                var workspace = new ConnectionWorkspace(store);
                var saved = workspace.SaveSsh(new ConnectionConfig { Name = "test", Host = "example.test", Port = 22,
                    Username = "root", GroupPath = "team/lab" });
                Assert.True(!string.IsNullOrEmpty(saved.Id), "workspace assigns stable connection id");
                saved.Metadata = new Dictionary<string, string> { { "cursorStyle", "Bar" }, { "autoLog", "false" } };
                saved.CredentialRefId = "vault-ref";
                saved.JumpChain = new JumpChainConfig { Hops = new List<JumpHop> { new JumpHop { Host = "jump.test", Port = 22 } } };
                store.Update(saved);
                workspace.SaveSsh(new ConnectionConfig { Id = saved.Id, Name = "edited", Host = saved.Host, Port = 2200,
                    Username = "user", GroupPath = saved.GroupPath });
                var edited = store.GetById(saved.Id);
                Assert.Equal("vault-ref", edited.CredentialRefId, "edit preserves credential reference");
                Assert.Equal("Bar", edited.Metadata["cursorStyle"], "edit preserves terminal metadata");
                Assert.Equal("jump.test", edited.JumpChain.Hops[0].Host, "edit preserves jump chain");
                Assert.Equal("team", store.GetGroupTree()[0].Name, "same group tree model");
                int count = workspace.Merge(new[] { edited, new ConnectionConfig { Id = saved.Id, Name = "collision", Host = "other.test", Port = 22, Protocol = ProtocolType.SSH } });
                Assert.Equal(0, count, "import never overwrites same id");
                var duplicate = store.GetById(saved.Id); duplicate.Id = Guid.NewGuid().ToString();
                duplicate.Metadata = new Dictionary<string, string> { { "autoLog", "false" }, { "cursorStyle", "Bar" } };
                Assert.Equal(0, workspace.Merge(new[] { duplicate }), "import deduplicates semantically identical rows");
                duplicate.Metadata["cursorStyle"] = "Underline";
                Assert.Equal(1, workspace.Merge(new[] { duplicate }), "different advanced options must not be lost as duplicates");
                workspace.Delete(duplicate.Id);
                workspace.SaveSsh(new ConnectionConfig { Id = saved.Id, Name = edited.Name, Host = edited.Host, Port = edited.Port,
                    Username = edited.Username, GroupPath = edited.GroupPath, CredentialRefId = "new-ref" }, true);
                Assert.Equal("new-ref", store.GetById(saved.Id).CredentialRefId, "explicit credential selection persists");
                workspace.SaveSsh(new ConnectionConfig { Id = saved.Id, Name = edited.Name, Host = edited.Host, Port = edited.Port,
                    Username = edited.Username, GroupPath = edited.GroupPath, CredentialRefId = null }, true);
                Assert.True(string.IsNullOrEmpty(store.GetById(saved.Id).CredentialRefId), "explicit automatic selection removes old reference");
                workspace.SaveTerminalProfile(saved.Id, new TerminalProfile { FontSize = 18, FontName = "monospace", CursorStyle = "Bar", TerminalType = "screen-256color" });
                var configured = store.GetById(saved.Id);
                Assert.Equal(18, TerminalProfile.FromMetadata(configured.Metadata).FontSize, "terminal settings persisted through shared workspace");
                Assert.Equal("screen-256color", TerminalProfile.FromMetadata(configured.Metadata).TerminalType, "profile shorthand and JSON agree");
                Assert.Equal("jump.test", configured.JumpChain.Hops[0].Host, "terminal settings preserve jump chain");
                Assert.Equal("Bar", configured.Metadata["cursorStyle"], "terminal settings preserve unrelated metadata");
                bool badProfile = false;
                try { workspace.SaveTerminalProfile(saved.Id, new TerminalProfile { FontSize = -1 }); } catch (ArgumentException) { badProfile = true; }
                Assert.True(badProfile, "invalid terminal settings rejected before persistence");
                Assert.Equal(18, TerminalProfile.FromMetadata(store.GetById(saved.Id).Metadata).FontSize, "invalid settings leave previous configuration intact");
                var withProxy = store.GetById(saved.Id);
                withProxy.Proxy = new ProxyConfig { Kind = ProxyKind.Socks5, Host = "proxy.test", Port = 1080, Username = "proxy-user", Password = "PrivateProxySecret123!" };
                store.Update(withProxy);
                string exported = Path.Combine(root, "export.json");
                workspace.Export(exported);
                Assert.True(!File.ReadAllText(exported).Contains("\"password\""), "export has no password field");
                Assert.Equal("PrivateProxySecret123!", store.GetById(saved.Id).Proxy.Password, "export leaves original proxy secret unchanged");
                var imported = workspace.ReadImport(exported, ConnectionImportFormat.Native);
                Assert.Equal(1, imported.Count, "native export readback");
                Assert.Equal(2200, imported[0].Port, "native export preserves edited port");
                File.WriteAllText(exported, "old export");
                workspace.Export(exported);
                Assert.Equal(1, workspace.ReadImport(exported, ConnectionImportFormat.Native).Count, "existing export is safely replaced");
                bool sameFileRejected = false;
                try { workspace.Export(Path.Combine(root, "connections.json")); } catch (IOException) { sameFileRejected = true; }
                Assert.True(sameFileRejected, "export must not strip credentials from the live store");
#if NET8_0_OR_GREATER
                if (!OperatingSystem.IsWindows())
                {
                    string alias = Path.Combine(root, "store-alias.json");
                    File.CreateSymbolicLink(alias, Path.Combine(root, "connections.json"));
                    bool aliasRejected = false;
                    try { workspace.Export(alias); } catch (IOException) { aliasRejected = true; }
                    Assert.True(aliasRejected, "export rejects symbolic aliases of the live store");
                    Directory.CreateSymbolicLink(Path.Combine(root, "linked-root"), root);
                    aliasRejected = false;
                    try { workspace.Export(Path.Combine(root, "linked-root", "connections.json")); } catch (IOException) { aliasRejected = true; }
                    Assert.True(aliasRejected, "export rejects directory aliases of the live store");
                    string indirect = Path.Combine(root, "indirect-alias.json");
                    File.CreateSymbolicLink(indirect, Path.Combine(root, "linked-root", "connections.json"));
                    aliasRejected = false;
                    try { workspace.Export(indirect); } catch (IOException) { aliasRejected = true; }
                    Assert.True(aliasRejected, "link targets with aliased parent directories are fully canonicalized");
                }
#endif
                Assert.Equal("PrivateProxySecret123!", store.GetById(saved.Id).Proxy.Password, "export aliases never change the live secret");
                bool rejected = false;
                try { workspace.Merge(new[] { new ConnectionConfig { Name = "valid", Host = "valid.test", Port = 22, Protocol = ProtocolType.SSH },
                    new ConnectionConfig { Name = "invalid", Host = "gdh2:locked", Port = 22, Protocol = ProtocolType.SSH } }); }
                catch (ArgumentException) { rejected = true; }
                Assert.True(rejected, "locked or malformed host rejected");
                Assert.Equal(1, store.LoadAll().Count, "invalid batch leaves store unchanged");
                var serial = workspace.SaveDevice(new ConnectionConfig { Name = "serial", Protocol = ProtocolType.Serial, Serial = new SerialConfig { PortName = "COM3", DtrEnable = true, NewLine = "\n" } });
                serial.Metadata = new Dictionary<string, string> { { "notes", "keep" } }; serial.CredentialRefId = "keep-ref"; store.Update(serial);
                var serialEdit = new ConnectionConfig { Id = serial.Id, Name = "changed", Protocol = ProtocolType.Serial, Serial = serial.Serial };
                workspace.SaveDevice(serialEdit);
                var serialReload = store.GetById(serial.Id);
                Assert.True(serialReload.Metadata["notes"] == "keep" && serialReload.CredentialRefId == "keep-ref" && serialReload.Serial.DtrEnable && serialReload.Serial.NewLine == "\n", "device editing preserves unrelated configuration and complete serial settings");
                string beforeDevice = File.ReadAllText(Path.Combine(root, "connections.json"));
                bool invalidDevice = false;
                try { serialEdit.Serial.DataBits = 3; workspace.SaveDevice(serialEdit); } catch (ArgumentException) { invalidDevice = true; }
                Assert.True(invalidDevice && File.ReadAllText(Path.Combine(root, "connections.json")) == beforeDevice, "invalid serial edit cannot change persisted data");
                invalidDevice = false;
                try { workspace.SaveDevice(new ConnectionConfig { Id = saved.Id, Name = "wrong protocol", Protocol = ProtocolType.Telnet, Host = "localhost", Port = 23 }); } catch (ArgumentException) { invalidDevice = true; }
                Assert.True(invalidDevice, "device editor cannot change an SSH protocol");
                workspace.Delete(serial.Id);
                var telnet = workspace.SaveDevice(new ConnectionConfig { Name = "telnet", Protocol = ProtocolType.Telnet, Host = "localhost", Port = 23 });
                Assert.True(store.GetById(telnet.Id).Protocol == ProtocolType.Telnet, "shared workspace creates Telnet configuration");
                workspace.Delete(telnet.Id);
                var ungrouped = workspace.SaveSsh(new ConnectionConfig { Name = "ungrouped", Host = "root.test", Port = 22 });
                Assert.True(workspace.GetGroupTree().Count == 2 && workspace.GetGroupTree()[1].Connections.Count == 1,
                    "workspace includes ungrouped rows without changing classic tree contract");
                var route = store.GetById(saved.Id);
                route.JumpChain = new JumpChainConfig { Hops = new List<JumpHop> {
                    new JumpHop { Host = "first.test", Port = 2201, Username = "first", CredentialRefId = "first-key" },
                    new JumpHop { Host = "second.test", Port = 2202, Username = "second", CredentialRefId = "second-key" } } };
                route.Proxy = new ProxyConfig { Kind = ProxyKind.Http, Host = "proxy.test", Port = 8080, Username = "proxy", Password = "route-secret" };
                workspace.SaveSsh(route, true, true);
                var routeSaved = store.GetById(saved.Id);
                Assert.Equal("second.test", routeSaved.JumpChain.Hops[1].Host, "shared route editing preserves ordered hops");
                Assert.Equal("route-secret", routeSaved.Proxy.Password, "shared proxy authentication round trips");
                route.JumpChain.Hops[0].Host = "changed-draft.test"; route.Proxy.Password = "changed-draft";
                Assert.Equal("first.test", store.GetById(saved.Id).JumpChain.Hops[0].Host, "mutating route draft does not mutate saved configuration");
                route.JumpChain.Hops.Clear(); bool invalidRoute = false;
                string beforeInvalidRoute = File.ReadAllText(Path.Combine(root, "connections.json"));
                try { workspace.SaveSsh(route, true, true); } catch (ArgumentException) { invalidRoute = true; }
                Assert.True(invalidRoute && beforeInvalidRoute == File.ReadAllText(Path.Combine(root, "connections.json")), "invalid enabled route is rejected without a write");
                route.JumpChain = null; route.Proxy = null; workspace.SaveSsh(route, true, true);
                Assert.True(store.GetById(saved.Id).JumpChain == null && store.GetById(saved.Id).Proxy == null, "explicit direct route clears old jump and proxy");
                Assert.Equal(18, TerminalProfile.FromMetadata(store.GetById(saved.Id).Metadata).FontSize, "advanced editing preserves terminal profile");
                workspace.Delete(ungrouped.Id);
                workspace.Delete(saved.Id);
                Assert.Equal(0, store.LoadAll().Count, "workspace delete persists");
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
