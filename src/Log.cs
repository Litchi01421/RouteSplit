using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace RouteSplit.V4
{
    public sealed class LogEntry
    {
        public long Id;
        public string Time;
        public string Level;
        public string Category;
        public string Message;

        public Dictionary<string, object> ToJson()
        {
            return J.Obj("id", Id, "time", Time, "level", Level, "category", Category, "message", Message);
        }
    }

    /// <summary>
    /// Thread-safe in-memory ring + asynchronous rolling file writer.
    /// The HTTP API reads the ring; the file is for post-mortem diagnostics.
    ///
    /// File policy:
    ///   logs\yyyyMMdd.log                    current day
    ///   logs\yyyyMMdd.HHmmss_fff.log         rotated when the current file reaches 10 MB
    ///   retention: N days (default 7) and at most 30 files, checked hourly + at startup
    ///   non-rotating files such as install.log / crash.log are never touched
    ///
    /// On startup the last 2000 lines of today's file are loaded into the ring so the
    /// UI still shows history after a service restart.
    /// </summary>
    public static class Log
    {
        private const int RingCapacity = 4000;
        private const int TailLines = 2000;
        private const int MaxMessageLength = 4000;
        private const long MaxLogSizeBytes = 10L * 1024 * 1024;
        private const int MaxLogFiles = 30;
        private const int CleanupIntervalHours = 1;

        private static readonly object Sync = new object();
        private static readonly object WriterLock = new object();
        private static readonly List<LogEntry> Ring = new List<LogEntry>(RingCapacity);
        private static readonly Queue<LogEntry> Pending = new Queue<LogEntry>();
        private static readonly AutoResetEvent Signal = new AutoResetEvent(false);
        private static long _nextId = 1;
        private static string _dir;
        private static int _minLevel = 1;
        private static int _retentionDays = 7;
        private static Thread _thread;
        private static volatile bool _stop;
        private static StreamWriter _writer;
        private static string _writerDate;
        private static DateTime _lastCleanupUtc = DateTime.MinValue;
        private static bool _tailLoaded;

        public static void Init(string logDir, string levelName, int retentionDays)
        {
            lock (Sync)
            {
                _dir = logDir;
                _minLevel = ParseLevel(levelName);
                _retentionDays = ClampRetention(retentionDays);
                FileIO.EnsureDir(_dir);
                CleanupOldFiles();
                LoadTodayTail();
                _lastCleanupUtc = DateTime.UtcNow;
                if (_thread == null)
                {
                    _thread = new Thread(WriterLoop);
                    _thread.IsBackground = true;
                    _thread.Name = "RouteSplit.LogWriter";
                    _thread.Start();
                }
            }
        }

        private static int ClampRetention(int days)
        {
            if (days < 1) return 7;
            if (days > 3650) return 3650;
            return days;
        }

        public static void SetLevel(string levelName)
        {
            _minLevel = ParseLevel(levelName);
        }

        /// <summary>Applies a new retention period immediately (called from the settings API).</summary>
        public static void SetRetention(int days)
        {
            lock (Sync)
            {
                _retentionDays = ClampRetention(days);
                CleanupOldFiles();
            }
        }

        public static string LevelName(int level)
        {
            switch (level)
            {
                case 0: return "DEBUG";
                case 1: return "INFO";
                case 2: return "WARN";
                case 3: return "ERROR";
                default: return "INFO";
            }
        }

        public static int ParseLevel(string name)
        {
            if (string.IsNullOrEmpty(name)) return 1;
            switch (name.Trim().ToUpperInvariant())
            {
                case "DEBUG": return 0;
                case "INFO": return 1;
                case "WARN":
                case "WARNING": return 2;
                case "ERROR": return 3;
                default: return 1;
            }
        }

        public static void Debug(string category, string message) { Write(0, category, message); }
        public static void Info(string category, string message) { Write(1, category, message); }
        public static void Warn(string category, string message) { Write(2, category, message); }
        public static void Error(string category, string message) { Write(3, category, message); }

        public static void Write(int level, string category, string message)
        {
            if (level < _minLevel) return;
            if (message == null) message = "";
            if (message.Length > MaxMessageLength) message = message.Substring(0, MaxMessageLength) + "...";
            message = message.Replace("\r\n", " \u23ce ").Replace('\n', ' ').Replace('\r', ' ');

            LogEntry e = new LogEntry();
            e.Id = Interlocked.Increment(ref _nextId);
            e.Time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
            e.Level = LevelName(level);
            e.Category = category == null ? "" : category;
            e.Message = message;

            lock (Sync)
            {
                if (Ring.Count >= RingCapacity) Ring.RemoveRange(0, RingCapacity / 4);
                Ring.Add(e);
                if (_dir != null)
                {
                    Pending.Enqueue(e);
                    if (Pending.Count > 20000) Pending.Dequeue();
                }
            }
            if (_dir != null) Signal.Set();
        }

        public static List<LogEntry> Snapshot(long afterId, string levelFilter, string query, int limit)
        {
            int minLevel = string.IsNullOrEmpty(levelFilter) ? 0 : ParseLevel(levelFilter);
            string q = string.IsNullOrEmpty(query) ? null : query.Trim();
            List<LogEntry> result = new List<LogEntry>();
            lock (Sync)
            {
                for (int i = 0; i < Ring.Count; i++)
                {
                    LogEntry e = Ring[i];
                    if (e.Id <= afterId) continue;
                    if (ParseLevel(e.Level) < minLevel) continue;
                    if (q != null && e.Message.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0
                        && e.Category.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    result.Add(e);
                }
            }
            if (limit > 0 && result.Count > limit) result = result.GetRange(result.Count - limit, limit);
            return result;
        }

        public static long LastId
        {
            get { return Interlocked.Read(ref _nextId) - 1; }
        }

        public static void ClearRing()
        {
            lock (Sync) Ring.Clear();
        }

        /// <summary>
        /// Truncate the current day's active file. Archived files from earlier rotations
        /// are intentionally kept (they are subject to retention/max-file cleanup).
        /// </summary>
        public static bool ClearTodayFile()
        {
            try
            {
                lock (WriterLock)
                {
                    CloseWriter();
                    string path = Path.Combine(_dir, DateTime.Now.ToString("yyyyMMdd") + ".log");
                    if (File.Exists(path)) File.Delete(path);
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        // ------------------------------------------------------------------
        // writer
        // ------------------------------------------------------------------
        private static void WriterLoop()
        {
            while (!_stop)
            {
                Signal.WaitOne(500);
                FlushPending();
                if ((DateTime.UtcNow - _lastCleanupUtc).TotalHours >= CleanupIntervalHours)
                {
                    _lastCleanupUtc = DateTime.UtcNow;
                    CleanupOldFiles();
                }
            }
            FlushPending();
            CloseWriter();
        }

        private static void FlushPending()
        {
            List<LogEntry> batch = new List<LogEntry>();
            lock (Sync)
            {
                while (Pending.Count > 0 && batch.Count < 2000) batch.Add(Pending.Dequeue());
            }
            if (batch.Count == 0) return;
            try
            {
                lock (WriterLock)
                {
                    string date = DateTime.Now.ToString("yyyyMMdd");
                    if (_writer == null || _writerDate != date) OpenWriter(date);
                    if (_writer != null && _writer.BaseStream.Length >= MaxLogSizeBytes) Rotate(date);
                    if (_writer == null) OpenWriter(date);
                    if (_writer == null) return;
                    for (int i = 0; i < batch.Count; i++)
                    {
                        LogEntry e = batch[i];
                        _writer.WriteLine(e.Time + " | " + e.Level.PadRight(5) + " | " + e.Category + " | " + e.Message);
                    }
                    _writer.Flush();
                }
            }
            catch
            {
                // Logging must never take the service down.
                CloseWriter();
            }
        }

        private static void CloseWriter()
        {
            lock (WriterLock)
            {
                StreamWriter writer = _writer;
                _writer = null;
                _writerDate = null;
                if (writer == null) return;
                try { writer.Flush(); } catch { }
                try { writer.Dispose(); } catch { }
            }
        }

        private static void OpenWriter(string date)
        {
            lock (WriterLock)
            {
                CloseWriter();
                try
                {
                    _writer = new StreamWriter(
                        new FileStream(Path.Combine(_dir, date + ".log"), FileMode.Append, FileAccess.Write, FileShare.ReadWrite),
                        new UTF8Encoding(false));
                    _writer.AutoFlush = false;
                    _writerDate = date;
                }
                catch
                {
                    _writer = null;
                    _writerDate = null;
                }
            }
        }

        private static void Rotate(string date)
        {
            CloseWriter();
            try
            {
                string current = Path.Combine(_dir, date + ".log");
                if (File.Exists(current))
                {
                    string stamp = DateTime.Now.ToString("HHmmss_fff");
                    string archive = Path.Combine(_dir, date + "." + stamp + ".log");
                    int suffix = 0;
                    while (File.Exists(archive))
                    {
                        suffix++;
                        archive = Path.Combine(_dir, date + "." + stamp + "-" + suffix + ".log");
                    }
                    File.Move(current, archive);
                }
            }
            catch { }
            OpenWriter(date);
            CleanupOldFiles();
        }

        private static void CleanupOldFiles()
        {
            if (string.IsNullOrEmpty(_dir) || !Directory.Exists(_dir)) return;
            string todayName = DateTime.Now.ToString("yyyyMMdd") + ".log";
            DateTime cutoff = DateTime.Now.Date.AddDays(-_retentionDays);
            List<string> keep = new List<string>();
            try
            {
                string[] files = Directory.GetFiles(_dir, "*.log");
                for (int i = 0; i < files.Length; i++)
                {
                    string file = files[i];
                    string name = Path.GetFileName(file);
                    if (!IsRotatingLogName(name)) continue; // install.log / crash.log are not ours
                    if (string.Equals(name, todayName, StringComparison.OrdinalIgnoreCase))
                    {
                        keep.Add(file);
                        continue;
                    }
                    try
                    {
                        if (File.GetLastWriteTime(file) < cutoff)
                        {
                            File.Delete(file);
                            continue;
                        }
                        keep.Add(file);
                    }
                    catch { }
                }
            }
            catch { return; }

            if (keep.Count > MaxLogFiles)
            {
                keep.Sort(delegate(string a, string b)
                {
                    DateTime ta = DateTime.MinValue, tb = DateTime.MinValue;
                    try { ta = File.GetLastWriteTime(a); } catch { }
                    try { tb = File.GetLastWriteTime(b); } catch { }
                    return tb.CompareTo(ta); // newest first
                });
                for (int i = MaxLogFiles; i < keep.Count; i++)
                {
                    try { File.Delete(keep[i]); } catch { }
                }
            }
        }

        /// <summary>yyyyMMdd.log or yyyyMMdd.HHmmss[_fff][-n].log only.</summary>
        private static bool IsRotatingLogName(string name)
        {
            if (string.IsNullOrEmpty(name) || !name.EndsWith(".log", StringComparison.OrdinalIgnoreCase)) return false;
            if (name.Length < 12) return false;
            for (int i = 0; i < 8; i++) if (name[i] < '0' || name[i] > '9') return false;
            if (name[8] != '.') return false;
            if (name.Length == 12) return true;
            for (int i = 9; i < name.Length - 4; i++)
            {
                char c = name[i];
                if (!((c >= '0' && c <= '9') || c == '_' || c == '.' || c == '-')) return false;
            }
            return true;
        }

        // ------------------------------------------------------------------
        // startup history
        // ------------------------------------------------------------------
        private static void LoadTodayTail()
        {
            if (_tailLoaded) return;
            _tailLoaded = true;
            if (string.IsNullOrEmpty(_dir)) return;
            string path = Path.Combine(_dir, DateTime.Now.ToString("yyyyMMdd") + ".log");
            if (!File.Exists(path)) return;
            try
            {
                Queue<string> tail = new Queue<string>(TailLines);
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (StreamReader sr = new StreamReader(fs, Encoding.UTF8, true))
                {
                    string line;
                    while ((line = sr.ReadLine()) != null)
                    {
                        if (tail.Count >= TailLines) tail.Dequeue();
                        tail.Enqueue(line);
                    }
                }
                foreach (string line in tail)
                {
                    int p1 = line.IndexOf(" | ", StringComparison.Ordinal);
                    if (p1 <= 0) continue;
                    int p2 = line.IndexOf(" | ", p1 + 3, StringComparison.Ordinal);
                    if (p2 < 0) continue;
                    int p3 = line.IndexOf(" | ", p2 + 3, StringComparison.Ordinal);
                    if (p3 < 0) continue;
                    LogEntry e = new LogEntry();
                    e.Time = line.Substring(0, p1);
                    e.Level = line.Substring(p1 + 3, p2 - p1 - 3).Trim();
                    e.Category = line.Substring(p2 + 3, p3 - p2 - 3);
                    e.Message = line.Substring(p3 + 3);
                    e.Id = _nextId++;
                    Ring.Add(e);
                }
            }
            catch { }
        }

        /// <summary>Active log directory (null before Init).</summary>
        public static string DirectoryPath
        {
            get { return _dir; }
        }

        /// <summary>Rotating log files, newest first. Used by the UI archive browser.</summary>
        public static List<Dictionary<string, object>> Archives(int limit)
        {
            List<Dictionary<string, object>> list = new List<Dictionary<string, object>>();
            if (string.IsNullOrEmpty(_dir) || !Directory.Exists(_dir)) return list;
            if (limit <= 0 || limit > 100) limit = 40;
            List<string> files = new List<string>();
            try
            {
                string[] all = Directory.GetFiles(_dir, "*.log");
                for (int i = 0; i < all.Length; i++)
                {
                    if (IsRotatingLogName(Path.GetFileName(all[i]))) files.Add(all[i]);
                }
            }
            catch { return list; }
            files.Sort(delegate(string a, string b)
            {
                DateTime ta = DateTime.MinValue, tb = DateTime.MinValue;
                try { ta = File.GetLastWriteTime(a); } catch { }
                try { tb = File.GetLastWriteTime(b); } catch { }
                return tb.CompareTo(ta);
            });
            for (int i = 0; i < files.Count && list.Count < limit; i++)
            {
                try
                {
                    FileInfo fi = new FileInfo(files[i]);
                    list.Add(J.Obj(
                        "name", fi.Name,
                        "size", fi.Length,
                        "time", fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)));
                }
                catch { }
            }
            return list;
        }

        /// <summary>Read the tail of one rotating log file. Never accepts a path.</summary>
        public static string ReadArchiveTail(string name, int maxLines, out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(_dir)) { error = "log directory unavailable"; return null; }
            string file = Path.GetFileName(name ?? "");
            if (string.IsNullOrEmpty(file) || !string.Equals(file, name, StringComparison.Ordinal)
                || !IsRotatingLogName(file))
            {
                error = "invalid log file";
                return null;
            }
            string path = Path.Combine(_dir, file);
            if (!File.Exists(path)) { error = "log file not found"; return null; }
            if (maxLines <= 0 || maxLines > 2000) maxLines = 1000;
            try
            {
                Queue<string> tail = new Queue<string>(maxLines);
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (StreamReader sr = new StreamReader(fs, Encoding.UTF8, true))
                {
                    string line;
                    while ((line = sr.ReadLine()) != null)
                    {
                        if (tail.Count >= maxLines) tail.Dequeue();
                        tail.Enqueue(line);
                    }
                }
                return string.Join("\n", tail.ToArray());
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return null;
            }
        }

        public static void Shutdown()
        {
            _stop = true;
            Signal.Set();
            try { if (_thread != null) _thread.Join(3000); } catch { }
            lock (Sync) { Pending.Clear(); }
        }
    }
}
