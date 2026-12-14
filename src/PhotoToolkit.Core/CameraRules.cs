using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PhotoToolkit.Core
{
    /// <summary>一条相机识别规则</summary>
    public class CameraRule
    {
        public string folder { get; set; } = "";
        public string model { get; set; } = "";
        public string pathTag { get; set; } = "";
        public int minNum { get; set; }
        public int maxNum { get; set; }
    }

    public class CameraRuleSet
    {
        public string _help { get; set; }
        public string _example { get; set; }
        /// <summary>"auto" = 用 EXIF 机身型号自动建目录（05-型号）；其他值 = 固定用该目录名</summary>
        public string unknownCameraFolder { get; set; }
        /// <summary>导入时整目录跳过的目录名（例如选片/成品目录，避免被重新打散）</summary>
        public List<string> skipFolders { get; set; } = new List<string>();
        /// <summary>EXIF 拍摄时间与文件修改时间相差超过这么多天时，标记为"可疑"</summary>
        public int suspiciousDateDays { get; set; } = 180;
        public List<CameraRule> rules { get; set; } = new List<CameraRule>();
    }

    /// <summary>载入结果：规则 + 未识别相机的处理策略</summary>
    public class CameraConfig
    {
        public List<CameraRule> Rules = new List<CameraRule>();
        public string UnknownCameraFolder = Importer.UnknownCam;
        public List<string> SkipFolders = new List<string>();
        public int SuspiciousDateDays = 180;
        public bool AutoByModel => string.Equals(UnknownCameraFolder, "auto", StringComparison.OrdinalIgnoreCase);

        public bool IsSkipped(string dirName)
        {
            if (string.IsNullOrEmpty(dirName) || SkipFolders == null) return false;
            foreach (var s in SkipFolders)
                if (!string.IsNullOrWhiteSpace(s) && dirName.Equals(s.Trim(), StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }

    /// <summary>
    /// 相机识别规则：从照片库根目录的 cameras.json 读取，方便加新相机而不用改代码。
    /// 文件不存在时自动生成一份带推荐的默认配置；解析失败则回落到内置规则并在 error 中说明。
    /// </summary>
    public static class CameraRules
    {
        public const string FileName = "cameras.json";

        private static readonly string Help =
            "相机识别规则。folder=归档目录名；model=EXIF机身型号正则（可空）；" +
            "pathTag=源目录名正则（可空）；minNum/maxNum=文件名末尾编号的兜底区间。改完保存即可，无需重新编译。";

        /// <summary>内置默认规则（也是 cameras.json 的初始内容）</summary>
        public static List<CameraRule> Builtin() => new List<CameraRule>
        {
            new CameraRule { folder = "01-D7200", model = "d7200", pathTag = "d7200", minNum = 3000, maxNum = 9999 },
            new CameraRule { folder = "02-Z62", model = "z\\s*6_2|z6_2|z\\s*6ii|z6ii", pathTag = "nz6|z62|z6_2", minNum = 1, maxNum = 2999 }
        };

        public static string FilePath(string root) => Path.Combine(root, FileName);

        public static string DefaultJson()
        {
            var doc = new CameraRuleSet
            {
                _help = Help,
                _example = "加新相机照抄一条即可，例如 {\"folder\":\"03-Z8\",\"model\":\"z\\\\s*8\",\"pathTag\":\"nz8\",\"minNum\":5000,\"maxNum\":8999}",
                unknownCameraFolder = "auto",
                skipFolders = new List<string> { "03-选片", "04-商用出片", "09-未识别相机" },
                suspiciousDateDays = 180,
                rules = Builtin()
            };
            var opt = new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            };
            return JsonSerializer.Serialize(doc, opt);
        }

        /// <summary>
        /// 载入规则。missing/parse 失败会回落到内置规则，并通过 error 返回原因。
        /// autoCreate=true 时若文件不存在则写出默认配置。
        /// </summary>
        public static CameraConfig LoadConfig(string root, bool autoCreate, out string error)
        {
            error = null;
            var cfg = new CameraConfig();
            string path = FilePath(root);

            if (!File.Exists(path))
            {
                if (autoCreate)
                {
                    try
                    {
                        string dir = Path.GetDirectoryName(path);
                        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                        File.WriteAllText(path, DefaultJson(), new UTF8Encoding(true));
                    }
                    catch (Exception ex) { error = "无法创建 cameras.json：" + ex.Message; }
                }
                cfg.Rules = Builtin();
                return cfg;
            }

            try
            {
                var text = File.ReadAllText(path, Encoding.UTF8);
                var doc = JsonSerializer.Deserialize<CameraRuleSet>(text, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                    ReadCommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true
                });
                if (doc?.rules == null || doc.rules.Count == 0)
                {
                    error = "cameras.json 里没有有效规则，已使用内置规则。";
                    cfg.Rules = Builtin();
                    return cfg;
                }

                var good = doc.rules.Where(r => r != null && !string.IsNullOrWhiteSpace(r.folder)).ToList();
                if (good.Count == 0)
                {
                    error = "cameras.json 里没有有效规则，已使用内置规则。";
                    cfg.Rules = Builtin();
                    return cfg;
                }
                cfg.Rules = good;
                if (!string.IsNullOrWhiteSpace(doc.unknownCameraFolder))
                    cfg.UnknownCameraFolder = doc.unknownCameraFolder.Trim();
                if (doc.skipFolders != null)
                    cfg.SkipFolders = doc.skipFolders.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).ToList();
                if (doc.suspiciousDateDays > 0) cfg.SuspiciousDateDays = doc.suspiciousDateDays;
                return cfg;
            }
            catch (Exception ex)
            {
                error = "cameras.json 解析失败（" + ex.Message + "），已使用内置规则。";
                cfg.Rules = Builtin();
                return cfg;
            }
        }

        /// <summary>把 EXIF 机身型号转成安全的目录名，例如 "NIKON Z 8" -> "NIKON-Z8"</summary>
        private static readonly string[] Brands =
            { "NIKON", "CANON", "SONY", "FUJIFILM", "OLYMPUS", "PANASONIC", "LEICA", "PENTAX",
              "RICOH", "SIGMA", "HASSELBLAD", "DJI", "APPLE", "SAMSUNG", "XIAOMI", "HUAWEI", "GOOGLE" };

        public static string FolderFromModel(string model)
        {
            if (string.IsNullOrWhiteSpace(model)) return "";
            string s = model.Trim();

            // 去掉开头的品牌词，避免出现 05-NIKON-Z8 这种
            foreach (var b in Brands)
            {
                if (s.StartsWith(b, StringComparison.OrdinalIgnoreCase))
                {
                    s = s.Substring(b.Length).TrimStart(' ', '-', '_');
                    break;
                }
            }
            foreach (char c in System.IO.Path.GetInvalidFileNameChars())
                s = s.Replace(c, '-');
            s = Regex.Replace(s, "\\s+", "-");
            s = s.Replace('_', '-');                       // NIKON Z 6_2 -> Z-6-2
            s = Regex.Replace(s, "-{2,}", "-").Trim('-', '.', ' ');
            if (s.Length > 24) s = s.Substring(0, 24).Trim('-', '.', ' ');
            return s;
        }

        /// <summary>按规则判定相机目录名（三级回退在 Importer 里）</summary>
        public static string MatchModel(IEnumerable<CameraRule> rules, string model)
        {
            if (rules == null || string.IsNullOrEmpty(model)) return null;
            foreach (var r in rules)
            {
                if (string.IsNullOrWhiteSpace(r.model)) continue;
                try { if (Regex.IsMatch(model, r.model, RegexOptions.IgnoreCase)) return r.folder; }
                catch { }
            }
            return null;
        }

        public static string MatchPathTag(IEnumerable<CameraRule> rules, string dirName)
        {
            if (rules == null || string.IsNullOrEmpty(dirName)) return null;
            foreach (var r in rules)
            {
                if (string.IsNullOrWhiteSpace(r.pathTag)) continue;
                try { if (Regex.IsMatch(dirName, r.pathTag, RegexOptions.IgnoreCase)) return r.folder; }
                catch { }
            }
            return null;
        }

        public static string MatchNumber(IEnumerable<CameraRule> rules, int n)
        {
            if (rules == null) return null;
            foreach (var r in rules)
                if (n >= r.minNum && n <= r.maxNum) return r.folder;
            return null;
        }
    }
}
