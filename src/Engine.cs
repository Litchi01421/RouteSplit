using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using RtTool.Etw;

namespace RouteSplit.V4
{
    public sealed class DecisionEntry
    {
        public string Time;
        public int Pid;
        public string Process = "";
        public string Query = "";
        public string Ips = "";
        public string Kind = "";
        public string Gateway = "";
        public string Action = "";
        public string Detail = "";

        public Dictionary<string, object> ToJson()
        {
            return J.Obj(
                "time", Time, "pid", Pid, "process", Process, "query", Query, "ips", Ips,
                "kind", Kind, "gateway", Gateway, "action", Action, "detail", Detail);
        }
    }

    /// <summary>
    /// Live routing engine. Runs inside the privileged service: ETW DNS events and
    /// the TCP owner table feed a deterministic rule decision, then routes are
    /// written through RouteManager. Also owns the periodic reconciliation of
    /// domain/IP targets, exclusions and hosts.
    /// </summary>
    public sealed class Engine
    {
        private readonly Store _store;
        private readonly RouteManager _routes;
        private readonly Resolver _resolver;
        private readonly object _eventLock = new object();
        private readonly List<DecisionEntry> _recent = new List<DecisionEntry>();
        private readonly int[] _buckets = new int[60];
        private readonly Dictionary<int, string> _pidStatus = new Dictionary<int, string>();
        private readonly Dictionary<int, DateTime> _pidStatusAt = new Dictionary<int, DateTime>();
        private readonly Dictionary<string, DateTime> _resetAt = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<int, string> _exeCache = new Dictionary<int, string>();
        private readonly Dictionary<int, DateTime> _exeCacheAt = new Dictionary<int, DateTime>();
        private readonly object _observedLock = new object();
        private readonly Dictionary<int, Dictionary<string, DateTime>> _observedIps =
            new Dictionary<int, Dictionary<string, DateTime>>();
        private readonly Dictionary<int, DateTime> _observedPersistAt = new Dictionary<int, DateTime>();

        private DnsEtwWatcher _watcher;
        private Thread _eventThread;
        private Thread _maintenanceThread;
        private volatile bool _stop;
        private volatile bool _running;
        private string _mode = "stopped";
        private string _lastError = "";
        private DateTime _startedAt = DateTime.MinValue;
        private DateTime _lastEventAt = DateTime.MinValue;
        private DateTime _lastApplyAt = DateTime.MinValue;
        private string _lastApplyResult = "";
        private DateTime _lastEtwAttempt = DateTime.MinValue;
        private DateTime _lastPeriodicApply = DateTime.MinValue;
        private DateTime _lastStateSave = DateTime.MinValue;
        private DateTime _lastReconcile = DateTime.MinValue;
        private DateTime _lastProcessTick = DateTime.MinValue;
        private DateTime _bucketAdvance = DateTime.MinValue;
        private int _bucketIndex;
        private int _applyRequested = 1;
        private int _applyBusy;
        private string _applyReason = "startup";
        private volatile bool _networkChanged;
        private volatile bool _secondaryFailover;
        private int _secondaryFailCount;
        private int _secondaryRecoverCount;
        private DateTime _lastHealthCheck = DateTime.MinValue;
        private DateTime _lastMaintenanceUtc = DateTime.MinValue;
        private DateTime _resumeUntilUtc = DateTime.MinValue;
        private long _staleEvents;
        private DateTime _secondaryHealthAt = DateTime.MinValue;
        private string _secondaryHealth = "unknown";
        private string _secondaryHealthDetail = "";
        private string _gatewayNotice = "";
        private DateTime _gatewayNoticeAt = DateTime.MinValue;
        private long _events;
        private long _decisions;
        private long _matched;
        private long _routesAdded;
        private long _errors;
        private long _tcpResets;

        public Engine(Store store, RouteManager routes, Resolver resolver)
        {
            _store = store;
            _routes = routes;
            _resolver = resolver;
        }

        public bool Running { get { return _running; } }
        public string Mode { get { return _mode; } }
        public bool SecondaryFailover { get { return _secondaryFailover; } }
        public RouteManager Routes { get { return _routes; } }
        public Resolver Resolver { get { return _resolver; } }

        // ---------------- lifecycle ----------------
        public void Start()
        {
            if (_running) return;
            _stop = false;
            _startedAt = DateTime.Now;
            _running = true;
            _mode = "starting";
            _lastApplyResult = "starting";
            _secondaryFailover = false;
            _secondaryFailCount = 0;
            _secondaryRecoverCount = 0;
            _routes.SetSecondaryAvailable(true);
            _secondaryHealth = "unknown";
            _secondaryHealthDetail = "";
            _lastHealthCheck = DateTime.MinValue;
            _lastMaintenanceUtc = DateTime.UtcNow;
            _resumeUntilUtc = DateTime.MinValue;
            _staleEvents = 0;
            Log.Info("Engine", "引擎启动中 (version " + Program.Version + ")");

            AppConfig cfg = _store.Config;
            List<string> errors = cfg.Validate();
            if (errors.Count > 0)
            {
                _mode = "configInvalid";
                _lastError = "配置不完整: " + string.Join(",", errors.ToArray());
                Log.Warn("Engine", _lastError);
            }
            else
            {
                TryFollowGatewayChanges();
                try
                {
                    string summary;
                    _routes.ApplyInterfaceMetrics(out summary);
                }
                catch (Exception ex) { Log.Warn("Engine", "应用接口跃点失败: " + ex.Message); }

                // Clean slate: routes are rebuilt from the rule set below.
                try { _routes.RemoveAllOwned(); } catch { }

                if (!TryStartEtw())
                {
                    _mode = "polling";
                    Log.Warn("Engine", "ETW 不可用，进入轮询模式: " + _lastError);
                }
                else
                {
                    _mode = "etw";
                }
                _applyRequested = 1;
                _applyReason = "startup";
            }

            _eventThread = new Thread(EventLoop);
            _eventThread.IsBackground = true;
            _eventThread.Name = "RouteSplit.Engine.Events";
            _eventThread.Start();
            _maintenanceThread = new Thread(MaintenanceLoop);
            _maintenanceThread.IsBackground = true;
            _maintenanceThread.Name = "RouteSplit.Engine.Maintenance";
            _maintenanceThread.Start();
        }

        public void Stop()
        {
            if (!_running) return;
            _running = false;
            _stop = true;
            Log.Info("Engine", "引擎停止中...");
            try { if (_watcher != null) { _watcher.Stop(); _watcher.Dispose(); } } catch { }
            _watcher = null;
            try { if (_eventThread != null) _eventThread.Join(2000); } catch { }
            try { if (_maintenanceThread != null) _maintenanceThread.Join(4000); } catch { }
            try { _routes.RemoveAllOwned(); } catch { }
            _secondaryFailover = false;
            _secondaryFailCount = 0;
            _secondaryRecoverCount = 0;
            _routes.SetSecondaryAvailable(true);
            _secondaryHealth = "stopped";
            _store.SaveState();
            _mode = "stopped";
            Log.Info("Engine", "引擎已停止，已清理 RouteSplit 路由");
        }

        public void OnConfigChanged()
        {
            AppConfig cfg = _store.Config;
            Log.Info("Engine", "配置变更，重新应用");
            _routes.InvalidateAdapters();
            _resolver.InvalidateAdapters();
            _resolver.ClearCache();
            _secondaryFailover = false;
            _secondaryFailCount = 0;
            _secondaryRecoverCount = 0;
            _routes.SetSecondaryAvailable(true);
            _secondaryHealth = "unknown";
            _secondaryHealthDetail = "";
            _lastHealthCheck = DateTime.MinValue;
            _lastMaintenanceUtc = DateTime.UtcNow;
            _resumeUntilUtc = DateTime.MinValue;
            _staleEvents = 0;
            if (cfg.Validate().Count == 0)
            {
                try { _routes.RemoveAllOwned(); } catch { }
                string summary;
                _routes.ApplyInterfaceMetrics(out summary);
                if (_watcher == null && _running) TryStartEtw();
                if (_watcher != null && _watcher.Running) _mode = "etw";
                else if (_mode != "stopped") _mode = "polling";
                RequestApply("config");
            }
            else
            {
                _mode = "configInvalid";
                _lastError = "配置不完整";
            }
        }

        public void OnNetworkChanged()
        {
            _networkChanged = true;
            _lastHealthCheck = DateTime.MinValue;
            _lastMaintenanceUtc = DateTime.UtcNow;
            _resumeUntilUtc = DateTime.MinValue;
            _staleEvents = 0;
            _resolver.ClearCache();
            Log.Info("Engine", "网络变更通知，稍后重新应用");
        }

        public void RequestApply(string reason)
        {
            _applyReason = reason;
            _applyRequested = 1;
        }

        // ---------------- secondary gateway health / failover ----------------
        private bool TryFollowRole(AppConfig cfg, string role, List<string> oldGateways, List<string> notices)
        {
            AdapterInfo adapter = _routes.AdapterForRole(role);
            if (adapter == null || !adapter.IsUp) return false;
            string configured = cfg.GatewayIp(role);
            string chosen = null;
            for (int i = 0; i < adapter.Gateways.Length; i++)
            {
                if (Rules.IsIpv4(adapter.Gateways[i])) { chosen = adapter.Gateways[i]; break; }
            }
            if (string.IsNullOrEmpty(chosen)) return false;
            bool present = false;
            if (!string.IsNullOrEmpty(configured))
            {
                for (int i = 0; i < adapter.Gateways.Length; i++)
                {
                    if (string.Equals(adapter.Gateways[i], configured, StringComparison.OrdinalIgnoreCase)) { present = true; break; }
                }
                if (present) return false;
            }
            string old = configured;
            if (string.Equals(role, Rules.GatewayMain, StringComparison.OrdinalIgnoreCase))
            {
                cfg.MainGateway = chosen;
                cfg.MainNicName = adapter.Name;
            }
            else
            {
                cfg.SecondaryGateway = chosen;
                cfg.SecondaryNicName = adapter.Name;
            }
            if (!string.IsNullOrEmpty(old)) oldGateways.Add(old);
            notices.Add((string.Equals(role, Rules.GatewayMain, StringComparison.OrdinalIgnoreCase) ? "主网关" : "次网关")
                + " " + (string.IsNullOrEmpty(old) ? "(空)" : old) + " -> " + chosen);
            return true;
        }

        private void TryFollowGatewayChanges()
        {
            AppConfig current = _store.Config;
            if (!current.AutoFollowGateway || current.Validate().Count > 0) return;
            AppConfig work = current.Clone();
            List<string> oldGateways = new List<string>();
            List<string> notices = new List<string>();
            bool changed = false;
            try
            {
                if (TryFollowRole(work, Rules.GatewayMain, oldGateways, notices)) changed = true;
                if (TryFollowRole(work, Rules.GatewaySecondary, oldGateways, notices)) changed = true;
            }
            catch (Exception ex) { Log.Warn("Gateway", "自动跟随网关失败: " + ex.Message); return; }
            if (!changed) return;
            List<string> errors = work.Validate();
            if (errors.Count > 0)
            {
                Log.Warn("Gateway", "自动跟随网关被放弃（配置校验失败）: " + string.Join(",", errors.ToArray()));
                return;
            }
            if (!_store.SaveConfig(work, out errors))
            {
                // No in-memory mutation happens before this point, so a failed save
                // leaves both the live config and the route table untouched.
                Log.Warn("Gateway", "自动跟随网关保存失败: " + string.Join(",", errors.ToArray()));
                return;
            }
            for (int i = 0; i < oldGateways.Count; i++)
            {
                try { _routes.RemoveByGateway(oldGateways[i]); } catch { }
            }
            _routes.InvalidateAdapters();
            _resolver.InvalidateAdapters();
            _resolver.ClearCache();
            _secondaryFailover = false;
            _secondaryFailCount = 0;
            _secondaryRecoverCount = 0;
            _routes.SetSecondaryAvailable(true);
            _secondaryHealth = "unknown";
            _secondaryHealthDetail = "";
            _lastHealthCheck = DateTime.MinValue;
            _lastMaintenanceUtc = DateTime.UtcNow;
            _resumeUntilUtc = DateTime.MinValue;
            _staleEvents = 0;
            _gatewayNotice = string.Join("；", notices.ToArray());
            _gatewayNoticeAt = DateTime.Now;
            Log.Warn("Gateway", "网卡网关变化，已事务性跟随并保存: " + _gatewayNotice);
            RequestApply("gateway-follow");
        }

        private bool FailoverFor(string role)
        {
            return _secondaryFailover
                && _store.Config.FailoverToMain
                && string.Equals(role, Rules.GatewaySecondary, StringComparison.OrdinalIgnoreCase);
        }

        private string EffectiveRole(string role)
        {
            return FailoverFor(role) ? Rules.GatewayMain : role;
        }

        private bool AnySecondaryTarget()
        {
            TargetRecord[] targets = _store.Targets;
            for (int i = 0; i < targets.Length; i++)
            {
                TargetRecord t = targets[i];
                if (t.Enabled && string.Equals(t.Gateway, Rules.GatewaySecondary, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private bool ProbeSecondary(out string detail)
        {
            detail = "";
            AppConfig cfg = _store.Config;
            if (string.IsNullOrEmpty(cfg.SecondaryGateway)) { detail = "no gateway"; return false; }
            AdapterInfo adapter = _routes.AdapterForRole(Rules.GatewaySecondary);
            if (adapter == null) { detail = "adapter missing"; return false; }
            if (!adapter.IsUp) { detail = "adapter down"; return false; }
            if (adapter.Gateways.Length > 0)
            {
                bool present = false;
                for (int i = 0; i < adapter.Gateways.Length; i++)
                {
                    if (string.Equals(adapter.Gateways[i], cfg.SecondaryGateway, StringComparison.OrdinalIgnoreCase)) { present = true; break; }
                }
                if (!present) { detail = "gateway not present"; return false; }
            }
            string mode = cfg.SecondaryProbeMode;
            if (string.IsNullOrEmpty(mode)) mode = "auto";
            if (mode == "tcp")
            {
                if (Net.TcpProbe(cfg.SecondaryGateway, cfg.SecondaryProbeTcpPort, 1000))
                {
                    detail = "tcp " + cfg.SecondaryProbeTcpPort + " ok";
                    return true;
                }
                detail = "tcp " + cfg.SecondaryProbeTcpPort + " failed";
                return false;
            }
            if (mode != "dns" && Net.PingHost(cfg.SecondaryGateway, 700))
            {
                detail = "ping ok";
                return true;
            }
            if (mode == "ping")
            {
                detail = "ping failed";
                return false;
            }
            string dnsError;
            if (_resolver.ProbeRole(Rules.GatewaySecondary, cfg.SecondaryProbeDomain, out dnsError))
            {
                detail = "dns ok";
                return true;
            }
            detail = (mode == "dns" ? "dns" : "ping/dns") + " failed"
                + (string.IsNullOrEmpty(dnsError) ? "" : ": " + dnsError);
            return false;
        }

        private void CheckSecondaryHealth()
        {
            TryFollowGatewayChanges();
            AppConfig cfg = _store.Config;
            if (!cfg.FailoverToMain || cfg.Validate().Count > 0 || !AnySecondaryTarget())
            {
                _secondaryHealth = cfg.FailoverToMain ? "idle" : "disabled";
                _secondaryHealthDetail = "";
                _secondaryHealthAt = DateTime.Now;
                _secondaryRecoverCount = 0;
                _secondaryFailCount = 0;
                _routes.SetSecondaryAvailable(true);
                if (_secondaryFailover)
                {
                    _secondaryFailover = false;
                    _secondaryFailCount = 0;
                    Log.Info("Failover", "次网关自动兜底已关闭，目标切回配置网关");
                    RequestApply("failover-off");
                }
                return;
            }

            string detail;
            bool ok = ProbeSecondary(out detail);
            _secondaryHealthAt = DateTime.Now;
            if (ok)
            {
                _secondaryHealth = "up";
                _secondaryHealthDetail = detail;
                _secondaryFailCount = 0;
                if (_secondaryFailover)
                {
                    int recover = cfg.SecondaryRecoverThreshold;
                    if (recover < 1) recover = 2;
                    if (recover > 10) recover = 10;
                    _secondaryRecoverCount++;
                    if (_secondaryRecoverCount < recover)
                    {
                        Log.Info("Failover", "次网关探测恢复(" + _secondaryRecoverCount + "/" + recover + ")，继续观察后再切回");
                        return;
                    }
                    _secondaryFailover = false;
                    _secondaryRecoverCount = 0;
                    _routes.SetSecondaryAvailable(true);
                    Log.Info("Failover", "次网关连续恢复，目标自动切回次网关");
                    RequestApply("secondary-recovered");
                }
                else
                {
                    _secondaryRecoverCount = 0;
                    _routes.SetSecondaryAvailable(true);
                }
                return;
            }

            _secondaryHealth = "down";
            _secondaryHealthDetail = detail;
            _secondaryRecoverCount = 0;
            _secondaryFailCount++;
            int threshold = cfg.SecondaryFailThreshold;
            if (threshold < 1) threshold = 2;
            if (threshold > 10) threshold = 10;
            if (_secondaryFailCount >= threshold && !_secondaryFailover)
            {
                _secondaryFailover = true;
                Log.Warn("Failover", "次网关连续不可用(" + detail + ")，目标临时切到主网关");
                // Drop every route pinned to the dead side, including DNS-server
                // host routes, before the next reconcile can resurrect them.
                _routes.SetSecondaryAvailable(false);
                _routes.RemoveByGateway(Rules.GatewaySecondary);
                RequestApply("secondary-down");
            }
        }

        // ---------------- ETW ----------------
        private bool TryStartEtw()
        {
            _lastEtwAttempt = DateTime.Now;
            try
            {
                string priv = Net.EnablePrivileges("SeSystemProfilePrivilege", "SeDebugPrivilege", "SeSecurityPrivilege");
                Log.Info("Engine", "ETW 权限: " + priv);
                DnsEtwWatcher w = new DnsEtwWatcher();
                w.FlushIntervalMs = 20;
                string session = "RouteSplit-Dns-" + Process.GetCurrentProcess().Id.ToString("X");
                if (!w.Start(session))
                {
                    _lastError = w.LastError;
                    try { w.Dispose(); } catch { }
                    return false;
                }
                _watcher = w;
                Log.Info("Engine", "ETW 会话已建立: " + session);
                return true;
            }
            catch (Exception ex)
            {
                _lastError = ex.GetType().Name + ": " + ex.Message;
                return false;
            }
        }

        private void EventLoop()
        {
            while (!_stop)
            {
                bool did = false;
                DnsEtwWatcher watcher = _watcher;
                if (watcher != null)
                {
                    DnsEtwEvent ev;
                    int drained = 0;
                    while (drained < 500 && watcher.Events.TryDequeue(out ev))
                    {
                        drained++;
                        did = true;
                        DateTime nowUtc = DateTime.UtcNow;
                        if (nowUtc < _resumeUntilUtc)
                        {
                            Interlocked.Increment(ref _staleEvents);
                            continue;
                        }
                        if (ev.Utc != DateTime.MinValue && (nowUtc - ev.Utc).TotalSeconds > 60)
                        {
                            // Windows/ETW can retain a DNS-event backlog across sleep.
                            // Replaying it after wake causes a route-add/delete storm.
                            Interlocked.Increment(ref _staleEvents);
                            continue;
                        }
                        try { HandleDnsEvent(ev); }
                        catch (Exception ex) { _errors++; Log.Warn("Engine", "处理 DNS 事件失败: " + ex.Message); }
                    }
                }
                if (!did) Thread.Sleep(10);
            }
        }

        private void MaintenanceLoop()
        {
            DateTime started = DateTime.Now;
            while (!_stop)
            {
                try
                {
                    DateTime nowUtc = DateTime.UtcNow;
                    if (_lastMaintenanceUtc != DateTime.MinValue
                        && (nowUtc - _lastMaintenanceUtc).TotalSeconds > 30)
                    {
                        _resumeUntilUtc = nowUtc.AddSeconds(5);
                        Log.Info("Engine", "检测到系统从休眠/暂停恢复，暂停实时路由 5 秒并丢弃旧事件");
                    }
                    _lastMaintenanceUtc = nowUtc;
                    if (_networkChanged)
                    {
                        _networkChanged = false;
                        _routes.InvalidateAdapters();
                        _resolver.InvalidateAdapters();
                        if (SecondsSince(started) > 10) RequestApply("network");
                    }

                    if (_applyRequested == 1) StartApplyIfIdle();

                    DateTime now = DateTime.Now;
                    int probeSeconds = _store.Config.SecondaryProbeSeconds;
                    if (probeSeconds < 3) probeSeconds = 8;
                    if (probeSeconds > 120) probeSeconds = 120;
                    if ((now - _lastHealthCheck).TotalSeconds >= probeSeconds)
                    {
                        _lastHealthCheck = now;
                        CheckSecondaryHealth();
                    }
                    if ((now - _lastProcessTick).TotalSeconds >= 2)
                    {
                        _lastProcessTick = now;
                        ProcessTick();
                    }
                    if ((now - _lastReconcile).TotalSeconds >= Math.Max(10, _store.Config.RouteCheckInterval))
                    {
                        _lastReconcile = now;
                        ReconcileTick();
                    }
                    if ((now - _bucketAdvance).TotalSeconds >= 5)
                    {
                        _bucketAdvance = now;
                        AdvanceBucket();
                    }
                    int periodicMinutes = _mode == "etw"
                        ? Math.Max(1, _store.Config.UpdateInterval)
                        : 1; // polling fallback: re-resolve every minute
                    if ((now - _lastPeriodicApply).TotalMinutes >= periodicMinutes)
                    {
                        _lastPeriodicApply = now;
                        RequestApply("periodic");
                    }
                    if ((now - _lastStateSave).TotalSeconds >= 60)
                    {
                        _lastStateSave = now;
                        SaveRuntimeState();
                    }
                    if (_mode == "etw" && !_stop && (_watcher == null || !_watcher.Running))
                    {
                        _lastError = "ETW 会话意外停止，切换到轮询模式";
                        Log.Warn("Engine", _lastError);
                        try { if (_watcher != null) _watcher.Dispose(); } catch { }
                        _watcher = null;
                        _mode = "polling";
                        RequestApply("etw-lost");
                    }
                    if (_mode == "polling" && (now - _lastEtwAttempt).TotalSeconds >= 60)
                    {
                        if (TryStartEtw())
                        {
                            _mode = "etw";
                            Log.Info("Engine", "ETW 恢复成功，切回实时模式");
                        }
                    }
                }
                catch (Exception ex)
                {
                    _errors++;
                    Log.Warn("Engine", "维护循环异常: " + ex.Message);
                }
                Thread.Sleep(500);
            }
        }

        private static double SecondsSince(DateTime t)
        {
            return (DateTime.Now - t).TotalSeconds;
        }

        private void AdvanceBucket()
        {
            lock (_eventLock)
            {
                _bucketIndex = (_bucketIndex + 1) % _buckets.Length;
                _buckets[_bucketIndex] = 0;
            }
        }

        private void StartApplyIfIdle()
        {
            if (Interlocked.CompareExchange(ref _applyBusy, 1, 0) != 0) return;
            _applyRequested = 0;
            string reason = _applyReason;
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                try { FullApply(reason); }
                catch (Exception ex)
                {
                    _errors++;
                    _lastApplyResult = "error: " + ex.Message;
                    Log.Error("Engine", "应用规则失败: " + ex.Message);
                }
                finally
                {
                    Interlocked.Exchange(ref _applyBusy, 0);
                    _lastPeriodicApply = DateTime.Now;
                }
            });
        }

        // ---------------- decision core ----------------
        internal static string RouteSourceFor(string kind, int targetId)
        {
            if (kind == "process") return "process:" + targetId;
            if (kind == "wildcard") return "target-live:" + targetId;
            return "target:" + targetId;
        }

        private void HandleDnsEvent(DnsEtwEvent ev)
        {
            if (ev == null) return;
            Interlocked.Increment(ref _events);
            _lastEventAt = DateTime.Now;
            lock (_eventLock) { if (_bucketIndex >= 0 && _bucketIndex < _buckets.Length) _buckets[_bucketIndex]++; }
            if (string.IsNullOrEmpty(ev.QueryName) || ev.Ipv4 == null || ev.Ipv4.Length == 0) return;
            Interlocked.Increment(ref _decisions);

            string domain = Rules.NormalizeDomain(ev.QueryName);
            string exePath = GetExePath(ev.ClientPid);
            string exeName = string.IsNullOrEmpty(exePath) ? "" : System.IO.Path.GetFileNameWithoutExtension(exePath);

            string role = null;
            string kind = null;
            string action = null;
            string detail = null;
            TargetRecord target = null;

            AppConfig cfg = _store.Config;
            if (cfg.Validate().Count > 0)
            {
                AddDecision(ev, exePath, domain, "configInvalid", "", "skip", "配置不完整");
                return;
            }

            // 1) exclusions always win (unless the user paused them)
            bool excludedDomain = !_store.ExclusionsPaused && _store.IsExcluded(domain, null);
            bool anyExcludedIp = !_store.ExclusionsPaused && AnyExcluded(ev.Ipv4);
            if (excludedDomain || anyExcludedIp)
            {
                int added = 0;
                int excludeId = 0;
                if (excludedDomain)
                {
                    ExcludeRecord matched = _store.FindExclude(domain, null);
                    if (matched != null) excludeId = matched.Id;
                }
                for (int i = 0; i < ev.Ipv4.Length; i++)
                {
                    if (Rules.IsUnroutableDnsResult(ev.Ipv4[i])) continue;
                    if (_resolver.IsDnsInfrastructureIp(ev.Ipv4[i])) continue;
                    if (!excludedDomain && !_store.IsExcluded(null, ev.Ipv4[i])) continue;
                    if (excludeId == 0)
                    {
                        ExcludeRecord ipMatched = _store.FindExclude(null, ev.Ipv4[i]);
                        if (ipMatched != null) excludeId = ipMatched.Id;
                    }
                    string liveSource = excludeId > 0 ? "exclude-live:" + excludeId : "exclude-live";
                    string reason;
                    string r = _routes.EnsureRoute(ev.Ipv4[i], 32, Rules.GatewayMain, liveSource,
                        domain.Length == 0 ? "排除" : domain, true, out reason);
                    if (r == "added") added++;
                    if (added >= cfg.MaxIpsPerDomain) break;
                }
                AddDecision(ev, exePath, domain, "exclude", Rules.GatewayMain, added > 0 ? "route-main" : "keep", "排除规则");
                return;
            }

            // 2) explicit domain targets (exact beats wildcard, longest wildcard wins)
            TargetRecord domainTarget = FindDomainTarget(domain);
            if (domainTarget != null)
            {
                role = domainTarget.Gateway;
                kind = domainTarget.Value.IndexOf('*') >= 0 ? "wildcard" : "domain";
                target = domainTarget;
            }
            else
            {
                // 3) IP / CIDR targets
                TargetRecord ipTarget = FindIpTarget(ev.Ipv4);
                if (ipTarget != null)
                {
                    role = ipTarget.Gateway;
                    kind = "ip";
                    target = ipTarget;
                }
                else
                {
                    // 4) process targets
                    TargetRecord procTarget = FindProcessTarget(ev.ClientPid, exePath, exeName);
                    if (procTarget != null)
                    {
                        role = procTarget.Gateway;
                        kind = "process";
                        target = procTarget;
                    }
                }
            }

            if (role == null)
            {
                AddDecision(ev, exePath, domain, "none", "", "no-match", "");
                return;
            }

            bool fallback = FailoverFor(role);
            if (fallback) role = Rules.GatewayMain;
            Interlocked.Increment(ref _matched);
            int prefix = 32;
            if (kind == "ip" && target != null)
            {
                uint net;
                int p;
                if (Rules.TryParseCidr(target.Value, out net, out p)) prefix = p;
            }
            // Wildcard targets are live-route owners: they must use the dedicated
            // live source so the periodic wildcard reconcile and the ETW path do
            // not delete each other's routes. Exact/IP/process targets keep the
            // durable target/process source.
            string source = RouteSourceFor(kind, target.Id);
            string label = target == null ? domain : target.Value;
            _routes.RemoveSourceOnOtherGateway(source, role);
            int ok = 0;
            bool addedAny = false;
            for (int i = 0; i < ev.Ipv4.Length; i++)
            {
                string ip = ev.Ipv4[i];
                if (!Rules.IsIpv4(ip)) continue;
                if (Rules.IsUnroutableDnsResult(ip)) continue;
                if (_resolver.IsDnsInfrastructureIp(ip)) continue;
                if (ok >= cfg.MaxIpsPerDomain) break;
                if (prefix < 32)
                {
                    uint v;
                    uint net;
                    int p;
                    Rules.TryParseIpv4(ip, out v);
                    Rules.TryParseCidr(target.Value, out net, out p);
                    ip = Rules.UintToIp(v & Net.PrefixToMask(p));
                }
                string reason;
                string r = _routes.EnsureRoute(ip, prefix, role, source, label, false, out reason);
                if (r == "added" || r == "exists")
                {
                    ok++;
                    if (r == "added") { addedAny = true; Interlocked.Increment(ref _routesAdded); }
                }
                else if (r == "error") Interlocked.Increment(ref _errors);
            }
            if (addedAny && kind == "process" && cfg.ProcessReconnect && ev.ClientPid > 0)
            {
                HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < ev.Ipv4.Length; i++) set.Add(ev.Ipv4[i]);
                HashSet<int> pids = new HashSet<int>();
                pids.Add(ev.ClientPid);
                ResetConnections(set, pids);
            }
            action = ok > 0 ? (addedAny ? "route-added" : "route-exists") : "route-failed";
            if (ok == 0) detail = "无法添加路由";
            else if (fallback) detail = "次网关离线，临时走主网关";
            if (target != null && target.Type == "domain") RecordObservedIps(target, ev.Ipv4);
            AddDecision(ev, exePath, domain, kind, role, action, detail);
        }

        private bool AnyExcluded(string[] ips)
        {
            for (int i = 0; i < ips.Length; i++) if (_store.IsExcluded(null, ips[i])) return true;
            return false;
        }

        private void AddDecision(DnsEtwEvent ev, string exePath, string domain, string kind, string role, string action, string detail)
        {
            DecisionEntry d = new DecisionEntry();
            d.Time = DateTime.Now.ToString("HH:mm:ss.fff");
            d.Pid = ev.ClientPid;
            d.Process = string.IsNullOrEmpty(exePath) ? "" : System.IO.Path.GetFileName(exePath);
            d.Query = domain == null ? "" : domain;
            d.Ips = ev.Ipv4 == null ? "" : string.Join(",", ev.Ipv4);
            d.Kind = kind;
            d.Gateway = role == null ? "" : role;
            switch (action)
            {
                case "route-main": d.Action = "主网关路由"; break;
                case "route-added": d.Action = "新增路由"; break;
                case "route-exists": d.Action = "路由已存在"; break;
                case "route-failed": d.Action = "路由失败"; break;
                case "no-match": d.Action = "不分流"; break;
                case "skip": d.Action = "跳过"; break;
                case "keep": d.Action = "保持"; break;
                default: d.Action = action; break;
            }
            d.Detail = detail == null ? "" : detail;
            lock (_eventLock)
            {
                _recent.Add(d);
                if (_recent.Count > 300) _recent.RemoveRange(0, _recent.Count - 300);
            }
            if (_store.Config.EnableDetailedLogging)
                Log.Debug("Engine", d.Query + " -> " + d.Action + " " + d.Gateway + " (" + d.Process + ")");
        }

        private TargetRecord FindDomainTarget(string domain)
        {
            TargetRecord[] targets = _store.Targets;
            TargetRecord best = null;
            int bestScore = -1;
            for (int i = 0; i < targets.Length; i++)
            {
                TargetRecord t = targets[i];
                if (!t.Enabled || t.Type != "domain") continue;
                if (!_store.ExclusionsPaused && _store.IsExcluded(domain, null)) continue;
                if (!Rules.DomainTargetMatch(domain, t.Value, t.IncludeSubdomains)) continue;
                int score = Rules.Specificity(t.Value);
                if (string.Equals(domain, Rules.NormalizeDomain(t.Value), StringComparison.OrdinalIgnoreCase)) score += 2;
                if (score > bestScore) { best = t; bestScore = score; }
            }
            return best;
        }

        private TargetRecord FindIpTarget(string[] ips)
        {
            TargetRecord[] targets = _store.Targets;
            TargetRecord best = null;
            int bestPrefix = -1;
            for (int i = 0; i < targets.Length; i++)
            {
                TargetRecord t = targets[i];
                if (!t.Enabled || t.Type != "ip") continue;
                uint net;
                int prefix;
                if (!Rules.TryParseCidr(t.Value, out net, out prefix)) continue;
                for (int k = 0; k < ips.Length; k++)
                {
                    if (Rules.IpInCidr(ips[k], t.Value) && prefix > bestPrefix)
                    {
                        best = t;
                        bestPrefix = prefix;
                    }
                }
            }
            return best;
        }

        private TargetRecord FindProcessTarget(int pid, string exePath, string exeName)
        {
            if (string.IsNullOrEmpty(exeName) && string.IsNullOrEmpty(exePath)) return null;
            TargetRecord[] targets = _store.Targets;
            for (int i = 0; i < targets.Length; i++)
            {
                TargetRecord t = targets[i];
                if (!t.Enabled || t.Type != "process") continue;
                if (ProcessMatches(t, exePath, exeName)) return t;
            }
            return null;
        }

        private static bool ProcessMatches(TargetRecord t, string exePath, string exeName)
        {
            if (!string.IsNullOrEmpty(t.ProcessPath))
            {
                if (!string.IsNullOrEmpty(exePath))
                    return string.Equals(t.ProcessPath, exePath, StringComparison.OrdinalIgnoreCase);
                // Path unknown (protected process): best effort by image name.
            }
            if (!string.IsNullOrEmpty(t.ProcessName) && !string.IsNullOrEmpty(exeName))
                return string.Equals(t.ProcessName, exeName, StringComparison.OrdinalIgnoreCase);
            return false;
        }

        private string GetExePath(int pid)
        {
            if (pid <= 0) return null;
            DateTime at;
            string cached;
            if (_exeCache.TryGetValue(pid, out cached) && _exeCacheAt.TryGetValue(pid, out at)
                && (DateTime.UtcNow - at).TotalSeconds < 15) return cached;
            string path = Net.GetProcessPath(pid);
            if (path == null)
            {
                try { path = Process.GetProcessById(pid).MainModule.FileName; } catch { }
            }
            _exeCache[pid] = path;
            _exeCacheAt[pid] = DateTime.UtcNow;
            if (_exeCache.Count > 800) { _exeCache.Clear(); _exeCacheAt.Clear(); }
            return path;
        }

        // ---------------- process watcher ----------------
        private void ProcessTick()
        {
            TargetRecord[] targets = _store.Targets;
            bool anyProcess = false;
            for (int i = 0; i < targets.Length; i++) if (targets[i].Enabled && targets[i].Type == "process") { anyProcess = true; break; }
            if (!anyProcess) return;

            List<TcpConnection> conns = Net.GetTcpConnections();
            Dictionary<int, List<TcpConnection>> byPid = new Dictionary<int, List<TcpConnection>>();
            for (int i = 0; i < conns.Count; i++)
            {
                TcpConnection c = conns[i];
                if (c.State != Net.MIB_TCP_STATE_ESTAB) continue;
                if (string.IsNullOrEmpty(c.RemoteAddress) || c.RemoteAddress == "0.0.0.0") continue;
                if (Net.IsLocalIp(c.RemoteAddress)) continue;
                List<TcpConnection> list;
                if (!byPid.TryGetValue(c.Pid, out list)) { list = new List<TcpConnection>(); byPid[c.Pid] = list; }
                list.Add(c);
            }

            for (int i = 0; i < targets.Length; i++)
            {
                TargetRecord t = targets[i];
                if (!t.Enabled || t.Type != "process") continue;
                List<int> pids = FindProcessIds(t);
                if (pids.Count == 0)
                {
                    SetProcessStatus(t.Id, "ProcessStopped");
                    continue;
                }
                bool fallback = FailoverFor(t.Gateway);
                string role = fallback ? Rules.GatewayMain : t.Gateway;
                AdapterInfo adapter = _routes.AdapterForRole(role);
                if (adapter == null || !adapter.IsUp)
                {
                    SetProcessStatus(t.Id, "GatewayDown");
                    continue;
                }
                _routes.RemoveSourceOnOtherGateway("process:" + t.Id, role);
                HashSet<string> ips = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                HashSet<string> added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int p = 0; p < pids.Count; p++)
                {
                    List<TcpConnection> list;
                    if (!byPid.TryGetValue(pids[p], out list)) continue;
                    for (int k = 0; k < list.Count; k++)
                    {
                        string ip = list[k].RemoteAddress;
                        if (ips.Contains(ip)) continue;
                        string reason;
                        string r = _routes.EnsureRoute(ip, 32, role, "process:" + t.Id, t.Value, false, out reason);
                        if (r == "added")
                        {
                            added.Add(ip);
                            Interlocked.Increment(ref _routesAdded);
                        }
                        if (r == "added" || r == "exists") ips.Add(ip);
                    }
                }
                if (ips.Count > 0)
                {
                    SetProcessStatus(t.Id, fallback ? "FallbackMain" : "Success");
                    Interlocked.Increment(ref _matched);
                    if (added.Count > 0 && _store.Config.ProcessReconnect) ResetConnections(added, new HashSet<int>(pids));
                }
                else
                {
                    SetProcessStatus(t.Id, "NoConnections");
                }
            }
        }

        private List<int> FindProcessIds(TargetRecord t)
        {
            List<int> ids = new List<int>();
            string name = (t.ProcessName ?? "").Trim();
            if (!string.IsNullOrEmpty(name))
            {
                Process[] procs = Process.GetProcessesByName(name);
                for (int i = 0; i < procs.Length; i++)
                {
                    try
                    {
                        if (!string.IsNullOrEmpty(t.ProcessPath))
                        {
                            string path = Net.GetProcessPath(procs[i].Id);
                            if (!string.IsNullOrEmpty(path) && !string.Equals(path, t.ProcessPath, StringComparison.OrdinalIgnoreCase)) continue;
                        }
                        ids.Add(procs[i].Id);
                    }
                    catch { }
                    finally { try { procs[i].Dispose(); } catch { } }
                }
                return ids;
            }
            // path-only rule: scan all processes (rare)
            Process[] all = Process.GetProcesses();
            for (int i = 0; i < all.Length; i++)
            {
                try
                {
                    string path = Net.GetProcessPath(all[i].Id);
                    if (!string.IsNullOrEmpty(path) && string.Equals(path, t.ProcessPath, StringComparison.OrdinalIgnoreCase)) ids.Add(all[i].Id);
                }
                catch { }
                finally { try { all[i].Dispose(); } catch { } }
            }
            return ids;
        }

        private void SetProcessStatus(int targetId, string status)
        {
            string prev;
            DateTime at;
            if (_pidStatus.TryGetValue(targetId, out prev) && prev == status
                && _pidStatusAt.TryGetValue(targetId, out at) && (DateTime.Now - at).TotalSeconds < 60) return;
            _pidStatus[targetId] = status;
            _pidStatusAt[targetId] = DateTime.Now;
            _store.UpdateTargetStatus(targetId, status, null, null);
        }

        private void ResetConnections(HashSet<string> ips, HashSet<int> pids)
        {
            if (pids == null || pids.Count == 0) return;
            HashSet<string> toReset = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            DateTime now = DateTime.Now;
            foreach (string ip in ips)
            {
                DateTime at;
                if (_resetAt.TryGetValue(ip, out at) && (now - at).TotalSeconds < 30) continue;
                toReset.Add(ip);
                _resetAt[ip] = now;
            }
            if (toReset.Count == 0) return;
            int n = _routes.ResetConnections(toReset, pids);
            Interlocked.Add(ref _tcpResets, n);
            if (n > 0) Log.Info("Engine", "为进程分流强制重置连接 " + n + " 条");
        }

        // ---------------- periodic reconcile ----------------
        private void ReconcileTick()
        {
            try
            {
                _routes.InvalidateAdapters();
                int fixedCount = _routes.Reconcile();
                HashSet<string> active = _routes.ActiveTcpIps();
                int expired = _routes.ExpireIdle(_store.Config.EngineTtlSeconds,
                    _store.Config.LiveRouteTtlSeconds, active, _store.Config.EngineMaxRoutes);
                if (fixedCount > 0 || expired > 0) _store.SaveRoutesNowPublic();
            }
            catch (Exception ex)
            {
                Log.Warn("Engine", "路由对账失败: " + ex.Message);
            }
        }

        // ---------------- full apply ----------------
        private void FullApply(string reason)
        {
            if (_stop) return;
            AppConfig cfg = _store.Config;
            List<string> errors = cfg.Validate();
            if (errors.Count > 0)
            {
                _lastApplyResult = "configInvalid";
                _mode = "configInvalid";
                _lastError = "配置不完整";
                return;
            }
            if (_mode == "configInvalid") _mode = _watcher != null && _watcher.Running ? "etw" : "polling";
            DateTime started = DateTime.Now;
            _lastApplyResult = "running (" + reason + ")";
            Log.Info("Engine", "开始应用规则: " + reason);
            try
            {
                _resolver.InvalidateAdapters();
                ApplyExclusions();
                ApplyIpTargets();
                ApplyDomainTargets();
                ApplyProcessTargets();
                _routes.Reconcile();
                PruneOrphanRoutes();
                _lastApplyAt = DateTime.Now;
                _lastApplyResult = "ok (" + reason + ", " + (int)(DateTime.Now - started).TotalSeconds + "s)";
                Log.Info("Engine", "规则应用完成: " + _lastApplyResult);
            }
            catch (Exception ex)
            {
                _errors++;
                _lastApplyResult = "error: " + ex.Message;
                Log.Error("Engine", "规则应用异常: " + ex.Message);
            }
        }

        private void WarmDomainTargetCache()
        {
            // Resolve exact targets concurrently so the serial route-writing loop
            // below only performs cache hits. Route table writes stay serial.
            TargetRecord[] targets = _store.Targets;
            List<TargetRecord> work = new List<TargetRecord>();
            for (int i = 0; i < targets.Length; i++)
            {
                TargetRecord t = targets[i];
                if (!t.Enabled || t.Type != "domain" || t.Value.IndexOf('*') >= 0) continue;
                if (!_store.ExclusionsPaused && _store.IsExcluded(t.Value, null)) continue;
                work.Add(t);
            }
            if (work.Count < 2) return;
            try
            {
                Parallel.For(0, work.Count, new ParallelOptions { MaxDegreeOfParallelism = 6 }, delegate(int i)
                {
                    try
                    {
                        TargetRecord t = work[i];
                        string err;
                        int ttl;
                        _resolver.ResolveTarget(t, FailoverFor(t.Gateway), out err, out ttl);
                    }
                    catch { }
                });
            }
            catch (Exception ex)
            {
                Log.Warn("Target", "域名目标并行预热失败: " + ex.Message);
            }
        }

        private void ApplyDomainTargets()
        {
            WarmDomainTargetCache();
            TargetRecord[] targets = _store.Targets;
            for (int i = 0; i < targets.Length; i++)
            {
                TargetRecord t = targets[i];
                if (!t.Enabled || t.Type != "domain") continue;
                if (_stop) return;
                if (!_store.ExclusionsPaused && _store.IsExcluded(t.Value, null))
                {
                    _store.UpdateTargetStatus(t.Id, "Excluded", null, "命中排除规则，走主网关");
                    continue;
                }
                if (t.Value.IndexOf('*') >= 0)
                {
                    bool wildcardFallback = FailoverFor(t.Gateway);
                    string wildcardRole = wildcardFallback ? Rules.GatewayMain : t.Gateway;
                    AdapterInfo wildcardAdapter = _routes.AdapterForRole(wildcardRole);
                    if (wildcardAdapter == null || !wildcardAdapter.IsUp)
                    {
                        _store.UpdateTargetStatus(t.Id, "GatewayDown", null, "出口网卡不可用");
                        continue;
                    }
                    List<string> observed = ObservedIps(t);
                    if (observed.Count == 0)
                    {
                        _store.UpdateTargetStatus(t.Id, "WildcardLive", null,
                            _mode == "etw"
                                ? "通配符规则按实时 DNS 事件生效；当前没有可复用 IP"
                                : "轮询模式：通配符目标暂无已观察 IP，建议改用精确域名");
                        continue;
                    }
                    string liveSource = "target-live:" + t.Id;
                    // Migrate wildcard routes owned by V4.6 (bare target:<id>) to an
                    // explicitly live source so the dedicated live TTL applies.
                    _routes.RemoveBySource("target:" + t.Id);
                    _routes.RemoveSourceOnOtherGateway(liveSource, wildcardRole);
                    HashSet<string> wildcardSet = new HashSet<string>(observed, StringComparer.OrdinalIgnoreCase);
                    RemoveStaleRoutes(liveSource, wildcardSet);
                    int wildcardOk = 0;
                    for (int k = 0; k < observed.Count; k++)
                    {
                        string reason;
                        string r = _routes.EnsureRoute(observed[k], 32, wildcardRole, liveSource, t.Value, true, out reason);
                        if (r == "added" || r == "exists") wildcardOk++;
                        else if (r == "error") Interlocked.Increment(ref _errors);
                    }
                    string wildcardStatus = wildcardOk > 0
                        ? (wildcardFallback ? "FallbackMain" : "WildcardLive")
                        : "Failed";
                    string wildcardDetail = _mode == "etw"
                        ? "按最近 DNS 事件维持 " + wildcardOk + " 条路由"
                        : "轮询模式：按最近观察 IP 维持 " + wildcardOk + " 条路由，建议改用精确域名";
                    if (wildcardFallback && wildcardDetail.IndexOf("次网关", StringComparison.OrdinalIgnoreCase) < 0)
                        wildcardDetail = "次网关离线，临时走主网关；" + wildcardDetail;
                    _store.UpdateTargetStatus(t.Id, wildcardStatus, string.Join(",", observed.ToArray()), wildcardDetail);
                    continue;
                }
                bool fallback = FailoverFor(t.Gateway);
                string role = fallback ? Rules.GatewayMain : t.Gateway;
                AdapterInfo adapter = _routes.AdapterForRole(role);
                if (adapter == null || !adapter.IsUp)
                {
                    _store.UpdateTargetStatus(t.Id, "GatewayDown", null, "出口网卡不可用");
                    continue;
                }
                // A target can be edited from wildcard to exact. Drop the old
                // live-source routes so they cannot outlive the wildcard rule.
                _routes.RemoveBySource("target-live:" + t.Id);
                string err;
                int ttl;
                List<string> ips = _resolver.ResolveTarget(t, fallback, out err, out ttl);
                if (ips.Count == 0)
                {
                    _store.UpdateTargetStatus(t.Id, "Failed", null, err);
                    Log.Warn("Target", "域名解析失败: " + t.Value + " (" + err + ")");
                    continue;
                }
                List<string> safeIps = new List<string>();
                for (int k = 0; k < ips.Count; k++)
                    if (!_resolver.IsDnsInfrastructureIp(ips[k])) safeIps.Add(ips[k]);
                if (safeIps.Count == 0)
                {
                    _store.UpdateTargetStatus(t.Id, "Failed", null, "解析结果均为 DNS 基础设施地址，已拒绝分流");
                    Log.Warn("Target", "拒绝域名目标 " + t.Value + "：解析结果均为 DNS 服务器地址");
                    continue;
                }
                ips = safeIps;
                HashSet<string> set = new HashSet<string>(ips, StringComparer.OrdinalIgnoreCase);
                _routes.RemoveSourceOnOtherGateway("target:" + t.Id, role);
                RemoveStaleRoutes("target:" + t.Id, set);
                int ok = 0;
                for (int k = 0; k < ips.Count; k++)
                {
                    string reason;
                    string r = _routes.EnsureRoute(ips[k], 32, role, "target:" + t.Id, t.Value, true, out reason);
                    if (r == "added" || r == "exists") ok++;
                    else if (r == "error") Interlocked.Increment(ref _errors);
                }
                string status = ok == ips.Count ? (fallback ? "FallbackMain" : "Success") : (ok > 0 ? "Partial" : "Failed");
                string targetDetail = fallback ? "次网关离线，临时走主网关" : null;
                _store.UpdateTargetStatus(t.Id, status, string.Join(",", ips.ToArray()), targetDetail);
                Log.Info("Target", "域名目标 " + t.Value + " -> " + ok + "/" + ips.Count + " 条路由 (" + role + (fallback ? ", fallback" : "") + ")");
            }
        }

        private void ApplyIpTargets()
        {
            TargetRecord[] targets = _store.Targets;
            for (int i = 0; i < targets.Length; i++)
            {
                TargetRecord t = targets[i];
                if (!t.Enabled || t.Type != "ip") continue;
                if (_stop) return;
                uint net;
                int prefix;
                if (!Rules.TryParseCidr(t.Value, out net, out prefix))
                {
                    _store.UpdateTargetStatus(t.Id, "Failed", null, "IP/CIDR 无效");
                    continue;
                }
                bool fallback = FailoverFor(t.Gateway);
                string role = fallback ? Rules.GatewayMain : t.Gateway;
                AdapterInfo adapter = _routes.AdapterForRole(role);
                if (adapter == null || !adapter.IsUp)
                {
                    _store.UpdateTargetStatus(t.Id, "GatewayDown", null, "出口网卡不可用");
                    continue;
                }
                string dest = Rules.UintToIp(net);
                _routes.RemoveSourceOnOtherGateway("target:" + t.Id, role);
                string reason;
                string r = _routes.EnsureRoute(dest, prefix, role, "target:" + t.Id, t.Value, true, out reason);
                string status;
                if (r == "added" || r == "exists") status = fallback ? "FallbackMain" : "Success";
                else status = (r == "excluded" ? "Excluded" : "Failed");
                if (r == "error") Interlocked.Increment(ref _errors);
                _store.UpdateTargetStatus(t.Id, status, prefix == 32 ? dest : dest + "/" + prefix, fallback ? "次网关离线，临时走主网关" : reason);
            }
        }

        private void ApplyProcessTargets()
        {
            TargetRecord[] targets = _store.Targets;
            bool any = false;
            for (int i = 0; i < targets.Length; i++) if (targets[i].Enabled && targets[i].Type == "process") { any = true; break; }
            if (!any) return;
            List<TcpConnection> conns = Net.GetTcpConnections();
            for (int i = 0; i < targets.Length; i++)
            {
                TargetRecord t = targets[i];
                if (!t.Enabled || t.Type != "process") continue;
                if (_stop) return;
                List<int> pids = FindProcessIds(t);
                if (pids.Count == 0) { _store.UpdateTargetStatus(t.Id, "ProcessStopped", null, null); continue; }
                HashSet<int> pidset = new HashSet<int>(pids);
                HashSet<string> ips = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int c = 0; c < conns.Count; c++)
                {
                    TcpConnection conn = conns[c];
                    if (conn.State != Net.MIB_TCP_STATE_ESTAB) continue;
                    if (!pidset.Contains(conn.Pid)) continue;
                    if (Net.IsLocalIp(conn.RemoteAddress)) continue;
                    ips.Add(conn.RemoteAddress);
                }
                if (ips.Count == 0)
                {
                    _store.UpdateTargetStatus(t.Id, "NoConnections", null, null);
                    continue;
                }
                bool fallback = FailoverFor(t.Gateway);
                string role = fallback ? Rules.GatewayMain : t.Gateway;
                AdapterInfo processAdapter = _routes.AdapterForRole(role);
                if (processAdapter == null || !processAdapter.IsUp)
                {
                    _store.UpdateTargetStatus(t.Id, "GatewayDown", null, "出口网卡不可用");
                    continue;
                }
                _routes.RemoveSourceOnOtherGateway("process:" + t.Id, role);
                RemoveStaleRoutes("process:" + t.Id, ips);
                int ok = 0;
                foreach (string ip in ips)
                {
                    string reason;
                    string r = _routes.EnsureRoute(ip, 32, role, "process:" + t.Id, t.Value, false, out reason);
                    if (r == "added" || r == "exists") ok++;
                    else if (r == "error") Interlocked.Increment(ref _errors);
                }
                string processStatus = ok > 0 ? (fallback ? "FallbackMain" : "Success") : "Failed";
                _store.UpdateTargetStatus(t.Id, processStatus, string.Join(",", new List<string>(ips).ToArray()), fallback ? "次网关离线，临时走主网关" : null);
                Log.Info("Process", "进程目标 " + t.Value + " (" + pids.Count + " 个进程) -> " + ok + " 条路由 (" + role + (fallback ? ", fallback" : "") + ")");
            }
        }

        private void RecordObservedIps(TargetRecord target, string[] ips)
        {
            if (target == null || ips == null || ips.Length == 0) return;
            int max = Math.Max(1, _store.Config.MaxIpsPerDomain);
            DateTime now = DateTime.UtcNow;
            bool persist = false;
            lock (_observedLock)
            {
                Dictionary<string, DateTime> set;
                if (!_observedIps.TryGetValue(target.Id, out set))
                {
                    set = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
                    _observedIps[target.Id] = set;
                }
                List<string> stale = new List<string>();
                foreach (KeyValuePair<string, DateTime> kv in set)
                    if ((now - kv.Value).TotalMinutes > 30) stale.Add(kv.Key);
                for (int i = 0; i < stale.Count; i++) set.Remove(stale[i]);
                for (int i = 0; i < ips.Length && set.Count < max * 2; i++)
                {
                    string ip = ips[i];
                    if (!Rules.IsIpv4(ip) || Rules.IsUnroutableDnsResult(ip)) continue;
                    if (_resolver.IsDnsInfrastructureIp(ip)) continue;
                    set[ip] = now;
                }
                DateTime last;
                if (!_observedPersistAt.TryGetValue(target.Id, out last) || (now - last).TotalSeconds >= 30)
                {
                    _observedPersistAt[target.Id] = now;
                    persist = true;
                }
            }
            if (!persist) return;
            List<string> snapshot = ObservedIps(target);
            if (snapshot.Count == 0) return;
            // Persist for the polling fallback after an ETW/service restart.
            _store.UpdateTargetStatus(target.Id, null, string.Join(",", snapshot.ToArray()), null);
        }

        private List<string> ObservedIps(TargetRecord target)
        {
            List<string> result = new List<string>();
            if (target == null) return result;
            int max = Math.Max(1, _store.Config.MaxIpsPerDomain);
            DateTime now = DateTime.UtcNow;
            lock (_observedLock)
            {
                Dictionary<string, DateTime> set;
                if (_observedIps.TryGetValue(target.Id, out set))
                {
                    List<string> stale = new List<string>();
                    foreach (KeyValuePair<string, DateTime> kv in set)
                    {
                        if ((now - kv.Value).TotalMinutes > 30) stale.Add(kv.Key);
                        else if (Rules.IsIpv4(kv.Key) && !Rules.IsUnroutableDnsResult(kv.Key)
                            && !_resolver.IsDnsInfrastructureIp(kv.Key)) result.Add(kv.Key);
                    }
                    for (int i = 0; i < stale.Count; i++) set.Remove(stale[i]);
                }
            }
            if (result.Count == 0 && !string.IsNullOrEmpty(target.LastResolvedIps))
            {
                string[] parts = target.LastResolvedIps.Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < parts.Length; i++)
                {
                    string ip = parts[i].Trim();
                    if (Rules.IsIpv4(ip) && !Rules.IsUnroutableDnsResult(ip)
                        && !_resolver.IsDnsInfrastructureIp(ip) && !result.Contains(ip)) result.Add(ip);
                }
            }
            if (result.Count > max)
            {
                List<string> trimmed = new List<string>();
                for (int i = 0; i < max; i++) trimmed.Add(result[i]);
                return trimmed;
            }
            return result;
        }

        private void ApplyExclusions()
        {
            AppConfig cfg = _store.Config;
            ExcludeRecord[] excludes = _store.Excludes;
            List<KeyValuePair<string, string>> mappings = new List<KeyValuePair<string, string>>();
            HashSet<string> mappedPatterns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (_store.ExclusionsPaused)
            {
                _routes.RemoveBySource("exclude");
                _routes.RemoveBySource("exclude-live");
                string hostError;
                Hosts.Clear(out hostError);
                Log.Info("Exclude", "排除规则处于暂停状态，仅清理已有路由与 hosts");
                return;
            }

            // Classify first, then resolve all exact domains concurrently. Nothing is
            // removed from the live route table until resolution has completed, so a
            // slow DNS server cannot leave a gap where excluded traffic is routed away.
            List<ExcludeRecord> ipExcludes = new List<ExcludeRecord>();
            List<ExcludeRecord> wildcardExcludes = new List<ExcludeRecord>();
            List<ExcludeRecord> domainExcludes = new List<ExcludeRecord>();
            for (int i = 0; i < excludes.Length; i++)
            {
                ExcludeRecord e = excludes[i];
                if (!e.Enabled) continue;
                if (e.Type == "ip") ipExcludes.Add(e);
                else if (e.Pattern.IndexOf('*') >= 0) wildcardExcludes.Add(e);
                else domainExcludes.Add(e);
            }
            for (int i = 0; i < wildcardExcludes.Count; i++)
                _store.UpdateExcludeStatus(wildcardExcludes[i].Id, "MatchOnly", null);
            HashSet<int> activeWildcardIds = new HashSet<int>();
            for (int i = 0; i < wildcardExcludes.Count; i++) activeWildcardIds.Add(wildcardExcludes[i].Id);

            List<string>[] resolved = new List<string>[domainExcludes.Count];
            string[] resolveErrors = new string[domainExcludes.Count];
            if (domainExcludes.Count > 0)
            {
                ParallelOptions options = new ParallelOptions();
                options.MaxDegreeOfParallelism = 6;
                try
                {
                    Parallel.For(0, domainExcludes.Count, options, delegate(int index)
                    {
                        string err;
                        int ttl;
                        resolved[index] = _resolver.ResolveExclude(domainExcludes[index].Pattern, out err, out ttl);
                        resolveErrors[index] = err;
                    });
                }
                catch (Exception ex)
                {
                    Log.Warn("Exclude", "并发解析异常，保留上一版排除路由: " + ex.Message);
                    return;
                }
            }

            bool anyDomainSuccess = false;
            for (int i = 0; i < domainExcludes.Count; i++)
                if (resolved[i] != null && resolved[i].Count > 0) { anyDomainSuccess = true; break; }

            if (domainExcludes.Count > 0 && !anyDomainSuccess)
            {
                // Keep the last known-good routes/hosts instead of black-holing every
                // excluded service during a temporary DNS outage.
                for (int i = 0; i < domainExcludes.Count; i++)
                {
                    _store.UpdateExcludeStatus(domainExcludes[i].Id, "Failed", domainExcludes[i].LastResolvedIps);
                    Log.Warn("Exclude", "排除域名解析失败: " + domainExcludes[i].Pattern
                        + " (" + (string.IsNullOrEmpty(resolveErrors[i]) ? "dns.failed" : resolveErrors[i]) + ")，保留上一版");
                }
                return;
            }

            if (_stop) return;
            HashSet<string> failedPatterns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<int> preserveExcludeIds = new HashSet<int>();
            for (int i = 0; i < domainExcludes.Count; i++)
            {
                if (resolved[i] != null && resolved[i].Count > 0) continue;
                preserveExcludeIds.Add(domainExcludes[i].Id);
                failedPatterns.Add(domainExcludes[i].Pattern);
            }
            List<KeyValuePair<string, string>> oldHostMappings = new List<KeyValuePair<string, string>>();
            if (cfg.EnableHostsSync)
            {
                string oldHostError;
                oldHostMappings = Hosts.ReadMappings(out oldHostError);
                if (!string.IsNullOrEmpty(oldHostError)) Log.Warn("Exclude", "读取旧 hosts 映射失败: " + oldHostError);
            }
            _routes.RemoveBySourceExcept("exclude", preserveExcludeIds);
            // Keep live routes of wildcard rules (they may not be re-created by a
            // new DNS event because the OS DNS cache serves the next lookup) and
            // of exact rules whose resolution just failed. Successful exact rules
            // are replaced by the resolved routes below.
            HashSet<int> preserveLiveIds = new HashSet<int>(activeWildcardIds);
            foreach (int id in preserveExcludeIds) preserveLiveIds.Add(id);
            _routes.RemoveBySourceExcept("exclude-live", preserveLiveIds);

            for (int i = 0; i < ipExcludes.Count; i++)
            {
                ExcludeRecord e = ipExcludes[i];
                uint net;
                int prefix;
                if (!Rules.TryParseCidr(e.Pattern, out net, out prefix)) continue;
                string reason;
                string r = _routes.EnsureRoute(Rules.UintToIp(net), prefix,
                    Rules.GatewayMain, "exclude:" + e.Id, e.Pattern, true, out reason);
                _store.UpdateExcludeStatus(e.Id, (r == "added" || r == "exists") ? "Applied" : "Failed", "");
                if (r == "error") Interlocked.Increment(ref _errors);
            }

            for (int i = 0; i < domainExcludes.Count; i++)
            {
                ExcludeRecord e = domainExcludes[i];
                List<string> ips = resolved[i];
                if (ips == null || ips.Count == 0)
                {
                    _store.UpdateExcludeStatus(e.Id, "Failed", e.LastResolvedIps);
                    continue;
                }
                int ok = 0;
                for (int k = 0; k < ips.Count; k++)
                {
                    string reason;
                    string r = _routes.EnsureRoute(ips[k], 32, Rules.GatewayMain, "exclude:" + e.Id, e.Pattern, true, out reason);
                    if (r == "added" || r == "exists")
                    {
                        ok++;
                        // V1.4 pinned only the first address per hostname; pinning every
                        // CDN address keeps stale records alive far longer than needed.
                        if (!mappedPatterns.Contains(e.Pattern))
                        {
                            mappings.Add(new KeyValuePair<string, string>(ips[k], e.Pattern));
                            mappedPatterns.Add(e.Pattern);
                        }
                    }
                    else if (r == "error") Interlocked.Increment(ref _errors);
                }
                _store.UpdateExcludeStatus(e.Id, ok > 0 ? "Applied" : "Failed", string.Join(",", ips.ToArray()));
            }

            if (cfg.EnableHostsSync)
            {
                // Keep the previous hosts mapping for domains whose DNS failed in
                // this round; they have no fresh IP to pin but their last-known-good
                // mapping is still better than dropping the exclusion entirely.
                int kept = 0;
                for (int i = 0; i < oldHostMappings.Count; i++)
                {
                    KeyValuePair<string, string> kv = oldHostMappings[i];
                    if (!failedPatterns.Contains(kv.Value) || mappedPatterns.Contains(kv.Value)) continue;
                    mappings.Add(kv);
                    mappedPatterns.Add(kv.Value);
                    kept++;
                }
                string error;
                if (!Hosts.Apply(mappings, out error) && !string.IsNullOrEmpty(error))
                    Log.Warn("Exclude", "hosts 同步失败: " + error);
                if (kept > 0) Log.Info("Exclude", "hosts 保留上一版失败域名映射 " + kept + " 条");
            }
            else
            {
                string error;
                Hosts.Clear(out error);
            }
        }

        private void RemoveStaleRoutes(string source, HashSet<string> keep)
        {
            OwnedRouteRecord[] routes = _store.Routes;
            for (int i = 0; i < routes.Length; i++)
            {
                OwnedRouteRecord r = routes[i];
                if (!string.Equals(r.Source, source, StringComparison.OrdinalIgnoreCase)) continue;
                if (!keep.Contains(r.Destination))
                {
                    _routes.RemoveOwned(r);
                }
            }
        }

        private void PruneOrphanRoutes()
        {
            HashSet<int> validTargets = new HashSet<int>();
            TargetRecord[] targets = _store.Targets;
            for (int i = 0; i < targets.Length; i++) if (targets[i].Enabled) validTargets.Add(targets[i].Id);
            HashSet<int> validExcludes = new HashSet<int>();
            ExcludeRecord[] excludes = _store.Excludes;
            for (int i = 0; i < excludes.Length; i++) if (excludes[i].Enabled) validExcludes.Add(excludes[i].Id);

            OwnedRouteRecord[] routes = _store.Routes;
            for (int i = 0; i < routes.Length; i++)
            {
                OwnedRouteRecord r = routes[i];
                if (r.Source == null) continue;
                if (r.Source.StartsWith("target:", StringComparison.OrdinalIgnoreCase)
                    || r.Source.StartsWith("target-live:", StringComparison.OrdinalIgnoreCase)
                    || r.Source.StartsWith("process:", StringComparison.OrdinalIgnoreCase))
                {
                    int id;
                    string txt = r.Source.Substring(r.Source.IndexOf(':') + 1);
                    if (int.TryParse(txt, out id) && !validTargets.Contains(id)) _routes.RemoveOwned(r);
                }
                else if (r.Source.StartsWith("exclude", StringComparison.OrdinalIgnoreCase))
                {
                    int id;
                    string txt = r.Source.IndexOf(':') > 0 ? r.Source.Substring(r.Source.IndexOf(':') + 1) : "0";
                    if (int.TryParse(txt, out id) && !validExcludes.Contains(id)) _routes.RemoveOwned(r);
                }
            }
        }

        // ---------------- status ----------------
        public Dictionary<string, object> StatusJson()
        {
            List<object> recent = new List<object>();
            lock (_eventLock)
            {
                int start = Math.Max(0, _recent.Count - 80);
                for (int i = _recent.Count - 1; i >= start; i--) recent.Add(_recent[i].ToJson());
            }
            List<object> buckets = new List<object>();
            lock (_eventLock)
            {
                for (int i = 0; i < _buckets.Length; i++) buckets.Add(_buckets[(_bucketIndex + 1 + i) % _buckets.Length]);
            }
            string etwDiag = "";
            try { if (_watcher != null) etwDiag = _watcher.Diagnostics(); } catch { }
            return J.Obj(
                "running", _running,
                "secondaryFailover", _secondaryFailover,
                "secondaryFailCount", _secondaryFailCount,
                "secondaryRecoverCount", _secondaryRecoverCount,
                "secondaryHealth", _secondaryHealth,
                "secondaryHealthDetail", _secondaryHealthDetail,
                "secondaryHealthAt", _secondaryHealthAt == DateTime.MinValue ? "" : _secondaryHealthAt.ToString("yyyy-MM-dd HH:mm:ss"),
                "gatewayNotice", _gatewayNotice,
                "gatewayNoticeAt", _gatewayNoticeAt == DateTime.MinValue ? "" : _gatewayNoticeAt.ToString("yyyy-MM-dd HH:mm:ss"),
                "mode", _mode,
                "startedAt", _startedAt == DateTime.MinValue ? "" : _startedAt.ToString("yyyy-MM-dd HH:mm:ss"),
                "uptimeSeconds", _startedAt == DateTime.MinValue ? 0 : (long)(DateTime.Now - _startedAt).TotalSeconds,
                "events", Interlocked.Read(ref _events),
                "decisions", Interlocked.Read(ref _decisions),
                "matched", Interlocked.Read(ref _matched),
                "routesAdded", Interlocked.Read(ref _routesAdded),
                "errors", Interlocked.Read(ref _errors),
                "tcpResets", Interlocked.Read(ref _tcpResets),
                "lastEventAt", _lastEventAt == DateTime.MinValue ? "" : _lastEventAt.ToString("yyyy-MM-dd HH:mm:ss"),
                "lastApplyAt", _lastApplyAt == DateTime.MinValue ? "" : _lastApplyAt.ToString("yyyy-MM-dd HH:mm:ss"),
                "lastApplyResult", _lastApplyResult,
                "lastError", _lastError,
                "applyBusy", Interlocked.CompareExchange(ref _applyBusy, 0, 0) == 1,
                "queueDepth", _watcher == null ? 0 : _watcher.Events.Count,
                "etwDiagnostics", etwDiag,
                "recent", recent,
                "buckets", buckets);
        }

        private void SaveRuntimeState()
        {
            try
            {
                Dictionary<string, object> state = _store.State;
                state["lastRunAt"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                state["engineMode"] = _mode;
                state["lastApplyAt"] = _lastApplyAt == DateTime.MinValue ? "" : _lastApplyAt.ToString("yyyy-MM-dd HH:mm:ss");
                state["lastApplyResult"] = _lastApplyResult;
                state["events"] = Interlocked.Read(ref _events);
                state["decisions"] = Interlocked.Read(ref _decisions);
                state["matched"] = Interlocked.Read(ref _matched);
                _store.SaveState();
            }
            catch { }
        }
    }
}
