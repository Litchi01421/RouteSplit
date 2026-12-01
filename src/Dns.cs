using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace RouteSplit.V4
{
    public sealed class DnsQueryResult
    {
        public readonly List<string> Ipv4 = new List<string>();
        public int Ttl = 300;
        public string Server = "";
        public string Error;
        public long ElapsedMs;
        public bool Success { get { return Ipv4.Count > 0; } }
    }

    /// <summary>
    /// Small RFC 1035 client (A records only). Using our own client instead of
    /// Resolve-DnsName/Dns.GetHostAddresses gives per-server timeouts and lets a
    /// query be pinned to the secondary gateway's DNS.
    /// </summary>
    public static class DnsClient
    {
        private static int _queryIdSeed = Environment.TickCount;

        public static DnsQueryResult Query(string domain, string server, string sourceIp, int timeoutMs)
        {
            DnsQueryResult result = new DnsQueryResult();
            result.Server = server;
            DateTime started = DateTime.UtcNow;
            try
            {
                string ascii;
                try { ascii = new IdnMapping().GetAscii(domain); }
                catch { ascii = domain; }
                ascii = ascii.TrimEnd('.');
                if (ascii.Length == 0) { result.Error = "empty name"; return result; }

                int id;
                byte[] query = BuildQuery(ascii, out id);
                IPAddress serverIp;
                if (!IPAddress.TryParse(server, out serverIp)) { result.Error = "bad server"; return result; }

                using (Socket sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    if (!string.IsNullOrEmpty(sourceIp))
                    {
                        IPAddress src;
                        if (IPAddress.TryParse(sourceIp, out src))
                        {
                            try { sock.Bind(new IPEndPoint(src, 0)); } catch { }
                        }
                    }
                    sock.ReceiveTimeout = timeoutMs;
                    EndPoint ep = new IPEndPoint(serverIp, 53);
                    byte[] buffer = new byte[4096];
                    for (int attempt = 0; attempt < 2; attempt++)
                    {
                        try
                        {
                            sock.SendTo(query, ep);
                            int n = sock.Receive(buffer);
                            if (n < 12) continue;
                            ParseResponse(buffer, n, id, result);
                            if (result.Ipv4.Count > 0) break;
                        }
                        catch (SocketException) { }
                    }
                }
            }
            catch (Exception ex)
            {
                result.Error = ex.GetType().Name + ": " + ex.Message;
            }
            result.ElapsedMs = (long)(DateTime.UtcNow - started).TotalMilliseconds;
            if (!result.Success && result.Error == null) result.Error = "no A record";
            return result;
        }

        private static byte[] BuildQuery(string name, out int id)
        {
            // Parallel resolvers share this client; System.Random is not
            // thread-safe. A lock-free counter gives every query a unique ID.
            id = Interlocked.Increment(ref _queryIdSeed) & 0xFFFF;
            List<byte> list = new List<byte>(64);
            list.Add((byte)(id >> 8)); list.Add((byte)(id & 0xFF));
            list.Add(0x01); list.Add(0x00); // RD
            list.Add(0); list.Add(1);       // QDCOUNT
            list.Add(0); list.Add(0);       // ANCOUNT
            list.Add(0); list.Add(0);       // NSCOUNT
            list.Add(0); list.Add(0);       // ARCOUNT
            string[] labels = name.Split('.');
            for (int i = 0; i < labels.Length; i++)
            {
                byte[] label = Encoding.ASCII.GetBytes(labels[i]);
                if (label.Length == 0 || label.Length > 63) continue;
                list.Add((byte)label.Length);
                list.AddRange(label);
            }
            list.Add(0);
            list.Add(0); list.Add(1); // A
            list.Add(0); list.Add(1); // IN
            return list.ToArray();
        }

        private static void ParseResponse(byte[] msg, int length, int expectedId, DnsQueryResult result)
        {
            int id = (msg[0] << 8) | msg[1];
            if (id != expectedId) return;
            int flags = (msg[2] << 8) | msg[3];
            if ((flags & 0x8000) == 0) return; // not a response
            int rcode = flags & 0x0F;
            if (rcode != 0) { result.Error = "rcode " + rcode; return; }
            int qd = (msg[4] << 8) | msg[5];
            int an = (msg[6] << 8) | msg[7];
            int pos = 12;
            for (int i = 0; i < qd; i++)
            {
                SkipName(msg, ref pos);
                pos += 4;
                if (pos > length) return;
            }
            int minTtl = int.MaxValue;
            for (int i = 0; i < an; i++)
            {
                if (pos >= length) break;
                SkipName(msg, ref pos);
                if (pos + 10 > length) break;
                int type = (msg[pos] << 8) | msg[pos + 1];
                int klass = (msg[pos + 2] << 8) | msg[pos + 3];
                int ttl = (msg[pos + 4] << 24) | (msg[pos + 5] << 16) | (msg[pos + 6] << 8) | msg[pos + 7];
                int rdlen = (msg[pos + 8] << 8) | msg[pos + 9];
                pos += 10;
                if (pos + rdlen > length) break;
                if (type == 1 && klass == 1 && rdlen == 4)
                {
                    string ip = msg[pos] + "." + msg[pos + 1] + "." + msg[pos + 2] + "." + msg[pos + 3];
                    if (!result.Ipv4.Contains(ip)) result.Ipv4.Add(ip);
                    if (ttl > 0 && ttl < minTtl) minTtl = ttl;
                }
                pos += rdlen;
            }
            if (minTtl != int.MaxValue) result.Ttl = Math.Max(30, Math.Min(3600, minTtl));
        }

        private static void SkipName(byte[] msg, ref int pos)
        {
            int guard = 0;
            while (pos < msg.Length && guard++ < 128)
            {
                int len = msg[pos];
                if (len == 0) { pos++; return; }
                if ((len & 0xC0) == 0xC0) { pos += 2; return; }
                pos += len + 1;
            }
        }
    }

    /// <summary>
    /// Policy-aware resolver: system DNS, a gateway NIC's DNS, or the configured
    /// custom DNS, optionally pinned to the secondary interface.
    /// </summary>
    public sealed class Resolver
    {
        private sealed class CacheEntry
        {
            public List<string> Ips = new List<string>();
            public string Error;
            public DateTime ExpiresUtc = DateTime.MinValue;
        }

        private readonly Store _store;
        private readonly RouteManager _routes;
        private readonly object _adapterLock = new object();
        private readonly object _cacheLock = new object();
        private readonly Dictionary<string, CacheEntry> _cache =
            new Dictionary<string, CacheEntry>(StringComparer.OrdinalIgnoreCase);
        private List<AdapterInfo> _adapters;
        private DateTime _adaptersAt = DateTime.MinValue;

        public Resolver(Store store, RouteManager routes)
        {
            _store = store;
            _routes = routes;
        }

        public List<AdapterInfo> Adapters
        {
            get
            {
                lock (_adapterLock)
                {
                    if (_adapters == null || (DateTime.UtcNow - _adaptersAt).TotalSeconds > 10)
                    {
                        _adapters = Net.GetAdapters();
                        _adaptersAt = DateTime.UtcNow;
                    }
                    return _adapters;
                }
            }
        }

        public void InvalidateAdapters()
        {
            lock (_adapterLock)
            {
                _adapters = null;
            }
            Net.InvalidateAdapterCache();
        }

        public bool IsDnsInfrastructureIp(string ip)
        {
            return Resolver.IsDnsInfrastructureIp(ip, _store.Config, Adapters);
        }

        /// <summary>
        /// Drops every cached DNS answer. Called on network/config changes and by the
        /// UI's explicit refresh so a changed gateway cannot keep stale A records.
        /// </summary>
        public void ClearCache()
        {
            lock (_cacheLock) { _cache.Clear(); }
        }

        public int CacheCount
        {
            get { lock (_cacheLock) { return _cache.Count; } }
        }

        private static int CacheSeconds(int ttl, int min, int max)
        {
            if (ttl <= 0) ttl = 300;
            if (ttl < min) ttl = min;
            if (ttl > max) ttl = max;
            return ttl;
        }

        private bool TryCache(string key, out List<string> ips, out string error, out int ttl)
        {
            ips = null;
            error = null;
            ttl = 0;
            lock (_cacheLock)
            {
                CacheEntry e;
                if (!_cache.TryGetValue(key, out e)) return false;
                if (e.ExpiresUtc <= DateTime.UtcNow)
                {
                    _cache.Remove(key);
                    return false;
                }
                ips = new List<string>(e.Ips);
                error = e.Error;
                ttl = Math.Max(1, (int)(e.ExpiresUtc - DateTime.UtcNow).TotalSeconds);
                return true;
            }
        }

        private void StoreCache(string key, List<string> ips, string error, int ttl, int min, int max)
        {
            if (ips == null || ips.Count == 0) return;
            CacheEntry e = new CacheEntry();
            e.Ips = new List<string>(ips);
            e.Error = error;
            e.ExpiresUtc = DateTime.UtcNow.AddSeconds(CacheSeconds(ttl, min, max));
            lock (_cacheLock)
            {
                if (_cache.Count > 512) _cache.Clear();
                _cache[key] = e;
            }
        }

        public List<string> ResolveTarget(TargetRecord target, out string error, out int ttl)
        {
            return ResolveTarget(target, false, out error, out ttl);
        }

        /// <summary>
        /// mainFallback=true is used when the secondary gateway is offline: resolve
        /// through the main NIC/system DNS so the target IPs can still be routed via
        /// the main gateway until the secondary side recovers.
        /// </summary>
        private List<string> CacheAndReturn(string key, List<string> ips, string error, int ttl, int min, int max)
        {
            StoreCache(key, ips, error, ttl, min, max);
            return ips;
        }

        public List<string> ResolveTarget(TargetRecord target, bool mainFallback, out string error, out int ttl)
        {
            error = null;
            ttl = 300;
            AppConfig cfg = _store.Config;
            string role = mainFallback ? Rules.GatewayMain : target.Gateway;
            bool useCustom = target.UseCustomDns && !string.IsNullOrEmpty(cfg.CustomDns);
            string cacheKey = "target|" + target.Id + "|" + (target.Value ?? "") + "|" + role + "|"
                + mainFallback + "|" + target.ResolveMode + "|" + useCustom + "|" + cfg.CustomDns;
            List<string> cached;
            if (TryCache(cacheKey, out cached, out error, out ttl)) return cached;

            List<string> servers = new List<string>();
            string sourceIp = null;
            AdapterInfo adapter = FindAdapterForRole(role);
            if (adapter != null && adapter.Ipv4.Length > 0) sourceIp = adapter.Ipv4[0];

            if (useCustom)
            {
                servers.Add(cfg.CustomDns);
            }
            else if (mainFallback)
            {
                AddAdapterServers(servers, FindAdapterForRole(Rules.GatewayMain));
            }
            else if (target.ResolveMode == "Main")
            {
                AddAdapterServers(servers, FindAdapterForRole(Rules.GatewayMain));
            }
            else if (target.ResolveMode == "Secondary")
            {
                AddAdapterServers(servers, FindAdapterForRole(Rules.GatewaySecondary));
            }
            if (mainFallback)
            {
                if (!string.IsNullOrEmpty(cfg.CustomDns) && !servers.Contains(cfg.CustomDns)) servers.Add(cfg.CustomDns);
            }
            else if (useCustom || target.ResolveMode == "Main" || target.ResolveMode == "Secondary")
            {
                string custom = cfg.CustomDns;
                if (!string.IsNullOrEmpty(custom) && !servers.Contains(custom)) servers.Add(custom);
            }

            // 1) Try explicit servers first when a mode was requested.
            if (servers.Count > 0)
            {
                DnsQueryResult r = QueryServers(target.Value, servers, role, sourceIp, 1600);
                if (r.Success)
                {
                    ttl = r.Ttl;
                    List<string> answer = Filter(r.Ipv4, cfg, out error);
                    return CacheAndReturn(cacheKey, answer, error, ttl, 30, 600);
                }
                error = r.Error;
            }

            // 2) System resolver (fast path, uses the OS policy table).
            List<string> system = ResolveSystem(target.Value, 5000, out error);
            if (system.Count > 0)
            {
                ttl = 300;
                List<string> answer = Filter(system, cfg, out error);
                return CacheAndReturn(cacheKey, answer, error, ttl, 30, 600);
            }

            // 3) Last resort: primary DNS / custom DNS explicitly.
            List<string> fallback = new List<string>();
            AddAdapterServers(fallback, FindAdapterForRole(Rules.GatewayMain));
            if (!string.IsNullOrEmpty(cfg.CustomDns) && !fallback.Contains(cfg.CustomDns)) fallback.Add(cfg.CustomDns);
            if (fallback.Count > 0)
            {
                DnsQueryResult r = QueryServers(target.Value, fallback, role, sourceIp, 1600);
                if (r.Success)
                {
                    ttl = r.Ttl;
                    List<string> answer = Filter(r.Ipv4, cfg, out error);
                    return CacheAndReturn(cacheKey, answer, error, ttl, 30, 600);
                }
                error = r.Error;
            }
            if (string.IsNullOrEmpty(error)) error = "dns.failed";
            return new List<string>();
        }

        public List<string> ResolveExclude(string domain, out string error, out int ttl)
        {
            error = null;
            ttl = 300;
            AppConfig cfg = _store.Config;
            string server = string.IsNullOrEmpty(cfg.CustomDns) ? "223.5.5.5" : cfg.CustomDns;
            string cacheKey = "exclude|" + (domain ?? "") + "|" + server;
            List<string> cached;
            if (TryCache(cacheKey, out cached, out error, out ttl)) return cached;
            AdapterInfo main = FindAdapterForRole(Rules.GatewayMain);
            string sourceIp = main != null && main.Ipv4.Length > 0 ? main.Ipv4[0] : null;
            DnsQueryResult r = QueryServers(domain, new List<string> { server }, Rules.GatewayMain, sourceIp, 2000);
            if (r.Success)
            {
                ttl = r.Ttl;
                List<string> answer = Filter(r.Ipv4, cfg, out error);
                return CacheAndReturn(cacheKey, answer, error, ttl, 60, 1800);
            }
            List<string> system = ResolveSystem(domain, 5000, out error);
            if (system.Count > 0)
            {
                ttl = 300;
                List<string> answer = Filter(system, cfg, out error);
                return CacheAndReturn(cacheKey, answer, error, ttl, 60, 1800);
            }
            error = r.Error;
            return new List<string>();
        }

        /// <summary>
        /// Lightweight health probe for an egress role. ICMP is often blocked on
        /// gateways, so a failed ping is followed by a real DNS query through that
        /// NIC's DNS/gateway. Only when both fail is the role considered offline.
        /// </summary>
        public bool ProbeRole(string role, out string error)
        {
            return ProbeRole(role, "www.baidu.com", out error);
        }

        public bool ProbeRole(string role, string probeDomain, out string error)
        {
            error = null;
            AdapterInfo adapter = FindAdapterForRole(role);
            if (adapter == null || !adapter.IsUp) { error = "adapter down"; return false; }
            List<string> servers = new List<string>();
            AddAdapterServers(servers, adapter);
            if (servers.Count == 0) { error = "no dns servers"; return false; }
            string sourceIp = adapter.Ipv4.Length > 0 ? adapter.Ipv4[0] : null;
            string domain = Rules.NormalizeDomain(probeDomain);
            if (string.IsNullOrEmpty(domain)) domain = "www.baidu.com";
            DnsQueryResult r = QueryServers(domain, servers, role, sourceIp, 1200);
            error = r.Error;
            return r.Success;
        }

        public List<string> ResolveSystem(string domain, int timeoutMs, out string error)
        {
            error = null;
            List<string> list = new List<string>();
            try
            {
                IAsyncResult ar = Dns.BeginGetHostAddresses(domain, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(timeoutMs))
                {
                    error = "system dns timeout";
                    try { Dns.EndGetHostAddresses(ar); } catch { }
                    return list;
                }
                IPAddress[] addresses = Dns.EndGetHostAddresses(ar);
                for (int i = 0; i < addresses.Length; i++)
                {
                    if (addresses[i].AddressFamily == AddressFamily.InterNetwork) list.Add(addresses[i].ToString());
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
            return list;
        }

        private DnsQueryResult QueryServers(string domain, List<string> servers, string role, string sourceIp, int timeoutMs)
        {
            DnsQueryResult last = new DnsQueryResult();
            for (int i = 0; i < servers.Count; i++)
            {
                string server = servers[i];
                if (!Rules.IsIpv4(server)) continue;
                // Make sure a query pinned to the secondary egress can actually leave
                // through that gateway (external DNS servers need a host route).
                if (role == Rules.GatewaySecondary) _routes.EnsureDnsRoute(server, role, "DNS " + domain);
                string bindIp = sourceIp;
                AdapterInfo adapter = FindAdapterForRole(role);
                if (adapter != null && adapter.Ipv4.Length > 0) bindIp = adapter.Ipv4[0];
                DnsQueryResult r = DnsClient.Query(domain, server, bindIp, timeoutMs);
                if (r.Success) return r;
                // Do not leave a /32 pointed at a dead secondary DNS server:
                // the next system-wide lookup through it would black-hole DNS.
                if (role == Rules.GatewaySecondary) _routes.RemoveDnsRoute(server, role);
                last = r;
            }
            return last;
        }

        private void AddAdapterServers(List<string> servers, AdapterInfo adapter)
        {
            if (adapter == null) return;
            for (int i = 0; i < adapter.Dns.Length; i++) if (!servers.Contains(adapter.Dns[i])) servers.Add(adapter.Dns[i]);
            for (int i = 0; i < adapter.Gateways.Length; i++) if (!servers.Contains(adapter.Gateways[i])) servers.Add(adapter.Gateways[i]);
        }

        public AdapterInfo FindAdapterForRole(string role)
        {
            AppConfig cfg = _store.Config;
            string nic = cfg.GatewayNic(role);
            string gw = cfg.GatewayIp(role);
            AdapterInfo a = Net.FindAdapter(Adapters, nic);
            if (a == null) a = Net.FindAdapterByGateway(Adapters, gw);
            if (a == null) a = Net.FindAdapterForAddress(Adapters, gw);
            return a;
        }

        public static List<string> Filter(List<string> ips, AppConfig cfg, out string error)
        {
            error = null;
            List<string> result = new List<string>();
            int skipped = 0;
            for (int i = 0; i < ips.Count; i++)
            {
                string ip = ips[i];
                if (Rules.IsUnroutableDnsResult(ip)) { skipped++; continue; }
                if (Rules.IsRootDnsServerIp(ip) || CustomDnsContains(cfg, ip)) { skipped++; continue; }
                if (!result.Contains(ip)) result.Add(ip);
                if (result.Count >= cfg.MaxIpsPerDomain) break;
            }
            if (skipped > 0) error = "filtered " + skipped + " invalid/fake/dns-infrastructure ip";
            return result;
        }

        private static bool CustomDnsContains(AppConfig cfg, string ip)
        {
            if (cfg == null || string.IsNullOrEmpty(cfg.CustomDns) || string.IsNullOrEmpty(ip)) return false;
            string[] parts = cfg.CustomDns.Split(new char[] { ',', ';', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
                if (string.Equals(parts[i].Trim(), ip.Trim(), StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>
        /// True for a DNS server address that must never be used as a policy
        /// destination: configured custom DNS, any adapter DNS, or a root server.
        /// A policy /32 for one of these can black-hole all name resolution when
        /// its selected gateway is down (observed in the 2026-11-24 logs).
        /// </summary>
        public static bool IsDnsInfrastructureIp(string ip, AppConfig cfg, IEnumerable<AdapterInfo> adapters)
        {
            if (string.IsNullOrEmpty(ip)) return false;
            if (Rules.IsRootDnsServerIp(ip)) return true;
            if (CustomDnsContains(cfg, ip)) return true;
            if (adapters == null) return false;
            foreach (AdapterInfo a in adapters)
            {
                if (a == null || a.Dns == null) continue;
                for (int i = 0; i < a.Dns.Length; i++)
                    if (string.Equals(a.Dns[i], ip, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>
        /// Destinations that must never receive a policy route: DNS resolvers,
        /// default gateways, adapter addresses and hosts inside a directly
        /// connected subnet. Routing one of these through the secondary gateway
        /// can make the local machine appear completely offline (DNS, gateway
        /// or on-link peer unreachable), which is far worse than a missing split.
        /// </summary>
        public static bool IsProtectedPolicyDestination(string ip, AppConfig cfg, IEnumerable<AdapterInfo> adapters)
        {
            if (string.IsNullOrEmpty(ip)) return true;
            if (IsDnsInfrastructureIp(ip, cfg, adapters)) return true;
            if (cfg != null && (string.Equals(ip, cfg.MainGateway, StringComparison.OrdinalIgnoreCase)
                || string.Equals(ip, cfg.SecondaryGateway, StringComparison.OrdinalIgnoreCase))) return true;
            if (adapters == null) return false;
            foreach (AdapterInfo a in adapters)
            {
                if (a == null) continue;
                if (a.Ipv4 != null)
                {
                    for (int i = 0; i < a.Ipv4.Length; i++)
                        if (string.Equals(a.Ipv4[i], ip, StringComparison.OrdinalIgnoreCase)) return true;
                }
                if (a.Gateways != null)
                {
                    for (int i = 0; i < a.Gateways.Length; i++)
                        if (string.Equals(a.Gateways[i], ip, StringComparison.OrdinalIgnoreCase)) return true;
                }
                if (InAdapterSubnet(ip, a)) return true;
            }
            return false;
        }

        private static bool InAdapterSubnet(string ip, AdapterInfo a)
        {
            uint addr;
            if (!Rules.TryParseIpv4(ip, out addr)) return false;
            if (a.Ipv4 == null || a.Ipv4.Length == 0) return false;
            for (int i = 0; i < a.Ipv4.Length; i++)
            {
                uint local;
                if (!Rules.TryParseIpv4(a.Ipv4[i], out local)) continue;
                uint mask = 0xFFFFFF00u;
                if (a.Ipv4Masks != null && i < a.Ipv4Masks.Length)
                {
                    uint parsed;
                    if (Rules.TryParseIpv4(a.Ipv4Masks[i], out parsed)) mask = parsed;
                }
                if ((addr & mask) == (local & mask)) return true;
            }
            return false;
        }
    }
}
