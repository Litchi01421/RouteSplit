using System;
using System.Collections.Generic;
using System.IO;
using System.Net.NetworkInformation;
using Microsoft.Win32;

namespace RouteSplit.V4
{
    /// <summary>
    /// Owns every route RouteSplit creates. All entries are mirrored in
    /// owned_routes.json so cleanup, expiry and crash recovery never rely on
    /// guessing. Also manages the two gateway interface metrics.
    /// </summary>
    public sealed class RouteManager
    {
        public const int MainRouteMetric = 5;
        public const int SecondaryRouteMetric = 15;
        public const int ProcessRouteMetric = 15;

        private readonly Store _store;
        private readonly HashSet<string> _dnsRouteChecked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _conflictLog = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private List<AdapterInfo> _adapters;
        private DateTime _adaptersAt = DateTime.MinValue;
        private volatile bool _secondaryAvailable = true;

        public RouteManager(Store store)
        {
            _store = store;
        }

        public bool SecondaryAvailable
        {
            get { return _secondaryAvailable; }
        }

        /// <summary>
        /// Called by the engine when the secondary health state flips. When it
        /// becomes unavailable, DNS-server host routes are removed immediately
        /// instead of waiting for the next reconcile or DNS query, because a
        /// stale /32 to an external resolver can black-hole all name resolution.
        /// </summary>
        public void SetSecondaryAvailable(bool available)
        {
            if (_secondaryAvailable == available) return;
            _secondaryAvailable = available;
            ClearDnsRouteChecks();
            if (!available) RemoveBySource("dns");
        }

        public void ClearDnsRouteChecks()
        {
            lock (_dnsRouteChecked) { _dnsRouteChecked.Clear(); }
        }

        public List<AdapterInfo> Adapters
        {
            get
            {
                if (_adapters == null || (DateTime.UtcNow - _adaptersAt).TotalSeconds > 10)
                {
                    _adapters = Net.GetAdapters();
                    _adaptersAt = DateTime.UtcNow;
                }
                return _adapters;
            }
        }

        public void InvalidateAdapters()
        {
            _adapters = null;
            _dnsRouteChecked.Clear();
            Net.InvalidateAdapterCache();
        }

        public AdapterInfo AdapterForRole(string role)
        {
            AppConfig cfg = _store.Config;
            string nic = cfg.GatewayNic(role);
            string gw = cfg.GatewayIp(role);
            AdapterInfo a = Net.FindAdapter(Adapters, nic);
            if (a == null) a = Net.FindAdapterByGateway(Adapters, gw);
            if (a == null) a = Net.FindAdapterForAddress(Adapters, gw);
            return a;
        }

        public int MetricForRole(string role)
        {
            return string.Equals(role, Rules.GatewayMain, StringComparison.OrdinalIgnoreCase) ? MainRouteMetric : SecondaryRouteMetric;
        }

        /// <summary>
        /// Adds or verifies a /32 (or longer prefix) route. Returns one of:
        /// added, exists, gatewayDown, noGateway, excluded, conflict, error.
        /// </summary>
        public string EnsureRoute(string destinationIp, int prefixLength, string role, string source, string label, bool replace, out string detail)
        {
            detail = null;
            AppConfig cfg = _store.Config;
            string gateway = cfg.GatewayIp(role);
            if (string.IsNullOrEmpty(gateway)) { detail = "gateway not configured"; return "noGateway"; }
            if (prefixLength == 0)
            {
                detail = "default route is never owned by a policy";
                return "excluded";
            }
            if (Net.IsReservedIpPart(destinationIp)) { detail = "reserved destination"; return "excluded"; }
            bool dnsSource = source.StartsWith("dns", StringComparison.OrdinalIgnoreCase);
            if (!dnsSource && Resolver.IsProtectedPolicyDestination(destinationIp, cfg, Adapters))
            {
                detail = "infrastructure/local destination; policy route refused";
                return "excluded";
            }
            if (dnsSource && !_secondaryAvailable)
            {
                detail = "secondary unavailable";
                return "gatewayDown";
            }
            bool policyRoute = source.StartsWith("target", StringComparison.OrdinalIgnoreCase)
                || source.StartsWith("process", StringComparison.OrdinalIgnoreCase);
            if (!_store.ExclusionsPaused && policyRoute && _store.IsExcluded(null, destinationIp))
            {
                detail = "excluded by rule";
                return "excluded";
            }
            if (!_store.ExclusionsPaused
                && string.Equals(role, Rules.GatewaySecondary, StringComparison.OrdinalIgnoreCase)
                && !source.StartsWith("dns", StringComparison.OrdinalIgnoreCase)
                && _store.IsExcluded(null, destinationIp))
            {
                detail = "excluded by rule";
                return "excluded";
            }

            AdapterInfo adapter = AdapterForRole(role);
            if (adapter == null || !adapter.IsUp)
            {
                detail = "adapter down/missing";
                return "gatewayDown";
            }
            int ifIndex = adapter.Index;
            int metric = MetricForRole(role);
            string prefix = destinationIp + "/" + prefixLength;

            List<Ipv4Route> existing = Net.FindRoutes(destinationIp, prefixLength);
            for (int i = 0; i < existing.Count; i++)
            {
                Ipv4Route r = existing[i];
                if (r.NextHop != 0 && string.Equals(Rules.UintToIp(r.NextHop), gateway, StringComparison.Ordinal))
                {
                    if (r.Metric != metric)
                    {
                        string e;
                        Net.AddRoute(destinationIp, prefixLength, gateway, r.IfIndex, metric, out e);
                    }
                    UpsertRecord(destinationIp, prefixLength, gateway, r.IfIndex == 0 ? ifIndex : r.IfIndex, adapter.Name, metric, source, label);
                    return "exists";
                }
            }

            // A conflicting route on one of our gateways can be taken over when the
            // caller is authoritative (fresh apply); live events never flap routes.
            for (int i = 0; i < existing.Count; i++)
            {
                Ipv4Route r = existing[i];
                string hop = Rules.UintToIp(r.NextHop);
                bool ours = IsConfiguredGateway(hop) || IsConfiguredAdapterIndex(r.IfIndex);
                if (!ours)
                {
                    LogConflict(prefix, gateway, "保留外部路由 " + hop + " (if=" + r.IfIndex + ")");
                    detail = "external route via " + hop;
                    return "conflict";
                }
                OwnedRouteRecord owned = _store.FindRoute(prefix, hop, r.IfIndex);
                bool exclusionSource = source.StartsWith("exclude", StringComparison.OrdinalIgnoreCase);
                bool ownedExclusion = owned != null && owned.Source.StartsWith("exclude", StringComparison.OrdinalIgnoreCase);
                if (!replace && !exclusionSource && !ownedExclusion)
                {
                    detail = "owned by " + (owned == null ? hop : owned.Source);
                    return "conflict";
                }
                Net.DeleteRoute(destinationIp, prefixLength, hop, r.IfIndex);
                _store.RemoveRouteRecord(prefix, hop, r.IfIndex);
                Log.Info("Route", "接管冲突路由: " + prefix + " 原网关 " + hop + " -> " + gateway);
            }

            string err;
            string add = Net.AddRoute(destinationIp, prefixLength, gateway, ifIndex, metric, out err);
            if (add == "error" || add == "invalid")
            {
                detail = err;
                Log.Error("Route", "添加路由失败: " + prefix + " -> " + gateway + " (" + err + ")");
                return "error";
            }
            UpsertRecord(destinationIp, prefixLength, gateway, ifIndex, adapter.Name, metric, source, label);
            Log.Info("Route", "路由" + (add == "exists" ? "已存在" : "添加成功") + ": " + prefix + " -> " + gateway + " (" + adapter.Name + ", 跃点 " + metric + ")");
            return add == "exists" ? "exists" : "added";
        }

        private void UpsertRecord(string dest, int prefix, string gateway, int ifIndex, string nic, int metric, string source, string label)
        {
            string prefixText = dest + "/" + prefix;
            OwnedRouteRecord r = _store.FindRoute(prefixText, gateway, ifIndex);
            if (r == null) r = new OwnedRouteRecord();
            r.Prefix = prefixText;
            r.Destination = dest;
            r.PrefixLength = prefix;
            r.Gateway = gateway;
            r.IfIndex = ifIndex;
            r.NicName = nic;
            r.Metric = metric;
            r.Source = source;
            r.Label = label;
            if (string.IsNullOrEmpty(r.AddedAt)) r.AddedAt = FileIO.NowStamp();
            r.LastSeenUtc = DateTime.UtcNow.Ticks;
            _store.AddRouteRecord(r);
        }

        private bool IsConfiguredGateway(string ip)
        {
            AppConfig cfg = _store.Config;
            return string.Equals(ip, cfg.MainGateway, StringComparison.OrdinalIgnoreCase)
                || string.Equals(ip, cfg.SecondaryGateway, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// A route through one of our two configured NICs is ours even if its
        /// gateways are stale (DHCP change / legacy V1.4 route). Authoritative
        /// applies may take it over, matching V1.4's rebuild behavior.
        /// </summary>
        private bool IsConfiguredAdapterIndex(int ifIndex)
        {
            AdapterInfo main = AdapterForRole(Rules.GatewayMain);
            if (main != null && main.Index == ifIndex) return true;
            AdapterInfo sec = AdapterForRole(Rules.GatewaySecondary);
            return sec != null && sec.Index == ifIndex;
        }

        private void LogConflict(string prefix, string wanted, string detail)
        {
            string key = prefix + "|" + wanted;
            string prev;
            if (_conflictLog.TryGetValue(key, out prev)) return;
            _conflictLog[key] = detail;
            Log.Warn("Route", "路由冲突 " + prefix + " 期望 " + wanted + "，" + detail);
        }

        /// <summary>Only adds a host route for external DNS servers used via the secondary NIC.</summary>
        public void EnsureDnsRoute(string server, string role, string label)
        {
            if (!_secondaryAvailable) return;
            if (!string.Equals(role, Rules.GatewaySecondary, StringComparison.OrdinalIgnoreCase)) return;
            if (!Rules.IsIpv4(server)) return;
            AppConfig cfg = _store.Config;
            if (!string.IsNullOrEmpty(cfg.SecondaryGateway) && string.Equals(server, cfg.SecondaryGateway, StringComparison.OrdinalIgnoreCase)) return;
            // Never policy-route a DNS server that Windows already knows about
            // (adapter DNS, global custom DNS) or a root server. Pinning those to
            // the secondary gateway created a black hole whenever the secondary
            // side was down; Windows must keep its normal DNS path.
            if (Resolver.IsDnsInfrastructureIp(server, cfg, Adapters)) return;
            AdapterInfo adapter = AdapterForRole(role);
            if (adapter == null) return;
            if (IsOnLink(adapter, server)) return;
            string key = server;
            lock (_dnsRouteChecked)
            {
                if (_dnsRouteChecked.Contains(key)) return;
                _dnsRouteChecked.Add(key);
            }
            string detail;
            string result = EnsureRoute(server, 32, role, "dns", label, false, out detail);
            if (result != "added" && result != "exists")
            {
                lock (_dnsRouteChecked) { _dnsRouteChecked.Remove(key); }
                Log.Warn("Route", "DNS 服务器 " + server + " 经次网关的路由失败: " + result + " " + detail);
            }
        }

        /// <summary>Removes a DNS-server host route after a failed pinned query.</summary>
        public int RemoveDnsRoute(string server, string role)
        {
            AppConfig cfg = _store.Config;
            string gateway = cfg.GatewayIp(role);
            OwnedRouteRecord[] routes = _store.Routes;
            int n = 0;
            for (int i = 0; i < routes.Length; i++)
            {
                OwnedRouteRecord r = routes[i];
                if (r.Source == null || !r.Source.StartsWith("dns", StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.Equals(r.Destination, server, StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.IsNullOrEmpty(gateway) && !string.Equals(r.Gateway, gateway, StringComparison.OrdinalIgnoreCase)) continue;
                RemoveOwned(r);
                n++;
            }
            if (n > 0)
            {
                ClearDnsRouteChecks();
                Log.Warn("Route", "已撤销 DNS 服务器 " + server + " 的临时路由（查询失败）");
            }
            return n;
        }

        public static bool IsOnLink(AdapterInfo adapter, string ip)
        {
            uint target;
            if (!Rules.TryParseIpv4(ip, out target)) return false;
            for (int i = 0; i < adapter.Ipv4.Length; i++)
            {
                uint local;
                if (!Rules.TryParseIpv4(adapter.Ipv4[i], out local)) continue;
                uint mask = 0xFFFFFF00u;
                if (adapter.Ipv4Masks != null && i < adapter.Ipv4Masks.Length)
                {
                    uint parsedMask;
                    if (Rules.TryParseIpv4(adapter.Ipv4Masks[i], out parsedMask) && parsedMask != 0) mask = parsedMask;
                }
                if ((local & mask) == (target & mask)) return true;
            }
            return false;
        }

        public bool RemoveOwned(OwnedRouteRecord r)
        {
            if (r.PrefixLength == 0)
            {
                Log.Warn("Route", "拒绝删除默认路由记录: " + r.Prefix);
                return false;
            }
            bool ok = Net.DeleteRoute(r.Destination, r.PrefixLength, r.Gateway, r.IfIndex);
            _store.RemoveRouteRecord(r.Prefix, r.Gateway, r.IfIndex);
            if (ok) Log.Info("Route", "删除路由: " + r.Prefix + " -> " + r.Gateway);
            return ok;
        }

        public int RemoveBySource(string sourcePrefix)
        {
            OwnedRouteRecord[] routes = _store.Routes;
            int n = 0;
            for (int i = 0; i < routes.Length; i++)
            {
                string source = routes[i].Source;
                bool match = source != null && (
                    string.Equals(source, sourcePrefix, StringComparison.OrdinalIgnoreCase) ||
                    source.StartsWith(sourcePrefix + ":", StringComparison.OrdinalIgnoreCase) ||
                    source.StartsWith(sourcePrefix + "-", StringComparison.OrdinalIgnoreCase));
                if (match)
                {
                    Net.DeleteRoute(routes[i].Destination, routes[i].PrefixLength, routes[i].Gateway, routes[i].IfIndex);
                    _store.RemoveRouteRecord(routes[i].Prefix, routes[i].Gateway, routes[i].IfIndex);
                    n++;
                }
            }
            if (n > 0)
            {
                if (sourcePrefix.StartsWith("dns", StringComparison.OrdinalIgnoreCase)) ClearDnsRouteChecks();
                Log.Info("Route", "清理 " + sourcePrefix + " 的路由 " + n + " 条");
            }
            return n;
        }

        /// <summary>
        /// Removes routes of a source family while keeping the records whose
        /// numeric suffix is in keepIds. Used to keep last-known-good exclude
        /// routes alive when only part of a DNS batch fails.
        /// </summary>
        public int RemoveBySourceExcept(string sourcePrefix, HashSet<int> keepIds)
        {
            OwnedRouteRecord[] routes = _store.Routes;
            int n = 0;
            for (int i = 0; i < routes.Length; i++)
            {
                OwnedRouteRecord r = routes[i];
                string source = r.Source;
                if (source == null) continue;
                bool match = string.Equals(source, sourcePrefix, StringComparison.OrdinalIgnoreCase)
                    || source.StartsWith(sourcePrefix + ":", StringComparison.OrdinalIgnoreCase);
                if (!match) continue;
                if (r.PrefixLength == 0)
                {
                    Log.Warn("Route", "拒绝删除默认路由记录: " + r.Prefix);
                    continue;
                }
                if (keepIds != null && source.Length > sourcePrefix.Length + 1)
                {
                    int id;
                    string txt = source.Substring(sourcePrefix.Length + 1);
                    if (int.TryParse(txt, out id) && keepIds.Contains(id)) continue;
                }
                Net.DeleteRoute(r.Destination, r.PrefixLength, r.Gateway, r.IfIndex);
                _store.RemoveRouteRecord(r.Prefix, r.Gateway, r.IfIndex);
                n++;
            }
            if (n > 0) Log.Info("Route", "清理 " + sourcePrefix + " 的路由 " + n + " 条（保留上一版）");
            return n;
        }

        /// <summary>Removes routes of one exact source that currently point at another gateway.</summary>
        public int RemoveSourceOnOtherGateway(string source, string gateway)
        {
            // Callers pass a symbolic role ("MainGateway"/"SecondaryGateway");
            // records store the actual gateway IP. Resolve the role first, otherwise
            // every live DNS event deletes and re-adds its own routes.
            string wanted = gateway;
            AppConfig cfg = _store.Config;
            if (string.Equals(gateway, Rules.GatewayMain, StringComparison.OrdinalIgnoreCase))
                wanted = cfg.MainGateway;
            else if (string.Equals(gateway, Rules.GatewaySecondary, StringComparison.OrdinalIgnoreCase))
                wanted = cfg.SecondaryGateway;
            OwnedRouteRecord[] routes = _store.Routes;
            int n = 0;
            for (int i = 0; i < routes.Length; i++)
            {
                OwnedRouteRecord r = routes[i];
                if (!string.Equals(r.Source, source, StringComparison.OrdinalIgnoreCase)) continue;
                if (string.Equals(r.Gateway, wanted, StringComparison.OrdinalIgnoreCase)) continue;
                RemoveOwned(r);
                n++;
            }
            if (n > 0) Log.Info("Route", "切换网关清理 " + source + " 的旧路由 " + n + " 条");
            return n;
        }

        public int RemoveByGateway(string gateway)
        {
            OwnedRouteRecord[] routes = _store.Routes;
            int n = 0;
            for (int i = 0; i < routes.Length; i++)
            {
                if (string.Equals(routes[i].Gateway, gateway, StringComparison.OrdinalIgnoreCase))
                {
                    if (routes[i].PrefixLength == 0)
                    {
                        Log.Warn("Route", "拒绝删除默认路由记录: " + routes[i].Prefix);
                        continue;
                    }
                    Net.DeleteRoute(routes[i].Destination, routes[i].PrefixLength, routes[i].Gateway, routes[i].IfIndex);
                    _store.RemoveRouteRecord(routes[i].Prefix, routes[i].Gateway, routes[i].IfIndex);
                    n++;
                }
            }
            if (n > 0) Log.Warn("Route", "网关 " + gateway + " 不可用，清理其路由 " + n + " 条");
            ClearDnsRouteChecks();
            return n;
        }

        public int RemoveAllOwned()
        {
            OwnedRouteRecord[] routes = _store.Routes;
            int n = 0;
            for (int i = 0; i < routes.Length; i++)
            {
                if (routes[i].PrefixLength == 0)
                {
                    Log.Warn("Route", "拒绝删除默认路由记录: " + routes[i].Prefix);
                    continue;
                }
                if (Net.DeleteRoute(routes[i].Destination, routes[i].PrefixLength, routes[i].Gateway, routes[i].IfIndex)) n++;
            }
            _store.ClearRouteRecords();
            _store.SaveRoutesNowPublic();
            ClearDnsRouteChecks();
            Log.Info("Route", "已清理全部 RouteSplit 路由 " + n + " 条");
            return n;
        }

        /// <summary>
        /// Removes already-persisted routes that point a policy destination at a
        /// DNS server (root/custom/adapter DNS). These can survive an upgrade from
        /// a broken build and keep the machine offline until reboot.
        /// </summary>
        public int RemoveUnsafeDnsInfrastructureRoutes()
        {
            AppConfig cfg = _store.Config;
            OwnedRouteRecord[] routes = _store.Routes;
            int n = 0;
            for (int i = 0; i < routes.Length; i++)
            {
                OwnedRouteRecord r = routes[i];
                // Remove bad policy routes and any persisted DNS-server route for
                // infrastructure resolvers. Old builds stored 223.5.5.5/32 -> secondary
                // and would resurrect it after every restart while the secondary was down.
                if (!Resolver.IsDnsInfrastructureIp(r.Destination, cfg, Adapters)) continue;
                RemoveOwned(r);
                n++;
            }
            if (n > 0) Log.Warn("Route", "清理 DNS 基础设施误路由 " + n + " 条");
            return n;
        }

        /// <summary>Re-adds owned routes that disappeared (external delete, service restart).</summary>
        public int Reconcile()
        {
            OwnedRouteRecord[] routes = _store.Routes;
            if (routes.Length == 0) return 0;
            RemoveUnsafeDnsInfrastructureRoutes();
            routes = _store.Routes;
            if (routes.Length == 0) return 0;
            AppConfig cfg = _store.Config;
            List<Ipv4Route> table = Net.GetRoutes();
            int fixedCount = 0;
            for (int i = 0; i < routes.Length; i++)
            {
                OwnedRouteRecord rec = routes[i];
                if (rec.PrefixLength == 0) continue;
                bool dnsSource = rec.Source != null && rec.Source.StartsWith("dns", StringComparison.OrdinalIgnoreCase);
                if (!_secondaryAvailable && string.Equals(rec.Gateway, cfg.SecondaryGateway, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!_secondaryAvailable && dnsSource) continue;
                bool found = false;
                for (int k = 0; k < table.Count; k++)
                {
                    Ipv4Route r = table[k];
                    if (r.Dest == IpToUint(rec.Destination) && r.Mask == Net.PrefixToMask(rec.PrefixLength))
                    {
                        string hop = Rules.UintToIp(r.NextHop);
                        if (string.Equals(hop, rec.Gateway, StringComparison.OrdinalIgnoreCase))
                        {
                            found = true;
                            if (rec.IfIndex != r.IfIndex)
                            {
                                rec.IfIndex = r.IfIndex;
                                _store.AddRouteRecord(rec);
                            }
                            break;
                        }
                    }
                }
                if (!found)
                {
                    string err;
                    string add = Net.AddRoute(rec.Destination, rec.PrefixLength, rec.Gateway, rec.IfIndex, rec.Metric, out err);
                    if (add == "added" || add == "exists")
                    {
                        fixedCount++;
                        Log.Info("Route", "恢复缺失路由: " + rec.Prefix + " -> " + rec.Gateway);
                    }
                    else
                    {
                        Log.Warn("Route", "恢复路由失败: " + rec.Prefix + " (" + err + ")");
                    }
                }
            }
            if (fixedCount > 0) _store.SaveRoutesNowPublic();
            return fixedCount;
        }

        public static uint IpToUint(string ip)
        {
            uint v;
            Rules.TryParseIpv4(ip, out v);
            return v;
        }

        /// <summary>Drops idle routes after TTL, then enforces the configured cap.</summary>
        public int ExpireIdle(int ttlSeconds, HashSet<string> activeIps, int maxRoutes)
        {
            return ExpireIdle(ttlSeconds, ttlSeconds * 12, activeIps, maxRoutes);
        }

        /// <summary>TTL for live-observed routes is explicit; static exclusions keep the legacy 12x window.</summary>
        public int ExpireIdle(int ttlSeconds, int liveTtlSeconds, HashSet<string> activeIps, int maxRoutes)
        {
            OwnedRouteRecord[] routes = _store.Routes;
            DateTime now = DateTime.UtcNow;
            int removed = 0;
            List<OwnedRouteRecord> idle = new List<OwnedRouteRecord>();
            for (int i = 0; i < routes.Length; i++)
            {
                OwnedRouteRecord r = routes[i];
                long last = r.LastSeenUtc == 0 ? 0 : r.LastSeenUtc;
                double age = last == 0 ? double.MaxValue : (now - new DateTime(last, DateTimeKind.Utc)).TotalSeconds;
                int effectiveTtl = r.Source != null && r.Source.StartsWith("dns", StringComparison.OrdinalIgnoreCase) ? ttlSeconds * 6 : ttlSeconds;
                if (r.Source != null && (r.Source.StartsWith("exclude", StringComparison.OrdinalIgnoreCase))) effectiveTtl = ttlSeconds * 12;
                if (r.Source != null && (r.Source.StartsWith("exclude-live", StringComparison.OrdinalIgnoreCase)
                    || r.Source.StartsWith("target-live:", StringComparison.OrdinalIgnoreCase)))
                    effectiveTtl = liveTtlSeconds;
                if (age > effectiveTtl && !activeIps.Contains(r.Destination)) idle.Add(r);
            }
            idle.Sort(delegate(OwnedRouteRecord a, OwnedRouteRecord b) { return a.LastSeenUtc.CompareTo(b.LastSeenUtc); });
            for (int i = 0; i < idle.Count; i++)
            {
                RemoveOwned(idle[i]);
                removed++;
            }
            OwnedRouteRecord[] remaining = _store.Routes;
            if (maxRoutes > 0 && remaining.Length > maxRoutes)
            {
                List<OwnedRouteRecord> sorted = new List<OwnedRouteRecord>(remaining);
                sorted.Sort(delegate(OwnedRouteRecord a, OwnedRouteRecord b) { return a.LastSeenUtc.CompareTo(b.LastSeenUtc); });
                int over = remaining.Length - maxRoutes;
                for (int i = 0; i < sorted.Count && over > 0; i++)
                {
                    if (activeIps.Contains(sorted[i].Destination)) continue;
                    RemoveOwned(sorted[i]);
                    over--;
                    removed++;
                }
                if (over > 0) Log.Warn("Route", "路由数超过上限 " + maxRoutes + "，仍有 " + over + " 条活跃路由未清理");
            }
            if (removed > 0) Log.Info("Route", "TTL/上限回收路由 " + removed + " 条");
            return removed;
        }

        public HashSet<string> ActiveTcpIps()
        {
            HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<TcpConnection> conns = Net.GetTcpConnections();
            for (int i = 0; i < conns.Count; i++)
            {
                TcpConnection c = conns[i];
                if (c.State != Net.MIB_TCP_STATE_ESTAB) continue;
                if (string.IsNullOrEmpty(c.RemoteAddress) || c.RemoteAddress == "0.0.0.0") continue;
                set.Add(c.RemoteAddress);
            }
            return set;
        }

        public int ResetConnections(HashSet<string> ips, HashSet<int> pids)
        {
            if (pids == null || pids.Count == 0) return 0;
            int n = 0;
            List<TcpConnection> conns = Net.GetTcpConnections();
            for (int i = 0; i < conns.Count; i++)
            {
                TcpConnection c = conns[i];
                if (c.State != Net.MIB_TCP_STATE_ESTAB) continue;
                if (!pids.Contains(c.Pid)) continue;
                if (!ips.Contains(c.RemoteAddress)) continue;
                if (Net.ResetTcpConnection(c)) n++;
            }
            return n;
        }

        // ---------------- interface metrics ----------------
        public sealed class MetricOriginal
        {
            public string NicName;
            public int IfIndex;
            public int OriginalMetric;
            public bool WasAutomatic;
            public string AppliedAt;
        }

        public bool ApplyInterfaceMetrics(out string summary)
        {
            summary = "";
            AppConfig cfg = _store.Config;
            if (!cfg.ManageInterfaceMetric) { summary = "disabled"; return false; }
            AdapterInfo main = AdapterForRole(Rules.GatewayMain);
            AdapterInfo sec = AdapterForRole(Rules.GatewaySecondary);
            if (main == null && sec == null) { summary = "no adapters"; return false; }
            if (main != null && sec != null && main.Index == sec.Index) { summary = "same adapter"; return false; }

            List<MetricOriginal> originals = LoadMetricOriginals();
            bool changed = false;
            if (main != null)
            {
                EnsureOriginal(originals, main);
                if (SetOneMetric(main, cfg.MainGatewayMetric)) changed = true;
            }
            if (sec != null)
            {
                EnsureOriginal(originals, sec);
                if (SetOneMetric(sec, cfg.SecondaryGatewayMetric)) changed = true;
            }
            SaveMetricOriginals(originals);
            summary = (main == null ? "" : main.Name + "=" + cfg.MainGatewayMetric + " ")
                + (sec == null ? "" : sec.Name + "=" + cfg.SecondaryGatewayMetric);
            if (changed) Log.Info("Gateway", "接口跃点已应用: " + summary);
            return changed;
        }

        private bool SetOneMetric(AdapterInfo a, int metric)
        {
            Dictionary<int, Net.InterfaceMetric> current = Net.GetInterfaceMetrics();
            Net.InterfaceMetric im;
            if (current.TryGetValue(a.Index, out im) && im.Metric == metric) return false;
            string output;
            bool ok = Net.SetInterfaceMetric(a.Index, metric, out output);
            if (!ok) Log.Warn("Gateway", "设置接口 " + a.Name + " 跃点失败: " + output);
            return ok;
        }

        private void EnsureOriginal(List<MetricOriginal> originals, AdapterInfo a)
        {
            for (int i = 0; i < originals.Count; i++)
            {
                if (originals[i].IfIndex == a.Index) return;
            }
            MetricOriginal o = new MetricOriginal();
            o.NicName = a.Name;
            o.IfIndex = a.Index;
            o.AppliedAt = FileIO.NowStamp();
            Dictionary<int, Net.InterfaceMetric> current = Net.GetInterfaceMetrics();
            Net.InterfaceMetric im;
            o.OriginalMetric = current.TryGetValue(a.Index, out im) ? im.Metric : 0;
            o.WasAutomatic = ReadWasAutomatic(a.Id);
            originals.Add(o);
        }

        private static bool ReadWasAutomatic(string interfaceId)
        {
            try
            {
                if (string.IsNullOrEmpty(interfaceId)) return true;
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\" + interfaceId))
                {
                    if (k == null) return true;
                    object v = k.GetValue("InterfaceMetric");
                    if (v == null) return true;
                    int n = Convert.ToInt32(v);
                    return n <= 0;
                }
            }
            catch { return true; }
        }

        private List<MetricOriginal> LoadMetricOriginals()
        {
            List<MetricOriginal> list = new List<MetricOriginal>();
            string text = FileIO.ReadTextOrNull(AppPaths.MetricsFile);
            if (text == null) return list;
            try
            {
                Dictionary<string, object> root = Json.AsDict(Json.Parse(text));
                List<object> arr = Json.List(root, "items");
                for (int i = 0; i < arr.Count; i++)
                {
                    Dictionary<string, object> d = Json.AsDict(arr[i]);
                    if (d == null) continue;
                    MetricOriginal m = new MetricOriginal();
                    m.NicName = Json.Str(d, "nicName", "");
                    m.IfIndex = Json.Int(d, "ifIndex", 0);
                    m.OriginalMetric = Json.Int(d, "originalMetric", 0);
                    m.WasAutomatic = Json.Bool(d, "wasAutomatic", true);
                    m.AppliedAt = Json.Str(d, "appliedAt", "");
                    list.Add(m);
                }
            }
            catch { }
            return list;
        }

        private void SaveMetricOriginals(List<MetricOriginal> list)
        {
            List<object> arr = new List<object>();
            for (int i = 0; i < list.Count; i++)
            {
                arr.Add(J.Obj(
                    "nicName", list[i].NicName,
                    "ifIndex", list[i].IfIndex,
                    "originalMetric", list[i].OriginalMetric,
                    "wasAutomatic", list[i].WasAutomatic,
                    "appliedAt", list[i].AppliedAt));
            }
            try
            {
                FileIO.WriteAtomic(AppPaths.MetricsFile, Json.Pretty(J.Obj("version", "4.0", "items", arr)));
            }
            catch { }
        }

        public bool RestoreInterfaceMetrics(out string summary)
        {
            summary = "";
            List<MetricOriginal> originals = LoadMetricOriginals();
            if (originals.Count == 0) { summary = "nothing to restore"; return false; }
            for (int i = 0; i < originals.Count; i++)
            {
                MetricOriginal o = originals[i];
                string output;
                if (o.WasAutomatic) Net.SetInterfaceMetricAutomatic(o.IfIndex, out output);
                else Net.SetInterfaceMetric(o.IfIndex, o.OriginalMetric, out output);
                summary += o.NicName + "=" + (o.WasAutomatic ? "automatic" : o.OriginalMetric.ToString()) + " ";
            }
            try { File.Delete(AppPaths.MetricsFile); } catch { }
            Log.Info("Gateway", "接口跃点已还原: " + summary.Trim());
            return true;
        }

        // ---------------- diagnostics ----------------
        public List<Dictionary<string, object>> DefaultRouteReport()
        {
            List<Dictionary<string, object>> list = new List<Dictionary<string, object>>();
            List<Ipv4Route> defaults = Net.GetDefaultRoutes();
            for (int i = 0; i < defaults.Count; i++)
            {
                Ipv4Route r = defaults[i];
                AdapterInfo a = FindAdapterByIndex(r.IfIndex);
                list.Add(J.Obj(
                    "gateway", Rules.UintToIp(r.NextHop),
                    "ifIndex", r.IfIndex,
                    "nicName", a == null ? "" : a.Name,
                    "metric", r.Metric,
                    "protocol", r.Proto));
            }
            return list;
        }

        public AdapterInfo FindAdapterByIndex(int ifIndex)
        {
            List<AdapterInfo> adapters = Adapters;
            for (int i = 0; i < adapters.Count; i++) if (adapters[i].Index == ifIndex) return adapters[i];
            return null;
        }

    }
}
