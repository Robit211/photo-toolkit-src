using System;
using System.IO;
using System.Text;

namespace PhotoToolkit.Core
{
    /// <summary>
    /// 轻量 EXIF 读取：只取机身型号、拍摄时间、方向，以及内嵌缩略图。
    /// 支持 JPEG(APP1) 与 TIFF/RAW(NEF/DNG/CR2/ARW 的 TIFF 头)。
    /// 不依赖任何第三方库。
    /// </summary>
    public static class Exif
    {
        public class Info
        {
            public string Make = "";
            public string Model = "";
            public int Orientation = 1;
            public DateTime? Taken;
        }

        private const int HeadSize = 256 * 1024;

        public static Info Read(string path)
        {
            var info = new Info();
            try
            {
                byte[] head = ReadHead(path, out long fileLen);
                if (head == null) return info;

                int tiff = FindTiffStart(head);
                if (tiff < 0) return info;

                bool le = head[tiff] == 'I' && head[tiff + 1] == 'I';
                uint ifd0 = U32(head, tiff + 4, le);
                if (ifd0 <= 0 || tiff + ifd0 + 2 > head.Length) return info;

                var entries = ReadEntries(head, tiff + (int)ifd0, le);
                uint exifIfd = 0, makeOff = 0, modelOff = 0;
                uint makeLen = 0, modelLen = 0;

                foreach (var e in entries)
                {
                    switch (e.Tag)
                    {
                        case 0x010F: makeOff = e.ValueOffset; makeLen = e.Count; break;
                        case 0x0110: modelOff = e.ValueOffset; modelLen = e.Count; break;
                        case 0x0112:
                            if (e.ValueInline >= 1 && e.ValueInline <= 8) info.Orientation = (int)e.ValueInline;
                            break;
                        case 0x8769: exifIfd = e.ValueInline; break;
                    }
                }

                info.Make = ReadAscii(head, tiff, makeOff, makeLen);
                info.Model = ReadAscii(head, tiff, modelOff, modelLen);

                if (exifIfd > 0 && tiff + exifIfd + 2 <= head.Length)
                {
                    var exifEntries = ReadEntries(head, tiff + (int)exifIfd, le);
                    foreach (var e in exifEntries)
                    {
                        if (e.Tag == 0x9003 || e.Tag == 0x9004)   // DateTimeOriginal / DateTimeDigitized
                        {
                            string s = ReadAscii(head, tiff, e.ValueOffset, e.Count);
                            if (!string.IsNullOrEmpty(s))
                            {
                                DateTime dt;
                                if (DateTime.TryParseExact(s.Trim('\0', ' '), "yyyy:MM:dd HH:mm:ss",
                                        System.Globalization.CultureInfo.InvariantCulture,
                                        System.Globalization.DateTimeStyles.None, out dt))
                                {
                                    info.Taken = dt;
                                    break;
                                }
                            }
                        }
                    }
                }
            }
            catch { }
            return info;
        }

        /// <summary>提取内嵌缩略图（JPEG 字节流）；没有则返回 null</summary>
        public static byte[] ReadThumbnail(string path)
        {
            try
            {
                byte[] head = ReadHead(path, out long fileLen);
                if (head == null) return null;
                int tiff = FindTiffStart(head);
                if (tiff < 0) return null;
                bool le = head[tiff] == 'I' && head[tiff + 1] == 'I';

                // IFD0 -> 0x014A (SubIFD) 或 IFD1（下一 IFD）
                uint ifd0 = U32(head, tiff + 4, le);
                if (ifd0 <= 0 || tiff + ifd0 + 2 > head.Length) return null;
                int ifd0Abs = tiff + (int)ifd0;
                var e0 = ReadEntries(head, ifd0Abs, le);

                uint subIfd = 0;
                foreach (var e in e0) if (e.Tag == 0x014A) { subIfd = e.ValueInline; break; }

                var candidates = new System.Collections.Generic.List<int>();
                if (subIfd > 0) candidates.Add(tiff + (int)subIfd);
                uint next = U32(head, ifd0Abs + 2 + e0.Count * 12, le);
                if (next > 0) candidates.Add(tiff + (int)next);

                foreach (var c in candidates)
                {
                    if (c + 2 > head.Length) continue;
                    var ents = ReadEntries(head, c, le);
                    uint off = 0, len = 0;
                    foreach (var e in ents)
                    {
                        if (e.Tag == 0x0201) off = e.ValueInline;
                        else if (e.Tag == 0x0202) len = e.ValueInline;
                    }
                    if (off > 0 && len > 32)
                    {
                        byte[] buf = new byte[len];
                        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                        {
                            fs.Seek(tiff + off, SeekOrigin.Begin);   // EXIF 偏移是相对 TIFF 头的
                            int got = 0;
                            while (got < len)
                            {
                                int n = fs.Read(buf, got, (int)len - got);
                                if (n <= 0) break;
                                got += n;
                            }
                            if (got == len && ThumbMaker.IsCompleteJpeg(buf)) return buf;
                        }
                    }
                }
            }
            catch { }
            return null;
        }

        // ---------------- 底层解析 ----------------

        private static byte[] ReadHead(string path, out long fileLen)
        {
            fileLen = 0;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                fileLen = fs.Length;
                int n = (int)Math.Min(fs.Length, HeadSize);
                var buf = new byte[n];
                int got = 0;
                while (got < n)
                {
                    int k = fs.Read(buf, got, n - got);
                    if (k <= 0) break;
                    got += k;
                }
                return buf;
            }
        }

        /// <summary>返回 TIFF 头在缓冲区中的偏移</summary>
        private static int FindTiffStart(byte[] b)
        {
            if (b.Length > 8)
            {
                // 直接 TIFF（NEF/DNG/CR2/TIFF）
                if ((b[0] == 'I' && b[1] == 'I') || (b[0] == 'M' && b[1] == 'M')) return 0;
            }
            if (b.Length < 4 || b[0] != 0xFF || b[1] != 0xD8) return -1;

            // JPEG：扫描段，找 APP1 里的 Exif\0\0
            int i = 2;
            while (i + 4 < b.Length)
            {
                if (b[i] != 0xFF) { i++; continue; }
                byte marker = b[i + 1];
                if (marker == 0xD8 || marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7)) { i += 2; continue; }
                if (marker == 0xDA || marker == 0xD9) break;   // SOS / EOI
                int segLen = (b[i + 2] << 8) | b[i + 3];
                if (segLen < 2 || i + 2 + segLen > b.Length) break;
                if (marker == 0xE1 && segLen > 8)
                {
                    int p = i + 4;
                    if (b[p] == 'E' && b[p + 1] == 'x' && b[p + 2] == 'i' && b[p + 3] == 'f') return p + 6;
                }
                i += 2 + segLen;
            }
            return -1;
        }

        private struct Entry
        {
            public int Tag;
            public int Type;
            public uint Count;
            public uint ValueInline;   // 4 字节内的值或偏移
            public uint ValueOffset;   // 用于字符串/数组
        }

        private static System.Collections.Generic.List<Entry> ReadEntries(byte[] b, int ifdAbs, bool le)
        {
            var list = new System.Collections.Generic.List<Entry>();
            if (ifdAbs + 2 > b.Length) return list;
            int n = U16(b, ifdAbs, le);
            if (n <= 0 || n > 2048) return list;
            int p = ifdAbs + 2;
            for (int i = 0; i < n; i++)
            {
                if (p + 12 > b.Length) break;
                var e = new Entry
                {
                    Tag = U16(b, p, le),
                    Type = U16(b, p + 2, le),
                    Count = U32(b, p + 4, le)
                };
                int size = TypeSize(e.Type) * (int)e.Count;
                if (size >= 1 && size <= 4)
                {
                    e.ValueInline = e.Type == 3 ? (uint)U16(b, p + 8, le) : U32(b, p + 8, le);
                    e.ValueOffset = U32(b, p + 8, le);
                }
                else
                {
                    e.ValueInline = U32(b, p + 8, le);
                    e.ValueOffset = U32(b, p + 8, le);
                }
                list.Add(e);
                p += 12;
            }
            return list;
        }

        private static int TypeSize(int type)
        {
            switch (type)
            {
                case 1: case 2: case 6: case 7: return 1;
                case 3: case 8: return 2;
                case 4: case 9: case 11: return 4;
                case 5: case 10: case 12: return 8;
                default: return 1;
            }
        }

        private static string ReadAscii(byte[] b, int tiff, uint off, uint len)
        {
            try
            {
                if (off == 0 || len == 0) return "";
                int p = tiff + (int)off;
                if (p < 0 || p >= b.Length) return "";
                int n = (int)Math.Min(len, (uint)(b.Length - p));
                return Encoding.UTF8.GetString(b, p, n).Trim('\0', ' ');
            }
            catch { return ""; }
        }

        private static int U16(byte[] b, int p, bool le)
        {
            if (p + 2 > b.Length) return 0;
            return le ? (b[p] | (b[p + 1] << 8)) : ((b[p] << 8) | b[p + 1]);
        }

        private static uint U32(byte[] b, int p, bool le)
        {
            if (p + 4 > b.Length) return 0;
            if (le) return (uint)(b[p] | (b[p + 1] << 8) | (b[p + 2] << 16) | (b[p + 3] << 24));
            return (uint)((b[p] << 24) | (b[p + 1] << 16) | (b[p + 2] << 8) | b[p + 3]);
        }
    }
}
