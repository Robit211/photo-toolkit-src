using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using PhotoToolkit.Core;

namespace PhotoToolkit.Manager
{
    public partial class HealthWindow : Window
    {
        private readonly string _root;
        private readonly ObservableCollection<HealthItem> _items = new ObservableCollection<HealthItem>();
        private CancellationTokenSource _cts;
        private HealthResult _result;
        private bool _busy;

        public HealthWindow(string root)
        {
            InitializeComponent();
            _root = root;
            LvItems.ItemsSource = _items;
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            BtnScan.IsEnabled = !busy;
            ChkDeep.IsEnabled = !busy;
            BtnCancel.IsEnabled = busy;
        }

        private async void Scan_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            SetBusy(true);
            Bar.IsIndeterminate = true;
            _items.Clear();
            TxtSummary.Text = "";
            _cts = new CancellationTokenSource();
            var prog = new Progress<string>(s => TxtStatus.Text = s);
            try
            {
                bool deep = ChkDeep.IsChecked == true;
                var res = await Task.Run(() => HealthScanner.Scan(_root, deep, prog, _cts.Token));
                _result = res;

                foreach (var it in res.Items.Take(3000)) _items.Add(it);

                TxtSummary.Text = string.Format(
                    "共 {0} 条索引：缺失 {1} · 缺缩略图 {2} · 视频缺封面 {3} · 孤立缩略图 {4} · 无机身型号 {5} · 年月不符 {6} · 重复候选 {7} 组（约 {8:N0} MB）"
                    + "\r\n列表显示前 {9} 条。用时 {10:N1} 秒。",
                    res.Indexed, res.Missing, res.NoThumb, res.VideoNoThumb, res.Orphans,
                    res.NoCameraModel, res.DateMismatch, res.DupGroups, res.DupBytes / 1024.0 / 1024,
                    Math.Min(3000, res.Items.Count), res.ElapsedMs / 1000.0);

                TxtStatus.Text = "体检完成";
                BtnCsv.IsEnabled = res.Items.Count > 0;
            }
            catch (OperationCanceledException) { TxtStatus.Text = "已取消"; }
            catch (Exception ex)
            {
                MessageBox.Show("体检失败：\r\n" + ex.Message, "照片库体检");
                TxtStatus.Text = "失败：" + ex.Message;
            }
            finally { Bar.IsIndeterminate = false; SetBusy(false); _cts = null; }
        }

        private void Csv_Click(object sender, RoutedEventArgs e)
        {
            if (_result == null) return;
            var dlg = new SaveFileDialog
            {
                Title = "保存体检报告",
                Filter = "CSV 文件|*.csv",
                FileName = "照片库体检_" + DateTime.Now.ToString("yyyyMMdd_HHmm") + ".csv"
            };
            if (dlg.ShowDialog(this) != true) return;

            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("类别,文件,说明");
                foreach (var it in _result.Items)
                    sb.AppendLine(string.Join(",", new[] { it.Kind, it.Path, it.Detail }.Select(Csv)));
                File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true));
                TxtStatus.Text = "报告已保存：" + dlg.FileName;
            }
            catch (Exception ex) { MessageBox.Show("保存失败：\r\n" + ex.Message, "照片库体检"); }
        }

        private static string Csv(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            if (s.IndexOfAny(new[] { ',', '"', '\r', '\n' }) < 0) return s;
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            if (_cts != null) { _cts.Cancel(); TxtStatus.Text = "正在取消..."; }
        }
    }
}
