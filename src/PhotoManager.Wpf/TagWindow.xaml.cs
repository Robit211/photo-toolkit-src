using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PhotoToolkit.Core;

namespace PhotoToolkit.Manager
{
    public partial class TagWindow : Window
    {
        private readonly string _root;
        private readonly List<PhotoGroup> _groups;
        public bool Changed { get; private set; }

        public TagWindow(string root, List<PhotoGroup> groups)
        {
            InitializeComponent();
            _root = root;
            _groups = groups ?? new List<PhotoGroup>();
            TxtScope.Text = string.Format("将对选中的 {0} 张照片生效", _groups.Count);
            Refresh_();
        }

        /// <summary>刷新：已有标签胶囊（点击=移除）+ 建议下拉</summary>
        private void Refresh_()
        {
            PnlTags.Children.Clear();

            var all = TagStore.AllTags(_root);
            var onSelection = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var g in _groups)
                foreach (var t in g.Tags) onSelection.Add(t);

            // 下拉里放全库标签 + 选中项已有标签
            string current = CmbNew.Text;
            CmbNew.Items.Clear();
            foreach (var kv in all) CmbNew.Items.Add(kv.Key);
            foreach (var t in onSelection.OrderBy(x => x))
                if (!CmbNew.Items.Contains(t)) CmbNew.Items.Add(t);
            CmbNew.Text = current ?? "";

            if (onSelection.Count == 0)
            {
                PnlTags.Children.Add(new TextBlock
                {
                    Text = "（这些照片还没有标签）",
                    Foreground = Brushes.Gray,
                    Margin = new Thickness(2, 4, 2, 0)
                });
            }
            else
            {
                foreach (var t in onSelection.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    int n = _groups.Count(g => g.Tags.Contains(t, StringComparer.OrdinalIgnoreCase));
                    string label = "#" + t + (n == _groups.Count ? "" : string.Format(" ({0}/{1})", n, _groups.Count));
                    var btn = new Button
                    {
                        Content = label + "  ✕",
                        Margin = new Thickness(0, 0, 8, 8),
                        Padding = new Thickness(10, 4, 10, 4),
                        ToolTip = "从所有选中照片移除此标签",
                        Tag = t
                    };
                    btn.Click += Remove_Click;
                    PnlTags.Children.Add(btn);
                }
            }

            TxtCurrent.Text = all.Count == 0
                ? "全库还没有任何标签，输入一个开始吧。"
                : string.Format("全库共 {0} 个标签：{1}", all.Count,
                    string.Join("、", all.Take(12).Select(k => "#" + k.Key + "(" + k.Value + ")")));
        }

        private void Add_Click(object sender, RoutedEventArgs e)
        {
            string raw = (CmbNew.Text ?? "").Trim();
            if (raw.Length == 0) return;

            // 支持一次输入多个，用空格/逗号分隔
            var parts = raw.Split(new[] { ' ', ',', '，', ';', '；' }, StringSplitOptions.RemoveEmptyEntries);
            int added = 0;
            foreach (var p in parts)
            {
                string tag = p.Trim().TrimStart('#');
                if (tag.Length == 0) continue;
                foreach (var g in _groups) g.AddTag(tag);
                added++;
            }
            if (added > 0)
            {
                Changed = true;
                TagStore.Save(_root, _groups);
                CmbNew.Text = "";
                Refresh_();
            }
        }

        private void Remove_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            if (btn == null) return;
            string tag = btn.Tag as string;
            if (string.IsNullOrEmpty(tag)) return;

            bool any = false;
            foreach (var g in _groups) any |= g.RemoveTag(tag);
            if (any)
            {
                Changed = true;
                TagStore.Save(_root, _groups);
                Refresh_();
            }
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();
    }
}
