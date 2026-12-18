using System;
using System.Collections.Generic;
using System.Linq;

namespace ScanGearTwo.App
{
    /// <summary>
    /// Levels and tone curve of a preview, applied the same way to its scans. They work on the tones as seen (the sRGB
    /// curve, 0 … 1): first the levels of each channel, then those of all three (black, white and middle-grey
    /// gamma, as in image programs), then the curve. Index 0 of the levels is all three channels, 1–3 red, green, blue.
    /// </summary>
    internal sealed class Tones
    {
        public readonly double[] Black = new double[4];
        public readonly double[] White = { 1, 1, 1, 1 };

        /// <summary>Above 1 lighter middle tones, below darker: the output is u^(1/gamma).</summary>
        public readonly double[] Gamma = { 1, 1, 1, 1 };

        /// <summary>Points of the curve (x in, y out), sorted by x; the first and the last stay at x 0 and 1.</summary>
        public List<(double X, double Y)> Curve = new List<(double, double)> { (0, 0), (1, 1) };

        public static readonly (string Name, (double X, double Y)[] Points)[] Presets =
        {
            ("Lineare", new[] { (0.0, 0.0), (1.0, 1.0) }),
            ("Più chiara", new[] { (0.0, 0.0), (0.45, 0.58), (1.0, 1.0) }),
            ("Più scura", new[] { (0.0, 0.0), (0.55, 0.42), (1.0, 1.0) }),
            ("Più contrasto", new[] { (0.0, 0.0), (0.25, 0.18), (0.75, 0.82), (1.0, 1.0) }),
            ("Meno contrasto", new[] { (0.0, 0.0), (0.25, 0.31), (0.75, 0.69), (1.0, 1.0) }),
        };

        public bool IsNone =>
            Black.All(b => b == 0) && White.All(w => w == 1) && Gamma.All(g => g == 1) &&
            Curve.Count == 2 && Curve[0] == (0, 0) && Curve[1] == (1, 1);

        public Tones Clone()
        {
            var t = new Tones { Curve = new List<(double, double)>(Curve) };
            Array.Copy(Black, t.Black, 4);
            Array.Copy(White, t.White, 4);
            Array.Copy(Gamma, t.Gamma, 4);
            return t;
        }

        /// <summary>A tone as seen (0 … 1) of channel <paramref name="c"/> (0 red, 1 green, 2 blue) after levels and curve.</summary>
        public double Map(int c, double e) => CurveAt(Level(0, Level(c + 1, e)));

        private double Level(int i, double e)
        {
            double u = (e - Black[i]) / Math.Max(1e-4, White[i] - Black[i]);
            u = u <= 0 ? 0 : u >= 1 ? 1 : u;
            return Gamma[i] == 1 ? u : Math.Pow(u, 1 / Gamma[i]);
        }

        /// <summary>
        /// The curve through its points: monotone cubic (Fritsch–Carlson), so that it never overshoots between them
        /// and a rising curve stays rising.
        /// </summary>
        public double CurveAt(double x)
        {
            var p = Curve;
            if (p.Count == 2 && p[0] == (0, 0) && p[1] == (1, 1)) return x;
            if (x <= p[0].X) return Clamp(p[0].Y);
            if (x >= p[p.Count - 1].X) return Clamp(p[p.Count - 1].Y);
            int n = p.Count;
            var d = new double[n - 1];
            for (int i = 0; i < n - 1; i++) d[i] = (p[i + 1].Y - p[i].Y) / Math.Max(1e-6, p[i + 1].X - p[i].X);
            var m = new double[n];
            m[0] = d[0];
            m[n - 1] = d[n - 2];
            for (int i = 1; i < n - 1; i++) m[i] = d[i - 1] * d[i] <= 0 ? 0 : (d[i - 1] + d[i]) / 2;
            for (int i = 0; i < n - 1; i++)
            {
                if (d[i] == 0) { m[i] = m[i + 1] = 0; continue; }
                double a = m[i] / d[i], b = m[i + 1] / d[i], s = a * a + b * b;
                if (s > 9)
                {
                    double t = 3 / Math.Sqrt(s);
                    m[i] = t * a * d[i];
                    m[i + 1] = t * b * d[i];
                }
            }
            int k = 0;
            while (x > p[k + 1].X) k++;
            double h = p[k + 1].X - p[k].X, u = (x - p[k].X) / h, u2 = u * u, u3 = u2 * u;
            double y = (2 * u3 - 3 * u2 + 1) * p[k].Y + (u3 - 2 * u2 + u) * h * m[k] + (-2 * u3 + 3 * u2) * p[k + 1].Y + (u3 - u2) * h * m[k + 1];
            return Clamp(y);
        }

        private static double Clamp(double v) => v < 0 ? 0 : v > 1 ? 1 : v;

        /// <summary>The whole of it as a table per channel, linear 16 bit in and out (the rows of a scan are linear).</summary>
        public ushort[][] Lut()
        {
            var lut = new ushort[3][];
            for (int c = 0; c < 3; c++)
            {
                lut[c] = new ushort[65536];
                for (int v = 0; v < 65536; v++) lut[c][v] = ColorSpaces.Decode16(Map(c, ImageSaver.Srgb16[v] / 65535.0));
            }
            return lut;
        }

        // ---- Saved in a preset or kept between sessions: "b0 w0 g0 … ; x:y x:y …" ----

        public override string ToString()
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            string levels = string.Join(" ", Enumerable.Range(0, 4).Select(i => string.Format(inv, "{0:0.####} {1:0.####} {2:0.####}", Black[i], White[i], Gamma[i])));
            return levels + ";" + string.Join(" ", Curve.Select(q => string.Format(inv, "{0:0.####}:{1:0.####}", q.X, q.Y)));
        }

        public static Tones Parse(string text)
        {
            var t = new Tones();
            try
            {
                var inv = System.Globalization.CultureInfo.InvariantCulture;
                var parts = text.Split(';');
                var n = parts[0].Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(s => double.Parse(s, inv)).ToArray();
                for (int i = 0; i < 4 && i * 3 + 2 < n.Length; i++) (t.Black[i], t.White[i], t.Gamma[i]) = (n[i * 3], n[i * 3 + 1], n[i * 3 + 2]);
                if (parts.Length > 1)
                {
                    var points = parts[1].Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
                        .Select(s => s.Split(':')).Select(a => (double.Parse(a[0], inv), double.Parse(a[1], inv))).ToList();
                    if (points.Count >= 2) t.Curve = points;
                }
            }
            catch (FormatException) { return new Tones(); }
            catch (IndexOutOfRangeException) { return new Tones(); }
            return t;
        }
    }
}
