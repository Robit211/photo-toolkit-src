using System;
using System.IO;
using PhotoToolkit.Core;

namespace PhotoToolkit.Core.Tests
{
    /// <summary>测试用的临时目录（可用 PM_TEST_DIR 指到可写盘，CI 上默认系统临时目录）</summary>
    internal static class TestDir
    {
        public static string New()
        {
            string root = Environment.GetEnvironmentVariable("PM_TEST_DIR");
            if (string.IsNullOrWhiteSpace(root)) root = Path.GetTempPath();
            string dir = Path.Combine(root, "pmtest-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(dir);
            return dir;
        }

        public static void Kill(string dir)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }

        /// <summary>写一张最小的“完整 JPEG”（仅用于 IsValid/IsCompleteJpeg 判定）</summary>
        public static void WriteFakeJpeg(string path, int extraBytes = 600)
        {
            var bytes = new byte[2 + extraBytes + 2];
            bytes[0] = 0xFF; bytes[1] = 0xD8;
            for (int i = 2; i < bytes.Length - 2; i++) bytes[i] = 0x11;
            bytes[bytes.Length - 2] = 0xFF;
            bytes[bytes.Length - 1] = 0xD9;
            File.WriteAllBytes(path, bytes);
        }
    }
}
