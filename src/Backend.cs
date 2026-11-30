using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace RouteSplit.V4
{
    /// <summary>Wires the whole privileged stack together; shared by the service and --standalone.</summary>
    public sealed class Backend
    {
        public Store Store;
        public RouteManager Routes;
        public Resolver Resolver;
        public Engine Engine;
        public Api Api;
        public HttpServer Http;
        public string Token;
        public int Port;
        public DateTime StartedAt;
        public bool Running;
        public string RunMode = "service";

        public bool Start()
        {
            try
            {
                AppPaths.EnsureDataLayout();
                StartedAt = DateTime.Now;
                Store = new Store();
                Store.Load();
                AppConfig cfg = Store.Config;
                Log.Init(AppPaths.LogDir, cfg.EnableDetailedLogging ? "DEBUG" : "INFO", cfg.LogRetentionDays);
                Log.Info("Service", "RouteSplit " + Program.Version + " 正在启动，数据目录 " + AppPaths.DataDir);
                for (int i = 0; i < Store.LoadWarnings.Count; i++) Log.Warn("Data", Store.LoadWarnings[i]);

                Routes = new RouteManager(Store);
                Resolver = new Resolver(Store, Routes);
                Engine = new Engine(Store, Routes, Resolver);
                try
                {
                    System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += delegate { if (Engine != null) Engine.OnNetworkChanged(); };
                    System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged += delegate { if (Engine != null) Engine.OnNetworkChanged(); };
                }
                catch (Exception ex) { Log.Warn("Service", "订阅网络变化失败: " + ex.Message); }
                Token = Security.RandomHex(24);
                Api = new Api(this);
                Http = new HttpServer(Api.Handle, Token);
                if (!Http.Start(54124))
                {
                    Log.Error("Service", "本地界面端口启动失败");
                    return false;
                }
                Port = Http.Port;
                WriteIpc();
                Running = true;

                if (!cfg.IsReady)
                {
                    Log.Warn("Service", "网关配置不完整，等待向导配置: " + string.Join(",", cfg.Validate().ToArray()));
                }
                if (cfg.EngineEnabled) Engine.Start();
                else Log.Info("Service", "引擎未启用（EngineEnabled=false）");
                return true;
            }
            catch (Exception ex)
            {
                Boot.Trace("backend start exception " + ex);
                Log.Error("Service", "启动失败: " + ex);
                return false;
            }
        }

        public void Stop()
        {
            Running = false;
            try { if (Engine != null) Engine.Stop(); } catch (Exception ex) { Log.Warn("Service", "停止引擎失败: " + ex.Message); }
            try { if (Http != null) Http.Stop(); } catch { }
            try { FileIO.TryDelete(AppPaths.IpcFile); } catch { }
            try
            {
                if (Store != null)
                {
                    Store.FlushAll();
                    Store.Stop();
                }
            }
            catch { }
            Log.Info("Service", "RouteSplit 已停止");
        }

        private void WriteIpc()
        {
            try
            {
                Dictionary<string, object> ipc = J.Obj(
                    "app", "RouteSplit",
                    "version", Program.Version,
                    "port", Port,
                    "token", Token,
                    "pid", System.Diagnostics.Process.GetCurrentProcess().Id,
                    "startedAt", StartedAt.ToString("yyyy-MM-dd HH:mm:ss"),
                    "exePath", AppPaths.ExePath,
                    "installDir", AppPaths.InstallDir,
                    "dataDir", AppPaths.DataDir);
                FileIO.WriteAtomic(AppPaths.IpcFile, Json.Pretty(ipc));
                Svc.ProtectFile(AppPaths.IpcFile, Security.ReadInstallerSid());
            }
            catch (Exception ex)
            {
                Log.Warn("Service", "写入 ipc.json 失败: " + ex.Message);
            }
        }

        public static bool WaitForHttp(int timeoutSeconds, out int port, out string token)
        {
            port = 0;
            token = null;
            DateTime deadline = DateTime.Now.AddSeconds(timeoutSeconds);
            while (DateTime.Now < deadline)
            {
                try
                {
                    string text = FileIO.ReadTextOrNull(AppPaths.IpcFile);
                    if (text != null)
                    {
                        Dictionary<string, object> d = Json.AsDict(Json.Parse(text));
                        int p = Json.Int(d, "port", 0);
                        string t = Json.Str(d, "token", null);
                        if (p > 0 && !string.IsNullOrEmpty(t))
                        {
                            // A stale ipc file from a crashed process is possible; verify the endpoint.
                            if (PingOk(p, 800)) { port = p; token = t; return true; }
                        }
                    }
                }
                catch { }
                Thread.Sleep(400);
            }
            return false;
        }

        public static bool PingOk(int port, int timeoutMs)
        {
            try
            {
                using (System.Net.Sockets.TcpClient c = new System.Net.Sockets.TcpClient())
                {
                    IAsyncResult ar = c.BeginConnect(System.Net.IPAddress.Loopback, port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) return false;
                    c.EndConnect(ar);
                    return true;
                }
            }
            catch { return false; }
        }
    }
}
