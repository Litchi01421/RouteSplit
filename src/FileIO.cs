using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace RouteSplit.V4
{
    public static class FileIO
    {
        public static void EnsureDir(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return;
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
        }

        public static string ReadText(string path)
        {
            Encoding enc;
            return ReadText(path, out enc);
        }

        public static string ReadText(string path, out Encoding encoding)
        {
            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                encoding = new UTF8Encoding(true);
                return encoding.GetString(bytes, 3, bytes.Length - 3);
            }
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                encoding = Encoding.Unicode;
                return encoding.GetString(bytes, 2, bytes.Length - 2);
            }
            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            {
                encoding = Encoding.BigEndianUnicode;
                return encoding.GetString(bytes, 2, bytes.Length - 2);
            }
            // Prefer UTF-8 when the bytes are valid UTF-8, otherwise fall back to the ANSI code page.
            UTF8Encoding strict = new UTF8Encoding(false, true);
            try
            {
                string s = strict.GetString(bytes);
                encoding = new UTF8Encoding(false);
                return s;
            }
            catch (DecoderFallbackException)
            {
                encoding = Encoding.Default;
                return encoding.GetString(bytes);
            }
        }

        public static void WriteAtomic(string path, string text, Encoding encoding)
        {
            EnsureDir(Path.GetDirectoryName(path));
            string tmp = path + ".tmp-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            byte[] preamble = encoding.GetPreamble();
            byte[] body = encoding.GetBytes(text == null ? "" : text);
            using (FileStream fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                if (preamble != null && preamble.Length > 0) fs.Write(preamble, 0, preamble.Length);
                fs.Write(body, 0, body.Length);
                fs.Flush(true);
            }
            try
            {
                if (File.Exists(path))
                {
                    try
                    {
                        File.Replace(tmp, path, null, true);
                    }
                    catch (Exception)
                    {
                        File.Delete(path);
                        File.Move(tmp, path);
                    }
                }
                else
                {
                    File.Move(tmp, path);
                }
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        public static void WriteAtomic(string path, string text)
        {
            WriteAtomic(path, text, new UTF8Encoding(false));
        }

        public static string ReadTextOrNull(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                return ReadText(path);
            }
            catch
            {
                return null;
            }
        }

        public static void BackupFile(string path, string backupSuffix)
        {
            try
            {
                if (!File.Exists(path)) return;
                File.Copy(path, path + backupSuffix, true);
            }
            catch { }
        }

        public static string NowStamp()
        {
            return DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        }

        public static string CompactStamp()
        {
            return DateTime.Now.ToString("yyyyMMdd_HHmmss");
        }

        public static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }
}
