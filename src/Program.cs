using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Threading;

namespace RouteSplit.V4
{
    internal static class Boot
    {
        public static void Trace(string message)
        {
            try
            {
                File.AppendAllText(Path.Combine(Path.GetTempPath(), "RouteSplit-boot.log"),
                    DateTime.Now.ToString("HH:mm:ss.fff") + " " + message + Environment.NewLine);
            }
            catch { }
        }
    }

    internal static class Program
    {
        public const string ProductName = "RouteSplit";
        public const string Version = "1.0.0";
        public const string Channel = "stable";
        public const string UiTitle = "RouteSplit · 双网关分流控制台";

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        internal static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

        internal const uint MB_OK = 0x0;
        internal const uint MB_ICONERROR = 0x10;
        internal const uint MB_ICONINFORMATION = 0x40;
        internal const uint MB_ICONQUESTION = 0x20;
        internal const uint MB_ICONWARNING = 0x30;
        internal const uint MB_YESNO = 0x4;
        internal const uint MB_DEFBUTTON2 = 0x100;

        [STAThread]
        internal static int Main(string[] args)
        {
            string mode = args.Length > 0 ? args[0].ToLowerInvariant() : "";
            bool silentFailure = mode == "--standalone" || mode == "--selftest" || mode == "--service";
            Boot.Trace("start mode=" + mode + " args=" + string.Join(" ", args));

            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
            {
                try
                {
                    Directory.CreateDirectory(AppPaths.LogDir);
                    File.AppendAllText(Path.Combine(AppPaths.LogDir, "crash.log"),
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " UNHANDLED " + e.ExceptionObject + Environment.NewLine);
                    Boot.Trace("unhandled " + e.ExceptionObject);
                }
                catch { }
            };

            try
            {
                string dataDir = null;
                for (int i = 0; i < args.Length - 1; i++)
                {
                    if (args[i] == "--data") dataDir = args[i + 1];
                }
                if (!string.IsNullOrEmpty(dataDir))
                {
                    AppPaths.UseDataDir(dataDir);
                    Boot.Trace("dataDir=" + AppPaths.DataDir);
                }

                switch (mode)
                {
                    case "--selftest":
                        return SelfTest.Run(args.Length > 1 && args[1].IndexOf("--") != 0 ? args[1] : null);
                    case "--service":
                        ServiceBase.Run(new RouteSplitWindowsService());
                        return 0;
                    case "--standalone":
                        return RunStandalone(args);
                    case "--install":
                        return Installer.Install(false);
                    case "--repair":
                        return Installer.Install(true);
                    case "--uninstall":
                        return Installer.Uninstall(HasArg(args, "--remove-data"));
                    case "--open-ui":
                    case "--ui":
                        return Launcher.Run();
                    case "--version":
                        try { Console.WriteLine(ProductName + " V" + Version + " (" + Channel + ")"); } catch { }
                        return 0;
                    default:
                        return Launcher.Run();
                }
            }
            catch (Exception ex)
            {
                Boot.Trace("fatal " + ex);
                try
                {
                    string path = Path.Combine(Path.GetTempPath(), "RouteSplit-crash.txt");
                    File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + Environment.NewLine + ex + Environment.NewLine);
                }
                catch { }
                if (!silentFailure)
                {
                    MessageBoxW(IntPtr.Zero, "RouteSplit 启动失败：\r\n\r\n" + ex.Message, "RouteSplit", MB_OK | MB_ICONERROR);
                }
                return 2;
            }
        }

        private static bool HasArg(string[] args, string name)
        {
            for (int i = 0; i < args.Length; i++) if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static int RunStandalone(string[] args)
        {
            int seconds = 0;
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == "--seconds") int.TryParse(args[i + 1], out seconds);
            }
            AppPaths.EnsureDataLayout();
            Boot.Trace("standalone ensure layout ok: " + AppPaths.DataDir);
            Backend backend = new Backend();
            backend.RunMode = "standalone";
            if (!backend.Start())
            {
                Boot.Trace("standalone backend start failed");
                try
                {
                    FileIO.WriteAtomic(Path.Combine(Path.GetTempPath(), "RouteSplit-standalone.json"),
                        Json.Pretty(J.Obj("ok", false, "error", "backend start failed", "dataDir", AppPaths.DataDir, "logDir", AppPaths.LogDir)));
                }
                catch { }
                return 3;
            }
            Boot.Trace("standalone backend started port=" + backend.Port);
            string result = Path.Combine(Path.GetTempPath(), "RouteSplit-standalone.json");
            try
            {
                FileIO.WriteAtomic(result, Json.Pretty(J.Obj(
                    "ok", true, "port", backend.Port, "token", backend.Token,
                    "pid", Process.GetCurrentProcess().Id, "dataDir", AppPaths.DataDir)));
            }
            catch { }
            if (seconds > 0) Thread.Sleep(seconds * 1000);
            else
            {
                ManualResetEvent stop = new ManualResetEvent(false);
                Console.CancelKeyPress += delegate(object s, ConsoleCancelEventArgs e) { e.Cancel = true; stop.Set(); };
                stop.WaitOne();
            }
            backend.Stop();
            return 0;
        }
    }

    public sealed class RouteSplitWindowsService : ServiceBase
    {
        private Backend _backend;
        private readonly object _sync = new object();

        public RouteSplitWindowsService()
        {
            ServiceName = Svc.ServiceName;
            CanStop = true;
            CanShutdown = true;
            CanHandlePowerEvent = false;
            CanHandleSessionChangeEvent = true;
        }

        protected override void OnStart(string[] args)
        {
            lock (_sync)
            {
                _backend = new Backend();
                if (!_backend.Start()) throw new InvalidOperationException("RouteSplit backend failed to start; see " + AppPaths.LogDir);
            }
        }

        protected override void OnStop()
        {
            lock (_sync)
            {
                if (_backend != null)
                {
                    _backend.Stop();
                    _backend = null;
                }
            }
        }

        protected override void OnShutdown()
        {
            OnStop();
            base.OnShutdown();
        }

        protected override void OnSessionChange(SessionChangeDescription changeDescription)
        {
            try
            {
                if (_backend != null && _backend.Engine != null
                    && (changeDescription.Reason == SessionChangeReason.SessionLogon
                        || changeDescription.Reason == SessionChangeReason.SessionUnlock
                        || changeDescription.Reason == SessionChangeReason.ConsoleConnect))
                {
                    _backend.Engine.OnNetworkChanged();
                }
            }
            catch { }
            base.OnSessionChange(changeDescription);
        }
    }
}

