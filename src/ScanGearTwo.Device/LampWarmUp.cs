using System;
using System.Diagnostics;
using System.Linq;

namespace ScanGearTwo.Device
{
    /// <summary>
    /// Warm-up of the flatbed lamp watched on the white strip, instead of a fixed wait. Canon checks the lamp with
    /// single-line 0x31 reads every 0.23 s for up to 60–110 s (FinalWarmTime, LowTempWarmTime;
    /// docs/protocollo-scansione.md §6.2, §6.4); we repeat the strip read that already works, at 800 dpi with the AFE
    /// fixed at ×1, so the levels are comparable from read to read.
    /// <para>
    /// The strip is split into <see cref="Zones"/> zones along the line, because an old CCFL lights up starting from
    /// one end (re-note.md, third test). One read every <see cref="ReadInterval"/> s; the lamp is stable when no zone
    /// changed by more than <see cref="StableChange"/> since the read <see cref="Window"/> s before, i.e. less than
    /// 2 % a minute. Between two reads a stable lamp varies by 0.07–0.23 % (800 dpi, 2/11/2026), so a shorter window
    /// would not tell a slow drift from the noise.
    /// </para>
    /// </summary>
    public static class LampWarmUp
    {
        public const int Zones = 8;
        /// <summary>
        /// Longest warm-up: the flatbed lamp off for 1.5 hours, with the scanner still warm from the film lamp, was
        /// stable after 173 s (2/11/2026); from a cold scanner it takes longer.
        /// </summary>
        public const double DefaultMaxSeconds = 300;

        /// <summary>Seconds between the starts of two reads (a read takes about 1.2 s) and of the comparison window.</summary>
        public const double ReadInterval = 3, Window = 15;

        /// <summary>Largest change of a zone over <see cref="Window"/> (relative) for a stable lamp.</summary>
        public const double StableChange = 0.005;

        /// <summary>A zone below this fraction of the brightest one: that end of the lamp is not lit.</summary>
        public const double DarkZone = 0.5;

        /// <summary>
        /// Seconds of reads with no lit column at all after which the warm-up gives up: Canon waits at most 110 s
        /// (LowTempWarmTime) before its lamp error. A sensor that sees no light stays at 0 whatever the lamp does
        /// (3/11/2026: both lamps lit, every read at the black level, ScanGear CS stuck at "Adjusting lamp").
        /// </summary>
        public const double DarkSeconds = 120;

        /// <summary>The error when the sensor sees no light: the white read and the warm-up use it.</summary>
        public const string NoLight = "Il sensore non riceve luce: la lampada non si accende, oppure lo scanner è guasto " +
            "(il sensore o il suo cavo). Spegni e riaccendi lo scanner; se si ripete, prova con il programma Canon.";

        public sealed class Result
        {
            public bool Stable { get; set; }
            public double Seconds { get; set; }
            public int Reads { get; set; }

            /// <summary>White − black of green per zone in the last read, at AFE ×1.</summary>
            public double[] Levels { get; set; }

            /// <summary>Largest relative change of a zone over the last window.</summary>
            public double LastChange { get; set; }

            /// <summary>Darkest zone over brightest, in the last read.</summary>
            public double Evenness => Levels.Max() > 0 ? Levels.Min() / Levels.Max() : 0;
        }

        /// <summary>Repeats strip reads until the lamp is stable or <paramref name="maxSeconds"/> have passed.</summary>
        /// <param name="log">Gets one line per read.</param>
        /// <param name="readWhite">
        /// Reads the white with the given settings; by default the flatbed strip at 800 dpi. For the film lamp
        /// <see cref="Film.ReadWhite"/> with <see cref="Film.Settings"/>.
        /// </param>
        /// <param name="settings">Settings of the reads (the AFE is set to ×1 on a copy); by default 800 dpi.</param>
        public static Result Run(Scanner scanner, CanonTables canon, double maxSeconds = DefaultMaxSeconds, Action<string> log = null,
            Func<ScanSettings, RawScan> readWhite = null, ScanSettings settings = null)
        {
            readWhite = readWhite ?? (s => scanner.ReadWhiteStrip(canon, s));
            settings = settings?.Clone() ?? new ScanSettings { Dpi = 800 };
            settings.AfeGain = new[] { AfeCalibration.DefaultGain, AfeCalibration.DefaultGain, AfeCalibration.DefaultGain };
            settings.AfeOffset = new[] { AfeCalibration.DefaultOffset, AfeCalibration.DefaultOffset, AfeCalibration.DefaultOffset };
            var clock = Stopwatch.StartNew();
            var r = new Result();
            var history = new System.Collections.Generic.List<(double Seconds, double[] Levels)>();
            bool lit = false;
            while (true)
            {
                double start = clock.Elapsed.TotalSeconds;
                var levels = Measure(readWhite(settings));
                r.Reads++;
                r.Seconds = clock.Elapsed.TotalSeconds;
                r.Levels = levels;
                // The latest read at least a window ago.
                int before = history.FindLastIndex(h => h.Seconds <= r.Seconds - Window);
                r.LastChange = before < 0 ? double.NaN
                    : levels.Zip(history[before].Levels, (a, b) => b > 0 ? Math.Abs(a / b - 1) : double.PositiveInfinity).Max();
                history.Add((r.Seconds, levels));
                log?.Invoke($"{r.Seconds,5:0} s: verde per zona {string.Join(" ", levels.Select(v => v.ToString("0")))}" +
                    (before < 0 ? "" : $", variazione in {r.Seconds - history[before].Seconds:0} s {100 * r.LastChange:0.00} %"));
                if (before >= 0 && r.LastChange <= StableChange)
                {
                    r.Stable = true;
                    break;
                }
                lit |= levels.Max() > 0;
                if (!lit && r.Seconds >= DarkSeconds) throw new ScannerException(NoLight);
                if (r.Seconds >= maxSeconds) break;
                double wait = start + ReadInterval - clock.Elapsed.TotalSeconds;
                // The scanner's cancellation ends the wait at once (the next read then stops before it starts).
                if (wait > 0) scanner.Cancellation.WaitHandle.WaitOne(TimeSpan.FromSeconds(wait));
                scanner.Cancellation.ThrowIfCancellationRequested();
            }
            return r;
        }

        /// <summary>
        /// White − black of green per zone: the median of the valid columns of each zone. All zeros when no column is
        /// lit: an old CCFL can take a while to strike, whatever 0xFFB1 bit 6 says (2/11/2026, film lamp).
        /// </summary>
        private static double[] Measure(RawScan strip)
        {
            ShadingReference reference;
            try { reference = ShadingReference.FromStrip(strip); }
            catch (ScannerException) { return new double[Zones]; }
            var valid = Enumerable.Range(0, reference.Pixels).Where(x => reference.Valid[x]).ToArray();
            if (valid.Length < Zones * 4) return new double[Zones];
            return Enumerable.Range(0, Zones).Select(z =>
            {
                var zone = valid.Skip(valid.Length * z / Zones).Take(valid.Length * (z + 1) / Zones - valid.Length * z / Zones)
                    .Select(x => (double)reference.Span[1][x]).OrderBy(v => v).ToArray();
                return zone[zone.Length / 2];
            }).ToArray();
        }
    }
}
