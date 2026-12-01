using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using RtTool.Etw;

namespace RouteSplit.V4
{
    /// <summary>REST API for the local web UI. Every mutating call goes through the service.</summary>
    public sealed class Api
    {
        private readonly Backend _b;
        private readonly string _token;
        private List<Dictionary<string, object>> _backupCache;
        private DateTime _backupAt = DateTime.MinValue;

        public Api(Backend backend)
        {
            _b = backend;
            _token = backend.Token;
        }

        // ================= entry =================
        public HttpResponse Handle(HttpRequest req)
        {
            if (!HostOk(req)) return HttpResponse.Error(403, "hostRejected", "invalid Host header");
            string path = req.Path;

            if (path == "/api/ping") return Ping();

            if (path == "/" || path == "/index.html")
            {
                if (!TokenOk(req, true)) return HttpResponse.Error(403, "tokenRequired", "missing access token");
                return Index();
            }
            if (path == "/app.css" || path == "/i18n.js" || path == "/ui.js" || path == "/pages.js")
            {
                string name = path.Substring(1);
                byte[] data = WebAssets.Get(name);
                if (data == null) return HttpResponse.Error(404, "notFound", name);
                return HttpResponse.Bytes(data, WebAssets.ContentType(name));
            }

            if (!path.StartsWith("/api/", StringComparison.Ordinal))
                return HttpResponse.Error(404, "notFound", path);

            if (!TokenOk(req, false)) return HttpResponse.Error(401, "unauthorized", "missing or invalid token");
            if (req.Method == "POST" || req.Method == "PUT" || req.Method == "DELETE")
            {
                if (!OriginOk(req)) return HttpResponse.Error(403, "originRejected", "cross-origin request rejected");
            }
            try
            {
                return Dispatch(req);
            }
            catch (Exception ex)
            {
                Log.Error("Api", req.Method + " " + path + " 失败: " + ex);
                return HttpResponse.Error(500, "internal", ex.Message);
            }
        }

        private HttpResponse Ping()
        {
            return HttpResponse.Json(J.Obj(
                "ok", true,
                "app", "RouteSplit",
                "version", Program.Version,
                "channel", Program.Channel,
                "port", _b.Port,
                "pid", System.Diagnostics.Process.GetCurrentProcess().Id,
                "startedAt", _b.StartedAt.ToString("yyyy-MM-dd HH:mm:ss"),
                "mode", _b.Engine == null ? "starting" : _b.Engine.Mode));
        }

        private HttpResponse Index()
        {
            string html = WebAssets.Text("index.html");
            if (html == null) return HttpResponse.Error(500, "uiMissing", "embedded UI missing");
            Dictionary<string, object> boot = J.Obj(
                "token", _token,
                "port", _b.Port,
                "version", Program.Version,
                "language", _b.Store.Config.Language);
            html = html.Replace("__RT_BOOT__", WebUtility.HtmlEncode(Json.Serialize(boot)));
            HttpResponse r = HttpResponse.Text(html, "text/html; charset=utf-8");
            r.NoCache = true;
            return r;
        }

        // ================= security =================
        private bool HostOk(HttpRequest req)
        {
            string host = req.Header("Host");
            if (string.IsNullOrEmpty(host)) return false;
            host = host.Trim().ToLowerInvariant();
            return host == "127.0.0.1:" + _b.Port || host == "localhost:" + _b.Port
                || host == "127.0.0.1" || host == "localhost";
        }

        private bool TokenOk(HttpRequest req, bool allowQuery)
        {
            string header = req.Header("X-RT-Token");
            if (Security.ConstantEquals(header, _token)) return true;
            if (allowQuery && Security.ConstantEquals(req.QueryValue("k"), _token)) return true;
            return false;
        }

        private bool OriginOk(HttpRequest req)
        {
            string origin = req.Header("Origin");
            if (string.IsNullOrEmpty(origin)) return true;
            origin = origin.Trim().ToLowerInvariant();
            return origin == "http://127.0.0.1:" + _b.Port || origin == "http://localhost:" + _b.Port;
        }

        // ================= router =================
        private HttpResponse Dispatch(HttpRequest req)
        {
            string method = req.Method;
            string path = req.Path.ToLowerInvariant();
            string[] seg = path.Trim('/').Split('/');

            if (path == "/api/state" && method == "GET") return StateResponse();
            if (path == "/api/config")
            {
                if (method == "GET") return HttpResponse.Json(J.Obj("ok", true, "config", _b.Store.Config.ToJson(), "errors", StringList(_b.Store.Config.Validate())));
                if (method == "POST") return SaveConfig(req);
            }

            if (seg.Length >= 2 && seg[1] == "targets")
            {
                if (seg.Length == 2)
                {
                    if (method == "GET") return TargetsResponse();
                    if (method == "POST") return AddTarget(req);
                }
                if (seg.Length == 3 && seg[2] == "import" && method == "POST") return ImportTargets(req);
                if (seg.Length == 3 && seg[2] == "apply" && method == "POST")
                {
                    _b.Engine.RequestApply("manual");
                    return HttpResponse.Json(J.Obj("ok", true, "accepted", true));
                }
                if (seg.Length == 3 && method == "PUT") return UpdateTarget(req, seg[2]);
                if (seg.Length == 3 && method == "DELETE") return DeleteTarget(seg[2]);
            }

            if (seg.Length >= 2 && seg[1] == "excludes")
            {
                if (seg.Length == 2)
                {
                    if (method == "GET") return ExcludesResponse();
                    if (method == "POST") return AddExclude(req);
                }
                if (seg.Length == 3 && seg[2] == "import" && method == "POST") return ImportExcludes(req);
                if (seg.Length == 3 && seg[2] == "apply" && method == "POST") return ApplyExcludes();
                if (seg.Length == 3 && seg[2] == "clear" && method == "POST") return ClearExcludes();
                if (seg.Length == 3 && method == "PUT") return ToggleExclude(req, seg[2]);
                if (seg.Length == 3 && method == "DELETE") return DeleteExclude(seg[2]);
            }

            if (seg.Length >= 2 && seg[1] == "routes")
            {
                if (seg.Length == 2 && method == "GET") return RoutesResponse();
                if (seg.Length == 3 && seg[2] == "clear" && method == "POST") return ClearRoutes();
                if (seg.Length == 3 && seg[2] == "delete" && method == "POST") return DeleteRoute(req);
            }

            if (path == "/api/engine" && method == "GET")
                return HttpResponse.Json(J.Obj("ok", true, "engine", _b.Engine.StatusJson()));
            if (path == "/api/engine/start" && method == "POST") return EngineStart();
            if (path == "/api/engine/stop" && method == "POST") return EngineStop();
            if (path == "/api/engine/restart" && method == "POST") return EngineRestart();
            if (path == "/api/engine/apply" && method == "POST")
            {
                _b.Engine.RequestApply("manual");
                return HttpResponse.Json(J.Obj("ok", true, "accepted", true));
            }

            if (path == "/api/logs" && method == "GET") return Logs(req);
            if (path == "/api/logs/archives" && method == "GET") return LogArchives();
            if (path == "/api/logs/archive" && method == "GET") return LogArchive(req);
            if (path == "/api/logs/clear" && method == "POST") return ClearLogs(req);
            if (path == "/api/logs/export" && method == "POST") return ExportLogs(req);

            if (path == "/api/system/adapters" && method == "GET") return HttpResponse.Json(J.Obj("ok", true, "adapters", AdaptersJson()));
            if (path == "/api/system/processes" && method == "GET") return Processes(req);
            if (path == "/api/system/info" && method == "GET") return HttpResponse.Json(J.Obj("ok", true, "system", SystemJson()));
            if (path == "/api/system/uninstall" && method == "POST") return UninstallApi(req);
            if (path == "/api/system/backup" && method == "POST") return CreateBackup();
            if (path == "/api/system/backups" && method == "GET") return WriteBackups();
            if (path == "/api/system/restore-backup" && method == "POST") return RestoreBackup(req);
            if (path == "/api/system/restore-routes" && method == "POST") return RestoreRoutes();
            if (path == "/api/system/restore-metrics" && method == "POST") return RestoreMetrics();
            if (path == "/api/system/factory-reset" && method == "POST") return FactoryReset(req);
            if (path == "/api/system/diag" && method == "GET") return Diag();
            if (path == "/api/system/diagnostics" && method == "POST") return ExportDiagnostics();
            if (path == "/api/system/self-test" && method == "POST") return SelfTestApi();

            return HttpResponse.Error(404, "notFound", path);
        }

        // ================= state =================
        private HttpResponse StateResponse()
        {
            return HttpResponse.Json(BuildState());
        }

        private Dictionary<string, object> BuildState()
        {
            Store store = _b.Store;
            AppConfig cfg = store.Config;
            List<string> errors = cfg.Validate();
            Dictionary<string, object> engine = _b.Engine.StatusJson();

            List<object> targets = new List<object>();
            TargetRecord[] ts = store.Targets;
            for (int i = 0; i < ts.Length; i++) targets.Add(TargetJson(ts[i]));

            List<object> excludes = new List<object>();
            ExcludeRecord[] es = store.Excludes;
            int enabledExcludes = 0;
            for (int i = 0; i < es.Length; i++)
            {
                if (es[i].Enabled) enabledExcludes++;
                excludes.Add(ExcludeJson(es[i]));
            }

            int enabledTargets = 0;
            for (int i = 0; i < ts.Length; i++) if (ts[i].Enabled) enabledTargets++;

            List<AdapterInfo> adapters = Net.GetAdaptersForState(1000);
            Dictionary<string, object> mainGw = GatewayJson(cfg, Rules.GatewayMain, adapters);
            Dictionary<string, object> secGw = GatewayJson(cfg, Rules.GatewaySecondary, adapters);

            return J.Obj(
                "ok", true,
                "version", Program.Version,
                "serverTime", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                "config", cfg.ToJson(),
                "configErrors", StringList(errors),
                "configReady", errors.Count == 0,
                "engine", engine,
                "targets", targets,
                "excludes", excludes,
                "exclusionsPaused", store.ExclusionsPaused,
                "counts", J.Obj(
                    "targets", ts.Length,
                    "enabledTargets", enabledTargets,
                    "excludes", es.Length,
                    "enabledExcludes", enabledExcludes,
                    "routes", store.Routes.Length,
                    "domains", CountType(ts, "domain"),
                    "ips", CountType(ts, "ip"),
                    "processes", CountType(ts, "process")),
                "gateways", J.Obj("main", mainGw, "secondary", secGw),
                "routes", J.Obj(
                    "owned", store.Routes.Length,
                    "defaults", _b.Routes.DefaultRouteReport(),
                    "max", cfg.EngineMaxRoutes),
                "hosts", Hosts.GetStatus().ToJson(),
                "adapters", AdaptersJson(adapters),
                "system", SystemJson(),
                "backups", BackupsCached());
        }

        private static int CountType(TargetRecord[] ts, string type)
        {
            int n = 0;
            for (int i = 0; i < ts.Length; i++) if (ts[i].Type == type) n++;
            return n;
        }

        private Dictionary<string, object> GatewayJson(AppConfig cfg, string role, List<AdapterInfo> adapters)
        {
            string gw = cfg.GatewayIp(role);
            string nic = cfg.GatewayNic(role);
            AdapterInfo a = Net.FindAdapter(adapters, nic);
            if (a == null) a = Net.FindAdapterByGateway(adapters, gw);
            bool defaultRoute = false;
            List<Ipv4Route> defaults = Net.GetDefaultRoutes();
            for (int i = 0; i < defaults.Count; i++)
                if (string.Equals(Rules.UintToIp(defaults[i].NextHop), gw, StringComparison.OrdinalIgnoreCase)) defaultRoute = true;
            return J.Obj(
                "role", role,
                "gateway", gw,
                "nicName", nic,
                "configured", !string.IsNullOrEmpty(gw) && !string.IsNullOrEmpty(nic),
                "up", a != null && a.IsUp,
                "adapterName", a == null ? "" : a.Name,
                "ifIndex", a == null ? 0 : a.Index,
                "ipv4", a == null ? new List<object>() : new List<object>(a.Ipv4),
                "dns", a == null ? new List<object>() : new List<object>(a.Dns),
                "metric", cfg.GatewayMetric(role),
                "defaultRoute", defaultRoute);
        }

        private List<object> AdaptersJson()
        {
            return AdaptersJson(Net.GetAdapters());
        }

        private List<object> AdaptersJson(List<AdapterInfo> adapters)
        {
            AppConfig cfg = _b.Store.Config;
            AdapterInfo main = Net.FindAdapter(adapters, cfg.MainNicName);
            if (main == null) main = Net.FindAdapterByGateway(adapters, cfg.MainGateway);
            AdapterInfo sec = Net.FindAdapter(adapters, cfg.SecondaryNicName);
            if (sec == null) sec = Net.FindAdapterByGateway(adapters, cfg.SecondaryGateway);
            List<object> list = new List<object>();
            for (int i = 0; i < adapters.Count; i++)
            {
                Dictionary<string, object> d = adapters[i].ToJson();
                string role = "";
                if (main != null && adapters[i].Index == main.Index) role = "main";
                else if (sec != null && adapters[i].Index == sec.Index) role = "secondary";
                d["role"] = role;
                list.Add(d);
            }
            return list;
        }

        private Dictionary<string, object> TargetJson(TargetRecord t)
        {
            return J.Obj(
                "id", t.Id,
                "type", t.Type,
                "value", t.Value,
                "gateway", t.Gateway,
                "resolveMode", t.ResolveMode,
                "includeSubdomains", t.IncludeSubdomains,
                "useCustomDns", t.UseCustomDns,
                "enabled", t.Enabled,
                "processName", t.ProcessName,
                "processPath", t.ProcessPath,
                "note", t.Note,
                "source", t.Source,
                "createTime", t.CreateTime,
                "lastStatus", t.LastStatus,
                "lastUpdateTime", t.LastUpdateTime,
                "lastError", t.LastError,
                "lastResolvedIps", t.LastResolvedIps,
                "lastResolvedAt", t.LastResolvedAtUtc == 0 ? "" : new DateTime(t.LastResolvedAtUtc, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),
                "wildcard", t.Type == "domain" && t.Value.IndexOf('*') >= 0);
        }

        private Dictionary<string, object> ExcludeJson(ExcludeRecord e)
        {
            return J.Obj(
                "id", e.Id,
                "pattern", e.Pattern,
                "type", e.Type,
                "enabled", e.Enabled,
                "source", e.Source,
                "note", e.Note,
                "createTime", e.CreateTime,
                "lastStatus", e.LastStatus,
                "lastResolvedIps", e.LastResolvedIps,
                "lastApplyTime", e.LastApplyTime,
                "wildcard", e.Type == "domain" && e.Pattern.IndexOf('*') >= 0);
        }

        private Dictionary<string, object> SystemJson()
        {
            ServiceStatusInfo svc = Svc.Query();
            string svcState = svc.State;
            if (_b.RunMode == "standalone") svcState = "standalone";
            return J.Obj(
                "version", Program.Version,
                "runMode", _b.RunMode,
                "dataDir", AppPaths.DataDir,
                "installDir", AppPaths.InstallDir,
                "exePath", AppPaths.ExePath,
                "hostsPath", AppPaths.HostsFile,
                "logDir", AppPaths.LogDir,
                "backupDir", AppPaths.BackupDir,
                "configFile", AppPaths.ConfigFile,
                "port", _b.Port,
                "pid", System.Diagnostics.Process.GetCurrentProcess().Id,
                "startedAt", _b.StartedAt.ToString("yyyy-MM-dd HH:mm:ss"),
                "uptimeSeconds", (long)(DateTime.Now - _b.StartedAt).TotalSeconds,
                "elevated", Net.IsElevated(),
                "os", Environment.OSVersion.VersionString,
                "framework", Environment.Version.ToString(),
                "machine", Environment.MachineName,
                "user", Security.CurrentUserName(),
                "service", J.Obj(
                    "installed", svc.Installed,
                    "state", svcState,
                    "autoStart", svc.AutoStart,
                    "pid", svc.ProcessId),
                "processReconnect", _b.Store.Config.ProcessReconnect,
                "webDev", Environment.GetEnvironmentVariable("ROUTESPLIT_WEBDEV") == "1");
        }

        private List<object> BackupsCached()
        {
            if (_backupCache == null || (DateTime.Now - _backupAt).TotalSeconds > 30)
            {
                _backupCache = BackupService.List();
                _backupAt = DateTime.Now;
            }
            List<object> list = new List<object>();
            for (int i = 0; i < _backupCache.Count; i++) list.Add(_backupCache[i]);
            return list;
        }

        private static List<object> StringList(List<string> values)
        {
            List<object> list = new List<object>();
            for (int i = 0; i < values.Count; i++) list.Add(values[i]);
            return list;
        }

        // ================= config =================
        private HttpResponse SaveConfig(HttpRequest req)
        {
            HttpResponse error;
            Dictionary<string, object> body = ReadBody(req, out error);
            if (body == null) return error;
            Dictionary<string, object> patch = Json.Dict(body, "config");
            if (patch == null) patch = body;

            AppConfig before = _b.Store.Config;
            AppConfig current = before.Clone();
            if (patch.ContainsKey("mainGateway")) current.MainGateway = Json.Str(patch, "mainGateway", current.MainGateway);
            if (patch.ContainsKey("secondaryGateway")) current.SecondaryGateway = Json.Str(patch, "secondaryGateway", current.SecondaryGateway);
            if (patch.ContainsKey("mainNicName")) current.MainNicName = Json.Str(patch, "mainNicName", current.MainNicName);
            if (patch.ContainsKey("secondaryNicName")) current.SecondaryNicName = Json.Str(patch, "secondaryNicName", current.SecondaryNicName);
            if (patch.ContainsKey("mainGatewayMetric")) current.MainGatewayMetric = Json.Int(patch, "mainGatewayMetric", current.MainGatewayMetric);
            if (patch.ContainsKey("secondaryGatewayMetric")) current.SecondaryGatewayMetric = Json.Int(patch, "secondaryGatewayMetric", current.SecondaryGatewayMetric);
            if (patch.ContainsKey("customDns")) current.CustomDns = Json.Str(patch, "customDns", current.CustomDns);
            if (patch.ContainsKey("updateInterval")) current.UpdateInterval = Json.Int(patch, "updateInterval", current.UpdateInterval);
            if (patch.ContainsKey("language")) current.Language = Json.Str(patch, "language", current.Language);
            if (patch.ContainsKey("engineEnabled")) current.EngineEnabled = Json.Bool(patch, "engineEnabled", current.EngineEnabled);
            if (patch.ContainsKey("engineTtlSeconds")) current.EngineTtlSeconds = Json.Int(patch, "engineTtlSeconds", current.EngineTtlSeconds);
            if (patch.ContainsKey("engineMaxRoutes")) current.EngineMaxRoutes = Json.Int(patch, "engineMaxRoutes", current.EngineMaxRoutes);
            if (patch.ContainsKey("routeCheckInterval")) current.RouteCheckInterval = Json.Int(patch, "routeCheckInterval", current.RouteCheckInterval);
            if (patch.ContainsKey("enableHostsSync")) current.EnableHostsSync = Json.Bool(patch, "enableHostsSync", current.EnableHostsSync);
            if (patch.ContainsKey("processReconnect")) current.ProcessReconnect = Json.Bool(patch, "processReconnect", current.ProcessReconnect);
            if (patch.ContainsKey("failoverToMain")) current.FailoverToMain = Json.Bool(patch, "failoverToMain", current.FailoverToMain);
            if (patch.ContainsKey("autoFollowGateway")) current.AutoFollowGateway = Json.Bool(patch, "autoFollowGateway", current.AutoFollowGateway);
            if (patch.ContainsKey("secondaryProbeSeconds")) current.SecondaryProbeSeconds = Json.Int(patch, "secondaryProbeSeconds", current.SecondaryProbeSeconds);
            if (patch.ContainsKey("secondaryFailThreshold")) current.SecondaryFailThreshold = Json.Int(patch, "secondaryFailThreshold", current.SecondaryFailThreshold);
            if (patch.ContainsKey("secondaryRecoverThreshold")) current.SecondaryRecoverThreshold = Json.Int(patch, "secondaryRecoverThreshold", current.SecondaryRecoverThreshold);
            if (patch.ContainsKey("secondaryProbeDomain")) current.SecondaryProbeDomain = Json.Str(patch, "secondaryProbeDomain", current.SecondaryProbeDomain);
            if (patch.ContainsKey("secondaryProbeMode")) current.SecondaryProbeMode = Json.Str(patch, "secondaryProbeMode", current.SecondaryProbeMode);
            if (patch.ContainsKey("secondaryProbeTcpPort")) current.SecondaryProbeTcpPort = Json.Int(patch, "secondaryProbeTcpPort", current.SecondaryProbeTcpPort);
            if (patch.ContainsKey("liveRouteTtlSeconds")) current.LiveRouteTtlSeconds = Json.Int(patch, "liveRouteTtlSeconds", current.LiveRouteTtlSeconds);
            if (patch.ContainsKey("manageInterfaceMetric")) current.ManageInterfaceMetric = Json.Bool(patch, "manageInterfaceMetric", current.ManageInterfaceMetric);
            if (patch.ContainsKey("enableDetailedLogging")) current.EnableDetailedLogging = Json.Bool(patch, "enableDetailedLogging", current.EnableDetailedLogging);
            if (patch.ContainsKey("logRetentionDays")) current.LogRetentionDays = Json.Int(patch, "logRetentionDays", current.LogRetentionDays);
            if (patch.ContainsKey("autoBackup")) current.AutoBackup = Json.Bool(patch, "autoBackup", current.AutoBackup);
            if (patch.ContainsKey("backupInterval")) current.BackupInterval = Json.Int(patch, "backupInterval", current.BackupInterval);
            if (patch.ContainsKey("maxIpsPerDomain")) current.MaxIpsPerDomain = Json.Int(patch, "maxIpsPerDomain", current.MaxIpsPerDomain);
            if (patch.ContainsKey("enableIpv6")) current.EnableIpv6 = Json.Bool(patch, "enableIpv6", current.EnableIpv6);
            if (patch.ContainsKey("autoOpenUiAtLogon")) current.AutoOpenUiAtLogon = Json.Bool(patch, "autoOpenUiAtLogon", current.AutoOpenUiAtLogon);

            List<string> errors;
            if (!_b.Store.SaveConfig(current, out errors))
            {
                HttpResponse bad = HttpResponse.Json(J.Obj("ok", false, "error", "config.invalid", "errors", StringList(errors)));
                bad.Status = 400;
                return bad;
            }

            AppConfig saved = _b.Store.Config;
            bool wasRunning = _b.Engine.Running;
            bool topologyChanged = !SameTopology(before, saved);
            bool engineToggle = before.EngineEnabled != saved.EngineEnabled;
            bool policyChanged = before.EngineTtlSeconds != saved.EngineTtlSeconds
                || before.EngineMaxRoutes != saved.EngineMaxRoutes
                || before.RouteCheckInterval != saved.RouteCheckInterval
                || before.EnableHostsSync != saved.EnableHostsSync
                || before.ProcessReconnect != saved.ProcessReconnect
                || before.FailoverToMain != saved.FailoverToMain
                || before.AutoFollowGateway != saved.AutoFollowGateway
                || before.LiveRouteTtlSeconds != saved.LiveRouteTtlSeconds
                || before.MaxIpsPerDomain != saved.MaxIpsPerDomain;
            if (before.EnableDetailedLogging != saved.EnableDetailedLogging)
                Log.SetLevel(saved.EnableDetailedLogging ? "DEBUG" : "INFO");
            if (before.LogRetentionDays != saved.LogRetentionDays)
                Log.SetRetention(saved.LogRetentionDays);

            if (saved.EngineEnabled && !wasRunning) _b.Engine.Start();
            else if (!saved.EngineEnabled && wasRunning) _b.Engine.Stop();
            else if (wasRunning && (topologyChanged || engineToggle)) _b.Engine.OnConfigChanged();
            else if (wasRunning && policyChanged) _b.Engine.RequestApply("config");

            return HttpResponse.Json(J.Obj("ok", true, "config", saved.ToJson(), "errors", StringList(saved.Validate())));
        }

        private static bool SameTopology(AppConfig a, AppConfig b)
        {
            return string.Equals(a.MainGateway, b.MainGateway, StringComparison.OrdinalIgnoreCase)
                && string.Equals(a.SecondaryGateway, b.SecondaryGateway, StringComparison.OrdinalIgnoreCase)
                && string.Equals(a.MainNicName, b.MainNicName, StringComparison.OrdinalIgnoreCase)
                && string.Equals(a.SecondaryNicName, b.SecondaryNicName, StringComparison.OrdinalIgnoreCase)
                && string.Equals(a.CustomDns, b.CustomDns, StringComparison.OrdinalIgnoreCase)
                && a.MainGatewayMetric == b.MainGatewayMetric
                && a.SecondaryGatewayMetric == b.SecondaryGatewayMetric
                && a.ManageInterfaceMetric == b.ManageInterfaceMetric;
        }

        // ================= targets =================
        private HttpResponse TargetsResponse()
        {
            TargetRecord[] ts = _b.Store.Targets;
            List<object> list = new List<object>();
            for (int i = 0; i < ts.Length; i++) list.Add(TargetJson(ts[i]));
            return HttpResponse.Json(J.Obj("ok", true, "targets", list));
        }

        private HttpResponse AddTarget(HttpRequest req)
        {
            HttpResponse error;
            Dictionary<string, object> body = ReadBody(req, out error);
            if (body == null) return error;
            string code;
            TargetRecord t = TargetFromBody(body, out code);
            if (t == null) return HttpResponse.Error(400, code, code);
            string err;
            if (!_b.Store.AddTarget(t, out err)) return HttpResponse.Error(err == "target.duplicate" ? 409 : 400, err, err);
            _b.Engine.RequestApply("target-add");
            Log.Info("Api", "新增目标 " + t.Type + " " + t.Value + " -> " + t.Gateway);
            return HttpResponse.Json(J.Obj("ok", true, "target", TargetJson(_b.Store.FindTarget(t.Id) ?? t)));
        }

        private TargetRecord TargetFromBody(Dictionary<string, object> body, out string code)
        {
            code = null;
            Dictionary<string, object> t = Json.Dict(body, "target");
            if (t == null) t = body;
            TargetRecord r = new TargetRecord();
            r.Type = Json.Str(t, "type", "domain");
            r.Value = Json.Str(t, "value", "");
            r.Gateway = Json.Str(t, "gateway", Rules.GatewaySecondary);
            r.ResolveMode = Json.Str(t, "resolveMode", "Auto");
            r.IncludeSubdomains = Json.Bool(t, "includeSubdomains", false);
            r.UseCustomDns = Json.Bool(t, "useCustomDns", false);
            r.Enabled = Json.Bool(t, "enabled", true);
            r.Note = Json.Str(t, "note", "");
            r.ProcessName = Json.Str(t, "processName", "");
            r.ProcessPath = Json.Str(t, "processPath", "");
            r.Source = Json.Str(t, "source", "manual");
            return r;
        }

        private HttpResponse UpdateTarget(HttpRequest req, string idText)
        {
            int id;
            if (!int.TryParse(idText, out id)) return HttpResponse.Error(400, "badId", idText);
            HttpResponse error;
            Dictionary<string, object> body = ReadBody(req, out error);
            if (body == null) return error;
            Dictionary<string, object> patch = Json.Dict(body, "target");
            if (patch == null) patch = body;
            string err;
            if (!_b.Store.UpdateTarget(id, patch, out err))
                return HttpResponse.Error(err == "target.notFound" ? 404 : (err == "target.duplicate" ? 409 : 400), err, err);
            TargetRecord t = _b.Store.FindTarget(id);
            if (t != null && !t.Enabled)
            {
                _b.Routes.RemoveBySource("target:" + id);
                _b.Routes.RemoveBySource("target-live:" + id);
                _b.Routes.RemoveBySource("process:" + id);
            }
            _b.Engine.RequestApply("target-update");
            return HttpResponse.Json(J.Obj("ok", true, "target", t == null ? null : TargetJson(t)));
        }

        private HttpResponse DeleteTarget(string idText)
        {
            int id;
            if (!int.TryParse(idText, out id)) return HttpResponse.Error(400, "badId", idText);
            _b.Routes.RemoveBySource("target:" + id);
            _b.Routes.RemoveBySource("target-live:" + id);
            _b.Routes.RemoveBySource("process:" + id);
            if (!_b.Store.DeleteTarget(id)) return HttpResponse.Error(404, "target.notFound", idText);
            _b.Engine.RequestApply("target-delete");
            return HttpResponse.Json(J.Obj("ok", true));
        }

        private HttpResponse ImportTargets(HttpRequest req)
        {
            HttpResponse error;
            Dictionary<string, object> body = ReadBody(req, out error);
            if (body == null) return error;
            string gateway = Rules.NormalizeGateway(Json.Str(body, "gateway", ""), Rules.GatewaySecondary);
            int added = 0, skipped = 0;
            List<string> invalid = new List<string>();

            List<object> items = Json.List(body, "items");
            if (items.Count > 0)
            {
                for (int i = 0; i < items.Count; i++)
                {
                    Dictionary<string, object> d = Json.AsDict(items[i]);
                    if (d == null) { invalid.Add(Convert.ToString(items[i])); continue; }
                    string code;
                    TargetRecord t = TargetFromBody(d, out code);
                    if (string.IsNullOrEmpty(t.Gateway)) t.Gateway = gateway;
                    string err;
                    if (_b.Store.AddTarget(t, out err)) added++;
                    else if (err == "target.duplicate") skipped++;
                    else invalid.Add(t.Value + " (" + err + ")");
                }
            }
            else
            {
                string text = Json.Str(body, "text", "");
                ImportResult parsed = Imports.Parse(text, gateway);
                for (int i = 0; i < parsed.Items.Count; i++)
                {
                    ImportItem item = parsed.Items[i];
                    TargetRecord t = new TargetRecord();
                    t.Type = item.Type;
                    t.Value = item.Value;
                    t.Gateway = item.Gateway;
                    t.Enabled = item.Enabled;
                    t.Source = "import";
                    if (item.Type == "process") t.ProcessPath = item.Value;
                    string err;
                    if (_b.Store.AddTarget(t, out err)) added++;
                    else if (err == "target.duplicate") skipped++;
                    else invalid.Add(item.Value + " (" + err + ")");
                }
                invalid.AddRange(parsed.Invalid);
            }
            if (added > 0) _b.Engine.RequestApply("target-import");
            return HttpResponse.Json(J.Obj("ok", true, "added", added, "skipped", skipped, "invalid", StringList(invalid)));
        }

        // ================= excludes =================
        private HttpResponse ExcludesResponse()
        {
            ExcludeRecord[] es = _b.Store.Excludes;
            List<object> list = new List<object>();
            for (int i = 0; i < es.Length; i++) list.Add(ExcludeJson(es[i]));
            return HttpResponse.Json(J.Obj("ok", true, "excludes", list, "paused", _b.Store.ExclusionsPaused));
        }

        private HttpResponse AddExclude(HttpRequest req)
        {
            HttpResponse error;
            Dictionary<string, object> body = ReadBody(req, out error);
            if (body == null) return error;
            Dictionary<string, object> e = Json.Dict(body, "exclude");
            if (e == null) e = body;
            ExcludeRecord rec = new ExcludeRecord();
            rec.Pattern = Json.Str(e, "pattern", Json.Str(e, "domain", ""));
            rec.Note = Json.Str(e, "note", "");
            rec.Enabled = Json.Bool(e, "enabled", true);
            rec.Source = "manual";
            string err;
            if (!_b.Store.AddExclude(rec, out err)) return HttpResponse.Error(err == "exclude.duplicate" ? 409 : 400, err, err);
            _b.Store.ExclusionsPaused = false;
            _b.Engine.RequestApply("exclude-add");
            return HttpResponse.Json(J.Obj("ok", true, "exclude", ExcludeJson(rec)));
        }

        private HttpResponse ToggleExclude(HttpRequest req, string idText)
        {
            int id;
            if (!int.TryParse(idText, out id)) return HttpResponse.Error(400, "badId", idText);
            HttpResponse error;
            Dictionary<string, object> body = ReadBody(req, out error);
            if (body == null) return error;
            bool enabled = Json.Bool(body, "enabled", true);
            if (!_b.Store.SetExcludeEnabled(id, enabled)) return HttpResponse.Error(404, "exclude.notFound", idText);
            if (!enabled) _b.Routes.RemoveBySource("exclude:" + id);
            _b.Engine.RequestApply("exclude-toggle");
            return HttpResponse.Json(J.Obj("ok", true));
        }

        private HttpResponse DeleteExclude(string idText)
        {
            int id;
            if (!int.TryParse(idText, out id)) return HttpResponse.Error(400, "badId", idText);
            _b.Routes.RemoveBySource("exclude:" + id);
            if (!_b.Store.DeleteExclude(id)) return HttpResponse.Error(404, "exclude.notFound", idText);
            _b.Engine.RequestApply("exclude-delete");
            return HttpResponse.Json(J.Obj("ok", true));
        }

        private HttpResponse ImportExcludes(HttpRequest req)
        {
            HttpResponse error;
            Dictionary<string, object> body = ReadBody(req, out error);
            if (body == null) return error;
            string text = Json.Str(body, "text", "");
            string source = "import";
            int added = 0, skipped = 0;
            List<string> invalid = new List<string>();

            ImportResult parsed = Imports.Parse(text, Rules.GatewaySecondary);
            for (int i = 0; i < parsed.Items.Count; i++)
            {
                ImportItem item = parsed.Items[i];
                if (item.Type == "process") { invalid.Add(item.Value + " (process)"); continue; }
                ExcludeRecord rec = new ExcludeRecord();
                rec.Pattern = item.Value;
                rec.Type = item.Type;
                rec.Enabled = item.Enabled;
                rec.Source = source;
                string err;
                if (_b.Store.AddExclude(rec, out err)) added++;
                else if (err == "exclude.duplicate") skipped++;
                else invalid.Add(item.Value + " (" + err + ")");
            }
            invalid.AddRange(parsed.Invalid);
            _b.Store.ExclusionsPaused = false;
            _b.Engine.RequestApply("exclude-import");
            return HttpResponse.Json(J.Obj("ok", true, "added", added, "skipped", skipped, "invalid", StringList(invalid)));
        }

        private HttpResponse ApplyExcludes()
        {
            _b.Store.ExclusionsPaused = false;
            _b.Engine.RequestApply("exclude-apply");
            return HttpResponse.Json(J.Obj("ok", true, "accepted", true));
        }

        private HttpResponse ClearExcludes()
        {
            int removed = _b.Routes.RemoveBySource("exclude");
            string err;
            Hosts.Clear(out err);
            _b.Store.ExclusionsPaused = true;
            ExcludeRecord[] es = _b.Store.Excludes;
            for (int i = 0; i < es.Length; i++) _b.Store.UpdateExcludeStatus(es[i].Id, "Paused", null);
            Log.Info("Exclude", "已清除排除路由 " + removed + " 条，排除规则进入暂停状态");
            return HttpResponse.Json(J.Obj("ok", true, "removed", removed, "paused", true));
        }

        // ================= routes =================
        private HttpResponse RoutesResponse()
        {
            return HttpResponse.Json(J.Obj("ok", true, "routes", RoutesJson()));
        }

        private Dictionary<string, object> RoutesJson()
        {
            List<Ipv4Route> table = Net.GetRoutes();
            HashSet<string> present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < table.Count; i++)
            {
                present.Add(table[i].Prefix + "|" + table[i].NextHopText + "|" + table[i].IfIndex);
            }
            List<object> owned = new List<object>();
            OwnedRouteRecord[] rs = _b.Store.Routes;
            DateTime now = DateTime.UtcNow;
            for (int i = 0; i < rs.Length; i++)
            {
                OwnedRouteRecord r = rs[i];
                bool ok = present.Contains(r.Prefix + "|" + r.Gateway + "|" + r.IfIndex);
                double age = r.LastSeenUtc == 0 ? 0 : (now - new DateTime(r.LastSeenUtc, DateTimeKind.Utc)).TotalSeconds;
                owned.Add(J.Obj(
                    "prefix", r.Prefix,
                    "destination", r.Destination,
                    "prefixLength", r.PrefixLength,
                    "gateway", r.Gateway,
                    "ifIndex", r.IfIndex,
                    "nicName", r.NicName,
                    "metric", r.Metric,
                    "source", r.Source,
                    "label", r.Label,
                    "addedAt", r.AddedAt,
                    "lastSeen", r.LastSeenUtc == 0 ? "" : new DateTime(r.LastSeenUtc, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),
                    "ageSeconds", (long)age,
                    "hits", r.Hits,
                    "present", ok));
            }
            return J.Obj(
                "owned", owned,
                "defaults", _b.Routes.DefaultRouteReport(),
                "count", rs.Length,
                "max", _b.Store.Config.EngineMaxRoutes);
        }

        private HttpResponse ClearRoutes()
        {
            int n = _b.Routes.RemoveAllOwned();
            _b.Engine.RequestApply("routes-clear");
            return HttpResponse.Json(J.Obj("ok", true, "removed", n));
        }

        private HttpResponse DeleteRoute(HttpRequest req)
        {
            HttpResponse error;
            Dictionary<string, object> body = ReadBody(req, out error);
            if (body == null) return error;
            string prefix = Json.Str(body, "prefix", "");
            string gateway = Json.Str(body, "gateway", "");
            int ifIndex = Json.Int(body, "ifIndex", 0);
            OwnedRouteRecord rec = _b.Store.FindRoute(prefix, gateway, ifIndex);
            if (rec == null) return HttpResponse.Error(404, "route.notFound", prefix);
            _b.Routes.RemoveOwned(rec);
            return HttpResponse.Json(J.Obj("ok", true));
        }

        // ================= engine =================
        private HttpResponse EngineStart()
        {
            AppConfig cfg = _b.Store.Config;
            List<string> errors = cfg.Validate();
            if (errors.Count > 0)
                return HttpResponse.Json(J.Obj("ok", false, "error", "config.invalid", "errors", StringList(errors)));
            if (!cfg.EngineEnabled)
            {
                cfg.EngineEnabled = true;
                List<string> saveErrors;
                _b.Store.SaveConfig(cfg, out saveErrors);
            }
            if (!_b.Engine.Running) _b.Engine.Start();
            return HttpResponse.Json(J.Obj("ok", true, "engine", _b.Engine.StatusJson()));
        }

        private HttpResponse EngineStop()
        {
            AppConfig cfg = _b.Store.Config.Clone();
            cfg.EngineEnabled = false;
            List<string> errors;
            _b.Store.SaveConfig(cfg, out errors);
            _b.Engine.Stop();
            return HttpResponse.Json(J.Obj("ok", true, "engine", _b.Engine.StatusJson()));
        }

        private HttpResponse EngineRestart()
        {
            _b.Engine.Stop();
            _b.Engine.Start();
            return HttpResponse.Json(J.Obj("ok", true, "engine", _b.Engine.StatusJson()));
        }

        // ================= logs =================
        private HttpResponse Logs(HttpRequest req)
        {
            long after = 0;
            string a = req.QueryValue("after");
            if (!string.IsNullOrEmpty(a)) long.TryParse(a, out after);
            int limit = 300;
            string l = req.QueryValue("limit");
            if (!string.IsNullOrEmpty(l)) int.TryParse(l, out limit);
            if (limit <= 0 || limit > 2000) limit = 300;
            string level = req.QueryValue("level");
            string q = req.QueryValue("q");
            List<LogEntry> entries = Log.Snapshot(after, level, q, limit);
            List<object> list = new List<object>();
            for (int i = 0; i < entries.Count; i++) list.Add(entries[i].ToJson());
            return HttpResponse.Json(J.Obj("ok", true, "entries", list, "lastId", Log.LastId));
        }

        private HttpResponse LogArchives()
        {
            return HttpResponse.Json(J.Obj("ok", true, "files", Log.Archives(60)));
        }

        private HttpResponse LogArchive(HttpRequest req)
        {
            string name = req.QueryValue("name");
            string error;
            string text = Log.ReadArchiveTail(name, 1000, out error);
            if (text == null)
            {
                HttpResponse bad = HttpResponse.Json(J.Obj("ok", false, "error", "logs.archive.invalid", "detail", error));
                bad.Status = 400;
                return bad;
            }
            return HttpResponse.Json(J.Obj("ok", true, "name", name, "text", text));
        }

        private HttpResponse ClearLogs(HttpRequest req)
        {
            HttpResponse error;
            Dictionary<string, object> body = ReadBody(req, out error);
            if (body == null) body = J.Obj();
            string mode = Json.Str(body, "mode", "ring");
            if (mode == "ring" || mode == "both") Log.ClearRing();
            if (mode == "file" || mode == "both") Log.ClearTodayFile();
            return HttpResponse.Json(J.Obj("ok", true));
        }

        private HttpResponse ExportLogs(HttpRequest req)
        {
            HttpResponse error;
            Dictionary<string, object> body = ReadBody(req, out error);
            if (body == null) body = J.Obj();
            string level = Json.Str(body, "level", "");
            string q = Json.Str(body, "q", "");
            List<LogEntry> entries = Log.Snapshot(0, level, q, 4000);
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < entries.Count; i++)
            {
                sb.Append(entries[i].Time).Append(" | ").Append(entries[i].Level).Append(" | ")
                  .Append(entries[i].Category).Append(" | ").Append(entries[i].Message).Append("\r\n");
            }
            HttpResponse r = new HttpResponse();
            r.ContentType = "text/plain; charset=utf-8";
            byte[] content = Encoding.UTF8.GetBytes(sb.ToString());
            byte[] all = new byte[3 + content.Length];
            all[0] = 0xEF; all[1] = 0xBB; all[2] = 0xBF;
            Array.Copy(content, 0, all, 3, content.Length);
            r.Body = all;
            r.DownloadName = "RouteSplit-log-" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt";
            return r;
        }

        // ================= system =================
        private HttpResponse Processes(HttpRequest req)
        {
            bool all = req.QueryValue("all") == "1";
            List<ProcessDetail> procs = Net.GetProcesses(all);
            List<object> list = new List<object>();
            int limit = Math.Min(procs.Count, 600);
            for (int i = 0; i < limit; i++) list.Add(procs[i].ToJson());
            return HttpResponse.Json(J.Obj("ok", true, "processes", list, "count", procs.Count));
        }

        private HttpResponse UninstallApi(HttpRequest req)
        {
            if (!Svc.Query().Installed)
                return HttpResponse.Error(404, "service.notInstalled", "后台服务未安装");
            HttpResponse error;
            Dictionary<string, object> body = ReadBody(req, out error);
            if (body == null) body = new Dictionary<string, object>();
            bool removeData = Json.Bool(body, "removeData", false);
            string spawnError;
            if (!Installer.SpawnUninstall(removeData, out spawnError))
                return HttpResponse.Error(500, "uninstall.failed", spawnError);
            Log.Info("System", "已启动一键卸载，removeData=" + removeData);
            return HttpResponse.Json(J.Obj("ok", true, "accepted", true));
        }

        private HttpResponse CreateBackup()
        {
            string path = BackupService.Create(_b.Store);
            _backupCache = null;
            return HttpResponse.Json(J.Obj("ok", true, "path", path));
        }

        private HttpResponse WriteBackups()
        {
            _backupCache = BackupService.List();
            _backupAt = DateTime.Now;
            List<object> list = new List<object>();
            for (int i = 0; i < _backupCache.Count; i++) list.Add(_backupCache[i]);
            return HttpResponse.Json(J.Obj("ok", true, "backups", list));
        }

        private HttpResponse RestoreBackup(HttpRequest req)
        {
            HttpResponse error;
            Dictionary<string, object> body = ReadBody(req, out error);
            if (body == null) return error;
            string name = Json.Str(body, "name", Json.Str(body, "path", ""));
            if (string.IsNullOrEmpty(name)) return HttpResponse.Error(400, "backup.nameRequired", "name");
            _b.Engine.Stop();
            string err;
            if (!BackupService.Restore(name, _b.Store, out err)) return HttpResponse.Error(400, err, err);
            string hostsError;
            Hosts.Clear(out hostsError);
            if (_b.Store.Config.EngineEnabled) _b.Engine.Start();
            _backupCache = null;
            return HttpResponse.Json(J.Obj("ok", true));
        }

        private HttpResponse RestoreRoutes()
        {
            _b.Engine.Stop();
            int removed = _b.Routes.RemoveAllOwned();
            string summary;
            _b.Routes.RestoreInterfaceMetrics(out summary);
            string hostsError;
            Hosts.Clear(out hostsError);
            AppConfig cfg = _b.Store.Config.Clone();
            cfg.EngineEnabled = false;
            List<string> errors;
            _b.Store.SaveConfig(cfg, out errors);
            Log.Info("System", "恢复默认路由: 清理 " + removed + " 条，接口跃点还原 " + summary);
            return HttpResponse.Json(J.Obj("ok", true, "removed", removed, "metrics", summary));
        }

        private HttpResponse RestoreMetrics()
        {
            string summary;
            bool ok = _b.Routes.RestoreInterfaceMetrics(out summary);
            return HttpResponse.Json(J.Obj("ok", ok, "summary", summary));
        }

        private HttpResponse FactoryReset(HttpRequest req)
        {
            HttpResponse error;
            Dictionary<string, object> body = ReadBody(req, out error);
            if (body == null) return error;
            string confirm = Json.Str(body, "confirm", "");
            if (!string.Equals(confirm, "RESET", StringComparison.OrdinalIgnoreCase))
                return HttpResponse.Error(400, "confirm.required", "send {\"confirm\":\"RESET\"}");
            _b.Engine.Stop();
            _b.Routes.RemoveAllOwned();
            string summary;
            _b.Routes.RestoreInterfaceMetrics(out summary);
            string hostsError;
            Hosts.Clear(out hostsError);
            _b.Store.ResetAll();
            Log.Warn("System", "已执行恢复出厂设置");
            return HttpResponse.Json(J.Obj("ok", true, "metrics", summary));
        }

        private HttpResponse Diag()
        {
            Dictionary<string, object> d = BuildDiagnostics();
            return HttpResponse.Json(d);
        }

        private Dictionary<string, object> BuildDiagnostics()
        {
            List<string> configErrors = _b.Store.Config.Validate();
            Dictionary<string, object> routes = RoutesJson();
            List<object> targets = new List<object>();
            TargetRecord[] targetRows = _b.Store.Targets;
            for (int i = 0; i < targetRows.Length; i++) targets.Add(TargetJson(targetRows[i]));
            List<object> excludes = new List<object>();
            ExcludeRecord[] excludeRows = _b.Store.Excludes;
            for (int i = 0; i < excludeRows.Length; i++) excludes.Add(ExcludeJson(excludeRows[i]));
            return J.Obj(
                "ok", true,
                "version", Program.Version,
                "channel", Program.Channel,
                "exportedAt", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                "etwSelfTest", SafeEtwSelfTest(),
                "etwDiagnostics", _b.Engine.StatusJson()["etwDiagnostics"],
                "engine", _b.Engine.StatusJson(),
                "config", _b.Store.Config.ToJson(),
                "configErrors", StringList(configErrors),
                "hosts", Hosts.GetStatus().ToJson(),
                "adapters", AdaptersJson(),
                "targets", targets,
                "excludes", excludes,
                "routes", routes,
                "service", Svc.Query().State,
                "dataDir", AppPaths.DataDir,
                "hostsPath", AppPaths.HostsFile);
        }

        private HttpResponse ExportDiagnostics()
        {
            try
            {
                string dir = Path.Combine(AppPaths.DataDir, "diagnostics");
                Directory.CreateDirectory(dir);
                string name = "diag-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".json";
                string path = Path.Combine(dir, name);
                FileIO.WriteAtomic(path, Json.Pretty(BuildDiagnostics()));
                Log.Info("System", "诊断信息已导出: " + path);
                return HttpResponse.Json(J.Obj("ok", true, "path", path, "name", name));
            }
            catch (Exception ex)
            {
                return HttpResponse.Error(500, "diagnostics.failed", ex.Message);
            }
        }

        private static string SafeEtwSelfTest()
        {
            try { return DnsEtwWatcher.SelfTest(); }
            catch (Exception ex) { return ex.GetType().Name + ": " + ex.Message; }
        }

        private HttpResponse SelfTestApi()
        {
            string path = Path.Combine(Path.GetTempPath(), "RouteSplit-selftest-" + DateTime.Now.ToString("HHmmss") + ".txt");
            int rc;
            try { rc = SelfTest.Run(path); }
            catch (Exception ex) { return HttpResponse.Error(500, "selftest.failed", ex.Message); }
            string text = FileIO.ReadTextOrNull(path) ?? "";
            FileIO.TryDelete(path);
            return HttpResponse.Json(J.Obj("ok", rc == 0, "exitCode", rc, "report", text));
        }

        // ================= helpers =================
        private Dictionary<string, object> ReadBody(HttpRequest req, out HttpResponse error)
        {
            error = null;
            if (string.IsNullOrEmpty(req.Body)) return J.Obj();
            string ct = req.Header("Content-Type");
            if (!string.IsNullOrEmpty(ct) && ct.IndexOf("application/json", StringComparison.OrdinalIgnoreCase) < 0)
            {
                error = HttpResponse.Error(415, "contentType", ct);
                return null;
            }
            try
            {
                object o = Json.Parse(req.Body);
                Dictionary<string, object> d = Json.AsDict(o);
                if (d == null) { error = HttpResponse.Error(400, "body.notObject", "body must be a JSON object"); return null; }
                return d;
            }
            catch (Exception ex)
            {
                Log.Debug("Api", "body.badJson len=" + (req.Body == null ? 0 : req.Body.Length) + ": " + ex.Message);
                error = HttpResponse.Error(400, "body.badJson", ex.Message);
                return null;
            }
        }
    }
}
