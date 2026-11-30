using System;
using System.Collections.Generic;
using System.IO;

namespace RouteSplit.V4
{
    /// <summary>
    /// Full configuration/rule snapshots. Routes are intentionally not restored
    /// as state: the engine rebuilds them from the restored rules.
    /// </summary>
    public static class BackupService
    {
        private const int KeepCount = 20;

        public static string Create(Store store)
        {
            FileIO.EnsureDir(AppPaths.BackupDir);
            string name = "backup-" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".json";
            string path = Path.Combine(AppPaths.BackupDir, name);
            Dictionary<string, object> data = store.ExportAll();
            FileIO.WriteAtomic(path, Json.Pretty(data));
            Prune();
            Log.Info("Backup", "已创建配置备份: " + path);
            return path;
        }

        public static List<Dictionary<string, object>> List()
        {
            List<Dictionary<string, object>> list = new List<Dictionary<string, object>>();
            try
            {
                if (!Directory.Exists(AppPaths.BackupDir)) return list;
                string[] files = Directory.GetFiles(AppPaths.BackupDir, "backup-*.json");
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                for (int i = files.Length - 1; i >= 0; i--)
                {
                    FileInfo fi = new FileInfo(files[i]);
                    list.Add(J.Obj(
                        "name", fi.Name,
                        "path", fi.FullName,
                        "size", fi.Length,
                        "time", fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss")));
                }
            }
            catch { }
            return list;
        }

        public static bool Restore(string pathOrName, Store store, out string error)
        {
            error = null;
            try
            {
                string path = pathOrName;
                if (!string.IsNullOrEmpty(path) && !Path.IsPathRooted(path))
                    path = Path.Combine(AppPaths.BackupDir, Path.GetFileName(pathOrName));
                if (!File.Exists(path)) { error = "backup.notFound"; return false; }
                Dictionary<string, object> root = Json.AsDict(Json.Parse(FileIO.ReadText(path)));
                if (root == null) { error = "backup.invalid"; return false; }

                Dictionary<string, object> cfgObj = Json.Dict(root, "config");
                if (cfgObj != null)
                {
                    AppConfig cfg = AppConfig.FromJson(cfgObj);
                    List<string> errors;
                    if (!store.SaveConfig(cfg, out errors)) { error = "backup.configInvalid:" + string.Join(",", errors.ToArray()); return false; }
                }

                List<object> targets = Json.List(root, "targets");
                List<TargetRecord> tl = new List<TargetRecord>();
                for (int i = 0; i < targets.Count; i++) tl.Add(TargetRecord.FromJson(Json.AsDict(targets[i])));
                store.ReplaceTargets(tl);

                List<object> excludes = Json.List(root, "excludes");
                List<ExcludeRecord> el = new List<ExcludeRecord>();
                for (int i = 0; i < excludes.Count; i++) el.Add(ExcludeRecord.FromJson(Json.AsDict(excludes[i])));
                store.ReplaceExcludes(el);

                Log.Info("Backup", "已从备份恢复: " + path);
                return true;
            }
            catch (Exception ex)
            {
                error = "backup.restoreFailed:" + ex.Message;
                return false;
            }
        }

        private static void Prune()
        {
            try
            {
                string[] files = Directory.GetFiles(AppPaths.BackupDir, "backup-*.json");
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < files.Length - KeepCount; i++)
                {
                    try { File.Delete(files[i]); } catch { }
                }
            }
            catch { }
        }
    }
}
