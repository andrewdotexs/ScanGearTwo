using System;
using System.Linq;

namespace ScanGearTwo.Device
{
    /// <summary>
    /// Software shading (decision 4 in docs/ScanGearTwo-piano.md): per pixel and per channel
    /// out = (raw − black) · target / (white − black).
    /// <para>
    /// White: the reference strip between home and the glass, read with the lamp on and the same settings as the
    /// scan. Black: the lamp is never switched off (it is what spoils the old CCFL), so the black comes from the
    /// columns beyond the optical field, which stay dark with the lamp on. It is one value per channel and column
    /// parity (at 3200 dpi even and odd pixels come from two CCD rows with different blacks, about 860 and 1270),
    /// measured in every read, so it follows the drift of the AFE (about 150 in a few hours).
    /// </para>
    /// </summary>
    public sealed class ShadingReference
    {

        /// <summary>
        /// Default level of the strip after correction: half the range. The lid comes out at the strip level, white
        /// paper at 1.6–1.9 times it (99.9th percentile, up to 2.2 in blue with optical brighteners). Coated paper can
        /// be darker than the lid: a flyer measured 0.9 times it.
        /// </summary>
        public const double DefaultTarget = 32768;

        public int Pixels { get; private set; }

        /// <summary>Black of the strip read, per channel and column parity: [c][x % 2].</summary>
        public double[][] Black { get; private set; }

        /// <summary>White minus black, per channel and pixel.</summary>
        public float[][] Span { get; private set; }

        /// <summary>Padding columns beyond the end of the sensor: dark with the lamp on, the source of the black.</summary>
        public bool[] BlackColumns { get; private set; }

        /// <summary>Columns with a usable white; the others (padding, beyond the strip) are zero after correction.</summary>
        public bool[] Valid { get; private set; }

        /// <summary>
        /// Builds the reference from a 16-bit read of the strip. White = per-pixel mean of the lines from
        /// the second fifth on (the first ones are still accelerating), after dropping the highest and lowest fifth (dust, noise), as Canon does.
        /// </summary>
        /// <param name="black">
        /// Black measured apart (<see cref="Scanner.ReadPaddingBlack"/>) when the strip read does not reach the padding;
        /// then every column with a usable white is valid.
        /// </param>
        public static ShadingReference FromStrip(RawScan strip, double[][] black = null)
        {
            if (strip.BytesPerSample != 2) throw new ArgumentException("Il riferimento del bianco va letto a 16 bit.");
            int first = Math.Max(2, strip.Lines / 5);
            int px = strip.Pixels, n = strip.Lines - first;
            if (n < 3) throw new ArgumentException("Troppe poche righe per il bianco.");
            int drop = n / 5;

            var white = new double[3][];
            var values = new int[n];
            for (int c = 0; c < 3; c++)
            {
                white[c] = new double[px];
                for (int x = 0; x < px; x++)
                {
                    for (int i = 0; i < n; i++) values[i] = Sample(strip, first + i, c, x);
                    Array.Sort(values);
                    double sum = 0;
                    for (int i = drop; i < n - drop; i++) sum += values[i];
                    white[c][x] = sum / (n - 2 * drop);
                }
            }

            // Black columns: the padding beyond the end of the sensor, i.e. the longest run of columns within 5 % (see below) of
            // the darkest one of the same parity on every channel. After it come spurious samples (2 at 67 dpi, about
            // 100 at 800 dpi, about 1100 at 3200 dpi, dark or bright); before it the dark right end of the strip,
            // which is not black: there the scan sees the glass.
            // With a calibrated AFE the black is low (about 1000) and the columns vary by ±4 % around it, so the margin
            // is also at least 1 % of the strip white (its bright columns); the glass before the padding stays brighter
            // by 4 % or more.
            var min = white.Select(w => new[] { w.Where((_, x) => x % 2 == 0).Min(), w.Where((_, x) => x % 2 == 1).Min() }).ToArray();
            // The 99th percentile, not the median: in the film white the median column is the dark glass beside the
            // lamp, and the margin would vanish.
            var margin = Enumerable.Range(0, 3).Select(c =>
                0.01 * (white[c].OrderBy(v => v).ElementAt((int)(0.99 * (px - 1))) - Math.Min(min[c][0], min[c][1]))).ToArray();
            bool Flat(int x) => Enumerable.Range(0, 3).All(c => white[c][x] <= min[c][x % 2] + Math.Max(0.05 * min[c][x % 2], margin[c]));
            int bestStart = 0, bestLength = 0;
            for (int x = 0; x < px; )
            {
                if (!Flat(x)) { x++; continue; }
                int start = x;
                while (x < px && Flat(x)) x++;
                if (x - start > bestLength) { bestStart = start; bestLength = x - start; }
            }
            var blackColumns = new bool[px];
            if (black == null)
            {
                for (int x = bestStart; x < bestStart + bestLength; x++) blackColumns[x] = true;
                if (bestLength < 8)
                    throw new ScannerException("Nessuna colonna oltre il sensore nella lettura del bianco: serve la larghezza intera del piano.");
            }

            var r = new ShadingReference { Pixels = px, BlackColumns = blackColumns, Valid = new bool[px], Span = new float[3][] };
            r.Black = black ?? r.MeasureBlack(strip);
            // Only the columns before the padding hold image: beyond it the driver adds spurious samples.
            int firstBlack = black == null ? Array.IndexOf(blackColumns, true) : px;
            for (int x = 0; x < firstBlack; x++) r.Valid[x] = true;
            for (int c = 0; c < 3; c++)
            {
                r.Span[c] = new float[px];
                for (int x = 0; x < px; x++) r.Span[c][x] = (float)(white[c][x] - r.Black[c][x % 2]);
                // 10 % of the brightest columns (99th percentile): in the film white only about a quarter of the
                // read is lit, and the median is the dark glass beside the lamp.
                var sorted = r.Span[c].OrderBy(v => v).ToArray();
                float limit = sorted[(int)(0.99 * (px - 1))] * 0.1f;
                for (int x = 0; x < px; x++) if (r.Span[c][x] < limit) r.Valid[x] = false;
            }
            return r;
        }

        /// <summary>Writes the reference for <see cref="CalibrationStore"/>: pixels, black, span, black and valid columns.</summary>
        public void Write(System.IO.BinaryWriter w)
        {
            w.Write(Pixels);
            foreach (var b in Black) { w.Write(b[0]); w.Write(b[1]); }
            foreach (var span in Span) foreach (float v in span) w.Write(v);
            for (int x = 0; x < Pixels; x++) w.Write((byte)((BlackColumns[x] ? 1 : 0) | (Valid[x] ? 2 : 0)));
        }

        /// <summary>Reads a reference written by <see cref="Write"/>.</summary>
        public static ShadingReference Read(System.IO.BinaryReader rd)
        {
            int px = rd.ReadInt32();
            var r = new ShadingReference
            {
                Pixels = px,
                Black = Enumerable.Range(0, 3).Select(_ => new[] { rd.ReadDouble(), rd.ReadDouble() }).ToArray(),
                Span = Enumerable.Range(0, 3).Select(_ => Enumerable.Range(0, px).Select(__ => rd.ReadSingle()).ToArray()).ToArray(),
                BlackColumns = new bool[px],
                Valid = new bool[px],
            };
            for (int x = 0; x < px; x++)
            {
                byte f = rd.ReadByte();
                r.BlackColumns[x] = (f & 1) != 0;
                r.Valid[x] = (f & 2) != 0;
            }
            return r;
        }

        /// <summary>
        /// Black of a read: per channel and parity, the median over the lines of the per-line median of the black
        /// columns. The median over the lines tolerates lines shifted by a lost USB packet (up to half of them).
        /// </summary>
        public double[][] MeasureBlack(RawScan raw) => MeasureBlack(raw, out _);

        /// <summary>
        /// <see cref="MeasureBlack(RawScan)"/>, and in the same pass (a read on disk can be several GB) the first line
        /// whose black columns are not black, or −1. A lost 512-byte USB packet shifts the rest of the stream by 256
        /// samples, and image ends up in the padding; a loss before the first line shifts the whole read and leaves no
        /// trace in its black. A line is shifted when its green median is above the black of the strip by more than 20 %
        /// of it or 3 % of the green strip white, whichever is more: with a calibrated AFE the black is about 1000, and
        /// in a scan it rises by 100–150 where the image is bright (400 dpi, 2/11/2026).
        /// </summary>
        public double[][] MeasureBlack(RawScan raw, out int firstShifted)
        {
            var cols = Enumerable.Range(0, Pixels).Where(x => BlackColumns[x]).ToArray();
            if (cols.Length == 0) throw new InvalidOperationException("Il riferimento non ha colonne di nero: serve un nero misurato a parte.");
            var black = BlackOf(raw, cols, out var perLine);
            // While the reference itself is being built (the strip) there is no black to compare with yet.
            double limit = double.MaxValue;
            if (Black != null)
            {
                double stripBlack = Math.Max(Black[1][0], Black[1][1]);
                double white = Span[1].Where((_, x) => Valid[x]).OrderBy(v => v).ElementAt(Valid.Count(v => v) / 2);
                limit = stripBlack + Math.Max(0.2 * stripBlack, 0.03 * white);
            }
            firstShifted = -1;
            for (int y = 0; y < raw.Lines && firstShifted < 0; y++)
                if (Math.Max(perLine[2][y], perLine[3][y]) > limit) firstShifted = y;
            return black;
        }

        /// <summary>Black of the given columns of a read, per channel and parity (see <see cref="MeasureBlack(RawScan)"/>).</summary>
        public static double[][] BlackOf(RawScan raw, int[] columns) => BlackOf(raw, columns, out _);

        /// <param name="perLine">Per-line medians, [channel · 2 + parity][line].</param>
        private static double[][] BlackOf(RawScan raw, int[] columns, out int[][] perLine)
        {
            var byParity = new[] { columns.Where(x => x % 2 == 0).ToArray(), columns.Where(x => x % 2 == 1).ToArray() };
            var rows = byParity.Select(p => new int[p.Length]).ToArray();
            var medians = Enumerable.Range(0, 6).Select(_ => new int[raw.Lines]).ToArray();
            raw.ForEachLine((y, buf, offset) =>
            {
                for (int c = 0; c < 3; c++)
                    for (int parity = 0; parity < 2; parity++)
                    {
                        var row = rows[parity];
                        for (int i = 0; i < row.Length; i++) row[i] = Sample(buf, offset, raw.Pixels, c, byParity[parity][i]);
                        Array.Sort(row);
                        medians[c * 2 + parity][y] = row[row.Length / 2];
                    }
            });
            perLine = medians;
            var black = new double[3][];
            for (int c = 0; c < 3; c++)
            {
                black[c] = new double[2];
                for (int parity = 0; parity < 2; parity++)
                {
                    var sorted = (int[])medians[c * 2 + parity].Clone();
                    Array.Sort(sorted);
                    black[c][parity] = sorted[sorted.Length / 2];
                }
            }
            return black;
        }

        /// <summary>"R/G/B" text of a black, with even|odd where the two parities differ by more than 5 %.</summary>
        public static string Describe(double[][] black) => string.Join("/", black.Select(b =>
            Math.Abs(b[0] - b[1]) > 0.05 * Math.Max(b[0], b[1]) ? $"{b[0]:0}|{b[1]:0}" : $"{(b[0] + b[1]) / 2:0}"));

        /// <summary>
        /// Correction of one raw line (three planes of 16-bit samples) in place, with the given black: a read is
        /// corrected line by line as it is assembled, so it never has to fit in memory.
        /// </summary>
        public Action<byte[], int> LineCorrector(RawScan raw, double[][] black, double target = DefaultTarget)
        {
            if (raw.BytesPerSample != 2 || raw.Pixels != Pixels)
                throw new ArgumentException("La lettura non ha la stessa geometria del riferimento del bianco.");
            var scale = new double[3][];
            for (int c = 0; c < 3; c++)
            {
                scale[c] = new double[Pixels];
                for (int x = 0; x < Pixels; x++)
                    scale[c][x] = Valid[x] ? target / Span[c][x] : 0;
            }
            return (data, offset) =>
            {
                for (int c = 0; c < 3; c++)
                {
                    int i = offset + c * Pixels * 2;
                    var k = scale[c];
                    double b0 = black[c][0], b1 = black[c][1];
                    for (int x = 0; x < Pixels; x++, i += 2)
                    {
                        double v = ((data[i] | data[i + 1] << 8) - ((x & 1) == 0 ? b0 : b1)) * k[x];
                        int o = v <= 0 ? 0 : v >= 65535 ? 65535 : (int)(v + 0.5);
                        data[i] = (byte)o;
                        data[i + 1] = (byte)(o >> 8);
                    }
                }
            };
        }

        private static int Sample(byte[] buf, int lineOffset, int pixels, int channel, int x)
        {
            int i = lineOffset + (channel * pixels + x) * 2;
            return buf[i] | buf[i + 1] << 8;
        }

        private static int Sample(RawScan raw, int line, int channel, int x)
        {
            int i = ((line * 3 + channel) * raw.Pixels + x) * 2;
            return raw.Data[i] | raw.Data[i + 1] << 8;
        }
    }
}
