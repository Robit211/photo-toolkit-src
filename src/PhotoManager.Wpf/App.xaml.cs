using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using PhotoToolkit.Core;

namespace PhotoToolkit.Manager
{
    internal static class Native
    {
        [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        public static extern IntPtr ShellExecute(IntPtr hwnd, string lpOperation, string lpFile, string lpParameters, string lpDirectory, int nShowCmd);
    }

    public partial class App : Application
    {
        public static string Root { get; private set; } = Library.DefaultRoot;

        /// <summary>读取 exe 同目录的 config.ini，取 photoRoot；没有则返回 null</summary>
        private static string ReadConfigRoot()
        {
            try
            {
                string cfg = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.ini");
                if (!File.Exists(cfg)) return null;
                foreach (var raw in File.ReadAllLines(cfg))
                {
                    string s = raw.Trim();
                    if (s.Length == 0 || s.StartsWith(";") || s.StartsWith("#")) continue;
                    int i = s.IndexOf('=');
                    if (i <= 0) continue;
                    string k = s.Substring(0, i).Trim().ToLowerInvariant();
                    string v = s.Substring(i + 1).Trim().Trim('"');
                    if (k == "photoroot" && v.Length > 0) return v;
                }
            }
            catch { }
            return null;
        }

        private static System.Threading.Mutex _singleInstance;

        /// <summary>
        /// 错误日志位置，按可用性依次尝试：
        /// %LOCALAPPDATA%\PhotoToolkit\error.log → &lt;照片库&gt;\_缓存\error.log → %TEMP%\PhotoToolkit-error.log
        /// </summary>
        public static string ErrorLogPath
        {
            get
            {
                var candidates = new List<string>();
                try
                {
                    candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "PhotoToolkit", "error.log"));
                }
                catch { }
                try
                {
                    if (!string.IsNullOrEmpty(Root)) candidates.Add(Path.Combine(Root, "_缓存", "error.log"));
                }
                catch { }
                try { candidates.Add(Path.Combine(Path.GetTempPath(), "PhotoToolkit-error.log")); } catch { }

                foreach (var c in candidates)
                {
                    try
                    {
                        string d = Path.GetDirectoryName(c);
                        if (!string.IsNullOrEmpty(d) && !Directory.Exists(d)) Directory.CreateDirectory(d);
                        using (new FileStream(c, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { }
                        return c;
                    }
                    catch { }
                }
                return null;
            }
        }

        public static void LogError(string where, Exception ex)
        {
            try
            {
                string p = ErrorLogPath;
                if (p == null) return;
                var sb2 = new StringBuilder();
                sb2.AppendLine("==== " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  [" + where + "] ====");
                sb2.AppendLine("版本: " + typeof(App).Assembly.GetName().Version);
                sb2.AppendLine("照片库: " + Root);
                sb2.AppendLine("异常: " + ex.GetType().FullName + ": " + ex.Message);
                sb2.AppendLine(ex.StackTrace ?? "");
                if (ex.InnerException != null)
                    sb2.AppendLine("内部: " + ex.InnerException.Message + "\r\n" + ex.InnerException.StackTrace);
                sb2.AppendLine();
                File.AppendAllText(p, sb2.ToString(), new UTF8Encoding(false));
            }
            catch { }
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            var args = e.Args ?? new string[0];

            // 兜底：任何未处理异常都写日志并提示，而不是让窗口直接消失
            DispatcherUnhandledException += (s2, e2) =>
            {
                LogError("UI", e2.Exception);
                MessageBox.Show(
                    "程序遇到未预期的错误，操作可能未完成。\r\n\r\n" + e2.Exception.Message +
                    "\r\n\r\n详细信息已写入：\r\n" + (ErrorLogPath ?? "(无法写入)"),
                    "照片管理器 · 出错了", MessageBoxButton.OK, MessageBoxImage.Error);
                e2.Handled = true;
            };
            AppDomain.CurrentDomain.UnhandledException += (s2, e2) =>
            {
                LogError("AppDomain", e2.ExceptionObject as Exception ?? new Exception(e2.ExceptionObject?.ToString()));
            };
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (s2, e2) =>
            {
                LogError("Task", e2.Exception);
                e2.SetObserved();
            };

            // 单实例：两个窗口同时更新索引会互相踩，直接拦掉
            bool isTestMode = args.Contains("--selftest") || args.Contains("--marktest") || args.Contains("--indexbuild")
                           || args.Contains("--importtest") || args.Contains("--manifest") || args.Contains("--verify")
                           || args.Contains("--fptest") || args.Contains("--shot") || args.Contains("--shotimport")
                           || args.Contains("--shotbackup") || args.Contains("--layoutcheck") || args.Contains("--opentest") || args.Contains("--simtest") || args.Contains("--sorttest") || args.Contains("--crashtest") || args.Contains("--healthtest") || args.Contains("--exporttest") || args.Contains("--tagtest") || args.Contains("--themetest") || args.Contains("--batchtest") || args.Contains("--movetest") || args.Contains("--dropflowtest") || args.Contains("--thumbdiag");
            if (!isTestMode)
            {
                _singleInstance = new System.Threading.Mutex(false, @"Global\PhotoToolkit.Manager.Instance");
                bool fresh;
                try { fresh = _singleInstance.WaitOne(0); }
                catch (System.Threading.AbandonedMutexException) { fresh = true; }
                if (!fresh)
                {
                    MessageBox.Show("照片管理器已经在运行了。", "照片管理器");
                    Shutdown(0);
                    return;
                }
            }

            // 优先级：命令行 --root > config.ini > 系统「图片」目录下的 照片库
            string cfgRoot = ReadConfigRoot();
            if (!string.IsNullOrEmpty(cfgRoot)) Root = cfgRoot;
            for (int i = 0; i < args.Length; i++)
                if (args[i] == "--root" && i + 1 < args.Length) Root = args[i + 1];

            // 打开文件方式自检：逐个尝试不同的调起方式
            int openIdx = Array.IndexOf(args, "--opentest");
            if (openIdx >= 0)
            {
                string target = openIdx + 1 < args.Length ? args[openIdx + 1] : null;
                var sb5 = new StringBuilder();
                sb5.AppendLine("target=" + target);
                sb5.AppendLine("exists=" + (target != null && File.Exists(target)));
                string dir = target != null ? Path.GetDirectoryName(target) : null;

                // 1) UseShellExecute + 工作目录设为文件所在目录
                try
                {
                    var psi = new ProcessStartInfo(target) { UseShellExecute = true, WorkingDirectory = dir };
                    var p1 = Process.Start(psi);
                    sb5.AppendLine("A_shell_withdir=OK pid=" + (p1 == null ? "null" : p1.Id.ToString()));
                }
                catch (Exception ex) { sb5.AppendLine("A_shell_withdir=FAIL " + ex.Message); }

                // 2) ShellExecuteW P/Invoke
                try
                {
                    IntPtr r = Native.ShellExecute(IntPtr.Zero, "open", target, null, dir, 1);
                    sb5.AppendLine("B_ShellExecuteW=ret=" + r.ToInt64());
                }
                catch (Exception ex) { sb5.AppendLine("B_ShellExecuteW=FAIL " + ex.Message); }

                // 3) cmd /c start
                try
                {
                    var psi = new ProcessStartInfo("cmd.exe", "/c start \"\" \"" + target + "\"") { UseShellExecute = false, CreateNoWindow = true };
                    var p3 = Process.Start(psi);
                    sb5.AppendLine("C_cmd_start=OK pid=" + (p3 == null ? "null" : p3.Id.ToString()));
                }
                catch (Exception ex) { sb5.AppendLine("C_cmd_start=FAIL " + ex.Message); }

                // 4) explorer.exe "file"
                try
                {
                    var p4 = Process.Start("explorer.exe", "\"" + target + "\"");
                    sb5.AppendLine("D_explorer=OK pid=" + (p4 == null ? "null" : p4.Id.ToString()));
                }
                catch (Exception ex) { sb5.AppendLine("D_explorer=FAIL " + ex.Message); }

                File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "opentest.txt"), sb5.ToString(), Encoding.UTF8);
                Shutdown(0);
                return;
            }
            // 索引构建自检：--indexbuild [--full] [--root 路径]
            if (args.Contains("--indexbuild"))
            {
                var sb6 = new StringBuilder();
                var sw6 = Stopwatch.StartNew();
                try
                {
                    bool incremental = !args.Contains("--full");
                    var res = IndexBuilder.Build(Root, incremental, 320, null, System.Threading.CancellationToken.None);
                    sw6.Stop();
                    sb6.AppendLine("INDEXBUILD_OK");
                    sb6.AppendLine("root=" + Root);
                    sb6.AppendLine("total=" + res.Total);
                    sb6.AppendLine("reused=" + res.Reused);
                    sb6.AppendLine("added=" + res.Added);
                    sb6.AppendLine("modified=" + res.Modified);
                    sb6.AppendLine("removed=" + res.Removed);
                    sb6.AppendLine("thumbsMade=" + res.ThumbsMade);
                    sb6.AppendLine("thumbsFailed=" + res.ThumbsFailed);
                    sb6.AppendLine("elapsed_ms=" + res.ElapsedMs);
                }
                catch (Exception ex)
                {
                    sb6.AppendLine("INDEXBUILD_FAIL");
                    sb6.AppendLine(ex.Message);
                }
                try { File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "indexbuild.txt"), sb6.ToString(), Encoding.UTF8); } catch { }
                Shutdown(0);
                return;
            }

            // 导入自检：--importtest <来源目录> --root <目标库>
            int impIdx = Array.IndexOf(args, "--importtest");
            if (impIdx >= 0)
            {
                var sb7 = new StringBuilder();
                try
                {
                    string src = impIdx + 1 < args.Length ? args[impIdx + 1] : null;
                    var opt = new ImportOptions
                    {
                        SourceRoot = src,
                        TargetRoot = Root,
                        UseExif = true,
                        FastDedupe = true,
                        CopyNotMove = true,
                        Threads = 2,
                        DryRun = false
                    };
                    var logLines = new System.Collections.Concurrent.ConcurrentQueue<string>();
                    var prog = new Progress<string>(s => logLines.Enqueue(s));
                    var swPlan = Stopwatch.StartNew();
                    var plan = Importer.Plan(opt, prog, System.Threading.CancellationToken.None);
                    swPlan.Stop();
                    sb7.AppendLine("IMPORTTEST_PLAN");
                    sb7.AppendLine("plan_ms=" + swPlan.ElapsedMilliseconds);
                    sb7.AppendLine("plan_total=" + plan.Count);
                    sb7.AppendLine("plan_todo=" + plan.Count(x => x.Status == "待导入"));
                    sb7.AppendLine("plan_skip=" + plan.Count(x => x.Status == "跳过"));
                    foreach (var p in plan.Take(5))
                        sb7.AppendLine(string.Format("  {0} -> {1} [{2}] 日期={3} 来源={4} 可疑={5} 警告={6}", Path.GetFileName(p.Src), p.Dst, p.Status, p.DateText, p.DateSource, p.DateSuspect, p.Warning));

                    var swExec = Stopwatch.StartNew();
                    var stats = Importer.Execute(opt, plan, prog, System.Threading.CancellationToken.None);
                    swExec.Stop();
                    sb7.AppendLine("IMPORTTEST_EXEC");
                    sb7.AppendLine("exec_ms=" + swExec.ElapsedMilliseconds);
                    sb7.AppendLine("copied=" + stats.Copied);
                    sb7.AppendLine("failed=" + stats.Failed);
                    sb7.AppendLine("skipped=" + stats.Skipped);
                    sb7.AppendLine("bytes=" + stats.BytesCopied);
                    sb7.AppendLine("elapsed_ms=" + stats.ElapsedMs);
                    sb7.AppendLine("IMPORTTEST_OK");
                }
                catch (Exception ex)
                {
                    sb7.AppendLine("IMPORTTEST_FAIL " + ex.Message);
                }
                try { File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "importtest.txt"), sb7.ToString(), Encoding.UTF8); } catch { }
                Shutdown(0);
                return;
            }

            // 备份清单 / 校验 / 指纹 自检
            int manIdx = Array.IndexOf(args, "--manifest");
            if (manIdx >= 0 && manIdx + 1 < args.Length)
            {
                var sb8 = new StringBuilder();
                try
                {
                    var r = Backup.Build(Root, args[manIdx + 1], true, null, System.Threading.CancellationToken.None);
                    sb8.AppendLine("MANIFEST_OK");
                    sb8.AppendLine("total=" + r.Total);
                    sb8.AppendLine("hashed=" + r.Hashed);
                    sb8.AppendLine("reused=" + r.Reused);
                    sb8.AppendLine("elapsed_ms=" + r.ElapsedMs);
                }
                catch (Exception ex) { sb8.AppendLine("MANIFEST_FAIL " + ex.Message); }
                File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "manifesttest.txt"), sb8.ToString(), Encoding.UTF8);
                Shutdown(0);
                return;
            }

            int verIdx = Array.IndexOf(args, "--verify");
            if (verIdx >= 0 && verIdx + 1 < args.Length)
            {
                var sb9 = new StringBuilder();
                try
                {
                    var v = Backup.Verify(Root, args[verIdx + 1], null, System.Threading.CancellationToken.None);
                    sb9.AppendLine("VERIFY_OK");
                    sb9.AppendLine("checked=" + v.Checked);
                    sb9.AppendLine("ok=" + v.Ok);
                    sb9.AppendLine("missing=" + v.Missing);
                    sb9.AppendLine("size=" + v.SizeMismatch);
                    sb9.AppendLine("hash=" + v.HashMismatch);
                    sb9.AppendLine("elapsed_ms=" + v.ElapsedMs);
                    foreach (var p in v.Problems) sb9.AppendLine("  " + p);
                }
                catch (Exception ex) { sb9.AppendLine("VERIFY_FAIL " + ex.Message); }
                File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "verifytest.txt"), sb9.ToString(), Encoding.UTF8);
                Shutdown(0);
                return;
            }

            if (args.Contains("--fptest"))
            {
                var sbA = new StringBuilder();
                try
                {
                    int files;
                    var groups = Library.LoadGroups(Root, out files);
                    sbA.AppendLine("FPTEST");
                    sbA.AppendLine("groups=" + groups.Count);
                    sbA.AppendLine("rated=" + groups.Count(x => x.Rating > 0));
                    sbA.AppendLine("flagged=" + groups.Count(x => !string.IsNullOrEmpty(x.Flag)));
                    var marks = MarksStore.Load(Root);
                    sbA.AppendLine("mark_keys=" + marks.Count);
                    sbA.AppendLine("fingerprint_keys=" + marks.Keys.Count(k => k.Contains("|")));
                    foreach (var g in groups.Where(x => x.Rating > 0).Take(3))
                        sbA.AppendLine("  rated: " + g.Label + " r=" + g.Rating + " fp=" + MarksStore.Fingerprint(g));
                }
                catch (Exception ex) { sbA.AppendLine("FPTEST_FAIL " + ex.Message); }
                File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fptest.txt"), sbA.ToString(), Encoding.UTF8);
                Shutdown(0);
                return;
            }

            // 模拟导入：对库内现有文件重新判定归档路径，与当前位置比对，找错分
            if (args.Contains("--simtest"))
            {
                var sb = new StringBuilder();
                try
                {
                    string rerr;
                    var cfg = CameraRules.LoadConfig(Root, false, out rerr);
                    if (!string.IsNullOrEmpty(rerr)) sb.AppendLine("规则提示: " + rerr);

                    var photoExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                        { ".jpg", ".jpeg", ".nef", ".tif", ".tiff", ".heic", ".dng", ".cr2", ".arw", ".png", ".bmp" };
                    var videoExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                        { ".mov", ".mp4", ".avi", ".m4v", ".mts", ".mkv", ".m2ts" };

                    int total = 0, same = 0, diffCam = 0, diffDate = 0, badDate = 0, noExifDate = 0;
                    var samples = new List<string>();
                    var camPairs = new Dictionary<string, int>();
                    var datePairs = new Dictionary<string, int>();
                    var sw = Stopwatch.StartNew();

                    var stack = new Stack<string>(); stack.Push(Root);
                    var files = new List<string>();
                    while (stack.Count > 0)
                    {
                        string dir = stack.Pop();
                        try
                        {
                            foreach (var sd in Directory.GetDirectories(dir))
                            {
                                string nm = Path.GetFileName(sd);
                                if (nm == "_缓存" || nm == "_工具" || nm == ".git") continue;
                                stack.Push(sd);
                            }
                            foreach (var f in Directory.GetFiles(dir))
                            {
                                string e2 = Path.GetExtension(f).ToLowerInvariant();
                                if (photoExt.Contains(e2) || videoExt.Contains(e2)) files.Add(f);
                            }
                        }
                        catch { }
                    }

                    foreach (var f in files)
                    {
                        total++;
                        string relDir = Path.GetRelativePath(Root, Path.GetDirectoryName(f)).Replace('/', '\\');
                        ImportPlanItem it;
                        try { it = Importer.Place(f, Root, true, cfg); } catch { continue; }
                        string predRel = Path.GetRelativePath(Root, Path.GetDirectoryName(it.Dst)).Replace('/', '\\');

                        if (it.DateSource != "EXIF") noExifDate++;

                        if (string.Equals(relDir, predRel, StringComparison.OrdinalIgnoreCase)) { same++; continue; }

                        string actCam = relDir.Contains("\\") ? relDir.Substring(0, relDir.IndexOf('\\')) : relDir;
                        string predCam = predRel.Contains("\\") ? predRel.Substring(0, predRel.IndexOf('\\')) : predRel;

                        if (!string.Equals(actCam, predCam, StringComparison.OrdinalIgnoreCase))
                        {
                            diffCam++;
                            string k = actCam + " => " + predCam;
                            camPairs[k] = camPairs.TryGetValue(k, out int ev) ? ev + 1 : 1;
                            if (samples.Count < 12)
                                samples.Add(string.Format("相机不同: {0}  实际[{1}]  按规则[{2}]", Path.GetFileName(f), relDir, predRel));
                        }
                        else
                        {
                            diffDate++;
                            string dk = actCam + ": " + (relDir.Length > 7 ? relDir.Substring(relDir.Length - 7) : relDir) + " => " + (predRel.Length > 7 ? predRel.Substring(predRel.Length - 7) : predRel);
                            datePairs[dk] = datePairs.TryGetValue(dk, out int dv) ? dv + 1 : 1;
                            if (predCam == "99-日期异常") badDate++;
                            if (samples.Count < 24)
                                samples.Add(string.Format("日期不同: {0}  实际[{1}]  按规则[{2}]  来源{3}", Path.GetFileName(f), relDir, predRel, it.DateSource));
                        }
                    }

                    sw.Stop();
                    sb.AppendLine("SIMTEST_OK");
                    sb.AppendLine("root=" + Root);
                    sb.AppendLine("total=" + total);
                    sb.AppendLine("same=" + same);
                    sb.AppendLine("diff_camera=" + diffCam);
                    sb.AppendLine("diff_date=" + diffDate);
                    sb.AppendLine("pred_bad_date=" + badDate);
                    sb.AppendLine("no_exif_date=" + noExifDate);
                    sb.AppendLine("elapsed_ms=" + sw.ElapsedMilliseconds);
                    sb.AppendLine("--- 相机错分分布 ---");
                    foreach (var kv in camPairs.OrderByDescending(x => x.Value)) sb.AppendLine(string.Format("  {0}  x{1}", kv.Key, kv.Value));
                    sb.AppendLine("--- 日期错分分布 ---");
                    foreach (var kv in datePairs.OrderByDescending(x => x.Value).Take(10)) sb.AppendLine(string.Format("  {0}  x{1}", kv.Key, kv.Value));
                    sb.AppendLine("--- 样例 ---");
                    foreach (var s in samples) sb.AppendLine(s);
                }
                catch (Exception ex) { sb.AppendLine("SIMTEST_FAIL " + ex.Message); }
                File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "simtest.txt"), sb.ToString(), Encoding.UTF8);
                Shutdown(0);
                return;
            }

            if (args.Contains("--sorttest"))
            {
                var sbS = new StringBuilder();
                try
                {
                    int files;
                    var groups = Library.LoadGroups(Root, out files);
                    sbS.AppendLine("SORTTEST groups=" + groups.Count);
                    sbS.AppendLine("前 8 个（应为最新）:");
                    foreach (var g in groups.Take(8))
                        sbS.AppendLine(string.Format("  {0,-14} {1}", g.Label, g.Primary.d));
                    sbS.AppendLine("后 3 个（应为最旧）:");
                    foreach (var g in groups.Skip(Math.Max(0, groups.Count - 3)))
                        sbS.AppendLine(string.Format("  {0,-14} {1}", g.Label, g.Primary.d));
                    bool desc = true;
                    for (int i = 1; i < groups.Count; i++)
                        if (string.CompareOrdinal(groups[i - 1].Primary.d, groups[i].Primary.d) < 0) { desc = false; break; }
                    sbS.AppendLine("严格按时间倒序: " + desc);
                }
                catch (Exception ex) { sbS.AppendLine("SORTTEST_FAIL " + ex.Message); }
                File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sorttest.txt"), sbS.ToString(), Encoding.UTF8);
                Shutdown(0);
                return;
            }

            // 故意抛异常，验证错误日志确实能落盘（自动化验证用）
            if (args.Contains("--crashtest"))
            {
                var th = new System.Threading.Thread(() => { throw new InvalidOperationException("crashtest 故意抛出的异常"); });
                th.IsBackground = true;
                th.Start();
                System.Threading.Thread.Sleep(1500);
                Shutdown(0);
                return;
            }

            if (args.Contains("--healthtest"))
            {
                var sbH = new StringBuilder();
                try
                {
                    var r = HealthScanner.Scan(Root, args.Contains("--deep"), null, System.Threading.CancellationToken.None);
                    sbH.AppendLine("HEALTHTEST_OK");
                    sbH.AppendLine("indexed=" + r.Indexed);
                    sbH.AppendLine("missing=" + r.Missing);
                    sbH.AppendLine("no_thumb=" + r.NoThumb);
                    sbH.AppendLine("video_no_thumb=" + r.VideoNoThumb);
                    sbH.AppendLine("orphans=" + r.Orphans);
                    sbH.AppendLine("no_model=" + r.NoCameraModel);
                    sbH.AppendLine("date_mismatch=" + r.DateMismatch);
                    sbH.AppendLine("dup_groups=" + r.DupGroups);
                    sbH.AppendLine("dup_mb=" + (r.DupBytes / 1024 / 1024));
                    sbH.AppendLine("items=" + r.Items.Count);
                    sbH.AppendLine("elapsed_ms=" + r.ElapsedMs);
                }
                catch (Exception ex) { sbH.AppendLine("HEALTHTEST_FAIL " + ex.Message); }
                File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "healthtest.txt"), sbH.ToString(), Encoding.UTF8);
                Shutdown(0);
                return;
            }

            int expIdx = Array.IndexOf(args, "--exporttest");
            if (expIdx >= 0 && expIdx + 1 < args.Length)
            {
                var sbE = new StringBuilder();
                try
                {
                    int files;
                    var groups = Library.LoadGroups(Root, out files);
                    var sample = groups.Take(12).ToList();
                    var opt = new ExportOptions
                    {
                        TargetDir = args[expIdx + 1],
                        IncludeRaw = false,
                        MakeHtml = true,
                        Title = "导出测试"
                    };
                    var r = Exporter.Export(Root, sample, opt, null, System.Threading.CancellationToken.None);
                    sbE.AppendLine("EXPORTTEST_OK");
                    sbE.AppendLine("photos=" + r.Photos);
                    sbE.AppendLine("files=" + r.Files);
                    sbE.AppendLine("failed=" + r.Failed);
                    sbE.AppendLine("html=" + r.HtmlPath);
                    sbE.AppendLine("elapsed_ms=" + r.ElapsedMs);
                }
                catch (Exception ex) { sbE.AppendLine("EXPORTTEST_FAIL " + ex.Message); }
                File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "exporttest.txt"), sbE.ToString(), Encoding.UTF8);
                Shutdown(0);
                return;
            }

            if (args.Contains("--tagtest"))
            {
                var sbT = new StringBuilder();
                try
                {
                    int files;
                    var groups = Library.LoadGroups(Root, out files);
                    sbT.AppendLine("TAGTEST groups=" + groups.Count);
                    if (groups.Count >= 3)
                    {
                        groups[0].AddTag("测试");
                        groups[0].AddTag("重要");
                        groups[1].AddTag("测试");
                        TagStore.Save(Root, groups);
                    }
                    var again = Library.LoadGroups(Root, out files);
                    sbT.AppendLine("tagged_groups=" + again.Count(g => g.HasTags));
                    foreach (var g in again.Where(x => x.HasTags).Take(3))
                        sbT.AppendLine("  " + g.Label + " => " + g.TagsText);
                    var all = TagStore.AllTags(Root);
                    sbT.AppendLine("all_tags=" + string.Join(", ", all.Select(k => k.Key + "(" + k.Value + ")")));
                }
                catch (Exception ex) { sbT.AppendLine("TAGTEST_FAIL " + ex.Message); }
                File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tagtest.txt"), sbT.ToString(), Encoding.UTF8);
                Shutdown(0);
                return;
            }

            if (args.Contains("--marktest"))
            {
                var sb4 = new StringBuilder();
                sb4.AppendLine("MARKTEST_START");
                try
                {
                    int files;
                    var groups = Library.LoadGroups(Root, out files);
                    sb4.AppendLine("loaded=" + groups.Count);
                    for (int i = 0; i < 3 && i < groups.Count; i++)
                    {
                        groups[i].Rating = i + 1;
                        groups[i].Flag = i == 0 ? "keep" : (i == 1 ? "reject" : "");
                    }
                    MarksStore.Save(Root, groups);
                    var again = Library.LoadGroups(Root, out files);
                    int matched = 0;
                    for (int i = 0; i < 3 && i < again.Count; i++)
                        if (again[i].Rating == i + 1) matched++;
                    sb4.AppendLine("matched=" + matched);
                    sb4.AppendLine("MARKTEST_OK");
                }
                catch (Exception ex) { sb4.AppendLine("MARKTEST_FAIL " + ex.Message); }
                try { File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "marktest.txt"), sb4.ToString(), Encoding.UTF8); } catch { }
                Shutdown(0);
                return;
            }

            if (args.Contains("--themetest"))
            {
                var sb = new StringBuilder();
                sb.AppendLine("theme=" + ThemeManager.Current);
                foreach (var key in new[] { "PageBrush", "PanelBrush", "LineBrush", "AccentBrush", "TileBgBrush", "StarBrush", "PreviewBgBrush" })
                {
                    object v = null;
                    try { v = Current.TryFindResource(key); } catch { }
                    string desc = v == null ? "(未找到)" : v.GetType().Name;
                    if (v is System.Windows.Media.SolidColorBrush scb) desc += " #" + scb.Color.ToString();
                    if (v is System.Windows.Media.LinearGradientBrush lgb) desc += " [" + lgb.GradientStops.Count + " stops] " + lgb.GradientStops[0].Color + " -> " + lgb.GradientStops[lgb.GradientStops.Count - 1].Color;
                    sb.AppendLine(key + " = " + desc);
                }
                File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "themetest.txt"), sb.ToString(), Encoding.UTF8);
                Shutdown(0);
                return;
            }

            if (args.Contains("--selftest"))
            {
                var sb = new StringBuilder();
                var sw = Stopwatch.StartNew();
                try
                {
                    int files;
                    var groups = Library.LoadGroups(Root, out files);
                    sw.Stop();
                    sb.AppendLine("SELFTEST_OK");
                    sb.AppendLine("root=" + Root);
                    sb.AppendLine("groups=" + groups.Count);
                    sb.AppendLine("files=" + files);
                    sb.AppendLine("grouped=" + groups.Count(g => g.IsGroup));
                    sb.AppendLine("portrait=" + groups.Count(g => g.Angle != 0));
                    sb.AppendLine("load_ms=" + sw.ElapsedMilliseconds);
                    sb.AppendLine("rows7=" + Library.BuildRows(groups, 7).Count);
                }
                catch (Exception ex)
                {
                    sb.AppendLine("SELFTEST_FAIL");
                    sb.AppendLine(ex.Message);
                }
                try
                {
                    File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "selftest.txt"), sb.ToString(), Encoding.UTF8);
                }
                catch { }
                Shutdown(0);
                return;
            }

            // 备份窗口截图模式
            int sbIdx = Array.IndexOf(args, "--shotbackup");
            if (sbIdx >= 0 && sbIdx + 1 < args.Length)
            {
                string path = args[sbIdx + 1];
                var bw = new BackupWindow(Root);
                bw.Show();
                var t4 = new System.Windows.Threading.DispatcherTimer();
                t4.Interval = TimeSpan.FromSeconds(2);
                t4.Tick += (s5, e5) =>
                {
                    t4.Stop();
                    try
                    {
                        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(
                            (int)Math.Ceiling(bw.ActualWidth), (int)Math.Ceiling(bw.ActualHeight), 96, 96,
                            System.Windows.Media.PixelFormats.Pbgra32);
                        rtb.Render(bw);
                        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                        using (var fs = File.Create(path)) enc.Save(fs);
                    }
                    catch (Exception ex) { try { File.WriteAllText(path + ".err", ex.ToString()); } catch { } }
                    Shutdown(0);
                };
                t4.Start();
                return;
            }

            // 导入窗口截图模式
            int si = Array.IndexOf(args, "--shotimport");
            if (si >= 0 && si + 1 < args.Length)
            {
                string path = args[si + 1];
                var iw = new ImportWindow(Root);
                iw.Show();
                var t3 = new System.Windows.Threading.DispatcherTimer();
                t3.Interval = TimeSpan.FromSeconds(2);
                t3.Tick += (s4, e4) =>
                {
                    t3.Stop();
                    try
                    {
                        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(
                            (int)Math.Ceiling(iw.ActualWidth), (int)Math.Ceiling(iw.ActualHeight), 96, 96,
                            System.Windows.Media.PixelFormats.Pbgra32);
                        rtb.Render(iw);
                        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                        using (var fs = File.Create(path)) enc.Save(fs);
                    }
                    catch (Exception ex) { try { File.WriteAllText(path + ".err", ex.ToString()); } catch { } }
                    Shutdown(0);
                };
                t3.Start();
                return;
            }

            // 先按上次选择套主题，再开窗口
            string forcedTheme = null;
            try
            {
                string theme = PhotoToolkit.Core.UiSettings.Load().Theme;
                int thIdx = Array.IndexOf(args, "--theme");
                if (thIdx >= 0 && thIdx + 1 < args.Length) { theme = args[thIdx + 1]; forcedTheme = theme; }
                ThemeManager.Apply(theme);
            }
            catch { }

            var win = new MainWindow(Root, !args.Contains("--noautocheck"), forcedTheme);
            if (args.Contains("--thumbdiag"))
            {
                int di = Array.IndexOf(args, "--thumbdiag");
                string file = di >= 0 && di + 1 < args.Length ? args[di + 1] : "";
                win.DiagThumb(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "thumbdiag.txt"), file);
                Shutdown(0);
                return;
            }
            if (args.Contains("--dropflowtest"))
            {
                var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "dropflow.txt");
                win.Show();
                int dsi = Array.IndexOf(args, "--dropshot");
                string dshot = dsi >= 0 && dsi + 1 < args.Length ? args[dsi + 1] : null;
                win.TestDropFlow(path);
                if (dshot == null) { Shutdown(0); return; }

                // 等布局与懒加载完成后再渲染
                var dt = new System.Windows.Threading.DispatcherTimer();
                dt.Interval = TimeSpan.FromSeconds(4);
                dt.Tick += (s4, e4) =>
                {
                    dt.Stop();
                    try
                    {
                        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(
                            (int)Math.Ceiling(win.ActualWidth), (int)Math.Ceiling(win.ActualHeight), 96, 96,
                            System.Windows.Media.PixelFormats.Pbgra32);
                        rtb.Render(win);
                        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                        using (var fs = File.Create(dshot)) enc.Save(fs);
                    }
                    catch (Exception ex) { try { File.WriteAllText(dshot + ".err", ex.ToString()); } catch { } }
                    Shutdown(0);
                };
                dt.Start();
                return;
            }
            if (args.Contains("--movetest"))
            {
                var baseDir = Path.Combine(Path.GetTempPath(), "pm-movetest-" + Guid.NewGuid().ToString("N").Substring(0, 6));
                var sb = new StringBuilder();
                try
                {
                    string root = Path.Combine(baseDir, "lib");
                    string src = Path.Combine(root, "01-D7200", "2025", "2025-06");
                    string dst = Path.Combine(root, "01-D7200", "2025", "2025-07");
                    Directory.CreateDirectory(src);
                    Directory.CreateDirectory(dst);

                    string a = Path.Combine(src, "A.JPG");
                    string aRaw = Path.Combine(src, "A.NEF");
                    string b = Path.Combine(src, "B.JPG");
                    File.WriteAllText(a, "a"); File.WriteAllText(aRaw, "raw"); File.WriteAllText(b, "b");
                    // 目标已有同名文件，验收改名
                    File.WriteAllText(Path.Combine(dst, "A.JPG"), "existing");

                    var moved = PhotoToolkit.Core.FileMover.MoveTo(root, dst, new[] { a, aRaw, b, b });
                    foreach (var r in moved)
                        sb.AppendLine((r.Ok ? "OK   " : r.Skipped ? "SKIP " : "FAIL ") +
                                      Path.GetFileName(r.From) + " -> " + (r.To == null ? r.Error : Path.GetFileName(r.To)));

                    sb.AppendLine("目标目录文件: " + string.Join(",", Directory.GetFiles(dst).Select(Path.GetFileName).OrderBy(x => x)));
                    sb.AppendLine("源目录剩余: " + (Directory.GetFiles(src).Length));
                    string log = PhotoToolkit.Core.FileMover.LogPath(root);
                    sb.AppendLine("日志行数: " + (File.Exists(log) ? File.ReadAllLines(log).Length : 0));

                    // 撤销
                    var pairs = moved.Where(r => r.Ok).Select(r => new KeyValuePair<string, string>(r.From, r.To)).ToList();
                    var undone = PhotoToolkit.Core.FileMover.Undo(pairs);
                    sb.AppendLine("撤销成功: " + undone.Count(r => r.Ok) + "/" + pairs.Count);
                    sb.AppendLine("撤销后目标目录: " + Directory.GetFiles(dst).Length + " 个文件");
                }
                catch (Exception ex) { sb.AppendLine("ERR " + ex); }
                finally { try { Directory.Delete(baseDir, true); } catch { } }

                File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "movetest.txt"), sb.ToString(), Encoding.UTF8);
                Shutdown(0);
                return;
            }
            if (args.Contains("--batchtest"))
            {
                var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "batchmenu.txt");
                win.DumpBatchMenu(path);
                Shutdown(0);
                return;
            }
            if (args.Contains("--nosidebar")) { try { win.SidebarCollapsedForTest = true; } catch { } }
            if (args.Contains("--collapsed")) { try { win.PreviewCollapsedForTest = true; } catch { } }
            int wIdx = Array.IndexOf(args, "--width");
            if (wIdx >= 0 && wIdx + 1 < args.Length)
            {
                int ww;
                if (int.TryParse(args[wIdx + 1], out ww) && ww > 700) win.Width = ww;
            }
            win.Show();

            // 截图模式：自己渲染窗口成 PNG 后退出，避免外部抓屏的兼容问题
            string shotPath = null;
            int shotIdx = Array.IndexOf(args, "--shot");
            if (shotIdx >= 0 && shotIdx + 1 < args.Length) shotPath = args[shotIdx + 1];
            if (shotPath != null)
            {
                var t2 = new System.Windows.Threading.DispatcherTimer();
                t2.Interval = TimeSpan.FromSeconds(3);
                t2.Tick += (s3, e3) =>
                {
                    t2.Stop();
                    try
                    {
                        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(
                            (int)Math.Ceiling(win.ActualWidth), (int)Math.Ceiling(win.ActualHeight), 96, 96,
                            System.Windows.Media.PixelFormats.Pbgra32);
                        rtb.Render(win);
                        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                        using (var fs = File.Create(shotPath)) enc.Save(fs);
                    }
                    catch (Exception ex) { try { File.WriteAllText(shotPath + ".err", ex.ToString()); } catch { } }
                    Shutdown(0);
                };
                t2.Start();
            }

            // 布局自检：开窗 → 等渲染完成 → 写日志 → 自己退出
            if (args.Contains("--layoutcheck"))
            {
                var timer = new System.Windows.Threading.DispatcherTimer();
                timer.Interval = TimeSpan.FromSeconds(8);
                timer.Tick += (s2, e2) =>
                {
                    timer.Stop();
                    try
                    {
                        var sb2 = new StringBuilder();
                        sb2.AppendLine("win=" + win.ActualWidth + "x" + win.ActualHeight);
                        sb2.AppendLine("grid=" + win.GridWidth + "x" + win.GridHeight);
                        sb2.AppendLine("preview=" + win.PreviewWidth + "x" + win.PreviewHeight);
                        sb2.AppendLine("cols=" + win.ColumnsNow);
                        sb2.AppendLine("rows=" + win.Rows.Count);
                        sb2.AppendLine("groups=" + win.GroupCount);
                        sb2.AppendLine("status=" + win.StatusText);
                        sb2.AppendLine("theme=" + ThemeManager.Current);
                        var pb = Current.TryFindResource("PageBrush");
                        sb2.AppendLine("MergedDictionaries:");
                        if (Current != null)
                        {
                            foreach (var md in Current.Resources.MergedDictionaries)
                                sb2.AppendLine("  - " + (md.Source == null ? "(null)" : md.Source.OriginalString) + "  含PageBrush=" + md.Contains("PageBrush"));
                        }
                        sb2.AppendLine("PageBrush类型=" + (pb == null ? "null" : pb.GetType().Name));
                        if (pb is System.Windows.Media.LinearGradientBrush pg)
                            sb2.AppendLine("  渐变: " + pg.GradientStops[0].Color + " -> " + pg.GradientStops[pg.GradientStops.Count - 1].Color);
                        if (pb is System.Windows.Media.SolidColorBrush ps)
                            sb2.AppendLine("  纯色: " + ps.Color);
                        var wb = win.Background as System.Windows.Media.SolidColorBrush;
                        sb2.AppendLine("窗口背景=" + (win.Background == null ? "null" : win.Background.GetType().Name + (wb != null ? " " + wb.Color.ToString() : "")));
                        File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "layout.txt"), sb2.ToString());
                    }
                    catch (Exception ex)
                    {
                        try { File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "layout.txt"), "ERR " + ex.Message); } catch { }
                    }
                    Shutdown(0);
                };
                timer.Start();
            }
        }
    }
}
