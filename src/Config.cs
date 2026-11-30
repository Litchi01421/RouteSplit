using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace RouteSplit.V4
{
    /// <summary>Persistent settings. Flat JSON, camelCase, tolerant reader.</summary>
    public sealed class AppConfig
    {
        public string MainGateway = "";
        public string SecondaryGateway = "";
        public string MainNicName = "";
        public string SecondaryNicName = "";
        public int MainGatewayMetric = 1;
        public int SecondaryGatewayMetric = 30;
        public string CustomDns = "223.5.5.5";
        public int UpdateInterval = 60;
        public string Language = "zh-CN";
        public bool EngineEnabled = true;
        public int EngineTtlSeconds = 1800;
        public int EngineMaxRoutes = 300;
        public int RouteCheckInterval = 30;
        public bool EnableHostsSync = true;
        public bool ProcessReconnect = false;
        public bool FailoverToMain = true;
        public bool AutoFollowGateway = true;
        public int SecondaryProbeSeconds = 8;
        public int SecondaryFailThreshold = 2;
        public int SecondaryRecoverThreshold = 2;
        public string SecondaryProbeDomain = "www.baidu.com";
        public string SecondaryProbeMode = "auto";
        public int SecondaryProbeTcpPort = 53;
        public int LiveRouteTtlSeconds = 3600;
        public bool ManageInterfaceMetric = true;
        public bool EnableDetailedLogging = false;
        public int LogRetentionDays = 7;
        public bool AutoBackup = true;
        public int BackupInterval = 1440;
        public int MaxIpsPerDomain = 32;
        public bool EnableIpv6 = false;
        public bool AutoOpenUiAtLogon = false;
        public string ConfigVersion = "4.0";

        public static AppConfig Defaults()
        {
            return new AppConfig();
        }

        public static AppConfig Load(string path)
        {
            string text = FileIO.ReadTextOrNull(path);
            if (text == null) return Defaults();
            try
            {
                return FromJson(Json.AsDict(Json.Parse(text)));
            }
            catch
            {
                return Defaults();
            }
        }

        public static AppConfig FromJson(Dictionary<string, object> d)
        {
            AppConfig c = Defaults();
            if (d == null) return c;
            c.MainGateway = Pick(d, "mainGateway", "MainGateway", "").Trim();
            c.SecondaryGateway = Pick(d, "secondaryGateway", "SecondaryGateway", "").Trim();
            c.MainNicName = Pick(d, "mainNicName", "MainNicName", "").Trim();
            c.SecondaryNicName = Pick(d, "secondaryNicName", "SecondaryNicName", "").Trim();
            c.MainGatewayMetric = PickInt(d, "mainGatewayMetric", "MainGatewayMetric", 1);
            c.SecondaryGatewayMetric = PickInt(d, "secondaryGatewayMetric", "SecondaryGatewayMetric", 30);
            c.CustomDns = Pick(d, "customDns", "CustomDNS", "223.5.5.5").Trim();
            c.UpdateInterval = PickInt(d, "updateInterval", "UpdateInterval", 60);
            c.Language = Pick(d, "language", "CurrentLanguage", "zh-CN");
            c.EngineEnabled = PickBool(d, "engineEnabled", "EngineEnabled", true);
            c.EngineTtlSeconds = PickInt(d, "engineTtlSeconds", "EngineTtlSeconds", 1800);
            c.EngineMaxRoutes = PickInt(d, "engineMaxRoutes", "EngineMaxRoutes", 300);
            c.RouteCheckInterval = PickInt(d, "routeCheckInterval", "RouteCheckInterval", 30);
            c.EnableHostsSync = PickBool(d, "enableHostsSync", "EnableHostsSync", true);
            c.ProcessReconnect = PickBool(d, "processReconnect", "ProcessReconnect", false);
            c.FailoverToMain = PickBool(d, "failoverToMain", "FailoverToMain", true);
            c.AutoFollowGateway = PickBool(d, "autoFollowGateway", "AutoFollowGateway", true);
            c.SecondaryProbeSeconds = PickInt(d, "secondaryProbeSeconds", "SecondaryProbeSeconds", 8);
            c.SecondaryFailThreshold = PickInt(d, "secondaryFailThreshold", "SecondaryFailThreshold", 2);
            c.SecondaryRecoverThreshold = PickInt(d, "secondaryRecoverThreshold", "SecondaryRecoverThreshold", 2);
            c.SecondaryProbeDomain = Pick(d, "secondaryProbeDomain", "SecondaryProbeDomain", "www.baidu.com");
            c.SecondaryProbeMode = Pick(d, "secondaryProbeMode", "SecondaryProbeMode", "auto");
            c.SecondaryProbeTcpPort = PickInt(d, "secondaryProbeTcpPort", "SecondaryProbeTcpPort", 53);
            c.LiveRouteTtlSeconds = PickInt(d, "liveRouteTtlSeconds", "LiveRouteTtlSeconds", 3600);
            c.ManageInterfaceMetric = PickBool(d, "manageInterfaceMetric", "ManageInterfaceMetric", true);
            c.EnableDetailedLogging = PickBool(d, "enableDetailedLogging", "EnableDetailedLogging", false);
            c.LogRetentionDays = PickInt(d, "logRetentionDays", "LogRetentionDays", 7);
            c.AutoBackup = PickBool(d, "autoBackup", "AutoBackupRoutes", true);
            c.BackupInterval = PickInt(d, "backupInterval", "BackupInterval", 1440);
            c.MaxIpsPerDomain = PickInt(d, "maxIpsPerDomain", "MaxDomainsPerUpdate", 32);
            c.EnableIpv6 = PickBool(d, "enableIpv6", "EnableIPv6", false);
            c.AutoOpenUiAtLogon = PickBool(d, "autoOpenUiAtLogon", "AutoOpenUiAtLogon", false);
            c.ConfigVersion = Pick(d, "configVersion", "ConfigVersion", "4.0");
            c.Normalize();
            return c;
        }

        public void Normalize()
        {
            MainGateway = (MainGateway ?? "").Trim();
            SecondaryGateway = (SecondaryGateway ?? "").Trim();
            MainNicName = (MainNicName ?? "").Trim();
            SecondaryNicName = (SecondaryNicName ?? "").Trim();
            CustomDns = (CustomDns ?? "").Trim();
            SecondaryProbeDomain = Rules.NormalizeDomain(SecondaryProbeDomain);
            if (string.IsNullOrEmpty(SecondaryProbeDomain)) SecondaryProbeDomain = "www.baidu.com";
            string probeMode = (SecondaryProbeMode ?? "").Trim().ToLowerInvariant();
            if (probeMode != "auto" && probeMode != "ping" && probeMode != "dns" && probeMode != "tcp") probeMode = "auto";
            SecondaryProbeMode = probeMode;
            SecondaryProbeTcpPort = Clamp(SecondaryProbeTcpPort, 1, 65535);
            LiveRouteTtlSeconds = Clamp(LiveRouteTtlSeconds, 60, 86400);
            MainGatewayMetric = Clamp(MainGatewayMetric, 1, 9999);
            SecondaryGatewayMetric = Clamp(SecondaryGatewayMetric, 1, 9999);
            SecondaryProbeSeconds = Clamp(SecondaryProbeSeconds, 3, 120);
            SecondaryFailThreshold = Clamp(SecondaryFailThreshold, 1, 10);
            SecondaryRecoverThreshold = Clamp(SecondaryRecoverThreshold, 1, 10);
            UpdateInterval = Clamp(UpdateInterval, 1, 1440);
            EngineTtlSeconds = Clamp(EngineTtlSeconds, 60, 86400);
            EngineMaxRoutes = Clamp(EngineMaxRoutes, 20, 5000);
            RouteCheckInterval = Clamp(RouteCheckInterval, 10, 3600);
            LogRetentionDays = Clamp(LogRetentionDays, 1, 3650);
            BackupInterval = Clamp(BackupInterval, 30, 100000);
            MaxIpsPerDomain = Clamp(MaxIpsPerDomain, 1, 64);
            if (Language != "en-US" && Language != "zh-CN") Language = "zh-CN";
            ConfigVersion = "4.0";
        }

        private static int Clamp(int v, int min, int max)
        {
            if (v < min) return min;
            if (v > max) return max;
            return v;
        }

        public List<string> Validate()
        {
            List<string> errors = new List<string>();
            uint a, b;
            if (string.IsNullOrEmpty(MainGateway)) errors.Add("mainGateway.required");
            else if (!Rules.TryParseIpv4(MainGateway, out a)) errors.Add("mainGateway.invalid");
            if (string.IsNullOrEmpty(SecondaryGateway)) errors.Add("secondaryGateway.required");
            else if (!Rules.TryParseIpv4(SecondaryGateway, out b)) errors.Add("secondaryGateway.invalid");
            if (!string.IsNullOrEmpty(MainGateway) && string.Equals(MainGateway, SecondaryGateway, StringComparison.OrdinalIgnoreCase))
                errors.Add("gateway.same");
            if (!string.IsNullOrEmpty(CustomDns) && !Rules.IsIpv4(CustomDns)) errors.Add("customDns.invalid");
            if (SecondaryProbeSeconds < 3 || SecondaryProbeSeconds > 120) errors.Add("probeInterval.invalid");
            if (SecondaryFailThreshold < 1 || SecondaryFailThreshold > 10) errors.Add("probeThreshold.invalid");
            if (SecondaryRecoverThreshold < 1 || SecondaryRecoverThreshold > 10) errors.Add("probeRecover.invalid");
            if (string.IsNullOrEmpty(SecondaryProbeDomain) || SecondaryProbeDomain.IndexOf('.') <= 0
                || SecondaryProbeDomain.IndexOf('*') >= 0 || SecondaryProbeDomain.IndexOf(' ') >= 0)
                errors.Add("probeDomain.invalid");
            if (SecondaryProbeMode != "auto" && SecondaryProbeMode != "ping"
                && SecondaryProbeMode != "dns" && SecondaryProbeMode != "tcp")
                errors.Add("probeMode.invalid");
            if (SecondaryProbeTcpPort < 1 || SecondaryProbeTcpPort > 65535) errors.Add("probePort.invalid");
            if (LiveRouteTtlSeconds < 60 || LiveRouteTtlSeconds > 86400) errors.Add("liveTtl.invalid");
            if (MainGatewayMetric <= 0 || SecondaryGatewayMetric <= 0) errors.Add("metric.invalid");
            if (UpdateInterval < 1 || UpdateInterval > 1440) errors.Add("interval.invalid");
            return errors;
        }

        public bool IsReady
        {
            get { return Validate().Count == 0; }
        }

        public string GatewayIp(string role)
        {
            return string.Equals(role, Rules.GatewayMain, StringComparison.OrdinalIgnoreCase) ? MainGateway : SecondaryGateway;
        }

        public string GatewayNic(string role)
        {
            return string.Equals(role, Rules.GatewayMain, StringComparison.OrdinalIgnoreCase) ? MainNicName : SecondaryNicName;
        }

        public int GatewayMetric(string role)
        {
            return string.Equals(role, Rules.GatewayMain, StringComparison.OrdinalIgnoreCase) ? MainGatewayMetric : SecondaryGatewayMetric;
        }

        public Dictionary<string, object> ToJson()
        {
            return J.Obj(
                "configVersion", ConfigVersion,
                "mainGateway", MainGateway,
                "secondaryGateway", SecondaryGateway,
                "mainNicName", MainNicName,
                "secondaryNicName", SecondaryNicName,
                "mainGatewayMetric", MainGatewayMetric,
                "secondaryGatewayMetric", SecondaryGatewayMetric,
                "customDns", CustomDns,
                "updateInterval", UpdateInterval,
                "language", Language,
                "engineEnabled", EngineEnabled,
                "engineTtlSeconds", EngineTtlSeconds,
                "engineMaxRoutes", EngineMaxRoutes,
                "routeCheckInterval", RouteCheckInterval,
                "enableHostsSync", EnableHostsSync,
                "processReconnect", ProcessReconnect,
                "failoverToMain", FailoverToMain,
                "autoFollowGateway", AutoFollowGateway,
                "secondaryProbeSeconds", SecondaryProbeSeconds,
                "secondaryFailThreshold", SecondaryFailThreshold,
                "secondaryRecoverThreshold", SecondaryRecoverThreshold,
                "secondaryProbeDomain", SecondaryProbeDomain,
                "secondaryProbeMode", SecondaryProbeMode,
                "secondaryProbeTcpPort", SecondaryProbeTcpPort,
                "liveRouteTtlSeconds", LiveRouteTtlSeconds,
                "manageInterfaceMetric", ManageInterfaceMetric,
                "enableDetailedLogging", EnableDetailedLogging,
                "logRetentionDays", LogRetentionDays,
                "autoBackup", AutoBackup,
                "backupInterval", BackupInterval,
                "maxIpsPerDomain", MaxIpsPerDomain,
                "enableIpv6", EnableIpv6,
                "autoOpenUiAtLogon", AutoOpenUiAtLogon);
        }

        public void Save(string path)
        {
            Normalize();
            FileIO.WriteAtomic(path, Json.Pretty(ToJson()));
        }

        public AppConfig Clone()
        {
            return FromJson(Json.AsDict(Json.Parse(Json.Serialize(ToJson()))));
        }

        // ---------------- tolerant readers ----------------
        private static object PickRaw(Dictionary<string, object> d, string[] keys)
        {
            for (int i = 0; i < keys.Length; i++)
            {
                object v;
                if (d.TryGetValue(keys[i], out v)) return v;
            }
            // case-insensitive fallback
            foreach (KeyValuePair<string, object> kv in d)
            {
                for (int i = 0; i < keys.Length; i++)
                {
                    if (string.Equals(kv.Key, keys[i], StringComparison.OrdinalIgnoreCase)) return kv.Value;
                }
            }
            return null;
        }

        private static string Pick(Dictionary<string, object> d, string k1, string k2, string def)
        {
            object v = PickRaw(d, new string[] { k1, k2 });
            if (v == null) return def;
            string s = v as string;
            return s == null ? Convert.ToString(v, CultureInfo.InvariantCulture) : s;
        }

        private static int PickInt(Dictionary<string, object> d, string k1, string k2, int def)
        {
            object v = PickRaw(d, new string[] { k1, k2 });
            if (v == null) return def;
            try
            {
                if (v is long) return (int)(long)v;
                if (v is double) return (int)(double)v;
                string s = Convert.ToString(v, CultureInfo.InvariantCulture);
                int n;
                if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) return n;
                // tolerate the legacy "[int]1" wizard bug
                s = s.Replace("[int]", "").Trim();
                if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) return n;
            }
            catch { }
            return def;
        }

        private static bool PickBool(Dictionary<string, object> d, string k1, string k2, bool def)
        {
            object v = PickRaw(d, new string[] { k1, k2 });
            if (v == null) return def;
            if (v is bool) return (bool)v;
            string s = Convert.ToString(v, CultureInfo.InvariantCulture);
            bool b;
            if (bool.TryParse(s, out b)) return b;
            if (s == "1") return true;
            if (s == "0") return false;
            return def;
        }
    }
}
