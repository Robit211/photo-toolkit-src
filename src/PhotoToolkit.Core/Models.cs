using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows.Media;

namespace PhotoToolkit.Core
{
    /// <summary>索引里的单个文件条目（与 PowerShell 版 index.json 完全兼容）</summary>
    public class IndexItem
    {
        public string p { get; set; }   // 相对路径
        public string n { get; set; }   // 文件名
        public long s { get; set; }     // 字节数
        public string m { get; set; }   // 文件修改时间（增量比对用）
        public string c { get; set; }   // 相机目录
        public string d { get; set; }   // 拍摄时间 yyyy-MM-ddTHH:mm:ss
        public string md { get; set; }  // 机身型号
        public string t { get; set; }   // 缩略图文件名
        public int o { get; set; } = 1; // EXIF Orientation
        public string k { get; set; }   // photo / video
    }

    public class IndexDoc
    {
        public string root { get; set; }
        public int count { get; set; }
        public int thumbSize { get; set; }
        public List<IndexItem> items { get; set; }
    }

    /// <summary>marks.json 里的单条标记</summary>
    public class MarkInfo
    {
        public int r { get; set; }
        public string f { get; set; }
    }

    /// <summary>一张照片（可能包含 JPG+NEF 多个文件）</summary>
    public class PhotoGroup : INotifyPropertyChanged
    {
        public string Key { get; set; }
        public string Dir { get; set; }
        public string Base { get; set; }
        public List<IndexItem> Members { get; set; } = new List<IndexItem>();
        public IndexItem Primary { get; set; }
        public string Root { get; set; }
        public string ThumbDir { get; set; }

        private int _rating;
        private string _flag = "";
        private bool _selected;

        /// <summary>界面上是否被选中（与 ListBox 选择无关，网格自己管理）</summary>
        public bool IsSelected
        {
            get => _selected;
            set { if (_selected == value) return; _selected = value; Raise(nameof(IsSelected)); }
        }

        public int Rating
        {
            get => _rating;
            set { if (_rating == value) return; _rating = value; Raise(nameof(Rating)); Raise(nameof(Stars)); }
        }

        public string Flag
        {
            get => _flag;
            set
            {
                value = value ?? "";
                if (_flag == value) return;
                _flag = value;
                Raise(nameof(Flag)); Raise(nameof(FlagBrush)); Raise(nameof(FlagText)); Raise(nameof(FlagVisible));
            }
        }

        public string Camera => Primary?.c ?? "";
        public string Month => (Primary?.d ?? "").Length >= 7 ? Primary.d.Substring(0, 7) : "";
        public string Year => Month.Length >= 4 ? Month.Substring(0, 4) : "";
        private readonly List<string> _tags = new List<string>();
        public List<string> Tags => _tags;
        public bool HasTags => _tags.Count > 0;
        public string TagsText => _tags.Count == 0 ? "" : string.Join(" ", _tags.Select(t => "#" + t));
        public string TagsShort => _tags.Count == 0 ? "" : string.Join(" ", _tags.Take(2).Select(t => "#" + t))
                                                    + (_tags.Count > 2 ? " +" + (_tags.Count - 2) : "");

        /// <summary>替换标签集合（notify=true 时刷新界面绑定）</summary>
        public void SetTags(IEnumerable<string> tags, bool notify = true)
        {
            _tags.Clear();
            if (tags != null)
                foreach (var t in tags)
                {
                    string v = (t ?? "").Trim().TrimStart('#').Trim();
                    if (v.Length > 0 && !_tags.Contains(v, StringComparer.OrdinalIgnoreCase)) _tags.Add(v);
                }
            if (notify) { Raise(nameof(TagsText)); Raise(nameof(TagsShort)); Raise(nameof(HasTags)); }
        }

        public void AddTag(string tag)
        {
            string v = (tag ?? "").Trim().TrimStart('#').Trim();
            if (v.Length == 0 || _tags.Contains(v, StringComparer.OrdinalIgnoreCase)) return;
            _tags.Add(v);
            Raise(nameof(TagsText)); Raise(nameof(TagsShort)); Raise(nameof(HasTags));
        }

        public bool RemoveTag(string tag)
        {
            int i = _tags.FindIndex(t => string.Equals(t, tag, StringComparison.OrdinalIgnoreCase));
            if (i < 0) return false;
            _tags.RemoveAt(i);
            Raise(nameof(TagsText)); Raise(nameof(TagsShort)); Raise(nameof(HasTags));
            return true;
        }

        public bool IsGroup => Members.Count > 1;
        public bool IsVideo => Primary != null && string.Equals(Primary.k, "video", StringComparison.OrdinalIgnoreCase);
        public string Label => IsGroup ? Base : Primary.n;
        public string TagText => IsVideo ? "视频" : (IsGroup ? "RAW+JPG" : "");
        public bool TagVisible => IsVideo || IsGroup;
        public string Stars => new string('★', Rating) + new string('☆', 5 - Rating);

        public int Angle => Primary == null ? 0 :
            (Primary.o == 6 ? 90 : (Primary.o == 8 ? 270 : (Primary.o == 3 ? 180 : 0)));

        public Brush FlagBrush
        {
            get
            {
                if (Flag == "keep") return Brushes.SeaGreen;
                if (Flag == "reject") return Brushes.Firebrick;
                return Brushes.Transparent;
            }
        }
        public string FlagText => Flag == "keep" ? "保留" : (Flag == "reject" ? "淘汰" : "");
        public bool FlagVisible => !string.IsNullOrEmpty(FlagText);

        public string FullPath => Path.Combine(Root ?? "", Primary?.p ?? "");
        public string OpenTarget
        {
            get
            {
                foreach (var m in Members)
                {
                    string e = Path.GetExtension(m.n).ToLowerInvariant();
                    if (e == ".jpg" || e == ".jpeg" || e == ".png" || e == ".bmp" || e == ".tif" || e == ".tiff")
                        return Path.Combine(Root ?? "", m.p);
                }
                return FullPath;
            }
        }

        private ImageSource _thumb;
        private bool _loading;
        private bool _failed;

        /// <summary>懒加载缩略图：绑定访问时才解码，虚拟化下只有可见项会触发</summary>
        public ImageSource Thumb
        {
            get
            {
                if (_thumb != null || _loading) return _thumb;

                // 之前失败过：如果缩略图文件此刻已经存在（例如刚搬完照片、索引刚补上），
                // 就清掉失败标记重试一次，否则会永久显示白块
                if (_failed)
                {
                    bool nowExists = Primary != null && !string.IsNullOrEmpty(Primary.t)
                                     && File.Exists(Path.Combine(ThumbDir ?? "", Primary.t));
                    if (!nowExists) return _thumb;
                    _failed = false;
                    Raise(nameof(ThumbFailed));
                }

                if (Primary == null || string.IsNullOrEmpty(Primary.t)) { _failed = true; return null; }
                _loading = true;
                string path = Path.Combine(ThumbDir, Primary.t);
                int angle = Angle;
                var disp = System.Windows.Application.Current?.Dispatcher;
                System.Threading.Tasks.Task.Run(() =>
                {
                    ImageSource img = null;
                    try
                    {
                        // 缩略图损坏或缺失时，用原图现场重建，避免留下白块
                        if (!ThumbMaker.IsValid(path) && !string.IsNullOrEmpty(FullPath) && File.Exists(FullPath))
                            ThumbMaker.Build(FullPath, path, 240);
                        img = ThumbCache.Load(path, 240, angle);
                    }
                    catch { }
                    if (disp != null)
                        disp.BeginInvoke(new Action(() =>
                        {
                            _thumb = img;
                            _loading = false;
                            if (img == null) _failed = true;
                            Raise(nameof(Thumb));
                            Raise(nameof(ThumbFailed));
                        }));
                });
                return null;
            }
        }

        /// <summary>缩略图是否加载失败（界面据此显示"无缩略图"提示，而不是白块）</summary>
        public bool ThumbFailed { get { return _failed && _thumb == null; } }

        public event PropertyChangedEventHandler PropertyChanged;
        private void Raise(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }

    /// <summary>一行（虚拟化单位）：横向排列若干 PhotoGroup</summary>
    public class RowVm
    {
        public List<PhotoGroup> Items { get; set; } = new List<PhotoGroup>();
    }
}
