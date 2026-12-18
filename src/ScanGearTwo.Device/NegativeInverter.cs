using System;

namespace ScanGearTwo.Device
{
    /// <summary>
    /// Turns a colour negative into a positive, our own way (Canon's inversion is in its application, not in the
    /// protocol). The film's density grows with the log of the light the scene gave it, so in log space a negative is
    /// the scene upside down, with a different contrast in each layer and the orange mask on top. For each channel:
    /// - the densest part of the frame (scene highlights, low transmission <c>Thick</c>) becomes white;
    /// - the thinnest part (scene shadows, high transmission <c>Thin</c>) becomes <see cref="Black"/>;
    /// - in between, out = (Thick / v)^k, with k such that Thin lands on Black: a straight line in log space.
    /// Fitting each channel to its own range takes the mask and the layer contrasts out together, and grey comes out grey
    /// where the frame has both ends of the range. The output is linear light, like the input.
    /// A black-and-white negative has no mask and one layer: it is measured and inverted on the mean of the three channels
    /// (less noise than any one of them), and comes out grey (<see cref="Monochrome"/>).
    /// </summary>
    public sealed class NegativeInverter
    {
        /// <summary>Linear level the thinnest part of the frame comes out at: 1/256, about 13 of 255 in sRGB.</summary>
        public const double Black = 1.0 / 256;

        /// <summary>Share of the pixels left past either end of the range in each channel: specks and the film edge.</summary>
        public const double Clip = 0.002;

        /// <summary>Margin of the frame left out of the measure, on each side: the edge of the opening and of the picture.</summary>
        public const double Margin = 0.05;

        private readonly ushort[][] _lut = new ushort[3][];

        /// <param name="thick">Per channel, the level of the densest part (white in the positive).</param>
        /// <param name="thin">Per channel, the level of the thinnest part (black in the positive).</param>
        /// <param name="black">Level of the thinnest part, <see cref="Black"/> unless chosen.</param>
        /// <param name="monochrome">A black-and-white negative: the range of the mean of the channels, the same three times.</param>
        public NegativeInverter(double[] thick, double[] thin, double black = Black, bool monochrome = false)
        {
            Thick = (double[])thick.Clone();
            Thin = (double[])thin.Clone();
            Monochrome = monochrome;
            for (int c = 0; c < 3; c++)
            {
                double lo = Math.Max(1, Thick[c]), hi = Math.Max(lo * 1.05, Thin[c]);
                double k = Math.Log(1 / black) / Math.Log(hi / lo);
                var lut = _lut[c] = new ushort[65536];
                for (int v = 0; v < 65536; v++)
                {
                    double o = v <= lo ? 1 : Math.Pow(lo / v, k);
                    lut[v] = (ushort)Math.Round(o * 65535);
                }
            }
        }

        public double[] Thick { get; }
        public double[] Thin { get; }
        public bool Monochrome { get; }

        /// <summary>
        /// Largest ratio between the channels at the thin end below which a negative counts as black and white. Colour
        /// negatives measured 3.3 between red and blue there (the orange mask); a black-and-white one has no mask, and
        /// after shading its channels read alike.
        /// </summary>
        public const double MonochromeRatio = 1.35;

        /// <summary>Whether a negative measured in colour looks black and white: its channels nearly equal at the thin end.</summary>
        public bool LooksMonochrome => Math.Max(Thin[0], Math.Max(Thin[1], Thin[2])) <
            MonochromeRatio * Math.Max(1, Math.Min(Thin[0], Math.Min(Thin[1], Thin[2])));

        /// <summary>
        /// Measures the range of each channel inside a window of an image (linear RGB 16 bit, pixel coordinates), leaving
        /// out <see cref="Margin"/> on each side and <see cref="Clip"/> of the pixels at either end.
        /// </summary>
        public static NegativeInverter Measure(ushort[] rgb, int width, int height, int x, int y, int w, int h, double black = Black,
            bool monochrome = false)
        {
            int mx = (int)(w * Margin), my = (int)(h * Margin);
            int x0 = Math.Max(0, x + mx), x1 = Math.Min(width, x + w - mx);
            int y0 = Math.Max(0, y + my), y1 = Math.Min(height, y + h - my);
            if (x1 <= x0 || y1 <= y0) (x0, x1, y0, y1) = (0, width, 0, height);
            var hist = new long[3][];
            for (int c = 0; c < 3; c++) hist[c] = new long[65536];
            for (int yy = y0; yy < y1; yy++)
                for (int xx = x0; xx < x1; xx++)
                {
                    long p = ((long)yy * width + xx) * 3;
                    if (monochrome) hist[0][(rgb[p] + rgb[p + 1] + rgb[p + 2]) / 3]++;
                    else for (int c = 0; c < 3; c++) hist[c][rgb[p + c]]++;
                }
            long n = (long)(x1 - x0) * (y1 - y0), skip = (long)(n * Clip);
            var thick = new double[3];
            var thin = new double[3];
            for (int c = 0; c < 3; c++)
            {
                thick[c] = Percentile(hist[monochrome ? 0 : c], skip);
                thin[c] = Percentile(hist[monochrome ? 0 : c], n - 1 - skip);
            }
            return new NegativeInverter(thick, thin, black, monochrome);
        }

        /// <summary>The level of the pixel at <paramref name="rank"/> (0 = darkest).</summary>
        private static int Percentile(long[] hist, long rank)
        {
            long acc = 0;
            for (int v = 0; v < hist.Length; v++)
            {
                acc += hist[v];
                if (acc > rank) return v;
            }
            return hist.Length - 1;
        }

        /// <summary>Inverts a row of linear RGB in place.</summary>
        public void Row(ushort[] rgb, int pixels)
        {
            if (Monochrome)
            {
                for (int i = 0; i < pixels * 3; i += 3)
                    rgb[i] = rgb[i + 1] = rgb[i + 2] = _lut[0][(rgb[i] + rgb[i + 1] + rgb[i + 2]) / 3];
                return;
            }
            for (int i = 0; i < pixels * 3; i += 3)
            {
                rgb[i] = _lut[0][rgb[i]];
                rgb[i + 1] = _lut[1][rgb[i + 1]];
                rgb[i + 2] = _lut[2][rgb[i + 2]];
            }
        }

        public override string ToString() =>
            Monochrome ? $"b/n, denso {Thick[0]:0}, chiaro {Thin[0]:0}"
                : $"denso {Thick[0]:0}/{Thick[1]:0}/{Thick[2]:0}, chiaro {Thin[0]:0}/{Thin[1]:0}/{Thin[2]:0}";
    }
}
