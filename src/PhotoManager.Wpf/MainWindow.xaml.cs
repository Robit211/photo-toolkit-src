using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using PhotoToolkit.Core;

namespace PhotoToolkit.Manager
{
    public partial class MainWindow : Window
    {
        public ObservableCollection<RowVm> Rows { get; } = new ObservableCollection<RowVm>();

        private string _root;
        private List<PhotoGroup> _all = new List<PhotoGroup>();
        private List<PhotoGroup> _filtered = new List<PhotoGroup>();
        private readonly List<PhotoGroup> _sel = new List<PhotoGroup>();

        private int _columns = 7;
        private bool _syncingFilter;

        /// <summary>测试用：启动时强制收起预览</summary>
        public bool PreviewCollapsedForTest
        {
            get { return _previewCollapsedForTest; }
            set { _previewCollapsedForTest = value; if (value) ApplyPreviewState(true); }
        }
        private bool _previewCollapsedForTest;


        private readonly DispatcherTimer _resizeTimer = new DispatcherTimer();
        private readonly DispatcherTimer _saveTimer = new DispatcherTimer();
        private bool _marksDirty;

        private long _loadMs;
        private Point _dragStart;
        private bool _dragArmed;

        private FileSystemWatcher _watcher;
        private DispatcherTimer _fsDebounce;

        private readonly bool _autoCheckEnabled;
        private bool _autoCheckRunning;
        private DateTime _lastWatcherRefresh = DateTime.MinValue;
        private volatile bool _autoRefreshEnabled = true;
        private ScrollViewer _scroll;
        private bool _suppressAutoSelect;
        private readonly UiSettings _settings = UiSettings.Load();
        private readonly List<Action> _undo = new List<Action>();
        private bool _previewFit = true;

        private readonly string _themeOverride;
        private bool _themeReady;

        public MainWindow(string root, bool autoCheck = true, string theme = null)
        {
            _autoCheckEnabled = autoCheck;
            _themeOverride = theme;
            _root = root ?? Library.DefaultRoot;
            InitializeComponent();
            DataContext = this;

            _resizeTimer.Interval = TimeSpan.FromMilliseconds(180);
            _resizeTimer.Tick += (s, e) => { _resizeTimer.Stop(); RecalcColumns(true); };

            _saveTimer.Interval = TimeSpan.FromMilliseconds(700);
            _saveTimer.Tick += (s, e) => { _saveTimer.Stop(); SaveMarks(); };

            ApplyWindowSettings();

            Loaded += (s, e) =>
            {
                LoadData(); SetupWatcher(); MaybeAutoCheck();
                ChkAuto.Checked += (a, b) => _autoRefreshEnabled = true;
                ChkAuto.Unchecked += (a, b) => _autoRefreshEnabled = false;
                _autoRefreshEnabled = ChkAuto.IsChecked == true;
            };
            Closed += (s, e) => { try { if (_watcher != null) _watcher.EnableRaisingEvents = false; } catch { } };
            SizeChanged += (s, e) => { _resizeTimer.Stop(); _resizeTimer.Start(); };
            Closing += (s, e) => { if (_marksDirty) SaveMarks(); SaveUiSettings(); };
            ListRows.SizeChanged += (s, e) => { RecalcColumns(false); };
        }

        // ---------------- 载入 ----------------

        private void LoadData()
        {
            try
            {
                var sw = Stopwatch.StartNew();
                int files;
                _all = Library.LoadGroups(_root, out files);
                sw.Stop();
                _loadMs = sw.ElapsedMilliseconds;
                _fileCount = files;

                TxtLib.Text = _root;

                var cams = _all.Select(g => g.Camera).Where(c => !string.IsNullOrEmpty(c))
                               .Distinct().OrderBy(c => c, StringComparer.Ordinal).ToList();
                CmbCam.Items.Clear();
                CmbCam.Items.Add("全部相机");
                foreach (var c in cams) CmbCam.Items.Add(c);
                CmbCam.SelectedIndex = 0;

                var years = _all.Select(g => g.Year).Where(y => y.Length == 4)
                                .Distinct().OrderByDescending(y => y, StringComparer.Ordinal).ToList();
                CmbYear.Items.Clear();
                CmbYear.Items.Add("全部");
                foreach (var y in years) CmbYear.Items.Add(y);
                CmbYear.SelectedIndex = 0;

                CmbMonth.Items.Clear();
                CmbMonth.Items.Add("全部");
                for (int i = 1; i <= 12; i++) CmbMonth.Items.Add(i.ToString("D2"));
                CmbMonth.SelectedIndex = 0;

                PopulateTagFilter();
                BuildLibTree();
                ApplyFilterSettings();
                RecalcColumns(true);
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (Rows.Count > 0) ListRows.ScrollIntoView(Rows[0]);
                    if (_filtered.Count > 0) SelectOnly(_filtered[0]);

                }), DispatcherPriority.Background);
            }
            catch (FileNotFoundException ex)
            {
                TxtStatus.Text = "索引不存在：" + _root;
                AskFixLibrary();
            }
            catch (Exception ex)
            {
                TxtStatus.Text = "载入失败：" + ex.Message;
                MessageBox.Show("无法载入照片库：\r\n" + ex.Message, "照片管理器");
            }
        }

        private int _fileCount;
        private bool _offeringBuild;

        /// <summary>
        /// 索引不存在时：多半是"启动的不是配置好的那份"，或照片库换了位置。
        /// 让用户选一次正确的照片库，并写回 exe 同目录的 config.ini。
        /// </summary>
        private void AskFixLibrary()
        {
            var r = MessageBox.Show(
                "在下面这个位置没有找到照片库的索引文件：\r\n" + _root + "\r\n\r\n" +
                "· 点「是」：选择正确的照片库目录（含 _缓存 的那一层，例如 D:\\照片库）\r\n" +
                "· 点「否」：就在上面这个位置新建索引",
                "找不到照片库", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);

            if (r == MessageBoxResult.Cancel) return;
            if (r == MessageBoxResult.No) { OfferBuildIndex(); return; }

            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "选择照片库根目录（里面应有 _缓存 文件夹）" };
            if (dlg.ShowDialog(this) != true) return;

            string picked = dlg.FolderName;
            string idx = Library.IndexPath(picked);
            if (File.Exists(idx) || File.Exists(idx + ".bak"))
            {
                _root = picked;
                SaveRoot(picked);
                TxtLib.Text = _root;
                LoadData();
            }
            else if (MessageBox.Show("该文件夹里也没有索引。\r\n要在这里建立索引吗？\r\n\r\n" + picked,
                         "提示", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                _root = picked;
                SaveRoot(picked);
                TxtLib.Text = _root;
                OfferBuildIndex();
            }
        }

        /// <summary>把选定的照片库写回 exe 同目录的 config.ini，下次直接可用</summary>
        private void SaveRoot(string r)
        {
            try
            {
                string cfg = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.ini");
                File.WriteAllText(cfg, "; 照片库根目录\r\nphotoRoot=" + r + "\r\n", new System.Text.UTF8Encoding(false));
            }
            catch { }
        }

        /// <summary>索引不存在时，直接问用户要不要现在扫描建立，而不是干瞪着错误</summary>
        private async void OfferBuildIndex()
        {
            if (_offeringBuild) return;
            _offeringBuild = true;
            try
            {
                var r = MessageBox.Show(
                    "照片库里没有索引文件（可能是上次异常退出时丢失）。\r\n\r\n" +
                    "现在扫描照片库建立索引吗？\r\n" +
                    "· 文件多的话需要几分钟\r\n" +
                    "· 期间可以继续看界面，完成后自动刷新",
                    "索引不存在", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (r != MessageBoxResult.Yes) return;

                TxtStatus.Text = "正在建立索引，请稍候...";
                var prog = new Progress<string>(s => TxtStatus.Text = "建立索引：" + s);
                var res = await Task.Run(() => IndexBuilder.Build(_root, false, 320, prog, CancellationToken.None));
                ThumbCache.Clear();
                TxtStatus.Text = string.Format("索引已建立：{0} 个文件（生成缩略图 {1}），用时 {2:N1} 秒",
                    res.Total, res.ThumbsMade, res.ElapsedMs / 1000.0);
                LoadData();
            }
            catch (Exception ex)
            {
                MessageBox.Show("建立索引失败：\r\n" + ex.Message, "照片管理器");
                TxtStatus.Text = "建立索引失败：" + ex.Message;
            }
            finally { _offeringBuild = false; }
        }

        public double GridWidth => ListRows.ActualWidth;
        public double GridHeight => ListRows.ActualHeight;
        public double PreviewWidth => PreviewImage.ActualWidth;
        public double PreviewHeight => PreviewImage.ActualHeight;
        public int ColumnsNow => _columns;
        public int GroupCount => _all.Count;
        public string StatusText => TxtStatus.Text;

        private void RecalcColumns(bool force)
        {
            // XAML 初始化期间（ComboBox 默认项触发 SelectionChanged）ListRows 还没创建
            if (ListRows == null || TxtStatus == null) return;
            double w = ListRows.ActualWidth;
            if (w <= 0) w = 900;
            int cols = (int)Math.Floor(w / Math.Max(1, TileMetrics.Instance.Pitch));
            if (cols < 2) cols = 2;
            if (cols > 12) cols = 12;
            if (!force && cols == _columns) return;
            _columns = cols;
            ApplyFilter();
        }

        // ---------------- 筛选 ----------------

        private string SelCam => CmbCam.SelectedIndex > 0 ? CmbCam.SelectedItem as string : "";
        private string SelYear => CmbYear.SelectedIndex > 0 ? CmbYear.SelectedItem as string : "";
        private string SelMonth => CmbMonth.SelectedIndex > 0 ? CmbMonth.SelectedItem as string : "";
        private string SelMark => (CmbMark.SelectedItem as ComboBoxItem)?.Content as string ?? "全部";
        private string SelType => (CmbType.SelectedItem as ComboBoxItem)?.Content as string ?? "全部";
        private string SelTag => CmbTag?.SelectedItem as string ?? "全部";

        /// <summary>重建标签下拉：全部 / 无标签 / 各标签（按使用次数排序）</summary>
        private void PopulateTagFilter()
        {
            if (CmbTag == null) return;
            string keep = CmbTag.SelectedItem as string;
            CmbTag.Items.Clear();
            CmbTag.Items.Add("全部");
            CmbTag.Items.Add("无标签");
            foreach (var kv in TagStore.AllTags(_root)) CmbTag.Items.Add(kv.Key);

            int idx = 0;
            if (!string.IsNullOrEmpty(keep))
                for (int i = 0; i < CmbTag.Items.Count; i++)
                    if (string.Equals((string)CmbTag.Items[i], keep, StringComparison.OrdinalIgnoreCase)) { idx = i; break; }
            CmbTag.SelectedIndex = idx;
        }
        private string SelKey => (TxtKey.Text ?? "").Trim().ToLowerInvariant();

        private bool MatchMark(PhotoGroup g)
        {
            switch (SelMark)
            {
                case "未评分": return g.Rating == 0;
                case "≥3 星": return g.Rating >= 3;
                case "≥4 星": return g.Rating >= 4;
                case "保留": return g.Flag == "keep";
                case "淘汰": return g.Flag == "reject";
                default: return true;
            }
        }

        private void ApplyWindowSettings()
        {
            try
            {
                if (_settings.WindowWidth > 700 && _settings.WindowHeight > 400)
                {
                    Width = _settings.WindowWidth;
                    Height = _settings.WindowHeight;
                }
                if (!double.IsNaN(_settings.WindowLeft) && !double.IsNaN(_settings.WindowTop))
                {
                    Left = _settings.WindowLeft;
                    Top = _settings.WindowTop;
                }
                if (_settings.Maximized) WindowState = WindowState.Maximized;

                if (CmbThumb != null && _settings.ThumbPreset >= 0 && _settings.ThumbPreset <= 2)
                    CmbThumb.SelectedIndex = _settings.ThumbPreset;
                if (ChkAuto != null) ChkAuto.IsChecked = _settings.AutoRefresh;
                if (CmbTheme != null)
                {
                    string th = string.IsNullOrEmpty(_themeOverride) ? _settings.Theme : _themeOverride;
                    CmbTheme.SelectedIndex = string.Equals(th, ThemeManager.Anime, StringComparison.OrdinalIgnoreCase) ? 1 : 0;
                }
                ApplyThemeVisuals(string.IsNullOrEmpty(_themeOverride) ? _settings.Theme : _themeOverride);
                ApplyPreviewState(_settings.PreviewCollapsed || PreviewCollapsedForTest);
                ApplySidebarState(_settings.SidebarCollapsed);
                _themeReady = true;
            }
            catch { }
        }

        private void ApplyFilterSettings()
        {
            try
            {
                SelectComboByContent(CmbCam, _settings.Camera);
                SelectComboByContent(CmbYear, _settings.Year);
                SelectComboByContent(CmbMonth, _settings.Month);
                SelectComboByContent(CmbMark, _settings.Mark);
                SelectComboByContent(CmbType, _settings.Type);
                SelectComboByContent(CmbSort, _settings.Sort);
                SelectComboByContent(CmbTag, _settings.Tag);
                if (!string.IsNullOrEmpty(_settings.Keyword)) TxtKey.Text = _settings.Keyword;
            }
            catch { }
        }

        private static void SelectComboByContent(ComboBox cmb, string content)
        {
            if (cmb == null || string.IsNullOrEmpty(content)) return;
            for (int i = 0; i < cmb.Items.Count; i++)
            {
                string s = null;
                var item = cmb.Items[i];
                if (item is ComboBoxItem ci) s = ci.Content as string;
                else s = item as string;
                if (string.Equals(s, content, StringComparison.Ordinal)) { cmb.SelectedIndex = i; return; }
            }
        }

        private static string ComboContent(ComboBox cmb)
        {
            if (cmb == null) return "";
            if (cmb.SelectedItem is ComboBoxItem ci) return ci.Content as string ?? "";
            return cmb.SelectedItem as string ?? "";
        }

        private void SaveUiSettings()
        {
            try
            {
                _settings.Maximized = WindowState == WindowState.Maximized;
                if (WindowState == WindowState.Normal)
                {
                    _settings.WindowWidth = Width;
                    _settings.WindowHeight = Height;
                    _settings.WindowLeft = Left;
                    _settings.WindowTop = Top;
                }
                _settings.Camera = ComboContent(CmbCam);
                _settings.Year = ComboContent(CmbYear);
                _settings.Month = ComboContent(CmbMonth);
                _settings.Mark = ComboContent(CmbMark);
                _settings.Type = ComboContent(CmbType);
                _settings.Sort = ComboContent(CmbSort);
                _settings.Tag = CmbTag.SelectedItem as string ?? "";
                _settings.Keyword = TxtKey.Text ?? "";
                _settings.ThumbPreset = CmbThumb.SelectedIndex;
                _settings.AutoRefresh = ChkAuto.IsChecked == true;
                _settings.Save();
            }
            catch { }
        }

        /// <summary>找到 ListBox 内部的 ScrollViewer（用于保存/恢复滚动位置）</summary>
        private ScrollViewer FindScrollViewer(DependencyObject root)
        {
            if (root == null) return null;
            int n = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                var sv = child as ScrollViewer;
                if (sv != null) return sv;
                var found = FindScrollViewer(child);
                if (found != null) return found;
            }
            return null;
        }

        private void ApplyFilter()
        {
            string cam = SelCam, yr = SelYear, mo = SelMonth, kw = SelKey, ty = SelType, tg = SelTag;
            _filtered = _all.Where(g =>
                (string.IsNullOrEmpty(tg) || tg == "全部"
                    || (tg == "无标签" ? !g.HasTags : g.Tags.Contains(tg, StringComparer.OrdinalIgnoreCase))) &&
                (ty == "全部" || (ty == "仅视频" ? g.IsVideo : !g.IsVideo)) &&
                (string.IsNullOrEmpty(cam) || g.Camera == cam) &&
                (string.IsNullOrEmpty(yr) || g.Year == yr) &&
                (string.IsNullOrEmpty(mo) || g.Month.EndsWith("-" + mo)) &&
                (string.IsNullOrEmpty(kw) || g.Members.Any(m => m.n.ToLowerInvariant().Contains(kw))) &&
                MatchMark(g)).ToList();

            _filtered = SortGroups(_filtered, (CmbSort.SelectedItem as ComboBoxItem)?.Content as string);

            ClearSelection();
            Rows.Clear();
            foreach (var row in Library.BuildRows(_filtered, _columns)) Rows.Add(row);
            if (EmptyState != null)
                EmptyState.Visibility = Rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            UpdateStatus();
        }

        /// <summary>按用户选择的排序方式重排</summary>
        private static List<PhotoGroup> SortGroups(List<PhotoGroup> list, string mode)
        {
            switch (mode)
            {
                case "拍摄时间 旧→新":
                    return list.OrderBy(g => g.Primary?.d ?? "").ThenBy(g => g.Base, StringComparer.OrdinalIgnoreCase).ToList();
                case "文件名 A→Z":
                    return list.OrderBy(g => g.Base ?? "", StringComparer.OrdinalIgnoreCase).ToList();
                case "相机":
                    return list.OrderBy(g => g.Camera ?? "", StringComparer.OrdinalIgnoreCase)
                               .ThenByDescending(g => g.Primary?.d ?? "").ToList();
                case "文件大小 大→小":
                    return list.OrderByDescending(g => g.Primary?.s ?? 0).ToList();
                default:
                    return list.OrderByDescending(g => g.Primary?.d ?? "").ThenBy(g => g.Base, StringComparer.OrdinalIgnoreCase).ToList();
            }
        }

        /// <summary>二次元主题才显示插画与吉祥物</summary>
        private void ApplyThemeVisuals(string theme)
        {
            bool anime = string.Equals(theme, ThemeManager.Anime, StringComparison.OrdinalIgnoreCase);
            if (BgArt != null) BgArt.Visibility = anime ? Visibility.Visible : Visibility.Collapsed;
            if (MascotCard != null) MascotCard.Visibility = anime ? Visibility.Visible : Visibility.Collapsed;
        }

        private void Theme_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (CmbTheme == null || !_themeReady) return;
            string theme = CmbTheme.SelectedIndex == 1 ? ThemeManager.Anime : ThemeManager.Light;
            ThemeManager.Apply(theme);
            ApplyThemeVisuals(theme);
            _settings.Theme = theme;
            _settings.Save();
        }

        private void Thumb_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (CmbThumb == null || ListRows == null) return;
            int preset = CmbThumb.SelectedIndex < 0 ? 1 : CmbThumb.SelectedIndex;
            TileMetrics.Instance.ApplyPreset(preset);
            RecalcColumns(true);
        }

        private void Sort_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_all.Count > 0) ApplyFilter();
        }

        private void Filter_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_syncingFilter) return;
            if (_all.Count > 0) ApplyFilter();
        }

        // ---------------- 左侧文件树 ----------------

        public sealed class LibNode
        {
            public string Title { get; set; }
            public string CountText { get; set; }
            public System.Collections.Generic.List<LibNode> Children { get; set; }
                = new System.Collections.Generic.List<LibNode>();
            public string Camera { get; set; }
            public string Year { get; set; }
            public string Month { get; set; }
        }

        private void BuildLibTree()
        {
            if (TreeLib == null) return;

            var root = new LibNode
            {
                Title = "全部照片",
                CountText = _all.Count.ToString()
            };

            foreach (var camGroup in _all.GroupBy(g => string.IsNullOrEmpty(g.Camera) ? "未识别" : g.Camera)
                                          .OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var cam = new LibNode
                {
                    Title = camGroup.Key,
                    CountText = camGroup.Count().ToString(),
                    Camera = camGroup.Key == "未识别" ? null : camGroup.Key
                };

                foreach (var yearGroup in camGroup.GroupBy(g => g.Year)
                                                  .Where(g => g.Key != null && g.Key.Length == 4)
                                                  .OrderByDescending(g => g.Key, StringComparer.Ordinal))
                {
                    var year = new LibNode
                    {
                        Title = yearGroup.Key,
                        CountText = yearGroup.Count().ToString(),
                        Camera = cam.Camera,
                        Year = yearGroup.Key
                    };

                    foreach (var monthGroup in yearGroup.GroupBy(g => g.Month)
                                                        .Where(g => g.Key != null && g.Key.Length >= 7)
                                                        .OrderByDescending(g => g.Key, StringComparer.Ordinal))
                    {
                        string mm = monthGroup.Key.Substring(monthGroup.Key.Length - 2);
                        year.Children.Add(new LibNode
                        {
                            Title = mm + " 月",
                            CountText = monthGroup.Count().ToString(),
                            Camera = cam.Camera,
                            Year = yearGroup.Key,
                            Month = mm
                        });
                    }
                    cam.Children.Add(year);
                }
                root.Children.Add(cam);
            }

            TreeLib.ItemsSource = new[] { root };
            // 默认展开到相机层
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    var item = TreeLib.ItemContainerGenerator.ContainerFromItem(root) as TreeViewItem;
                    if (item != null) item.IsExpanded = true;
                }
                catch { }
            }), DispatcherPriority.Loaded);
        }

        private void TreeLib_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            var node = e.NewValue as LibNode;
            if (node == null || _all.Count == 0) return;

            _syncingFilter = true;
            try
            {
                SelectByText(CmbCam, node.Camera, "全部相机");
                SelectByText(CmbYear, node.Year, "全部");
                SelectByText(CmbMonth, node.Month, "全部");
            }
            finally
            {
                _syncingFilter = false;
            }
            ApplyFilter();
        }

        private static void SelectByText(ComboBox combo, string value, string allText)
        {
            if (combo == null) return;
            if (string.IsNullOrEmpty(value))
            {
                combo.SelectedIndex = 0;
                return;
            }
            int idx = combo.Items.IndexOf(value);
            combo.SelectedIndex = idx >= 0 ? idx : 0;
        }

        // ---------------- 批量操作 ----------------

        private LibNode _menuNode;

        /// <summary>构建批量菜单（抽出便于自检）</summary>
        private ContextMenu BuildBatchMenu()
        {
            int n = _sel.Count;
            var cm = new ContextMenu();

            var head = new MenuItem { Header = n > 0 ? string.Format("已选 {0} 项", n) : "未选中照片", IsEnabled = false };
            cm.Items.Add(head);
            cm.Items.Add(new Separator());

            var miKeep = new MenuItem { Header = "全部标记为「保留」", IsEnabled = n > 0 };
            miKeep.Click += (s, a) => ApplyFlag("keep");
            cm.Items.Add(miKeep);

            var miReject = new MenuItem { Header = "全部标记为「淘汰」", IsEnabled = n > 0 };
            miReject.Click += (s, a) => ApplyFlag("reject");
            cm.Items.Add(miReject);

            var miClear = new MenuItem { Header = "清除标记与星级", IsEnabled = n > 0 };
            miClear.Click += (s, a) => Clear_Click(s, a);
            cm.Items.Add(miClear);

            var miTag = new MenuItem { Header = "批量打标签…", IsEnabled = n > 0 };
            miTag.Click += (s, a) => EditTags();
            cm.Items.Add(miTag);

            cm.Items.Add(new Separator());

            var miExport = new MenuItem { Header = n > 0 ? "导出选中的照片…" : "导出当前筛选结果…" };
            miExport.Click += (s, a) => Export_Click(s, a);
            cm.Items.Add(miExport);

            var miCopy = new MenuItem { Header = "复制文件路径清单", IsEnabled = n > 0 };
            miCopy.Click += (s, a) => CopySelectedPaths();
            cm.Items.Add(miCopy);

            var miDelete = new MenuItem { Header = string.Format("删除选中（{0} 项）到回收站", n), IsEnabled = n > 0, Foreground = Brushes.Firebrick };
            miDelete.Click += (s, a) => DeleteSelected();
            cm.Items.Add(miDelete);

            cm.Items.Add(new Separator());
            var miUndo = new MenuItem
            {
                Header = "撤销上次移动",
                IsEnabled = _lastMove != null && _lastMove.Count > 0
            };
            miUndo.Click += (s, a) => UndoLastMove();
            cm.Items.Add(miUndo);

            var miSelAll = new MenuItem { Header = "全选当前筛选结果 (Ctrl+A)" };
            miSelAll.Click += (s, a) => SelectAllFiltered();
            cm.Items.Add(miSelAll);

            return cm;
        }

        private void Batch_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            var cm = BuildBatchMenu();
            if (btn != null) { cm.PlacementTarget = btn; cm.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom; }
            cm.IsOpen = true;
        }

        /// <summary>自检：输出批量菜单项</summary>
        public void DumpBatchMenu(string path)
        {
            try
            {
                var cm = BuildBatchMenu();
                var sb = new System.Text.StringBuilder();
                foreach (var it in cm.Items)
                {
                    if (it is MenuItem mi) sb.AppendLine((mi.IsEnabled ? "[x] " : "[ ] ") + mi.Header);
                    else sb.AppendLine("---");
                }
                File.WriteAllText(path, sb.ToString());
            }
            catch (Exception ex) { File.WriteAllText(path, "ERR " + ex); }
        }

        private void CopySelectedPaths()
        {
            if (_sel.Count == 0) return;
            try
            {
                Clipboard.SetText(string.Join(Environment.NewLine, _sel.Select(g => g.FullPath)));
                TxtStatus.Text = string.Format("已复制 {0} 条路径", _sel.Count);
            }
            catch { }
        }

        private void SelectAllFiltered()
        {
            ClearSelection();
            foreach (var g in _filtered)
            {
                if (!g.IsSelected) { g.IsSelected = true; _sel.Add(g); }
            }
            UpdateSelText();
            ShowPreview(_sel.Count > 0 ? _sel[_sel.Count - 1] : null);
        }

        // ---------------- 拖放到文件树（移动文件） ----------------

        private List<KeyValuePair<string, string>> _lastMove;   // 原路径 ← 新路径

        /// <summary>命中指针下的树节点（月节点才接受拖放）</summary>
        private TreeViewItem NodeUnder(DragEventArgs e)
        {
            var item = FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject);
            if (item == null)
            {
                var el = TreeLib.InputHitTest(e.GetPosition(TreeLib)) as DependencyObject;
                item = FindAncestor<TreeViewItem>(el);
            }
            return item;
        }

        private static bool CanAcceptDrop(LibNode node)
        {
            return node != null && !string.IsNullOrEmpty(node.Year) && !string.IsNullOrEmpty(node.Month);
        }

        private void TreeLib_DragOver(object sender, DragEventArgs e)
        {
            var item = NodeUnder(e);
            var node = item != null ? item.DataContext as LibNode : null;
            if (CanAcceptDrop(node) && e.Data.GetDataPresent("PhotoToolkit.DragGroups"))
            {
                e.Effects = DragDropEffects.Move;
                TxtStatus.Text = string.Format("移动到 {0} / {1}", node.Title, node.Camera);
            }
            else
            {
                e.Effects = DragDropEffects.None;
                TxtStatus.Text = node == null ? "" : "只能拖到「月」节点上（照片按年月归档）";
            }
            e.Handled = true;
        }

        private void TreeLib_DragLeave(object sender, DragEventArgs e)
        {
            UpdateStatus();
        }

        private void TreeLib_Drop(object sender, DragEventArgs e)
        {
            var item = NodeUnder(e);
            var node = item != null ? item.DataContext as LibNode : null;
            if (!CanAcceptDrop(node)) return;

            var raw = e.Data.GetData("PhotoToolkit.DragGroups") as string[];
            if (raw == null || raw.Length == 0) return;

            string target = FileMover.TargetFolder(_root, node.Camera, node.Year, node.Month);
            string targetRel = target.Replace(_root, "").TrimStart('\\');

            var ans = MessageBox.Show(
                string.Format("把 {0} 个文件移动到\n{1}\n\n（会立即移动磁盘上的文件，可在「批量…」里撤销一次）", raw.Length, targetRel),
                "确认移动", MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (ans != MessageBoxResult.OK) return;

            var results = FileMover.MoveTo(_root, target, raw);
            int ok = 0, skip = 0, fail = 0;
            _lastMove = new List<KeyValuePair<string, string>>();
            foreach (var r in results)
            {
                if (r.Ok) { ok++; _lastMove.Add(new KeyValuePair<string, string>(r.From, r.To)); }
                else if (r.Skipped) skip++;
                else fail++;
            }
            if (_lastMove.Count == 0) _lastMove = null;

            string msg = string.Format("已移动 {0} 个文件", ok);
            if (skip > 0) msg += string.Format("，跳过 {0} 个", skip);
            if (fail > 0) msg += string.Format("，失败 {0} 个", fail);

            e.Handled = true;
            _dragArmed = false;

            // 移动后重建索引；视图切到目标月份，并选中刚搬过去的第一个文件
            string firstRel = null;
            if (_lastMove != null && _lastMove.Count > 0)
            {
                try { firstRel = Path.GetRelativePath(_root, _lastMove[0].Value); } catch { }
            }
            AfterMoveRefresh(node, firstRel, msg);
        }

        /// <summary>移动之后：重建索引 → 切到目标月份 → 选中搬过去的第一个文件</summary>
        private void AfterMoveRefresh(LibNode node, string firstRel, string msg)
        {
            try
            {
                TxtStatus.Text = msg + "，正在更新索引…";

                // 移动会让缩略图文件名（md5 of 相对路径）变化：先清内存缓存，
                // 再给搬过去的文件补齐缩略图，避免格子变白
                ThumbCache.Clear();
                if (_lastMove != null)
                {
                    string thumbDir = Library.ThumbDir(_root);
                    System.IO.Directory.CreateDirectory(thumbDir);
                    foreach (var kv in _lastMove)
                    {
                        try
                        {
                            string rel = Path.GetRelativePath(_root, kv.Value);
                            string thumbPath = Path.Combine(thumbDir, ThumbMaker.ThumbName(rel));
                            if (File.Exists(thumbPath)) continue;
                            string ext = Path.GetExtension(kv.Value).ToLowerInvariant();
                            bool isVideo = ext == ".mov" || ext == ".mp4" || ext == ".avi" || ext == ".mkv";
                            if (isVideo) VideoThumb.Build(kv.Value, thumbPath, 320);
                            else ThumbMaker.Build(kv.Value, thumbPath, 320);
                        }
                        catch { }
                    }
                }

                var ct = System.Threading.CancellationToken.None;
                IndexBuilder.Build(_root, true, 320, new Progress<string>(s => { }), ct);

                // 切到目标月份，否则搬走的照片会从当前视图消失、预览也会空掉
                _syncingFilter = true;
                try
                {
                    SelectByText(CmbCam, node.Camera, "全部相机");
                    SelectByText(CmbYear, node.Year, "全部");
                    SelectByText(CmbMonth, node.Month, "全部");
                }
                finally { _syncingFilter = false; }

                LoadData();
                SelectByRelPath(firstRel);
                UpdateStatus(msg);
            }
            catch (Exception ex)
            {
                UpdateStatus(msg + "（索引更新失败：" + ex.Message + "）");
            }
        }

        /// <summary>诊断：定位某个文件的分组与缩略图状态</summary>
        public void DiagThumb(string outPath, string fileName)
        {
            var sb = new System.Text.StringBuilder();
            try
            {
                if (_all.Count == 0) LoadData();
                var g = _all.FirstOrDefault(x => x.Members != null &&
                          x.Members.Any(mm => string.Equals(Path.GetFileName(mm.p), fileName, StringComparison.OrdinalIgnoreCase)));
                if (g == null) { File.WriteAllText(outPath, "找不到分组: " + fileName); return; }

                sb.AppendLine("Primary.p = " + g.Primary.p);
                sb.AppendLine("Primary.t = " + g.Primary.t);
                sb.AppendLine("Root      = " + g.Root);
                sb.AppendLine("FullPath  = " + g.FullPath + "  存在=" + File.Exists(g.FullPath));
                string thumbPath = Path.Combine(g.ThumbDir ?? "", g.Primary.t ?? "");
                sb.AppendLine("缩略图路径 = " + thumbPath);
                sb.AppendLine("缩略图存在 = " + File.Exists(thumbPath));
                sb.AppendLine("缩略图有效 = " + ThumbMaker.IsValid(thumbPath));
                sb.AppendLine("计算应得名 = " + ThumbMaker.ThumbName(Path.GetRelativePath(_root, g.FullPath)));
                bool built = ThumbMaker.Build(g.FullPath, thumbPath, 240);
                bool built2 = built;
                sb.AppendLine("重新生成 = " + built2 + "   错误=" + (ThumbMaker.LastError ?? "(无)"));
                sb.AppendLine("生成后存在 = " + File.Exists(thumbPath));
                sb.AppendLine("生成后有效 = " + ThumbMaker.IsValid(thumbPath));
                sb.AppendLine("生成后大小 = " + (File.Exists(thumbPath) ? new FileInfo(thumbPath).Length : 0));
            }
            catch (Exception ex) { sb.AppendLine("ERR " + ex); }
            File.WriteAllText(outPath, sb.ToString());
        }
        /// <summary>自检：模拟一次拖放移动，检查移动后预览是否还在</summary>
        public void TestDropFlow(string outPath, string shotPath = null)
        {
            var sb = new System.Text.StringBuilder();
            try
            {
                if (_all.Count == 0) LoadData();

                // 自检不受"上次保存的筛选"影响：先清筛选，再从全部里取一张
                _syncingFilter = true;
                try
                {
                    SelectByText(CmbCam, null, "全部相机");
                    SelectByText(CmbYear, null, "全部");
                    SelectByText(CmbMonth, null, "全部");
                }
                finally { _syncingFilter = false; }
                ApplyFilter();

                var g = _filtered.FirstOrDefault();
                if (g == null) { File.WriteAllText(outPath, "没有可移动的照片（index 为空？）"); return; }

                string from = g.OpenTarget;
                string targetMonth = g.Month != null && g.Month.EndsWith("-07") ? "06" : "07";
                var node = new LibNode
                {
                    Camera = g.Camera,
                    Year = g.Year,
                    Month = targetMonth,
                    Title = targetMonth + " 月"
                };
                string target = FileMover.TargetFolder(_root, g.Camera, g.Year, targetMonth);

                sb.AppendLine("移动前: 选中 " + _sel.Count + "，预览=" + (PreviewImage.Source != null));
                var res = FileMover.MoveTo(_root, target, new[] { from });
                sb.AppendLine("移动结果: " + (res.Count(r => r.Ok) > 0 ? "成功" : "失败"));
                if (res.Count(r => r.Ok) == 0) { sb.AppendLine("原因: " + res[0].Error); File.WriteAllText(outPath, sb.ToString()); return; }

                string rel = Path.GetRelativePath(_root, res[0].To);
                sb.AppendLine("新相对路径: " + rel);
                AfterMoveRefresh(node, rel, "已移动 1 个文件");
                sb.AppendLine("移动后: 选中 " + _sel.Count + "，预览=" + (PreviewImage.Source != null));
                sb.AppendLine("筛选: " + CmbCam.SelectedItem + " / " + CmbYear.SelectedItem + " / " + CmbMonth.SelectedItem);

                // 检查缩略图是否随移动重新生成
                var g2 = _all.FirstOrDefault(x => x.Members != null &&
                          x.Members.Any(mm => string.Equals(mm.p, rel, StringComparison.OrdinalIgnoreCase)));
                if (g2 != null)
                {
                    string thumbName = g2.Primary != null ? g2.Primary.t : null;
                    string thumbPath = thumbName == null ? null : Path.Combine(PhotoToolkit.Core.Library.ThumbDir(_root), thumbName);
                    sb.AppendLine("缩略图文件名: " + thumbName);
                    sb.AppendLine("缩略图存在: " + (thumbPath != null && File.Exists(thumbPath)));
                    // 触发懒加载，并泵一下 UI 线程等待异步解码结果
                    var ignored = g2.Thumb;
                    for (int k = 0; k < 20; k++)
                    {
                        System.Threading.Thread.Sleep(150);
                        Dispatcher.Invoke(new Action(() => { }), System.Windows.Threading.DispatcherPriority.Background);
                        if (g2.Thumb != null) break;
                    }
                    sb.AppendLine("Thumb 已加载: " + (g2.Thumb != null));
                    sb.AppendLine("预览路径存在: " + File.Exists(g2.OpenTarget));
                }
                else sb.AppendLine("重载后找不到移动后的分组！");
            }
            catch (Exception ex) { sb.AppendLine("ERR " + ex); }
            File.WriteAllText(outPath, sb.ToString());

            if (shotPath != null)
            {
                try
                {
                    var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(
                        (int)Math.Ceiling(ActualWidth), (int)Math.Ceiling(ActualHeight), 96, 96,
                        PixelFormats.Pbgra32);
                    rtb.Render(this);
                    var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                    using (var fs = File.Create(shotPath)) enc.Save(fs);
                }
                catch (Exception ex) { try { File.WriteAllText(shotPath + ".err", ex.ToString()); } catch { } }
            }
        }
        /// <summary>按索引内的相对路径选中分组并滚动到可见处</summary>
        private void SelectByRelPath(string rel)
        {
            if (string.IsNullOrEmpty(rel)) return;
            var g = _all.FirstOrDefault(x => x.Members != null &&
                        x.Members.Any(m => string.Equals(m.p, rel, StringComparison.OrdinalIgnoreCase)));
            if (g == null) return;
            if (!_filtered.Contains(g))
            {
                // 目标月份的筛选把这张排除了（比如 EXIF 月份和目录月份不一致）：
                // 清掉筛选，保证搬完还能看到它，预览不会空着
                _syncingFilter = true;
                try
                {
                    SelectByText(CmbCam, null, "全部相机");
                    SelectByText(CmbYear, null, "全部");
                    SelectByText(CmbMonth, null, "全部");
                }
                finally { _syncingFilter = false; }
                ApplyFilter();
                if (!_filtered.Contains(g)) return;
            }
            SelectOnly(g);
            try
            {
                var row = Rows.FirstOrDefault(r => r.Items != null && r.Items.Contains(g));
                if (row != null) ListRows.ScrollIntoView(row);
            }
            catch { }
        }
        private void UndoLastMove()
        {
            if (_lastMove == null || _lastMove.Count == 0)
            {
                MessageBox.Show("没有可撤销的移动。", "提示");
                return;
            }
            var results = FileMover.Undo(_lastMove);
            int ok = results.Count(r => r.Ok);
            int fail = results.Count - ok;
            _lastMove = null;
            try
            {
                IndexBuilder.Build(_root, true, 320, new Progress<string>(s => { }), System.Threading.CancellationToken.None);
                LoadData();
            }
            catch { }
            MessageBox.Show(string.Format("已撤销 {0} 个文件{1}", ok, fail > 0 ? "，失败 " + fail + " 个" : ""), "撤销移动");
        }
        // ---------------- 文件树右键菜单 ----------------

        private void TreeLib_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            var item = FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject);
            if (item == null) { _menuNode = null; return; }
            item.IsSelected = true;
            _menuNode = item.DataContext as LibNode;
        }

        private static T FindAncestor<T>(DependencyObject node) where T : DependencyObject
        {
            while (node != null && !(node is T))
                node = System.Windows.Media.VisualTreeHelper.GetParent(node);
            return node as T;
        }

        /// <summary>把树节点换算成磁盘目录（相机/年/年-月）</summary>
        private string NodeFolder(LibNode node)
        {
            if (node == null) return _root;
            string path = _root;
            if (!string.IsNullOrEmpty(node.Camera)) path = System.IO.Path.Combine(path, node.Camera);
            if (!string.IsNullOrEmpty(node.Year)) path = System.IO.Path.Combine(path, node.Year);
            if (!string.IsNullOrEmpty(node.Month)) path = System.IO.Path.Combine(path, node.Year + "-" + node.Month);
            return path;
        }

        private void TreeOpenFolder_Click(object sender, RoutedEventArgs e)
        {
            string dir = NodeFolder(_menuNode);
            try
            {
                if (!System.IO.Directory.Exists(dir))
                {
                    // 可能是手工目录（如 03-选片），退回库根目录
                    dir = _root;
                }
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });
            }
            catch (Exception ex) { MessageBox.Show("打开失败：" + ex.Message, "提示"); }
        }

        private void TreeFilter_Click(object sender, RoutedEventArgs e)
        {
            var node = _menuNode;
            if (node == null) return;
            _syncingFilter = true;
            try
            {
                SelectByText(CmbCam, node.Camera, "全部相机");
                SelectByText(CmbYear, node.Year, "全部");
                SelectByText(CmbMonth, node.Month, "全部");
            }
            finally { _syncingFilter = false; }
            ApplyFilter();
            TxtStatus.Text = "已筛选：" + node.Title;
        }

        private void TreeCopyPath_Click(object sender, RoutedEventArgs e)
        {
            try { Clipboard.SetText(NodeFolder(_menuNode)); TxtStatus.Text = "已复制目录路径"; } catch { }
        }

        private void TreeExport_Click(object sender, RoutedEventArgs e)
        {
            var node = _menuNode;
            if (node == null) return;
            List<PhotoGroup> scope = _all.Where(g =>
                (string.IsNullOrEmpty(node.Camera) || string.Equals(g.Camera, node.Camera, StringComparison.Ordinal)) &&
                (string.IsNullOrEmpty(node.Year) || g.Year == node.Year) &&
                (string.IsNullOrEmpty(node.Month) || g.Month.EndsWith("-" + node.Month))).ToList();
            if (scope.Count == 0) { MessageBox.Show("这个节点下没有照片。", "提示"); return; }
            new ExportWindow(_root, scope, node.Title) { Owner = this }.ShowDialog();
        }
        // ---------------- 预览面板折叠 ----------------

        private void TogglePreview_Click(object sender, RoutedEventArgs e)
        {
            bool collapse = PreviewPanel.Visibility == Visibility.Visible;
            ApplyPreviewState(collapse);
            _settings.PreviewCollapsed = collapse;
            _settings.Save();
        }

        // ---------------- 文件树折叠 ----------------

        private void ToggleSidebar_Click(object sender, RoutedEventArgs e)
        {
            bool collapse = SidePanel.Visibility == Visibility.Visible;
            ApplySidebarState(collapse);
            _settings.SidebarCollapsed = collapse;
            _settings.Save();
        }

        /// <summary>测试用：启动时强制收起文件树</summary>
        public bool SidebarCollapsedForTest
        {
            get { return _sidebarCollapsedForTest; }
            set { _sidebarCollapsedForTest = value; if (value) ApplySidebarState(true); }
        }
        private bool _sidebarCollapsedForTest;

        private void ApplySidebarState(bool collapsed)
        {
            if (SidePanel == null) return;
            SidePanel.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
            if (SideStrip != null)
                SideStrip.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ApplyPreviewState(bool collapsed)
        {
            if (PreviewPanel == null) return;
            PreviewPanel.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
            if (PreviewStrip != null)
                PreviewStrip.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;
        }
        private void TxtKey_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_all.Count > 0) ApplyFilter();
        }

        private async void UpdateIndex_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            if (btn != null) btn.IsEnabled = false;
            var prog = new Progress<string>(s => TxtStatus.Text = s);
            try
            {
                var res = await Task.Run(() => IndexBuilder.Build(_root, true, 320, prog, CancellationToken.None));
                TxtStatus.Text = string.Format(
                    "索引已更新：{0} 个文件（复用 {1}，新增 {2}，修改 {3}，移除 {4}），缩略图 +{5}，用时 {6:N1} 秒",
                    res.Total, res.Reused, res.Added, res.Modified, res.Removed, res.ThumbsMade, res.ElapsedMs / 1000.0);
                LoadData();
            }
            catch (Exception ex)
            {
                MessageBox.Show("更新索引失败：\r\n" + ex.Message, "照片管理器");
                TxtStatus.Text = "更新索引失败：" + ex.Message;
            }
            finally
            {
                if (btn != null) btn.IsEnabled = true;
            }
        }

        /// <summary>
        /// 监视照片库目录：程序开着时往文件夹里拷/删照片，也能自动更新索引。
        /// 缓存与工具目录的变化忽略（索引写盘会触发事件，必须排除）。
        /// </summary>
        private void SetupWatcher()
        {
            try
            {
                _fsDebounce = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
                _fsDebounce.Tick += (s, e) =>
                {
                    _fsDebounce.Stop();
                    if ((DateTime.UtcNow - _lastWatcherRefresh).TotalSeconds < 8) return;   // 限流：两次刷新至少间隔 8 秒
                    RefreshIndexQuiet();
                };

                _watcher = new FileSystemWatcher(_root)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
                    InternalBufferSize = 64 * 1024
                };
                _watcher.Created += OnLibraryChanged;
                _watcher.Deleted += OnLibraryChanged;
                _watcher.Renamed += OnLibraryRenamed;
                _watcher.EnableRaisingEvents = true;
            }
            catch { }
        }

        private void OnLibraryRenamed(object sender, RenamedEventArgs e)
        {
            try
            {
                if (IsCachePath(e.FullPath) || IsCachePath(e.OldFullPath)) return;
                if (!_autoRefreshEnabled) return;
                ScheduleRefresh();
            }
            catch { }
        }

        private void OnLibraryChanged(object sender, FileSystemEventArgs e)
        {
            try
            {
                if (IsCachePath(e.FullPath)) return;
                if (!_autoRefreshEnabled) return;
                // 注意：回调运行在后台线程，这里只能碰普通字段，UI 操作必须切回 Dispatcher
                ScheduleRefresh();
            }
            catch { }
        }

        private static bool IsCachePath(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            return path.IndexOf("_缓存", StringComparison.OrdinalIgnoreCase) >= 0
                || path.IndexOf("_工具", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private void ScheduleRefresh()
        {
            if (_fsDebounce == null) return;
            if (!_autoRefreshEnabled) return;
            if (Dispatcher == null || Dispatcher.HasShutdownStarted) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    if (!_autoRefreshEnabled) return;
                    _fsDebounce.Stop();
                    _fsDebounce.Start();
                }
                catch { }
            }));
        }

        /// <summary>外部变更触发的静默刷新：只在真的有变化时重载界面</summary>
        private async void RefreshIndexQuiet()
        {
            if (_autoCheckRunning) return;
            _autoCheckRunning = true;
            try
            {
                var res = await Task.Run(() => IndexBuilder.Build(_root, true, 320, null, CancellationToken.None));
                if (res.Added + res.Modified + res.Removed > 0)
                {
                    ReloadPreservingView();
                    TxtStatus.Text = string.Format("检测到文件夹变化，索引已更新：新增 {0}，修改 {1}，移除 {2}",
                        res.Added, res.Modified, res.Removed);
                }
            }
            catch (Exception exRefresh)
            {
                TxtStatus.Text = "自动更新索引失败：" + exRefresh.Message;
            }
            finally
            {
                _autoCheckRunning = false;
                _lastWatcherRefresh = DateTime.UtcNow;
            }
        }

        /// <summary>重新载入数据，但保留滚动位置与当前选中项（自动刷新时用，避免打乱浏览）</summary>
        private void ReloadPreservingView()
        {
            double offset = 0;
            if (_scroll == null) _scroll = FindScrollViewer(ListRows);
            if (_scroll != null) offset = _scroll.VerticalOffset;
            string keep = _sel.Count > 0 ? _sel[_sel.Count - 1].Key : null;

            _suppressAutoSelect = (keep != null || offset > 0);
            LoadData();

            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_scroll == null) _scroll = FindScrollViewer(ListRows);
                if (keep != null)
                {
                    var g = _filtered.FirstOrDefault(x => string.Equals(x.Key, keep, StringComparison.OrdinalIgnoreCase));
                    if (g != null) SelectOnly(g);
                }
                if (_scroll != null && offset > 0) _scroll.ScrollToVerticalOffset(offset);
            }), DispatcherPriority.Background);
        }

        /// <summary>打开时后台跑一次增量索引检查，发现变化自动刷新</summary>
        private async void MaybeAutoCheck()
        {
            if (!_autoCheckEnabled || _autoCheckRunning) return;
            _autoCheckRunning = true;
            try
            {
                var res = await Task.Run(() => IndexBuilder.Build(_root, true, 320, null, CancellationToken.None));
                if (res.Added + res.Modified + res.Removed > 0)
                {
                    ReloadPreservingView();
                    TxtStatus.Text = string.Format("索引已自动更新：新增 {0}，修改 {1}，移除 {2}（{3:N1} 秒）",
                        res.Added, res.Modified, res.Removed, res.ElapsedMs / 1000.0);
                }
                else
                {
                    TxtStatus.Text = string.Format("索引已是最新：{0} 个文件（检查用时 {1:N1} 秒）",
                        res.Total, res.ElapsedMs / 1000.0);
                }
            }
            catch (Exception ex)
            {
                TxtStatus.Text = "自动检查索引失败：" + ex.Message;
            }
            finally { _autoCheckRunning = false; }
        }

        private void Backup_Click(object sender, RoutedEventArgs e)
        {
            var w = new BackupWindow(_root) { Owner = this };
            w.ShowDialog();
        }

        private void Tag_Click(object sender, RoutedEventArgs e) => EditTags();

        private void EditTags()
        {
            if (_sel.Count == 0) { MessageBox.Show("先选中要打标签的照片。", "提示"); return; }
            var w = new TagWindow(_root, _sel.ToList()) { Owner = this };
            w.ShowDialog();
            if (w.Changed)
            {
                PopulateTagFilter();
                ApplyFilter();
                UpdateStatus("标签已更新");
            }
        }

        private void Export_Click(object sender, RoutedEventArgs e)
        {
            var scope = _sel.Count > 0 ? _sel.ToList() : _filtered.ToList();
            if (scope.Count == 0) { MessageBox.Show("当前没有可导出的照片。", "提示"); return; }
            string scopeText = _sel.Count > 0 ? "选中的照片" : "当前筛选结果";
            new ExportWindow(_root, scope, scopeText) { Owner = this }.ShowDialog();
        }

        private void Health_Click(object sender, RoutedEventArgs e)
        {
            new HealthWindow(_root) { Owner = this }.ShowDialog();
        }

        private void Import_Click(object sender, RoutedEventArgs e)
        {
            var w = new ImportWindow(_root) { Owner = this };
            w.ShowDialog();
            if (w.ImportedSomething)
            {
                LoadData();
                TxtStatus.Text = "导入完成，已重新载入照片库";
            }
        }

        private void Reset_Click(object sender, RoutedEventArgs e)
        {
            if (CmbCam.Items.Count > 0) CmbCam.SelectedIndex = 0;
            if (CmbYear.Items.Count > 0) CmbYear.SelectedIndex = 0;
            if (CmbMonth.Items.Count > 0) CmbMonth.SelectedIndex = 0;
            if (CmbMark.Items.Count > 0) CmbMark.SelectedIndex = 0;
            TxtKey.Text = "";
            ApplyFilter();
        }

        // ---------------- 选择 ----------------

        private static PhotoGroup GroupOf(object sender)
        {
            var fe = sender as FrameworkElement;
            return fe?.DataContext as PhotoGroup;
        }

        private void ClearSelection()
        {
            foreach (var g in _sel) g.IsSelected = false;
            _sel.Clear();
            UpdateSelText();
        }

        private void SelectOnly(PhotoGroup g)
        {
            ClearSelection();
            if (g == null) return;
            g.IsSelected = true;
            _sel.Add(g);
            UpdateSelText();
            ShowPreview(g);
        }

        private void ToggleSelect(PhotoGroup g)
        {
            if (g == null) return;
            if (g.IsSelected) { g.IsSelected = false; _sel.Remove(g); }
            else { g.IsSelected = true; _sel.Add(g); }
            UpdateSelText();
            ShowPreview(g);
        }

        private void SelectRangeTo(PhotoGroup g)
        {
            if (g == null) return;
            if (_sel.Count == 0) { SelectOnly(g); return; }
            int a = _filtered.IndexOf(_sel[_sel.Count - 1]);
            int b = _filtered.IndexOf(g);
            if (a < 0 || b < 0) { SelectOnly(g); return; }
            int lo = Math.Min(a, b), hi = Math.Max(a, b);
            for (int i = lo; i <= hi; i++)
            {
                var it = _filtered[i];
                if (!it.IsSelected) { it.IsSelected = true; _sel.Add(it); }
            }
            UpdateSelText();
            ShowPreview(g);
        }

        private void UpdateSelText()
        {
            TxtSel.Text = _sel.Count == 0 ? "" : string.Format("已选 {0} 项", _sel.Count);
        }

        private void MoveSelection(int delta)
        {
            if (_filtered.Count == 0) return;
            int idx = _sel.Count > 0 ? _filtered.IndexOf(_sel[_sel.Count - 1]) : -1;
            idx = Math.Max(0, Math.Min(_filtered.Count - 1, idx + delta));
            var g = _filtered[idx];
            SelectOnly(g);
            ScrollToGroup(g);
        }

        private void ScrollToGroup(PhotoGroup g)
        {
            foreach (var row in Rows)
            {
                if (row.Items.Contains(g))
                {
                    ListRows.ScrollIntoView(row);
                    return;
                }
            }
        }

        // ---------------- 预览 ----------------

        private void StopPlayback()
        {
            try
            {
                if (Player != null)
                {
                    Player.Stop();
                    Player.Source = null;
                    Player.Visibility = Visibility.Collapsed;
                }
            }
            catch { }
        }

        private bool _previewMissing;

        private void ShowPreview(PhotoGroup g)
        {
            if (g == null) return;
            _previewMissing = false;
            StopPlayback();
            try
            {
                bool isVideo = g.Primary != null && g.Primary.k == "video";
                if (BtnPlay != null) BtnPlay.Visibility = isVideo ? Visibility.Visible : Visibility.Collapsed;
                string path = isVideo
                    ? Path.Combine(g.ThumbDir ?? "", g.Primary.t ?? "")
                    : g.OpenTarget;
                if (File.Exists(path))
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                    bmp.DecodePixelWidth = 900;
                    bmp.UriSource = new Uri(path, UriKind.Absolute);
                    bmp.EndInit();
                    bmp.Freeze();
                    if (g.Angle != 0)
                    {
                        var tb = new TransformedBitmap(bmp, new RotateTransform(g.Angle));
                        tb.Freeze();
                        PreviewImage.Source = tb;
                    }
                    else PreviewImage.Source = bmp;
                }
                else
                {
                    PreviewImage.Source = null;
                    _previewMissing = true;
                }

                var pi = g.Primary;
                var sb = new System.Text.StringBuilder();
                if (TxtTitle != null) TxtTitle.Text = g.Label;
                sb.AppendLine("相机   " + pi.c);
                if (!string.IsNullOrEmpty(pi.md)) sb.AppendLine("机身   " + pi.md);
                sb.AppendLine("拍摄   " + pi.d.Replace('T', ' '));
                sb.AppendLine("星级   " + g.Stars);
                sb.AppendLine("标记   " + (string.IsNullOrEmpty(g.FlagText) ? "（未标记）" : g.FlagText));
                sb.AppendLine("大小   " + FormatSize(pi.s));
                if (isVideo) sb.AppendLine("类型   视频（点「▶ 播放」或按空格播放）");
                sb.AppendLine("标签   " + (g.HasTags ? g.TagsText : "（无）"));
                if (g.IsGroup) sb.AppendLine("文件   " + string.Join(" / ", g.Members.Select(m => Path.GetExtension(m.n).TrimStart('.').ToUpperInvariant())));
                sb.AppendLine();
                sb.Append(g.Dir);
                if (_previewMissing) sb.AppendLine().AppendLine("⚠ 原图文件不存在（可能已被移动或删除）");
                TxtInfo.Text = sb.ToString();
            }
            catch { }
        }

        private void Play_Click(object sender, RoutedEventArgs e) => TogglePlayback();

        private void Player_MediaEnded(object sender, RoutedEventArgs e)
        {
            try { Player.Stop(); Player.Visibility = Visibility.Collapsed; } catch { }
        }

        private void TogglePlayback()
        {
            if (_sel.Count == 0) return;
            var g = _sel[_sel.Count - 1];
            if (g.Primary == null || !g.IsVideo) return;

            try
            {
                if (Player.Visibility == Visibility.Visible)
                {
                    Player.Stop();
                    Player.Visibility = Visibility.Collapsed;
                    return;
                }
                string path = g.FullPath;
                if (!File.Exists(path)) { MessageBox.Show("文件不存在：\r\n" + path, "提示"); return; }
                Player.Source = new Uri(path, UriKind.Absolute);
                Player.Visibility = Visibility.Visible;
                Player.Play();
            }
            catch (Exception ex) { MessageBox.Show("播放失败：\r\n" + ex.Message, "提示"); }
        }

        private void PreviewFit_Click(object sender, RoutedEventArgs e) => SetPreviewFit(true);

        private void PreviewActual_Click(object sender, RoutedEventArgs e) => SetPreviewFit(false);

        private void SetPreviewFit(bool fit)
        {
            _previewFit = fit;
            PreviewScroll.HorizontalScrollBarVisibility = fit ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
            PreviewScroll.VerticalScrollBarVisibility = fit ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
            PreviewImage.Stretch = fit ? Stretch.Uniform : Stretch.None;
            PreviewImage.HorizontalAlignment = fit ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
            PreviewImage.VerticalAlignment = fit ? VerticalAlignment.Stretch : VerticalAlignment.Top;
            if (!fit && PreviewImage.Source is System.Windows.Media.Imaging.BitmapSource bs)
            {
                PreviewImage.Width = bs.PixelWidth;
                PreviewImage.Height = bs.PixelHeight;
            }
            else
            {
                PreviewImage.Width = double.NaN;
                PreviewImage.Height = double.NaN;
            }
        }

        private static string FormatSize(long b)
        {
            if (b >= 1024L * 1024 * 1024) return (b / 1024.0 / 1024 / 1024).ToString("N2") + " GB";
            if (b >= 1024 * 1024) return (b / 1024.0 / 1024).ToString("N1") + " MB";
            if (b >= 1024) return (b / 1024.0).ToString("N0") + " KB";
            return b + " B";
        }

        // ---------------- 打分与标记 ----------------

        private void Rate_Click(object sender, RoutedEventArgs e)
        {
            int v = 0;
            int.TryParse((sender as FrameworkElement)?.Tag as string, out v);
            ApplyRating(v);
        }

        private void Keep_Click(object sender, RoutedEventArgs e) => ApplyFlag("keep");
        private void Reject_Click(object sender, RoutedEventArgs e) => ApplyFlag("reject");
        private void Clear_Click(object sender, RoutedEventArgs e)
        {
            foreach (var g in _sel) { g.Rating = 0; g.Flag = ""; }
            MarkDirty();
        }

        private void ApplyRating(int v)
        {
            if (_sel.Count == 0) return;
            var before = _sel.Select(g => new { g, r = g.Rating }).ToList();
            foreach (var g in _sel) g.Rating = v;
            PushUndo(() => { foreach (var b in before) b.g.Rating = b.r; MarkDirty(); });
            MarkDirty();
        }

        private void ApplyFlag(string f)
        {
            if (_sel.Count == 0) return;
            var before = _sel.Select(g => new { g, f = g.Flag }).ToList();
            foreach (var g in _sel) g.Flag = f;
            PushUndo(() => { foreach (var b in before) b.g.Flag = b.f; MarkDirty(); });
            MarkDirty();
        }

        private void PushUndo(Action undoAction)
        {
            _undo.Add(undoAction);
            if (_undo.Count > 50) _undo.RemoveAt(0);
        }

        private void UndoLast()
        {
            if (_undo.Count == 0) { UpdateStatus("没有可撤销的操作"); return; }
            var a = _undo[_undo.Count - 1];
            _undo.RemoveAt(_undo.Count - 1);
            try { a(); UpdateStatus("已撤销上一步标记/评分"); }
            catch (Exception ex) { UpdateStatus("撤销失败：" + ex.Message); }
        }

        private void Undo_Click(object sender, RoutedEventArgs e) => UndoLast();

        private void MarkDirty()
        {
            _marksDirty = true;
            _saveTimer.Stop();
            _saveTimer.Start();
        }

        private void SaveMarks()
        {
            if (!_marksDirty) return;
            try
            {
                MarksStore.Save(_root, _all);
                _marksDirty = false;
                UpdateStatus();
            }
            catch (Exception ex)
            {
                TxtStatus.Text = "保存标记失败：" + ex.Message;
            }
        }

        // ---------------- 删除 ----------------

        private void Open_Click(object sender, RoutedEventArgs e)
        {
            if (_sel.Count == 0) { MessageBox.Show("先选中一张照片。", "提示"); return; }
            OpenGroup(_sel[_sel.Count - 1]);
        }

        private void Delete_Click(object sender, RoutedEventArgs e) => DeleteSelected();

        private void DeleteSelected()
        {
            if (_sel.Count == 0) { MessageBox.Show("先选中要删除的照片。", "提示"); return; }
            var files = _sel.SelectMany(g => g.Members.Select(m => Path.Combine(_root, m.p)))
                            .Where(File.Exists).ToList();
            if (files.Count == 0) { MessageBox.Show("文件已不存在。", "提示"); return; }

            if (MessageBox.Show(string.Format("把选中的 {0} 张照片（共 {1} 个文件）移到回收站？\r\n可以从回收站还原。",
                    _sel.Count, files.Count), "确认删除", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;

            var toRemove = _sel.ToList();
            bool ok = RecycleBin.Delete(files, new System.Windows.Interop.WindowInteropHelper(this).Handle);

            var rels = toRemove.SelectMany(g => g.Members.Select(m => m.p)).ToList();
            try { Library.RemoveFromIndex(_root, rels); } catch { }

            foreach (var g in toRemove)
            {
                _all.Remove(g);
                _filtered.Remove(g);
            }
            foreach (var f in toRemove.SelectMany(g => g.Members)) _fileCount--;
            _filtered = SortGroups(_filtered, (CmbSort.SelectedItem as ComboBoxItem)?.Content as string);

            ClearSelection();
            Rows.Clear();
            foreach (var row in Library.BuildRows(_filtered, _columns)) Rows.Add(row);
            if (EmptyState != null)
                EmptyState.Visibility = Rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            SaveMarks();
            UpdateStatus(ok ? "已移入回收站：" + toRemove.Count + " 张" : "部分文件未能删除，请检查");
        }

        // ---------------- 状态 ----------------

        private void UpdateStatus(string extra = null)
        {
            long ws = 0;
            try { ws = Process.GetCurrentProcess().WorkingSet64 / (1024 * 1024); } catch { }
            string head = extra == null ? "" : (extra + " · ");
            TxtStatus.Text = string.Format(
                "{0}共 {1} 组 / {2} 个文件 · 显示 {3} 组",
                head, _all.Count, _fileCount, _filtered.Count);
            if (TxtCache != null)
                TxtCache.Text = string.Format("载入 {0} ms · 缩略图缓存 {1} · 内存 {2} MB", _loadMs, ThumbCache.Count, ws);
        }

        // ---------------- 交互：点选 / 拖拽 / 打开 ----------------

        private void Tile_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            var g = GroupOf(sender);
            if (g == null) return;

            if (e.ClickCount == 2)
            {
                _dragArmed = false;
                OpenGroup(g);
                return;
            }

            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            if (ctrl) ToggleSelect(g);
            else if (shift) SelectRangeTo(g);
            else SelectOnly(g);

            _dragStart = e.GetPosition(this);
            _dragArmed = true;
            e.Handled = false;
        }

        private void Tile_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_dragArmed || e.LeftButton != MouseButtonState.Pressed) return;
            var pos = e.GetPosition(this);
            if (Math.Abs(pos.X - _dragStart.X) < 10 && Math.Abs(pos.Y - _dragStart.Y) < 10) return;
            _dragArmed = false;

            var g = GroupOf(sender);
            if (g == null) return;

            // 拖的是已选中的一张 -> 拖出所有选中项；否则拖出这一张
            var dragGroups = (g.IsSelected && _sel.Count > 0) ? _sel.ToList() : new List<PhotoGroup> { g };

            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            var files = new List<string>();
            foreach (var grp in dragGroups)
            {
                if (grp == null) continue;
                if (shift)
                {
                    foreach (var mem in grp.Members)
                    {
                        string f = Path.Combine(_root, mem.p);
                        if (File.Exists(f)) files.Add(f);
                    }
                }
                else if (File.Exists(grp.OpenTarget)) files.Add(grp.OpenTarget);
            }

            if (files.Count == 0) return;

            // 整组文件（RAW+JPG 一起搬），供内部树节点使用
            var whole = new List<string>();
            foreach (var grp in dragGroups)
            {
                if (grp == null) continue;
                foreach (var mem in grp.Members)
                {
                    string f = Path.Combine(_root, mem.p);
                    if (File.Exists(f)) whole.Add(f);
                }
            }

            var data = new DataObject();
            data.SetData(DataFormats.FileDrop, files.ToArray());
            if (whole.Count > 0) data.SetData("PhotoToolkit.DragGroups", whole.ToArray());
            DragDrop.DoDragDrop((DependencyObject)sender, data, DragDropEffects.Copy | DragDropEffects.Move);
            UpdateStatus("已拖出 " + files.Count + " 个文件");
        }

        private void LogOpen(string msg)
        {
            try
            {
                string dir = Path.Combine(_root, "_缓存");
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "open.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + msg + "\r\n",
                    new System.Text.UTF8Encoding(false));
            }
            catch { }
        }

        /// <summary>在资源管理器中选中该照片</summary>
        private void RevealGroup(PhotoGroup g)
        {
            if (g == null) return;
            string err;
            if (!FileLauncher.RevealInExplorer(g.OpenTarget, out err))
                MessageBox.Show("无法打开所在文件夹：\r\n" + err, "提示");
        }

        private void Reveal_Click(object sender, RoutedEventArgs e)
        {
            if (_sel.Count == 0) { MessageBox.Show("先选中一张照片。", "提示"); return; }
            RevealGroup(_sel[_sel.Count - 1]);
        }

        private void Tile_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            // 右键点到未选中的项时，先把它设为当前选中，符合直觉
            var g = GroupOf(sender);
            if (g != null && !g.IsSelected) SelectOnly(g);
        }

        /// <summary>从右键菜单反查所属照片</summary>
        private static PhotoGroup GroupFromMenu(object sender)
        {
            var mi = sender as MenuItem;
            if (mi == null) return null;
            var cm = mi.Parent as ContextMenu;
            if (cm == null) return null;
            var fe = cm.PlacementTarget as FrameworkElement;
            return fe?.DataContext as PhotoGroup;
        }

        private void MenuOpen_Click(object sender, RoutedEventArgs e)
        {
            var g = GroupFromMenu(sender);
            if (g != null) OpenGroup(g);
        }

        private void MenuReveal_Click(object sender, RoutedEventArgs e)
        {
            var g = GroupFromMenu(sender);
            if (g != null) RevealGroup(g);
        }

        private void MenuRate_Click(object sender, RoutedEventArgs e)
        {
            var mi = sender as MenuItem;
            int v = 0;
            if (mi != null) int.TryParse(mi.Tag as string, out v);
            var g = GroupFromMenu(sender);
            if (g != null && !g.IsSelected) SelectOnly(g);
            ApplyRating(v);
        }

        private void MenuKeep_Click(object sender, RoutedEventArgs e) { ApplyFlag("keep"); }
        private void MenuReject_Click(object sender, RoutedEventArgs e) { ApplyFlag("reject"); }
        private void MenuClear_Click(object sender, RoutedEventArgs e)
        {
            foreach (var g in _sel) { g.Rating = 0; g.Flag = ""; }
            MarkDirty();
        }

        private void MenuDelete_Click(object sender, RoutedEventArgs e) { DeleteSelected(); }

        private void OpenGroup(PhotoGroup g)
        {
            if (g == null) return;
            string target = g.OpenTarget;
            LogOpen("双击打开: " + target + "  存在=" + File.Exists(target));
            string err;
            if (FileLauncher.Open(target, out err))
            {
                LogOpen("打开成功");
                return;
            }
            LogOpen("打开失败: " + err);
            MessageBox.Show("无法打开文件：\r\n" + target + "\r\n\r\n" + err, "提示");
        }

        // ---------------- 键盘 ----------------

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (Keyboard.FocusedElement is TextBox) return;

            switch (e.Key)
            {
                case Key.D1: case Key.NumPad1: ApplyRating(1); e.Handled = true; break;
                case Key.D2: case Key.NumPad2: ApplyRating(2); e.Handled = true; break;
                case Key.D3: case Key.NumPad3: ApplyRating(3); e.Handled = true; break;
                case Key.D4: case Key.NumPad4: ApplyRating(4); e.Handled = true; break;
                case Key.D5: case Key.NumPad5: ApplyRating(5); e.Handled = true; break;
                case Key.D0: case Key.NumPad0: ApplyRating(0); e.Handled = true; break;
                case Key.X: ApplyFlag("reject"); e.Handled = true; break;
                case Key.P: ApplyFlag("keep"); e.Handled = true; break;
                case Key.U: foreach (var g in _sel) { g.Rating = 0; g.Flag = ""; } MarkDirty(); e.Handled = true; break;
                case Key.Delete: DeleteSelected(); e.Handled = true; break;
                case Key.Left: MoveSelection(-1); e.Handled = true; break;
                case Key.Right: MoveSelection(1); e.Handled = true; break;
                case Key.PageUp: MoveSelection(-Math.Max(1, _columns * 3)); e.Handled = true; break;
                case Key.PageDown: MoveSelection(Math.Max(1, _columns * 3)); e.Handled = true; break;
                case Key.Home: if (_filtered.Count > 0) { SelectOnly(_filtered[0]); ScrollToGroup(_filtered[0]); } e.Handled = true; break;
                case Key.End: if (_filtered.Count > 0) { var last = _filtered[_filtered.Count - 1]; SelectOnly(last); ScrollToGroup(last); } e.Handled = true; break;
                case Key.Z:
                    if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) { UndoLast(); e.Handled = true; }
                    break;
                case Key.A:
                    if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
                    {
                        ClearSelection();
                        foreach (var g in _filtered) { g.IsSelected = true; _sel.Add(g); }
                        UpdateSelText();
                        e.Handled = true;
                    }
                    break;
                case Key.Escape: ClearSelection(); e.Handled = true; break;
                case Key.Enter: if (_sel.Count > 0) OpenGroup(_sel[_sel.Count - 1]); e.Handled = true; break;
                case Key.Space: TogglePlayback(); e.Handled = true; break;
                case Key.T: EditTags(); e.Handled = true; break;
                case Key.O:
                    if ((Keyboard.Modifiers & ModifierKeys.Control) != 0 && _sel.Count > 0)
                    { RevealGroup(_sel[_sel.Count - 1]); e.Handled = true; }
                    break;
            }
        }
    }
}
