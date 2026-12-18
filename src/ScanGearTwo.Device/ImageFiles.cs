using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace ScanGearTwo.Device
{
    /// <summary>
    /// Uncompressed RGB 16-bit TIFF written one row at a time, so the image never has to be in memory. The layout is
    /// fixed in advance: header, directory, strips of <see cref="RowsPerStrip"/> rows one after the other. Above 4 GB
    /// (3200 dpi over the whole glass: ~6 GB) the file is a BigTIFF, with 64-bit offsets.
    /// </summary>
    public sealed class TiffWriter : IDisposable
    {
        private const int RowsPerStrip = 16;
        private readonly BinaryWriter _w;
        private readonly byte[] _bytes;
        private readonly int _height;
        private int _rows;

        /// <param name="profile">ICC profile of the colours (tag 34675), or null.</param>
        /// <param name="orientation">How the rows are to be shown (tag 274): 1 as written, 6 turned a quarter clockwise,
        /// 3 upside down, 8 a quarter anticlockwise; 2, 7, 4, 5 the same mirrored.</param>
        public TiffWriter(string path, int width, int height, int dpi, byte[] profile = null, int orientation = 1)
        {
            _height = height;
            long rowBytes = (long)width * 6, dataBytes = rowBytes * height;
            int strips = (height + RowsPerStrip - 1) / RowsPerStrip;
            int iccBytes = profile?.Length ?? 0;
            bool big = dataBytes + 4L * strips * 8 + iccBytes + 4096 > uint.MaxValue;
            int entries = 12 + (orientation != 1 ? 1 : 0) + (profile != null ? 1 : 0);
            // Header, directory (count, entries, next), then the arrays it points to, the profile, then the data.
            int header = big ? 16 : 8, entry = big ? 20 : 12, word = big ? 8 : 4;
            long ifd = header, ifdSize = (big ? 8 : 2) + entries * entry + word;
            long bpsAt = ifd + ifdSize, resAt = bpsAt + 6, offsetsAt = resAt + 16, countsAt = offsetsAt + (long)strips * word;
            long iccAt = countsAt + (long)strips * word;
            long dataAt = iccAt + ((iccBytes + 1) & ~1);

            _w = new BinaryWriter(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 22));
            _bytes = new byte[rowBytes];
            _w.Write((ushort)0x4949);   // "II", little-endian
            if (big) { _w.Write((ushort)43); _w.Write((ushort)8); _w.Write((ushort)0); _w.Write(ifd); }
            else { _w.Write((ushort)42); _w.Write((uint)ifd); }

            void Word(long v) { if (big) _w.Write(v); else _w.Write((uint)v); }
            if (big) _w.Write((ulong)entries); else _w.Write((ushort)entries);
            // type 3 SHORT, 4 LONG, 5 RATIONAL, 7 UNDEFINED, 16 LONG8. A value that fits sits in the entry, left-aligned.
            void Tag(ushort tag, ushort type, long count, long value)
            {
                _w.Write(tag); _w.Write(type); Word(count);
                if (type == 3 && count == 1) { _w.Write((ushort)value); _w.Write(new byte[word - 2]); }
                else if (type == 4 && count == 1 && big) { _w.Write((uint)value); _w.Write(0u); }
                else Word(value);
            }
            ushort offsetType = (ushort)(big ? 16 : 4);
            Tag(256, 4, 1, width);                                   // ImageWidth
            Tag(257, 4, 1, height);                                  // ImageLength
            // BigTIFF keeps values up to 8 bytes in the entry: the three BitsPerSample and the resolutions too.
            if (big) { _w.Write((ushort)258); _w.Write((ushort)3); _w.Write(3L); _w.Write(0x0000_0010_0010_0010L); }
            else Tag(258, 3, 3, bpsAt);                              // BitsPerSample 16,16,16
            Tag(259, 3, 1, 1);                                       // no compression
            Tag(262, 3, 1, 2);                                       // RGB
            Tag(273, offsetType, strips, strips == 1 ? dataAt : offsetsAt);    // StripOffsets
            if (orientation != 1) Tag(274, 3, 1, orientation);       // Orientation
            Tag(277, 3, 1, 3);                                       // SamplesPerPixel
            Tag(278, 4, 1, RowsPerStrip);                            // RowsPerStrip
            Tag(279, offsetType, strips, strips == 1 ? dataBytes : countsAt);  // StripByteCounts
            for (ushort tag = 282; tag <= 283; tag++)                // XResolution, YResolution
                if (big) { _w.Write(tag); _w.Write((ushort)5); _w.Write(1L); _w.Write((uint)dpi); _w.Write(1u); }
                else Tag(tag, 5, 1, tag == 282 ? resAt : resAt + 8);
            Tag(296, 3, 1, 2);                                       // inches
            if (profile != null) Tag(34675, 7, iccBytes, iccAt);     // ICC profile
            Word(0);                                                 // no next directory

            _w.Write((ushort)16); _w.Write((ushort)16); _w.Write((ushort)16);
            _w.Write((uint)dpi); _w.Write(1u);
            _w.Write((uint)dpi); _w.Write(1u);
            for (int i = 0; i < strips; i++) Word(dataAt + i * RowsPerStrip * rowBytes);
            for (int i = 0; i < strips; i++) Word(Math.Min(RowsPerStrip, height - i * RowsPerStrip) * rowBytes);
            if (profile != null)
            {
                _w.Write(profile);
                if (iccBytes % 2 != 0) _w.Write((byte)0);
            }
        }

        public void WriteRow(ushort[] rgb)
        {
            Buffer.BlockCopy(rgb, 0, _bytes, 0, _bytes.Length);
            _w.Write(_bytes);
            _rows++;
        }

        public void Dispose()
        {
            _w.Dispose();
            if (_rows != _height) throw new InvalidOperationException($"TIFF con {_rows} righe invece di {_height}.");
        }
    }

    /// <summary>
    /// Reduced copy of an image for the PNG preview, built one row at a time: each preview pixel is the mean of a
    /// block of <see cref="Factor"/> × <see cref="Factor"/> pixels, so the preview stays near 400 dpi.
    /// </summary>
    public sealed class PreviewImage
    {
        private readonly int _width, _height;
        private readonly long[] _sum;
        private readonly int[] _count;

        public PreviewImage(int width, int height, int dpi)
        {
            Factor = Math.Max(1, dpi / 400);
            _width = width; _height = height;
            Width = (width + Factor - 1) / Factor;
            Height = (height + Factor - 1) / Factor;
            Pixels = new ushort[(long)Width * Height * 3];
            _sum = new long[Width * 3];
            _count = new int[Width];
        }

        public int Factor { get; }
        public int Width { get; }
        public int Height { get; }

        /// <summary>RGB16 pixels of the preview, row by row, complete after the last <see cref="AddRow"/>.</summary>
        public ushort[] Pixels { get; }

        public void AddRow(int y, ushort[] rgb)
        {
            for (int x = 0; x < _width; x++)
            {
                int p = x / Factor;
                _count[p]++;
                for (int c = 0; c < 3; c++) _sum[p * 3 + c] += rgb[x * 3 + c];
            }
            if ((y + 1) % Factor != 0 && y + 1 != _height) return;
            long o = (long)(y / Factor) * Width * 3;
            for (int p = 0; p < Width; p++)
                for (int c = 0; c < 3; c++)
                    Pixels[o + p * 3 + c] = (ushort)(_sum[p * 3 + c] / _count[p]);
            Array.Clear(_sum, 0, _sum.Length);
            Array.Clear(_count, 0, _count.Length);
        }
    }

    /// <summary>8-bit PNG previews of RGB16 images.</summary>
    public static class ImageFiles
    {
        /// <summary>8-bit PNG from linear 16-bit data (after shading), with the sRGB transfer curve.</summary>
        public static void WriteSrgbPng(string path, ushort[] rgb, int width, int height)
        {
            var lut = new byte[65536];
            for (int v = 0; v < 65536; v++)
            {
                double l = v / 65535.0;
                double e = l <= 0.0031308 ? 12.92 * l : 1.055 * Math.Pow(l, 1 / 2.4) - 0.055;
                lut[v] = (byte)Math.Round(e * 255);
            }
            WritePng(path, width, height, (y, x, c) => lut[rgb[((long)y * width + x) * 3 + c]]);
        }

        /// <summary>8-bit PNG from 16-bit data that already has its tone curve (sRGB): only narrowed to 8 bit.</summary>
        public static void WritePng8(string path, ushort[] rgb, int width, int height) =>
            WritePng(path, width, height, (y, x, c) => (byte)((rgb[((long)y * width + x) * 3 + c] + 128) / 257));

        /// <summary>8-bit PNG, each channel stretched between its own 0.1 % and 99.9 % percentiles.</summary>
        public static void WritePreviewPng(string path, ushort[] rgb, int width, int height)
        {
            var lo = new int[3];
            var hi = new int[3];
            for (int c = 0; c < 3; c++)
            {
                var hist = new long[65536];
                for (long i = c; i < rgb.Length; i += 3) hist[rgb[i]]++;
                long n = rgb.Length / 3, acc = 0;
                lo[c] = 0; hi[c] = 65535;
                bool loSet = false;
                for (int v = 0; v < 65536; v++)
                {
                    acc += hist[v];
                    if (!loSet && acc >= n / 1000) { lo[c] = v; loSet = true; }
                    if (acc >= n - n / 1000) { hi[c] = v; break; }
                }
                if (hi[c] <= lo[c]) hi[c] = lo[c] + 1;
            }

            WritePng(path, width, height, (y, x, c) =>
                (byte)Math.Max(0, Math.Min(255, (rgb[((long)y * width + x) * 3 + c] - lo[c]) * 255 / (hi[c] - lo[c]))));
        }

        private static void WritePng(string path, int width, int height, Func<int, int, int, byte> sample)
        {
            using (var bmp = new Bitmap(width, height, PixelFormat.Format24bppRgb))
            {
                var data = bmp.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
                var row = new byte[data.Stride];
                for (int y = 0; y < height; y++)
                {
                    for (int x = 0; x < width; x++)
                        for (int c = 0; c < 3; c++)
                            row[x * 3 + 2 - c] = sample(y, x, c);   // BGR in memory
                    Marshal.Copy(row, 0, data.Scan0 + y * data.Stride, data.Stride);
                }
                bmp.UnlockBits(data);
                bmp.Save(path, ImageFormat.Png);
            }
        }
    }
}
