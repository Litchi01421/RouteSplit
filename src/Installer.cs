using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace RouteSplit.V4
{
    /// <summary>
    /// One-time elevated install/uninstall. Installs a LocalSystem service (no
    /// console, no .bat, no scheduled task), then only the current V4 policy is used.
    /// </summary>
    public static class Installer
    {
        public static string ResultPath
        {
            get { return Path.Combine(Path.GetTempPath(), "RouteSplit-install-result.json"); }
        }

        public static int Install(bool repair)
        {
            if (!Elevation.IsElevated())
            {
                if (Elevation.RelaunchElevated(repair ? "--repair" : "--install")) return 0;
                Program.MessageBoxW(IntPtr.Zero, "安装后台服务需要管理员权限。", "RouteSplit", Program.MB_OK | Program.MB_ICONERROR);
                return 1;
            }

            string logPath = Path.Combine(AppPaths.LogDir, "install.log");
            ServiceStatusInfo status = Svc.Query();
            bool wasInstalled = status.Installed;
            int oldPid = wasInstalled ? status.ProcessId : 0;
            string target = AppPaths.InstalledExePath;
            string oldExe = null;
            try
            {
                Append(logPath, "=== " + (repair ? "repair" : "install") + " start " + FileIO.NowStamp() + " ===");
                Append(logPath, "user=" + Environment.UserDomainName + "\\" + Environment.UserName + " elevated=" + Elevation.IsElevated());
                if (wasInstalled) Append(logPath, "existing service state=" + status.State + " pid=" + oldPid);
                string stopError = "";
                bool stopped = true;
                if (wasInstalled && !Svc.StopServiceByName(out stopError)) stopped = false;
                if (!stopped)
                {
                    Append(logPath, "stop service warning: " + stopError + " (pid=" + oldPid + ")");
                    if (oldPid <= 0) throw new InvalidOperationException("停止旧服务失败: " + stopError);
                }
                if (oldPid > 0 && !Svc.WaitForProcessExit(oldPid, 15000))
                {
                    Append(logPath, "old service process " + oldPid + " still alive after 15s; forcing termination");
                    if (!Svc.KillProcess(oldPid) || !Svc.WaitForProcessExit(oldPid, 5000))
                        throw new InvalidOperationException("旧服务进程未退出，无法安全更新 EXE (pid=" + oldPid + ")");
                    Append(logPath, "old service process " + oldPid + " terminated");
                }

                string source = AppPaths.ExePath;
                FileIO.EnsureDir(AppPaths.InstallDir);
                bool samePath = string.Equals(Path.GetFullPath(source), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase);
                if (!samePath)
                {
                    CleanupStaleUpdateFiles(target);
                    oldExe = ReplaceExecutable(source, target);
                    Append(logPath, "installed exe: " + target + (oldExe == null ? "" : " (previous moved to " + oldExe + ")"));
                }

                AppPaths.EnsureDataLayout();
                Security.WriteInstallInfo(AppPaths.InstallDir);
                Log.Init(AppPaths.LogDir, "INFO", 14);

                Store store = new Store();
                store.Load();
                store.FlushAll();
                store.StopTimer();
                Svc.ProtectDataDir(AppPaths.DataDir);

                string err;
                if (!Svc.Install(target, out err)) throw new InvalidOperationException("安装服务失败: " + err);
                Append(logPath, "service installed, waiting for API");

                int port;
                string token;
                if (!Backend.WaitForHttp(45, out port, out token)) throw new InvalidOperationException("后台服务 45 秒内未就绪");
                string version;
                if (!Launcher.Ping(port, out version)) throw new InvalidOperationException("后台服务未通过健康检查");

                Svc.CreateShortcut(Svc.StartMenuShortcut(), target);
                Svc.CreateShortcut(Path.Combine(Path.GetDirectoryName(Svc.StartMenuShortcut()), "卸载 RouteSplit.lnk"), target, "--uninstall");
                Svc.CreateShortcut(Svc.DesktopShortcut(), target);
                Svc.RefreshShellIcons();
                if (oldExe != null && File.Exists(oldExe))
                {
                    try { File.Delete(oldExe); }
                    catch { Svc.ScheduleDelete(oldExe); }
                }

                WriteResult(true, null, port, logPath);
                Append(logPath, "=== install ok, port=" + port + " ===");
                return 0;
            }
            catch (Exception ex)
            {
                Append(logPath, "INSTALL FAILED: " + ex);
                if (wasInstalled)
                {
                    try
                    {
                        if (oldExe != null && File.Exists(oldExe))
                        {
                            if (RestorePreviousExecutable(target, oldExe))
                                Append(logPath, "restored previous exe after failed upgrade");
                            else
                                Append(logPath, "restore previous exe failed; previous file kept at " + oldExe);
                        }
                        string recoveryError;
                        if (Svc.Install(target, out recoveryError))
                            Append(logPath, "previous service restored and restarted");
                        else
                            Append(logPath, "service restore failed: " + recoveryError);
                    }
                    catch (Exception rex)
                    {
                        Append(logPath, "service restore exception: " + rex.Message);
                    }
                }
                else
                {
                    string ignored;
                    try { Svc.Uninstall(out ignored); } catch { }
                }
                WriteResult(false, ex.Message, 0, logPath);
                if (repair)
                    Program.MessageBoxW(IntPtr.Zero, "修复服务失败：\r\n" + ex.Message + "\r\n\r\n日志：" + logPath,
                        "RouteSplit", Program.MB_OK | Program.MB_ICONERROR);
                return 2;
            }
        }

        internal static string ReplaceExecutable(string source, string target)
        {
            string stamp = DateTime.Now.ToString("yyyyMMddHHmmssfff");
            string newExe = target + ".new-" + stamp;
            string oldExe = null;

            // Copy first: the running image remains untouched if this step fails.
            try
            {
                if (!TryCopy(source, newExe, 8, 250))
                    throw new IOException("无法写入新版本程序文件: " + newExe);
            }
            catch
            {
                TryDelete(newExe);
                throw;
            }

            if (File.Exists(target))
            {
                oldExe = target + ".old-" + stamp;
                if (!TryMove(target, oldExe, 80, 250))
                {
                    TryDelete(newExe);
                    throw new IOException("无法替换正在使用的程序文件，请确认服务已停止后重试: " + target);
                }
            }

            if (!TryMove(newExe, target, 20, 250))
            {
                TryDelete(newExe);
                if (oldExe != null && File.Exists(oldExe))
                {
                    try { File.Move(oldExe, target); } catch { }
                }
                throw new IOException("无法写入目标程序文件: " + target);
            }
            return oldExe;
        }

        private static bool RestorePreviousExecutable(string target, string oldExe)
        {
            string stamp = DateTime.Now.ToString("yyyyMMddHHmmssfff");
            string failed = target + ".failed-" + stamp;
            string stopError;
            try { Svc.StopServiceByName(out stopError); } catch { }
            if (File.Exists(target) && !TryMove(target, failed, 40, 250))
            {
                try { File.Delete(target); } catch { }
            }
            if (TryMove(oldExe, target, 40, 250))
            {
                TryDelete(failed);
                return true;
            }
            // Never leave the install directory without an executable if we can help it.
            if (!File.Exists(target) && File.Exists(failed))
            {
                try { File.Move(failed, target); } catch { }
            }
            return false;
        }

        private static void CleanupStaleUpdateFiles(string target)
        {
            try
            {
                string dir = Path.GetDirectoryName(target);
                string name = Path.GetFileName(target);
                if (!Directory.Exists(dir)) return;
                string[] files = Directory.GetFiles(dir, name + ".*");
                for (int i = 0; i < files.Length; i++)
                {
                    string n = Path.GetFileName(files[i]);
                    if (n.StartsWith(name + ".new-", StringComparison.OrdinalIgnoreCase) ||
                        n.StartsWith(name + ".old-", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(n, name + ".new", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(n, name + ".rollback", StringComparison.OrdinalIgnoreCase))
                    {
                        TryDelete(files[i]);
                    }
                }
            }
            catch { }
        }

        private static bool TryCopy(string source, string target, int attempts, int delayMs)
        {
            for (int i = 0; i < attempts; i++)
            {
                try { File.Copy(source, target, true); return true; }
                catch (IOException) { Thread.Sleep(delayMs); }
                catch (UnauthorizedAccessException) { Thread.Sleep(delayMs); }
            }
            return false;
        }

        private static bool TryMove(string source, string target, int attempts, int delayMs)
        {
            for (int i = 0; i < attempts; i++)
            {
                try { File.Move(source, target); return true; }
                catch (IOException) { Thread.Sleep(delayMs); }
                catch (UnauthorizedAccessException) { Thread.Sleep(delayMs); }
            }
            return false;
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        public static bool SpawnUninstall(bool removeData, out string error)
        {
            error = null;
            try
            {
                string exe = AppPaths.ExePath;
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = exe;
                psi.Arguments = "--uninstall --silent" + (removeData ? " --remove-data" : "");
                psi.WorkingDirectory = Path.GetDirectoryName(exe);
                psi.CreateNoWindow = true;
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                if (Elevation.IsElevated())
                {
                    psi.UseShellExecute = false;
                }
                else
                {
                    // The standalone UI may not be elevated; let Windows show one UAC prompt.
                    psi.UseShellExecute = true;
                    psi.Verb = "runas";
                }
                Process.Start(psi);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public static int Uninstall(bool removeData)
        {
            if (!Elevation.IsElevated())
            {
                string elevatedArgs = "--uninstall" + (removeData ? " --remove-data" : "");
                if (Elevation.RelaunchElevated(elevatedArgs)) return 0;
                Program.MessageBoxW(IntPtr.Zero, "卸载需要管理员权限。", "RouteSplit", Program.MB_OK | Program.MB_ICONERROR);
                return 1;
            }

            string logPath = Path.Combine(AppPaths.LogDir, "install.log");
            try
            {
                Append(logPath, "=== uninstall start " + FileIO.NowStamp() + " ===");
                // Let the API finish its HTTP response before the service disappears.
                if (HasArg(Environment.GetCommandLineArgs(), "--silent")) Thread.Sleep(1200);

                string err;
                Svc.StopServiceByName(out err);
                Thread.Sleep(800);

                try
                {
                    if (Directory.Exists(AppPaths.DataDir))
                    {
                        Store store = new Store();
                        store.Load();
                        RouteManager routes = new RouteManager(store);
                        routes.RemoveAllOwned();
                        string summary;
                        routes.RestoreInterfaceMetrics(out summary);
                        string hostsError;
                        Hosts.Clear(out hostsError);
                        store.FlushAll();
                        Append(logPath, "routes/hosts/metrics cleaned");
                    }
                }
                catch (Exception ex) { Append(logPath, "route cleanup warning: " + ex.Message); }

                Svc.Uninstall(out err);
                FileIO.TryDelete(Svc.StartMenuShortcut());
                FileIO.TryDelete(Path.Combine(Path.GetDirectoryName(Svc.StartMenuShortcut()), "卸载 RouteSplit.lnk"));
                FileIO.TryDelete(Svc.DesktopShortcut());
                FileIO.TryDelete(Svc.UserDesktopShortcut());

                string installedExe = AppPaths.InstalledExePath;
                bool runningFromInstall = string.Equals(Path.GetFullPath(AppPaths.ExePath), Path.GetFullPath(installedExe), StringComparison.OrdinalIgnoreCase);
                string movedSelf = null;
                if (runningFromInstall && File.Exists(installedExe))
                {
                    // The running image cannot be deleted, but it CAN be renamed.
                    // Move it out of InstallDir so the directory itself can be removed.
                    string tempSelf = Path.Combine(Path.GetTempPath(), "RouteSplit-uninstall-" + Process.GetCurrentProcess().Id + ".exe");
                    try { File.Move(installedExe, tempSelf); movedSelf = tempSelf; }
                    catch { Svc.ScheduleDelete(installedExe); }
                }
                else if (File.Exists(installedExe))
                {
                    try { File.Delete(installedExe); }
                    catch { Svc.ScheduleDelete(installedExe); }
                }
                if (movedSelf != null) Svc.ScheduleDelete(movedSelf);
                try { Directory.Delete(AppPaths.InstallDir, true); } catch { }

                if (removeData)
                {
                    try { Directory.Delete(AppPaths.DataDir, true); } catch { }
                    try { Directory.Delete(Path.GetDirectoryName(AppPaths.WebCacheDir), true); } catch { }
                }

                if (!HasArg(Environment.GetCommandLineArgs(), "--silent"))
                {
                    Program.MessageBoxW(IntPtr.Zero,
                        "RouteSplit 已卸载。\r\n\r\n" +
                        (removeData ? "配置与日志已删除。" : "配置与日志保留在：\r\n" + AppPaths.DataDir) +
                        (movedSelf != null ? "\r\n\r\n（程序文件将在下次重启后清理）" : ""),
                        "RouteSplit", Program.MB_OK | Program.MB_ICONINFORMATION);
                }
                return 0;
            }
            catch (Exception ex)
            {
                Append(logPath, "UNINSTALL FAILED: " + ex);
                Program.MessageBoxW(IntPtr.Zero, "卸载失败：\r\n" + ex.Message, "RouteSplit", Program.MB_OK | Program.MB_ICONERROR);
                return 2;
            }
        }

        private static bool HasArg(string[] args, string name)
        {
            for (int i = 0; i < args.Length; i++) if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static void WriteResult(bool ok, string error, int port, string logPath)
        {
            try
            {
                Dictionary<string, object> d = J.Obj(
                    "ok", ok,
                    "error", error ?? "",
                    "port", port,
                    "installDir", AppPaths.InstallDir,
                    "log", logPath,
                    "time", FileIO.NowStamp());
                FileIO.WriteAtomic(ResultPath, Json.Pretty(d));
            }
            catch { }
        }

        private static void Append(string path, string text)
        {
            try
            {
                FileIO.EnsureDir(Path.GetDirectoryName(path));
                File.AppendAllText(path, DateTime.Now.ToString("HH:mm:ss.fff") + " " + text + Environment.NewLine);
            }
            catch { }
        }
    }
}
