using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Gdterm.Core;

namespace Gdterm.Tools.Modules
{
    /// <summary>
    /// 端口扫描结果
    /// </summary>
    public class PortScanResult
    {
        public string Host { get; set; }
        public int Port { get; set; }
        public bool IsOpen { get; set; }
        public string Service { get; set; }
        public TimeSpan Latency { get; set; }
    }

    /// <summary>
    /// 异步TCP端口扫描器
    /// </summary>
    public class PortScannerTool : IToolModule
    {
        private PortScannerConfig _config;
        private CancellationTokenSource _cts;
        private readonly object sync = new object();
        private bool disposed;

        public string ToolId { get { return "port-scanner"; } }
        public string DisplayName { get { return L10n.T("端口扫描"); } }
        public string Description { get { return L10n.T("异步TCP端口扫描"); } }
        public string Category { get { return L10n.T("网络"); } }

        public event EventHandler<PortScanResult> PortScanned;
        public event EventHandler<string> ScanCompleted;

        public PortScannerTool()
        {
            _config = new PortScannerConfig();
        }

        public void LoadConfig() { _config.LoadFromFile(); }
        public void SaveConfig() { _config.SaveToFile(); }

        /// <summary>扫描指定主机的端口范围</summary>
        public async Task<List<PortScanResult>> ScanAsync(string host, int startPort, int endPort, IProgress<int> progress = null)
        {
            if (string.IsNullOrWhiteSpace(host) || startPort < 1 || endPort > 65535 || endPort < startPort)
                throw new ArgumentException("Invalid host or port range.");
            CancellationTokenSource current;
            lock (sync)
            {
                if (disposed) throw new ObjectDisposedException(nameof(PortScannerTool));
                if (_cts != null) throw new InvalidOperationException("A port scan is already running.");
                _cts = current = new CancellationTokenSource();
            }
            try
            {
                var results = new ConcurrentBag<PortScanResult>();
                int total = endPort - startPort + 1, scanned = 0;
                var tasks = new List<Task>();
                using (var semaphore = new SemaphoreSlim(Math.Max(1, Math.Min(512, _config.MaxConcurrency))))
                {
                    for (int port = startPort; port <= endPort; port++)
                    {
                        int p = port;
                        tasks.Add(Task.Run(async () =>
                        {
                            await semaphore.WaitAsync(current.Token);
                            try
                            {
                                var result = await ScanPortAsync(host, p, current.Token);
                                current.Token.ThrowIfCancellationRequested(); results.Add(result);
                                PortScanned?.Invoke(this, result);
                                int done = Interlocked.Increment(ref scanned); progress?.Report(done * 100 / total);
                            }
                            finally { semaphore.Release(); }
                        }, current.Token));
                    }
                    await Task.WhenAll(tasks);
                }
                current.Token.ThrowIfCancellationRequested();
                var list = new List<PortScanResult>(results); list.Sort((a, b) => a.Port.CompareTo(b.Port));
                ScanCompleted?.Invoke(this, string.Format(L10n.T("扫描完成: {0}:{1}-{2}, 发现{3}个开放端口"), host, startPort, endPort, FindOpenCount(list)));
                return list;
            }
            finally
            {
                lock (sync) { if (_cts == current) _cts = null; }
                current.Dispose();
            }
        }

        /// <summary>扫描常用端口预设</summary>
        public Task<List<PortScanResult>> ScanCommonPortsAsync(string host, IProgress<int> progress = null)
        {
            return ScanAsync(host, 1, 1024, progress);
        }

        /// <summary>取消扫描</summary>
        public void CancelScan()
        {
            lock (sync) _cts?.Cancel();
        }

        private async Task<PortScanResult> ScanPortAsync(string host, int port, CancellationToken token)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                using (var client = new TcpClient())
                {
                    token.ThrowIfCancellationRequested();
                    var task = client.ConnectAsync(host, port);
                    if (await Task.WhenAny(task, Task.Delay(Math.Max(100, Math.Min(30000, _config.TimeoutMs)), token)) == task)
                    {
                        await task;
                        sw.Stop();
                        return new PortScanResult { Host = host, Port = port, IsOpen = true, Service = GetServiceName(port), Latency = sw.Elapsed };
                    }
                }
            }
            catch { token.ThrowIfCancellationRequested(); }
            token.ThrowIfCancellationRequested();
            sw.Stop();
            return new PortScanResult { Host = host, Port = port, IsOpen = false, Latency = sw.Elapsed };
        }

        private int FindOpenCount(List<PortScanResult> results)
        {
            int count = 0;
            foreach (var r in results) if (r.IsOpen) count++;
            return count;
        }

        private string GetServiceName(int port)
        {
            switch (port)
            {
                case 21: return "FTP";
                case 22: return "SSH";
                case 23: return "Telnet";
                case 25: return "SMTP";
                case 53: return "DNS";
                case 80: return "HTTP";
                case 110: return "POP3";
                case 143: return "IMAP";
                case 443: return "HTTPS";
                case 993: return "IMAPS";
                case 995: return "POP3S";
                case 3306: return "MySQL";
                case 3389: return "RDP";
                case 5432: return "PostgreSQL";
                case 6379: return "Redis";
                case 8080: return "HTTP-Alt";
                case 8443: return "HTTPS-Alt";
                case 27017: return "MongoDB";
                default: return "";
            }
        }

        public void Dispose() { lock (sync) { disposed = true; _cts?.Cancel(); } }
    }

    /// <summary>端口扫描配置</summary>
    public class PortScannerConfig : ToolConfigBase
    {
        public int MaxConcurrency { get; set; }
        public int TimeoutMs { get; set; }
        public int[] CommonPorts { get; set; }

        public override void ResetDefaults()
        {
            // 低配默认并发收紧
            MaxConcurrency = 40;
            TimeoutMs = 3000;
            CommonPorts = new[] { 22, 80, 443, 3306, 3389, 5432, 6379, 8080 };
        }

        protected override void LoadFromJson(string json)
        {
            MaxConcurrency = ExtractInt(json, "maxConcurrency", 100);
            TimeoutMs = ExtractInt(json, "timeoutMs", 3000);
            var ports = ExtractStringList(json, "commonPorts");
            if (ports.Count > 0)
            {
                var list = new List<int>();
                foreach (var p in ports) { int v; if (int.TryParse(p, out v)) list.Add(v); }
                CommonPorts = list.ToArray();
            }
            else ResetDefaults();
        }

        protected override string ToJson()
        {
            var sb = new StringBuilder();
            sb.Append("{\"maxConcurrency\":").Append(MaxConcurrency);
            sb.Append(",\"timeoutMs\":").Append(TimeoutMs);
            sb.Append(",\"commonPorts\":[");
            for (int i = 0; i < CommonPorts.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(CommonPorts[i]);
            }
            sb.Append("]}");
            return sb.ToString();
        }
    }
}
