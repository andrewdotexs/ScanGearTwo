using System;
using System.Linq;

namespace ScanGearTwo.Device
{
    /// <summary>
    /// Gains and offsets of the AFE (registers 0x28–0x2A and 0x20–0x22) for one scan, found on the white strip with the
    /// settings of the scan (resolution, exposure, AFE register 3), as Canon does before every scan. The method is our
    /// own; from Canon only the gain law (FUN_00417a10, docs/protocollo-scansione.md §4) and the idea of measuring on
    /// the strip.
    /// <para>
    /// Gain code g multiplies the signal by 208 / (283 − g): ×1 at 0x4B, the default, up to ×7.4 at 0xFF (measured at
    /// 800 dpi, 2/11/2026: ×1.34, 1.68, 2.28, 3.49 at 0x80, 0xA0, 0xC0, 0xE0, against 1.34, 1.69, 2.29, 3.53). The
    /// offset code lowers the black by about 44 per step at ×1, before the gain: black ≈ G · u(offset) − 435.
    /// </para>
    /// <para>
    /// Targets: white − black at the 99th percentile of the strip columns = <see cref="TargetSpan"/>, so white paper,
    /// about 1.28 times the strip, stays below 65535 with room for optical brighteners; black of the darker column
    /// parity = <see cref="TargetBlack"/>, far enough from 0 that the noise never clips.
    /// </para>
    /// </summary>
    public sealed class AfeCalibration
    {
        public const double TargetSpan = 45000, TargetBlack = 1000;

        /// <summary>Accepted distance from the targets: 3 % of the span, 300 of black.</summary>
        public const double SpanTolerance = 0.03, BlackTolerance = 300;

        public const int MaxReads = 5;

        /// <summary>Black lowered per offset step at gain ×1, and the black left after the gain (fit of 2/11/2026).</summary>
        private const double BlackPerOffsetStep = 44, BlackAfterGain = -435;

        public const byte DefaultGain = 0x4B, DefaultOffset = 0x60;

        /// <summary>White (99th percentile) from which the strip is taken as clipped.</summary>
        private const double FullScale = 65000;

        public byte[] Gain { get; private set; }
        public byte[] Offset { get; private set; }

        /// <summary>The strip read with the final values: the white reference of the scan.</summary>
        public ShadingReference Reference { get; private set; }

        /// <summary>The 16-bit strip read behind <see cref="Reference"/>.</summary>
        public RawScan Strip { get; private set; }

        /// <summary>White − black at the 99th percentile and black of the darker parity, per channel, of <see cref="Reference"/>.</summary>
        public double[] Span { get; private set; }
        public double[] Black { get; private set; }

        public int Reads { get; private set; }

        /// <summary>Whether both targets were met within tolerance (otherwise a gain or offset hit its limit, or reads ran out).</summary>
        public bool Converged { get; private set; }

        /// <summary>Linear factor of gain code g.</summary>
        public static double Factor(int g) => 208.0 / (283 - g);

        /// <summary>Gain code for a linear factor, within 0–255 (×0.73 to ×7.4).</summary>
        public static byte GainFor(double factor) => (byte)Math.Max(0, Math.Min(255, Math.Round(283 - 208 / factor)));

        /// <summary>
        /// Calibrates on the white strip and leaves the result in <paramref name="settings"/> (AfeGain, AfeOffset).
        /// Starts from the values already in the settings, or the defaults; each step is one strip read (two at 3200
        /// dpi, where the black is read apart).
        /// </summary>
        /// <param name="readWhite">The white read; by default the flatbed strip (<see cref="Scanner.ReadWhiteStrip"/>).</param>
        /// <param name="targetSpan">White − black at the 99th percentile; by default <see cref="TargetSpan"/>.</param>
        public static AfeCalibration Run(Scanner scanner, CanonTables canon, ScanSettings settings, Action<string> log = null,
            Func<ScanSettings, RawScan> readWhite = null, double targetSpan = TargetSpan)
        {
            readWhite = readWhite ?? (s => scanner.ReadWhiteStrip(canon, s));
            var gain = settings.AfeGain?.ToArray() ?? new[] { DefaultGain, DefaultGain, DefaultGain };
            var offset = settings.AfeOffset?.ToArray() ?? new[] { DefaultOffset, DefaultOffset, DefaultOffset };
            bool blackApart = !scanner.ReadsPadding(settings);
            var r = new AfeCalibration();
            // The previous successful read, per channel: with the same gain, two (offset, black) points give the
            // black per offset step actually seen, which at high gain (×4, film) is larger than the model's.
            byte[] lastGain = null, lastOffset = null;
            double[] lastBlack = null;
            while (true)
            {
                settings.AfeGain = gain.ToArray();
                settings.AfeOffset = offset.ToArray();
                var strip = readWhite(settings);
                r.Reads++;
                ShadingReference reference;
                try { reference = ShadingReference.FromStrip(strip, blackApart ? scanner.ReadPaddingBlack(canon, settings) : null); }
                catch (ScannerException) when (!blackApart && r.Reads < MaxReads && offset.Any(o => o >= 16))
                {
                    // Black at 0: the padding is no longer flat, so the offsets went too far. Back off and read again.
                    log?.Invoke($"AFE offset {Hex(offset)}: nero a zero, offset ridotti");
                    for (int c = 0; c < 3; c++) offset[c] = (byte)Math.Max(0, offset[c] - 16);
                    continue;
                }
                r.Gain = gain.ToArray();
                r.Offset = offset.ToArray();
                r.Reference = reference;
                r.Strip = strip;
                r.Span = Enumerable.Range(0, 3).Select(c => Percentile(reference, c, 0.99)).ToArray();
                r.Black = reference.Black.Select(b => Math.Min(b[0], b[1])).ToArray();
                log?.Invoke($"AFE guadagno {Hex(gain)} offset {Hex(offset)}: bianco − nero {string.Join("/", r.Span.Select(v => v.ToString("0")))}, " +
                    $"nero {string.Join("/", r.Black.Select(v => v.ToString("0")))}");

                bool done = true;
                for (int c = 0; c < 3; c++)
                {
                    double g = Factor(gain[c]);
                    byte newGain = GainFor(g * targetSpan / r.Span[c]);
                    // A white at full scale says only that the gain is too high, not by how much: starting from the
                    // gains of a darker light (the film lamp under the white mat, 2/11/2026) the steps from the clipped
                    // span were too short to converge in 5 reads. Back to ×1, where the next read measures it.
                    if (r.Span[c] + r.Black[c] >= FullScale && gain[c] > DefaultGain) newGain = DefaultGain;
                    bool spanOk = Math.Abs(r.Span[c] / targetSpan - 1) <= SpanTolerance || newGain == gain[c];
                    if (spanOk) newGain = gain[c];
                    // Black expected with the new gain and this offset, then the offset that brings it to the target.
                    // A black too high costs one more read, at zero the read fails: when the gain changes the model
                    // aims at the top of the tolerance.
                    double g2 = Factor(newGain);
                    double expected = (r.Black[c] - BlackAfterGain) * g2 / g + BlackAfterGain;
                    double perStep = BlackPerOffsetStep * g2;
                    if (newGain == gain[c] && lastGain != null && lastGain[c] == gain[c] && lastOffset[c] != offset[c]
                        && (lastBlack[c] - r.Black[c]) / (offset[c] - lastOffset[c]) > 0)
                        perStep = (lastBlack[c] - r.Black[c]) / (offset[c] - lastOffset[c]);
                    double aim = newGain == gain[c] ? TargetBlack : TargetBlack + BlackTolerance;
                    int newOffset = (int)Math.Round(offset[c] + (expected - aim) / perStep);
                    newOffset = Math.Max(0, Math.Min(255, newOffset));
                    bool blackOk = Math.Abs(r.Black[c] - TargetBlack) <= BlackTolerance || newOffset == offset[c];
                    if (spanOk && blackOk) continue;
                    done = false;
                    gain[c] = newGain;
                    offset[c] = (byte)newOffset;
                }
                lastGain = r.Gain;
                lastOffset = r.Offset;
                lastBlack = r.Black;
                if (done) r.Converged = true;
                if (done || r.Reads == MaxReads) break;
            }
            settings.AfeGain = r.Gain.ToArray();
            settings.AfeOffset = r.Offset.ToArray();
            return r;
        }

        /// <summary>White − black of the valid strip columns of channel c at percentile p.</summary>
        private static double Percentile(ShadingReference reference, int c, double p)
        {
            var v = Enumerable.Range(0, reference.Pixels).Where(x => reference.Valid[x])
                .Select(x => (double)reference.Span[c][x]).OrderBy(x => x).ToArray();
            if (v.Length == 0) throw new ScannerException(LampWarmUp.NoLight);
            return v[(int)(p * (v.Length - 1))];
        }

        public static string Hex(byte[] v) => string.Join("/", v.Select(b => b.ToString("X2")));
    }
}
