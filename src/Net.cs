using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace RouteSplit.V4
{
    public sealed class AdapterInfo
    {
        public int Index;
        public string Name;
        public string Description;
        public string Id;
        public string Status;
        public string[] Ipv4 = new string[0];
        public string[] Ipv4Masks = new string[0];
        public string[] Gateways = new string[0];
        public string[] Dns = new string[0];
        public long Speed;
        public bool IsUp;

        public Dictionary<string, object> ToJson()
        {
            return J.Obj(
                "index", Index,
                "name", Name,
                "description", Description,
                "id", Id,
                "status", Status,
                "ipv4", new List<object>(Ipv4),
                "ipv4Masks", new List<object>(Ipv4Masks),
                "gateways", new List<object>(Gateways),
                "dns", new List<object>(Dns),
                "speed", Speed,
                "isUp", IsUp);
        }
    }

    public sealed class Ipv4Route
    {
        public uint Dest;
        public uint Mask;
        public uint NextHop;
        public int IfIndex;
        public int Metric;
        public int PrefixLength;
        public int Proto;
        public int Type;
        public int Age;

        public string Prefix
        {
            get
            {
                int p = PrefixLength;
                return Rules.UintToIp(Dest) + "/" + p;
            }
        }

        public string NextHopText { get { return NextHop == 0 ? "on-link" : Rules.UintToIp(NextHop); } }
    }

    public sealed class TcpConnection
    {
        public int Pid;
        public string LocalAddress;
        public int LocalPort;
        public string RemoteAddress;
        public int RemotePort;
        public int State;
        public uint LocalAddrRaw;
        public uint RemoteAddrRaw;
        public uint LocalPortRaw;
        public uint RemotePortRaw;
    }

    public sealed class ProcessDetail
    {
        public int Pid;
        public string Name;
        public string Path;
        public string Title;
        public int SessionId;
        public long WorkingSet;
        public string Company;
        public string Description;

        public Dictionary<string, object> ToJson()
        {
            return J.Obj(
                "pid", Pid,
                "name", Name,
                "path", Path,
                "title", Title,
                "sessionId", SessionId,
                "workingSet", WorkingSet,
                "company", Company,
                "description", Description);
        }
    }

    /// <summary>
    /// All Windows interop in one place: legacy IPv4 route table, TCP owner table,
    /// process image paths and interface metric changes. Managed types are layered
    /// on top so the rest of the app never touches raw handles.
    /// </summary>
    public static class Net
    {
        // Adapter enumeration is surprisingly expensive on machines with VPN,
        // WSL, Docker or disconnected virtual NICs. The dashboard polls state
        // frequently, so keep a short-lived snapshot instead of querying WMI/IP
        // properties two or three times per request.
        private static readonly object _adapterCacheLock = new object();
        private static List<AdapterInfo> _adapterCache;
        private static DateTime _adapterCacheAt = DateTime.MinValue;
        private const int AdapterCacheMs = 2000;

        // ---------------- constants ----------------
        public const uint ERROR_SUCCESS = 0;
        public const uint ERROR_FILE_NOT_FOUND = 2;
        public const uint ERROR_INSUFFICIENT_BUFFER = 122;
        public const uint ERROR_OBJECT_ALREADY_EXISTS = 5010;
        public const uint MIB_IPPROTO_NETMGMT = 3;
        public const uint MIB_IPROUTE_TYPE_INDIRECT = 4;
        public const int MIB_TCP_STATE_ESTAB = 5;
        public const int MIB_TCP_STATE_DELETE_TCB = 12;

        // ---------------- structures ----------------
        [StructLayout(LayoutKind.Sequential)]
        public struct MIB_IPFORWARDROW
        {
            public uint dwForwardDest;
            public uint dwForwardMask;
            public uint dwForwardPolicy;
            public uint dwForwardNextHop;
            public uint dwForwardIfIndex;
            public uint dwForwardType;
            public uint dwForwardProto;
            public uint dwForwardAge;
            public uint dwForwardNextHopAS;
            public uint dwForwardMetric1;
            public uint dwForwardMetric2;
            public uint dwForwardMetric3;
            public uint dwForwardMetric4;
            public uint dwForwardMetric5;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MIB_TCPROW_OWNER_PID
        {
            public uint dwState;
            public uint dwLocalAddr;
            public uint dwLocalPort;
            public uint dwRemoteAddr;
            public uint dwRemotePort;
            public uint dwOwningPid;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MIB_TCPROW
        {
            public uint dwState;
            public uint dwLocalAddr;
            public uint dwLocalPort;
            public uint dwRemoteAddr;
            public uint dwRemotePort;
        }

        // ---------------- imports ----------------
        [DllImport("iphlpapi.dll", SetLastError = true)]
        private static extern uint GetIpForwardTable(IntPtr pIpForwardTable, ref int pdwSize, [MarshalAs(UnmanagedType.Bool)] bool bOrder);

        [DllImport("iphlpapi.dll", SetLastError = true)]
        private static extern uint CreateIpForwardEntry(ref MIB_IPFORWARDROW pRoute);

        [DllImport("iphlpapi.dll", SetLastError = true)]
        private static extern uint SetIpForwardEntry(ref MIB_IPFORWARDROW pRoute);

        [DllImport("iphlpapi.dll", SetLastError = true)]
        private static extern uint DeleteIpForwardEntry(ref MIB_IPFORWARDROW pRoute);

        [DllImport("iphlpapi.dll", SetLastError = true)]
        private static extern uint GetExtendedTcpTable(IntPtr pTcpTable, ref int pdwSize, [MarshalAs(UnmanagedType.Bool)] bool bOrder,
            int ulAf, int tableClass, uint reserved);

        [DllImport("iphlpapi.dll", SetLastError = true)]
        private static extern uint SetTcpEntry(ref MIB_TCPROW pTcprow);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int pid);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint flags, StringBuilder exeName, ref int size);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr h);

        [DllImport("dnsapi.dll", SetLastError = true)]
        private static extern bool DnsFlushResolverCache();

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowTextLengthW(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder text, int maxCount);

        [StructLayout(LayoutKind.Sequential)]
        private struct LUID
        {
            public uint Low;
            public int High;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TOKEN_PRIVILEGES
        {
            public uint Count;
            public LUID Luid;
            public uint Attributes;
        }

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool LookupPrivilegeValue(string system, string name, out LUID luid);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TOKEN_PRIVILEGES state,
            uint len, IntPtr previous, IntPtr returnLen);

        /// <summary>Enables token privileges (ETW needs SeSystemProfilePrivilege even for SYSTEM).</summary>
        public static string EnablePrivileges(params string[] names)
        {
            StringBuilder sb = new StringBuilder();
            IntPtr token;
            if (!OpenProcessToken(Process.GetCurrentProcess().Handle, 0x0020 | 0x0008, out token))
            {
                return "OpenProcessToken failed: " + Marshal.GetLastWin32Error();
            }
            try
            {
                for (int i = 0; i < names.Length; i++)
                {
                    LUID luid;
                    if (!LookupPrivilegeValue(null, names[i], out luid)) { sb.Append(names[i] + "=lookup-fail;"); continue; }
                    TOKEN_PRIVILEGES tp = new TOKEN_PRIVILEGES();
                    tp.Count = 1;
                    tp.Luid = luid;
                    tp.Attributes = 0x2;
                    if (AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero)) sb.Append(names[i] + "=ok;");
                    else sb.Append(names[i] + "=err" + Marshal.GetLastWin32Error() + ";");
                }
            }
            finally
            {
                CloseHandle(token);
            }
            return sb.ToString();
        }

        // ---------------- adapters ----------------
        public static void InvalidateAdapterCache()
        {
            lock (_adapterCacheLock) { _adapterCache = null; _adapterCacheAt = DateTime.MinValue; }
        }

        /// <summary>
        /// Non-critical callers (dashboard state) should never wait many seconds
        /// for a dead VPN/virtual adapter to answer. Start enumeration in the
        /// background, wait only a short moment, and fall back to an empty list;
        /// the completed enumeration populates the normal cache for next poll.
        /// </summary>
        public static List<AdapterInfo> GetAdaptersForState(int timeoutMs)
        {
            lock (_adapterCacheLock)
            {
                if (_adapterCache != null && (DateTime.UtcNow - _adapterCacheAt).TotalMilliseconds < AdapterCacheMs)
                    return new List<AdapterInfo>(_adapterCache);
            }
            if (timeoutMs < 100) timeoutMs = 100;
            Thread t = new Thread(delegate()
            {
                try { GetAdapters(); } catch { }
            });
            t.IsBackground = true;
            t.Start();
            t.Join(timeoutMs);
            lock (_adapterCacheLock)
            {
                if (_adapterCache != null) return new List<AdapterInfo>(_adapterCache);
            }
            return new List<AdapterInfo>();
        }

        public static List<AdapterInfo> GetAdapters()
        {
            lock (_adapterCacheLock)
            {
                if (_adapterCache != null && (DateTime.UtcNow - _adapterCacheAt).TotalMilliseconds < AdapterCacheMs)
                    return new List<AdapterInfo>(_adapterCache);
            }
            List<AdapterInfo> list = new List<AdapterInfo>();
            NetworkInterface[] nics = NetworkInterface.GetAllNetworkInterfaces();
            for (int i = 0; i < nics.Length; i++)
            {
                NetworkInterface ni = nics[i];
                AdapterInfo a = new AdapterInfo();
                a.Name = ni.Name;
                a.Description = ni.Description;
                a.Id = ni.Id;
                a.Status = ni.OperationalStatus.ToString();
                a.IsUp = ni.OperationalStatus == OperationalStatus.Up;
                a.Speed = ni.Speed;
                List<string> ips = new List<string>();
                List<string> masks = new List<string>();
                List<string> gws = new List<string>();
                List<string> dns = new List<string>();
                try
                {
                    IPInterfaceProperties props = ni.GetIPProperties();
                    foreach (UnicastIPAddressInformation u in props.UnicastAddresses)
                    {
                        if (u.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                        {
                            ips.Add(u.Address.ToString());
                            string maskText = "0.0.0.0";
                            try { if (u.IPv4Mask != null) maskText = u.IPv4Mask.ToString(); } catch { }
                            masks.Add(maskText);
                        }
                    }
                    foreach (GatewayIPAddressInformation g in props.GatewayAddresses)
                    {
                        if (g.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any))
                        {
                            gws.Add(g.Address.ToString());
                        }
                    }
                    foreach (IPAddress d in props.DnsAddresses)
                    {
                        if (d.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork) dns.Add(d.ToString());
                    }
                    IPv4InterfaceProperties v4 = props.GetIPv4Properties();
                    if (v4 != null) a.Index = v4.Index;
                }
                catch { }
                a.Ipv4 = ips.ToArray();
                a.Ipv4Masks = masks.ToArray();
                a.Gateways = gws.ToArray();
                a.Dns = dns.ToArray();
                list.Add(a);
            }
            list.Sort(delegate(AdapterInfo x, AdapterInfo y)
            {
                if (x.IsUp != y.IsUp) return x.IsUp ? -1 : 1;
                return string.Compare(x.Name, y.Name, StringComparison.OrdinalIgnoreCase);
            });
            lock (_adapterCacheLock) { _adapterCache = new List<AdapterInfo>(list); _adapterCacheAt = DateTime.UtcNow; }
            return list;
        }

        public static AdapterInfo FindAdapter(List<AdapterInfo> adapters, string nameOrIndex)
        {
            if (adapters == null || string.IsNullOrEmpty(nameOrIndex)) return null;
            int idx;
            bool numeric = int.TryParse(nameOrIndex, out idx);
            for (int i = 0; i < adapters.Count; i++)
            {
                AdapterInfo a = adapters[i];
                if (string.Equals(a.Name, nameOrIndex, StringComparison.OrdinalIgnoreCase)) return a;
                if (!string.IsNullOrEmpty(a.Description) && string.Equals(a.Description, nameOrIndex, StringComparison.OrdinalIgnoreCase)) return a;
                if (numeric && a.Index == idx) return a;
            }
            return null;
        }

        public static AdapterInfo FindAdapterByGateway(List<AdapterInfo> adapters, string gateway)
        {
            if (adapters == null || string.IsNullOrEmpty(gateway)) return null;
            for (int i = 0; i < adapters.Count; i++)
            {
                AdapterInfo a = adapters[i];
                for (int g = 0; g < a.Gateways.Length; g++)
                {
                    if (string.Equals(a.Gateways[g], gateway, StringComparison.OrdinalIgnoreCase)) return a;
                }
            }
            return null;
        }

        /// <summary>Find the adapter whose on-link subnet contains the address (used for gateways/DNS).</summary>
        public static AdapterInfo FindAdapterForAddress(List<AdapterInfo> adapters, string address)
        {
            uint target;
            if (!Rules.TryParseIpv4(address, out target)) return null;
            for (int i = 0; i < adapters.Count; i++)
            {
                AdapterInfo a = adapters[i];
                if (!a.IsUp) continue;
                for (int k = 0; k < a.Ipv4.Length; k++)
                {
                    uint ip;
                    if (!Rules.TryParseIpv4(a.Ipv4[k], out ip)) continue;
                    uint mask = 0xFFFFFF00u;
                    if (a.Ipv4Masks != null && k < a.Ipv4Masks.Length)
                    {
                        uint parsedMask;
                        if (Rules.TryParseIpv4(a.Ipv4Masks[k], out parsedMask) && parsedMask != 0) mask = parsedMask;
                    }
                    if ((ip & mask) == (target & mask)) return a;
                }
            }
            return null;
        }

        // ---------------- IPv4 route table ----------------
        public static List<Ipv4Route> GetRoutes()
        {
            List<Ipv4Route> list = new List<Ipv4Route>();
            int size = 0;
            uint rc = GetIpForwardTable(IntPtr.Zero, ref size, true);
            if (rc != ERROR_INSUFFICIENT_BUFFER || size <= 0) return list;
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                rc = GetIpForwardTable(buffer, ref size, true);
                if (rc != ERROR_SUCCESS) return list;
                int count = Marshal.ReadInt32(buffer);
                int rowSize = Marshal.SizeOf(typeof(MIB_IPFORWARDROW));
                IntPtr p = new IntPtr(buffer.ToInt64() + 4);
                for (int i = 0; i < count; i++)
                {
                    MIB_IPFORWARDROW row = (MIB_IPFORWARDROW)Marshal.PtrToStructure(new IntPtr(p.ToInt64() + i * rowSize), typeof(MIB_IPFORWARDROW));
                    Ipv4Route r = new Ipv4Route();
                    // The route table exposes IPv4 addresses in network byte order.
                    r.Dest = Ntohl(row.dwForwardDest);
                    r.Mask = Ntohl(row.dwForwardMask);
                    r.NextHop = Ntohl(row.dwForwardNextHop);
                    r.IfIndex = (int)row.dwForwardIfIndex;
                    r.Metric = (int)row.dwForwardMetric1;
                    r.Proto = (int)row.dwForwardProto;
                    r.Type = (int)row.dwForwardType;
                    r.Age = (int)row.dwForwardAge;
                    r.PrefixLength = MaskToPrefix(r.Mask);
                    list.Add(r);
                }
            }
            catch { }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
            return list;
        }

        public static int MaskToPrefix(uint mask)
        {
            int prefix = 0;
            for (int i = 31; i >= 0; i--)
            {
                if ((mask & (1u << i)) != 0) prefix++;
                else break;
            }
            return prefix;
        }

        public static uint PrefixToMask(int prefix)
        {
            if (prefix <= 0) return 0;
            if (prefix >= 32) return 0xFFFFFFFFu;
            return 0xFFFFFFFFu << (32 - prefix);
        }

        public static List<Ipv4Route> FindRoutes(string destinationIp, int prefixLength)
        {
            List<Ipv4Route> result = new List<Ipv4Route>();
            uint dest;
            if (!Rules.TryParseIpv4(destinationIp, out dest)) return result;
            uint mask = PrefixToMask(prefixLength);
            uint network = dest & mask;
            List<Ipv4Route> all = GetRoutes();
            for (int i = 0; i < all.Count; i++)
            {
                if (all[i].Dest == network && all[i].Mask == mask) result.Add(all[i]);
            }
            return result;
        }

        public static List<Ipv4Route> GetDefaultRoutes()
        {
            List<Ipv4Route> list = new List<Ipv4Route>();
            List<Ipv4Route> all = GetRoutes();
            for (int i = 0; i < all.Count; i++)
            {
                if (all[i].Dest == 0 && all[i].Mask == 0) list.Add(all[i]);
            }
            return list;
        }

        public static string AddRoute(string destinationIp, int prefixLength, string gateway, int ifIndex, int metric, out string error)
        {
            error = null;
            uint dest, gw;
            if (!Rules.TryParseIpv4(destinationIp, out dest)) { error = "无效的目标 IP"; return "invalid"; }
            if (!Rules.TryParseIpv4(gateway, out gw)) { error = "无效的网关 IP"; return "invalid"; }
            uint mask = PrefixToMask(prefixLength);
            uint network = dest & mask;

            List<Ipv4Route> existing = FindRoutes(destinationIp, prefixLength);
            for (int i = 0; i < existing.Count; i++)
            {
                Ipv4Route r = existing[i];
                if (r.NextHop == gw && r.IfIndex == ifIndex)
                {
                    if (r.Metric != metric)
                    {
                        MIB_IPFORWARDROW row = ToRow(r);
                        row.dwForwardMetric1 = (uint)metric;
                        uint src = SetIpForwardEntry(ref row);
                        if (src != ERROR_SUCCESS)
                        {
                            RunRoute("change " + Rules.UintToIp(network) + " mask " + Rules.UintToIp(mask)
                                + " " + gateway + " metric " + metric + " if " + ifIndex);
                        }
                    }
                    return "exists";
                }
            }

            MIB_IPFORWARDROW add = new MIB_IPFORWARDROW();
            add.dwForwardDest = Htonl(network);
            add.dwForwardMask = Htonl(mask);
            add.dwForwardPolicy = 0;
            add.dwForwardNextHop = Htonl(gw);
            add.dwForwardIfIndex = (uint)ifIndex;
            add.dwForwardType = MIB_IPROUTE_TYPE_INDIRECT;
            add.dwForwardProto = MIB_IPPROTO_NETMGMT;
            add.dwForwardAge = 0;
            add.dwForwardNextHopAS = 0;
            add.dwForwardMetric1 = (uint)metric;
            add.dwForwardMetric2 = 0;
            add.dwForwardMetric3 = 0;
            add.dwForwardMetric4 = 0;
            add.dwForwardMetric5 = 0;
            uint rc = CreateIpForwardEntry(ref add);
            if (rc == ERROR_SUCCESS) return "added";
            if (rc == ERROR_OBJECT_ALREADY_EXISTS || rc == 183)
            {
                // A route for this prefix already exists, but it is not the one we
                // found in the pre-check above (same destination, different gateway
                // or interface). Never report success for a conflicting route.
                if (RouteExists(network, mask, gw, ifIndex)) return "exists";
                error = "existing route conflicts with requested gateway";
                return "error";
            }

            // Older builds / non-elevated probes may report a generic error; the
            // in-box route.exe talks to the same routing service and is the fallback.
            string maskText = Rules.UintToIp(mask);
            int cliCode = RunRoute("add " + Rules.UintToIp(network) + " mask " + maskText + " " + gateway
                + " metric " + metric + " if " + ifIndex);
            if (cliCode == 0) return "added";
            if (RouteExists(network, mask, gw, ifIndex)) return "exists";
            error = "CreateIpForwardEntry 返回 " + rc + "，route.exe 返回 " + cliCode;
            return "error";
        }

        private static bool RouteExists(uint network, uint mask, uint gateway, int ifIndex)
        {
            List<Ipv4Route> all = GetRoutes();
            for (int i = 0; i < all.Count; i++)
            {
                Ipv4Route r = all[i];
                if (r.Dest != network || r.Mask != mask) continue;
                if (r.NextHop != gateway) continue;
                if (ifIndex > 0 && r.IfIndex != ifIndex) continue;
                return true;
            }
            return false;
        }

        private static int RunRoute(string args)
        {
            string exe = Path.Combine(Environment.SystemDirectory, "route.exe");
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(exe, args);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    if (p == null) return -1;
                    p.StandardOutput.ReadToEnd();
                    p.StandardError.ReadToEnd();
                    if (!p.WaitForExit(8000))
                    {
                        try { p.Kill(); } catch { }
                        return -1;
                    }
                    return p.ExitCode;
                }
            }
            catch
            {
                return -1;
            }
        }

        public static bool DeleteRoute(string destinationIp, int prefixLength, string gateway, int ifIndex)
        {
            uint dest, gw;
            if (!Rules.TryParseIpv4(destinationIp, out dest)) return false;
            if (!Rules.TryParseIpv4(gateway, out gw)) return false;
            uint mask = PrefixToMask(prefixLength);
            uint network = dest & mask;
            bool any = false;
            List<Ipv4Route> all = GetRoutes();
            for (int i = 0; i < all.Count; i++)
            {
                Ipv4Route r = all[i];
                if (r.Dest != network || r.Mask != mask) continue;
                if (r.NextHop != gw) continue;
                if (ifIndex > 0 && r.IfIndex != ifIndex) continue;
                MIB_IPFORWARDROW row = ToRow(r);
                uint rc = DeleteIpForwardEntry(ref row);
                if (rc == ERROR_SUCCESS || rc == ERROR_FILE_NOT_FOUND) any = true;
                else if (RunRoute("delete " + Rules.UintToIp(network) + " mask " + Rules.UintToIp(mask) + " " + Rules.UintToIp(gw)) == 0) any = true;
            }
            return any;
        }

        private static MIB_IPFORWARDROW ToRow(Ipv4Route r)
        {
            MIB_IPFORWARDROW row = new MIB_IPFORWARDROW();
            row.dwForwardDest = Htonl(r.Dest);
            row.dwForwardMask = Htonl(r.Mask);
            row.dwForwardNextHop = Htonl(r.NextHop);
            row.dwForwardIfIndex = (uint)r.IfIndex;
            row.dwForwardType = (uint)(r.Type == 0 ? (int)MIB_IPROUTE_TYPE_INDIRECT : r.Type);
            row.dwForwardProto = (uint)(r.Proto == 0 ? (int)MIB_IPPROTO_NETMGMT : r.Proto);
            row.dwForwardAge = (uint)r.Age;
            row.dwForwardMetric1 = (uint)r.Metric;
            row.dwForwardMetric2 = 0xFFFFFFFFu;
            row.dwForwardMetric3 = 0xFFFFFFFFu;
            row.dwForwardMetric4 = 0xFFFFFFFFu;
            row.dwForwardMetric5 = 0xFFFFFFFFu;
            return row;
        }

        // ---------------- TCP table ----------------
        public static List<TcpConnection> GetTcpConnections()
        {
            List<TcpConnection> list = new List<TcpConnection>();
            int size = 0;
            uint rc = GetExtendedTcpTable(IntPtr.Zero, ref size, false, 2, 5, 0);
            if (rc != ERROR_INSUFFICIENT_BUFFER || size <= 0) return list;
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                rc = GetExtendedTcpTable(buffer, ref size, false, 2, 5, 0);
                if (rc != ERROR_SUCCESS) return list;
                int count = Marshal.ReadInt32(buffer);
                int rowSize = Marshal.SizeOf(typeof(MIB_TCPROW_OWNER_PID));
                IntPtr p = new IntPtr(buffer.ToInt64() + 4);
                for (int i = 0; i < count; i++)
                {
                    MIB_TCPROW_OWNER_PID row = (MIB_TCPROW_OWNER_PID)Marshal.PtrToStructure(
                        new IntPtr(p.ToInt64() + i * rowSize), typeof(MIB_TCPROW_OWNER_PID));
                    TcpConnection c = new TcpConnection();
                    c.State = (int)row.dwState;
                    c.Pid = (int)row.dwOwningPid;
                    c.LocalAddrRaw = row.dwLocalAddr;
                    c.RemoteAddrRaw = row.dwRemoteAddr;
                    c.LocalPortRaw = row.dwLocalPort;
                    c.RemotePortRaw = row.dwRemotePort;
                    c.LocalAddress = RawIp(row.dwLocalAddr);
                    c.RemoteAddress = RawIp(row.dwRemoteAddr);
                    c.LocalPort = Ntohs(row.dwLocalPort);
                    c.RemotePort = Ntohs(row.dwRemotePort);
                    list.Add(c);
                }
            }
            catch { }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
            return list;
        }

        public static string RawIp(uint raw)
        {
            byte[] b = new byte[4];
            b[0] = (byte)(raw & 0xFF);
            b[1] = (byte)((raw >> 8) & 0xFF);
            b[2] = (byte)((raw >> 16) & 0xFF);
            b[3] = (byte)((raw >> 24) & 0xFF);
            return b[0] + "." + b[1] + "." + b[2] + "." + b[3];
        }

        public static int Ntohs(uint value)
        {
            uint v = value & 0xFFFF;
            return (int)(((v & 0xFF) << 8) | ((v >> 8) & 0xFF));
        }

        /// <summary>Network byte order (the route table) to host order.</summary>
        public static uint Ntohl(uint v)
        {
            return ((v & 0xFF) << 24) | ((v & 0xFF00) << 8) | ((v >> 8) & 0xFF00) | ((v >> 24) & 0xFF);
        }

        /// <summary>Host order to network byte order.</summary>
        public static uint Htonl(uint v)
        {
            return Ntohl(v);
        }

        public static bool ResetTcpConnection(TcpConnection c)
        {
            MIB_TCPROW row = new MIB_TCPROW();
            row.dwState = MIB_TCP_STATE_DELETE_TCB;
            row.dwLocalAddr = c.LocalAddrRaw;
            row.dwLocalPort = c.LocalPortRaw;
            row.dwRemoteAddr = c.RemoteAddrRaw;
            row.dwRemotePort = c.RemotePortRaw;
            uint rc = SetTcpEntry(ref row);
            return rc == ERROR_SUCCESS;
        }

        // ---------------- processes ----------------
        public static string GetProcessPath(int pid)
        {
            if (pid <= 0) return null;
            IntPtr h = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
            if (h == IntPtr.Zero) return null;
            try
            {
                int size = 1024;
                StringBuilder sb = new StringBuilder(size);
                if (QueryFullProcessImageNameW(h, 0, sb, ref size)) return sb.ToString();
                return null;
            }
            finally
            {
                CloseHandle(h);
            }
        }

        public static List<ProcessDetail> GetProcesses(bool includeSystem)
        {
            List<ProcessDetail> list = new List<ProcessDetail>();
            Process[] procs = Process.GetProcesses();
            for (int i = 0; i < procs.Length; i++)
            {
                Process p = procs[i];
                try
                {
                    if (p.Id <= 4) continue;
                    ProcessDetail d = new ProcessDetail();
                    d.Pid = p.Id;
                    d.Name = p.ProcessName;
                    d.SessionId = p.SessionId;
                    if (!includeSystem && d.SessionId == 0) continue;
                    d.Path = GetProcessPath(p.Id);
                    if (string.IsNullOrEmpty(d.Path))
                    {
                        try { d.Path = p.MainModule == null ? null : p.MainModule.FileName; } catch { }
                    }
                    try { d.Title = p.MainWindowTitle; } catch { d.Title = ""; }
                    try { d.WorkingSet = p.WorkingSet64; } catch { }
                    list.Add(d);
                }
                catch { }
                finally
                {
                    try { p.Dispose(); } catch { }
                }
            }
            list.Sort(delegate(ProcessDetail a, ProcessDetail b)
            {
                int c = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                return c != 0 ? c : a.Pid.CompareTo(b.Pid);
            });
            return list;
        }

        // ---------------- interface metric (netsh, locale independent) ----------------
        public sealed class InterfaceMetric
        {
            public int Index;
            public int Metric;
            public string Name;
        }

        public static Dictionary<int, InterfaceMetric> GetInterfaceMetrics()
        {
            Dictionary<int, InterfaceMetric> map = new Dictionary<int, InterfaceMetric>();
            string output = RunCommand("netsh.exe", "interface ipv4 show interfaces", 15000);
            if (string.IsNullOrEmpty(output)) return map;
            string[] lines = output.Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].TrimEnd();
                if (line.Length == 0) continue;
                string[] parts = line.Trim().Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 5) continue;
                int idx, metric;
                if (!int.TryParse(parts[0], out idx) || !int.TryParse(parts[1], out metric)) continue;
                InterfaceMetric im = new InterfaceMetric();
                im.Index = idx;
                im.Metric = metric;
                int nameStart = line.IndexOf(parts[3], StringComparison.Ordinal);
                if (nameStart >= 0)
                {
                    nameStart += parts[3].Length;
                    im.Name = line.Substring(nameStart).Trim();
                }
                map[idx] = im;
            }
            return map;
        }

        public static bool SetInterfaceMetric(int ifIndex, int metric, out string output)
        {
            int code = RunExe("netsh.exe", "interface ipv4 set interface " + ifIndex + " metric=" + metric, 15000, out output);
            return code == 0;
        }

        public static bool SetInterfaceMetricAutomatic(int ifIndex, out string output)
        {
            int code = RunExe("netsh.exe", "interface ipv4 set interface " + ifIndex + " metric=automatic", 15000, out output);
            return code == 0;
        }

        public static bool PingGateway(string ip, int timeoutMs, out int rtt)
        {
            rtt = -1;
            try
            {
                using (Ping ping = new Ping())
                {
                    PingReply reply = ping.Send(ip, timeoutMs);
                    if (reply != null && reply.Status == IPStatus.Success)
                    {
                        rtt = (int)reply.RoundtripTime;
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        public static void FlushDns()
        {
            try { DnsFlushResolverCache(); } catch { }
        }

        public static string RunCommand(string file, string args, int timeoutMs)
        {
            string output;
            RunExe(file, args, timeoutMs, out output);
            return output;
        }

        /// <summary>Runs a console tool hidden and returns its exit code (locale independent).</summary>
        public static int RunExe(string file, string args, int timeoutMs, out string output)
        {
            output = "";
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(file, args);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.StandardOutputEncoding = Encoding.UTF8;
                psi.StandardErrorEncoding = Encoding.UTF8;
                using (Process p = Process.Start(psi))
                {
                    if (p == null) return -1;
                    StringBuilder sb = new StringBuilder();
                    p.OutputDataReceived += delegate(object s, DataReceivedEventArgs e)
                    {
                        if (e.Data != null) sb.AppendLine(e.Data);
                    };
                    p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e)
                    {
                        if (e.Data != null) sb.AppendLine(e.Data);
                    };
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    if (!p.WaitForExit(timeoutMs))
                    {
                        try { p.Kill(); } catch { }
                        output = sb.ToString().Trim();
                        return -1;
                    }
                    try { p.WaitForExit(); } catch { }
                    output = sb.ToString().Trim();
                    return p.ExitCode;
                }
            }
            catch (Exception ex)
            {
                output = ex.Message;
                return -1;
            }
        }

        /// <summary>True when the process is running elevated (best effort).</summary>
        public static bool IsElevated()
        {
            try
            {
                using (System.Security.Principal.WindowsIdentity id = System.Security.Principal.WindowsIdentity.GetCurrent())
                {
                    System.Security.Principal.WindowsPrincipal p = new System.Security.Principal.WindowsPrincipal(id);
                    return p.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
                }
            }
            catch { return false; }
        }

        public static bool PingHost(string ip, int timeoutMs)
        {
            try
            {
                using (Ping ping = new Ping())
                {
                    PingReply reply = ping.Send(ip, timeoutMs);
                    return reply != null && reply.Status == IPStatus.Success;
                }
            }
            catch { return false; }
        }

        /// <summary>TCP connect probe to a gateway port. Used only as an explicit optional option.</summary>
        public static bool TcpProbe(string host, int port, int timeoutMs)
        {
            if (string.IsNullOrEmpty(host) || port < 1 || port > 65535) return false;
            TcpClient client = null;
            try
            {
                client = new TcpClient();
                IAsyncResult ar = client.BeginConnect(host, port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) return false;
                client.EndConnect(ar);
                return client.Connected;
            }
            catch { return false; }
            finally
            {
                if (client != null) { try { client.Close(); } catch { } }
            }
        }

        public static bool IsLocalIp(string ip)
        {
            uint v;
            if (!Rules.TryParseIpv4(ip, out v)) return true;
            int a = (int)((v >> 24) & 0xFF);
            int b = (int)((v >> 16) & 0xFF);
            if (a == 0 || a == 10 || a == 127 || a >= 224) return true;
            if (a == 169 && b == 254) return true;
            if (a == 172 && b >= 16 && b <= 31) return true;
            if (a == 192 && b == 168) return true;
            if (a == 100 && b >= 64 && b <= 127) return true;
            return false;
        }

        /// <summary>0/8, 127/8 and multicast/reserved destinations must never get a route.</summary>
        public static bool IsReservedIpPart(string ip)
        {
            uint v;
            if (!Rules.TryParseIpv4(ip, out v)) return true;
            int a = (int)((v >> 24) & 0xFF);
            return a == 0 || a == 127 || a >= 224 || a == 255;
        }
    }
}
