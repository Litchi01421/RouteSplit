using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace RouteSplit.V4
{
    public static class Security
    {
        public static string RandomHex(int bytes)
        {
            byte[] data = new byte[bytes];
            using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider())
            {
                rng.GetBytes(data);
            }
            StringBuilder sb = new StringBuilder(bytes * 2);
            for (int i = 0; i < data.Length; i++) sb.Append(data[i].ToString("x2"));
            return sb.ToString();
        }

        public static string CurrentUserSid()
        {
            try
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                {
                    return id.User == null ? null : id.User.Value;
                }
            }
            catch { return null; }
        }

        public static string CurrentUserName()
        {
            try { return Environment.UserDomainName + "\\" + Environment.UserName; }
            catch { return ""; }
        }

        public static void WriteInstallInfo(string installDir)
        {
            try
            {
                FileIO.EnsureDir(AppPaths.DataDir);
                Dictionary<string, object> d = J.Obj(
                    "installerSid", CurrentUserSid(),
                    "installerUser", CurrentUserName(),
                    "installedAt", FileIO.NowStamp(),
                    "installDir", installDir,
                    "version", Program.Version);
                FileIO.WriteAtomic(Path.Combine(AppPaths.DataDir, "install.json"), Json.Pretty(d));
            }
            catch { }
        }

        public static string ReadInstallerSid()
        {
            try
            {
                string text = FileIO.ReadTextOrNull(Path.Combine(AppPaths.DataDir, "install.json"));
                if (text == null) return null;
                return Json.Str(Json.AsDict(Json.Parse(text)), "installerSid", null);
            }
            catch { return null; }
        }

        public static bool ConstantEquals(string a, string b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }
    }
}
