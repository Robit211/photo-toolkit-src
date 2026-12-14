using System.IO;
using PhotoToolkit.Core;
using Xunit;

namespace PhotoToolkit.Core.Tests
{
    public class ThumbToolsTests
    {
        [Fact]
        public void ThumbName_IsStableMd5OfLowercasePath()
        {
            string a = ThumbMaker.ThumbName(@"01-D7200\2025\2025-06\DSC_0001.JPG");
            string b = ThumbMaker.ThumbName(@"01-d7200\2025\2025-06\dsc_0001.jpg");

            Assert.Equal(a, b);                     // 大小写不敏感
            Assert.EndsWith(".jpg", a);
            Assert.Equal(36, a.Length);             // 32 位 md5 + ".jpg"
            // 与旧版 PowerShell 实现保持一致：同一条路径必须得到同一个名字
            Assert.Equal(ThumbMaker.ThumbName(@"a\b\c.jpg"), ThumbMaker.ThumbName(@"A\B\C.JPG"));
        }

        [Fact]
        public void IsCompleteJpeg_DetectsTruncatedStream()
        {
            var good = new byte[] { 0xFF, 0xD8, 0x11, 0x22, 0xFF, 0xD9 };
            var noEoi = new byte[] { 0xFF, 0xD8, 0x11, 0x22, 0x33, 0x44 };
            var noSoi = new byte[] { 0x00, 0x01, 0x11, 0x22, 0xFF, 0xD9 };

            // 长度门槛：不足 128 字节一律视为不可用（避免写入垃圾）
            Assert.False(ThumbMaker.IsCompleteJpeg(good));
            Assert.False(ThumbMaker.IsCompleteJpeg(noEoi));
            Assert.False(ThumbMaker.IsCompleteJpeg(noSoi));

            var big = new byte[600];
            big[0] = 0xFF; big[1] = 0xD8;
            big[598] = 0xFF; big[599] = 0xD9;
            Assert.True(ThumbMaker.IsCompleteJpeg(big));

            big[599] = 0x00;
            Assert.False(ThumbMaker.IsCompleteJpeg(big));
        }

        [Fact]
        public void IsValid_RejectsMissingSmallAndCorruptFiles()
        {
            string dir = TestDir.New();
            try
            {
                string good = Path.Combine(dir, "good.jpg");
                TestDir.WriteFakeJpeg(good);
                Assert.True(ThumbMaker.IsValid(good));

                Assert.False(ThumbMaker.IsValid(Path.Combine(dir, "nope.jpg")));

                string small = Path.Combine(dir, "small.jpg");
                File.WriteAllBytes(small, new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 });
                Assert.False(ThumbMaker.IsValid(small));

                // 复现真实 bug：前面多 12 字节垃圾、尾部丢 EOI
                string broken = Path.Combine(dir, "broken.jpg");
                var b = new byte[800];
                for (int i = 0; i < b.Length; i++) b[i] = 0x22;
                b[12] = 0xFF; b[13] = 0xD8;
                File.WriteAllBytes(broken, b);
                Assert.False(ThumbMaker.IsValid(broken));
            }
            finally { TestDir.Kill(dir); }
        }

        [Fact]
        public void AtomicWrite_ReplacesExistingFile()
        {
            string dir = TestDir.New();
            try
            {
                string path = Path.Combine(dir, "a.bin");
                ThumbMaker.AtomicWrite(path, new byte[] { 1, 2, 3 });
                Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(path));

                ThumbMaker.AtomicWrite(path, new byte[] { 9 });
                Assert.Equal(new byte[] { 9 }, File.ReadAllBytes(path));
                Assert.False(File.Exists(path + ".tmp"));   // 临时文件必须清理掉
            }
            finally { TestDir.Kill(dir); }
        }
    }
}
