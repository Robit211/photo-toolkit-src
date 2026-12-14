using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace PhotoToolkit.Core
{
    /// <summary>
    /// 标签存储：&lt;库&gt;\_缓存\tags.json
    /// 键与评分一致，用「文件名|字节数」指纹，照片在库内移动不丢标签。
    /// 保存时采用"读旧→改→原子写"，不会因为只加载了部分照片而丢掉其他标签。
    /// </summary>
    public static class TagStore
    {
        private static readonly JsonSerializerOptions JsonOpts = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        };

        public static Dictionary<string, List<string>> Load(string root)
        {
            var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string path = Library.TagsPath(root);
                if (!File.Exists(path)) return map;
                var doc = JsonSerializer.Deserialize<Dictionary<string, List<string>>>(File.ReadAllText(path, Encoding.UTF8), JsonOpts);
                if (doc != null)
                    foreach (var kv in doc)
                        if (kv.Value != null && kv.Value.Count > 0)
                            map[kv.Key] = Normalize(kv.Value);
            }
            catch { }
            return map;
        }

        /// <summary>把标签套到分组上</summary>
        public static void Apply(IEnumerable<PhotoGroup> groups, Dictionary<string, List<string>> map)
        {
            if (groups == null || map == null || map.Count == 0) return;
            foreach (var g in groups)
            {
                if (g.Primary == null) continue;
                List<string> tags;
                if (map.TryGetValue(MarksStore.Fingerprint(g), out tags) && tags != null && tags.Count > 0)
                    g.SetTags(tags, false);
            }
        }

        /// <summary>保存：合并旧数据，只更新传入的分组</summary>
        public static void Save(string root, IEnumerable<PhotoGroup> groups)
        {
            var map = Load(root);

            foreach (var g in groups)
            {
                if (g.Primary == null) continue;
                string key = MarksStore.Fingerprint(g);
                if (string.IsNullOrEmpty(key)) continue;

                if (g.Tags == null || g.Tags.Count == 0) map.Remove(key);
                else map[key] = Normalize(g.Tags);
            }

            var outMap = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in map.Where(k => k.Value != null && k.Value.Count > 0))
                outMap[kv.Key] = kv.Value;

            string path = Library.TagsPath(root);
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
            AtomicFile.WriteAllText(path, JsonSerializer.Serialize(outMap, new JsonSerializerOptions { WriteIndented = false }));
        }

        /// <summary>全库标签及使用次数（用于筛选下拉与建议）</summary>
        public static List<KeyValuePair<string, int>> AllTags(string root)
        {
            var counter = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in Load(root))
                foreach (var t in kv.Value)
                    counter[t] = counter.TryGetValue(t, out int c) ? c + 1 : 1;
            return counter.OrderByDescending(x => x.Value).ThenBy(x => x.Key, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static List<string> Normalize(IEnumerable<string> tags)
        {
            var list = new List<string>();
            foreach (var raw in tags)
            {
                string t = (raw ?? "").Trim().TrimStart('#').Trim();
                if (t.Length == 0 || t.Length > 24) continue;
                if (!list.Contains(t, StringComparer.OrdinalIgnoreCase)) list.Add(t);
            }
            return list;
        }
    }
}
