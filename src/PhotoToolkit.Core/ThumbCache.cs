using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PhotoToolkit.Core
{
    /// <summary>
    /// 缩略图内存缓存（LRU）。
    /// 用 WIC 按目标宽度解码并冻结，可跨线程使用；按 EXIF 方向预先旋转变换。
    /// </summary>
    public static class ThumbCache
    {
        private class Entry
        {
            public string Key;
            public ImageSource Image;
        }

        private static readonly Dictionary<string, LinkedListNode<Entry>> Map =
            new Dictionary<string, LinkedListNode<Entry>>(StringComparer.OrdinalIgnoreCase);
        private static readonly LinkedList<Entry> Order = new LinkedList<Entry>();
        private static readonly object Gate = new object();

        public static int Capacity { get; set; } = 1500;
        public static int Count { get { lock (Gate) { return Map.Count; } } }



        public static ImageSource Load(string path, int decodeWidth, int angle)
        {
            string key = path + "#" + decodeWidth + "#" + angle;
            lock (Gate)
            {
                LinkedListNode<Entry> hit;
                if (Map.TryGetValue(key, out hit))
                {
                    Order.Remove(hit);
                    Order.AddFirst(hit);
                    return hit.Value.Image;
                }
            }

            ImageSource img = null;
            try
            {
                if (File.Exists(path))
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                    bmp.DecodePixelWidth = decodeWidth;
                    bmp.UriSource = new Uri(path, UriKind.Absolute);
                    bmp.EndInit();
                    bmp.Freeze();

                    if (angle != 0)
                    {
                        var tb = new TransformedBitmap(bmp, new RotateTransform(angle));
                        tb.Freeze();
                        img = tb;
                    }
                    else img = bmp;
                }
            }
            catch { img = null; }

            lock (Gate)
            {
                if (Map.ContainsKey(key))
                {
                    LinkedListNode<Entry> exist;
                    if (Map.TryGetValue(key, out exist)) return exist.Value.Image;
                }
                var node = Order.AddFirst(new Entry { Key = key, Image = img });
                Map[key] = node;
                while (Order.Count > Capacity)
                {
                    var last = Order.Last;
                    Order.RemoveLast();
                    Map.Remove(last.Value.Key);
                }
            }
            return img;
        }

        public static void Clear()
        {
            lock (Gate) { Map.Clear(); Order.Clear(); }
        }
    }
}
