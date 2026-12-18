using System;
using System.Threading.Tasks;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace ScanGearTwo.AI
{
    /// <summary>
    /// Colours of a picture, with the sRGB curve and CIE Lab (D65) as OpenCV has them, which is what DDColor was
    /// trained with. Tables keep the curve fast over pictures of tens of millions of pixels.
    /// </summary>
    internal static class ColorMath
    {
        public static readonly double[] Luma = { 0.2126, 0.7152, 0.0722 };
        private static readonly double[] White = { 0.950456, 1.0, 1.088754 };

        private const int EncodeSteps = 1 << 20;
        private static readonly float[] _decode = new float[65536];
        private static readonly ushort[] _encode = new ushort[EncodeSteps + 1];

        static ColorMath()
        {
            for (int i = 0; i < 65536; i++)
            {
                double s = i / 65535.0;
                _decode[i] = (float)(s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4));
            }
            for (int i = 0; i <= EncodeSteps; i++)
            {
                double v = (double)i / EncodeSteps;
                double s = v <= 0.0031308 ? v * 12.92 : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055;
                _encode[i] = (ushort)Math.Round(Math.Max(0, Math.Min(1, s)) * 65535);
            }
        }

        /// <summary>A 16-bit sRGB value as linear light, 0 to 1.</summary>
        public static float Linear(ushort v) => _decode[v];

        /// <summary>Linear light (clipped to 0–1) back to 16-bit sRGB.</summary>
        public static ushort Encode(double v) => v <= 0 ? (ushort)0 : v >= 1 ? (ushort)65535 : _encode[(int)(v * EncodeSteps + 0.5)];

        private static double F(double t) => t > 0.008856 ? Math.Pow(t, 1.0 / 3) : 7.787 * t + 16.0 / 116;
        private static double FInv(double f) => f > 0.206893 ? f * f * f : (f - 16.0 / 116) / 7.787;

        /// <summary>Lightness L (0–100) of a linear luminance.</summary>
        public static double Lightness(double y) => 116 * F(y) - 16;

        /// <summary>Luminance of a lightness, the inverse of <see cref="Lightness"/>.</summary>
        public static double Luminance(double l) => FInv((l + 16) / 116);

        /// <summary>a and b of linear RGB.</summary>
        public static (double A, double B) Chroma(double r, double g, double b)
        {
            double x = (0.412453 * r + 0.357580 * g + 0.180423 * b) / White[0];
            double y = 0.212671 * r + 0.715160 * g + 0.072169 * b;
            double z = (0.019334 * r + 0.119193 * g + 0.950227 * b) / White[2];
            double fy = F(y);
            return (500 * (F(x) - fy), 200 * (fy - F(z)));
        }

        /// <summary>Linear RGB of a Lab colour (not clipped).</summary>
        public static (double R, double G, double B) FromLab(double l, double a, double b)
        {
            double fy = (l + 16) / 116;
            double x = FInv(fy + a / 500) * White[0], y = FInv(fy), z = FInv(fy - b / 200) * White[2];
            return (3.240479 * x - 1.537150 * y - 0.498535 * z,
                    -0.969256 * x + 1.875992 * y + 0.041556 * z,
                    0.055648 * x - 0.204043 * y + 1.057311 * z);
        }

        /// <summary>The picture shrunk to w × h (a mean over each cell), as linear RGB planes, (1, 3, h, w).</summary>
        public static DenseTensor<float> ShrinkLinear(RgbImage image, int w, int h)
        {
            var t = new DenseTensor<float>(new[] { 1, 3, h, w });
            var buffer = t.Buffer.Span.ToArray();
            Parallel.For(0, h, ty =>
            {
                int y0 = (int)((long)ty * image.Height / h), y1 = Math.Max(y0 + 1, (int)((long)(ty + 1) * image.Height / h));
                for (int tx = 0; tx < w; tx++)
                {
                    int x0 = (int)((long)tx * image.Width / w), x1 = Math.Max(x0 + 1, (int)((long)(tx + 1) * image.Width / w));
                    // At most about 16 × 16 samples per cell: enough for a mean, and fast on huge scans.
                    int sy = Math.Max(1, (y1 - y0) / 16), sx = Math.Max(1, (x1 - x0) / 16);
                    double r = 0, g = 0, b = 0;
                    int n = 0;
                    for (int y = y0; y < y1; y += sy)
                        for (int x = x0; x < x1; x += sx, n++)
                        {
                            long o = ((long)y * image.Width + x) * 3;
                            r += _decode[image.Pixels[o]];
                            g += _decode[image.Pixels[o + 1]];
                            b += _decode[image.Pixels[o + 2]];
                        }
                    int i = ty * w + tx;
                    buffer[i] = (float)(r / n);
                    buffer[h * w + i] = (float)(g / n);
                    buffer[2 * h * w + i] = (float)(b / n);
                }
            });
            buffer.CopyTo(t.Buffer.Span);
            return t;
        }

        /// <summary>
        /// Whether a picture is black and white (or nearly: a toned print counts too): the mean distance of its colours
        /// from their own mean, in a and b, on a small copy.
        /// </summary>
        public static bool IsMonochrome(RgbImage image)
        {
            var t = ShrinkLinear(image, 96, 96).Buffer.Span;
            int n = 96 * 96;
            var a = new double[n];
            var b = new double[n];
            double ma = 0, mb = 0;
            for (int i = 0; i < n; i++)
            {
                (a[i], b[i]) = Chroma(t[i], t[n + i], t[2 * n + i]);
                ma += a[i];
                mb += b[i];
            }
            ma /= n;
            mb /= n;
            double spread = 0;
            for (int i = 0; i < n; i++) spread += Math.Sqrt((a[i] - ma) * (a[i] - ma) + (b[i] - mb) * (b[i] - mb));
            return spread / n < MonochromeSpread;
        }

        /// <summary>Mean spread of a and b below which a picture counts as black and white (colour photos: 10 and up).</summary>
        public const double MonochromeSpread = 3;
    }

    /// <summary>
    /// Colours a black and white picture with DDColor (paper tiny, Apache-2.0, converted by
    /// <c>tools\ai\convert_ddcolor.py</c>): the network sees the picture in grey at 512 × 512 and gives a and b; the
    /// picture keeps its own lightness, pixel by pixel, with the colours spread over it (bilinear).
    /// </summary>
    public sealed class Colorizer : IDisposable
    {
        public const string Model = "ddcolor-tiny.onnx";
        private const int Side = 512;

        private readonly OnnxModel _model;

        public string Device => _model.Device;

        public Colorizer(bool cpuOnly = false)
        {
            _model = new OnnxModel(Model, cpuOnly);
        }

        /// <summary>Colours the picture in place.</summary>
        public void Run(RgbImage image, Action<double> progress = null)
        {
            var small = ColorMath.ShrinkLinear(image, Side, Side);
            var grey = new DenseTensor<float>(new[] { 1, 3, Side, Side });
            int n = Side * Side;
            for (int i = 0; i < n; i++)
            {
                double y = ColorMath.Luma[0] * small.Buffer.Span[i] + ColorMath.Luma[1] * small.Buffer.Span[n + i] +
                           ColorMath.Luma[2] * small.Buffer.Span[2 * n + i];
                float s = ColorMath.Encode(y) / 65535f;
                grey.Buffer.Span[i] = grey.Buffer.Span[n + i] = grey.Buffer.Span[2 * n + i] = s;
            }
            progress?.Invoke(0.1);
            var ab = _model.Run(grey).Buffer.ToArray();
            progress?.Invoke(0.6);

            int w = image.Width, h = image.Height, done = 0;
            Parallel.For(0, h, py =>
            {
                double fy = Math.Max(0, Math.Min(Side - 1.001, (py + 0.5) * Side / h - 0.5));
                int y0 = (int)fy;
                double wy = fy - y0;
                for (int px = 0; px < w; px++)
                {
                    double fx = Math.Max(0, Math.Min(Side - 1.001, (px + 0.5) * Side / w - 0.5));
                    int x0 = (int)fx;
                    double wx = fx - x0;
                    int i00 = y0 * Side + x0;
                    double a = Bilinear(ab, i00, wx, wy), b = Bilinear(ab, n + i00, wx, wy);
                    long o = ((long)py * w + px) * 3;
                    double lum = ColorMath.Luma[0] * ColorMath.Linear(image.Pixels[o]) + ColorMath.Luma[1] * ColorMath.Linear(image.Pixels[o + 1]) +
                                 ColorMath.Luma[2] * ColorMath.Linear(image.Pixels[o + 2]);
                    var (r, g, bl) = ColorMath.FromLab(ColorMath.Lightness(lum), a, b);
                    image.Pixels[o] = ColorMath.Encode(r);
                    image.Pixels[o + 1] = ColorMath.Encode(g);
                    image.Pixels[o + 2] = ColorMath.Encode(bl);
                }
                int d = System.Threading.Interlocked.Increment(ref done);
                if (d % 256 == 0) progress?.Invoke(0.6 + 0.4 * d / h);
            });
        }

        private static double Bilinear(float[] p, int i, double wx, double wy) =>
            (p[i] * (1 - wx) + p[i + 1] * wx) * (1 - wy) + (p[i + Side] * (1 - wx) + p[i + Side + 1] * wx) * wy;

        public void Dispose() => _model.Dispose();
    }

    /// <summary>
    /// Finds and removes a colour cast with our own network (<c>wb-detect.onnx</c>, trained by
    /// <c>tools\ai\wb_train.py</c> on well-balanced photos given random casts): it gives the colour of the light the
    /// picture seems to have, and the picture is divided by it on the linear channels, keeping the lightness of greys.
    /// </summary>
    public sealed class CastRemover : IDisposable
    {
        public const string Model = "wb-detect.onnx";
        private const int Side = 128;

        private readonly OnnxModel _model;

        public string Device => _model.Device;

        public CastRemover(bool cpuOnly = false)
        {
            _model = new OnnxModel(Model, cpuOnly);
        }

        /// <summary>The gains on R, G, B that remove the cast, at full strength.</summary>
        public double[] Gains(RgbImage image)
        {
            var light = _model.Run(ColorMath.ShrinkLinear(image, Side, Side)).Buffer.ToArray();
            double lum = 0;
            for (int c = 0; c < 3; c++) lum += ColorMath.Luma[c] * light[c];
            var g = new double[3];
            for (int c = 0; c < 3; c++) g[c] = lum / Math.Max(1e-4, light[c]);
            return g;
        }

        /// <summary>Removes the cast in place; <paramref name="strength"/> 0 to 1 goes from nothing to all of it.</summary>
        public double[] Run(RgbImage image, double strength = 1, Action<double> progress = null)
        {
            var g = Gains(image);
            for (int c = 0; c < 3; c++) g[c] = Math.Pow(g[c], strength);
            int w = image.Width, h = image.Height, done = 0;
            Parallel.For(0, h, y =>
            {
                long o = (long)y * w * 3;
                for (int i = 0; i < w * 3; i++)
                    image.Pixels[o + i] = ColorMath.Encode(ColorMath.Linear(image.Pixels[o + i]) * g[i % 3]);
                int d = System.Threading.Interlocked.Increment(ref done);
                if (d % 256 == 0) progress?.Invoke((double)d / h);
            });
            return g;
        }

        public void Dispose() => _model.Dispose();
    }
}
