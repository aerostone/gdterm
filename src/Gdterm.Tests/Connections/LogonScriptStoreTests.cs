using System;
using System.Collections.Generic;
using System.IO;
using Gdterm.Connections;
using Gdterm.Core.Models;

namespace Gdterm.Tests.Connections
{
    public static class LogonScriptStoreTests
    {
        public static void Run()
        {
            string root = Path.Combine(Path.GetTempPath(), "gdterm-scripts-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string path = Path.Combine(root, "scripts.json");
                var store = new LogonScriptStore(path);
                var script = new LogonScript { Id = "id", Name = "中文 \"script\"", AssociatedConnectionId = "connection", Steps = new List<LogonStep> {
                    new LogonStep { Type = LogonStepType.Send, Value = "printf '{[escaped]}'\r\n", TimeoutMs = 1234 },
                    new LogonStep { Type = LogonStepType.Delay, TimeoutMs = 25 },
                    new LogonStep { Type = LogonStepType.Wait, Value = "ready", TimeoutMs = 3000 } } };
                store.Save(new List<LogonScript> { script });
                var read = store.Load(true)[0];
                Assert.Equal(script.Name, read.Name, "script name roundtrip");
                Assert.Equal(script.Steps[0].Value, read.Steps[0].Value, "script escaped command roundtrip");
                Assert.Equal(LogonStepType.Delay, read.Steps[1].Type, "script order retained");
                Assert.Equal(25, read.Steps[1].TimeoutMs, "script delay retained");
                script.Enabled = false; store.Save(new List<LogonScript> { script });
                Assert.True(!store.Load(true)[0].Enabled, "script disable persists on atomic replacement");
                Assert.Equal(0, Directory.GetFiles(root, "*.tmp").Length, "script save leaves no temporary files");
                File.WriteAllText(path, "{\"scripts\":[{\"name\":\"truncated");
                bool rejected = false;
                try { store.Load(true); } catch { rejected = true; }
                Assert.True(rejected, "strict script editing rejects malformed input");
                Assert.Equal(0, store.Load().Count, "legacy best effort loading remains compatible");
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
