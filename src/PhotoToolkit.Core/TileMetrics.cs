using System;
using System.ComponentModel;

namespace PhotoToolkit.Core
{
    /// <summary>
    /// 瓦片尺寸的共享状态：XAML 模板通过 {x:Static} 绑定到这里，
    /// 切换缩略图尺寸时只需改这里，所有瓦片自动重排。
    /// </summary>
    public class TileMetrics : INotifyPropertyChanged
    {
        public static TileMetrics Instance { get; } = new TileMetrics();

        private int _w = 166;
        private int _h = 224;

        public int TileWidth
        {
            get => _w;
            set { if (_w == value) return; _w = value; Raise(nameof(TileWidth)); }
        }

        public int TileHeight
        {
            get => _h;
            set { if (_h == value) return; _h = value; Raise(nameof(TileHeight)); Raise(nameof(ImageHeight)); }
        }

        /// <summary>缩略图区域高度 = 瓦片高 - 底部信息条 60</summary>
        public int ImageHeight => _h - 78;

        /// <summary>设置一档尺寸：0 小 / 1 中 / 2 大</summary>
        public void ApplyPreset(int preset)
        {
            switch (preset)
            {
                case 0: TileWidth = 130; TileHeight = 186; break;
                case 2: TileWidth = 210; TileHeight = 270; break;
                default: TileWidth = 166; TileHeight = 224; break;
            }
        }

        /// <summary>整个瓦片占用的宽度（含左右 margin）</summary>
        public int Pitch => TileWidth + 8;

        public event PropertyChangedEventHandler PropertyChanged;
        private void Raise(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }
}
