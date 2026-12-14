using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PhotoToolkit.Core
{
    public class IndexBuildResult
    {
        public int Total, Reused, Added, Modified, Removed, ThumbsMade, ThumbsFailed;
        public long ElapsedMs;
        public string IndexPath;
    }

    /// <summary>
    /// 索引构建 / 增量更新（C# 版，产物与 PowerShell 版完全兼容）。
    /// 判断变化：相对路径 + 文件大小 + 修改时间；未变化直接复用旧条目。
    /// </summary>
    public static class IndexBuilder
    {
        private static readonly string[] MediaExt =
        {
            ".jpg", ".jpeg", ".png", ".tif", ".tiff", ".bmp",
            ".nef", ".dng", ".cr2", ".arw", ".rw2", ".orf",
            ".mov", ".mp4", ".avi", ".mts", ".m2ts"
        };

        private static readonly string[] SkipSegments = { "_缓存", "_工具", ".git", "$RECYCLE.BIN", "System Volume Information" };

        private static readonly JsonSerializerOptions ReadOpts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        private static readonly JsonSerializerOptions WriteOpts = new JsonSerializerOptions { WriteIndented = false };

        // 同一时间只允许一个构建（防止两个实例同时写索引）
        private static readonly Mutex BuildLock = new Mutex(false, @"Global\PhotoToolkit.IndexBuild");

        public static IndexBuildResult Build(string root, bool incremental, int thumbSize,
            IProgress<string> log, CancellationToken token)
        {
            bool gotLock = false;
            try { gotLock = BuildLock.WaitOne(TimeSpan.FromSeconds(30)); }
            catch (AbandonedMutexException) { gotLock = true; }
            if (!gotLock)
                throw new InvalidOperationException("另一个程序实例正在更新索引，请稍候再试。");
            try
            {
                return BuildCore(root, incremental, thumbSize, log, token);
            }
            finally
            {
                try { BuildLock.ReleaseMutex(); } catch { }
            }
        }

        private static IndexBuildResult BuildCore(string root, bool incremental, int thumbSize,
            IProgress<string> log, CancellationToken token)
        {
            var sw = Stopwatch.StartNew();
            var result = new IndexBuildResult { IndexPath = Library.IndexPath(root) };
            log?.Report("扫描文件...");

            string thumbDir = Library.ThumbDir(root);
            Directory.CreateDirectory(thumbDir);

            var files = new List<FileInfo>();
            foreach (var f in EnumerateMedia(root))
            {
                token.ThrowIfCancellationRequested();
                files.Add(f);
            }
            log?.Report("发现 " + files.Count + " 个媒体文件");

            // 旧索引
            var old = new Dictionary<string, IndexItem>(StringComparer.OrdinalIgnoreCase);
            if (incremental && File.Exists(result.IndexPath))
            {
                try
                {
                    var doc = JsonSerializer.Deserialize<IndexDoc>(File.ReadAllText(result.IndexPath), ReadOpts);
                    if (doc?.items != null)
                        foreach (var it in doc.items)
                            if (!string.IsNullOrEmpty(it.p)) old[it.p] = it;
                }
                catch { }
            }

            var items = new List<IndexItem>(files.Count);
            var pending = new List<IndexItem>();
            var pendingSrc = new List<string>();

            log?.Report(incremental ? "比对变化..." : "读取 EXIF...");
            int done = 0;
            foreach (var f in files)
            {
                token.ThrowIfCancellationRequested();
                string rel = Path.GetRelativePath(root, f.FullName);
                string mtime = f.LastWriteTime.ToString("yyyy-MM-ddTHH:mm:ss");
                string ext = f.Extension.ToLowerInvariant();
                bool isVideo = ext == ".mov" || ext == ".mp4" || ext == ".avi" || ext == ".mts" || ext == ".m2ts";

                IndexItem reuse;
                if (old.TryGetValue(rel, out reuse) && reuse.s == f.Length && reuse.m == mtime
                    && !string.IsNullOrEmpty(reuse.t) && ThumbMaker.IsValid(Path.Combine(thumbDir, reuse.t)))
                {
                    items.Add(reuse);
                    result.Reused++;
                    continue;
                }

                var it2 = new IndexItem
                {
                    p = rel,
                    n = f.Name,
                    s = f.Length,
                    m = mtime,
                    c = FirstSegment(rel),
                    k = isVideo ? "video" : "photo",
                    t = ThumbMaker.ThumbName(rel),
                    o = 1
                };

                if (isVideo)
                {
                    it2.d = mtime;
                }
                else
                {
                    Exif.Info info = null;
                    try { info = Exif.Read(f.FullName); } catch { }
                    if (info != null)
                    {
                        it2.o = info.Orientation;
                        it2.md = CleanModel(info.Make, info.Model);
                        if (info.Taken.HasValue)
                            it2.d = info.Taken.Value.ToString("yyyy-MM-ddTHH:mm:ss");
                    }
                    if (string.IsNullOrEmpty(it2.d)) it2.d = mtime;
                }

                if (old.ContainsKey(rel)) result.Modified++; else result.Added++;
                items.Add(it2);

                if (!File.Exists(Path.Combine(thumbDir, it2.t)))
                {
                    pending.Add(it2);
                    pendingSrc.Add(f.FullName);
                }

                done++;
                if (done % 200 == 0) log?.Report(string.Format("扫描 {0}/{1}", done, files.Count));
            }

            // 生成缺失的缩略图（并行）
            if (pending.Count > 0)
            {
                log?.Report(string.Format("生成缩略图 0/{0}", pending.Count));
                int made = 0;
                object gate = new object();
                var opts = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Math.Min(Environment.ProcessorCount, 4)) };
                Parallel.For(0, pending.Count, opts, i =>
                {
                    if (token.IsCancellationRequested) return;
                    string dst = Path.Combine(thumbDir, pending[i].t);
                    bool ok = pending[i].k == "video"
                        ? VideoThumb.Build(pendingSrc[i], dst, Math.Max(thumbSize, 320))
                        : ThumbMaker.Build(pendingSrc[i], dst, thumbSize);
                    if (!ok)
                    {
                        // RAW 无内嵌预览时，尝试同名 JPG
                        string dir = Path.GetDirectoryName(pendingSrc[i]);
                        string stem = Path.GetFileNameWithoutExtension(pendingSrc[i]);
                        foreach (var sib in new[] { ".JPG", ".jpg", ".JPEG", ".jpeg" })
                        {
                            string cand = Path.Combine(dir, stem + sib);
                            if (File.Exists(cand) && ThumbMaker.Build(cand, dst, thumbSize)) { ok = true; break; }
                        }
                    }
                    lock (gate)
                    {
                        made++;
                        if (ok) result.ThumbsMade++; else result.ThumbsFailed++;
                        if (made % 100 == 0 || made == pending.Count)
                            log?.Report(string.Format("生成缩略图 {0}/{1}", made, pending.Count));
                    }
                });
            }

            // 移除已不存在的条目
            var existing = new HashSet<string>(items.Select(i => i.p), StringComparer.OrdinalIgnoreCase);
            result.Removed = old.Count(kv => !existing.Contains(kv.Key));

            result.Total = items.Count;
            var outDoc = new OutDoc
            {
                built = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss"),
                root = root,
                thumbSize = thumbSize,
                count = items.Count,
                reused = result.Reused,
                added = result.Added,
                modified = result.Modified,
                removedCount = result.Removed,
                items = items
            };

            string json = JsonSerializer.Serialize(outDoc, WriteOpts);
            AtomicFile.WriteAllText(result.IndexPath, json);

            CleanOrphanThumbs(thumbDir, items);

            result.ElapsedMs = sw.ElapsedMilliseconds;
            log?.Report(string.Format("完成：{0} 个文件（复用 {1}，新增 {2}，修改 {3}，移除 {4}），用时 {5:N1} 秒",
                result.Total, result.Reused, result.Added, result.Modified, result.Removed, sw.Elapsed.TotalSeconds));
            return result;
        }

        private static IEnumerable<FileInfo> EnumerateMedia(string root)
        {
            var stack = new Stack<string>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                string dir = stack.Pop();
                string[] subDirs = null;
                try { subDirs = Directory.GetDirectories(dir); } catch { }
                if (subDirs != null)
                {
                    foreach (var sd in subDirs)
                    {
                        string name = Path.GetFileName(sd);
                        bool skip = false;
                        foreach (var seg in SkipSegments)
                            if (name.Equals(seg, StringComparison.OrdinalIgnoreCase)) { skip = true; break; }
                        if (!skip) stack.Push(sd);
                    }
                }

                string[] names = null;
                try { names = Directory.GetFiles(dir); } catch { }
                if (names == null) continue;
                foreach (var n in names)
                {
                    string ext = Path.GetExtension(n).ToLowerInvariant();
                    if (Array.IndexOf(MediaExt, ext) < 0) continue;
                    FileInfo fi = null;
                    try { fi = new FileInfo(n); } catch { }
                    if (fi != null && fi.Exists) yield return fi;
                }
            }
        }

        private static string FirstSegment(string rel)
        {
            int i = rel.IndexOf('\\');
            return i > 0 ? rel.Substring(0, i) : rel;
        }

        private static string CleanModel(string make, string model)
        {
            string m = (model ?? "").Trim();
            if (string.IsNullOrEmpty(m)) m = (make ?? "").Trim();
            if (string.IsNullOrEmpty(m)) return "";
            m = m.Replace("\0", "").Trim();
            return m;
        }

        private static void CleanOrphanThumbs(string thumbDir, List<IndexItem> items)
        {
            try
            {
                var keep = new HashSet<string>(items.Where(i => !string.IsNullOrEmpty(i.t)).Select(i => i.t),
                    StringComparer.OrdinalIgnoreCase);
                foreach (var f in Directory.GetFiles(thumbDir, "*.jpg"))
                {
                    if (!keep.Contains(Path.GetFileName(f)))
                    {
                        try { File.Delete(f); } catch { }
                    }
                }
            }
            catch { }
        }

        private class OutDoc
        {
            public string built { get; set; }
            public string root { get; set; }
            public int thumbSize { get; set; }
            public int count { get; set; }
            public int reused { get; set; }
            public int added { get; set; }
            public int modified { get; set; }
            public int removedCount { get; set; }
            public List<IndexItem> items { get; set; }
        }
    }
}
