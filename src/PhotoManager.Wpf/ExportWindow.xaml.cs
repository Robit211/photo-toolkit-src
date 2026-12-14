using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using PhotoToolkit.Core;

namespace PhotoToolkit.Manager
{
    public partial class ExportWindow : Window
    {
        private readonly string _root;
        private readonly List<PhotoGroup> _groups;
        private CancellationTokenSource _cts;
        private bool _busy;

        public ExportWindow(string root, List<PhotoGroup> groups, string scopeText)
        {
            InitializeComponent();
            _root = root;
            _groups = groups ?? new List<PhotoGroup>();
            TxtScope.Text = string.Format("范围：{0}（{1} 张）", scopeText, _groups.Count);
            try
            {
                TxtDir.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
                    "导出_" + DateTime.Now.ToString("yyyyMMdd_HHmm"));
            }
            catch { TxtDir.Text = @"D:\照片导出"; }
            if (_groups.Count == 0) BtnGo.IsEnabled = false;
        }

        private void Browse_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFolderDialog { Title = "选择导出目录" };
            if (dlg.ShowDialog(this) == true) TxtDir.Text = dlg.FolderName;
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            BtnGo.IsEnabled = !busy;
            BtnCancel.IsEnabled = busy;
        }

        private async void Go_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            string dir = TxtDir.Text.Trim();
            if (string.IsNullOrEmpty(dir)) { MessageBox.Show("请先选择导出目录。", "提示"); return; }
            if (Directory.Exists(dir) && Directory.GetFiles(dir).Length > 0)
            {
                if (MessageBox.Show("目标文件夹里已有文件，继续会把照片混进去。\r\n仍要继续吗？", "确认",
                        MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            }

            SetBusy(true);
            Bar.IsIndeterminate = true;
            _cts = new CancellationTokenSource();
            var prog = new Progress<string>(s => TxtStatus.Text = s);
            try
            {
                var opt = new ExportOptions
                {
                    TargetDir = dir,
                    IncludeRaw = ChkRaw.IsChecked == true,
                    MakeHtml = ChkHtml.IsChecked == true,
                    Title = "照片导出 " + DateTime.Now.ToString("yyyy-MM-dd HH:mm")
                };
                var res = await Task.Run(() => Exporter.Export(_root, _groups, opt, prog, _cts.Token));

                Bar.IsIndeterminate = false;
                Bar.Value = 100;
                TxtStatus.Text = string.Format("完成：{0} 张 / {1} 个文件（{2:N0} MB），失败 {3}，{4:N1} 秒",
                    res.Photos, res.Files, res.Bytes / 1024.0 / 1024, res.Failed, res.ElapsedMs / 1000.0);

                if (ChkOpen.IsChecked == true)
                {
                    try { Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true }); } catch { }
                }
                if (!string.IsNullOrEmpty(res.HtmlPath))
                {
                    if (MessageBox.Show("已生成联系表：\r\n" + res.HtmlPath + "\r\n\r\n现在打开看看吗？", "导出完成",
                            MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                    {
                        try { Process.Start(new ProcessStartInfo(res.HtmlPath) { UseShellExecute = true }); } catch { }
                    }
                }
            }
            catch (OperationCanceledException) { TxtStatus.Text = "已取消"; }
            catch (Exception ex)
            {
                MessageBox.Show("导出失败：\r\n" + ex.Message, "导出照片");
                TxtStatus.Text = "失败：" + ex.Message;
            }
            finally { Bar.IsIndeterminate = false; SetBusy(false); _cts = null; }
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            if (_cts != null) { _cts.Cancel(); TxtStatus.Text = "正在取消..."; }
        }
    }
}
