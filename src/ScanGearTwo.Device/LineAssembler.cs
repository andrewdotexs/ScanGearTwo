using System;

namespace ScanGearTwo.Device
{
    /// <summary>
    /// Turns raw lines (three planes R, G, B per line) into interleaved RGB 16-bit pixels, compensating the
    /// distance between the colour lines of the CCD: pixel row n takes B from raw line n, G from n + d and
    /// R from n + 2d (docs/protocollo-scansione.md §3.3). At 3200 dpi the pixels in even columns of the
    /// flatbed (start position X + X + x) come from s lines later than the odd ones.
    /// </summary>
    public static class LineAssembler
    {
        /// <summary>Rows of the image assembled from <paramref name="raw"/>.</summary>
        public static int Height(RawScan raw) => raw.Lines - 2 * raw.ColorShift - raw.Stagger;

        /// <returns>RGB16 pixels, row by row: width × height × 3 values.</returns>
        public static ushort[] Assemble(RawScan raw, out int width, out int height)
        {
            int w = width = raw.OutputPixels;
            height = Height(raw);
            var img = new ushort[(long)width * Math.Max(0, height) * 3];
            AssembleRows(raw, null, (y, row) => Array.Copy(row, 0, img, (long)y * w * 3, row.Length));
            return img;
        }

        /// <summary>
        /// Assembles the image one row at a time, keeping only the last 2d + s + 1 raw lines in memory: a read on disk
        /// of several GB goes through in one pass. <paramref name="correct"/>, if given, is applied to every raw line
        /// first (shading, <see cref="ShadingReference.LineCorrector"/>). <paramref name="row"/> gets the rows in order,
        /// RGB16 interleaved, in a buffer reused for the next row.
        /// </summary>
        public static void AssembleRows(RawScan raw, Action<byte[], int> correct, Action<int, ushort[]> row)
        {
            int d = raw.ColorShift, s = raw.Stagger, phase = raw.StaggerPhase;
            int width = raw.OutputPixels, height = Height(raw);
            if (height <= 0) throw new ArgumentException("Troppe poche righe per ricomporre i colori.");
            int bps = raw.BytesPerSample, plane = raw.Pixels * bps, line = raw.BytesPerLine;
            int ring = 2 * d + s + 1;
            var lines = new byte[ring * line];
            var pixels = new ushort[width * 3];
            // 8-bit samples are widened to 16 bit (v · 257), so both depths give the same scale.
            ushort Sample(int i) => bps == 2 ? (ushort)(lines[i] | lines[i + 1] << 8) : (ushort)(lines[i] * 257);
            int At(int n) => n % ring * line;

            raw.ForEachLine((n, buf, offset) =>
            {
                Buffer.BlockCopy(buf, offset, lines, At(n), line);
                correct?.Invoke(lines, At(n));
                int y = n - (ring - 1);
                if (y < 0 || y >= height) return;
                // Raw line n is the last one row y needs: R of the staggered pixels at y + 2d + s.
                int r0 = At(y + 2 * d), g0 = At(y + d) + plane, b0 = At(y) + 2 * plane;
                int r1 = At(y + 2 * d + s), g1 = At(y + d + s) + plane, b1 = At(y + s) + 2 * plane;
                for (int x = 0, o = 0; x < width; x++, o += 3)
                {
                    bool late = s > 0 && (x + phase) % 2 == 0;
                    int p = bps * x;
                    pixels[o] = Sample((late ? r1 : r0) + p);
                    pixels[o + 1] = Sample((late ? g1 : g0) + p);
                    pixels[o + 2] = Sample((late ? b1 : b0) + p);
                }
                row(y, pixels);
            });
        }
    }
}
