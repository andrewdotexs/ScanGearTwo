using System;
using System.Collections.Generic;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace ScanGearTwo.AI
{
    /// <summary>
    /// Our own dust and hair detector (<c>dust-detect.onnx</c>, trained by <c>tools\ai\dust_train.py</c> on real scans
    /// with synthetic defects painted in). It marks light defects, as dust looks on a negative; dark ones (slides,
    /// prints) are looked for on the inverted image. The result is a mask, widened a little, for
    /// <see cref="DustRemoval.FillRegion"/>.
    /// </summary>
    public sealed class DustDetector : IDisposable
    {
        public const string Model = "dust-detect.onnx";
        private const int Tile = 256, Margin = 24;

        private readonly OnnxModel _model;

        /// <summary>Probability above which a pixel is a defect: lower finds more.</summary>
        public double Threshold { get; set; } = 0.5;

        /// <summary>Defects smaller than this many pixels are left: grain.</summary>
        public int MinPixels { get; set; } = 3;

        public string Device => _model.Device;

        public DustDetector(bool cpuOnly = false)
        {
            _model = new OnnxModel(Model, cpuOnly);
        }

        /// <summary>
        /// Where a defect found may grow: into the pixels around it down to this share of <see cref="Threshold"/>.
        /// The network is surest in the middle of a defect; its paler edges and the faint ends of a hair come after.
        /// </summary>
        public double GrowShare { get; set; } = 0.3;

        /// <summary>The mask of the defects found (1 = defect), one byte per pixel, and how many there are.</summary>
        public (byte[] Mask, int Count) Find(RgbImage image, DustKind kind, Action<double> progress = null)
        {
            int w = image.Width, h = image.Height;
            var p = new byte[(long)w * h];   // the probability, 0 to 255
            int passes = kind == DustKind.Both ? 2 : 1, pass = 0;
            foreach (bool invert in kind == DustKind.Both ? new[] { false, true } : new[] { kind == DustKind.Dark })
            {
                int p0 = pass++;
                Probability(image, invert, p, f => progress?.Invoke((p0 + f) / passes));
            }
            // Seeds above the threshold, grown into their neighbours above the lower one (hysteresis).
            int high = (int)Math.Ceiling(Threshold * 255), low = (int)Math.Ceiling(Threshold * GrowShare * 255);
            var found = new byte[p.LongLength];
            var stack = new Stack<long>();
            for (long i = 0; i < p.LongLength; i++)
            {
                if (p[i] < high || found[i] != 0) continue;
                found[i] = 1;
                stack.Push(i);
                while (stack.Count > 0)
                {
                    long c = stack.Pop();
                    int cx = (int)(c % w), cy = (int)(c / w);
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nx = cx + dx, ny = cy + dy;
                            if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                            long k = (long)ny * w + nx;
                            if (found[k] != 0 || p[k] < low) continue;
                            found[k] = 1;
                            stack.Push(k);
                        }
                }
            }
            int count = Clean(found, w, h);
            return (found, count);
        }

        /// <summary>Runs the network a tile at a time; each pixel keeps its highest probability in <paramref name="p"/>.</summary>
        private void Probability(RgbImage image, bool invert, byte[] p, Action<double> progress)
        {
            int w = image.Width, h = image.Height;
            int tilesX = (w + Tile - 1) / Tile, tilesY = (h + Tile - 1) / Tile, done = 0;
            for (int ty = 0; ty < tilesY; ty++)
                for (int tx = 0; tx < tilesX; tx++)
                {
                    int x0 = tx * Tile, y0 = ty * Tile, tw = Math.Min(Tile, w - x0), th = Math.Min(Tile, h - y0);
                    int ax = Math.Max(0, x0 - Margin), ay = Math.Max(0, y0 - Margin);
                    int bx = Math.Min(w, x0 + tw + Margin), by = Math.Min(h, y0 + th + Margin);
                    int iw = (bx - ax + 7) & ~7, ih = (by - ay + 7) & ~7;   // the network halves three times
                    var input = new DenseTensor<float>(new[] { 1, 3, ih, iw });
                    var data = input.Buffer.Span;
                    int plane = iw * ih;
                    for (int y = 0; y < ih; y++)
                    {
                        long row = (long)Math.Min(ay + y, h - 1) * w;
                        for (int x = 0; x < iw; x++)
                        {
                            long q = (row + Math.Min(ax + x, w - 1)) * 3;
                            int o = y * iw + x;
                            for (int c = 0; c < 3; c++)
                            {
                                float v = image.Pixels[q + c] / 65535f;
                                data[c * plane + o] = invert ? 1 - v : v;
                            }
                        }
                    }
                    var output = _model.Run(input).Buffer.Span;
                    for (int y = y0; y < y0 + th; y++)
                        for (int x = x0; x < x0 + tw; x++)
                        {
                            byte v = (byte)Math.Round(Math.Max(0f, Math.Min(1f, output[(y - ay) * iw + (x - ax)])) * 255);
                            long k = (long)y * w + x;
                            if (v > p[k]) p[k] = v;
                        }
                    progress?.Invoke(++done / (double)(tilesX * tilesY));
                }
        }

        /// <summary>Drops specks below <see cref="MinPixels"/>, widens the rest by one pixel, and counts them.</summary>
        private int Clean(byte[] mask, int w, int h)
        {
            var stack = new Stack<long>();
            var part = new List<long>();
            int count = 0;
            for (long i = 0; i < mask.LongLength; i++)
            {
                if (mask[i] != 1) continue;
                part.Clear();
                mask[i] = 2;
                stack.Push(i);
                while (stack.Count > 0)
                {
                    long c = stack.Pop();
                    part.Add(c);
                    int cx = (int)(c % w), cy = (int)(c / w);
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nx = cx + dx, ny = cy + dy;
                            if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                            long k = (long)ny * w + nx;
                            if (mask[k] != 1) continue;
                            mask[k] = 2;
                            stack.Push(k);
                        }
                }
                bool keep = part.Count >= MinPixels;
                foreach (long c in part) mask[c] = keep ? (byte)3 : (byte)0;
                if (keep) count++;
            }
            // Widen: the soft edge of a defect is part of it.
            for (long i = 0; i < mask.LongLength; i++)
            {
                if (mask[i] != 3) continue;
                int cx = (int)(i % w), cy = (int)(i / w);
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int nx = cx + dx, ny = cy + dy;
                        if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                        long k = (long)ny * w + nx;
                        if (mask[k] == 0) mask[k] = 1;
                    }
            }
            for (long i = 0; i < mask.LongLength; i++) if (mask[i] != 0) mask[i] = 1;
            return count;
        }

        /// <summary>Fills every marked defect, one piece at a time (each piece's box, with room for its grain).</summary>
        public static void Repair(RgbImage image, byte[] mask, Action<double> progress = null)
        {
            int w = image.Width, h = image.Height;
            var seen = new bool[mask.LongLength];
            var stack = new Stack<long>();
            long total = 0, done = 0;
            for (long i = 0; i < mask.LongLength; i++) total += mask[i];
            for (long i = 0; i < mask.LongLength; i++)
            {
                if (mask[i] == 0 || seen[i]) continue;
                int x0 = w, y0 = h, x1 = -1, y1 = -1, n = 0;
                seen[i] = true;
                stack.Push(i);
                while (stack.Count > 0)
                {
                    long c = stack.Pop();
                    n++;
                    int cx = (int)(c % w), cy = (int)(c / w);
                    x0 = Math.Min(x0, cx); x1 = Math.Max(x1, cx); y0 = Math.Min(y0, cy); y1 = Math.Max(y1, cy);
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nx = cx + dx, ny = cy + dy;
                            if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                            long k = (long)ny * w + nx;
                            if (mask[k] == 0 || seen[k]) continue;
                            seen[k] = true;
                            stack.Push(k);
                        }
                }
                // A hair is long but thin: its reach is its thickness, not its length.
                int reach = Math.Max(3, Math.Min(Math.Max(x1 - x0, y1 - y0) / 2 + 2, n / Math.Max(1, Math.Max(x1 - x0, y1 - y0)) + 4));
                DustRemoval.FillRegion(image, mask, x0, y0, x1, y1, reach);
                done += n;
                progress?.Invoke(done / (double)Math.Max(1, total));
            }
        }

        public void Dispose() => _model.Dispose();
    }
}
