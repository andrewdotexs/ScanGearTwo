using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScanGearTwo.Device;

namespace ScanGearTwo.AI
{
    /// <summary>
    /// An image as the networks see it: RGB, 16 bit per channel, already with the sRGB curve (the tones of the
    /// files, which is what the models were trained on), rows one after the other.
    /// </summary>
    public sealed class RgbImage
    {
        public int Width { get; }
        public int Height { get; }
        public int Dpi { get; set; }
        public ushort[] Pixels { get; }

        public RgbImage(int width, int height, int dpi, ushort[] pixels = null)
        {
            Width = width;
            Height = height;
            Dpi = dpi;
            Pixels = pixels ?? new ushort[(long)width * height * 3];
        }

        /// <summary>
        /// Reads a scan: the 16-bit TIFF that ScanGearTwo writes directly, anything else (PNG, JPEG, other TIFFs)
        /// through the Windows decoders, widened to 16 bit.
        /// </summary>
        public static RgbImage Read(string path)
        {
            using (var f = File.OpenRead(path))
            {
                var head = new byte[4];
                f.Read(head, 0, 4);
                if (head[0] == 0x49 && head[1] == 0x49 && head[2] == 42)
                {
                    var own = ReadOwnTiff(f);
                    if (own != null) return own;
                }
            }
            var frame = BitmapDecoder.Create(new Uri(Path.GetFullPath(path)), BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.OnLoad).Frames[0];
            bool deep = frame.Format.BitsPerPixel >= 48;
            var source = new FormatConvertedBitmap(frame, deep ? PixelFormats.Rgb48 : PixelFormats.Rgb24, null, 0);
            int w = source.PixelWidth, h = source.PixelHeight;
            var image = new RgbImage(w, h, (int)Math.Round(frame.DpiX));
            if (deep)
            {
                source.CopyPixels(image.Pixels, w * 6, 0);
                return image;
            }
            var row = new byte[w * 3];
            for (int y = 0; y < h; y++)
            {
                source.CopyPixels(new System.Windows.Int32Rect(0, y, w, 1), row, row.Length, 0);
                long o = (long)y * w * 3;
                for (int i = 0; i < row.Length; i++) image.Pixels[o + i] = (ushort)(row[i] * 257);
            }
            return image;
        }

        /// <summary>
        /// A classic TIFF as <see cref="TiffWriter"/> writes it: 16-bit RGB, uncompressed, strips one after the other.
        /// Null for any other layout, which the Windows decoder then reads.
        /// </summary>
        private static RgbImage ReadOwnTiff(FileStream f)
        {
            var r = new BinaryReader(f);
            f.Position = 4;
            f.Position = r.ReadUInt32();
            int count = r.ReadUInt16(), width = 0, height = 0, bits = 0, compression = 1, samples = 0, dpi = 0;
            long data = -1;
            int strips = 0;
            for (int i = 0; i < count; i++)
            {
                ushort tag = r.ReadUInt16(), type = r.ReadUInt16();
                int n = r.ReadInt32();
                uint value = type == 3 ? r.ReadUInt16() : r.ReadUInt32();
                if (type == 3) r.ReadUInt16();
                long next = f.Position;
                switch (tag)
                {
                    case 256: width = (int)value; break;
                    case 257: height = (int)value; break;
                    case 258:
                        if (n == 1) bits = (int)value;
                        else { f.Position = value; bits = r.ReadUInt16(); }
                        break;
                    case 259: compression = (int)value; break;
                    case 273:
                        strips = n;
                        if (n == 1) data = value;
                        else { f.Position = value; data = type == 3 ? r.ReadUInt16() : r.ReadUInt32(); }
                        break;
                    case 277: samples = (int)value; break;
                    case 282: f.Position = value; dpi = (int)Math.Round((double)r.ReadUInt32() / Math.Max(1u, r.ReadUInt32())); break;
                }
                f.Position = next;
            }
            if (bits != 16 || samples != 3 || compression != 1 || data < 0 || strips == 0) return null;
            var image = new RgbImage(width, height, dpi);
            f.Position = data;
            var bytes = new byte[width * 6];
            var row = new ushort[width * 3];
            for (int y = 0; y < height; y++)
            {
                int got = 0;
                while (got < bytes.Length)
                {
                    int k = f.Read(bytes, got, bytes.Length - got);
                    if (k == 0) throw new EndOfStreamException("TIFF più corto di quanto dichiara.");
                    got += k;
                }
                Buffer.BlockCopy(bytes, 0, row, 0, bytes.Length);
                Array.Copy(row, 0, image.Pixels, (long)y * width * 3, row.Length);
            }
            return image;
        }
    }
}
