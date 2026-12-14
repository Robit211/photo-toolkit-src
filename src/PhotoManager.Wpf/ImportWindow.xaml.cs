using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using PhotoToolkit.Core;

namespace PhotoToolkit.Manager
{
    public partial class ImportWindow : Window
    {
        private readonly string _targetRoot;
        private readonly ObservableCollection<ImportPlanItem> _items = new ObservableCollection<ImportPlanItem>();
        private CancellationTokenSource _cts;
        private List<ImportPlanItem> _plan;
        private bool _busy;

        public bool ImportedSomething { get; private set; }

        public ImportWindow(string targetRoot)
        {
            InitializeComponent();
            _targetRoot = targetRoot;
            TxtTarget.Text = targetRoot;
            LvPlan.ItemsSource = _items;
        }

        private void Browse_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFolderDialog { Title = "选择照片来源（存储卡根目录或其中的 DCIM）" };
            if (dlg.ShowDialog(this) == true)
            {
                TxtSource.Text = dlg.FolderName;
                _plan = null;
                _items.Clear();
                TxtStatus.Text = "";
            }
        }

        private ImportOptions BuildOptions(bool dryRun)
        {
            int threads = 1;
            var sel = CmbThreads.SelectedItem as System.Windows.Controls.ComboBoxItem;
            if (sel != null) int.TryParse(sel.Content as string, out threads);
            if (threads < 1) threads = 1;

            return new ImportOptions
            {
                SourceRoot = TxtSource.Text.Trim(),
                TargetRoot = _targetRoot,
                UseExif = ChkExif.IsChecked == true,
                FastDedupe = ChkFast.IsChecked == true,
                CopyNotMove = ChkCopy.IsChecked == true,
                Threads = threads,
                DryRun = dryRun
            };
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            BtnPlan.IsEnabled = !busy;
            BtnRun.IsEnabled = !busy;
            BtnCancel.IsEnabled = busy;
        }

        private async void Plan_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            var opt = BuildOptions(true);
            if (!Directory.Exists(opt.SourceRoot))
            {
                MessageBox.Show("来源目录不存在：\r\n" + opt.SourceRoot, "提示");
                return;
            }

            SetBusy(true);
            Bar.IsIndeterminate = true;
            _cts = new CancellationTokenSource();
            var prog = new Progress<string>(s => TxtStatus.Text = s);
            try
            {
                var plan = await Task.Run(() => Importer.Plan(opt, prog, _cts.Token));
                _plan = plan;
                _items.Clear();
                foreach (var p in plan) _items.Add(p);
                TxtStatus.Text = string.Format("预演完成：待导入 {0}，跳过 {1}",
                    plan.Count(x => x.Status == "待导入"), plan.Count(x => x.Status == "跳过"));
            }
            catch (OperationCanceledException) { TxtStatus.Text = "已取消"; }
            catch (Exception ex) { MessageBox.Show("预演失败：\r\n" + ex.Message, "导入"); }
            finally
            {
                Bar.IsIndeterminate = false;
                SetBusy(false);
                _cts = null;
            }
        }

        private async void Run_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            var opt = BuildOptions(false);
            if (!Directory.Exists(opt.SourceRoot))
            {
                MessageBox.Show("来源目录不存在：\r\n" + opt.SourceRoot, "提示");
                return;
            }

            SetBusy(true);
            Bar.IsIndeterminate = true;
            _cts = new CancellationTokenSource();
            var prog = new Progress<string>(s => TxtStatus.Text = s);
            try
            {
                if (_plan == null)
                {
                    var plan = await Task.Run(() => Importer.Plan(opt, prog, _cts.Token));
                    _plan = plan;
                    _items.Clear();
                    foreach (var p in plan) _items.Add(p);
                }

                var todo = _plan.Count(x => x.Status == "待导入");
                if (todo == 0)
                {
                    MessageBox.Show("没有需要导入的文件。", "提示");
                    SetBusy(false);
                    return;
                }

                var answer = MessageBox.Show(string.Format(
                    "将{0} {1} 个文件到：\r\n{2}\r\n\r\n继续吗？",
                    opt.CopyNotMove ? "复制" : "移动", todo, _targetRoot),
                    "确认导入", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (answer != MessageBoxResult.Yes) { SetBusy(false); return; }

                Bar.IsIndeterminate = false;
                Bar.Value = 0;
                var items = _plan;
                var stats = await Task.Run(() =>
                {
                    var r = Importer.Execute(opt, items, new Progress<string>(s =>
                    {
                        Dispatcher.BeginInvoke(new Action(() => TxtStatus.Text = s));
                    }), _cts.Token);
                    return r;
                });

                Bar.Value = 100;
                ImportedSomething = stats.Copied > 0;
                TxtStatus.Text = string.Format("完成：成功 {0}，失败 {1}，跳过 {2}，用时 {3:N1} 秒",
                    stats.Copied, stats.Failed, stats.Skipped, stats.ElapsedMs / 1000.0);
                if (!string.IsNullOrEmpty(stats.LogPath))
                    TxtStatus.Text += "  ·  日志：" + stats.LogPath;

                if (ImportedSomething)
                {
                    if (MessageBox.Show("导入完成，是否立即更新索引？\r\n（更新后才能在新照片出现在浏览列表里）",
                            "导入完成", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                    {
                        Bar.IsIndeterminate = true;
                        var res = await Task.Run(() => IndexBuilder.Build(_targetRoot, true, 320, prog, CancellationToken.None));
                        Bar.IsIndeterminate = false;
                        TxtStatus.Text = string.Format("索引已更新：共 {0} 项（新增 {1}），用时 {2:N1} 秒",
                            res.Total, res.Added, res.ElapsedMs / 1000.0);
                    }
                }
            }
            catch (OperationCanceledException) { TxtStatus.Text = "已取消"; }
            catch (Exception ex) { MessageBox.Show("导入失败：\r\n" + ex.Message, "导入"); }
            finally
            {
                Bar.IsIndeterminate = false;
                SetBusy(false);
                _cts = null;
            }
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            if (_cts != null)
            {
                _cts.Cancel();
                TxtStatus.Text = "正在取消...";
            }
        }
    }
}
