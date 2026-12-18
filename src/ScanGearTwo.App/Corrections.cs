using System;

namespace ScanGearTwo.App
{
    /// <summary>
    /// The automatic corrections of the scan settings, measured on the preview and applied the same way to the scan
    /// (rows linear 16 bit):
    /// - <b>faded colours</b>: each channel stretched between its darkest and its lightest tones (the dyes of old
    ///   prints and slides fade unevenly, and the picture drifts to one colour);
    /// - <b>backlight</b>: the dark parts lifted, the light ones left, following a very blurred copy of the preview, so
    ///   that a face against the sky comes out without flattening the whole picture.
    /// </summary>
    internal static class Corrections
    {
        /// <summary>Strength of the choices None, Little, Medium, Much (index 0–3).</summary>
        public static readonly double[] Strength = { 0, 0.4, 0.7, 1 };

        /// <summary>Share of pixels left out at each end when the darkest and the lightest tones are measured.</summary>
        private const double Tail = 0.005;

        /// <summary>
        /// The faded-colour table of the preview pixels in [x0, x1) × [y0, y1): per channel, the tones as seen go from
        /// their darkest (0.5 %) to black and from their lightest to white, by <paramref name="strength"/>.
        /// </summary>
        public static ushort[][] FadeLut(ushort[] linear, int width, int x0, int y0, int x1, int y1, double strength)
        {
            var lut = new ushort[3][];
            var count = new int[3, 1024];
            int total = 0;
            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++, total++)
                {
                    long o = ((long)y * width + x) * 3;
                    for (int c = 0; c < 3; c++) count[c, ImageSaver.Srgb16[linear[o + c]] >> 6]++;
                }
            for (int c = 0; c < 3; c++)
            {
                double lo = 0, hi = 1;
                if (total > 100)
                {
                    int sum = 0, i = 0;
                    while (i < 1023 && (sum += count[c, i]) < total * Tail) i++;
                    lo = i / 1023.0;
                    sum = 0;
                    i = 1023;
                    while (i > 0 && (sum += count[c, i]) < total * Tail) i--;
                    hi = i / 1023.0;
                    if (hi - lo < 0.1) (lo, hi) = (0, 1);   // nearly one tone (a blank area): nothing to stretch
                }
                lo *= strength;
                hi = 1 - (1 - hi) * strength;
                lut[c] = new ushort[65536];
                for (int v = 0; v < 65536; v++)
                {
                    double e = (ImageSaver.Srgb16[v] / 65535.0 - lo) / (hi - lo);
                    lut[c][v] = ColorSpaces.Decode16(e);
                }
            }
            return lut;
        }

        /// <summary>
        /// Gain of the backlight correction from a very blurred luminance of the preview: 1 in the light parts and the
        /// middle tones, rising in the dark parts up to ×4.
        /// </summary>
        public sealed class Backlight
        {
            /// <summary>Luminance (linear) below which the dark parts are lifted: middle grey.</summary>
            private const double Middle = 0.18;

            private readonly float[] _gain;
            public int Width { get; }
            public int Height { get; }

            /// <param name="linear">The preview, linear RGB 16 bit, as corrected so far.</param>
            /// <param name="strength">0 … 1.</param>
            public Backlight(ushort[] linear, int width, int height, double strength)
            {
                Width = width;
                Height = height;
                var l = new float[width * height];
                for (int i = 0; i < l.Length; i++)
                {
                    long o = (long)i * 3;
                    l[i] = (float)((0.2126 * linear[o] + 0.7152 * linear[o + 1] + 0.0722 * linear[o + 2]) / 65535);
                }
                // A blur of about 3 % of the picture: the light of the scene, not its details. Three box passes ≈ Gaussian.
                int r = Math.Max(1, (int)(Math.Max(width, height) * 0.03));
                for (int pass = 0; pass < 3; pass++)
                {
                    BoxRows(l, width, height, r);
                    BoxColumns(l, width, height, r);
                }
                double p = 0.6 * strength;
                _gain = new float[l.Length];
                for (int i = 0; i < l.Length; i++)
                    _gain[i] = l[i] >= Middle ? 1 : (float)Math.Min(4, Math.Pow(Math.Max(l[i], 0.002) / Middle, -p));
            }

            /// <summary>The gain at a point of the preview (pixels, fractions allowed), bilinear.</summary>
            public float Gain(double x, double y)
            {
                x = Math.Max(0, Math.Min(Width - 1.001, x - 0.5));
                y = Math.Max(0, Math.Min(Height - 1.001, y - 0.5));
                int x0 = (int)x, y0 = (int)y;
                float fx = (float)(x - x0), fy = (float)(y - y0);
                int i = y0 * Width + x0;
                float top = _gain[i] + (_gain[i + 1] - _gain[i]) * fx;
                float bottom = _gain[i + Width] + (_gain[i + Width + 1] - _gain[i + Width]) * fx;
                return top + (bottom - top) * fy;
            }

            /// <summary>A linear row whose pixel x is at preview point (x0 + x·step, py), lifted in place.</summary>
            public void Row(ushort[] rgb, int pixels, double x0, double step, double py)
            {
                for (int x = 0; x < pixels; x++)
                {
                    float g = Gain(x0 + x * step, py);
                    if (g == 1) continue;
                    int o = x * 3;
                    // The same gain on the three channels keeps the colour; a channel that would clip is held back.
                    int max = Math.Max(rgb[o], Math.Max(rgb[o + 1], rgb[o + 2]));
                    if (max * g > 65535) g = 65535f / Math.Max(1, max);
                    rgb[o] = (ushort)(rgb[o] * g);
                    rgb[o + 1] = (ushort)(rgb[o + 1] * g);
                    rgb[o + 2] = (ushort)(rgb[o + 2] * g);
                }
            }

            private static void BoxRows(float[] a, int w, int h, int r)
            {
                var row = new float[w];
                for (int y = 0; y < h; y++)
                {
                    int o = y * w;
                    double sum = 0;
                    for (int x = -r; x <= r; x++) sum += a[o + Math.Max(0, Math.Min(w - 1, x))];
                    for (int x = 0; x < w; x++)
                    {
                        row[x] = (float)(sum / (2 * r + 1));
                        sum += a[o + Math.Min(w - 1, x + r + 1)] - a[o + Math.Max(0, x - r)];
                    }
                    Array.Copy(row, 0, a, o, w);
                }
            }

            private static void BoxColumns(float[] a, int w, int h, int r)
            {
                var col = new float[h];
                for (int x = 0; x < w; x++)
                {
                    double sum = 0;
                    for (int y = -r; y <= r; y++) sum += a[Math.Max(0, Math.Min(h - 1, y)) * w + x];
                    for (int y = 0; y < h; y++)
                    {
                        col[y] = (float)(sum / (2 * r + 1));
                        sum += a[Math.Min(h - 1, y + r + 1) * w + x] - a[Math.Max(0, y - r) * w + x];
                    }
                    for (int y = 0; y < h; y++) a[y * w + x] = col[y];
                }
            }
        }
    }
}
