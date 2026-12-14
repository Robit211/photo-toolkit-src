using System;
using System.IO;
using System.Text;
using System.Text.Json;

namespace PhotoToolkit.Core
{
    /// <summary>界面状态（窗口位置尺寸、筛选与排序选择），下次打开时恢复</summary>
    public class UiSettings
    {
        public double WindowWidth { get; set; }
        public double WindowHeight { get; set; }
        public double WindowLeft { get; set; } = double.NaN;
        public double WindowTop { get; set; } = double.NaN;
        public bool Maximized { get; set; }

        public string Camera { get; set; } = "";
        public string Year { get; set; } = "";
        public string Month { get; set; } = "";
        public string Mark { get; set; } = "";
        public string Type { get; set; } = "";
        public string Sort { get; set; } = "";
        public string Tag { get; set; } = "";
        public string Keyword { get; set; } = "";
        public int ThumbPreset { get; set; } = 1;
        public bool AutoRefresh { get; set; } = true;
        /// <summary>左侧文件树是否收起</summary>
        public bool SidebarCollapsed { get; set; }

        /// <summary>预览面板是否收起</summary>
        public bool PreviewCollapsed { get; set; }

        /// <summary>界面主题: light / anime</summary>
        public string Theme { get; set; } = "light";

        private static string FilePath
        {
            get
            {
                try
                {
                    string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PhotoToolkit");
                    Directory.CreateDirectory(dir);
                    return Path.Combine(dir, "ui.json");
                }
                catch { return null; }
            }
        }

        public static UiSettings Load()
        {
            try
            {
                string p = FilePath;
                if (p != null && File.Exists(p))
                {
                    var s = JsonSerializer.Deserialize<UiSettings>(File.ReadAllText(p, Encoding.UTF8),
                        new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                    if (s != null) return s;
                }
            }
            catch { }
            return new UiSettings();
        }

        public void Save()
        {
            try
            {
                string p = FilePath;
                if (string.IsNullOrEmpty(p)) return;
                var opt = new JsonSerializerOptions { WriteIndented = true };
                AtomicFile.WriteAllText(p, JsonSerializer.Serialize(this, opt), false);
            }
            catch { }
        }
    }
}
