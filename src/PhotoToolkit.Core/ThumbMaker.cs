using System;
using System.IO;
using System.Windows.Media.Imaging;

namespace PhotoToolkit.Core
{
    /// <summary>缩略图生成：优先取文件内嵌的 EXIF 缩略图，否则用 WIC 按宽度解码</summary>
    public static class ThumbMaker
    {
        /// <summary>生成缩略图到 dst；成功返回 true</summary>
        public static bool Build(string src, string dst, int width)
        {
            try
            {
                byte[] embedded = null;
                try { embedded = Exif.ReadThumbnail(src); } catch { }

                // 内嵌缩略图必须是完整 JPEG，否则宁可退回重新解码（曾出现偏移算错导致半截图）
                if (embedded != null && embedded.Length > 512 && IsCompleteJpeg(embedded))
                {
                    AtomicWrite(dst, embedded);
                    return true;
                }
            }
            catch { }

            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bmp.DecodePixelWidth = width;
                bmp.UriSource = new Uri(src, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();

                var enc = new JpegBitmapEncoder { QualityLevel = 82 };
                enc.Frames.Add(BitmapFrame.Create(bmp));
                using (var ms = new MemoryStream())
                {
                    enc.Save(ms);
                    AtomicWrite(dst, ms.ToArray());
                }
                return true;
            }
            catch (Exception ex)
            {
                LastError = ex.GetType().Name + ": " + ex.Message;
                try { if (File.Exists(dst)) File.Delete(dst); } catch { }
                return false;
            }
        }

        /// <summary>最近一次失败的异常信息（诊断用）</summary>
        public static string LastError;

        /// <summary>缩略图是否可用（存在、够大、是完整 JPEG）</summary>
        public static bool IsValid(string path)
        {
            try
            {
                var fi = new FileInfo(path);
                if (!fi.Exists || fi.Length < 512) return false;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    if (fs.Length < 4) return false;
                    int a = fs.ReadByte(), b = fs.ReadByte();
                    if (a != 0xFF || b != 0xD8) return false;
                    fs.Seek(-2, SeekOrigin.End);
                    int y = fs.ReadByte(), z = fs.ReadByte();
                    return y == 0xFF && z == 0xD9;
                }
            }
            catch { return false; }
        }

        /// <summary>判断字节流是否是一张完整 JPEG（FFD8 开头、FFD9 结尾）</summary>
        public static bool IsCompleteJpeg(byte[] b)
        {
            if (b == null || b.Length < 128) return false;
            if (b[0] != 0xFF || b[1] != 0xD8) return false;
            for (int i = b.Length - 2; i > 0; i--)
            {
                if (b[i] == 0xFF && b[i + 1] == 0xD9) return true;
                if (b[i] == 0xFF && b[i + 1] == 0xD8) break;
            }
            return false;
        }

        /// <summary>原子写入：先写临时文件再替换，避免断电/崩溃留下半截文件</summary>
        public static void AtomicWrite(string dst, byte[] bytes)
        {
            string tmp = dst + ".tmp";
            File.WriteAllBytes(tmp, bytes);
            try
            {
                if (File.Exists(dst)) File.Replace(tmp, dst, null);
                else File.Move(tmp, dst);
            }
            catch
            {
                try { if (File.Exists(dst)) File.Delete(dst); } catch { }
                try { File.Move(tmp, dst); } catch { }
            }
        }

        /// <summary>缩略图文件名 = md5(小写相对路径).jpg（与 PowerShell 版一致）</summary>
        public static string ThumbName(string relPath)
        {
            using (var md5 = System.Security.Cryptography.MD5.Create())
            {
                byte[] h = md5.ComputeHash(System.Text.Encoding.UTF8.GetBytes(relPath.ToLowerInvariant()));
                var sb = new System.Text.StringBuilder(h.Length * 2);
                foreach (var b in h) sb.Append(b.ToString("x2"));
                return sb.ToString() + ".jpg";
            }
        }
    }
}
