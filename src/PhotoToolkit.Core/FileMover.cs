using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace PhotoToolkit.Core
{
    /// <summary>文件搬迁结果</summary>
    public sealed class MoveOutcome
    {
        public string From { get; set; }
        public string To { get; set; }
        /// <summary>null 表示成功；否则是跳过/失败原因</summary>
        public string Error { get; set; }
        public bool Ok { get { return Error == null && To != null; } }
        public bool Skipped { get; set; }
    }

    /// <summary>
    /// 把照片文件搬到目标目录。
    /// - 同名冲突自动改名（name (2).jpg）
    /// - 同分区直接 File.Move，跨分区退化为复制+删除
    /// - 全程写 _缓存\移动日志.csv，便于事后追溯
    /// </summary>
    public static class FileMover
    {
        public static string LogPath(string libraryRoot)
        {
            return Path.Combine(libraryRoot, "_缓存", "移动日志.csv");
        }

        /// <summary>库内的年月目录：root\相机\年\年-月</summary>
        public static string TargetFolder(string libraryRoot, string camera, string year, string month)
        {
            string dir = libraryRoot;
            if (!string.IsNullOrEmpty(camera)) dir = Path.Combine(dir, camera);
            if (!string.IsNullOrEmpty(year)) dir = Path.Combine(dir, year);
            if (!string.IsNullOrEmpty(year) && !string.IsNullOrEmpty(month))
                dir = Path.Combine(dir, year + "-" + month);
            return dir;
        }

        public static List<MoveOutcome> MoveTo(string libraryRoot, string targetDir, IEnumerable<string> files)
        {
            var results = new List<MoveOutcome>();
            if (string.IsNullOrEmpty(targetDir)) return results;

            Directory.CreateDirectory(targetDir);
            string log = LogPath(libraryRoot);
            var sb = new StringBuilder();

            foreach (var from in files)
            {
                var o = new MoveOutcome { From = from };
                try
                {
                    if (!File.Exists(from))
                    {
                        o.Error = "源文件不存在";
                        results.Add(o);
                        continue;
                    }

                    string fromDir = Path.GetDirectoryName(from);
                    string name = Path.GetFileName(from);

                    if (string.Equals(fromDir.TrimEnd('\\'), targetDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                    {
                        o.Error = "已在目标目录";
                        o.Skipped = true;
                        results.Add(o);
                        continue;
                    }

                    string dest = Path.Combine(targetDir, name);
                    dest = UniqueName(dest);

                    try
                    {
                        File.Move(from, dest);
                    }
                    catch (IOException)
                    {
                        // 跨分区：复制后删除
                        File.Copy(from, dest, false);
                        File.Delete(from);
                    }

                    o.To = dest;
                    sb.AppendLine(string.Join(",", Csv(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")), Csv(from), Csv(dest)));
                }
                catch (Exception ex)
                {
                    o.Error = ex.Message;
                }
                results.Add(o);
            }

            try
            {
                if (sb.Length > 0)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(log));
                    bool isNew = !File.Exists(log);
                    using (var w = new StreamWriter(log, true, new UTF8Encoding(false)))
                    {
                        if (isNew) w.WriteLine("时间,原路径,新路径");
                        w.Write(sb.ToString());
                    }
                }
            }
            catch { }

            return results;
        }

        /// <summary>把一批文件搬回原位置（撤销用）</summary>
        public static List<MoveOutcome> Undo(IEnumerable<KeyValuePair<string, string>> moves)
        {
            var results = new List<MoveOutcome>();
            foreach (var kv in moves)
            {
                var o = new MoveOutcome { From = kv.Value };
                try
                {
                    if (!File.Exists(kv.Value)) { o.Error = "文件已不在原目标位置"; results.Add(o); continue; }
                    if (File.Exists(kv.Key)) { o.Error = "原位置已存在同名文件"; results.Add(o); continue; }
                    string dir = Path.GetDirectoryName(kv.Key);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    try { File.Move(kv.Value, kv.Key); }
                    catch (IOException) { File.Copy(kv.Value, kv.Key, false); File.Delete(kv.Value); }
                    o.To = kv.Key;
                }
                catch (Exception ex) { o.Error = ex.Message; }
                results.Add(o);
            }
            return results;
        }

        private static string UniqueName(string path)
        {
            if (!File.Exists(path)) return path;
            string dir = Path.GetDirectoryName(path);
            string baseName = Path.GetFileNameWithoutExtension(path);
            string ext = Path.GetExtension(path);
            for (int i = 2; i < 1000; i++)
            {
                string candidate = Path.Combine(dir, string.Format("{0} ({1}){2}", baseName, i, ext));
                if (!File.Exists(candidate)) return candidate;
            }
            return Path.Combine(dir, baseName + "_" + Guid.NewGuid().ToString("N").Substring(0, 6) + ext);
        }

        private static string Csv(string s)
        {
            if (string.IsNullOrEmpty(s)) return "\"\"";
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }
    }
}
