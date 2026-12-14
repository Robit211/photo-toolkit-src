using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace PhotoToolkit.Core
{
    /// <summary>照片库路径与索引/标记的读写（与 PowerShell 版共用同一份数据文件）</summary>
    public static class Library
    {
        public const string CacheFolder = "_缓存";
        public const string ThumbsFolder = "thumbs";

        public static string CacheDir(string root) => Path.Combine(root, CacheFolder);
        public static string IndexPath(string root) => Path.Combine(CacheDir(root), "index.json");
        public static string MarksPath(string root) => Path.Combine(CacheDir(root), "marks.json");
        public static string TagsPath(string root) => Path.Combine(CacheDir(root), "tags.json");
        public static string ThumbDir(string root) => Path.Combine(CacheDir(root), ThumbsFolder);

        private static readonly JsonSerializerOptions JsonOpts = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            WriteIndented = false
        };

        /// <summary>默认照片库：用户「图片」目录下的 照片库</summary>
        public static string DefaultRoot =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "照片库");

        /// <summary>载入索引并归组（JPG+NEF 合并），同时套用已有的评分标记</summary>
        public static List<PhotoGroup> LoadGroups(string root, out int fileCount)
        {
            fileCount = 0;
            string idx = IndexPath(root);
            if (!File.Exists(idx))
            {
                // 上次异常中断：尝试用备份恢复
                AtomicFile.TryRestoreFromBackup(idx);
            }
            if (!File.Exists(idx)) throw new FileNotFoundException("找不到索引文件，请先运行导入工具建立索引。", idx);

            var doc = JsonSerializer.Deserialize<IndexDoc>(File.ReadAllText(idx), JsonOpts);
            var items = doc?.items ?? new List<IndexItem>();
            fileCount = items.Count;

            string thumbDir = ThumbDir(root);
            var map = new Dictionary<string, PhotoGroup>(StringComparer.OrdinalIgnoreCase);

            foreach (var it in items)
            {
                string dir = Path.GetDirectoryName(it.p) ?? "";
                string baseName = Path.GetFileNameWithoutExtension(it.n);
                string key = (dir + "|" + baseName).ToLowerInvariant();

                PhotoGroup g;
                if (!map.TryGetValue(key, out g))
                {
                    g = new PhotoGroup
                    {
                        Key = key,
                        Dir = dir,
                        Base = baseName,
                        Members = new List<IndexItem>(),
                        Root = root,
                        ThumbDir = thumbDir
                    };
                    map[key] = g;
                }
                g.Members.Add(it);
            }

            foreach (var g in map.Values)
            {
                g.Primary =
                    g.Members.FirstOrDefault(m => m.n.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase))
                    ?? g.Members.FirstOrDefault(m => m.n.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase))
                    ?? g.Members.FirstOrDefault(m => m.n.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                    ?? g.Members[0];
            }

            // 标记：先按指纹匹配，再回退旧路径（兼容旧版数据）
            var marks = MarksStore.Load(root);
            MarksStore.Apply(map.Values, marks);

            // 标签
            TagStore.Apply(map.Values, TagStore.Load(root));

            // 默认按拍摄时间从新到旧；同一天内按文件名，保证顺序稳定
            return map.Values
                .OrderByDescending(g => g.Primary != null ? g.Primary.d : "")
                .ThenBy(g => g.Base ?? "", StringComparer.OrdinalIgnoreCase)
                .ToList();
        }


        /// <summary>从索引中移除指定相对路径（删除照片后调用，保持索引与实际一致）</summary>
        public static void RemoveFromIndex(string root, IEnumerable<string> relPaths)
        {
            string idx = IndexPath(root);
            if (!File.Exists(idx)) return;
            var set = new HashSet<string>(relPaths, StringComparer.OrdinalIgnoreCase);
            if (set.Count == 0) return;

            var doc = JsonSerializer.Deserialize<IndexDoc>(File.ReadAllText(idx), JsonOpts);
            if (doc == null) return;

            var items = doc.items ?? new List<IndexItem>();
            doc.items = items.Where(i => !set.Contains(i.p)).ToList();
            doc.count = doc.items.Count;

            string json = JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = false });
            AtomicFile.WriteAllText(idx, json);
        }
        /// <summary>把照片分组切成「行」，供虚拟化列表使用</summary>
        public static List<RowVm> BuildRows(IEnumerable<PhotoGroup> groups, int columns)
        {
            if (columns < 1) columns = 1;
            var list = groups as IList<PhotoGroup> ?? groups.ToList();
            var rows = new List<RowVm>((list.Count / columns) + 1);
            for (int i = 0; i < list.Count; i += columns)
            {
                var row = new RowVm { Items = new List<PhotoGroup>(columns) };
                for (int j = i; j < i + columns && j < list.Count; j++) row.Items.Add(list[j]);
                rows.Add(row);
            }
            return rows;
        }
    }
}
