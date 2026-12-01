using System;
using System.Collections.Generic;
using System.IO;
using Gdterm.Connections;
using Gdterm.Core.Enums;
using Gdterm.Core.Models;

namespace Gdterm.Tests.Connections
{
    public static class ConnectionStoreJsonTests
    {
        public static void Run()
        {
            Console.WriteLine("[test] ConnectionStoreJson");
            var dir = Path.Combine(Path.GetTempPath(), "gdterm-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "connections.json");

            try
            {
                var store = new ConnectionStoreJson(path);

                // empty file → empty list
                var empty = store.LoadAll();
                Assert.Equal(0, empty.Count, "LoadAll empty when missing");

                var cfg = new ConnectionConfig
                {
                    Name = "lab-ssh",
                    Protocol = ProtocolType.SSH,
                    Host = "10.0.0.1",
                    Port = 22,
                    Username = "root",
                    GroupPath = "prod/web"
                };
                var added = store.Add(cfg);
                Assert.True(!string.IsNullOrEmpty(added.Id), "Add assigns Id");

                var loaded = store.LoadAll();
                Assert.Equal(1, loaded.Count, "one connection after Add");
                Assert.Equal("lab-ssh", loaded[0].Name, "name round-trip");
                Assert.Equal("10.0.0.1", loaded[0].Host, "host round-trip");
                Assert.Equal(ProtocolType.SSH, loaded[0].Protocol, "protocol round-trip");

                // no password field in JSON (credential ref only)
                var json = File.ReadAllText(path);
                Assert.NotContains(json, "Password", "connections.json must not contain Password key");
                Assert.NotContains(json, "password", "connections.json must not contain password key");

                var byId = store.GetById(added.Id);
                Assert.True(byId != null && byId.Host == "10.0.0.1", "GetById works");

                // metadata + serial round-trip（0.1.119 前 metadata 只写不读、serial 完全不落盘）
                added.Metadata = new Dictionary<string, string>
                {
                    { "notes", "备注含 \"引号\" 与 \\ 反斜杠" },
                    { "rdp_colordepth", "32" },
                    { "rdp_engine", "auto" }
                };
                added.Serial = new SerialConfig
                {
                    PortName = "COM3",
                    ReadTimeout = 1234, WriteTimeout = 2345, DtrEnable = true, RtsEnable = true, NewLine = "\n",
                    BaudRate = 115200,
                    DataBits = 8,
                    StopBits = System.IO.Ports.StopBits.One,
                    Parity = System.IO.Ports.Parity.None
                };
                added.JumpChain = new JumpChainConfig { Hops = new List<JumpHop> {
                    new JumpHop { Host = "jump-one", Port = 2222, Username = "jump-user", CredentialRefId = "hop-key" },
                    new JumpHop { Host = "jump-two", Port = 2200, Username = "", CredentialRefId = "hop-password" }
                } };
                store.Update(added);

                var reloaded = store.GetById(added.Id);
                Assert.True(reloaded != null, "reload after Update");
                Assert.True(reloaded.Metadata != null && reloaded.Metadata.Count == 3, "metadata survives save/load");
                Assert.Equal("32", reloaded.Metadata["rdp_colordepth"], "metadata value round-trip");
                Assert.True(reloaded.Serial != null && reloaded.Serial.PortName == "COM3"
                    && reloaded.Serial.BaudRate == 115200, "serial config survives save/load");

                Assert.True(reloaded.Serial.ReadTimeout == 1234 && reloaded.Serial.WriteTimeout == 2345 && reloaded.Serial.DtrEnable && reloaded.Serial.RtsEnable && reloaded.Serial.NewLine == "\n", "all serial options survive disk roundtrip");

                Assert.Equal(2, reloaded.JumpChain.Hops.Count, "all jump hops survive disk round-trip");
                Assert.Equal("hop-key", reloaded.JumpChain.Hops[0].CredentialRefId, "first hop private-key reference survives");
                Assert.Equal("hop-password", reloaded.JumpChain.Hops[1].CredentialRefId, "second hop password reference survives");
                Assert.Equal("jump-two", reloaded.JumpChain.Hops[1].Host, "hop order survives");
                Assert.True(reloaded.RequiresTunnel && reloaded.Tunnel == null, "jump-only disk config keeps routing");
                store.Delete(added.Id);
                Assert.Equal(0, store.LoadAll().Count, "Delete removes connection");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }
    }
}
