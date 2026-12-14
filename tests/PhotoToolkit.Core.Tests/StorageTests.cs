using System.IO;
using System.Linq;
using PhotoToolkit.Core;
using Xunit;

namespace PhotoToolkit.Core.Tests
{
    public class StorageTests
    {
        [Fact]
        public void AtomicFile_KeepsBackupAndCanRestore()
        {
            string dir = TestDir.New();
            try
            {
                string path = Path.Combine(dir, "index.json");
                AtomicFile.WriteAllText(path, "{\"v\":1}");
                Assert.Equal("{\"v\":1}", File.ReadAllText(path));

                AtomicFile.WriteAllText(path, "{\"v\":2}");
                Assert.Equal("{\"v\":2}", File.ReadAllText(path));
                Assert.True(File.Exists(path + ".bak"), "覆盖时应留 .bak");
                Assert.Equal("{\"v\":1}", File.ReadAllText(path + ".bak"));

                // 主文件被删（断电/损坏场景）→ 从 .bak 恢复
                File.Delete(path);
                Assert.True(AtomicFile.TryRestoreFromBackup(path));
                Assert.Equal("{\"v\":1}", File.ReadAllText(path));
            }
            finally { TestDir.Kill(dir); }
        }

        [Fact]
        public void Fingerprint_IsFilenameAndSize()
        {
            var it = new IndexItem { n = "DSC_0001.JPG", s = 12345, p = @"01\2025\2025-06\DSC_0001.JPG" };
            string fp = MarksStore.Fingerprint(it);
            Assert.Contains("dsc_0001.jpg", fp);
            Assert.Contains("12345", fp);

            // 改了大小就是另一张（同名不同内容）
            var it2 = new IndexItem { n = "DSC_0001.JPG", s = 12346 };
            Assert.NotEqual(fp, MarksStore.Fingerprint(it2));

            // 路径变了但名字+大小不变 → 指纹不变（移动/改目录后标记不丢）
            var it3 = new IndexItem { n = "DSC_0001.JPG", s = 12345, p = @"02\2026\2026-01\DSC_0001.JPG" };
            Assert.Equal(fp, MarksStore.Fingerprint(it3));
        }

        [Fact]
        public void Tags_RoundTripThroughDisk()
        {
            string lib = TestDir.New();
            try
            {
                var g = new PhotoGroup
                {
                    Root = lib,
                    ThumbDir = Library.ThumbDir(lib),
                    Primary = new IndexItem { n = "A.JPG", s = 100, p = @"01\2025\2025-06\A.JPG" }
                };
                g.Members = new System.Collections.Generic.List<IndexItem> { g.Primary };
                g.SetTags(new[] { "风景", "夜景" });

                TagStore.Save(lib, new[] { g });

                var map = TagStore.Load(lib);
                Assert.True(map.Count >= 1);

                var all = TagStore.AllTags(lib);
                Assert.Contains(all, kv => kv.Key == "风景" && kv.Value >= 1);
                Assert.Contains(all, kv => kv.Key == "夜景" && kv.Value >= 1);
            }
            finally { TestDir.Kill(lib); }
        }

        [Fact]
        public void Marks_RoundTripThroughDisk()
        {
            string lib = TestDir.New();
            try
            {
                var g = new PhotoGroup
                {
                    Root = lib,
                    ThumbDir = Library.ThumbDir(lib),
                    Primary = new IndexItem { n = "B.JPG", s = 200, p = @"01\2025\2025-06\B.JPG" }
                };
                g.Members = new System.Collections.Generic.List<IndexItem> { g.Primary };
                g.Rating = 4;
                g.Flag = "keep";

                MarksStore.Save(lib, new[] { g });

                var g2 = new PhotoGroup
                {
                    Root = lib,
                    ThumbDir = Library.ThumbDir(lib),
                    Primary = new IndexItem { n = "B.JPG", s = 200, p = @"01\2025\2025-06\B.JPG" }
                };
                g2.Members = new System.Collections.Generic.List<IndexItem> { g2.Primary };

                MarksStore.Apply(new[] { g2 }, MarksStore.Load(lib));
                Assert.Equal(4, g2.Rating);
                Assert.Equal("keep", g2.Flag);
            }
            finally { TestDir.Kill(lib); }
        }
    }
}
