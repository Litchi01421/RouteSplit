using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace RouteSplit.V4
{
    public sealed class ServiceStatusInfo
    {
        public bool Installed;
        public string State = "notInstalled";
        public bool AutoStart;
        public int ProcessId;
        public string BinaryPath = "";
    }

    /// <summary>
    /// SCM install/uninstall without sc.exe. Also hosts the cleanup of the legacy
    /// V1.4/V3 scheduled tasks, run keys and launcher processes that caused the
    /// visible console window at boot.
    /// </summary>
    public static class Svc
    {
        public const string ServiceName = "RouteSplit";
        public const string DisplayName = "RouteSplit 分流服务";
        public const string Description = "RouteSplit 双网关分流后台服务：实时 DNS 分流、路由维护与本地界面 API。";

        private const uint SC_MANAGER_CONNECT = 0x0001;
        private const uint SC_MANAGER_CREATE_SERVICE = 0x0002;
        private const uint SC_MANAGER_ALL_ACCESS = 0xF003F;
        private const uint SERVICE_QUERY_STATUS = 0x0004;
        private const uint SERVICE_START = 0x0010;
        private const uint SERVICE_STOP = 0x0020;
        private const uint SERVICE_CHANGE_CONFIG = 0x0002;
        private const uint SERVICE_ALL_ACCESS = 0xF01FF;
        private const uint SERVICE_WIN32_OWN_PROCESS = 0x00000010;
        private const uint SERVICE_AUTO_START = 0x00000002;
        private const uint SERVICE_ERROR_NORMAL = 0x00000001;
        private const uint SERVICE_CONTROL_STOP = 0x00000001;
        private const int SERVICE_STOPPED = 1;
        private const int SERVICE_RUNNING = 4;
        private const int ERROR_SERVICE_ALREADY_RUNNING = 1056;
        private const int ERROR_SERVICE_DOES_NOT_EXIST = 1060;
        private const int ERROR_SERVICE_NOT_ACTIVE = 1062;
        private const int ERROR_SERVICE_EXISTS = 1073;

        [StructLayout(LayoutKind.Sequential)]
        private struct SERVICE_STATUS
        {
            public uint dwServiceType;
            public uint dwCurrentState;
            public uint dwControlsAccepted;
            public uint dwWin32ExitCode;
            public uint dwServiceSpecificExitCode;
            public uint dwCheckPoint;
            public uint dwWaitHint;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SERVICE_STATUS_PROCESS
        {
            public uint dwServiceType;
            public uint dwCurrentState;
            public uint dwControlsAccepted;
            public uint dwWin32ExitCode;
            public uint dwServiceSpecificExitCode;
            public uint dwCheckPoint;
            public uint dwWaitHint;
            public uint dwProcessId;
            public uint dwServiceFlags;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SERVICE_DESCRIPTION
        {
            [MarshalAs(UnmanagedType.LPWStr)]
            public string lpDescription;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SC_ACTION
        {
            public int Type;
            public int Delay;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SERVICE_FAILURE_ACTIONS
        {
            public int dwResetPeriod;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string lpRebootMsg;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string lpCommand;
            public int cActions;
            public IntPtr lpsaActions;
        }

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr OpenSCManager(string machineName, string databaseName, uint access);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr OpenService(IntPtr hSCManager, string serviceName, uint access);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateService(IntPtr hSCManager, string serviceName, string displayName,
            uint desiredAccess, uint serviceType, uint startType, uint errorControl, string binaryPathName,
            string loadOrderGroup, IntPtr tagId, string dependencies, string serviceStartName, string password);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool DeleteService(IntPtr hService);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool StartService(IntPtr hService, int numArgs, IntPtr args);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool ControlService(IntPtr hService, uint control, ref SERVICE_STATUS status);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool QueryServiceStatusEx(IntPtr hService, int infoLevel, IntPtr buffer, int bufSize, out int bytesNeeded);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool ChangeServiceConfig(IntPtr hService, uint serviceType, uint startType, uint errorControl,
            string binaryPathName, string loadOrderGroup, IntPtr tagId, string dependencies,
            string serviceStartName, string password, string displayName);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool ChangeServiceConfig2(IntPtr hService, int infoLevel, ref SERVICE_DESCRIPTION info);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool ChangeServiceConfig2(IntPtr hService, int infoLevel, ref SERVICE_FAILURE_ACTIONS info);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool CloseServiceHandle(IntPtr handle);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool MoveFileEx(string existingFile, string newFile, int flags);

        [DllImport("shell32.dll")]
        private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

        /// <summary>Asks Explorer to refresh cached file/shortcut icons after an in-place upgrade.</summary>
        public static void RefreshShellIcons()
        {
            try { SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); } catch { }
        }

        private const int MOVEFILE_DELAY_UNTIL_REBOOT = 0x4;

        // ---------------- queries ----------------
        public static ServiceStatusInfo Query()
        {
            ServiceStatusInfo info = new ServiceStatusInfo();
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + ServiceName))
                {
                    if (k != null)
                    {
                        info.Installed = true;
                        object start = k.GetValue("Start");
                        if (start != null) info.AutoStart = Convert.ToInt32(start) == 2;
                        object image = k.GetValue("ImagePath");
                        if (image != null) info.BinaryPath = Convert.ToString(image).Trim('"');
                    }
                }
            }
            catch { }
            if (!info.Installed) return info;
            IntPtr scm = OpenSCManager(null, null, SC_MANAGER_CONNECT);
            if (scm == IntPtr.Zero) return info;
            IntPtr svc = IntPtr.Zero;
            try
            {
                svc = OpenService(scm, ServiceName, SERVICE_QUERY_STATUS);
                if (svc == IntPtr.Zero) return info;
                int size = Marshal.SizeOf(typeof(SERVICE_STATUS_PROCESS));
                IntPtr buf = Marshal.AllocHGlobal(size);
                try
                {
                    int needed;
                    if (QueryServiceStatusEx(svc, 0, buf, size, out needed))
                    {
                        SERVICE_STATUS_PROCESS sp = (SERVICE_STATUS_PROCESS)Marshal.PtrToStructure(buf, typeof(SERVICE_STATUS_PROCESS));
                        info.ProcessId = (int)sp.dwProcessId;
                        switch ((int)sp.dwCurrentState)
                        {
                            case 1: info.State = "stopped"; break;
                            case 2: info.State = "starting"; break;
                            case 3: info.State = "stopping"; break;
                            case 4: info.State = "running"; break;
                            case 5: info.State = "continuePending"; break;
                            case 6: info.State = "pausePending"; break;
                            case 7: info.State = "paused"; break;
                            default: info.State = "unknown"; break;
                        }
                    }
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            catch { }
            finally
            {
                if (svc != IntPtr.Zero) CloseServiceHandle(svc);
                CloseServiceHandle(scm);
            }
            return info;
        }

        public static bool IsInstalled()
        {
            return Query().Installed;
        }

        // ---------------- install / uninstall ----------------
        public static bool Install(string exePath, out string error)
        {
            error = null;
            string binPath = "\"" + exePath + "\" --service";
            IntPtr scm = OpenSCManager(null, null, SC_MANAGER_CREATE_SERVICE | SC_MANAGER_CONNECT);
            if (scm == IntPtr.Zero)
            {
                error = "OpenSCManager 失败 (" + Marshal.GetLastWin32Error() + ")，需要管理员权限";
                return false;
            }
            IntPtr svc = IntPtr.Zero;
            try
            {
                svc = CreateService(scm, ServiceName, DisplayName, SERVICE_ALL_ACCESS,
                    SERVICE_WIN32_OWN_PROCESS, SERVICE_AUTO_START, SERVICE_ERROR_NORMAL,
                    binPath, null, IntPtr.Zero, null, null, null);
                if (svc == IntPtr.Zero)
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err == ERROR_SERVICE_EXISTS)
                    {
                        svc = OpenService(scm, ServiceName, SERVICE_ALL_ACCESS);
                        if (svc == IntPtr.Zero)
                        {
                            error = "打开已有服务失败 (" + Marshal.GetLastWin32Error() + ")";
                            return false;
                        }
                        if (!ChangeServiceConfig(svc, SERVICE_WIN32_OWN_PROCESS, SERVICE_AUTO_START, SERVICE_ERROR_NORMAL,
                            binPath, null, IntPtr.Zero, null, null, null, DisplayName))
                        {
                            error = "更新服务配置失败 (" + Marshal.GetLastWin32Error() + ")";
                            return false;
                        }
                    }
                    else
                    {
                        error = "创建服务失败 (" + err + ")";
                        return false;
                    }
                }
                SetDescription(svc);
                SetRecovery(svc);
                if (!Start(svc, out error)) return false;
                return true;
            }
            finally
            {
                if (svc != IntPtr.Zero) CloseServiceHandle(svc);
                CloseServiceHandle(scm);
            }
        }

        private static void SetDescription(IntPtr svc)
        {
            try
            {
                SERVICE_DESCRIPTION d = new SERVICE_DESCRIPTION();
                d.lpDescription = Description;
                ChangeServiceConfig2(svc, 1, ref d);
            }
            catch { }
        }

        private static void SetRecovery(IntPtr svc)
        {
            try
            {
                int count = 3;
                int actionSize = Marshal.SizeOf(typeof(SC_ACTION));
                IntPtr actions = Marshal.AllocHGlobal(actionSize * count);
                try
                {
                    int[] delays = new int[] { 5000, 10000, 30000 };
                    for (int i = 0; i < count; i++)
                    {
                        SC_ACTION a = new SC_ACTION();
                        a.Type = 1; // SC_ACTION_RESTART
                        a.Delay = delays[i];
                        Marshal.StructureToPtr(a, new IntPtr(actions.ToInt64() + i * actionSize), false);
                    }
                    SERVICE_FAILURE_ACTIONS fa = new SERVICE_FAILURE_ACTIONS();
                    fa.dwResetPeriod = 86400;
                    fa.cActions = count;
                    fa.lpsaActions = actions;
                    ChangeServiceConfig2(svc, 2, ref fa);
                }
                finally
                {
                    Marshal.FreeHGlobal(actions);
                }
            }
            catch { }
        }

        private static bool Start(IntPtr svc, out string error)
        {
            error = null;
            if (!StartService(svc, 0, IntPtr.Zero))
            {
                int err = Marshal.GetLastWin32Error();
                if (err != ERROR_SERVICE_ALREADY_RUNNING)
                {
                    error = "启动服务失败 (" + err + ")";
                    return false;
                }
            }
            return WaitForState(svc, SERVICE_RUNNING, 30000);
        }

        public static bool StartServiceByName(out string error)
        {
            error = null;
            IntPtr scm = OpenSCManager(null, null, SC_MANAGER_CONNECT);
            if (scm == IntPtr.Zero) { error = "OpenSCManager 失败"; return false; }
            IntPtr svc = OpenService(scm, ServiceName, SERVICE_START | SERVICE_QUERY_STATUS);
            try
            {
                if (svc == IntPtr.Zero) { error = "服务未安装"; return false; }
                return Start(svc, out error);
            }
            finally
            {
                if (svc != IntPtr.Zero) CloseServiceHandle(svc);
                CloseServiceHandle(scm);
            }
        }

        public static bool StopServiceByName(out string error)
        {
            error = null;
            IntPtr scm = OpenSCManager(null, null, SC_MANAGER_CONNECT);
            if (scm == IntPtr.Zero) { error = "OpenSCManager 失败"; return false; }
            IntPtr svc = OpenService(scm, ServiceName, SERVICE_STOP | SERVICE_QUERY_STATUS);
            try
            {
                if (svc == IntPtr.Zero) { error = "服务未安装"; return true; }
                SERVICE_STATUS st = new SERVICE_STATUS();
                if (!ControlService(svc, SERVICE_CONTROL_STOP, ref st))
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err == ERROR_SERVICE_NOT_ACTIVE)
                    {
                        // Service is already stopped; this is success, not an update failure.
                        return true;
                    }
                    if (err != ERROR_SERVICE_DOES_NOT_EXIST)
                    {
                        error = "停止服务失败 (" + err + ")";
                        return false;
                    }
                }
                return WaitForState(svc, SERVICE_STOPPED, 30000);
            }
            finally
            {
                if (svc != IntPtr.Zero) CloseServiceHandle(svc);
                CloseServiceHandle(scm);
            }
        }

        public static bool WaitForProcessExit(int processId, int timeoutMs)
        {
            if (processId <= 0) return true;
            int waited = 0;
            while (waited < timeoutMs)
            {
                try
                {
                    using (Process p = Process.GetProcessById(processId))
                    {
                        if (p.HasExited) return true;
                    }
                }
                catch (ArgumentException) { return true; }
                catch { }
                Thread.Sleep(200);
                waited += 200;
            }
            return false;
        }

        public static bool KillProcess(int processId)
        {
            if (processId <= 0) return false;
            try
            {
                using (Process p = Process.GetProcessById(processId))
                {
                    p.Kill();
                    return p.WaitForExit(5000);
                }
            }
            catch (ArgumentException) { return true; }
            catch { return false; }
        }

        private static bool WaitForState(IntPtr svc, int wanted, int timeoutMs)
        {
            int waited = 0;
            int size = Marshal.SizeOf(typeof(SERVICE_STATUS_PROCESS));
            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                while (waited < timeoutMs)
                {
                    int needed;
                    if (QueryServiceStatusEx(svc, 0, buf, size, out needed))
                    {
                        SERVICE_STATUS_PROCESS sp = (SERVICE_STATUS_PROCESS)Marshal.PtrToStructure(buf, typeof(SERVICE_STATUS_PROCESS));
                        if ((int)sp.dwCurrentState == wanted) return true;
                    }
                    Thread.Sleep(250);
                    waited += 250;
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
            return false;
        }

        public static bool Uninstall(out string error)
        {
            error = null;
            IntPtr scm = OpenSCManager(null, null, SC_MANAGER_CONNECT);
            if (scm == IntPtr.Zero) { error = "OpenSCManager 失败"; return false; }
            IntPtr svc = OpenService(scm, ServiceName, SERVICE_STOP | SERVICE_QUERY_STATUS | 0x10000);
            try
            {
                if (svc == IntPtr.Zero) return true;
                SERVICE_STATUS st = new SERVICE_STATUS();
                ControlService(svc, SERVICE_CONTROL_STOP, ref st);
                WaitForState(svc, SERVICE_STOPPED, 20000);
                if (!DeleteService(svc))
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err != ERROR_SERVICE_DOES_NOT_EXIST)
                    {
                        error = "删除服务失败 (" + err + ")";
                        return false;
                    }
                }
                return true;
            }
            finally
            {
                if (svc != IntPtr.Zero) CloseServiceHandle(svc);
                CloseServiceHandle(scm);
            }
        }

        // ---------------- ACL + shortcuts ----------------
        public static void ProtectFile(string path, string allowedSid)
        {
            try
            {
                FileSecurity sec = new FileSecurity();
                sec.SetAccessRuleProtection(true, false);
                SecurityIdentifier system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
                SecurityIdentifier admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
                SecurityIdentifier users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
                sec.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, AccessControlType.Allow));
                sec.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl, AccessControlType.Allow));
                SecurityIdentifier user = null;
                if (!string.IsNullOrEmpty(allowedSid))
                {
                    try { user = new SecurityIdentifier(allowedSid); } catch { }
                }
                if (user != null) sec.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.Read, AccessControlType.Allow));
                // Local users can read the endpoint/token so the non-admin UI works even
                // when the service was installed by a different administrator account.
                sec.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.Read, AccessControlType.Allow));
                File.SetAccessControl(path, sec);
            }
            catch (Exception ex)
            {
                Log.Warn("Security", "设置 " + Path.GetFileName(path) + " ACL 失败: " + ex.Message);
            }
        }

        public static void ProtectDataDir(string dir)
        {
            try
            {
                DirectorySecurity sec = new DirectorySecurity();
                sec.SetAccessRuleProtection(true, false);
                SecurityIdentifier system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
                SecurityIdentifier admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
                SecurityIdentifier users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
                sec.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
                sec.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
                sec.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.ReadAndExecute, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
                new DirectoryInfo(dir).SetAccessControl(sec);
            }
            catch (Exception ex)
            {
                Log.Warn("Security", "设置数据目录 ACL 失败: " + ex.Message);
            }
        }

        public static bool CreateShortcut(string shortcutPath, string targetExe)
        {
            return CreateShortcut(shortcutPath, targetExe, "");
        }

        public static bool CreateShortcut(string shortcutPath, string targetExe, string arguments)
        {
            try
            {
                FileIO.EnsureDir(Path.GetDirectoryName(shortcutPath));
                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return false;
                object shell = Activator.CreateInstance(shellType);
                object lnk = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { shortcutPath });
                Type lnkType = lnk.GetType();
                lnkType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, lnk, new object[] { targetExe });
                if (!string.IsNullOrEmpty(arguments))
                    lnkType.InvokeMember("Arguments", BindingFlags.SetProperty, null, lnk, new object[] { arguments });
                lnkType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, lnk, new object[] { Path.GetDirectoryName(targetExe) });
                lnkType.InvokeMember("IconLocation", BindingFlags.SetProperty, null, lnk, new object[] { targetExe + ",0" });
                lnkType.InvokeMember("Description", BindingFlags.SetProperty, null, lnk, new object[] { "RouteSplit 双网关分流工具" });
                lnkType.InvokeMember("Save", BindingFlags.InvokeMethod, null, lnk, null);
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("Install", "创建快捷方式失败: " + ex.Message);
                return false;
            }
        }

        public static void ScheduleDelete(string path)
        {
            try { MoveFileEx(path, null, MOVEFILE_DELAY_UNTIL_REBOOT); } catch { }
        }

        public static string StartMenuShortcut()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "RouteSplit", "RouteSplit.lnk");
        }

        public static string DesktopShortcut()
        {
            // The installer is elevated under an administrator account. Use the
            // public desktop so every local user sees the shortcut, not the
            // administrator's private desktop.
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), "RouteSplit.lnk");
        }

        public static string UserDesktopShortcut()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "RouteSplit.lnk");
        }
    }

    public static class Elevation
    {
        public static bool IsElevated()
        {
            try
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                {
                    return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch { return false; }
        }

        public static bool RelaunchElevated(string args)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = AppPaths.ExePath;
                psi.Arguments = args;
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                psi.WindowStyle = ProcessWindowStyle.Normal;
                Process.Start(psi);
                return true;
            }
            catch { return false; }
        }
    }
}
