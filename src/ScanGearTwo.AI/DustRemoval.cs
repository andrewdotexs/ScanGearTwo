using System;
using System.Collections.Generic;

namespace ScanGearTwo.AI
{
    /// <summary>Which defects to look for: what dust and hairs look like in the image.</summary>
    public enum DustKind
    {
        /// <summary>Lighter than around them: a negative (they hold back light that would have darkened it).</summary>
        Light,
        /// <summary>Darker than around them: slides and prints.</summary>
        Dark,
        Both,
    }

    /// <summary>
    /// Fills dust, hairs and scratches once they are marked (by hand with the retouching brush, or by
    /// <see cref="DustDetector"/>): each defect is filled from its border inwards (each pixel the mean of its known
    /// neighbours), relaxed toward the shading around, then given back the grain of a nearby patch, so the fill does
    /// not look smooth. The 4200F has no infrared channel, so finding them is left to the detector.
    /// </summary>
    public static class DustRemoval
    {
        /// <summary>
        /// Fills the pixels marked in <paramref name="mask"/> (one byte per pixel of the image, 1 = fill) that lie in
        /// the given rectangle, the way found defects are filled. Only that rectangle, widened by the reach of the
        /// grain borrowed, is worked on: for the retouching brush. <paramref name="reach"/> is about the brush radius.
        /// </summary>
        public static void FillRegion(RgbImage image, byte[] mask, int x0, int y0, int x1, int y1, int reach)
        {
            int w = image.Width, h = image.Height, margin = 2 * reach + 8;
            int ax = Math.Max(0, x0 - margin), ay = Math.Max(0, y0 - margin);
            int bx = Math.Min(w - 1, x1 + margin), by = Math.Min(h - 1, y1 + margin);
            int cw = bx - ax + 1, ch = by - ay + 1;
            var part = new RgbImage(cw, ch, image.Dpi);
            var partMask = new byte[(long)cw * ch];
            for (int y = 0; y < ch; y++)
            {
                Array.Copy(image.Pixels, ((long)(ay + y) * w + ax) * 3, part.Pixels, (long)y * cw * 3, cw * 3);
                Array.Copy(mask, (long)(ay + y) * w + ax, partMask, (long)y * cw, cw);
            }
            Fill(part, partMask, reach);
            for (int y = 0; y < ch; y++)
                Array.Copy(part.Pixels, (long)y * cw * 3, image.Pixels, ((long)(ay + y) * w + ax) * 3, cw * 3);
        }

        /// <summary>
        /// Fills the marked pixels: from the border inwards, each the weighted mean of its known neighbours; then the
        /// grain of a nearby unmarked patch (the image minus its 5 × 5 mean) is added on top.
        /// </summary>
        private static void Fill(RgbImage image, byte[] fill, int r)
        {
            int w = image.Width, h = image.Height;
            var px = image.Pixels;
            var known = new bool[fill.LongLength];
            var todo = new List<long>();
            for (long i = 0; i < fill.LongLength; i++)
            {
                known[i] = fill[i] == 0;
                if (!known[i]) todo.Add(i);
            }
            if (todo.Count == 0) return;
            var all = new List<long>(todo);
            // The grain of a pixel (it minus its 5 x 5 mean), to lend to the fills.
            float Grain(int x, int yy, int c)
            {
                float sum = 0;
                int n = 0;
                for (int dy = -2; dy <= 2; dy++)
                    for (int dx = -2; dx <= 2; dx++)
                    {
                        int nx = x + dx, ny = yy + dy;
                        if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                        sum += px[((long)ny * w + nx) * 3 + c];
                        n++;
                    }
                return px[((long)yy * w + x) * 3 + c] - sum / n;
            }
            // Where each pixel borrows its grain from: shifted out of the defect, in the first direction that is clear.
            var lend = new Dictionary<long, long>();
            int reach = 2 * r + 4;
            foreach (long i in todo)
            {
                int x = (int)(i % w), yy = (int)(i / w);
                foreach (var (dx, dy) in new[] { (1, 0), (0, 1), (-1, 0), (0, -1), (1, 1), (-1, -1), (1, -1), (-1, 1) })
                {
                    int nx = x + dx * reach, ny = yy + dy * reach;
                    if (nx < 2 || ny < 2 || nx >= w - 2 || ny >= h - 2) continue;
                    if (fill[(long)ny * w + nx] != 0) continue;
                    lend[i] = (long)ny * w + nx;
                    break;
                }
            }
            var grain = new Dictionary<long, (float, float, float)>();
            foreach (var kv in lend)
            {
                int x = (int)(kv.Value % w), yy = (int)(kv.Value / w);
                grain[kv.Key] = (Grain(x, yy, 0), Grain(x, yy, 1), Grain(x, yy, 2));
            }

            // Onion peel.
            var next = new List<long>();
            var values = new List<(long, float, float, float)>();
            while (todo.Count > 0)
            {
                values.Clear();
                next.Clear();
                foreach (long i in todo)
                {
                    int x = (int)(i % w), yy = (int)(i / w);
                    float s0 = 0, s1 = 0, s2 = 0, wt = 0;
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            if (dx == 0 && dy == 0) continue;
                            int nx = x + dx, ny = yy + dy;
                            if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                            long k = (long)ny * w + nx;
                            if (!known[k]) continue;
                            float q = dx == 0 || dy == 0 ? 1f : 0.7f;
                            s0 += q * px[k * 3]; s1 += q * px[k * 3 + 1]; s2 += q * px[k * 3 + 2];
                            wt += q;
                        }
                    if (wt == 0) next.Add(i);
                    else values.Add((i, s0 / wt, s1 / wt, s2 / wt));
                }
                if (values.Count == 0) break;   // nothing known around: leave it
                foreach (var (i, a, b, c) in values)
                {
                    px[i * 3] = Clamp(a);
                    px[i * 3 + 1] = Clamp(b);
                    px[i * 3 + 2] = Clamp(c);
                    known[i] = true;
                }
                var swap = todo;
                todo = next;
                next = swap;
            }
            // The peel leaves streaks from the corners on a large fill: relaxed toward the smooth surface that joins
            // the border (each pixel the mean of its four neighbours, repeated), it takes the shading of what is around.
            int passes = Math.Min(400, 4 * r + 20);
            for (int pass = 0; pass < passes; pass++)
                foreach (long i in all)
                {
                    int x = (int)(i % w), yy = (int)(i / w);
                    if (x == 0 || yy == 0 || x == w - 1 || yy == h - 1) continue;
                    for (int c = 0; c < 3; c++)
                        px[i * 3 + c] = (ushort)((px[(i - 1) * 3 + c] + px[(i + 1) * 3 + c] + px[(i - w) * 3 + c] +
                                                  px[(i + w) * 3 + c] + 2) >> 2);
                }
            foreach (var kv in grain)
            {
                long i = kv.Key;
                var (a, b, c) = kv.Value;
                px[i * 3] = Clamp(px[i * 3] + a);
                px[i * 3 + 1] = Clamp(px[i * 3 + 1] + b);
                px[i * 3 + 2] = Clamp(px[i * 3 + 2] + c);
            }
        }

        private static ushort Clamp(float v) => v <= 0 ? (ushort)0 : v >= 65535 ? (ushort)65535 : (ushort)(v + 0.5f);
    }
}
