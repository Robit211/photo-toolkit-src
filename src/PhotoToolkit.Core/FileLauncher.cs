using System;
using System.Diagnostics;
using System.IO;

namespace PhotoToolkit.Core
{
    /// <summary>
    /// 用系统默认程序打开文件。
    /// 注意：.NET Core/.NET 5+ 的 Process.Start(路径) 默认 UseShellExecute=false，
    /// 会把图片当成可执行文件而失败，必须显式走 shell。
    /// 这里按 ShellExecute → cmd start → explorer 三级回退。
    /// </summary>
    public static class FileLauncher
    {
        /// <summary>在资源管理器中定位文件（选中该文件）</summary>
        public static bool RevealInExplorer(string path, out string error)
        {
            error = null;
            try
            {
                if (string.IsNullOrWhiteSpace(path)) { error = "路径为空"; return false; }
                if (!File.Exists(path)) { error = "文件不存在：" + path; return false; }
                var psi = new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"")
                {
                    UseShellExecute = true
                };
                Process.Start(psi);
                return true;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        public static bool Open(string path, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(path)) { error = "路径为空"; return false; }
            if (!File.Exists(path)) { error = "文件不存在：" + path; return false; }

            // 1) 正常方式：交给 shell（默认看图程序）
            try
            {
                var psi = new ProcessStartInfo(path)
                {
                    UseShellExecute = true,
                    WorkingDirectory = Path.GetDirectoryName(path) ?? Environment.CurrentDirectory
                };
                Process.Start(psi);
                return true;
            }
            catch (Exception ex1)
            {
                error = ex1.Message;

                // 2) cmd 的 start 命令
                try
                {
                    var psi2 = new ProcessStartInfo("cmd.exe", "/c start \"\" \"" + path + "\"")
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    Process.Start(psi2);
                    error = null;
                    return true;
                }
                catch (Exception ex2)
                {
                    error += " / " + ex2.Message;

                    // 3) explorer 代打开
                    try
                    {
                        Process.Start("explorer.exe", "\"" + path + "\"");
                        error = null;
                        return true;
                    }
                    catch (Exception ex3)
                    {
                        error += " / " + ex3.Message;
                        return false;
                    }
                }
            }
        }
    }
}
