using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;

namespace RouteSplit.V4
{
    /// <summary>
    /// Non-elevated entry point: finds the service, offers the one-time install,
    /// then opens the UI as an Edge app window (no console, no browser chrome).
    /// </summary>
    public static class Launcher
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindowW(string className, string windowName);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int cmd);

        [DllImport("user32.dll")]
        private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        private const int SW_RESTORE = 9;

        public static int Run()
        {
            int port = 0;
            string token = null;
            if (!Backend.WaitForHttp(2, out port, out token))
            {
                ServiceStatusInfo status = Svc.Query();
                if (status.Installed)
                {
                    int answer = Program.MessageBoxW(IntPtr.Zero,
                        "RouteSplit 后台服务已安装，但当前没有运行。\r\n\r\n" +
                        "是否现在启动（需要管理员权限，会弹出一次 UAC）？",
                        "RouteSplit", Program.MB_YESNO | Program.MB_ICONQUESTION);
                    if (answer != 6) return 0;
                    if (!StartElevated("--repair", false))
                    {
                        Program.MessageBoxW(IntPtr.Zero, "无法启动管理员进程（UAC 被取消）。", "RouteSplit", Program.MB_OK | Program.MB_ICONERROR);
                        return 1;
                    }
                }
                else
                {
                    int answer = Program.MessageBoxW(IntPtr.Zero,
                        "RouteSplit 需要安装一次后台服务（仅首次，需要管理员权限）。\r\n\r\n" +
                        "安装后：\r\n" +
                        "  · 开机自动运行，全程无窗口、无命令行\r\n" +
                        "  · 日常添加/删除规则不需要管理员权限\r\n" +
                        "  · 界面通过本机回环地址安全访问\r\n\r\n" +
                        "是否现在安装？",
                        "RouteSplit", Program.MB_YESNO | Program.MB_ICONQUESTION);
                    if (answer != 6) return 0;
                    if (!StartElevated("--install", false))
                    {
                        Program.MessageBoxW(IntPtr.Zero, "无法启动安装程序（UAC 被取消）。", "RouteSplit", Program.MB_OK | Program.MB_ICONERROR);
                        return 1;
                    }
                }

                if (!Backend.WaitForHttp(90, out port, out token))
                {
                    string error = ReadInstallResult();
                    Program.MessageBoxW(IntPtr.Zero,
                        "后台服务没有启动成功。\r\n\r\n" + (string.IsNullOrEmpty(error) ? "请查看日志目录：\r\n" + AppPaths.LogDir : error),
                        "RouteSplit", Program.MB_OK | Program.MB_ICONERROR);
                    return 1;
                }
            }

            string version;
            if (!Ping(port, out version))
            {
                Program.MessageBoxW(IntPtr.Zero,
                    "端口 " + port + " 上运行的不是 RouteSplit 服务。\r\n" +
                    "请检查是否还有旧版 RouteSplit 正在运行，或查看日志：" + AppPaths.LogDir,
                    "RouteSplit", Program.MB_OK | Program.MB_ICONERROR);
                return 1;
            }

            if (IsNewer(Program.Version, version))
            {
                int answer = Program.MessageBoxW(IntPtr.Zero,
                    "检测到已安装 RouteSplit " + (string.IsNullOrEmpty(version) ? "旧版本" : version) + "。\r\n\r\n" +
                    "当前程序为 V" + Program.Version + "，是否现在升级？\r\n" +
                    "升级需要管理员权限一次；配置、规则和日志会保留。",
                    "RouteSplit.8.4 FIX", Program.MB_YESNO | Program.MB_ICONQUESTION);
                if (answer != 6) return 0;
                if (!StartElevated("--install", false))
                {
                    Program.MessageBoxW(IntPtr.Zero, "无法启动升级程序（UAC 被取消）。", "RouteSplit.8.4 FIX", Program.MB_OK | Program.MB_ICONERROR);
                    return 1;
                }
                bool upgraded = false;
                DateTime deadline = DateTime.Now.AddSeconds(90);
                while (DateTime.Now < deadline)
                {
                    Thread.Sleep(700);
                    int p;
                    string t;
                    if (!Backend.WaitForHttp(2, out p, out t)) continue;
                    string v;
                    if (!Ping(p, out v)) continue;
                    if (!IsNewer(Program.Version, v))
                    {
                        port = p;
                        token = t;
                        upgraded = true;
                        break;
                    }
                }
                if (!upgraded)
                {
                    string error = ReadInstallResult();
                    Program.MessageBoxW(IntPtr.Zero,
                        "升级没有完成。\r\n\r\n" + (string.IsNullOrEmpty(error) ? "请查看日志目录：\r\n" + AppPaths.LogDir : error),
                        "RouteSplit.8.4 FIX", Program.MB_OK | Program.MB_ICONERROR);
                    return 1;
                }
            }

            OpenUi(port, token);
            return 0;
        }

        private static bool IsNewer(string current, string installed)
        {
            if (string.IsNullOrEmpty(installed)) return true;
            try
            {
                Version a = new Version(current);
                Version b = new Version(installed);
                return a.CompareTo(b) > 0;
            }
            catch
            {
                return string.Compare(current, installed, StringComparison.Ordinal) > 0;
            }
        }

        public static bool Ping(int port, out string version)
        {
            version = null;
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + port + "/api/ping");
                req.Timeout = 1500;
                req.ReadWriteTimeout = 1500;
                req.Proxy = null;
                req.KeepAlive = false;
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream()))
                {
                    string body = sr.ReadToEnd();
                    if (body.IndexOf("\"app\":\"RouteSplit\"", StringComparison.Ordinal) < 0) return false;
                    int i = body.IndexOf("\"version\":\"", StringComparison.Ordinal);
                    if (i >= 0)
                    {
                        int start = i + 11;
                        int end = body.IndexOf('"', start);
                        if (end > start) version = body.Substring(start, end - start);
                    }
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        private static bool StartElevated(string args, bool wait)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = AppPaths.ExePath;
                psi.Arguments = args;
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                Process p = Process.Start(psi);
                if (p != null && wait) p.WaitForExit(180000);
                return true;
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                if (ex.NativeErrorCode == 1223) return false; // UAC canceled
                return false;
            }
            catch
            {
                return false;
            }
        }

        private static string ReadInstallResult()
        {
            try
            {
                string path = Path.Combine(Path.GetTempPath(), "RouteSplit-install-result.json");
                string text = FileIO.ReadTextOrNull(path);
                if (text == null) return null;
                Dictionary<string, object> d = Json.AsDict(Json.Parse(text));
                if (d == null) return null;
                if (Json.Bool(d, "ok", false)) return null;
                return Json.Str(d, "error", "未知错误") + "\r\n\r\n日志：" + Json.Str(d, "log", "");
            }
            catch { return null; }
        }

        private static void OpenUi(int port, string token)
        {
            try
            {
                IntPtr existing = FindWindowW(null, Program.UiTitle);
                if (existing != IntPtr.Zero)
                {
                    // The service token is regenerated on every restart; a stale app
                    // window would keep a dead token, so close it and reopen.
                    PostMessageW(existing, 0x0010, IntPtr.Zero, IntPtr.Zero); // WM_CLOSE
                    Thread.Sleep(600);
                }
            }
            catch { }

            string url = "http://127.0.0.1:" + port + "/?k=" + Uri.EscapeDataString(token ?? "");
            string edge = FindEdge();
            if (!string.IsNullOrEmpty(edge))
            {
                try
                {
                    string profile = AppPaths.WebCacheDir;
                    FileIO.EnsureDir(profile);
                    string args = "--app=\"" + url + "\" --window-size=1400,920 --user-data-dir=\"" + profile + "\""
                        + " --no-first-run --no-default-browser-check --disable-features=msEdgeFirstRunExperience --no-service-autorun";
                    ProcessStartInfo psi = new ProcessStartInfo(edge, args);
                    psi.UseShellExecute = false;
                    psi.CreateNoWindow = true;
                    Process.Start(psi);
                    return;
                }
                catch { }
            }
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(url);
                psi.UseShellExecute = true;
                Process.Start(psi);
            }
            catch (Exception ex)
            {
                Program.MessageBoxW(IntPtr.Zero, "无法打开界面：\r\n" + url + "\r\n\r\n" + ex.Message,
                    "RouteSplit", Program.MB_OK | Program.MB_ICONERROR);
            }
        }

        private static string FindEdge()
        {
            string[] candidates = new string[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft", "Edge", "Application", "msedge.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Microsoft", "Edge", "Application", "msedge.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Edge", "Application", "msedge.exe")
            };
            for (int i = 0; i < candidates.Length; i++) if (File.Exists(candidates[i])) return candidates[i];
            return null;
        }
    }
}



