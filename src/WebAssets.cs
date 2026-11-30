using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;

namespace RouteSplit.V4
{
    /// <summary>
    /// Serves the three UI assets. In development (ROUTESPLIT_WEBDEV=1) files next to
    /// the exe win, so the UI can be edited without recompiling; in the shipped
    /// single exe they come from embedded manifest resources.
    /// </summary>
    public static class WebAssets
    {
        private static readonly Dictionary<string, byte[]> Cache = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        private static readonly object Sync = new object();

        public static byte[] Get(string name)
        {
            lock (Sync)
            {
                byte[] data;
                if (Cache.TryGetValue(name, out data)) return data;
                data = Load(name);
                if (data != null) Cache[name] = data;
                return data;
            }
        }

        public static string Text(string name)
        {
            byte[] data = Get(name);
            return data == null ? null : Encoding.UTF8.GetString(data);
        }

        private static byte[] Load(string name)
        {
            string dev = Environment.GetEnvironmentVariable("ROUTESPLIT_WEBDEV");
            if (dev == "1")
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "web", name);
                if (File.Exists(path)) return File.ReadAllBytes(path);
            }
            Assembly asm = Assembly.GetExecutingAssembly();
            string resource = "RouteSplit.web." + name;
            using (Stream s = asm.GetManifestResourceStream(resource))
            {
                if (s == null) return null;
                using (MemoryStream ms = new MemoryStream())
                {
                    byte[] buf = new byte[8192];
                    int n;
                    while ((n = s.Read(buf, 0, buf.Length)) > 0) ms.Write(buf, 0, n);
                    return ms.ToArray();
                }
            }
        }

        public static string ContentType(string name)
        {
            if (name.EndsWith(".html", StringComparison.OrdinalIgnoreCase)) return "text/html; charset=utf-8";
            if (name.EndsWith(".css", StringComparison.OrdinalIgnoreCase)) return "text/css; charset=utf-8";
            if (name.EndsWith(".js", StringComparison.OrdinalIgnoreCase)) return "application/javascript; charset=utf-8";
            if (name.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)) return "image/svg+xml";
            if (name.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) return "image/png";
            return "application/octet-stream";
        }
    }
}
