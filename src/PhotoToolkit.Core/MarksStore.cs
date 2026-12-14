using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace PhotoToolkit.Core
{
    /// <summary>
    /// 评分与标记的读写。
    ///
    /// 键策略（双写，向后兼容）：
    ///   1) 指纹键  "相机|文件名(小写)|字节数"  —— 照片移动/改目录名后依然有效
    ///   2) 旧路径键 "相机\年\年-月\DSC_0001.JPG" —— 兼容 PowerShell 旧版
    ///
    /// 读取时优先指纹，其次旧路径。保存时两者都写，旧版仍能读到标记。
    /// </summary>
    public static class MarksStore
    {
        private static readonly JsonSerializerOptions JsonOpts = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        };

        /// <summary>
        /// 指纹：文件名(小写) + 字节数。
        /// 刻意不含目录——照片在库内换月份/换相机目录后依然能对上标记。
        /// 同为不同相机但同名同大小的概率可忽略；真重复时会同时命中，属可接受。
        /// </summary>
        public static string Fingerprint(IndexItem it)
        {
            if (it == null) return "";
            string name = (it.n ?? "").ToLowerInvariant();
            return name + "|" + it.s;
        }

        public static string Fingerprint(PhotoGroup g) => g == null ? "" : Fingerprint(g.Primary);

        public static Dictionary<string, MarkInfo> Load(string root)
        {
            var result = new Dictionary<string, MarkInfo>(StringComparer.OrdinalIgnoreCase);
            string path = Library.MarksPath(root);
            if (!File.Exists(path)) return result;
            try
            {
                var doc = JsonSerializer.Deserialize<Dictionary<string, MarkInfo>>(File.ReadAllText(path), JsonOpts);
                if (doc != null)
                    foreach (var kv in doc)
                        if (kv.Value != null) result[kv.Key] = kv.Value;
            }
            catch { }
            return result;
        }

        /// <summary>把标记套用到分组上（先指纹，后旧路径）</summary>
        public static void Apply(IEnumerable<PhotoGroup> groups, Dictionary<string, MarkInfo> marks)
        {
            if (groups == null || marks == null || marks.Count == 0) return;
            foreach (var g in groups)
            {
                if (g.Primary == null) continue;
                MarkInfo mi;
                if (marks.TryGetValue(Fingerprint(g), out mi))
                {
                    g.Rating = mi.r;
                    g.Flag = mi.f ?? "";
                    continue;
                }
                if (!string.IsNullOrEmpty(g.Primary.p) && marks.TryGetValue(g.Primary.p, out mi))
                {
                    g.Rating = mi.r;
                    g.Flag = mi.f ?? "";
                }
            }
        }

        /// <summary>保存：指纹键 + 旧路径键 双写</summary>
        public static void Save(string root, IEnumerable<PhotoGroup> groups)
        {
            var dict = new Dictionary<string, MarkInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (var g in groups)
            {
                if (g.Primary == null) continue;
                if (g.Rating == 0 && string.IsNullOrEmpty(g.Flag)) continue;
                var info = new MarkInfo { r = g.Rating, f = g.Flag ?? "" };

                string fp = Fingerprint(g);
                if (!string.IsNullOrEmpty(fp)) dict[fp] = info;
                if (!string.IsNullOrEmpty(g.Primary.p)) dict[g.Primary.p] = info;
            }

            string path = Library.MarksPath(root);
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

            // 首次迁移前备份一次旧文件
            if (File.Exists(path))
            {
                string bak = path + ".bak";
                if (!File.Exists(bak))
                {
                    try { File.Copy(path, bak, true); } catch { }
                }
            }

            string json = JsonSerializer.Serialize(dict, new JsonSerializerOptions { WriteIndented = false });
            AtomicFile.WriteAllText(path, json);
        }

        /// <summary>统计：旧路径键中有多少能被当前分组解析（用于迁移提示）</summary>
        public static int CountLegacyResolved(IEnumerable<PhotoGroup> groups, Dictionary<string, MarkInfo> marks)
        {
            if (marks == null || marks.Count == 0) return 0;
            int n = 0;
            foreach (var g in groups)
            {
                if (g.Primary == null) continue;
                if (!marks.ContainsKey(Fingerprint(g)) && marks.ContainsKey(g.Primary.p)) n++;
            }
            return n;
        }
    }
}
