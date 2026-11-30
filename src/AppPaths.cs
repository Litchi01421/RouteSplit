using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace RouteSplit.V4
{
    /// <summary>
    /// Single place that decides where the tool keeps its data. The service runs
    /// as SYSTEM so %ProgramData% is the stable location; a --data override (or
    /// ROUTESPLIT_DATA) keeps tests and portable runs isolated.
    /// </summary>
    public static class AppPaths
    {
        private static string _dataDir;
        private static string _installDir;

        public const string FolderName = "RouteSplit";

        public static string CommonAppData
        {
            get { return Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData); }
        }

        public static string DefaultDataDir
        {
            get { return Path.Combine(CommonAppData, FolderName); }
        }

        public static string ForBase(string baseDir)
        {
            return Path.Combine(baseDir, FolderName);
        }

        public static string DataDir
        {
            get
            {
                if (_dataDir == null)
                {
                    string env = Environment.GetEnvironmentVariable("ROUTESPLIT_DATA");
                    _dataDir = string.IsNullOrEmpty(env) ? DefaultDataDir : Path.GetFullPath(env);
                }
                return _dataDir;
            }
        }

        public static void UseDataDir(string dir)
        {
            if (!string.IsNullOrEmpty(dir)) _dataDir = Path.GetFullPath(dir);
        }

        public static string InstallDir
        {
            get
            {
                if (_installDir == null)
                {
                    string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                    _installDir = Path.Combine(pf, "RouteSplit");
                }
                return _installDir;
            }
        }

        public static string ExePath
        {
            get
            {
                try
                {
                    string path = System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName;
                    if (!string.IsNullOrEmpty(path) && File.Exists(path)) return path;
                }
                catch { }
                return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "RouteSplit.exe");
            }
        }

        public static string InstalledExePath
        {
            get { return Path.Combine(InstallDir, "RouteSplit.exe"); }
        }

        public static string ConfigFile { get { return Path.Combine(DataDir, "config.json"); } }
        public static string TargetsFile { get { return Path.Combine(DataDir, "targets.json"); } }
        public static string ExcludesFile { get { return Path.Combine(DataDir, "excludes.json"); } }
        public static string RoutesFile { get { return Path.Combine(DataDir, "owned_routes.json"); } }
        public static string StateFile { get { return Path.Combine(DataDir, "state.json"); } }
        public static string IpcFile { get { return Path.Combine(DataDir, "ipc.json"); } }
        public static string MetricsFile { get { return Path.Combine(DataDir, "metric_originals.json"); } }
        public static string HostsBackupFile { get { return Path.Combine(DataDir, "hosts.backup"); } }
        public static string LogDir { get { return Path.Combine(DataDir, "logs"); } }
        public static string BackupDir { get { return Path.Combine(DataDir, "backup"); } }
        public static string WebCacheDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RouteSplit", "edge"); } }

        public static string HostsFile
        {
            get
            {
                string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                return Path.Combine(win, "System32", "drivers", "etc", "hosts");
            }
        }

        public static void EnsureDataLayout()
        {
            FileIO.EnsureDir(DataDir);
            FileIO.EnsureDir(LogDir);
            FileIO.EnsureDir(BackupDir);
        }

    }
}
