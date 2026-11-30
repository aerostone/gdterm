using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Gdterm.Core;

namespace Gdterm.Tools.Modules
{
    /// <summary>
    /// 网络扫描套件——IP扫描/DNS/Traceroute/Ping/子网计算/WHOIS
    /// </summary>
    public class NetworkScannerTool : IToolModule
    {
        public string ToolId { get { return "net-scanner"; } }
        public string DisplayName { get { return L10n.T("网络扫描"); } }
        public string Description { get { return L10n.T("IP扫描/DNS/Traceroute/Ping监控/子网计算/WHOIS"); } }
        public string Category { get { return L10n.T("网络"); } }

        public event EventHandler<string> OutputReceived;

        // ── IP扫描：Ping + 端口 + 主机名 ──
        public async Task<List<HostScanResult>> ScanSubnetAsync(string cidr, int port = 0, IProgress<int> progress = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var ips = ExpandCidr(cidr);
            var results = new ConcurrentBag<HostScanResult>();
            var scanned = 0;
            var semaphore = new SemaphoreSlim(30); // 低配默认并发

            var tasks = new List<Task>();
            foreach (var ip in ips)
            {
                tasks.Add(Task.Run(async () =>
                {
                    await semaphore.WaitAsync(cancellationToken);
                    try
                    {
                        var result = new HostScanResult { IP = ip };
                        using (var ping = new Ping())
                        {
                            try
                            {
                                var reply = await ping.SendPingAsync(ip, 2000);
                                result.IsAlive = reply.Status == IPStatus.Success;
                                result.LatencyMs = reply.RoundtripTime;
                            }
                            catch { }
                        }

                        cancellationToken.ThrowIfCancellationRequested();
                        if (result.IsAlive)
                        {
                            try { result.HostName = (await WithCancellation(Dns.GetHostEntryAsync(ip), cancellationToken)).HostName; }
                            catch (OperationCanceledException) { throw; }
                            catch { }

                            if (port > 0)
                            {
                                try
                                {
                                    using (var tcp = new TcpClient())
                                    {
                                        var task = tcp.ConnectAsync(ip, port);
                                        if (await Task.WhenAny(task, Task.Delay(2000)) == task)
                                        {
                                            await task;
                                            result.PortOpen = true;
                                        }
                                    }
                                }
                                catch { }
                            }
                        }

                        results.Add(result);
                        var done = Interlocked.Increment(ref scanned);
                        progress?.Report(done * 100 / ips.Count);
                    }
                    finally { semaphore.Release(); }
                }));
            }

            try { await Task.WhenAll(tasks); }
            finally { semaphore.Dispose(); }
            cancellationToken.ThrowIfCancellationRequested();
            var list = new List<HostScanResult>(results);
            list.Sort((a, b) => CompareIP(a.IP, b.IP));
            OnOutput(string.Format(L10n.T("子网扫描完成: {0}, 发现{1}台主机"), cidr, CountAlive(list)));
            return list;
        }

        // ── DNS查询 ──
        public DnsResult QueryDns(string hostname)
        {
            var result = new DnsResult { HostName = hostname };
            try
            {
                var entries = Dns.GetHostEntry(hostname);
                result.IPAddresses = new List<string>();
                foreach (var addr in entries.AddressList)
                {
                    result.IPAddresses.Add(addr.ToString());
                    if (addr.AddressFamily == AddressFamily.InterNetwork)
                        result.IPv4 = addr.ToString();
                    else if (addr.AddressFamily == AddressFamily.InterNetworkV6)
                        result.IPv6 = addr.ToString();
                }
                result.IsSuccess = true;
            }
            catch (Exception ex)
            {
                result.Error = ex.Message;
            }
            OnOutput(string.Format("DNS: {0} → {1}", hostname, result.IPv4 ?? L10n.T("无结果")));
            return result;
        }

        public async Task<DnsResult> QueryDnsAsync(string hostname, CancellationToken token = default(CancellationToken))
        {
            token.ThrowIfCancellationRequested();
            var result = new DnsResult { HostName = hostname };
            try
            {
                var entry = await WithCancellation(Dns.GetHostEntryAsync(hostname), token);
                result.IPAddresses = new List<string>();
                foreach (var address in entry.AddressList)
                {
                    result.IPAddresses.Add(address.ToString());
                    if (address.AddressFamily == AddressFamily.InterNetwork) result.IPv4 = address.ToString();
                    else if (address.AddressFamily == AddressFamily.InterNetworkV6) result.IPv6 = address.ToString();
                }
                result.IsSuccess = result.IPAddresses.Count > 0;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { result.Error = ex.Message; }
            return result;
        }

        private static async Task<T> WithCancellation<T>(Task<T> task, CancellationToken token)
        {
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                var delay = Task.Delay(10000, timeout.Token);
                if (await Task.WhenAny(task, delay) != task)
                {
                    // Observe DNS failures even after the caller has stopped waiting.
                    _ = task.ContinueWith(failed => { var observed = failed.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                    token.ThrowIfCancellationRequested();
                    throw new TimeoutException("DNS lookup exceeded ten seconds.");
                }
                timeout.Cancel(); return await task;
            }
        }

        // ── Traceroute ──
        public async Task<List<TracerouteHop>> TracerouteAsync(string host, int maxHops = 30, CancellationToken ct = default)
        {
            var hops = new List<TracerouteHop>();
            ct.ThrowIfCancellationRequested();
            var ip = (await WithCancellation(Dns.GetHostEntryAsync(host), ct)).AddressList[0];

            for (int ttl = 1; ttl <= maxHops; ttl++)
            {
                ct.ThrowIfCancellationRequested();
                var hop = new TracerouteHop { Hop = ttl };
                try
                {
                    using (var ping = new Ping())
                    {
                        var opts = new PingOptions(ttl, true);
                        var buffer = new byte[32];
                        var reply = await ping.SendPingAsync(ip, 5000, buffer, opts);

                        hop.Address = reply.Address?.ToString() ?? "*";
                        hop.LatencyMs = reply.RoundtripTime;
                        hop.Status = reply.Status;

                        if (reply.Status == IPStatus.Success)
                        {
                            hops.Add(hop);
                            OnOutput(string.Format("traceroute #{0}: {1} ({2}ms) ✓", ttl, hop.Address, hop.LatencyMs));
                            break; // 到达目标
                        }
                        else if (reply.Status == IPStatus.TtlExpired)
                        {
                            try { hop.HostName = (await WithCancellation(Dns.GetHostEntryAsync(reply.Address), ct)).HostName; }
                            catch (OperationCanceledException) { throw; }
                            catch { }
                        }
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch
                {
                    hop.Address = "*";
                    hop.Status = IPStatus.TimedOut;
                }

                hops.Add(hop);
                OnOutput(string.Format("traceroute #{0}: {1} ({2}ms)", ttl, hop.Address, hop.LatencyMs));

                if (ct.IsCancellationRequested) break;
            }

            return hops;
        }

        // ── Ping实时监控 ──
        public async Task PingMonitorAsync(string host, int count, int intervalMs, Action<PingMonitorResult> onPing, CancellationToken ct = default)
        {
            for (int i = 0; i < count && !ct.IsCancellationRequested; i++)
            {
                var result = new PingMonitorResult { Sequence = i + 1 };
                try
                {
                    using (var ping = new Ping())
                    {
                        var reply = await ping.SendPingAsync(host, 5000);
                        result.Status = reply.Status;
                        result.LatencyMs = reply.RoundtripTime;
                        result.Address = reply.Address?.ToString();
                    }
                }
                catch (Exception ex)
                {
                    result.Status = IPStatus.Unknown;
                    result.Error = ex.Message;
                }

                result.Timestamp = DateTime.Now;
                onPing?.Invoke(result);

                if (i < count - 1 && !ct.IsCancellationRequested)
                    await Task.Delay(intervalMs, ct);
            }
        }

        // ── 子网CIDR计算 ──
        public SubnetInfo CalculateSubnet(string cidr)
        {
            var parts = cidr.Split('/');
            if (parts.Length != 2) return null;

            IPAddress address; int prefixLen;
            if (!IPAddress.TryParse(parts[0], out address) || address.AddressFamily != AddressFamily.InterNetwork ||
                !int.TryParse(parts[1], out prefixLen) || prefixLen < 0 || prefixLen > 32) return null;
            var ipBytes = address.GetAddressBytes();

            uint mask = prefixLen == 0 ? 0 : ~((1u << (32 - prefixLen)) - 1);
            uint ip = (uint)((ipBytes[0] << 24) | (ipBytes[1] << 16) | (ipBytes[2] << 8) | ipBytes[3]);
            uint network = ip & mask;
            uint broadcast = network | ~mask;
            uint firstHost = prefixLen >= 31 ? network : network + 1;
            uint lastHost = prefixLen >= 31 ? broadcast : broadcast - 1;
            uint hostCount = lastHost - firstHost + 1;

            return new SubnetInfo
            {
                CIDR = cidr,
                NetworkAddress = FormatIP(network),
                BroadcastAddress = FormatIP(broadcast),
                SubnetMask = FormatIP(mask),
                FirstHost = FormatIP(firstHost),
                LastHost = FormatIP(lastHost),
                HostCount = hostCount,
                PrefixLength = prefixLen
            };
        }

        // ── WHOIS查询 ──
        public async Task<string> WhoisQueryAsync(string domain, CancellationToken token = default(CancellationToken), bool throwOnError = false)
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(domain) || domain.Length > 253 || domain.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
                throw new ArgumentException("Invalid WHOIS domain.");
            var tld = domain.Contains(".") ? domain.Substring(domain.LastIndexOf('.') + 1) : "com";
            string server;
            switch (tld.ToLower())
            {
                case "com": server = "whois.verisign-grs.com"; break;
                case "net": server = "whois.verisign-grs.com"; break;
                case "org": server = "whois.pir.org"; break;
                case "cn": server = "whois.cnnic.cn"; break;
                default: server = "whois.iana.org"; break;
            }

            try
            {
                using (var tcp = new TcpClient())
                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
                using (deadline.Token.Register(() => { try { tcp.Close(); } catch { } }))
                {
                    deadline.CancelAfter(15000);
                    await tcp.ConnectAsync(server, 43);
                    using (var stream = tcp.GetStream())
                    {
                        var cmd = Encoding.ASCII.GetBytes(domain + "\r\n");
                        await stream.WriteAsync(cmd, 0, cmd.Length);
                        var buffer = new byte[8192];
                        var sb = new StringBuilder();
                        int read;
                        do
                        {
                            read = await stream.ReadAsync(buffer, 0, buffer.Length);
                            token.ThrowIfCancellationRequested();
                            sb.Append(Encoding.ASCII.GetString(buffer, 0, read));
                            if (sb.Length > 250000) throw new InvalidOperationException("WHOIS response exceeds 250000 characters.");
                        } while (read > 0);
                        return sb.ToString();
                    }
                }
            }
            catch (Exception ex)
            {
                token.ThrowIfCancellationRequested();
                if (throwOnError) throw;
                return L10n.T("WHOIS查询失败: ") + ex.Message;
            }
        }

        // ── 辅助 ──
        private List<string> ExpandCidr(string cidr)
        {
            var result = new List<string>();
            var parts = cidr.Split('/');
            if (parts.Length != 2) { result.Add(parts[0]); return result; }

            var subnet = CalculateSubnet(cidr);
            if (subnet == null) throw new ArgumentException("Invalid IPv4 CIDR.");
            var ipBytes = IPAddress.Parse(subnet.FirstHost).GetAddressBytes();
            uint first = (uint)((ipBytes[0] << 24) | (ipBytes[1] << 16) | (ipBytes[2] << 8) | ipBytes[3]);
            uint count = Math.Min(subnet.HostCount, 1024);
            for (uint i = 0; i < count; i++) result.Add(FormatIP(first + i));
            return result;
        }

        private string FormatIP(uint ip)
        {
            return string.Format("{0}.{1}.{2}.{3}", (ip >> 24) & 0xFF, (ip >> 16) & 0xFF, (ip >> 8) & 0xFF, ip & 0xFF);
        }

        private int CompareIP(string a, string b)
        {
            var aParts = a.Split('.'); var bParts = b.Split('.');
            for (int i = 0; i < 4; i++)
            {
                int ai, bi;
                int.TryParse(aParts[i], out ai);
                int.TryParse(bParts[i], out bi);
                if (ai != bi) return ai.CompareTo(bi);
            }
            return 0;
        }

        private int CountAlive(List<HostScanResult> list)
        {
            int count = 0;
            foreach (var h in list) if (h.IsAlive) count++;
            return count;
        }

        private void OnOutput(string msg) { OutputReceived?.Invoke(this, msg); }

        public void LoadConfig() { }

        public void SaveConfig() { }

        public void Dispose() { }
    }

    // ── 数据模型 ──
    public class HostScanResult
    {
        public string IP { get; set; }
        public string HostName { get; set; }
        public bool IsAlive { get; set; }
        public long LatencyMs { get; set; }
        public bool PortOpen { get; set; }
    }

    public class DnsResult
    {
        public string HostName { get; set; }
        public string IPv4 { get; set; }
        public string IPv6 { get; set; }
        public List<string> IPAddresses { get; set; }
        public bool IsSuccess { get; set; }
        public string Error { get; set; }
    }

    public class TracerouteHop
    {
        public int Hop { get; set; }
        public string Address { get; set; }
        public string HostName { get; set; }
        public long LatencyMs { get; set; }
        public IPStatus Status { get; set; }
    }

    public class PingMonitorResult
    {
        public int Sequence { get; set; }
        public DateTime Timestamp { get; set; }
        public long LatencyMs { get; set; }
        public IPStatus Status { get; set; }
        public string Address { get; set; }
        public string Error { get; set; }
        public bool IsSuccess { get { return Status == IPStatus.Success; } }
    }

    public class SubnetInfo
    {
        public string CIDR { get; set; }
        public string NetworkAddress { get; set; }
        public string BroadcastAddress { get; set; }
        public string SubnetMask { get; set; }
        public string FirstHost { get; set; }
        public string LastHost { get; set; }
        public uint HostCount { get; set; }
        public int PrefixLength { get; set; }
    }
}
