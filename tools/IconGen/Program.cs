using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace IconGen
{
    /// <summary>
    /// 生成二次元风格应用图标：萌系相机（大眼睛镜头 + 腮红 + 闪光）。
    /// 输出多尺寸 PNG + 一个多尺寸 .ico（Vista+ 支持 PNG 压缩条目）。
    /// 用法: IconGen.exe &lt;输出目录&gt;
    /// </summary>
    internal static class Program
    {
        private const int S = 256;   // 设计基准尺寸

        [STAThread]
        private static int Main(string[] args)
        {
            string outDir = args.Length > 0 ? args[0] : ".";
            Directory.CreateDirectory(outDir);

            var sizes = new[] { 16, 24, 32, 48, 64, 128, 256 };
            var pngs = new List<byte[]>();
            var dims = new List<int>();

            foreach (var px in sizes)
            {
                var bmp = Render(px);
                byte[] png = EncodePng(bmp);
                pngs.Add(png);
                dims.Add(px);
                if (px == 256)
                {
                    File.WriteAllBytes(Path.Combine(outDir, "icon.png"), png);
                }
                if (px == 256 || px == 48 || px == 32 || px == 16)
                {
                    File.WriteAllBytes(Path.Combine(outDir, "icon-" + px + ".png"), png);
                }
            }

            string icoPath = Path.Combine(outDir, "app.ico");
            WriteIco(icoPath, dims, pngs);
            Console.WriteLine("OK " + icoPath);
            return 0;
        }

        // ---------------- 绘制 ----------------

        private static RenderTargetBitmap Render(int px)
        {
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.PushTransform(new ScaleTransform(px / (double)S, px / (double)S));
                Draw(dc);
                dc.Pop();
            }
            var rtb = new RenderTargetBitmap(px, px, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(visual);
            rtb.Freeze();
            return rtb;
        }

        private static void Draw(DrawingContext dc)
        {
            // ---- 背景：圆角方形，粉紫渐变 ----
            var bg = new LinearGradientBrush(
                (Color)ColorConverter.ConvertFromString("#FFC2DE"),
                (Color)ColorConverter.ConvertFromString("#A88BEA"), 55);
            bg.Freeze();

            var bgGeo = RoundedRect(new Rect(4, 4, 248, 248), 56);
            dc.DrawGeometry(bg, null, bgGeo);

            // 左上高光
            var glow = new RadialGradientBrush(Colors.White, Color.FromArgb(0, 255, 255, 255));
            glow.Center = new Point(0.32, 0.22);
            glow.GradientOrigin = new Point(0.32, 0.22);
            glow.RadiusX = 0.55; glow.RadiusY = 0.55;
            glow.Opacity = 0.55;
            glow.Freeze();
            dc.DrawGeometry(glow, null, bgGeo);

            // ---- 投影 ----
            var shadow = new SolidColorBrush(Color.FromArgb(50, 40, 20, 70));
            shadow.Freeze();
            dc.DrawGeometry(shadow, null, RoundedRect(new Rect(40, 96, 186, 124), 30));

            // ---- 机身 ----
            var bodyBrush = new LinearGradientBrush(
                (Color)ColorConverter.ConvertFromString("#FFFFFF"),
                (Color)ColorConverter.ConvertFromString("#F1E9FF"), 90);
            bodyBrush.Freeze();
            var bodyPen = new Pen(new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E4D6FF")), 3);
            bodyPen.Freeze();
            dc.DrawGeometry(bodyBrush, bodyPen, RoundedRect(new Rect(32, 88, 192, 120), 30));

            // ---- 顶部取景器凸起 ----
            dc.DrawGeometry(bodyBrush, bodyPen, RoundedRect(new Rect(78, 62, 74, 34), 12));

            // ---- 快门按钮（爱心色）----
            var shutter = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FF8FB8"));
            shutter.Freeze();
            dc.DrawGeometry(shutter, null, RoundedRect(new Rect(46, 74, 32, 20), 8));

            // ---- 镜头外圈 ----
            var lensOuter = new RadialGradientBrush(
                (Color)ColorConverter.ConvertFromString("#4B4B6E"),
                (Color)ColorConverter.ConvertFromString("#2B2B44"));
            lensOuter.Freeze();
            dc.DrawEllipse(lensOuter, null, new Point(124, 148), 54, 54);

            // ---- 虹膜（二次元眼睛的主体）----
            var iris = new RadialGradientBrush(
                (Color)ColorConverter.ConvertFromString("#9BE4FF"),
                (Color)ColorConverter.ConvertFromString("#3E6FD8"));
            iris.GradientOrigin = new Point(0.4, 0.35);
            iris.Freeze();
            dc.DrawEllipse(iris, null, new Point(124, 148), 40, 40);

            // 虹膜内圈加深
            var irisInner = new RadialGradientBrush(
                Color.FromArgb(180, 30, 40, 90),
                Color.FromArgb(0, 30, 40, 90));
            irisInner.Center = new Point(0.5, 0.6);
            irisInner.GradientOrigin = new Point(0.5, 0.6);
            irisInner.Freeze();
            dc.DrawEllipse(irisInner, null, new Point(124, 152), 34, 34);

            // 瞳孔
            var pupil = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#161A33"));
            pupil.Freeze();
            dc.DrawEllipse(pupil, null, new Point(124, 150), 18, 20);

            // 高光：大块 + 小点（二次元的灵魂）
            var hi = new SolidColorBrush(Colors.White); hi.Freeze();
            dc.DrawEllipse(hi, null, new Point(110, 133), 14, 16);
            var hi2 = new SolidColorBrush(Color.FromArgb(220, 255, 255, 255)); hi2.Freeze();
            dc.DrawEllipse(hi2, null, new Point(140, 166), 7, 7);
            var hi3 = new SolidColorBrush(Color.FromArgb(150, 255, 255, 255)); hi3.Freeze();
            dc.DrawEllipse(hi3, null, new Point(146, 128), 4, 4);

            // ---- 腮红 ----
            var blush = new SolidColorBrush(Color.FromArgb(120, 255, 120, 160));
            blush.Freeze();
            dc.DrawEllipse(blush, null, new Point(62, 168), 17, 9);
            dc.DrawEllipse(blush, null, new Point(196, 176), 15, 8);

            // ---- 小嘴（w 形简化成两段弧）----
            var mouthPen = new Pen(new SolidColorBrush((Color)ColorConverter.ConvertFromString("#8B5CF6")), 4);
            mouthPen.StartLineCap = PenLineCap.Round;
            mouthPen.EndLineCap = PenLineCap.Round;
            mouthPen.Freeze();
            var mouth = new StreamGeometry();
            using (var g = mouth.Open())
            {
                g.BeginFigure(new Point(112, 192), false, false);
                g.QuadraticBezierTo(new Point(120, 200), new Point(128, 192), true, false);
                g.BeginFigure(new Point(128, 192), false, false);
                g.QuadraticBezierTo(new Point(136, 200), new Point(144, 192), true, false);
            }
            mouth.Freeze();
            dc.DrawGeometry(null, mouthPen, mouth);

            // ---- 闪光（四角星）----
            DrawSparkle(dc, new Point(42, 62), 20, 1.0);
            DrawSparkle(dc, new Point(214, 96), 14, 0.95);
            DrawSparkle(dc, new Point(196, 46), 10, 0.8);
        }

        private static void DrawSparkle(DrawingContext dc, Point c, double r, double alpha)
        {
            var brush = new SolidColorBrush(Color.FromArgb((byte)(255 * alpha), 255, 255, 255));
            brush.Freeze();
            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                g.BeginFigure(new Point(c.X, c.Y - r), true, true);
                g.QuadraticBezierTo(new Point(c.X + r * 0.18, c.Y - r * 0.18), new Point(c.X + r, c.Y), true, true);
                g.QuadraticBezierTo(new Point(c.X + r * 0.18, c.Y + r * 0.18), new Point(c.X, c.Y + r), true, true);
                g.QuadraticBezierTo(new Point(c.X - r * 0.18, c.Y + r * 0.18), new Point(c.X - r, c.Y), true, true);
                g.QuadraticBezierTo(new Point(c.X - r * 0.18, c.Y - r * 0.18), new Point(c.X, c.Y - r), true, true);
            }
            geo.Freeze();
            dc.DrawGeometry(brush, null, geo);
        }

        private static Geometry RoundedRect(Rect r, double radius)
        {
            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                double rr = Math.Min(radius, Math.Min(r.Width, r.Height) / 2);
                g.BeginFigure(new Point(r.Left + rr, r.Top), true, true);
                g.LineTo(new Point(r.Right - rr, r.Top), true, false);
                g.ArcTo(new Point(r.Right, r.Top + rr), new Size(rr, rr), 0, false, SweepDirection.Clockwise, true, false);
                g.LineTo(new Point(r.Right, r.Bottom - rr), true, false);
                g.ArcTo(new Point(r.Right - rr, r.Bottom), new Size(rr, rr), 0, false, SweepDirection.Clockwise, true, false);
                g.LineTo(new Point(r.Left + rr, r.Bottom), true, false);
                g.ArcTo(new Point(r.Left, r.Bottom - rr), new Size(rr, rr), 0, false, SweepDirection.Clockwise, true, false);
                g.LineTo(new Point(r.Left, r.Top + rr), true, false);
                g.ArcTo(new Point(r.Left + rr, r.Top), new Size(rr, rr), 0, false, SweepDirection.Clockwise, true, false);
            }
            geo.Freeze();
            return geo;
        }

        // ---------------- 编码 ----------------

        private static byte[] EncodePng(BitmapSource bmp)
        {
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using (var ms = new MemoryStream())
            {
                enc.Save(ms);
                return ms.ToArray();
            }
        }

        private static void WriteIco(string path, List<int> sizes, List<byte[]> pngs)
        {
            using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write))
            using (var w = new BinaryWriter(fs))
            {
                w.Write((ushort)0);            // reserved
                w.Write((ushort)1);            // type = icon
                w.Write((ushort)sizes.Count);  // count

                int offset = 6 + 16 * sizes.Count;
                for (int i = 0; i < sizes.Count; i++)
                {
                    int s = sizes[i];
                    w.Write((byte)(s >= 256 ? 0 : s));   // width
                    w.Write((byte)(s >= 256 ? 0 : s));   // height
                    w.Write((byte)0);                    // color count
                    w.Write((byte)0);                    // reserved
                    w.Write((ushort)1);                  // planes
                    w.Write((ushort)32);                 // bit count
                    w.Write((uint)pngs[i].Length);       // bytes
                    w.Write((uint)offset);               // offset
                    offset += pngs[i].Length;
                }
                foreach (var p in pngs) w.Write(p);
            }
        }
    }
}
