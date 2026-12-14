using System;
using System.IO;
using System.Text;

namespace PhotoToolkit.Core
{
    /// <summary>
    /// 原子写文件：先写 .tmp，再用 File.Replace 一次性替换，并保留 .bak。
    /// 这样即使中途断电/被杀进程/被占用，也不会出现"旧文件已删、新文件没写上"的空窗。
    /// </summary>
    public static class AtomicFile
    {
        public static void WriteAllText(string path, string content, bool keepBackup = true)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

            string tmp = path + ".tmp";
            string bak = path + ".bak";
            File.WriteAllText(tmp, content, new UTF8Encoding(false));

            if (File.Exists(path))
            {
                try
                {
                    if (keepBackup) File.Replace(tmp, path, bak, true);
                    else File.Replace(tmp, path, null, true);
                    return;
                }
                catch
                {
                    // File.Replace 在某些文件系统（如部分移动盘）上不可用，退化为覆盖移动
                    try { File.Copy(tmp, path, true); File.Delete(tmp); return; } catch { }
                }
            }

            File.Move(tmp, path);
        }

        /// <summary>目标缺失但存在 .bak 时自动恢复（应对异常中断）</summary>
        public static bool TryRestoreFromBackup(string path)
        {
            try
            {
                if (File.Exists(path)) return false;
                string bak = path + ".bak";
                if (!File.Exists(bak)) return false;
                File.Copy(bak, path, false);
                return true;
            }
            catch { return false; }
        }

        public static void CleanupTemp(string path)
        {
            try { if (File.Exists(path + ".tmp")) File.Delete(path + ".tmp"); } catch { }
        }
    }
}
