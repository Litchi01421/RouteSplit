using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;

namespace RouteSplit.V4
{
    public sealed class TargetRecord
    {
        public int Id;
        public string Type = "domain";       // domain | ip | process
        public string Value = "";
        public string Gateway = Rules.GatewaySecondary;
        public string ResolveMode = "Auto";  // Auto | Main | Secondary
        public bool IncludeSubdomains;
        public bool UseCustomDns;
        public bool Enabled = true;
        public string ProcessName = "";
        public string ProcessPath = "";
        public string Note = "";
        public string Source = "manual";
        public string CreateTime = "";
        public string LastStatus = "Pending";
        public string LastUpdateTime = "";
        public string LastError = "";
        public string LastResolvedIps = "";
        public long LastResolvedAtUtc;

        public Dictionary<string, object> ToJson()
        {
            return J.Obj(
                "id", Id,
                "type", Type,
                "value", Value,
                "gateway", Gateway,
                "resolveMode", ResolveMode,
                "includeSubdomains", IncludeSubdomains,
                "useCustomDns", UseCustomDns,
                "enabled", Enabled,
                "processName", ProcessName,
                "processPath", ProcessPath,
                "note", Note,
                "source", Source,
                "createTime", CreateTime,
                "lastStatus", LastStatus,
                "lastUpdateTime", LastUpdateTime,
                "lastError", LastError,
                "lastResolvedIps", LastResolvedIps,
                "lastResolvedAt", LastResolvedAtUtc == 0 ? "" : new DateTime(LastResolvedAtUtc, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"));
        }

        public TargetRecord Clone()
        {
            TargetRecord t = (TargetRecord)MemberwiseClone();
            return t;
        }

        public static TargetRecord FromJson(Dictionary<string, object> d)
        {
            TargetRecord t = new TargetRecord();
            if (d == null) return t;
            t.Id = Json.Int(d, "id", 0);
            t.Type = (Json.Str(d, "type", "domain") ?? "domain").Trim().ToLowerInvariant();
            t.Value = Json.Str(d, "value", "") ?? "";
            t.Gateway = Rules.NormalizeGateway(Json.Str(d, "gateway", Json.Str(d, "resolveGateway", "")), Rules.GatewaySecondary);
            t.ResolveMode = Rules.NormalizeResolveMode(Json.Str(d, "resolveMode", ""), "Auto");
            t.IncludeSubdomains = Json.Bool(d, "includeSubdomains", false);
            t.UseCustomDns = Json.Bool(d, "useCustomDns", false);
            t.Enabled = Json.Bool(d, "enabled", true);
            t.ProcessName = Json.Str(d, "processName", "") ?? "";
            t.ProcessPath = Json.Str(d, "processPath", "") ?? "";
            t.Note = Json.Str(d, "note", "") ?? "";
            t.Source = Json.Str(d, "source", "manual") ?? "manual";
            t.CreateTime = Json.Str(d, "createTime", "") ?? "";
            t.LastStatus = Json.Str(d, "lastStatus", "Pending") ?? "Pending";
            t.LastUpdateTime = Json.Str(d, "lastUpdateTime", "") ?? "";
            t.LastError = Json.Str(d, "lastError", "") ?? "";
            t.LastResolvedIps = Json.Str(d, "lastResolvedIps", "") ?? "";
            string at = Json.Str(d, "lastResolvedAt", "");
            if (!string.IsNullOrEmpty(at))
            {
                DateTime dt;
                if (DateTime.TryParse(at, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
                    t.LastResolvedAtUtc = dt.ToUniversalTime().Ticks;
            }
            return t;
        }
    }

    public sealed class ExcludeRecord
    {
        public int Id;
        public string Pattern = "";
        public string Type = "domain"; // domain | ip
        public bool Enabled = true;
        public string Source = "manual";
        public string Note = "";
        public string CreateTime = "";
        public string LastStatus = "Pending";
        public string LastResolvedIps = "";
        public string LastApplyTime = "";

        public Dictionary<string, object> ToJson()
        {
            return J.Obj(
                "id", Id,
                "pattern", Pattern,
                "type", Type,
                "enabled", Enabled,
                "source", Source,
                "note", Note,
                "createTime", CreateTime,
                "lastStatus", LastStatus,
                "lastResolvedIps", LastResolvedIps,
                "lastApplyTime", LastApplyTime);
        }

        public ExcludeRecord Clone()
        {
            return (ExcludeRecord)MemberwiseClone();
        }

        public static ExcludeRecord FromJson(Dictionary<string, object> d)
        {
            ExcludeRecord e = new ExcludeRecord();
            if (d == null) return e;
            e.Id = Json.Int(d, "id", 0);
            e.Pattern = Json.Str(d, "pattern", Json.Str(d, "domain", "")) ?? "";
            e.Type = (Json.Str(d, "type", "domain") ?? "domain").Trim().ToLowerInvariant();
            e.Enabled = Json.Bool(d, "enabled", true);
            e.Source = Json.Str(d, "source", "manual") ?? "manual";
            e.Note = Json.Str(d, "note", "") ?? "";
            e.CreateTime = Json.Str(d, "createTime", "") ?? "";
            e.LastStatus = Json.Str(d, "lastStatus", "Pending") ?? "Pending";
            e.LastResolvedIps = Json.Str(d, "lastResolvedIps", "") ?? "";
            e.LastApplyTime = Json.Str(d, "lastApplyTime", "") ?? "";
            return e;
        }
    }

    public sealed class OwnedRouteRecord
    {
        public string Prefix = "";        // "1.2.3.4/32"
        public string Destination = "";   // "1.2.3.4"
        public int PrefixLength = 32;
        public string Gateway = "";
        public int IfIndex;
        public string NicName = "";
        public int Metric;
        public string Source = "";        // target:1 | exclude | process:2 | dns | manual
        public string Label = "";
        public string AddedAt = "";
        public long LastSeenUtc;
        public long Hits;

        public string Key { get { return Prefix + "|" + Gateway + "|" + IfIndex; } }

        public Dictionary<string, object> ToJson()
        {
            return J.Obj(
                "prefix", Prefix,
                "destination", Destination,
                "prefixLength", PrefixLength,
                "gateway", Gateway,
                "ifIndex", IfIndex,
                "nicName", NicName,
                "metric", Metric,
                "source", Source,
                "label", Label,
                "addedAt", AddedAt,
                "lastSeenUtc", LastSeenUtc,
                "hits", Hits);
        }

        public static OwnedRouteRecord FromJson(Dictionary<string, object> d)
        {
            OwnedRouteRecord r = new OwnedRouteRecord();
            if (d == null) return r;
            r.Prefix = Json.Str(d, "prefix", "") ?? "";
            r.Destination = Json.Str(d, "destination", "") ?? "";
            r.PrefixLength = Json.Int(d, "prefixLength", 32);
            r.Gateway = Json.Str(d, "gateway", "") ?? "";
            r.IfIndex = Json.Int(d, "ifIndex", 0);
            r.NicName = Json.Str(d, "nicName", "") ?? "";
            r.Metric = Json.Int(d, "metric", 15);
            r.Source = Json.Str(d, "source", "") ?? "";
            r.Label = Json.Str(d, "label", "") ?? "";
            r.AddedAt = Json.Str(d, "addedAt", "") ?? "";
            r.LastSeenUtc = Json.Long(d, "lastSeenUtc", 0);
            r.Hits = Json.Long(d, "hits", 0);
            if (string.IsNullOrEmpty(r.Destination) && !string.IsNullOrEmpty(r.Prefix))
            {
                int slash = r.Prefix.IndexOf('/');
                r.Destination = slash > 0 ? r.Prefix.Substring(0, slash) : r.Prefix;
            }
            return r;
        }
    }

    /// <summary>
    /// Single owner of all persisted data. Reads are lock-free snapshots; writes are
    /// serialized by a lock and published atomically. The privileged engine is the
    /// only writer in normal operation.
    /// </summary>
    public sealed class Store
    {
        private readonly object _writeLock = new object();
        private readonly object _routeLock = new object();

        private AppConfig _config = AppConfig.Defaults();
        private TargetRecord[] _targets = new TargetRecord[0];
        private ExcludeRecord[] _excludes = new ExcludeRecord[0];
        private List<OwnedRouteRecord> _routes = new List<OwnedRouteRecord>();
        private Dictionary<string, object> _state = new Dictionary<string, object>(StringComparer.Ordinal);

        private bool _routesDirty;
        private bool _targetsDirty;
        private bool _excludesDirty;
        private Timer _flushTimer;
        private volatile bool _stopped;

        public readonly List<string> LoadWarnings = new List<string>();

        public event Action ConfigChanged;

        public Store()
        {
        }

        public AppConfig Config { get { return _config; } }
        public TargetRecord[] Targets { get { return _targets; } }
        public ExcludeRecord[] Excludes { get { return _excludes; } }
        public Dictionary<string, object> State { get { return _state; } }

        /// <summary>When true the engine removes/keeps out of exclusion routes until "apply" resumes it.</summary>
        public bool ExclusionsPaused
        {
            get { return Json.Bool(_state, "exclusionsPaused", false); }
            set
            {
                _state["exclusionsPaused"] = value;
                SaveState();
            }
        }

        public OwnedRouteRecord[] Routes
        {
            get
            {
                lock (_routeLock) { return _routes.ToArray(); }
            }
        }

        public void Load()
        {
            AppPaths.EnsureDataLayout();
            LoadConfig();
            LoadTargets();
            LoadExcludes();
            LoadRoutes();
            LoadState();
            _flushTimer = new Timer(FlushTimerTick, null, 1500, 1500);
        }

        public void Stop()
        {
            _stopped = true;
            if (_flushTimer != null) _flushTimer.Dispose();
            FlushAll();
            Log.Shutdown();
        }

        /// <summary>Stops the background debounce writer without touching the log writer.</summary>
        public void StopTimer()
        {
            _stopped = true;
            if (_flushTimer != null)
            {
                try { _flushTimer.Dispose(); } catch { }
                _flushTimer = null;
            }
        }

        // ---------------- config ----------------
        private void LoadConfig()
        {
            if (!File.Exists(AppPaths.ConfigFile))
            {
                _config = AppConfig.Defaults();
                _config.Save(AppPaths.ConfigFile);
                return;
            }
            _config = AppConfig.Load(AppPaths.ConfigFile);
        }

        public bool SaveConfig(AppConfig cfg, out List<string> errors)
        {
            errors = cfg.Validate();
            if (errors.Count > 0) return false;
            cfg.Normalize();
            FileIO.BackupFile(AppPaths.ConfigFile, ".bak");
            FileIO.WriteAtomic(AppPaths.ConfigFile, Json.Pretty(cfg.ToJson()));
            _config = cfg;
            Log.Info("Config", "配置已保存: 主网关=" + cfg.MainGateway + " 次网关=" + cfg.SecondaryGateway
                + " 主网卡=" + cfg.MainNicName + " 次网卡=" + cfg.SecondaryNicName);
            Action h = ConfigChanged;
            if (h != null) h();
            return true;
        }

        // ---------------- targets ----------------
        private void LoadTargets()
        {
            string text = FileIO.ReadTextOrNull(AppPaths.TargetsFile);
            List<TargetRecord> list = new List<TargetRecord>();
            if (text != null)
            {
                try
                {
                    Dictionary<string, object> root = Json.AsDict(Json.Parse(text));
                    List<object> arr = Json.List(root, "targets");
                    for (int i = 0; i < arr.Count; i++)
                    {
                        TargetRecord t = TargetRecord.FromJson(Json.AsDict(arr[i]));
                        if (t.Id <= 0 || string.IsNullOrEmpty(t.Value)) continue;
                        list.Add(t);
                    }
                }
                catch (Exception ex)
                {
                    LoadWarnings.Add("targets.json 解析失败: " + ex.Message);
                    FileIO.BackupFile(AppPaths.TargetsFile, ".corrupt." + FileIO.CompactStamp());
                }
            }
            _targets = list.ToArray();
            NormalizeLoadedTargets();
        }

        private void NormalizeLoadedTargets()
        {
            List<TargetRecord> outList = new List<TargetRecord>();
            for (int i = 0; i < _targets.Length; i++)
            {
                TargetRecord t = _targets[i];
                string error;
                TargetRecord n = t.Clone();
                if (!NormalizeTarget(n, out error))
                {
                    LoadWarnings.Add("目标 #" + t.Id + " 无效(" + error + "): " + t.Value);
                    continue;
                }
                if (outList.Exists(delegate(TargetRecord x) { return SameTarget(x, n); }))
                {
                    LoadWarnings.Add("目标 #" + t.Id + " 重复: " + t.Value);
                    continue;
                }
                outList.Add(n);
            }
            _targets = outList.ToArray();
        }

        private static bool SameTarget(TargetRecord a, TargetRecord b)
        {
            return string.Equals(a.Type, b.Type, StringComparison.OrdinalIgnoreCase)
                && string.Equals(a.Value, b.Value, StringComparison.OrdinalIgnoreCase);
        }

        public TargetRecord FindTarget(int id)
        {
            TargetRecord[] snapshot = _targets;
            for (int i = 0; i < snapshot.Length; i++) if (snapshot[i].Id == id) return snapshot[i];
            return null;
        }

        public bool AddTarget(TargetRecord t, out string error)
        {
            error = null;
            if (!NormalizeTarget(t, out error)) return false;
            lock (_writeLock)
            {
                for (int i = 0; i < _targets.Length; i++)
                {
                    if (SameTarget(_targets[i], t)) { error = "target.duplicate"; return false; }
                }
                t.Id = NextId(FindMaxTargetId());
                t.CreateTime = string.IsNullOrEmpty(t.CreateTime) ? FileIO.NowStamp() : t.CreateTime;
                if (string.IsNullOrEmpty(t.Source)) t.Source = "manual";
                List<TargetRecord> list = new List<TargetRecord>(_targets);
                list.Add(t);
                _targets = list.ToArray();
                _targetsDirty = true;
                SaveTargetsNow();
            }
            Log.Info("Target", "新增目标 #" + t.Id + " " + t.Type + " " + t.Value + " -> " + t.Gateway);
            return true;
        }

        public bool UpdateTarget(int id, Dictionary<string, object> patch, out string error)
        {
            error = null;
            lock (_writeLock)
            {
                List<TargetRecord> list = new List<TargetRecord>(_targets);
                int index = list.FindIndex(delegate(TargetRecord x) { return x.Id == id; });
                if (index < 0) { error = "target.notFound"; return false; }
                TargetRecord t = list[index].Clone();
                if (patch != null)
                {
                    if (patch.ContainsKey("value")) t.Value = Json.Str(patch, "value", t.Value);
                    if (patch.ContainsKey("gateway")) t.Gateway = Rules.NormalizeGateway(Json.Str(patch, "gateway", t.Gateway), t.Gateway);
                    if (patch.ContainsKey("resolveMode")) t.ResolveMode = Rules.NormalizeResolveMode(Json.Str(patch, "resolveMode", t.ResolveMode), t.ResolveMode);
                    if (patch.ContainsKey("includeSubdomains")) t.IncludeSubdomains = Json.Bool(patch, "includeSubdomains", t.IncludeSubdomains);
                    if (patch.ContainsKey("useCustomDns")) t.UseCustomDns = Json.Bool(patch, "useCustomDns", t.UseCustomDns);
                    if (patch.ContainsKey("enabled")) t.Enabled = Json.Bool(patch, "enabled", t.Enabled);
                    if (patch.ContainsKey("note")) t.Note = Json.Str(patch, "note", t.Note) ?? "";
                    if (patch.ContainsKey("processName")) t.ProcessName = Json.Str(patch, "processName", t.ProcessName) ?? "";
                    if (patch.ContainsKey("processPath")) t.ProcessPath = Json.Str(patch, "processPath", t.ProcessPath) ?? "";
                }
                if (!NormalizeTarget(t, out error)) return false;
                for (int i = 0; i < list.Count; i++)
                {
                    if (i != index && SameTarget(list[i], t)) { error = "target.duplicate"; return false; }
                }
                t.LastStatus = "Pending";
                t.LastError = "";
                list[index] = t;
                _targets = list.ToArray();
                SaveTargetsNow();
            }
            return true;
        }

        public bool DeleteTarget(int id)
        {
            lock (_writeLock)
            {
                List<TargetRecord> list = new List<TargetRecord>(_targets);
                int removed = list.RemoveAll(delegate(TargetRecord x) { return x.Id == id; });
                if (removed == 0) return false;
                _targets = list.ToArray();
                SaveTargetsNow();
            }
            Log.Info("Target", "删除目标 #" + id);
            return true;
        }

        public void UpdateTargetStatus(int id, string status, string ips, string error)
        {
            lock (_writeLock)
            {
                List<TargetRecord> list = new List<TargetRecord>(_targets);
                int index = list.FindIndex(delegate(TargetRecord x) { return x.Id == id; });
                if (index < 0) return;
                TargetRecord t = list[index].Clone();
                t.LastStatus = status ?? t.LastStatus;
                if (ips != null) { t.LastResolvedIps = ips; t.LastResolvedAtUtc = DateTime.UtcNow.Ticks; }
                t.LastUpdateTime = FileIO.NowStamp();
                t.LastError = error ?? "";
                list[index] = t;
                _targets = list.ToArray();
                SaveTargetsNow();
            }
        }

        private int FindMaxTargetId()
        {
            int max = 0;
            for (int i = 0; i < _targets.Length; i++) if (_targets[i].Id > max) max = _targets[i].Id;
            return max;
        }

        // ---------------- excludes ----------------
        private void LoadExcludes()
        {
            string text = FileIO.ReadTextOrNull(AppPaths.ExcludesFile);
            if (text == null)
            {
                // The public edition ships no built-in exclusions. Users create
                // exclusions explicitly; internal/company templates never live here.
                _excludes = new ExcludeRecord[0];
                return;
            }
            List<ExcludeRecord> list = new List<ExcludeRecord>();
            try
            {
                Dictionary<string, object> root = Json.AsDict(Json.Parse(text));
                List<object> arr = Json.List(root, "excludes");
                for (int i = 0; i < arr.Count; i++)
                {
                    ExcludeRecord e = ExcludeRecord.FromJson(Json.AsDict(arr[i]));
                    string error;
                    if (!NormalizeExclude(e, out error)) continue;
                    if (list.Exists(delegate(ExcludeRecord x) { return string.Equals(x.Pattern, e.Pattern, StringComparison.OrdinalIgnoreCase); })) continue;
                    list.Add(e);
                }
            }
            catch (Exception ex)
            {
                LoadWarnings.Add("excludes.json 解析失败: " + ex.Message);
                FileIO.BackupFile(AppPaths.ExcludesFile, ".corrupt." + FileIO.CompactStamp());
            }
            _excludes = list.ToArray();
        }

        public bool AddExclude(ExcludeRecord e, out string error)
        {
            error = null;
            if (!NormalizeExclude(e, out error)) return false;
            lock (_writeLock)
            {
                for (int i = 0; i < _excludes.Length; i++)
                {
                    if (string.Equals(_excludes[i].Pattern, e.Pattern, StringComparison.OrdinalIgnoreCase))
                    { error = "exclude.duplicate"; return false; }
                }
                e.Id = NextExcludeId();
                if (string.IsNullOrEmpty(e.CreateTime)) e.CreateTime = FileIO.NowStamp();
                if (string.IsNullOrEmpty(e.Source)) e.Source = "manual";
                List<ExcludeRecord> list = new List<ExcludeRecord>(_excludes);
                list.Add(e);
                _excludes = list.ToArray();
                SaveExcludesNow();
            }
            Log.Info("Exclude", "新增排除规则 #" + e.Id + " " + e.Pattern);
            return true;
        }

        public int ImportExcludes(List<string> patterns, string source, string type, out int skipped, out List<string> invalid)
        {
            skipped = 0;
            invalid = new List<string>();
            int added = 0;
            lock (_writeLock)
            {
                List<ExcludeRecord> list = new List<ExcludeRecord>(_excludes);
                for (int i = 0; i < patterns.Count; i++)
                {
                    ExcludeRecord e = new ExcludeRecord();
                    e.Pattern = patterns[i];
                    e.Type = type;
                    e.Source = source;
                    e.CreateTime = FileIO.NowStamp();
                    string error;
                    if (!NormalizeExclude(e, out error)) { invalid.Add(patterns[i]); continue; }
                    bool dup = false;
                    for (int k = 0; k < list.Count; k++)
                    {
                        if (string.Equals(list[k].Pattern, e.Pattern, StringComparison.OrdinalIgnoreCase)) { dup = true; break; }
                    }
                    if (dup) { skipped++; continue; }
                    e.Id = NextExcludeId(list);
                    list.Add(e);
                    added++;
                }
                if (added > 0)
                {
                    _excludes = list.ToArray();
                    SaveExcludesNow();
                }
            }
            if (added > 0) Log.Info("Exclude", "导入排除规则 " + source + ": 新增 " + added + "，跳过 " + skipped);
            return added;
        }

        public bool SetExcludeEnabled(int id, bool enabled)
        {
            lock (_writeLock)
            {
                List<ExcludeRecord> list = new List<ExcludeRecord>(_excludes);
                int index = list.FindIndex(delegate(ExcludeRecord x) { return x.Id == id; });
                if (index < 0) return false;
                ExcludeRecord e = list[index].Clone();
                e.Enabled = enabled;
                list[index] = e;
                _excludes = list.ToArray();
                SaveExcludesNow();
            }
            return true;
        }

        public bool DeleteExclude(int id)
        {
            lock (_writeLock)
            {
                List<ExcludeRecord> list = new List<ExcludeRecord>(_excludes);
                int removed = list.RemoveAll(delegate(ExcludeRecord x) { return x.Id == id; });
                if (removed == 0) return false;
                _excludes = list.ToArray();
                SaveExcludesNow();
            }
            return true;
        }

        public void UpdateExcludeStatus(int id, string status, string ips)
        {
            lock (_writeLock)
            {
                List<ExcludeRecord> list = new List<ExcludeRecord>(_excludes);
                int index = list.FindIndex(delegate(ExcludeRecord x) { return x.Id == id; });
                if (index < 0) return;
                ExcludeRecord e = list[index].Clone();
                e.LastStatus = status ?? e.LastStatus;
                if (ips != null) e.LastResolvedIps = ips;
                e.LastApplyTime = FileIO.NowStamp();
                list[index] = e;
                _excludes = list.ToArray();
                _excludesDirty = true;
            }
        }

        private int NextExcludeId()
        {
            return NextExcludeId(new List<ExcludeRecord>(_excludes));
        }

        private static int NextExcludeId(List<ExcludeRecord> list)
        {
            int max = 0;
            for (int i = 0; i < list.Count; i++) if (list[i].Id > max) max = list[i].Id;
            return max + 1;
        }

        private static int NextId(int max)
        {
            return max + 1;
        }

        // ---------------- owned routes ----------------
        private void LoadRoutes()
        {
            string text = FileIO.ReadTextOrNull(AppPaths.RoutesFile);
            List<OwnedRouteRecord> list = new List<OwnedRouteRecord>();
            if (text != null)
            {
                try
                {
                    Dictionary<string, object> root = Json.AsDict(Json.Parse(text));
                    List<object> arr = Json.List(root, "routes");
                    for (int i = 0; i < arr.Count; i++)
                    {
                        OwnedRouteRecord r = OwnedRouteRecord.FromJson(Json.AsDict(arr[i]));
                        if (string.IsNullOrEmpty(r.Destination) || string.IsNullOrEmpty(r.Gateway)) continue;
                        list.Add(r);
                    }
                }
                catch (Exception ex)
                {
                    LoadWarnings.Add("owned_routes.json 解析失败: " + ex.Message);
                }
            }
            lock (_routeLock) { _routes = list; }
        }

        public OwnedRouteRecord FindRoute(string prefix, string gateway, int ifIndex)
        {
            lock (_routeLock)
            {
                for (int i = 0; i < _routes.Count; i++)
                {
                    OwnedRouteRecord r = _routes[i];
                    if (string.Equals(r.Prefix, prefix, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(r.Gateway, gateway, StringComparison.OrdinalIgnoreCase)
                        && (ifIndex <= 0 || r.IfIndex == ifIndex)) return r;
                }
            }
            return null;
        }

        public void AddRouteRecord(OwnedRouteRecord r)
        {
            lock (_routeLock)
            {
                _routes.RemoveAll(delegate(OwnedRouteRecord x) { return x.Key == r.Key; });
                _routes.Add(r);
                _routesDirty = true;
            }
        }

        public bool RemoveRouteRecord(string prefix, string gateway, int ifIndex)
        {
            lock (_routeLock)
            {
                int removed = _routes.RemoveAll(delegate(OwnedRouteRecord x)
                {
                    return string.Equals(x.Prefix, prefix, StringComparison.OrdinalIgnoreCase)
                        && (string.IsNullOrEmpty(gateway) || string.Equals(x.Gateway, gateway, StringComparison.OrdinalIgnoreCase))
                        && (ifIndex <= 0 || x.IfIndex == ifIndex);
                });
                if (removed > 0) _routesDirty = true;
                return removed > 0;
            }
        }

        public int RemoveRoutesBySourcePrefix(string sourcePrefix)
        {
            lock (_routeLock)
            {
                int removed = _routes.RemoveAll(delegate(OwnedRouteRecord x)
                {
                    return x.Source != null && x.Source.StartsWith(sourcePrefix, StringComparison.OrdinalIgnoreCase);
                });
                if (removed > 0) _routesDirty = true;
                return removed;
            }
        }

        public int RemoveRoutesByGateway(string gateway)
        {
            lock (_routeLock)
            {
                int removed = _routes.RemoveAll(delegate(OwnedRouteRecord x)
                {
                    return string.Equals(x.Gateway, gateway, StringComparison.OrdinalIgnoreCase);
                });
                if (removed > 0) _routesDirty = true;
                return removed;
            }
        }

        public void TouchRoute(string prefix, string gateway)
        {
            lock (_routeLock)
            {
                for (int i = 0; i < _routes.Count; i++)
                {
                    OwnedRouteRecord r = _routes[i];
                    if (string.Equals(r.Prefix, prefix, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(r.Gateway, gateway, StringComparison.OrdinalIgnoreCase))
                    {
                        r.LastSeenUtc = DateTime.UtcNow.Ticks;
                        r.Hits++;
                        _routesDirty = true;
                        return;
                    }
                }
            }
        }

        public int ClearRouteRecords()
        {
            lock (_routeLock)
            {
                int n = _routes.Count;
                _routes.Clear();
                _routesDirty = true;
                return n;
            }
        }

        // ---------------- state ----------------
        private void LoadState()
        {
            string text = FileIO.ReadTextOrNull(AppPaths.StateFile);
            if (text == null) return;
            try
            {
                Dictionary<string, object> root = Json.AsDict(Json.Parse(text));
                if (root != null) _state = root;
            }
            catch { }
        }

        public void SaveState()
        {
            try
            {
                _state["updatedAt"] = FileIO.NowStamp();
                FileIO.WriteAtomic(AppPaths.StateFile, Json.Pretty(_state));
            }
            catch { }
        }

        // ---------------- save helpers ----------------
        private void SaveTargetsNow()
        {
            try
            {
                Dictionary<string, object> root = J.Obj(
                    "version", "4.0",
                    "updatedAt", FileIO.NowStamp(),
                    "targets", ToJsonArray(_targets));
                FileIO.WriteAtomic(AppPaths.TargetsFile, Json.Pretty(root));
                _targetsDirty = false;
            }
            catch (Exception ex)
            {
                Log.Error("Data", "保存 targets.json 失败: " + ex.Message);
            }
        }

        private void SaveExcludesNow()
        {
            try
            {
                List<object> arr = new List<object>();
                for (int i = 0; i < _excludes.Length; i++) arr.Add(_excludes[i].ToJson());
                Dictionary<string, object> root = J.Obj(
                    "version", "4.0",
                    "updatedAt", FileIO.NowStamp(),
                    "excludes", arr);
                FileIO.WriteAtomic(AppPaths.ExcludesFile, Json.Pretty(root));
                _excludesDirty = false;
            }
            catch (Exception ex)
            {
                Log.Error("Data", "保存 excludes.json 失败: " + ex.Message);
            }
        }

        private void SaveRoutesNow()
        {
            List<object> arr = new List<object>();
            lock (_routeLock)
            {
                for (int i = 0; i < _routes.Count; i++) arr.Add(_routes[i].ToJson());
                _routesDirty = false;
            }
            try
            {
                Dictionary<string, object> root = J.Obj(
                    "version", "4.0",
                    "updatedAt", FileIO.NowStamp(),
                    "routes", arr);
                FileIO.WriteAtomic(AppPaths.RoutesFile, Json.Pretty(root));
            }
            catch (Exception ex)
            {
                Log.Error("Data", "保存 owned_routes.json 失败: " + ex.Message);
            }
        }

        private static List<object> ToJsonArray(TargetRecord[] targets)
        {
            List<object> arr = new List<object>();
            for (int i = 0; i < targets.Length; i++) arr.Add(targets[i].ToJson());
            return arr;
        }

        public void FlushAll()
        {
            if (_targetsDirty) SaveTargetsNow();
            if (_excludesDirty) SaveExcludesNow();
            if (_routesDirty) SaveRoutesNow();
            SaveState();
        }

        private void FlushTimerTick(object state)
        {
            if (_stopped) return;
            try
            {
                if (_routesDirty) SaveRoutesNow();
                if (_excludesDirty) SaveExcludesNow();
            }
            catch { }
        }

        public void SaveRoutesNowPublic()
        {
            SaveRoutesNow();
        }

        // ---------------- bulk replace / reset (backup restore, factory reset) ----------------
        public void ReplaceTargets(List<TargetRecord> list)
        {
            List<TargetRecord> clean = new List<TargetRecord>();
            int nextId = 1;
            for (int i = 0; i < list.Count; i++)
            {
                TargetRecord t = list[i].Clone();
                string error;
                if (!NormalizeTarget(t, out error)) continue;
                if (clean.Exists(delegate(TargetRecord x) { return SameTarget(x, t); })) continue;
                if (t.Id <= 0 || clean.Exists(delegate(TargetRecord x) { return x.Id == t.Id; }))
                {
                    while (clean.Exists(delegate(TargetRecord x) { return x.Id == nextId; })) nextId++;
                    t.Id = nextId;
                }
                if (string.IsNullOrEmpty(t.CreateTime)) t.CreateTime = FileIO.NowStamp();
                clean.Add(t);
            }
            lock (_writeLock)
            {
                _targets = clean.ToArray();
                SaveTargetsNow();
            }
        }

        public void ReplaceExcludes(List<ExcludeRecord> list)
        {
            List<ExcludeRecord> clean = new List<ExcludeRecord>();
            int nextId = 1;
            for (int i = 0; i < list.Count; i++)
            {
                ExcludeRecord e = list[i].Clone();
                string error;
                if (!NormalizeExclude(e, out error)) continue;
                bool dup = false;
                for (int k = 0; k < clean.Count; k++)
                    if (string.Equals(clean[k].Pattern, e.Pattern, StringComparison.OrdinalIgnoreCase)) dup = true;
                if (dup) continue;
                if (e.Id <= 0 || clean.Exists(delegate(ExcludeRecord x) { return x.Id == e.Id; }))
                {
                    while (clean.Exists(delegate(ExcludeRecord x) { return x.Id == nextId; })) nextId++;
                    e.Id = nextId;
                }
                if (string.IsNullOrEmpty(e.CreateTime)) e.CreateTime = FileIO.NowStamp();
                clean.Add(e);
            }
            lock (_writeLock)
            {
                _excludes = clean.ToArray();
                SaveExcludesNow();
            }
        }

        public Dictionary<string, object> ExportAll()
        {
            List<object> targets = new List<object>();
            TargetRecord[] ts = _targets;
            for (int i = 0; i < ts.Length; i++) targets.Add(ts[i].ToJson());
            List<object> excludes = new List<object>();
            ExcludeRecord[] es = _excludes;
            for (int i = 0; i < es.Length; i++) excludes.Add(es[i].ToJson());
            return J.Obj(
                "version", "4.0",
                "createdAt", FileIO.NowStamp(),
                "config", _config.ToJson(),
                "targets", targets,
                "excludes", excludes);
        }

        public void ResetAll()
        {
            lock (_writeLock)
            {
                _targets = new TargetRecord[0];
                _excludes = new ExcludeRecord[0];
                _config = AppConfig.Defaults();
                SaveTargetsNow();
                SaveExcludesNow();
                try { FileIO.WriteAtomic(AppPaths.ConfigFile, Json.Pretty(_config.ToJson())); } catch { }
            }
            lock (_routeLock)
            {
                _routes.Clear();
                _routesDirty = true;
            }
            SaveRoutesNow();
            SaveState();
        }

        // ---------------- normalization ----------------
        public static bool NormalizeTarget(TargetRecord t, out string error)
        {
            error = null;
            if (t == null) { error = "target.null"; return false; }
            t.Type = (t.Type ?? "").Trim().ToLowerInvariant();
            if (t.Type == "cidr") t.Type = "ip";
            t.Gateway = Rules.NormalizeGateway(t.Gateway, Rules.GatewaySecondary);
            t.ResolveMode = Rules.NormalizeResolveMode(t.ResolveMode, "Auto");
            t.Value = (t.Value ?? "").Trim().Trim('"');
            if (t.Value.Length == 0) { error = "target.valueEmpty"; return false; }
            if (t.Type == "domain")
            {
                t.Value = Rules.NormalizeDomain(t.Value);
                if (!Rules.ValidateDomainPattern(t.Value)) { error = "target.domainInvalid"; return false; }
                return true;
            }
            if (t.Type == "ip")
            {
                uint net;
                int prefix;
                if (!Rules.TryParseCidr(t.Value, out net, out prefix)) { error = "target.ipInvalid"; return false; }
                t.Value = prefix == 32 ? Rules.UintToIp(net) : Rules.UintToIp(net) + "/" + prefix;
                return true;
            }
            if (t.Type == "process")
            {
                string path = t.ProcessPath;
                if (string.IsNullOrEmpty(path) && (t.Value.IndexOf('\\') >= 0 || t.Value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)))
                    path = t.Value;
                t.ProcessPath = path ?? "";
                string name = t.ProcessName;
                if (string.IsNullOrEmpty(name))
                {
                    try
                    {
                        if (!string.IsNullOrEmpty(t.ProcessPath)) name = Path.GetFileNameWithoutExtension(t.ProcessPath);
                        else name = Path.GetFileNameWithoutExtension(t.Value);
                    }
                    catch { name = t.Value; }
                }
                t.ProcessName = (name ?? "").Trim();
                if (t.ProcessName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    t.ProcessName = t.ProcessName.Substring(0, t.ProcessName.Length - 4);
                if (t.ProcessName.Length == 0 && string.IsNullOrEmpty(t.ProcessPath)) { error = "target.processEmpty"; return false; }
                t.Value = string.IsNullOrEmpty(t.ProcessPath) ? t.ProcessName : t.ProcessPath;
                return true;
            }
            error = "target.typeInvalid";
            return false;
        }

        public static bool NormalizeExclude(ExcludeRecord e, out string error)
        {
            error = null;
            if (e == null) { error = "exclude.null"; return false; }
            e.Pattern = (e.Pattern ?? "").Trim();
            if (e.Pattern.Length == 0) { error = "exclude.empty"; return false; }
            string kind = Rules.Classify(e.Pattern);
            if (kind == "process") { error = "exclude.processUnsupported"; return false; }
            if (kind == "ip")
            {
                uint net;
                int prefix;
                if (!Rules.TryParseCidr(e.Pattern, out net, out prefix)) { error = "exclude.ipInvalid"; return false; }
                e.Type = "ip";
                e.Pattern = prefix == 32 ? Rules.UintToIp(net) : Rules.UintToIp(net) + "/" + prefix;
                return true;
            }
            e.Pattern = Rules.NormalizeDomain(e.Pattern);
            if (!Rules.ValidateDomainPattern(e.Pattern)) { error = "exclude.domainInvalid"; return false; }
            e.Type = "domain";
            return true;
        }

        public bool IsExcluded(string domain, string ip)
        {
            return FindExclude(domain, ip) != null;
        }

        /// <summary>Returns the first enabled exclude matching a domain or IP.</summary>
        public ExcludeRecord FindExclude(string domain, string ip)
        {
            ExcludeRecord[] snapshot = _excludes;
            for (int i = 0; i < snapshot.Length; i++)
            {
                ExcludeRecord e = snapshot[i];
                if (!e.Enabled) continue;
                if (e.Type == "ip")
                {
                    if (!string.IsNullOrEmpty(ip) && Rules.IpInCidr(ip, e.Pattern)) return e;
                }
                else if (!string.IsNullOrEmpty(domain) && Rules.DomainMatch(domain, e.Pattern)) return e;
            }
            return null;
        }
    }
}
