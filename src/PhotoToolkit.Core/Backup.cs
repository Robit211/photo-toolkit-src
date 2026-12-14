using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PhotoToolkit.Core
{
    public class ManifestEntry
    {
        public string p { get; set; }   // 相对路径
        public long s { get; set; }     // 字节数
        public string m { get; set; }   // 修改时间
        public string h { get; set; }   // SHA-256
    }

    public class ManifestDoc
    {
        public string root { get; set; }
        public string created { get; set; }
        public string algo { get; set; } = "sha256";
        public int count { get; set; }
        public List<ManifestEntry> items { get; set; } = new List<ManifestEntry>();
    }

    public class BackupResult
    {
        public int Total, Hashed, Reused, Failed;
        public long Bytes;
        public long ElapsedMs;
    }

    public class VerifyResult
    {
        public int Checked, Ok, Missing, SizeMismatch, HashMismatch, Newer, Reused;
        public long ElapsedMs;
        public List<string> Problems { get; } = new List<string>();
    }

    /// <summary>
    /// 备份校验：为照片库生成 SHA-256 清单，之后可增量校验有无损坏/缺失。
    /// 清单是普通 JSON，可放在另一块硬盘或云端。
    /// </summary>
    public static class Backup
    {
        private static readonly string[] SkipSegments =
            { "_缓存", "_工具", "_备份清单", ".git", "$RECYCLE.BIN", "System Volume Information" };

        private static readonly JsonSerializerOptions JsonOpts = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            WriteIndented = true
        };

        public static string ManifestFile(string backupDir) => Path.Combine(backupDir, "manifest.json");
        public static string CacheBackupDir(string backupDir) => Path.Combine(backupDir, "cache");

        public static ManifestDoc LoadManifest(string backupDir)
        {
            string p = ManifestFile(backupDir);
            if (!File.Exists(p)) return null;
            try { return JsonSerializer.Deserialize<ManifestDoc>(File.ReadAllText(p), JsonOpts); }
            catch { return null; }
        }

        /// <summary>生成/更新清单；incremental=true 时跳过未变化的文件</summary>
        public static BackupResult Build(string root, string backupDir, bool incremental,
            IProgress<string> log, CancellationToken ct)
        {
            var res = new BackupResult();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Directory.CreateDirectory(backupDir);

            var old = new Dictionary<string, ManifestEntry>(StringComparer.OrdinalIgnoreCase);
            if (incremental)
            {
                var doc = LoadManifest(backupDir);
                if (doc?.items != null)
                    foreach (var e in doc.items) old[e.p] = e;
            }

            var files = new List<string>();
            var stack = new Stack<string>();
            stack.Push(root);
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
                        if (!skip) stack.Push(sd);
                    }
                    files.AddRange(Directory.GetFiles(dir));
                }
                catch { }
            }

            log?.Report(string.Format("发现 {0} 个文件，开始计算 SHA-256...", files.Count));
            var items = new List<ManifestEntry>(files.Count);
            int done = 0;
            foreach (var f in files)
            {
                ct.ThrowIfCancellationRequested();
                FileInfo fi;
                try { fi = new FileInfo(f); } catch { continue; }
                string rel = Path.GetRelativePath(root, f);
                string mtime = fi.LastWriteTime.ToString("yyyy-MM-ddTHH:mm:ss");

                ManifestEntry hit;
                if (old.TryGetValue(rel, out hit) && hit.s == fi.Length && hit.m == mtime && !string.IsNullOrEmpty(hit.h))
                {
                    items.Add(hit);
                    res.Reused++;
                    res.Bytes += fi.Length;
                }
                else
                {
                    string hash = null;
                    try { hash = Sha256(f); }
                    catch { res.Failed++; }
                    items.Add(new ManifestEntry { p = rel, s = fi.Length, m = mtime, h = hash });
                    res.Hashed++;
                    res.Bytes += fi.Length;
                }

                done++;
                if (done % 200 == 0 || done == files.Count)
                    log?.Report(string.Format("计算校验值 {0}/{1}（复用 {2}，新算 {3}）", done, files.Count, res.Reused, res.Hashed));
            }

            var outDoc = new ManifestDoc
            {
                root = root,
                created = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss"),
                algo = "sha256",
                count = items.Count,
                items = items
            };
            AtomicFile.WriteAllText(ManifestFile(backupDir), JsonSerializer.Serialize(outDoc, JsonOpts));

            res.Total = items.Count;
            res.ElapsedMs = sw.ElapsedMilliseconds;
            log?.Report(string.Format("清单完成：{0} 个文件，新算 {1}，复用 {2}，用时 {3:N1} 分钟",
                res.Total, res.Hashed, res.Reused, sw.Elapsed.TotalMinutes));
            return res;
        }

        /// <summary>按清单校验：缺失 / 大小不符 / 哈希不符</summary>
        public static VerifyResult Verify(string root, string backupDir, IProgress<string> log, CancellationToken ct)
        {
            var res = new VerifyResult();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var doc = LoadManifest(backupDir);
            if (doc == null) throw new FileNotFoundException("找不到清单：" + ManifestFile(backupDir));

            int total = doc.items?.Count ?? 0;
            log?.Report(string.Format("清单共 {0} 个文件，开始校验...", total));
            int done = 0;

            foreach (var e in doc.items ?? new List<ManifestEntry>())
            {
                ct.ThrowIfCancellationRequested();
                done++;
                string full = Path.Combine(root, e.p);
                res.Checked++;

                if (!File.Exists(full))
                {
                    res.Missing++;
                    res.Problems.Add("缺失: " + e.p);
                }
                else
                {
                    var fi = new FileInfo(full);
                    if (fi.Length != e.s)
                    {
                        res.SizeMismatch++;
                        res.Problems.Add(string.Format("大小不符: {0}（清单 {1}，现在 {2}）", e.p, e.s, fi.Length));
                    }
                    else if (string.IsNullOrEmpty(e.h))
                    {
                        res.Ok++;
                    }
                    else
                    {
                        string h = null;
                        try { h = Sha256(full); } catch { }
                        if (h == null) { res.HashMismatch++; res.Problems.Add("无法读取: " + e.p); }
                        else if (!string.Equals(h, e.h, StringComparison.OrdinalIgnoreCase))
                        {
                            res.HashMismatch++;
                            res.Problems.Add("内容被改动: " + e.p);
                        }
                        else res.Ok++;
                    }
                }

                if (done % 100 == 0 || done == total)
                    log?.Report(string.Format("校验 {0}/{1}（正常 {2}，问题 {3}）", done, total, res.Ok,
                        res.Missing + res.SizeMismatch + res.HashMismatch));
            }

            res.ElapsedMs = sw.ElapsedMilliseconds;
            log?.Report(string.Format("校验完成：正常 {0}，缺失 {1}，大小不符 {2}，内容改动 {3}，用时 {4:N1} 分钟",
                res.Ok, res.Missing, res.SizeMismatch, res.HashMismatch, sw.Elapsed.TotalMinutes));
            return res;
        }

        /// <summary>把索引与标记（很小）复制到备份目录，防止磁盘损坏时连评分一起丢</summary>
        public static int ExportCache(string root, string backupDir)
        {
            string dst = CacheBackupDir(backupDir);
            Directory.CreateDirectory(dst);
            int n = 0;
            foreach (var name in new[] { "index.json", "marks.json" })
            {
                string src = Path.Combine(Library.CacheDir(root), name);
                if (File.Exists(src))
                {
                    File.Copy(src, Path.Combine(dst, name), true);
                    n++;
                }
            }
            File.WriteAllText(Path.Combine(dst, "export.txt"),
                "导出时间: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\r\n源库: " + root + "\r\n",
                new UTF8Encoding(false));
            return n;
        }

        private static string Sha256(string path)
        {
            using (var sha = SHA256.Create())
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20))
            {
                byte[] h = sha.ComputeHash(fs);
                var sb = new StringBuilder(h.Length * 2);
                foreach (var b in h) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }
    }
}
