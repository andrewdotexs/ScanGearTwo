using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScanGearTwo.Device;

namespace ScanGearTwo.App
{
    /// <summary>How a saved image is turned and in which colours: what the window chose.</summary>
    internal sealed class SaveOptions
    {
        /// <summary>Quarter turns clockwise, 0–3, after the mirror.</summary>
        public int Turns;

        /// <summary>Left and right swapped, before the turns.</summary>
        public bool Mirror;

        /// <summary><see cref="ColorSpaces.Srgb"/> or <see cref="ColorSpaces.AdobeRgb"/>.</summary>
        public string Space = ColorSpaces.Srgb;

        public static readonly SaveOptions None = new SaveOptions();

        public bool Turned => Turns != 0 || Mirror;

        /// <summary>The TIFF orientation tag that shows the rows written as they are this way.</summary>
        public int Orientation => Mirror ? new[] { 2, 7, 4, 5 }[Turns] : new[] { 1, 6, 3, 8 }[Turns];
    }

    /// <summary>
    /// Writes a scan as it arrives, one row at a time. The rows are linear (after shading); the files get the curve of
    /// their colour space (sRGB or Adobe RGB) as image programs expect, and carry its profile. TIFF is 16 bit and
    /// streamed to disk, so it has no size limit; PNG, JPEG and PDF are 8 bit and built in memory, then encoded. A
    /// turned image is turned in memory; a TIFF too large for that is written as read with the orientation tag, which
    /// image programs follow.
    /// </summary>
    internal sealed class ImageSaver : IDisposable
    {
        public const string Tiff = "tiff", Png = "png", Jpeg = "jpeg", Pdf = "pdf";

        /// <summary>Largest 8-bit image held in memory: one .NET array.</summary>
        private const long MaxMemoryBytes = 0x7FFFFFC7;

        /// <summary>Largest 16-bit TIFF turned in memory: 150 million pixels, 900 MB.</summary>
        private const long TurnMaxPixels = 150_000_000;

        private readonly string _path, _format;
        private readonly int _width, _height, _dpi;
        private readonly SaveOptions _options;
        private readonly bool _adobe;
        private readonly TiffWriter _tiff;
        private readonly bool _encoded;
        private readonly ushort[] _row16, _linear;
        private readonly ushort[] _all;   // a 16-bit TIFF to turn: all of it, as it will be written
        private readonly byte[] _bgr;

        /// <summary>Linear 16 bit to sRGB, 16 and 8 bit.</summary>
        public static readonly ushort[] Srgb16 = new ushort[65536];
        public static readonly byte[] Srgb8 = new byte[65536];

        static ImageSaver()
        {
            for (int v = 0; v < 65536; v++)
            {
                double l = v / 65535.0;
                double e = l <= 0.0031308 ? 12.92 * l : 1.055 * Math.Pow(l, 1 / 2.4) - 0.055;
                Srgb16[v] = (ushort)Math.Round(e * 65535);
                Srgb8[v] = (byte)Math.Round(e * 255);
            }
        }

        public static string Extension(string format) =>
            format == Png ? ".png" : format == Jpeg ? ".jpg" : format == Pdf ? ".pdf" : ".tif";

        public static string Filter(string format) =>
            format == Png ? "PNG (*.png)|*.png" : format == Jpeg ? "JPEG (*.jpg)|*.jpg" : format == Pdf ? "PDF (*.pdf)|*.pdf"
                : "TIFF 16 bit (*.tif)|*.tif";

        /// <summary>Whether an image of this size can be written in this format (8-bit formats are built in memory).</summary>
        public static bool Fits(string format, int width, int height) => format == Tiff || (long)width * height * 3 <= MaxMemoryBytes;

        /// <param name="encoded">The rows already have the sRGB curve (what the AI corrections give) instead of being
        /// linear.</param>
        public ImageSaver(string path, string format, int width, int height, int dpi, bool encoded = false, SaveOptions options = null)
        {
            _encoded = encoded;
            _path = path;
            _format = format;
            _width = width;
            _height = height;
            _dpi = dpi;
            _options = options ?? SaveOptions.None;
            _adobe = _options.Space == ColorSpaces.AdobeRgb;
            if (_adobe) _linear = new ushort[width * 3];
            byte[] profile = ColorSpaces.Profile(_options.Space);
            if (format == Tiff)
            {
                _row16 = new ushort[width * 3];
                if (!_options.Turned) _tiff = new TiffWriter(path, width, height, dpi, profile);
                else if ((long)width * height <= TurnMaxPixels) _all = new ushort[(long)width * height * 3];
                else _tiff = new TiffWriter(path, width, height, dpi, profile, _options.Orientation);
            }
            else
            {
                if (!Fits(format, width, height)) throw new InvalidOperationException("Immagine troppo grande per questo formato: usare il TIFF.");
                _bgr = new byte[(long)width * height * 3];
            }
        }

        public void Row(int y, ushort[] rgb)
        {
            var src = rgb;
            if (_adobe)
            {
                for (int i = 0; i < _linear.Length; i++) _linear[i] = _encoded ? ColorSpaces.SrgbLinear16[rgb[i]] : rgb[i];
                for (int o = 0; o < _linear.Length; o += 3) ColorSpaces.ToAdobeRgb(_linear, o);
                src = _linear;
            }
            bool linear = _adobe || !_encoded;
            var curve16 = _adobe ? ColorSpaces.Adobe16 : Srgb16;
            if (_row16 != null)
            {
                for (int i = 0; i < _row16.Length; i++) _row16[i] = linear ? curve16[src[i]] : src[i];
                if (_tiff != null) _tiff.WriteRow(_row16);
                else Array.Copy(_row16, 0, _all, (long)y * _row16.Length, _row16.Length);
                return;
            }
            long o8 = (long)y * _width * 3;
            if (!linear)
            {
                for (int x = 0; x < _width; x++, o8 += 3)
                {
                    _bgr[o8] = (byte)((src[x * 3 + 2] + 128) / 257);
                    _bgr[o8 + 1] = (byte)((src[x * 3 + 1] + 128) / 257);
                    _bgr[o8 + 2] = (byte)((src[x * 3] + 128) / 257);
                }
                return;
            }
            var curve8 = _adobe ? ColorSpaces.Adobe8 : Srgb8;
            for (int x = 0; x < _width; x++, o8 += 3)
            {
                _bgr[o8] = curve8[src[x * 3 + 2]];
                _bgr[o8 + 1] = curve8[src[x * 3 + 1]];
                _bgr[o8 + 2] = curve8[src[x * 3]];
            }
        }

        /// <summary>Completes the file: closes the TIFF (or writes the turned one), or encodes PNG, JPEG or PDF.</summary>
        public void Finish()
        {
            byte[] profile = ColorSpaces.Profile(_options.Space);
            if (_tiff != null)
            {
                _tiff.Dispose();
                return;
            }
            if (_all != null)
            {
                WriteTurned(profile);
                return;
            }
            BitmapSource image = BitmapSource.Create(_width, _height, _dpi, _dpi, PixelFormats.Bgr24, null, _bgr, _width * 3);
            if (_options.Turned)
            {
                var turn = new TransformGroup();
                if (_options.Mirror) turn.Children.Add(new ScaleTransform(-1, 1));
                if (_options.Turns != 0) turn.Children.Add(new RotateTransform(90 * _options.Turns));
                image = new TransformedBitmap(image, turn);
            }
            if (_format == Pdf)
            {
                var jpeg = new MemoryStream();
                var enc = new JpegBitmapEncoder { QualityLevel = 92 };
                enc.Frames.Add(BitmapFrame.Create(image));
                enc.Save(jpeg);
                WritePdf(_path, jpeg.ToArray(), image.PixelWidth, image.PixelHeight, _dpi, profile);
                return;
            }
            BitmapEncoder encoder = _format == Png ? new PngBitmapEncoder() : (BitmapEncoder)new JpegBitmapEncoder { QualityLevel = 92 };
            encoder.Frames.Add(BitmapFrame.Create(image));
            var ms = new MemoryStream();
            encoder.Save(ms);
            File.WriteAllBytes(_path, ColorSpaces.Embed(ms.ToArray(), profile, _format == Png));
        }

        /// <summary>The 16-bit TIFF held in memory, written turned: each output row gathered from where it was read.</summary>
        private void WriteTurned(byte[] profile)
        {
            int turns = _options.Turns, w = _width, h = _height;
            int outW = turns % 2 == 0 ? w : h, outH = turns % 2 == 0 ? h : w;
            var row = new ushort[outW * 3];
            using (var tiff = new TiffWriter(_path, outW, outH, _dpi, profile))
                for (int Y = 0; Y < outH; Y++)
                {
                    for (int X = 0; X < outW; X++)
                    {
                        int x, y;
                        switch (turns)
                        {
                            case 1: x = Y; y = h - 1 - X; break;
                            case 2: x = w - 1 - X; y = h - 1 - Y; break;
                            case 3: x = w - 1 - Y; y = X; break;
                            default: x = X; y = Y; break;
                        }
                        if (_options.Mirror) x = w - 1 - x;
                        long s = ((long)y * w + x) * 3;
                        row[X * 3] = _all[s]; row[X * 3 + 1] = _all[s + 1]; row[X * 3 + 2] = _all[s + 2];
                    }
                    tiff.WriteRow(row);
                }
        }

        public void Dispose()
        {
            // A TIFF left incomplete (an error during the scan): close it without the row check, and remove it.
            if (_tiff != null)
                try { _tiff.Dispose(); }
                catch (InvalidOperationException) { try { File.Delete(_path); } catch (IOException) { } }
        }

        /// <summary>
        /// A one-page PDF holding the JPEG as it is (DCTDecode) in the colours of its profile (ICCBased), the page the
        /// size of the scan. Written by hand: six objects and the cross-reference table.
        /// </summary>
        private static void WritePdf(string path, byte[] jpeg, int width, int height, int dpi, byte[] profile)
        {
            var inv = CultureInfo.InvariantCulture;
            string w = (width * 72.0 / dpi).ToString("0.###", inv), h = (height * 72.0 / dpi).ToString("0.###", inv);
            using (var f = File.Create(path))
            {
                var offsets = new long[7];
                void Text(string s)
                {
                    var b = Encoding.GetEncoding(28591).GetBytes(s);   // Latin-1: the binary marker of the header
                    f.Write(b, 0, b.Length);
                }
                Text("%PDF-1.4\n%âãÏÓ\n");
                offsets[1] = f.Position;
                Text("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
                offsets[2] = f.Position;
                Text("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");
                offsets[3] = f.Position;
                Text($"3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {w} {h}] " +
                     "/Resources << /XObject << /Im0 4 0 R >> >> /Contents 5 0 R >>\nendobj\n");
                offsets[4] = f.Position;
                Text($"4 0 obj\n<< /Type /XObject /Subtype /Image /Width {width} /Height {height} /ColorSpace [/ICCBased 6 0 R] " +
                     $"/BitsPerComponent 8 /Filter /DCTDecode /Length {jpeg.Length} >>\nstream\n");
                f.Write(jpeg, 0, jpeg.Length);
                Text("\nendstream\nendobj\n");
                string content = $"q {w} 0 0 {h} 0 0 cm /Im0 Do Q";
                offsets[5] = f.Position;
                Text($"5 0 obj\n<< /Length {content.Length} >>\nstream\n{content}\nendstream\nendobj\n");
                offsets[6] = f.Position;
                Text($"6 0 obj\n<< /N 3 /Alternate /DeviceRGB /Length {profile.Length} >>\nstream\n");
                f.Write(profile, 0, profile.Length);
                Text("\nendstream\nendobj\n");
                long xref = f.Position;
                var sb = new StringBuilder("xref\n0 7\n0000000000 65535 f \n");
                for (int i = 1; i <= 6; i++) sb.Append(offsets[i].ToString("D10", inv)).Append(" 00000 n \n");
                sb.Append($"trailer\n<< /Size 7 /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
                Text(sb.ToString());
            }
        }
    }
}
