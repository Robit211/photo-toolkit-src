using System.Collections.Generic;
using System.IO;
using System.Linq;
using PhotoToolkit.Core;
using Xunit;

namespace PhotoToolkit.Core.Tests
{
    public class FileMoverTests
    {
        private static string Rel(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');

        [Fact]
        public void TargetFolder_BuildsCameraYearMonthPath()
        {
            string root = @"C:\lib";
            Assert.Equal(@"C:\lib\01-D7200\2025\2025-06",
                FileMover.TargetFolder(root, "01-D7200", "2025", "06"));
            Assert.Equal(@"C:\lib\01-D7200\2025",
                FileMover.TargetFolder(root, "01-D7200", "2025", null));
            Assert.Equal(@"C:\lib", FileMover.TargetFolder(root, null, null, null));
        }

        [Fact]
        public void MoveTo_MovesFilesAndWritesLog()
        {
            string lib = TestDir.New();
            try
            {
                string src = Path.Combine(lib, "01-D7200", "2025", "2025-06");
                string dst = Path.Combine(lib, "01-D7200", "2025", "2025-07");
                Directory.CreateDirectory(src);

                string a = Path.Combine(src, "A.JPG");
                string b = Path.Combine(src, "B.JPG");
                File.WriteAllText(a, "aaa");
                File.WriteAllText(b, "bbb");

                var res = FileMover.MoveTo(lib, dst, new[] { a, b });

                Assert.Equal(2, res.Count(r => r.Ok));
                Assert.True(File.Exists(Path.Combine(dst, "A.JPG")));
                Assert.True(File.Exists(Path.Combine(dst, "B.JPG")));
                Assert.False(File.Exists(a));
                Assert.True(File.Exists(FileMover.LogPath(lib)));
                // 日志：表头 + 两条记录
                Assert.Equal(3, File.ReadAllLines(FileMover.LogPath(lib)).Length);
            }
            finally { TestDir.Kill(lib); }
        }

        [Fact]
        public void MoveTo_RenamesOnConflictAndSkipsSameDirectory()
        {
            string lib = TestDir.New();
            try
            {
                string src = Path.Combine(lib, "src");
                string dst = Path.Combine(lib, "dst");
                Directory.CreateDirectory(src);
                Directory.CreateDirectory(dst);

                string a = Path.Combine(src, "A.JPG");
                File.WriteAllText(a, "new");
                File.WriteAllText(Path.Combine(dst, "A.JPG"), "old");   // 目标已有同名

                var moved = FileMover.MoveTo(lib, dst, new[] { a });
                Assert.True(moved[0].Ok);
                Assert.EndsWith("A (2).JPG", moved[0].To);
                Assert.Equal("old", File.ReadAllText(Path.Combine(dst, "A.JPG")));   // 原文件不被覆盖

                // 再搬一次同一个文件：已在目标目录 → 跳过而不是报错
                var again = FileMover.MoveTo(lib, dst, new[] { moved[0].To });
                Assert.True(again[0].Skipped);
                Assert.False(again[0].Ok);
            }
            finally { TestDir.Kill(lib); }
        }

        [Fact]
        public void MoveTo_ReportsMissingSource()
        {
            string lib = TestDir.New();
            try
            {
                string dst = Path.Combine(lib, "dst");
                Directory.CreateDirectory(dst);
                var res = FileMover.MoveTo(lib, dst, new[] { Path.Combine(lib, "nope.jpg") });
                Assert.Single(res);
                Assert.False(res[0].Ok);
                Assert.False(string.IsNullOrEmpty(res[0].Error));
            }
            finally { TestDir.Kill(lib); }
        }

        [Fact]
        public void Undo_MovesFilesBack()
        {
            string lib = TestDir.New();
            try
            {
                string src = Path.Combine(lib, "a");
                string dst = Path.Combine(lib, "b");
                Directory.CreateDirectory(src);
                string f = Path.Combine(src, "X.JPG");
                File.WriteAllText(f, "content");

                var moved = FileMover.MoveTo(lib, dst, new[] { f });
                var pairs = moved.Where(r => r.Ok)
                                 .Select(r => new KeyValuePair<string, string>(r.From, r.To)).ToList();

                var undone = FileMover.Undo(pairs);

                Assert.Single(undone.Where(r => r.Ok));
                Assert.True(File.Exists(f));
                Assert.False(File.Exists(Path.Combine(dst, "X.JPG")));
                Assert.Equal("content", File.ReadAllText(f));
            }
            finally { TestDir.Kill(lib); }
        }

        [Fact]
        public void Undo_RefusesWhenTargetPathOccupied()
        {
            string lib = TestDir.New();
            try
            {
                string src = Path.Combine(lib, "a");
                string dst = Path.Combine(lib, "b");
                Directory.CreateDirectory(src);
                Directory.CreateDirectory(dst);

                string f = Path.Combine(src, "Y.JPG");
                File.WriteAllText(f, "v1");
                var moved = FileMover.MoveTo(lib, dst, new[] { f });

                File.WriteAllText(f, "占位");   // 原位置被人占了
                var undone = FileMover.Undo(new[]
                {
                    new KeyValuePair<string, string>(moved[0].From, moved[0].To)
                });

                Assert.False(undone[0].Ok);
                Assert.Equal("占位", File.ReadAllText(f));       // 不覆盖
            }
            finally { TestDir.Kill(lib); }
        }
    }
}
