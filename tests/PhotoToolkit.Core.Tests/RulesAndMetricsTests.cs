using System.IO;
using PhotoToolkit.Core;
using Xunit;

namespace PhotoToolkit.Core.Tests
{
    public class RulesAndMetricsTests
    {
        [Fact]
        public void FolderFromModel_StripsBrandAndSuffix()
        {
            Assert.Equal("D7200", CameraRules.FolderFromModel("NIKON D7200"));
            Assert.Equal("Z-6-2", CameraRules.FolderFromModel("NIKON Z 6_2"));
            Assert.Equal("", CameraRules.FolderFromModel("   "));
            Assert.Equal("iPhone-15", CameraRules.FolderFromModel("Apple iPhone 15").Replace("Apple-", ""));

            // 非法文件名字符必须被替换掉
            string weird = CameraRules.FolderFromModel("Canon EOS:5D/II");
            Assert.DoesNotContain(":", weird);
            Assert.DoesNotContain("/", weird);
        }

        [Fact]
        public void LoadConfig_AutoCreatesFileAndFallsBack()
        {
            string lib = TestDir.New();
            try
            {
                string error;
                var cfg = CameraRules.LoadConfig(lib, true, out error);

                Assert.NotNull(cfg);
                Assert.True(File.Exists(CameraRules.FilePath(lib)), "首次加载应自动生成 cameras.json");
                Assert.NotNull(cfg.Rules);
                Assert.True(cfg.Rules.Count > 0, "应带内置规则");
            }
            finally { TestDir.Kill(lib); }
        }

        [Fact]
        public void IsSkipped_MatchesConfiguredFolders()
        {
            var cfg = new CameraConfig { SkipFolders = new System.Collections.Generic.List<string> { "07-临时", "08-测试" } };
            Assert.True(cfg.IsSkipped("07-临时"));
            Assert.False(cfg.IsSkipped("01-D7200"));
        }

        [Fact]
        public void TileMetrics_PresetsAndImageHeight()
        {
            var m = TileMetrics.Instance;
            try
            {
                m.ApplyPreset(0);
                Assert.Equal(130, m.TileWidth);
                Assert.Equal(186, m.TileHeight);
                Assert.Equal(186 - 78, m.ImageHeight);
                Assert.Equal(130 + 8, m.Pitch);

                m.ApplyPreset(2);
                Assert.Equal(210, m.TileWidth);
                Assert.Equal(270, m.TileHeight);

                // 非法档位回落到"中"
                m.ApplyPreset(99);
                Assert.Equal(166, m.TileWidth);
                Assert.Equal(224, m.TileHeight);
            }
            finally { m.ApplyPreset(1); }
        }

        [Fact]
        public void IsSourceInsideTarget_DetectsNesting()
        {
            Assert.True(Importer.IsSourceInsideTarget(@"C:\lib\sub", @"C:\lib"));
            Assert.False(Importer.IsSourceInsideTarget(@"C:\other", @"C:\lib"));
        }
    }
}
