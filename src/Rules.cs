using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Text;

namespace RouteSplit.V4
{
    /// <summary>
    /// Pure rule primitives: domain normalization, wildcard matching, CIDR math
    /// and gateway keys. Everything here is unit-tested by SelfTest and must stay
    /// free of side effects.
    /// </summary>
    public static class Rules
    {
        public const string GatewayMain = "MainGateway";
        public const string GatewaySecondary = "SecondaryGateway";

        public static string NormalizeDomain(string input)
        {
            if (input == null) return "";
            string s = input.Trim().Trim('\uFEFF', '\u200B');
            int scheme = s.IndexOf("://", StringComparison.Ordinal);
            if (scheme >= 0) s = s.Substring(scheme + 3);
            // strip user info
            int at = s.IndexOf('@');
            if (at > 0) s = s.Substring(at + 1);
            // strip path / query / fragment
            int cut = s.IndexOfAny(new char[] { '/', '?', '#' });
            if (cut >= 0) s = s.Substring(0, cut);
            // strip a single :port suffix (does not touch IPv6)
            int colon = s.LastIndexOf(':');
            if (colon > 0 && s.IndexOf(':') == colon)
            {
                string port = s.Substring(colon + 1);
                if (port.Length > 0 && IsAllDigits(port) && s.IndexOf(']') < 0) s = s.Substring(0, colon);
            }
            s = s.Trim().TrimEnd('.').ToLowerInvariant();
            if (s.StartsWith("*.", StringComparison.Ordinal))
            {
                s = "*." + s.Substring(2).TrimStart('.');
            }
            return s;
        }

        public static bool IsAllDigits(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            for (int i = 0; i < s.Length; i++) if (s[i] < '0' || s[i] > '9') return false;
            return true;
        }

        public static bool IsIpv4(string s)
        {
            uint ip;
            return TryParseIpv4(s, out ip);
        }

        public static bool TryParseIpv4(string s, out uint value)
        {
            value = 0;
            if (string.IsNullOrEmpty(s)) return false;
            string[] parts = s.Trim().Split('.');
            if (parts.Length != 4) return false;
            uint v = 0;
            for (int i = 0; i < 4; i++)
            {
                string p = parts[i];
                if (p.Length == 0 || p.Length > 3) return false;
                int n = 0;
                for (int k = 0; k < p.Length; k++)
                {
                    if (p[k] < '0' || p[k] > '9') return false;
                    n = n * 10 + (p[k] - '0');
                }
                if (n > 255) return false;
                v = (v << 8) | (uint)n;
            }
            value = v;
            return true;
        }

        public static string UintToIp(uint v)
        {
            return ((v >> 24) & 0xFF) + "." + ((v >> 16) & 0xFF) + "." + ((v >> 8) & 0xFF) + "." + (v & 0xFF);
        }

        public static bool IsCidr(string s)
        {
            uint net;
            int prefix;
            return TryParseCidr(s, out net, out prefix);
        }

        public static bool TryParseCidr(string s, out uint network, out int prefixLength)
        {
            network = 0;
            prefixLength = 32;
            if (string.IsNullOrEmpty(s)) return false;
            string text = s.Trim();
            int slash = text.IndexOf('/');
            string ipPart = text;
            if (slash > 0)
            {
                ipPart = text.Substring(0, slash);
                if (!int.TryParse(text.Substring(slash + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out prefixLength)) return false;
                if (prefixLength < 0 || prefixLength > 32) return false;
            }
            uint ip;
            if (!TryParseIpv4(ipPart, out ip)) return false;
            network = prefixLength == 0 ? 0 : ip & (0xFFFFFFFFu << (32 - prefixLength));
            return true;
        }

        public static bool IpInCidr(string ip, string cidr)
        {
            uint addr, net;
            int prefix;
            if (!TryParseIpv4(ip, out addr)) return false;
            if (!TryParseCidr(cidr, out net, out prefix)) return false;
            return IpInCidr(addr, net, prefix);
        }

        public static bool IpInCidr(uint addr, uint net, int prefix)
        {
            if (prefix <= 0) return true;
            if (prefix >= 32) return addr == net;
            uint mask = 0xFFFFFFFFu << (32 - prefix);
            return (addr & mask) == net;
        }

        public static bool IsReservedDestination(string ip)
        {
            uint v;
            if (!TryParseIpv4(ip, out v)) return true;
            int first = (int)((v >> 24) & 0xFF);
            return first == 0 || first == 127 || first >= 224;
        }

        /// <summary>
        /// Addresses that must never get a policy route from a DNS answer:
        /// unspecified/loopback/multicast, link-local, and the TAP fake-ip range.
        /// </summary>
        public static bool IsUnroutableDnsResult(string ip)
        {
            uint v;
            if (!TryParseIpv4(ip, out v)) return true;
            int a = (int)((v >> 24) & 0xFF);
            int b = (int)((v >> 16) & 0xFF);
            if (a == 0 || a == 127 || a >= 224) return true;
            if (a == 169 && b == 254) return true;
            if (a == 198 && (b == 18 || b == 19)) return true;
            return false;
        }

        private static readonly string[] RootDnsServerV4 = new string[]
        {
            "198.41.0.4",     // a.root-servers.net
            "170.247.170.2",  // b.root-servers.net
            "192.33.4.12",    // c.root-servers.net
            "199.7.91.13",    // d.root-servers.net
            "192.203.230.10", // e.root-servers.net
            "192.5.5.241",    // f.root-servers.net
            "192.112.36.4",   // g.root-servers.net
            "198.97.190.53",  // h.root-servers.net
            "192.36.148.17",  // i.root-servers.net
            "192.58.128.30",  // j.root-servers.net
            "193.0.14.129",   // k.root-servers.net
            "199.7.83.42",    // l.root-servers.net
            "202.12.27.33"    // m.root-servers.net
        };

        /// <summary>
        /// Root DNS servers must never receive a policy /32 from a domain answer:
        /// doing so can black-hole DNS (and therefore the whole machine) when the
        /// selected gateway is down. Observed 2026-11-24 wildcard contamination.
        /// </summary>
        public static bool IsRootDnsServerIp(string ip)
        {
            if (string.IsNullOrEmpty(ip)) return false;
            string s = ip.Trim();
            for (int i = 0; i < RootDnsServerV4.Length; i++)
                if (string.Equals(s, RootDnsServerV4[i], StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>Glob match with '*' and '?', case-insensitive.</summary>
        public static bool WildcardMatch(string input, string pattern)
        {
            if (input == null || pattern == null) return false;
            return Glob(input.ToLowerInvariant(), pattern.ToLowerInvariant(), 0, 0);
        }

        private static bool Glob(string s, string p, int si, int pi)
        {
            int star = -1;
            int mark = -1;
            while (si < s.Length)
            {
                if (pi < p.Length && (p[pi] == '?' || p[pi] == s[si]))
                {
                    si++; pi++;
                    continue;
                }
                if (pi < p.Length && p[pi] == '*')
                {
                    star = pi++;
                    mark = si;
                    continue;
                }
                if (star >= 0)
                {
                    pi = star + 1;
                    si = ++mark;
                    continue;
                }
                return false;
            }
            while (pi < p.Length && p[pi] == '*') pi++;
            return pi == p.Length;
        }

        /// <summary>
        /// Exclusion semantics (matches V1.4 Test-ExcludeDomainMatch): "*.foo.com"
        /// matches foo.com itself and every subdomain; anything else is exact.
        /// </summary>
        public static bool DomainMatch(string domain, string pattern)
        {
            string d = NormalizeDomain(domain);
            string p = NormalizeDomain(pattern);
            if (d.Length == 0 || p.Length == 0) return false;
            if (p.StartsWith("*.", StringComparison.Ordinal))
            {
                string basePattern = p.Substring(2);
                if (basePattern.Length == 0) return false;
                string[] suffixes = Suffixes(d);
                for (int i = 0; i < suffixes.Length; i++)
                {
                    if (WildcardMatch(suffixes[i], basePattern)) return true;
                }
                return false;
            }
            if (p.IndexOf('*') >= 0 || p.IndexOf('?') >= 0)
            {
                return WildcardMatch(d, p);
            }
            return string.Equals(d, p, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// V1.4 parity: an exact domain target matches only that host unless the
        /// user explicitly enables "include subdomains"; a "*.foo.com" pattern
        /// still covers foo.com and its subdomains.
        /// </summary>
        public static bool DomainTargetMatch(string domain, string pattern)
        {
            return DomainTargetMatch(domain, pattern, false);
        }

        public static bool DomainTargetMatch(string domain, string pattern, bool includeSubdomains)
        {
            string d = NormalizeDomain(domain);
            string p = NormalizeDomain(pattern);
            if (d.Length == 0 || p.Length == 0) return false;
            if (p.IndexOf('*') >= 0 || p.IndexOf('?') >= 0)
                return DomainMatch(domain, pattern);
            if (string.Equals(d, p, StringComparison.OrdinalIgnoreCase)) return true;
            return includeSubdomains && d.EndsWith("." + p, StringComparison.OrdinalIgnoreCase);
        }

        private static string[] Suffixes(string domain)
        {
            List<string> list = new List<string>();
            list.Add(domain);
            int idx = domain.IndexOf('.');
            while (idx >= 0 && idx + 1 < domain.Length)
            {
                list.Add(domain.Substring(idx + 1));
                idx = domain.IndexOf('.', idx + 1);
            }
            return list.ToArray();
        }

        public static int Specificity(string pattern)
        {
            if (pattern == null) return 0;
            int stars = 0;
            for (int i = 0; i < pattern.Length; i++) if (pattern[i] == '*') stars++;
            return Math.Max(0, pattern.Length - stars * 4);
        }

        public static bool ValidateDomainPattern(string pattern)
        {
            string p = NormalizeDomain(pattern);
            if (p.Length == 0 || p.Length > 255) return false;
            if (p.StartsWith("*", StringComparison.Ordinal) && !p.StartsWith("*.", StringComparison.Ordinal)) return false;
            bool hasLabel = false;
            int labelLen = 0;
            for (int i = 0; i < p.Length; i++)
            {
                char c = p[i];
                if (c == '.')
                {
                    if (labelLen == 0) return false;
                    labelLen = 0;
                    hasLabel = true;
                    continue;
                }
                if (c == '*')
                {
                    labelLen++;
                    continue;
                }
                bool ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_';
                if (!ok) return false;
                labelLen++;
                if (labelLen > 63) return false;
            }
            return hasLabel && labelLen > 0;
        }

        /// <summary>Classify a raw rule value: domain | ip | process.</summary>
        public static string Classify(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "invalid";
            string s = raw.Trim();
            if (s.Length == 0) return "invalid";
            if (s.IndexOf('\\') >= 0) return "process";
            if (s.Length > 2 && s[1] == ':' && char.IsLetter(s[0])) return "process";
            if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && s.IndexOf('.') >= 0 && !s.Contains(".exe.")) return "process";
            if (IsCidr(s)) return "ip";
            string norm = NormalizeDomain(s);
            if (norm.Length == 0) return "invalid";
            if (ValidateDomainPattern(norm)) return "domain";
            return "invalid";
        }

        public static string NormalizeGateway(string value, string fallback)
        {
            if (string.IsNullOrEmpty(value)) return fallback;
            string v = value.Trim().ToLowerInvariant();
            if (v == "main" || v == "primary" || v == "maingateway" || v == "主" || v == "主网关" || v == "1") return GatewayMain;
            if (v == "secondary" || v == "backup" || v == "secondarygateway" || v == "次" || v == "次网关" || v == "2") return GatewaySecondary;
            return fallback;
        }

        public static string GatewayLabel(string gateway)
        {
            return string.Equals(gateway, GatewayMain, StringComparison.OrdinalIgnoreCase) ? "主网关" : "次网关";
        }

        public static int CompareDomainSpecificity(string a, string b)
        {
            return Specificity(b).CompareTo(Specificity(a));
        }

        public static string NormalizeResolveMode(string value, string fallback)
        {
            if (string.IsNullOrEmpty(value)) return fallback;
            string v = value.Trim().ToLowerInvariant();
            if (v == "auto" || v == "system" || v == "自动" || v == "系统") return "Auto";
            if (v == "main" || v == "maingateway" || v == "主") return "Main";
            if (v == "secondary" || v == "secondarygateway" || v == "次") return "Secondary";
            return fallback;
        }
    }
}
