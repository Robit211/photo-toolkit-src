using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PhotoToolkit.Core
{
    /// <summary>
    /// 视频缩略图：借用 Windows 资源管理器同一个接口（IShellItemImageFactory），
    /// 系统装了什么解码器就能出什么画面，不需要 ffmpeg。用 WPF 图像栈落盘，不依赖 System.Drawing。
    /// </summary>
    public static class VideoThumb
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct SIZE { public int cx; public int cy; }

        [Flags]
        private enum SIIGBF : uint
        {
            RESIZETOFIT = 0x00,
            BIGGERSIZEOK = 0x01,
            THUMBNAILONLY = 0x08,
            SCALEUP = 0x100
        }

        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItemImageFactory
        {
            [PreserveSig]
            int GetImage(SIZE size, SIIGBF flags, out IntPtr phbm);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        private static extern void SHCreateItemFromParsingName(
            [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
            IntPtr pbc,
            [MarshalAs(UnmanagedType.LPStruct)] Guid riid,
            [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        /// <summary>取视频封面/首帧写成 JPEG；失败返回 false</summary>
        public static bool Build(string videoPath, string dstPath, int width)
        {
            IntPtr hbmp = IntPtr.Zero;
            try
            {
                Guid iid = typeof(IShellItemImageFactory).GUID;
                IShellItemImageFactory factory;
                SHCreateItemFromParsingName(videoPath, IntPtr.Zero, iid, out factory);
                if (factory == null) return false;

                var size = new SIZE { cx = width, cy = Math.Max(64, width * 9 / 16) };
                int hr = factory.GetImage(size, SIIGBF.THUMBNAILONLY | SIIGBF.RESIZETOFIT | SIIGBF.BIGGERSIZEOK, out hbmp);
                if (hr != 0 || hbmp == IntPtr.Zero) return false;

                var src = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(
                    hbmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                if (src == null) return false;
                if (!src.IsFrozen) src.Freeze();

                string dir = Path.GetDirectoryName(dstPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

                var enc = new JpegBitmapEncoder { QualityLevel = 85 };
                enc.Frames.Add(BitmapFrame.Create(src));
                using (var ms = new MemoryStream())
                {
                    enc.Save(ms);
                    ThumbMaker.AtomicWrite(dstPath, ms.ToArray());
                }

                return ThumbMaker.IsValid(dstPath);
            }
            catch
            {
                try { if (File.Exists(dstPath)) File.Delete(dstPath); } catch { }
                return false;
            }
            finally
            {
                if (hbmp != IntPtr.Zero) { try { DeleteObject(hbmp); } catch { } }
            }
        }
    }
}
