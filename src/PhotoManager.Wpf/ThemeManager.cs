using System;
using System.Linq;
using System.Windows;

namespace PhotoToolkit.Manager
{
    /// <summary>
    /// 主题切换：把 App.Resources.MergedDictionaries 里的主题字典换掉即可。
    /// 目前两套：light（默认浅色）/ anime（二次元粉紫）。
    /// </summary>
    public static class ThemeManager
    {
        public const string Light = "light";
        public const string Anime = "anime";

        public static string Current { get; private set; } = Light;

        public static void Apply(string theme)
        {
            if (string.IsNullOrEmpty(theme)) theme = Light;
            string file = theme.Equals(Anime, StringComparison.OrdinalIgnoreCase)
                ? "Themes/AnimeTheme.xaml"
                : "Themes/LightTheme.xaml";

            try
            {
                var dict = new ResourceDictionary { Source = new Uri("pack://application:,,,/" + file, UriKind.Absolute) };
                var app = Application.Current;
                if (app == null) return;

                // 保留非主题字典（例如转换器所在的资源），只替换主题字典
                ResourceDictionary removed = null;
                foreach (var d in app.Resources.MergedDictionaries.ToList())
                {
                    if (d.Source != null
                        && d.Source.OriginalString.IndexOf("Theme.xaml", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        removed = d;
                        break;
                    }
                }
                if (removed != null) app.Resources.MergedDictionaries.Remove(removed);
                app.Resources.MergedDictionaries.Insert(0, dict);
                Current = theme;
            }
            catch
            {
                // 主题加载失败就保持原样，不影响使用
            }
        }
    }
}
