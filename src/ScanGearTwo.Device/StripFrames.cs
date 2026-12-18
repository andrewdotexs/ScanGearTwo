using System;
using System.Collections.Generic;

namespace ScanGearTwo.Device
{
    /// <summary>
    /// The frames of a strip fitted to the film, from a read of the film window (the preview). A fixed window cannot
    /// do it (2/11/2026):
    /// - across the strip, the holder lies a little askew on the glass (0.3°: the opening 0.6 mm further left at frame 4
    ///   than at frame 1), and the frame window is wider than the opening (3192 against 3080), so it always took in
    ///   some of the plastic;
    /// - along the strip, the frames are where the camera put them: 4560 high (36.2 mm) against the 4496 of the window,
    ///   with gaps between them up to 50 off the fixed pitch, so the window cut the picture above or below.
    /// For each frame the columns lit through the film between the dark plastic on either side give X and width; the
    /// gaps above and below it (unexposed film between frames, the holder or the end of the strip: rows of one even
    /// level across the opening) give Y and height.
    /// </summary>
    public sealed class StripFrames
    {
        /// <summary>
        /// Light through the film over the bare glass below which a column counts as plastic, in the brightest channel
        /// averaged over the frame: the holder lets through at most 0.003, a negative more than 0.15.
        /// </summary>
        private const double OpeningLight = 0.03;

        /// <summary>
        /// Margin left inside the opening on either side: the tilt of the holder moves the edge by about 24 over the
        /// height of a frame, and the edge is found to a preview pixel (8 at 400 dpi).
        /// </summary>
        public const int Inset = 24;

        /// <summary>Widths an opening can have (3080 measured): outside them the edges found are not the opening's.</summary>
        private const int MinOpening = 2800, MaxOpening = 3400;

        /// <summary>Largest distance of the opening from the fixed frame window: the holder found is never further out.</summary>
        private const int MaxShift = 400;

        /// <summary>
        /// Spread across the middle of the opening (standard deviation, over the bare glass) below which a row is a gap
        /// between frames: the gaps measured 0.013–0.015, rows of a picture from 0.05 up.
        /// </summary>
        private const double GapSpread = 0.03;

        /// <summary>Shortest gap, in 1/3200": 4 preview rows, so that an even band inside a picture is not taken for one.</summary>
        private const int MinGap = 32;

        /// <summary>How far from the fixed edge of a frame its gap is looked for: the 50 measured, and room for other cameras.</summary>
        private const int GapSearch = 400;

        private readonly ScanSettings _s;
        private readonly int _unit, _pixels;

        /// <summary>Each row of the read, the brightest channel of each pixel.</summary>
        private readonly List<ushort[]> _rows = new List<ushort[]>();

        /// <param name="s">Settings of the read: it must cover the frames.</param>
        /// <param name="pixels">Pixels per row of the image.</param>
        public StripFrames(ScanSettings s, int pixels)
        {
            _s = s;
            _unit = 3200 / s.Dpi;
            _pixels = pixels;
        }

        /// <summary>Adds the next shaded row (linear RGB, bare glass at <see cref="Film.ShadingTarget"/>).</summary>
        public void Add(int y, ushort[] rgb)
        {
            var row = new ushort[_pixels];
            for (int x = 0; x < _pixels; x++)
                row[x] = Math.Max(rgb[x * 3], Math.Max(rgb[x * 3 + 1], rgb[x * 3 + 2]));
            _rows.Add(row);
        }

        /// <summary>Window of frame <paramref name="n"/> (1–4) on the film, or the fixed one where no edge is found.</summary>
        public (int X, int Y, int Width, int Height) Window(int n)
        {
            var f = Film.Frame(n);
            var (x, width) = Across(f);
            int top = Edge(f.Y, +1, x, width) ?? f.Y;
            int bottom = Edge(f.Y + f.Height, -1, x, width) ?? f.Y + f.Height;
            if (bottom - top < f.Height / 2) (top, bottom) = (f.Y, f.Y + f.Height);
            return (x, top, width, bottom - top);
        }

        /// <summary>X and width inside the opening of the holder, from the middle 80 % of the fixed window's rows.</summary>
        private (int X, int Width) Across((int X, int Y, int Width, int Height) f)
        {
            int y0 = Row(f.Y + f.Height / 10), y1 = Row(f.Y + f.Height - f.Height / 10);
            if (y1 <= y0) return (f.X, f.Width);
            var sum = new double[_pixels];
            for (int y = y0; y < y1; y++)
                for (int x = 0; x < _pixels; x++) sum[x] += _rows[y][x];
            double threshold = OpeningLight * Film.ShadingTarget * (y1 - y0);
            int c = Column(f.X + f.Width / 2);
            if (c < 0 || c >= _pixels || sum[c] < threshold) return (f.X, f.Width);
            int l = c, r = c;
            while (l > 0 && sum[l - 1] >= threshold) l--;
            while (r < _pixels - 1 && sum[r + 1] >= threshold) r++;
            int x0 = _s.X + l * _unit, x1 = _s.X + (r + 1) * _unit;
            if (x1 - x0 < MinOpening || x1 - x0 > MaxOpening || Math.Abs(x0 + (x1 - x0) / 2 - (f.X + f.Width / 2)) > MaxShift)
                return (f.X, f.Width);
            return (x0 + Inset, x1 - x0 - 2 * Inset);
        }

        /// <summary>
        /// The edge of the picture near <paramref name="expected"/>: where the gap closest to it ends, going towards the
        /// picture (<paramref name="inwards"/> +1 for the top edge, −1 for the bottom one); null when there is no gap.
        /// </summary>
        private int? Edge(int expected, int inwards, int x, int width)
        {
            // The middle 80 % of the width: near the plastic the light falls off, and a gap row there spread 1700 instead
            // of 700.
            int c0 = Math.Max(0, Column(x + width / 10)), c1 = Math.Min(_pixels, Column(x + width - width / 10));
            if (c1 - c0 < 16) return null;
            int y0 = Math.Max(0, Row(expected - GapSearch)), y1 = Math.Min(_rows.Count, Row(expected + GapSearch));
            double limit = GapSpread * Film.ShadingTarget;
            var gap = new bool[y1 - y0];
            for (int y = y0; y < y1; y++)
            {
                double s = 0, s2 = 0;
                for (int i = c0; i < c1; i++)
                {
                    double v = _rows[y][i];
                    s += v;
                    s2 += v * v;
                }
                double mean = s / (c1 - c0);
                gap[y - y0] = Math.Sqrt(Math.Max(0, s2 / (c1 - c0) - mean * mean)) < limit;
            }
            // Runs of gap rows long enough; the edge is the row after the run on the picture's side.
            int minRows = (MinGap + _unit - 1) / _unit, best = -1, bestDistance = int.MaxValue;
            for (int i = 0; i < gap.Length;)
            {
                if (!gap[i]) { i++; continue; }
                int j = i;
                while (j < gap.Length && gap[j]) j++;
                if (j - i >= minRows)
                {
                    int edge = _s.Y + (y0 + (inwards > 0 ? j : i)) * _unit;
                    int distance = Math.Abs(edge - expected);
                    if (distance < bestDistance) (best, bestDistance) = (edge, distance);
                }
                i = j;
            }
            return best < 0 ? (int?)null : best;
        }

        private int Row(int y) => (y - _s.Y) / _unit;
        private int Column(int x) => (x - _s.X) / _unit;
    }
}
