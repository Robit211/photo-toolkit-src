using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using PhotoToolkit.Core;

namespace PhotoToolkit.Manager
{
    public partial class BackupWindow : Window
    {
        private readonly string _root;
        private CancellationTokenSource _cts;
        private bool _busy;

        public BackupWindow(string root)
        {
            InitializeComponent();
            _root = root;
            string def = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "照片备份清单");
            TxtBackupDir.Text = def;
            RefreshInfo();
        }

        private void RefreshInfo()
        {
            var doc = Backup.LoadManifest(TxtBackupDir.Text.Trim());
            if (doc == null)
            {
                TxtInfo.Text = "清单：尚未生成";
            }
            else
            {
                TxtInfo.Text = string.Format("清单：{0}（{1} 个文件，生成于 {2}）",
                    Backup.ManifestFile(TxtBackupDir.Text.Trim()), doc.count, doc.created);
            }
        }

        private void Browse_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFolderDialog { Title = "选择备份目录（建议放在另一块硬盘）" };
            if (dlg.ShowDialog(this) == true)
            {
                TxtBackupDir.Text = dlg.FolderName;
                RefreshInfo();
            }
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            BtnBuild.IsEnabled = !busy;
            BtnVerify.IsEnabled = !busy;
            BtnExport.IsEnabled = !busy;
            BtnCancel.IsEnabled = busy;
        }

        private async void Build_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            string dir = TxtBackupDir.Text.Trim();
            if (string.IsNullOrEmpty(dir)) { MessageBox.Show("请先选择备份目录。", "提示"); return; }

            SetBusy(true);
            Bar.IsIndeterminate = true;
            _cts = new CancellationTokenSource();
            var prog = new Progress<string>(s => TxtStatus.Text = s);
            try
            {
                var res = await Task.Run(() => Backup.Build(_root, dir, true, prog, _cts.Token));
                Bar.IsIndeterminate = false;
                Bar.Value = 100;
                TxtStatus.Text = string.Format("清单已更新：{0} 个文件（新算 {1}，复用 {2}），{3:N1} 分钟",
                    res.Total, res.Hashed, res.Reused, res.ElapsedMs / 60000.0);
                RefreshInfo();
            }
            catch (OperationCanceledException) { TxtStatus.Text = "已取消"; }
            catch (Exception ex)
            {
                MessageBox.Show("生成清单失败：\r\n" + ex.Message, "备份");
                TxtStatus.Text = "失败：" + ex.Message;
            }
            finally { Bar.IsIndeterminate = false; SetBusy(false); _cts = null; }
        }

        private async void Verify_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            string dir = TxtBackupDir.Text.Trim();
            if (Backup.LoadManifest(dir) == null)
            {
                MessageBox.Show("该目录下没有清单文件，请先生成清单。", "提示");
                return;
            }

            SetBusy(true);
            Bar.IsIndeterminate = true;
            LstProblems.Items.Clear();
            _cts = new CancellationTokenSource();
            var prog = new Progress<string>(s => TxtStatus.Text = s);
            try
            {
                var res = await Task.Run(() => Backup.Verify(_root, dir, prog, _cts.Token));
                Bar.IsIndeterminate = false;
                Bar.Value = 100;

                foreach (var p in res.Problems) LstProblems.Items.Add(p);

                TxtStatus.Text = string.Format("校验完成：检查 {0}，正常 {1}，缺失 {2}，大小不符 {3}，内容改动 {4}，{5:N1} 分钟",
                    res.Checked, res.Ok, res.Missing, res.SizeMismatch, res.HashMismatch, res.ElapsedMs / 60000.0);

                int bad = res.Missing + res.SizeMismatch + res.HashMismatch;
                if (bad == 0)
                    MessageBox.Show(string.Format("校验通过：{0} 个文件全部完好。", res.Checked), "备份校验");
                else
                    MessageBox.Show(string.Format("发现 {0} 个问题，已列在下方。", bad), "备份校验",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (OperationCanceledException) { TxtStatus.Text = "已取消"; }
            catch (Exception ex)
            {
                MessageBox.Show("校验失败：\r\n" + ex.Message, "备份");
                TxtStatus.Text = "失败：" + ex.Message;
            }
            finally { Bar.IsIndeterminate = false; SetBusy(false); _cts = null; }
        }

        private void Export_Click(object sender, RoutedEventArgs e)
        {
            string dir = TxtBackupDir.Text.Trim();
            if (string.IsNullOrEmpty(dir)) { MessageBox.Show("请先选择备份目录。", "提示"); return; }
            try
            {
                int n = Backup.ExportCache(_root, dir);
                TxtInfo.Text = string.Format("已把 {0} 个索引/标记文件导出到：{1}", n, Backup.CacheBackupDir(dir));
                MessageBox.Show("已导出索引与标记到：\r\n" + Backup.CacheBackupDir(dir), "备份");
            }
            catch (Exception ex) { MessageBox.Show("导出失败：\r\n" + ex.Message, "备份"); }
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            if (_cts != null) { _cts.Cancel(); TxtStatus.Text = "正在取消..."; }
        }
    }
}
