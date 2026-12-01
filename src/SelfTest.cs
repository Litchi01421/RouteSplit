using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace RouteSplit.V4
{
    /// <summary>
    /// Headless verification suite. Runs without admin and without touching the
    /// real route table, so it is safe to run on any machine.
    /// </summary>
    internal static class SelfTest
    {
        private static int _pass;
        private static int _fail;
        private static readonly StringBuilder Report = new StringBuilder();

        public static int Run(string outputPath)
        {
            Report.AppendLine("RouteSplit self-test " + Program.Version + "  " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            Report.AppendLine("x64=" + (IntPtr.Size == 8) + "  OS=" + Environment.OSVersion.VersionString);
            Report.AppendLine("");

            TestJson();
            TestRules();
            TestImports();
            TestRoutePreservation();
            TestLiveRouteTtl();
            TestDnsInfrastructureSafety();
            TestProtectedPolicyDestination();
            TestReplaceExecutable();
            TestServiceProcessWait();
            TestRouteSource();
            TestOnLinkMasks();
            TestGatewayCleanupRole();
            TestPaths();
            TestEtwLayout();

            Report.AppendLine("");
            Report.AppendLine("RESULT: PASS=" + _pass + " FAIL=" + _fail);
            string text = Report.ToString();

            if (!string.IsNullOrEmpty(outputPath))
            {
                try { FileIO.WriteAtomic(outputPath, text); } catch { }
            }
            try
            {
                string tmp = Path.Combine(Path.GetTempPath(), "RouteSplit-selftest.txt");
                FileIO.WriteAtomic(tmp, text);
            }
            catch { }

            return _fail == 0 ? 0 : 1;
        }

        private static void Check(string name, bool ok, string detail)
        {
            if (ok) { _pass++; Report.AppendLine("[PASS] " + name + (detail == null ? "" : "  " + detail)); }
            else { _fail++; Report.AppendLine("[FAIL] " + name + "  " + (detail == null ? "" : detail)); }
        }

        private static void TestJson()
        {
            string text = "{\"a\":1,\"b\":[true,false,null,\"x\\u4e2d\"],\"c\":{\"d\":2.5},\"e\":\"line\\nend\"}";
            try
            {
                object o = Json.Parse(text);
                System.Collections.Generic.Dictionary<string, object> d = Json.AsDict(o);
                Check("json.parse.object", d != null && d.Count == 4, "keys=" + (d == null ? "null" : d.Count.ToString()));
                Check("json.parse.int", Json.Long(d, "a", 0) == 1, "a=" + Json.Long(d, "a", 0));
                System.Collections.Generic.List<object> b = Json.List(d, "b");
                Check("json.parse.array", b.Count == 4 && (bool)b[0] && b[2] == null && (string)b[3] == "x中", "len=" + b.Count);
                object dbl = Json.AsDict(Json.Dict(d, "c"))["d"];
                Check("json.parse.double", dbl is double && Math.Abs((double)dbl - 2.5) < 0.001, "d=2.5");
                string round = Json.Serialize(o);
                object o2 = Json.Parse(round);
                Check("json.roundtrip", Json.Long(Json.AsDict(o2), "a", -1) == 1 && Json.Str(Json.AsDict(o2), "e").IndexOf('\n') > 0, round);
                Check("json.escape", Json.Serialize("a\"b\\c\n").IndexOf("\\n", StringComparison.Ordinal) > 0, Json.Serialize("a\"b\\c\n"));
                try
                {
                    Json.Parse("{\"a\":}");
                    Check("json.error", false, "expected exception");
                }
                catch (FormatException)
                {
                    Check("json.error", true, "FormatException");
                }
            }
            catch (Exception ex)
            {
                Check("json.parse", false, ex.GetType().Name + ": " + ex.Message);
            }
        }

        private static void TestRules()
        {
            Check("rules.normalize", Rules.NormalizeDomain(" HTTPS://A.Example.COM.:443/x ") == "a.example.com", Rules.NormalizeDomain(" HTTPS://A.Example.COM.:443/x "));
            Check("rules.wild.card", Rules.DomainMatch("a.b.example.com", "*.example.com"), "a.b.example.com vs *.example.com");
            Check("rules.wild.apex", Rules.DomainMatch("example.com", "*.example.com"), "legacy excludes cover the apex too");
            Check("rules.exact.suffix", !Rules.DomainTargetMatch("x.example.com", "example.com"), "exact domain target does not cover subdomains (V1.4 parity)");
            Check("rules.exact.optin", Rules.DomainTargetMatch("x.example.com", "example.com", true), "optional include-subdomains");
            Check("rules.wild.target", Rules.DomainTargetMatch("x.example.com", "*.example.com"), "wildcard target covers subdomains");
            Check("rules.exact.nosuffix", !Rules.DomainMatch("x.example.com", "example.com"), "exclude exact must be exact");
            Check("rules.cidr.24", Rules.IpInCidr("192.0.2.77", "192.0.2.0/24"), "192.0.2.77 in /24");
            Check("rules.cidr.32", Rules.IpInCidr("1.2.3.4", "1.2.3.4"), "single ip");
            Check("rules.cidr.out", !Rules.IpInCidr("192.0.3.1", "192.0.2.0/24"), "outside");
            Check("rules.ipvalid", Rules.IsIpv4("223.5.5.5") && !Rules.IsIpv4("999.1.1.1"), "ipv4 parse");
            Check("rules.glob", Rules.WildcardMatch("api-1.service.com", "api-*.service.com"), "glob star");
            Check("net.endian", Net.Ntohl(0x0100000Au) == 0x0A000001u && Net.Htonl(0x0A000001u) == 0x0100000Au, "route table is network byte order");
        }

        private static void TestImports()
        {
            string text = "example.com\n# comment\n*.foo.com\n1.2.3.0/24\n1.2.3.4 some.host.com\n";
            ImportResult r = Imports.Parse(text);
            int domains = 0, ips = 0;
            for (int i = 0; i < r.Items.Count; i++)
            {
                if (r.Items[i].Type == "domain") domains++;
                if (r.Items[i].Type == "ip") ips++;
            }
            Check("import.parse", domains == 3 && ips == 1, "domains=" + domains + " ips=" + ips);
        }

        private static void TestRoutePreservation()
        {
            Store store = new Store();
            RouteManager routes = new RouteManager(store);
            store.AddRouteRecord(FakeRoute("203.0.113.11/32", "203.0.113.11", "exclude:1"));
            store.AddRouteRecord(FakeRoute("203.0.113.12/32", "203.0.113.12", "exclude:2"));
            store.AddRouteRecord(FakeRoute("203.0.113.13/32", "203.0.113.13", "exclude-live:3"));
            store.AddRouteRecord(FakeRoute("203.0.113.14/32", "203.0.113.14", "target:4"));
            HashSet<int> keep = new HashSet<int>();
            keep.Add(2);
            int removed = routes.RemoveBySourceExcept("exclude", keep);
            OwnedRouteRecord[] left = store.Routes;
            bool keptFailed = false;
            bool keptLive = false;
            bool keptTarget = false;
            for (int i = 0; i < left.Length; i++)
            {
                if (left[i].Source == "exclude:2") keptFailed = true;
                if (left[i].Source == "exclude-live:3") keptLive = true;
                if (left[i].Source == "target:4") keptTarget = true;
            }
            Check("route.preserve.failed", removed == 1 && keptFailed, "removed=" + removed + " left=" + left.Length);
            Check("route.preserve.live", keptLive && left.Length == 3, "exclude-live source kept");
            Check("route.preserve.target", keptTarget, "target source untouched");
        }

        private static void TestLiveRouteTtl()
        {
            Store store = new Store();
            RouteManager routes = new RouteManager(store);
            long old = DateTime.UtcNow.AddHours(-2).Ticks;
            OwnedRouteRecord live = FakeRoute("203.0.113.21/32", "203.0.113.21", "exclude-live:1");
            live.LastSeenUtc = old;
            OwnedRouteRecord liveTarget = FakeRoute("203.0.113.22/32", "203.0.113.22", "target-live:2");
            liveTarget.LastSeenUtc = old;
            OwnedRouteRecord staticExclude = FakeRoute("203.0.113.23/32", "203.0.113.23", "exclude:3");
            staticExclude.LastSeenUtc = old;
            store.AddRouteRecord(live);
            store.AddRouteRecord(liveTarget);
            store.AddRouteRecord(staticExclude);
            int removed = routes.ExpireIdle(1800, 3600, new HashSet<string>(), 100);
            bool keptStatic = store.Routes.Length == 1;
            bool keptExclude = false;
            for (int i = 0; i < store.Routes.Length; i++) if (store.Routes[i].Source == "exclude:3") keptExclude = true;
            Check("route.ttl.live", removed == 2 && keptStatic && keptExclude, "removed=" + removed + " left=" + store.Routes.Length);
        }

        private static void TestDnsInfrastructureSafety()
        {
            Check("rules.rootdns.known", Rules.IsRootDnsServerIp("198.41.0.4"), "a.root-servers.net");
            Check("rules.rootdns.negative", !Rules.IsRootDnsServerIp("8.8.8.8"), "ordinary public resolver is not a root");
            AppConfig cfg = AppConfig.Defaults();
            cfg.CustomDns = "223.5.5.5, 119.29.29.29";
            Check("dns.infrastructure.custom", Resolver.IsDnsInfrastructureIp("223.5.5.5", cfg, null), "custom DNS refused");
            Check("dns.infrastructure.root", Resolver.IsDnsInfrastructureIp("192.33.4.12", cfg, null), "root DNS refused");
            Check("dns.infrastructure.ordinary", !Resolver.IsDnsInfrastructureIp("8.8.8.8", cfg, null), "ordinary public resolver allowed");

            Store store = new Store();
            RouteManager routes = new RouteManager(store);
            store.AddRouteRecord(FakeRoute("198.41.0.4/32", "198.41.0.4", "target:9"));
            store.AddRouteRecord(FakeRoute("8.8.8.8/32", "8.8.8.8", "dns"));
            int before = store.Routes.Length;
            int removed = routes.RemoveUnsafeDnsInfrastructureRoutes();
            bool keptDns = false;
            for (int i = 0; i < store.Routes.Length; i++)
                if (store.Routes[i].Source == "dns") keptDns = true;
            Check("route.dns-infrastructure.cleanup", removed == 1 && keptDns && store.Routes.Length == 1,
                "before=" + before + " removed=" + removed + " left=" + store.Routes.Length);
            routes.EnsureDnsRoute("223.5.5.5", Rules.GatewaySecondary, "test");
            Check("route.dns-infrastructure.dns-route", store.Routes.Length == 1, "left=" + store.Routes.Length);
            routes.SetSecondaryAvailable(false);
            Check("route.secondary-down.dns", store.Routes.Length == 0,
                "left=" + store.Routes.Length);
        }

        private static void TestProtectedPolicyDestination()
        {
            AppConfig cfg = AppConfig.Defaults();
            cfg.MainGateway = "192.0.2.1";
            cfg.SecondaryGateway = "198.51.100.1";
            cfg.CustomDns = "223.5.5.5";
            List<AdapterInfo> adapters = new List<AdapterInfo>();
            AdapterInfo a = new AdapterInfo();
            a.Name = "TestNIC";
            a.Ipv4 = new string[] { "192.0.2.10" };
            a.Ipv4Masks = new string[] { "255.255.255.0" };
            a.Gateways = new string[] { "192.0.2.1" };
            a.Dns = new string[] { "192.0.2.1" };
            a.IsUp = true;
            adapters.Add(a);
            Check("route.protected.gateway", Resolver.IsProtectedPolicyDestination("192.0.2.1", cfg, adapters), "primary gateway refused");
            Check("route.protected.onlink", Resolver.IsProtectedPolicyDestination("192.0.2.55", cfg, adapters), "on-link host refused");
            Check("route.protected.adapter", Resolver.IsProtectedPolicyDestination("192.0.2.10", cfg, adapters), "adapter address refused");
            Check("route.protected.customdns", Resolver.IsProtectedPolicyDestination("223.5.5.5", cfg, adapters), "custom DNS refused");
            Check("route.protected.public", !Resolver.IsProtectedPolicyDestination("203.0.113.9", cfg, adapters), "public destination allowed");
        }

        private static void TestReplaceExecutable()
        {
            string dir = Path.Combine(Path.GetTempPath(), "rt-replace-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(dir);
                string source = Path.Combine(dir, "new.exe");
                string target = Path.Combine(dir, "target.exe");
                File.WriteAllText(source, "NEW-BINARY");
                File.WriteAllText(target, "OLD-BINARY");
                string old = Installer.ReplaceExecutable(source, target);
                bool movedOld = old != null && File.Exists(old) && File.ReadAllText(old) == "OLD-BINARY";
                bool wroteNew = File.ReadAllText(target) == "NEW-BINARY";
                Check("installer.replace", movedOld && wroteNew, "old=" + (old == null ? "null" : "ok") + " new=" + wroteNew);
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        private static void TestServiceProcessWait()
        {
            ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", "/c ping -n 2 127.0.0.1 >nul");
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            using (Process p = Process.Start(psi))
            {
                bool exited = p.WaitForExit(10000);
                Check("svc.process.exited", exited, "pid=" + p.Id);
                Check("svc.process.wait", Svc.WaitForProcessExit(p.Id, 5000), "pid=" + p.Id);
            }
        }

        private static void TestRouteSource()
        {
            Check("route.source.wildcard", Engine.RouteSourceFor("wildcard", 16) == "target-live:16",
                Engine.RouteSourceFor("wildcard", 16));
            Check("route.source.exact", Engine.RouteSourceFor("domain", 16) == "target:16",
                Engine.RouteSourceFor("domain", 16));
            Check("route.source.process", Engine.RouteSourceFor("process", 16) == "process:16",
                Engine.RouteSourceFor("process", 16));
        }

        private static void TestOnLinkMasks()
        {
            AdapterInfo a = new AdapterInfo();
            a.Ipv4 = new string[] { "10.1.2.3" };
            a.Ipv4Masks = new string[] { "255.255.0.0" };
            Check("route.onlink.mask.yes", RouteManager.IsOnLink(a, "10.1.9.9"), "10.1.9.9 in 10.1.0.0/16");
            Check("route.onlink.mask.no", !RouteManager.IsOnLink(a, "10.2.9.9"), "10.2.9.9 outside /16");

            AdapterInfo b = new AdapterInfo();
            b.Ipv4 = new string[] { "192.0.2.43" };
            b.Ipv4Masks = new string[0];
            Check("route.onlink.fallback",
                RouteManager.IsOnLink(b, "192.0.2.99") && !RouteManager.IsOnLink(b, "192.0.3.1"),
                "/24 fallback");
        }

        private static void TestGatewayCleanupRole()
        {
            Store store = new Store();
            store.Config.MainGateway = "192.0.2.1";
            store.Config.SecondaryGateway = "192.0.2.2";
            RouteManager routes = new RouteManager(store);
            store.AddRouteRecord(FakeRoute("203.0.113.99/32", "203.0.113.99", "target:99"));
            int removedByMain = routes.RemoveSourceOnOtherGateway("target:99", Rules.GatewayMain);
            int removedBySecondary = routes.RemoveSourceOnOtherGateway("target:99", Rules.GatewaySecondary);
            Check("route.gatewayrole.main", removedByMain == 0, "removed=" + removedByMain);
            Check("route.gatewayrole.secondary", removedBySecondary == 1, "removed=" + removedBySecondary);
        }

        private static OwnedRouteRecord FakeRoute(string prefix, string destination, string source)
        {
            OwnedRouteRecord r = new OwnedRouteRecord();
            r.Prefix = prefix;
            r.Destination = destination;
            r.PrefixLength = 32;
            r.Gateway = "192.0.2.1";
            r.IfIndex = 1;
            r.NicName = "test";
            r.Metric = 15;
            r.Source = source;
            return r;
        }

        private static void TestPaths()
        {
            Check("paths.programdata", AppPaths.ForBase(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)).IndexOf("RouteSplit", StringComparison.Ordinal) >= 0, AppPaths.ForBase(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)));
        }

        private static void TestEtwLayout()
        {
            try
            {
                string r = RtTool.Etw.DnsEtwWatcher.SelfTest();
                Check("etw.layout", r == "OK", r);
            }
            catch (Exception ex)
            {
                Check("etw.layout", false, ex.GetType().Name + ": " + ex.Message);
            }
        }
    }
}
