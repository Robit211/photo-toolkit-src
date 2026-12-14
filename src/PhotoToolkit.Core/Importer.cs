using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace PhotoToolkit.Core
{
    public class ImportOptions
    {
        public string SourceRoot { get; set; }
        public string TargetRoot { get; set; }
        public bool UseExif { get; set; } = true;      // 读 EXIF 判断相机与拍摄时间
        public bool FastDedupe { get; set; } = true;   // 大小+时间一致即免哈希；否则仍比 MD5
        public bool CopyNotMove { get; set; } = true;  // true=复制，false=移动
        public int Threads { get; set; } = 1;
        public bool DryRun { get; set; } = true;
    }

    public class ImportPlanItem : System.ComponentModel.INotifyPropertyChanged
    {
        public string Src { get; set; }
        public long Size { get; set; }
        public bool IsVideo { get; set; }
        public string Camera { get; set; }
        public DateTime Date { get; set; }
        public string DateSource { get; set; }
        /// <summary>EXIF 拍摄时间与文件修改时间相差过大（疑似相机时钟异常）</summary>
        public bool DateSuspect { get; set; }
        public string Warning => DateSuspect ? "⚠ 拍摄时间可疑" : "";

        private string _dst; private string _status = "待导入"; private string _note = "";
        public string Dst { get => _dst; set { _dst = value; Raise(nameof(Dst)); Raise(nameof(TargetDir)); } }
        public string Status { get => _status; set { _status = value; Raise(nameof(Status)); } }
        public string Note { get => _note; set { _note = value; Raise(nameof(Note)); } }

        public string FileName => System.IO.Path.GetFileName(Src ?? "");
        public string TargetDir => string.IsNullOrEmpty(Dst) ? "" : System.IO.Path.GetDirectoryName(Dst);
        public string DateText => Date.ToString("yyyy-MM-dd HH:mm")
            + (DateSuspect ? "  ⚠" : "");
        public string SizeText => Size >= 1024L * 1024 ? (Size / 1024.0 / 1024).ToString("N1") + " MB"
                                : (Size / 1024.0).ToString("N0") + " KB";

        public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
        private void Raise(string n) => PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(n));
    }

    public class ImportStats
    {
        public int Planned, Skipped, Copied, Failed;
        public long BytesCopied;
        public long ElapsedMs;
        public string LogPath;
    }

    /// <summary>
    /// 导入：把来源目录的照片按「相机\年\年-月」归档，视频进「相机\视频」。
    /// 规则与 PowerShell 版一致，另外补了三处安全约束：
    ///   1) 判重必须"大小 + 修改时间"都一致才免哈希，否则一律比 MD5（避免同名同大小误判）
    ///   2) 同一批次内的重名也会依次改名为 _1/_2（不会互相覆盖或报错）
    ///   3) 来源不允许位于照片库内部，避免自己导给自己
    /// </summary>
    public static class Importer
    {
        public const string UnknownCam = "09-未识别相机";
        public const string BadDateDir = "99-日期异常";
        public static readonly DateTime DateFloor = new DateTime(2001, 1, 1);

        private static readonly string[] PhotoExt =
            { ".jpg", ".jpeg", ".nef", ".tif", ".tiff", ".heic", ".dng", ".cr2", ".arw", ".png", ".bmp" };
        private static readonly string[] VideoExt =
            { ".mov", ".mp4", ".avi", ".m4v", ".mts", ".mkv", ".m2ts" };

        private static readonly string[] SkipSegments =
            { "_缓存", "_工具", ".git", "$RECYCLE.BIN", "System Volume Information" };

        // ---------------- 相机与日期 ----------------

        private static string ResolveCamera(string filePath, string model, List<CameraRule> rules)
        {
            // ① EXIF 机身型号
            string byModel = CameraRules.MatchModel(rules, model);
            if (!string.IsNullOrEmpty(byModel)) return byModel;

            // ② 源目录名（向上 3 层）
            string cur = Path.GetDirectoryName(filePath);
            for (int i = 0; i < 3 && !string.IsNullOrEmpty(cur); i++)
            {
                string name = Path.GetFileName(cur) ?? "";
                string byTag = CameraRules.MatchPathTag(rules, name);
                if (!string.IsNullOrEmpty(byTag)) return byTag;
                cur = Path.GetDirectoryName(cur);
            }

            // ③ 文件名末尾编号区间
            string baseName = Path.GetFileNameWithoutExtension(filePath) ?? "";
            var m = Regex.Match(baseName, "(\\d{4,})$");
            if (m.Success)
            {
                int n;
                if (int.TryParse(m.Groups[1].Value, out n))
                {
                    string byNum = CameraRules.MatchNumber(rules, n);
                    if (!string.IsNullOrEmpty(byNum)) return byNum;
                }
            }
            return UnknownCam;
        }
        private static bool IsPhoto(string path) => Array.IndexOf(PhotoExt, Path.GetExtension(path).ToLowerInvariant()) >= 0;
        private static bool IsVideo(string path) => Array.IndexOf(VideoExt, Path.GetExtension(path).ToLowerInvariant()) >= 0;

        /// <summary>计算归档路径（不含判重与改名）</summary>
        public static ImportPlanItem Place(string srcPath, string targetRoot, bool useExif, CameraConfig cfg = null, int suspectDays = 180)
        {
            if (cfg == null) { string _e; cfg = CameraRules.LoadConfig(targetRoot, true, out _e); }
            var rules = cfg.Rules;
            var fi = new FileInfo(srcPath);
            bool video = IsVideo(srcPath);

            string model = "";
            DateTime date = fi.LastWriteTime;
            string dateSource = "文件时间";

            if (useExif && !video)
            {
                try
                {
                    var info = Exif.Read(srcPath);
                    if (info != null)
                    {
                        model = info.Model;
                        if (info.Taken.HasValue) { date = info.Taken.Value; dateSource = "EXIF"; }
                    }
                }
                catch { }
            }

            string cam = ResolveCamera(srcPath, model, rules);
            if (cam == UnknownCam)
            {
                // 未匹配到规则：按配置决定是自动用型号建目录，还是统一进 09-未识别相机
                if (cfg.AutoByModel)
                {
                    string auto = CameraRules.FolderFromModel(model);
                    if (auto.Length > 0) cam = "05-" + auto;
                }
            }
            string dir;
            if (date < DateFloor) dir = Path.Combine(targetRoot, BadDateDir);
            else if (video) dir = Path.Combine(targetRoot, cam, "视频");
            else dir = Path.Combine(targetRoot, cam, date.ToString("yyyy"), date.ToString("yyyy-MM"));

            // 可疑日期：EXIF 拍摄时间与文件修改时间相差过大（常见于相机时钟被重置）
            bool suspect = false;
            if (dateSource == "EXIF" && suspectDays > 0)
            {
                double days = Math.Abs((fi.LastWriteTime - date).TotalDays);
                suspect = days > suspectDays;
            }

            return new ImportPlanItem
            {
                DateSuspect = suspect,
                Src = srcPath,
                Dst = Path.Combine(dir, fi.Name),
                Size = fi.Length,
                IsVideo = video,
                Camera = cam,
                Date = date,
                DateSource = dateSource
            };
        }

        /// <summary>来源不得位于照片库内（含相等），否则等于自己导给自己</summary>
        public static bool IsSourceInsideTarget(string sourceRoot, string targetRoot)
        {
            if (string.IsNullOrEmpty(sourceRoot) || string.IsNullOrEmpty(targetRoot)) return false;
            string s = Path.GetFullPath(sourceRoot).TrimEnd('\\') + "\\";
            string t = Path.GetFullPath(targetRoot).TrimEnd('\\') + "\\";
            return s.StartsWith(t, StringComparison.OrdinalIgnoreCase);
        }

        // ---------------- 规划 ----------------

        public static List<ImportPlanItem> Plan(ImportOptions opt, IProgress<string> log, CancellationToken ct)
        {
            var list = new List<ImportPlanItem>();
            if (string.IsNullOrEmpty(opt.SourceRoot) || !Directory.Exists(opt.SourceRoot))
                throw new DirectoryNotFoundException("来源目录不存在：" + opt.SourceRoot);
            if (IsSourceInsideTarget(opt.SourceRoot, opt.TargetRoot))
                throw new InvalidOperationException("来源目录位于照片库内部，不能导入到自己：\r\n" + opt.SourceRoot);

            string ruleErr;
            var cfg = CameraRules.LoadConfig(opt.TargetRoot, true, out ruleErr);
            var rules = cfg.Rules;
            if (!string.IsNullOrEmpty(ruleErr)) log?.Report("相机规则提示：" + ruleErr);

            var files = new List<string>();
            var stack = new Stack<string>();
            stack.Push(opt.SourceRoot);
            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                string dir = stack.Pop();
                try
                {
                    foreach (var sd in Directory.GetDirectories(dir))
                    {
                        string name = Path.GetFileName(sd);
                        bool skip = false;
                        foreach (var seg in SkipSegments)
                            if (name.Equals(seg, StringComparison.OrdinalIgnoreCase)) { skip = true; break; }
                        if (!skip && cfg != null && cfg.IsSkipped(name)) skip = true;   // 受保护目录（选片/成品等）
                        if (!skip) stack.Push(sd);
                    }
                    foreach (var f in Directory.GetFiles(dir))
                        if (IsPhoto(f) || IsVideo(f)) files.Add(f);
                }
                catch { }
            }



            log?.Report(string.Format("发现 {0} 个媒体文件（相机规则 {1} 条，跳过目录 {2} 个），开始规划...",
                files.Count, rules.Count, cfg.SkipFolders.Count));

            var takenDst = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // 本批次已占用的目标路径
            int done = 0;

            foreach (var f in files)
            {
                ct.ThrowIfCancellationRequested();
                done++;

                ImportPlanItem item;
                try { item = Place(f, opt.TargetRoot, opt.UseExif, cfg, cfg.SuspiciousDateDays); }
                catch (Exception ex)
                {
                    list.Add(new ImportPlanItem
                    {
                        Src = f,
                        Status = "跳过",
                        Note = "读取失败：" + Friendly(ex)
                    });
                    continue;
                }

                // ---- 判重 ----
                try
                {
                    if (File.Exists(item.Dst))
                    {
                        var dstInfo = new FileInfo(item.Dst);
                        var srcInfo = new FileInfo(f);

                        if (dstInfo.Length == item.Size)
                        {
                            bool sameTime = Math.Abs((dstInfo.LastWriteTime - srcInfo.LastWriteTime).TotalSeconds) < 2;

                            // 只有"大小 + 修改时间"都一致才免哈希
                            if (sameTime && opt.FastDedupe)
                            {
                                item.Status = "跳过";
                                item.Note = "已存在（大小与时间一致）";
                                list.Add(item);
                                continue;
                            }
                            // 其余情况一律比内容，避免同名同大小误判
                            if (Md5Equal(f, item.Dst))
                            {
                                item.Status = "跳过";
                                item.Note = "内容相同";
                                list.Add(item);
                                continue;
                            }
                        }

                        // 同名不同内容：先看已有 _n 副本里有没有同样的内容
                        string sameVariant = FindSameContentVariant(item.Dst, f);
                        if (sameVariant != null)
                        {
                            item.Status = "跳过";
                            item.Note = "内容相同（已有副本 " + Path.GetFileName(sameVariant) + "）";
                            list.Add(item);
                            continue;
                        }
                        // 真正的不同内容：改名
                        item.Dst = UniqueName(item.Dst, takenDst);
                        item.Note = "重命名";
                    }
                    else if (takenDst.Contains(item.Dst))
                    {
                        // 本批次内已有同名目标（不同来源），同样改名
                        item.Dst = UniqueName(item.Dst, takenDst);
                        item.Note = "批次内重名";
                    }
                }
                catch { }

                takenDst.Add(item.Dst);
                item.Status = "待导入";
                list.Add(item);

                if (done % 500 == 0) log?.Report(string.Format("规划 {0}/{1}", done, files.Count));
            }

            // 第二种可疑判定：同一来源文件夹内，EXIF 日期与"中位数"相差过大的（典型是相机时钟被重置的单张）
            try
            {
                int limit = cfg.SuspiciousDateDays > 0 ? cfg.SuspiciousDateDays : 180;
                foreach (var grp in list.Where(x => x.DateSource == "EXIF" && x.Status == "待导入")
                                         .GroupBy(x => Path.GetDirectoryName(x.Src) ?? ""))
                {
                    var items = grp.ToList();
                    if (items.Count < 2) continue;
                    var ticks = items.Select(x => x.Date.Ticks).OrderBy(x => x).ToList();
                    long median = ticks[ticks.Count / 2];
                    foreach (var it in items)
                    {
                        double days = Math.Abs((it.Date.Ticks - median) / (double)TimeSpan.TicksPerDay);
                        if (days > limit) it.DateSuspect = true;
                    }
                }
            }
            catch { }

            int suspectCnt = list.Count(x => x.DateSuspect);
            log?.Report(string.Format("规划完成：待导入 {0}，跳过 {1}{2}",
                list.Count(x => x.Status == "待导入"), list.Count(x => x.Status == "跳过"),
                suspectCnt > 0 ? string.Format("，其中 {0} 张拍摄时间可疑（与文件时间相差超过 {1} 天）", suspectCnt, cfg.SuspiciousDateDays) : ""));
            return list;
        }

        /// <summary>在 target 所属目录里查找 "同名_数字.扩展名" 中大小相同、MD5 相同的副本</summary>
        private static string FindSameContentVariant(string target, string srcPath)
        {
            try
            {
                string dir = Path.GetDirectoryName(target);
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return null;
                string stem = Path.GetFileNameWithoutExtension(target);
                string ext = Path.GetExtension(target);
                var srcInfo = new FileInfo(srcPath);

                foreach (var cand in Directory.GetFiles(dir, stem + "_*" + ext))
                {
                    var ci = new FileInfo(cand);
                    if (ci.Length != srcInfo.Length) continue;
                    // 名字必须严格是 stem_数字.ext
                    string nameNoExt = Path.GetFileNameWithoutExtension(cand);
                    if (!Regex.IsMatch(nameNoExt, Regex.Escape(stem) + "_\\d+$", RegexOptions.IgnoreCase)) continue;
                    if (Md5Equal(srcPath, cand)) return cand;
                }
            }
            catch { }
            return null;
        }

        /// <summary>在磁盘与本批次已占用集合里同时避让，生成 _1/_2…</summary>
        private static string UniqueName(string dst, HashSet<string> taken)
        {
            string dir = Path.GetDirectoryName(dst);
            string stem = Path.GetFileNameWithoutExtension(dst);
            string ext = Path.GetExtension(dst);
            int i = 1;
            while (true)
            {
                string cand = Path.Combine(dir, stem + "_" + i + ext);
                if (!File.Exists(cand) && (taken == null || !taken.Contains(cand))) return cand;
                i++;
            }
        }

        private static bool Md5Equal(string a, string b)
        {
            try
            {
                using (var ma = System.Security.Cryptography.MD5.Create())
                using (var fa = File.OpenRead(a))
                {
                    byte[] ha = ma.ComputeHash(fa);
                    using (var mb = System.Security.Cryptography.MD5.Create())
                    using (var fb = File.OpenRead(b))
                    {
                        byte[] hb = mb.ComputeHash(fb);
                        if (ha.Length != hb.Length) return false;
                        for (int i = 0; i < ha.Length; i++) if (ha[i] != hb[i]) return false;
                        return true;
                    }
                }
            }
            catch { return false; }
        }

        // ---------------- 执行 ----------------

        public static ImportStats Execute(ImportOptions opt, List<ImportPlanItem> plan, IProgress<string> log, CancellationToken ct)
        {
            if (opt.DryRun)
                throw new InvalidOperationException("当前处于预演模式，不会改动文件；请先取消「仅预演」。");
            if (IsSourceInsideTarget(opt.SourceRoot, opt.TargetRoot))
                throw new InvalidOperationException("来源目录位于照片库内部，已中止。");

            var stats = new ImportStats();
            var todo = plan.Where(p => p.Status == "待导入").ToList();
            stats.Planned = plan.Count;
            stats.Skipped = plan.Count - todo.Count;
            var sw = System.Diagnostics.Stopwatch.StartNew();

            int done = 0, copied = 0, failed = 0;
            long bytes = 0;
            object gate = new object();
            var logRows = new List<string[]>();

            var po = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, opt.Threads), CancellationToken = ct };
            Parallel.ForEach(todo, po, item =>
            {
                string result = "完成";
                string note = "";
                try
                {
                    if (!File.Exists(item.Src))
                        throw new FileNotFoundException("源文件已不存在");

                    string dir = Path.GetDirectoryName(item.Dst);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

                    if (opt.CopyNotMove) File.Copy(item.Src, item.Dst, false);
                    else File.Move(item.Src, item.Dst);

                    lock (gate) { copied++; bytes += item.Size; }
                }
                catch (Exception ex)
                {
                    result = "失败";
                    note = Friendly(ex);
                    lock (gate) { failed++; }
                }

                item.Status = result;
                if (!string.IsNullOrEmpty(note)) item.Note = note;

                lock (gate)
                {
                    logRows.Add(new[] { DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), item.Src, item.Dst, result, item.Note ?? "" });
                    done++;
                    if (done % 25 == 0 || done == todo.Count)
                        log?.Report(string.Format("导入中 {0}/{1}  成功 {2} 失败 {3}", done, todo.Count, copied, failed));
                }
            });

            sw.Stop();
            stats.Copied = copied;
            stats.Failed = failed;
            stats.BytesCopied = bytes;
            stats.ElapsedMs = sw.ElapsedMilliseconds;
            stats.LogPath = WriteLog(opt.TargetRoot, logRows);
            log?.Report(string.Format("完成：成功 {0}，失败 {1}，跳过 {2}，用时 {3:N1} 秒",
                copied, failed, stats.Skipped, sw.Elapsed.TotalSeconds));
            return stats;
        }

        /// <summary>把每次导入的结果追加写入 _缓存\导入日志.csv，便于事后追溯</summary>
        private static string WriteLog(string targetRoot, List<string[]> rows)
        {
            try
            {
                if (rows == null || rows.Count == 0) return null;
                string dir = Path.Combine(targetRoot, "_缓存");
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, "导入日志.csv");
                var sb = new StringBuilder();
                if (!File.Exists(path))
                    sb.AppendLine("时间,来源,目标,结果,说明");
                foreach (var r in rows)
                    sb.AppendLine(string.Join(",", r.Select(Csv)));
                File.AppendAllText(path, sb.ToString(), new UTF8Encoding(true));
                return path;
            }
            catch { return null; }
        }

        private static string Csv(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            if (s.IndexOfAny(new[] { ',', '"', '\r', '\n' }) < 0) return s;
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }

        /// <summary>把常见异常翻译成看得懂的中文</summary>
        private static string Friendly(Exception ex)
        {
            string m = ex.Message ?? "";
            if (ex is FileNotFoundException) return "源文件已不存在";
            if (m.IndexOf("being used by another process", StringComparison.OrdinalIgnoreCase) >= 0
                || m.IndexOf("正由另一进程使用", StringComparison.Ordinal) >= 0)
                return "文件被其他程序占用";
            if (m.IndexOf("Access is denied", StringComparison.OrdinalIgnoreCase) >= 0
                || m.IndexOf("拒绝访问", StringComparison.Ordinal) >= 0)
                return "没有权限访问该文件或目录";
            if (m.IndexOf("already exists", StringComparison.OrdinalIgnoreCase) >= 0)
                return "目标文件已存在";
            if (m.IndexOf("not enough space", StringComparison.OrdinalIgnoreCase) >= 0
                || m.IndexOf("磁盘空间不足", StringComparison.Ordinal) >= 0)
                return "磁盘空间不足";
            if (m.IndexOf("path is too long", StringComparison.OrdinalIgnoreCase) >= 0)
                return "路径过长";
            return m;
        }
    }
}
