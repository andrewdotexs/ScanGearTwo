using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace ScanGearTwo.Device
{
    /// <summary>A narrow dip or bump in the white of a calibration: dust on the strip, the glass or the mirrors, or a bad pixel.</summary>
    public sealed class Streak
    {
        /// <summary>First column and width, in pixels of the read.</summary>
        public int Column { get; set; }
        public int Width { get; set; }

        /// <summary>Distance of the column from the left end of the glass, in millimetres.</summary>
        public double Millimetres { get; set; }

        /// <summary>Deepest change against the columns around it: −0.1 = 10 % darker.</summary>
        public double Depth { get; set; }

        /// <summary>The channels it shows in, as "RGB", "B" and so on.</summary>
        public string Channels { get; set; }
    }

    /// <summary>
    /// Assisted calibration: what the calibrations kept on disk say about the scanner.
    /// <list type="bullet">
    /// <item>Streaks: columns whose white differs from the columns around it by more than <see cref="StreakDepth"/>; in
    /// a scan they become lines along the travel of the head (a darker white makes a lighter line, as the shading
    /// lifts it).</item>
    /// <item>Lamp: its light, the white measured divided by the AFE gain that brought it to the target (same resolution
    /// and exposure, so comparable over time). Every calibration saved adds a line to storia.csv; the first one of a
    /// kind and resolution is the reference, and an old CCFL lamp gets dimmer and changes colour.</item>
    /// </list>
    /// </summary>
    public static class CalibrationCheck
    {
        /// <summary>Change of the white, against its neighbours, from which a column counts as a streak.</summary>
        public const double StreakDepth = 0.04;

        /// <summary>
        /// Narrowest streak reported, in millimetres. Single columns a few percent off are the sensor's own pixels
        /// (3/11/2026: 1-pixel bumps of 4–6 % at 3200 dpi, mostly green), which the shading evens out; dust is wider.
        /// </summary>
        public const double StreakWidth = 0.06;

        /// <summary>Light, against the first calibration of the same kind, below which the lamp is called tired.</summary>
        public const double TiredLamp = 0.7;

        public const string HistoryFile = "storia.csv";

        /// <summary>
        /// The streaks in a calibration's white: darker runs at least <see cref="StreakWidth"/> wide. Dust and dirt
        /// hold light back; a lighter run is not something to clean.
        /// </summary>
        public static List<Streak> Streaks(SavedCalibration cal)
        {
            var r = cal.Reference;
            int px = r.Pixels;
            // The plateau: columns lit at least half as much as the brightest, on every channel. Its ends (the edge of
            // the strip, or of the film lamp) fall steeply, and a window of columns on each side is left out.
            var lit = new bool[px];
            var top = r.Span.Select(s => s.Where((_, x) => r.Valid[x]).DefaultIfEmpty(0).OrderBy(v => v).ElementAt(
                (int)(0.99 * Math.Max(0, s.Where((_, x) => r.Valid[x]).Count() - 1)))).ToArray();
            for (int x = 0; x < px; x++) lit[x] = r.Valid[x] && Enumerable.Range(0, 3).All(c => r.Span[c][x] >= 0.5 * top[c]);
            // Window: about 3 mm, at least 21 columns, odd; neighbours of the same parity (at 3200 dpi the even and the
            // odd pixels come from two CCD rows, and their whites differ).
            int half = Math.Max(10, cal.Dpi * 3 / 25 / 2);
            var flagged = new int[px];   // bit per channel
            var depth = new double[px];
            var window = new List<float>(2 * half + 1);
            for (int x = 0; x < px; x++)
            {
                if (!lit[x]) continue;
                bool inside = true;
                for (int k = -half; k <= half && inside; k++) inside = x + k >= 0 && x + k < px && lit[x + k];
                if (!inside) continue;
                for (int c = 0; c < 3; c++)
                {
                    window.Clear();
                    for (int k = -half; k <= half; k += 2) window.Add(r.Span[c][x + k]);
                    window.Sort();
                    double d = r.Span[c][x] / window[window.Count / 2] - 1;
                    if (Math.Abs(d) <= StreakDepth) continue;
                    flagged[x] |= 1 << c;
                    if (Math.Abs(d) > Math.Abs(depth[x])) depth[x] = d;
                }
            }
            var found = new List<Streak>();
            for (int x = 0; x < px; x++)
            {
                if (flagged[x] == 0) continue;
                int start = x, mask = 0;
                double deepest = 0;
                // A gap of one column does not split a streak.
                while (x < px && (flagged[x] != 0 || (x + 1 < px && flagged[x + 1] != 0)))
                {
                    mask |= flagged[x];
                    if (Math.Abs(depth[x]) > Math.Abs(deepest)) deepest = depth[x];
                    x++;
                }
                if (deepest >= 0 || (x - start) * 25.4 / cal.Dpi < StreakWidth - 1e-9) continue;
                found.Add(new Streak
                {
                    Column = start,
                    Width = x - start,
                    Millimetres = (cal.X + start * 3200.0 / cal.Dpi) / 3200 * 25.4,
                    Depth = deepest,
                    Channels = new string("RGB".Where((_, c) => (mask & (1 << c)) != 0).ToArray()),
                });
            }
            return found;
        }

        /// <summary>The lamp's light per channel: the mean white of the lit columns, divided by the AFE gain.</summary>
        public static double[] Light(SavedCalibration cal)
        {
            var r = cal.Reference;
            var light = new double[3];
            for (int c = 0; c < 3; c++)
            {
                var lit = r.Span[c].Where((_, x) => r.Valid[x]).OrderBy(v => v).ToArray();
                // The brightest half: on film only part of the read is lit.
                var bright = lit.Skip(lit.Length / 2).ToArray();
                light[c] = bright.Length == 0 ? 0 : bright.Average() / AfeCalibration.Factor(cal.Gain[c]);
            }
            return light;
        }

        /// <summary>A line of the history: one calibration saved.</summary>
        public sealed class Entry
        {
            public DateTime TimeUtc { get; set; }
            public string Kind { get; set; }
            public int Dpi { get; set; }
            public double ExposureMs { get; set; }
            public double[] Light { get; set; }
            public int Streaks { get; set; }
        }

        /// <summary>Adds a calibration to the history (once: a calibration already there is skipped).</summary>
        public static void Record(string folder, SavedCalibration cal, string kind)
        {
            var history = History(folder);
            if (history.Any(e => e.Kind == kind && e.Dpi == cal.Dpi && e.TimeUtc == cal.TimeUtc)) return;
            var light = Light(cal);
            var inv = CultureInfo.InvariantCulture;
            string path = Path.Combine(folder, HistoryFile);
            bool header = !File.Exists(path);
            using (var w = new StreamWriter(path, append: true, Encoding.UTF8))
            {
                if (header) w.WriteLine("ora_utc;tipo;dpi;posa_ms;luce_r;luce_g;luce_b;strisce");
                w.WriteLine(string.Join(";", cal.TimeUtc.Ticks.ToString(inv), kind, cal.Dpi.ToString(inv), cal.ExposureMs.ToString("0.###", inv),
                    light[0].ToString("0.0", inv), light[1].ToString("0.0", inv), light[2].ToString("0.0", inv),
                    Streaks(cal).Count.ToString(inv)));
            }
        }

        public static List<Entry> History(string folder)
        {
            var list = new List<Entry>();
            string path = Path.Combine(folder, HistoryFile);
            if (!File.Exists(path)) return list;
            var inv = CultureInfo.InvariantCulture;
            foreach (var line in File.ReadAllLines(path).Skip(1))
            {
                var p = line.Split(';');
                if (p.Length < 8 || !long.TryParse(p[0], NumberStyles.Integer, inv, out long ticks)) continue;
                list.Add(new Entry
                {
                    TimeUtc = new DateTime(ticks, DateTimeKind.Utc),
                    Kind = p[1],
                    Dpi = int.Parse(p[2], inv),
                    ExposureMs = double.Parse(p[3], inv),
                    Light = new[] { double.Parse(p[4], inv), double.Parse(p[5], inv), double.Parse(p[6], inv) },
                    Streaks = int.Parse(p[7], inv),
                });
            }
            return list;
        }

        /// <summary>
        /// The report for the user: per calibration kept, its streaks and the lamp against the first calibration of
        /// the same kind and resolution. Calibrations not yet in the history are added first.
        /// </summary>
        public static string Report(CalibrationStore store)
        {
            var sb = new StringBuilder();
            var cals = new List<(string Kind, SavedCalibration Cal)>();
            if (Directory.Exists(store.Folder))
                foreach (var f in Directory.GetFiles(store.Folder, "*.cal"))
                {
                    var name = Path.GetFileNameWithoutExtension(f).Split('-');
                    if (name.Length != 2 || !int.TryParse(name[1], out int dpi)) continue;
                    var cal = store.Load(dpi, name[0]);
                    if (cal != null) cals.Add((name[0], cal));
                }
            if (cals.Count == 0) return "Nessuna calibrazione salvata: si fa alla prima scansione.";
            foreach (var (kind, cal) in cals) Record(store.Folder, cal, kind);
            var history = History(store.Folder);

            foreach (var (kind, cal) in cals.OrderBy(k => k.Kind).ThenBy(k => k.Cal.Dpi))
            {
                string what = kind == CalibrationStore.Film ? "Pellicola" : "Piano";
                sb.AppendLine($"{what}, {cal.Dpi} dpi (calibrata il {cal.TimeUtc.ToLocalTime():d/M/yyyy HH:mm})");
                var streaks = Streaks(cal);
                if (streaks.Count == 0)
                    sb.AppendLine("  nessuna striscia anomala nel bianco");
                foreach (var s in streaks.Take(8))
                {
                    double mm = s.Width * 25.4 / cal.Dpi;
                    sb.AppendLine($"  striscia a {s.Millimetres:0.0} mm dal bordo sinistro, larga {Math.Max(mm, 25.4 / cal.Dpi):0.0#} mm: " +
                                  $"bianco {(s.Depth < 0 ? "più scuro" : "più chiaro")} del {Math.Abs(s.Depth) * 100:0} % ({s.Channels})");
                }
                if (streaks.Count > 8) sb.AppendLine($"  … e altre {streaks.Count - 8}");
                var same = history.Where(e => e.Kind == kind && e.Dpi == cal.Dpi && Math.Abs(e.ExposureMs - cal.ExposureMs) < 1e-6)
                                  .OrderBy(e => e.TimeUtc).ToList();
                var light = Light(cal);
                if (same.Count > 0 && same[0].TimeUtc < cal.TimeUtc)
                {
                    var first = same[0].Light;
                    double lum = 0, lum0 = 0;
                    for (int c = 0; c < 3; c++) { lum += Luma[c] * light[c]; lum0 += Luma[c] * first[c]; }
                    double ratio = lum / lum0;
                    double warm = (light[0] / light[2]) / (first[0] / first[2]) - 1;
                    sb.AppendLine($"  lampada: {ratio * 100:0} % della luce del {same[0].TimeUtc.ToLocalTime():d/M/yyyy}" +
                                  (Math.Abs(warm) >= 0.03 ? $", {(warm > 0 ? "più calda" : "più fredda")} del {Math.Abs(warm) * 100:0} %" : "") +
                                  (ratio < TiredLamp ? " — la lampada sta invecchiando" : ""));
                }
                else
                    sb.AppendLine("  lampada: prima misura, il confronto parte da qui");
            }
            var all = cals.SelectMany(k => Streaks(k.Cal).Select(s => (k.Kind, s))).ToList();
            if (all.Any(a => a.Kind == CalibrationStore.Flatbed))
                sb.AppendLine().AppendLine("Una striscia nel bianco del piano diventa una riga lungo la corsa del carrello. Spesso è polvere sulla " +
                    "striscia bianca di calibrazione (sotto il bordo del coperchio, prima del vetro) o sul vetro: puliscila con un panno morbido " +
                    "e rifai la calibrazione. Se resta dopo la pulizia, è sullo specchio interno o sul sensore.");
            if (all.Any(a => a.Kind == CalibrationStore.Film))
                sb.AppendLine().AppendLine("Una striscia nel bianco della pellicola viene dal vetro sopra la guida o dalla lampada del coperchio: puliscili.");
            return sb.ToString().TrimEnd();
        }

        private static readonly double[] Luma = { 0.2126, 0.7152, 0.0722 };
    }
}
