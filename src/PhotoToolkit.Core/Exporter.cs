using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace PhotoToolkit.Core
{
    public class ExportOptions
    {
        public string TargetDir { get; set; }
        public bool IncludeRaw { get; set; }      // 连 NEF 一起导出
        public bool MakeHtml { get; set; } = true;
        public string Title { get; set; } = "照片导出";
    }

    public class ExportResult
    {
        public int Photos, Files, Skipped, Failed;
        public long Bytes;
        public long ElapsedMs;
        public string HtmlPath;
    }

    /// <summary>把选中的照片导出到一个文件夹，可选生成 HTML 联系表（含缩略图）</summary>
    public static class Exporter
    {
        public static ExportResult Export(string root, List<PhotoGroup> groups, ExportOptions opt,
            IProgress<string> log, CancellationToken ct)
        {
            var res = new ExportResult();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            if (string.IsNullOrWhiteSpace(opt.TargetDir)) throw new ArgumentException("未指定导出目录");
            Directory.CreateDirectory(opt.TargetDir);
            string thumbOut = Path.Combine(opt.TargetDir, "thumbs");
            if (opt.MakeHtml) Directory.CreateDirectory(thumbOut);

            var cards = new List<string>();
            int done = 0;

            foreach (var g in groups)
            {
                ct.ThrowIfCancellationRequested();
                if (g.Primary == null) continue;

                string model = null;
                if (opt.IncludeRaw) model = g.Members.FirstOrDefault(x => x != g.Primary)?.p;

                var sources = new List<IndexItem> { g.Primary };
                if (opt.IncludeRaw)
                    foreach (var m in g.Members)
                        if (m != g.Primary) sources.Add(m);

                bool copiedAny = false;
                foreach (var it in sources)
                {
                    string src = Path.Combine(root, it.p);
                    if (!File.Exists(src)) { res.Skipped++; continue; }
                    string dst = UniqueTarget(opt.TargetDir, it.n);
                    try
                    {
                        File.Copy(src, dst, false);
                        res.Files++;
                        res.Bytes += it.s;
                        copiedAny = true;
                    }
                    catch (Exception ex)
                    {
                        res.Failed++;
                        log?.Report("复制失败：" + it.n + " - " + ex.Message);
                    }
                }

                if (!copiedAny) continue;
                res.Photos++;

                if (opt.MakeHtml)
                {
                    string thumbName = null;
                    if (!string.IsNullOrEmpty(g.Primary.t))
                    {
                        string ts = Path.Combine(g.ThumbDir ?? "", g.Primary.t);
                        if (File.Exists(ts))
                        {
                            thumbName = SafeName(g.Base) + ".jpg";
                            try { File.Copy(ts, Path.Combine(thumbOut, thumbName), true); } catch { thumbName = null; }
                        }
                    }
                    cards.Add(Card(g, thumbName));
                }

                done++;
                if (done % 20 == 0 || done == groups.Count)
                    log?.Report(string.Format("导出 {0}/{1}", done, groups.Count));
            }

            if (opt.MakeHtml && cards.Count > 0)
            {
                string html = BuildHtml(opt.Title, cards);
                string p = Path.Combine(opt.TargetDir, "index.html");
                File.WriteAllText(p, html, new UTF8Encoding(false));
                res.HtmlPath = p;
            }

            sw.Stop();
            res.ElapsedMs = sw.ElapsedMilliseconds;
            log?.Report(string.Format("导出完成：{0} 张（{1} 个文件，{2:N0} MB），失败 {3}，用时 {4:N1} 秒",
                res.Photos, res.Files, res.Bytes / 1024.0 / 1024, res.Failed, sw.Elapsed.TotalSeconds));
            return res;
        }

        private static string UniqueTarget(string dir, string name)
        {
            string dst = Path.Combine(dir, name);
            if (!File.Exists(dst)) return dst;
            string stem = Path.GetFileNameWithoutExtension(name);
            string ext = Path.GetExtension(name);
            int i = 1;
            while (File.Exists(Path.Combine(dir, stem + "_" + i + ext))) i++;
            return Path.Combine(dir, stem + "_" + i + ext);
        }

        private static string SafeName(string s)
        {
            if (string.IsNullOrEmpty(s)) return "photo";
            foreach (char c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
            return s;
        }

        private static string Card(PhotoGroup g, string thumbName)
        {
            string stars = new string('★', g.Rating) + new string('☆', 5 - g.Rating);
            string flag = string.IsNullOrEmpty(g.FlagText) ? "" : "<span class='flag'>" + H(g.FlagText) + "</span>";
            string img = thumbName == null
                ? "<div class='noimg'>无预览</div>"
                : "<img src='thumbs/" + H(thumbName) + "' loading='lazy' alt=''>";
            return string.Format(
                "<figure>{0}<figcaption><b>{1}</b><br><small>{2} · {3}</small><br><span class='stars'>{4}</span>{5}</figcaption></figure>",
                img, H(g.Base), H(g.Primary.d.Replace('T', ' ')), H(g.Primary.md ?? ""), stars, flag);
        }

        private static string H(string s)
        {
            if (s == null) return "";
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        }

        private static string BuildHtml(string title, List<string> cards)
        {
            var sb = new StringBuilder();
            sb.AppendLine("<!DOCTYPE html>");
            sb.AppendLine("<html lang='zh-CN'><head><meta charset='utf-8'>");
            sb.AppendLine("<title>" + H(title) + "</title>");
            sb.AppendLine(@"<meta name='viewport' content='width=device-width,initial-scale=1'>
<style>
:root{--bg:#f4f4f4;--card:#fff;--line:#e2e2e2;--text:#333;--accent:#2e75b6}
@media (prefers-color-scheme:dark){:root{--bg:#1e1e1e;--card:#2a2a2a;--line:#3a3a3a;--text:#ddd}}
*{box-sizing:border-box}
body{margin:0;padding:20px;background:var(--bg);color:var(--text);font-family:-apple-system,'Segoe UI','Microsoft YaHei',sans-serif}
h1{font-size:18px;font-weight:600;margin:0 0 16px}
.grid{display:grid;grid-template-columns:repeat(auto-fill,minmax(180px,1fr));gap:14px}
figure{margin:0;background:var(--card);border:1px solid var(--line);border-radius:6px;overflow:hidden}
figure img{width:100%;display:block;aspect-ratio:4/3;object-fit:contain;background:#000}
.noimg{height:120px;display:flex;align-items:center;justify-content:center;color:#888;background:#000}
figcaption{padding:8px;font-size:12px;line-height:1.5}
.stars{color:#d4a017}
.flag{color:#fff;background:#2e75b6;border-radius:3px;padding:0 4px;font-size:11px;margin-left:6px}
small{color:#888}
</style></head><body>");
            sb.AppendLine("<h1>" + H(title) + " · " + cards.Count + " 张</h1>");
            sb.AppendLine("<div class='grid'>");
            foreach (var c in cards) sb.AppendLine(c);
            sb.AppendLine("</div></body></html>");
            return sb.ToString();
        }
    }
}
