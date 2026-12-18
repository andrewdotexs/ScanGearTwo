using System;
using System.Collections.Generic;
using System.Linq;

namespace ScanGearTwo.Device
{
    /// <summary>
    /// Multi-exposure: a read with the normal exposure and one of the same area with the exposure × F and the same AFE,
    /// both shaded with the same white. In the second the bare glass and the thin film saturate, but the dense parts get
    /// F times the light, well above the noise of the AFE. Where the second read is valid it replaces the first, scaled
    /// back by the factor measured between them; towards saturation the two are blended.
    /// </summary>
    public sealed class ExposureMerge
    {
        /// <summary>Level of the long read (shaded, 16 bit) up to which it is used alone, and from which it is not used.</summary>
        public const double Full = 0.75 * 65535, None = 0.9 * 65535;

        /// <summary>Levels of the normal read between which the factor is measured: above the noise, below saturation.</summary>
        private const double MeasureLow = 2000;

        /// <summary>Largest shift between the two reads looked for, in pixels: rows and columns.</summary>
        public const int MaxShiftY = 8, MaxShiftX = 2;

        private ExposureMerge(double[] factor, int shiftY, int shiftX)
        {
            Factor = factor;
            ShiftY = shiftY;
            ShiftX = shiftX;
        }

        /// <summary>Per channel, long read / normal read.</summary>
        public double[] Factor { get; }

        /// <summary>Pixel (x, y) of the normal read is at (x + ShiftX, y + ShiftY) in the long read.</summary>
        public int ShiftY { get; }
        public int ShiftX { get; }

        /// <summary>
        /// Measures shift and factor between a normal read <paramref name="a"/> and a long one <paramref name="b"/>
        /// (linear RGB 16 bit, same size) taken with the exposure × <paramref name="nominal"/>.
        /// </summary>
        public static ExposureMerge Measure(ushort[] a, ushort[] b, int width, int height, double nominal)
        {
            double high = Full / nominal;
            // Shift: the one where b / nominal comes closest to a, over a grid of pixels in the middle where both are valid.
            var samples = new List<(int X, int Y)>();
            for (int y = height / 10; y < height - height / 10; y += 3)
                for (int x = width / 10; x < width - width / 10; x += 3)
                {
                    int g = a[((long)y * width + x) * 3 + 1];
                    if (g > MeasureLow && g < high) samples.Add((x, y));
                }
            int bestY = 0, bestX = 0;
            double best = double.MaxValue;
            for (int dy = -MaxShiftY; dy <= MaxShiftY; dy++)
                for (int dx = -MaxShiftX; dx <= MaxShiftX; dx++)
                {
                    double sum = 0;
                    int n = 0;
                    foreach (var (x, y) in samples)
                    {
                        int yb = y + dy, xb = x + dx;
                        if (yb < 0 || yb >= height || xb < 0 || xb >= width) continue;
                        long pa = ((long)y * width + x) * 3 + 1, pb = ((long)yb * width + xb) * 3 + 1;
                        sum += Math.Abs(b[pb] / nominal - a[pa]);
                        n++;
                    }
                    if (n > 0 && sum / n < best) (best, bestY, bestX) = (sum / n, dy, dx);
                }

            // Factor: the median of b / a per channel, with the shift, where both are valid.
            var factor = new double[3];
            for (int c = 0; c < 3; c++)
            {
                var ratios = new List<double>();
                for (int y = 0; y < height; y += 2)
                {
                    int yb = y + bestY;
                    if (yb < 0 || yb >= height) continue;
                    for (int x = 0; x < width; x += 2)
                    {
                        int xb = x + bestX;
                        if (xb < 0 || xb >= width) continue;
                        int va = a[((long)y * width + x) * 3 + c];
                        if (va <= MeasureLow || va >= high) continue;
                        ratios.Add(b[((long)yb * width + xb) * 3 + c] / (double)va);
                    }
                }
                ratios.Sort();
                factor[c] = ratios.Count > 100 ? ratios[ratios.Count / 2] : nominal;
            }
            return new ExposureMerge(factor, bestY, bestX);
        }

        /// <summary>
        /// One pixel sample: the long read scaled back where it is valid, the normal read where it saturates, blended in
        /// between.
        /// </summary>
        public ushort Sample(int c, ushort normal, ushort longer)
        {
            if (longer <= Full) return Clamp(longer / Factor[c]);
            if (longer >= None) return normal;
            double w = (None - longer) / (None - Full);
            return Clamp(w * longer / Factor[c] + (1 - w) * normal);
        }

        /// <summary>Merges whole images, the long one shifted as measured. Where it is missing (edges) the normal read stays.</summary>
        public ushort[] Merge(ushort[] a, ushort[] b, int width, int height)
        {
            var o = (ushort[])a.Clone();
            for (int y = 0; y < height; y++)
            {
                int yb = y + ShiftY;
                if (yb < 0 || yb >= height) continue;
                for (int x = 0; x < width; x++)
                {
                    int xb = x + ShiftX;
                    if (xb < 0 || xb >= width) continue;
                    long pa = ((long)y * width + x) * 3, pb = ((long)yb * width + xb) * 3;
                    for (int c = 0; c < 3; c++) o[pa + c] = Sample(c, a[pa + c], b[pb + c]);
                }
            }
            return o;
        }

        /// <summary>
        /// Per channel, the spread (standard deviation) of normal − long / factor over pixels of the normal read between
        /// <paramref name="low"/> and <paramref name="high"/>: about the noise of the normal read there, since the long
        /// one has less.
        /// </summary>
        public double[] Noise(ushort[] a, ushort[] b, int width, int height, int low, int high)
        {
            var spread = new double[3];
            for (int c = 0; c < 3; c++)
            {
                double s = 0, s2 = 0;
                long n = 0;
                for (int y = 0; y < height; y++)
                {
                    int yb = y + ShiftY;
                    if (yb < 0 || yb >= height) continue;
                    for (int x = 0; x < width; x++)
                    {
                        int xb = x + ShiftX;
                        if (xb < 0 || xb >= width) continue;
                        int va = a[((long)y * width + x) * 3 + c];
                        if (va < low || va >= high) continue;
                        double d = va - b[((long)yb * width + xb) * 3 + c] / Factor[c];
                        s += d;
                        s2 += d * d;
                        n++;
                    }
                }
                spread[c] = n > 1 ? Math.Sqrt(Math.Max(0, s2 / n - (s / n) * (s / n))) : double.NaN;
            }
            return spread;
        }

        private static ushort Clamp(double v) => (ushort)Math.Max(0, Math.Min(65535, Math.Round(v)));

        public override string ToString() =>
            $"fattore {Factor[0]:0.000}/{Factor[1]:0.000}/{Factor[2]:0.000}, spostamento {ShiftX} colonne, {ShiftY} righe";
    }
}
