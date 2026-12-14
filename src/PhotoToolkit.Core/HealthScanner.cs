using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace PhotoToolkit.Core
{
    public class HealthItem
    {
        public string Kind { get; set; }
        public string Path { get; set; }
        public string Detail { get; set; }
    }

    public class HealthResult
    {
        public int Indexed, Missing, NoCameraModel, NoThumb, VideoNoThumb, Orphans;
        public int DateMismatch;            // 所在年月与拍摄时间不一致
        public int DupGroups;               // 同大小候选组
        public long DupBytes;               // 潜在可回收
        public long ElapsedMs;
        public List<HealthItem> Items = new List<HealthItem>();
    }

    /// <summary>
    /// 照片库体检：只读扫描，不改任何文件。
    /// 检查项目：索引条目是否还存在、缺缩略图、视频缺封面、孤立缩略图、
    /// 无机身型号（多半无 EXIF）、所在年月与拍摄时间不符、同大小重复候选。
    /// </summary>
    public static class HealthScanner
    {
        private static readonly JsonSerializerOptions JsonOpts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

        public static HealthResult Scan(string root, bool deepHash, IProgress<string> log, CancellationToken ct)
        {
            var res = new HealthResult();
            var sw = System.Diagnostics.Stopwatch.StartNew();

            string idxPath = Library.IndexPath(root);
            if (!File.Exists(idxPath)) throw new FileNotFoundException("找不到索引文件", idxPath);
            var doc = JsonSerializer.Deserialize<IndexDoc>(File.ReadAllText(idxPath), JsonOpts);
            var items = doc?.items ?? new List<IndexItem>();
            res.Indexed = items.Count;
            log?.Report(string.Format("索引 {0} 条，开始检查...", items.Count));

            string thumbDir = Library.ThumbDir(root);
            var usedThumbs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var sizeMap = new Dictionary<long, List<IndexItem>>();

            int done = 0;
            foreach (var it in items)
            {
                ct.ThrowIfCancellationRequested();
                done++;
                if (done % 500 == 0) log?.Report(string.Format("体检 {0}/{1}", done, items.Count));

                string full = Path.Combine(root, it.p ?? "");
                if (!File.Exists(full))
                {
                    res.Missing++;
                    res.Items.Add(new HealthItem { Kind = "文件缺失", Path = it.p, Detail = "索引里有，磁盘上没有" });
                    continue;
                }

                if (!string.IsNullOrEmpty(it.t))
                {
                    usedThumbs.Add(it.t);
                    if (!File.Exists(Path.Combine(thumbDir, it.t)))
                    {
                        if (string.Equals(it.k, "video", StringComparison.OrdinalIgnoreCase)) res.VideoNoThumb++;
                        else res.NoThumb++;
                        res.Items.Add(new HealthItem
                        {
                            Kind = string.Equals(it.k, "video", StringComparison.OrdinalIgnoreCase) ? "视频缺封面" : "缺缩略图",
                            Path = it.p,
                            Detail = "缩略图文件不存在"
                        });
                    }
                }
                else
                {
                    if (string.Equals(it.k, "video", StringComparison.OrdinalIgnoreCase)) res.VideoNoThumb++;
                    else res.NoThumb++;
                }

                if (string.Equals(it.k, "photo", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(it.md))
                {
                    res.NoCameraModel++;
                    res.Items.Add(new HealthItem { Kind = "无机身型号", Path = it.p, Detail = "可能没有 EXIF" });
                }

                // 所在年月 vs 拍摄时间
                string d = it.d ?? "";
                if (d.Length >= 7)
                {
                    string ym = d.Substring(0, 7);
                    string rel = (it.p ?? "").Replace('/', '\\');
                    if (rel.Contains("\\") && !rel.StartsWith("99-日期异常", StringComparison.OrdinalIgnoreCase)
                        && !rel.StartsWith("03-选片", StringComparison.OrdinalIgnoreCase)
                        && !rel.StartsWith("04-商用出片", StringComparison.OrdinalIgnoreCase)
                        && !rel.StartsWith("09-未识别", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!rel.Contains(ym))
                        {
                            res.DateMismatch++;
                            res.Items.Add(new HealthItem
                            {
                                Kind = "年月不符",
                                Path = it.p,
                                Detail = "拍摄时间 " + ym + "，但不在对应年月目录"
                            });
                        }
                    }
                }

                // 同大小分组（>2MB 才值得关注）
                if (it.s > 2L * 1024 * 1024)
                {
                    List<IndexItem> lst;
                    if (!sizeMap.TryGetValue(it.s, out lst)) { lst = new List<IndexItem>(); sizeMap[it.s] = lst; }
                    lst.Add(it);
                }
            }

            // 同大小候选 -> 可选深度哈希确认
            foreach (var kv in sizeMap.Where(k => k.Value.Count > 1))
            {
                var group = kv.Value;
                if (!deepHash)
                {
                    res.DupGroups++;
                    res.DupBytes += kv.Key * (group.Count - 1);
                    foreach (var it in group.Skip(1))
                        res.Items.Add(new HealthItem { Kind = "大小重复(未校验)", Path = it.p, Detail = "同为 " + (kv.Key / 1024 / 1024) + " MB" });
                    continue;
                }

                ct.ThrowIfCancellationRequested();
                var byHash = new Dictionary<string, List<IndexItem>>(StringComparer.OrdinalIgnoreCase);
                foreach (var it in group)
                {
                    string full = Path.Combine(root, it.p ?? "");
                    string h;
                    try { h = Sha256(full); } catch { continue; }
                    List<IndexItem> lst;
                    if (!byHash.TryGetValue(h, out lst)) { lst = new List<IndexItem>(); byHash[h] = lst; }
                    lst.Add(it);
                }
                foreach (var hg in byHash.Where(k => k.Value.Count > 1))
                {
                    res.DupGroups++;
                    res.DupBytes += kv.Key * (hg.Value.Count - 1);
                    foreach (var it in hg.Value.Skip(1))
                        res.Items.Add(new HealthItem
                        {
                            Kind = "内容重复",
                            Path = it.p,
                            Detail = "与 " + hg.Value[0].p + " 内容相同"
                        });
                }
            }

            // 孤立缩略图
            try
            {
                foreach (var f in Directory.GetFiles(thumbDir, "*.jpg"))
                {
                    if (!usedThumbs.Contains(Path.GetFileName(f))) res.Orphans++;
                }
            }
            catch { }

            res.ElapsedMs = sw.ElapsedMilliseconds;
            log?.Report(string.Format("体检完成：{0} 条，缺失 {1}，缺缩略图 {2}/{3}，孤立 {4}，年月不符 {5}，重复候选 {6} 组",
                res.Indexed, res.Missing, res.NoThumb, res.VideoNoThumb, res.Orphans, res.DateMismatch, res.DupGroups));
            return res;
        }

        private static string Sha256(string path)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20))
            {
                byte[] h = sha.ComputeHash(fs);
                var sb = new System.Text.StringBuilder(h.Length * 2);
                foreach (var b in h) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }
    }
}
