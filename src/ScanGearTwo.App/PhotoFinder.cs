using System;
using System.Collections.Generic;
using System.Linq;

namespace ScanGearTwo.App
{
    /// <summary>
    /// Finds the photos (or cards, receipts…) laid on the glass in a flatbed preview, each to be scanned to its own
    /// file. The lid mat around them is white: its colour is the commonest light one of the preview, and what differs
    /// from it enough is a photo. The pixels found are joined across small gaps (a white sky at the edge of a photo), then
    /// each connected group large enough gives a rectangle. Photos laid askew get the rectangle around them.
    /// </summary>
    internal static class PhotoFinder
    {
        /// <summary>Difference from the mat, in tones as seen (0 … 1), that makes a pixel part of a photo.</summary>
        private const double Threshold = 0.09;

        /// <summary>Smallest side of a photo: 0.6".</summary>
        private const double MinSideInches = 0.6;

        /// <returns>The rectangles in preview pixels, left to right in rows from the top.</returns>
        public static List<(int X, int Y, int Width, int Height)> Find(ushort[] linear, int width, int height, int dpi)
        {
            var e = new float[width * height * 3];
            for (int i = 0; i < e.Length; i++) e[i] = ImageSaver.Srgb16[linear[i]] / 65535f;

            // The mat: the commonest light tone (a photo that touches the edges would hide it there), then the median
            // colour of the pixels of that tone. Without a light tone common enough, the median of the edges.
            int n = width * height;
            var luma = new int[n];
            var tally = new int[256];
            for (int i = 0; i < n; i++) tally[luma[i] = (int)(255 * (0.2126f * e[i * 3] + 0.7152f * e[i * 3 + 1] + 0.0722f * e[i * 3 + 2]))]++;
            int peak = 160;
            for (int v = 160; v < 256; v++) if (tally[v] > tally[peak]) peak = v;
            int near = 0;
            for (int v = Math.Max(0, peak - 4); v <= Math.Min(255, peak + 4); v++) near += tally[v];
            var mat = new float[3];
            for (int c = 0; c < 3; c++)
            {
                var tones = new List<float>();
                for (int i = 0; i < n; i++)
                {
                    int x = i % width, y = i / width;
                    bool take = near >= n / 20 ? Math.Abs(luma[i] - peak) <= 4 : x < 3 || y < 3 || x >= width - 3 || y >= height - 3;
                    if (take) tones.Add(e[i * 3 + c]);
                }
                tones.Sort();
                mat[c] = tones[tones.Count / 2];
            }

            var mask = new bool[width * height];
            for (int i = 0; i < mask.Length; i++)
            {
                float d = Math.Max(Math.Abs(e[i * 3] - mat[0]), Math.Max(Math.Abs(e[i * 3 + 1] - mat[1]), Math.Abs(e[i * 3 + 2] - mat[2])));
                mask[i] = d > Threshold;
            }
            int gap = Math.Max(1, dpi / 25);   // about 1 mm
            mask = Erode(Dilate(mask, width, height, gap), width, height, gap);

            int min = (int)(MinSideInches * dpi);
            var found = new List<(int X, int Y, int Width, int Height)>();
            var seen = new bool[mask.Length];
            var queue = new Queue<int>();
            for (int start = 0; start < mask.Length; start++)
            {
                if (!mask[start] || seen[start]) continue;
                int x0 = width, y0 = height, x1 = -1, y1 = -1, count = 0;
                seen[start] = true;
                queue.Enqueue(start);
                while (queue.Count > 0)
                {
                    int i = queue.Dequeue(), x = i % width, y = i / width;
                    count++;
                    x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); y0 = Math.Min(y0, y); y1 = Math.Max(y1, y);
                    void Visit(int j) { if (mask[j] && !seen[j]) { seen[j] = true; queue.Enqueue(j); } }
                    if (x > 0) Visit(i - 1);
                    if (x < width - 1) Visit(i + 1);
                    if (y > 0) Visit(i - width);
                    if (y < height - 1) Visit(i + width);
                }
                int w = x1 - x0 + 1, h = y1 - y0 + 1;
                // A thin line or a scattering of specks is not a photo: it must also fill its rectangle in good part.
                if (w >= min && h >= min && count >= 0.3 * w * h) found.Add((x0, y0, w, h));
            }

            // Rectangles that overlap (a photo split in two by a white band, one askew next to another) become one.
            bool merged = true;
            while (merged)
            {
                merged = false;
                for (int a = 0; a < found.Count && !merged; a++)
                    for (int b = a + 1; b < found.Count && !merged; b++)
                    {
                        var p = found[a];
                        var q = found[b];
                        if (p.X < q.X + q.Width && q.X < p.X + p.Width && p.Y < q.Y + q.Height && q.Y < p.Y + p.Height)
                        {
                            int x = Math.Min(p.X, q.X), y = Math.Min(p.Y, q.Y);
                            found[a] = (x, y, Math.Max(p.X + p.Width, q.X + q.Width) - x, Math.Max(p.Y + p.Height, q.Y + q.Height) - y);
                            found.RemoveAt(b);
                            merged = true;
                        }
                    }
            }
            int band = Math.Max(1, min / 2);
            return found.OrderBy(r => r.Y / band).ThenBy(r => r.X).ToList();
        }

        private static bool[] Dilate(bool[] m, int w, int h, int r) => Morph(m, w, h, r, true);
        private static bool[] Erode(bool[] m, int w, int h, int r) => Morph(m, w, h, r, false);

        /// <summary>A square of side 2r+1, as two passes (rows, then columns) with running counts.</summary>
        private static bool[] Morph(bool[] m, int w, int h, int r, bool dilate)
        {
            var a = new bool[m.Length];
            var b = new bool[m.Length];
            int need = dilate ? 1 : 2 * r + 1;
            for (int y = 0; y < h; y++)
            {
                int count = 0;
                for (int x = -r; x <= r; x++) if (x >= 0 && x < w && m[y * w + x]) count++; else if (x < 0 || x >= w) count += dilate ? 0 : 1;
                for (int x = 0; x < w; x++)
                {
                    a[y * w + x] = count >= need;
                    int add = x + r + 1, drop = x - r;
                    count += add < w ? (m[y * w + add] ? 1 : 0) : dilate ? 0 : 1;
                    count -= drop >= 0 ? (m[y * w + drop] ? 1 : 0) : dilate ? 0 : 1;
                }
            }
            for (int x = 0; x < w; x++)
            {
                int count = 0;
                for (int y = -r; y <= r; y++) if (y >= 0 && y < h && a[y * w + x]) count++; else if (y < 0 || y >= h) count += dilate ? 0 : 1;
                for (int y = 0; y < h; y++)
                {
                    b[y * w + x] = count >= need;
                    int add = y + r + 1, drop = y - r;
                    count += add < h ? (a[add * w + x] ? 1 : 0) : dilate ? 0 : 1;
                    count -= drop >= 0 ? (a[drop * w + x] ? 1 : 0) : dilate ? 0 : 1;
                }
            }
            return b;
        }
    }
}
