using System;
using System.IO;
using System.Linq;

namespace ScanGearTwo.Device
{
    /// <summary>
    /// A calibration kept on disk, flatbed or film: the AFE values and the white reference of one resolution, with the
    /// settings they were found with. Like Canon's CNQL3203.cal and .shd files (docs/protocollo-scansione.md §8), in a format
    /// of our own.
    /// </summary>
    public sealed class SavedCalibration
    {
        public int Dpi { get; set; }
        public double ExposureMs { get; set; }

        /// <summary>X and width of the strip read, and start position X: they decide which columns the white covers.</summary>
        public int X { get; set; }
        public int Width { get; set; }
        public int StartX { get; set; }

        public DateTime TimeUtc { get; set; }
        public byte[] Gain { get; set; }
        public byte[] Offset { get; set; }
        public ShadingReference Reference { get; set; }

        /// <summary>Whether the AFE values suit a scan: same resolution and exposure.</summary>
        public bool AfeSuits(ScanSettings s) => Dpi == s.Dpi && Math.Abs(ExposureMs - Exposure(s)) < 1e-6;

        /// <summary>Whether the white reference suits a scan: same AFE conditions and same columns.</summary>
        public bool WhiteSuits(ScanSettings s, int startX) => AfeSuits(s) && X == s.X && Width == s.Width && StartX == startX;

        public static double Exposure(ScanSettings s) => s.ExposureMs ?? FlatbedMode.For(s.Dpi).DefaultExposureMs;
    }

    /// <summary>
    /// Folder of the saved calibrations, one file per kind and resolution (piano-&lt;dpi&gt;.cal,
    /// pellicola-&lt;dpi&gt;.cal), by default %LOCALAPPDATA%\ScanGearTwo\Calibrazione.
    /// </summary>
    public sealed class CalibrationStore
    {
        private const int Magic = 0x43324753;   // "SG2C"
        private const int Version = 1;

        /// <summary>Kinds of calibration: white strip and flatbed lamp, or bare glass above the holder and film lamp.</summary>
        public const string Flatbed = "piano", Film = "pellicola";

        public string Folder { get; }

        public CalibrationStore(string folder = null)
        {
            Folder = folder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ScanGearTwo", "Calibrazione");
        }

        public string PathFor(int dpi, string kind = Flatbed) => Path.Combine(Folder, $"{kind}-{dpi}.cal");

        /// <summary>The calibration saved for this resolution, or null if there is none or it cannot be read.</summary>
        public SavedCalibration Load(int dpi, string kind = Flatbed)
        {
            string path = PathFor(dpi, kind);
            if (!File.Exists(path)) return null;
            try
            {
                using (var r = new BinaryReader(File.OpenRead(path)))
                {
                    if (r.ReadInt32() != Magic || r.ReadInt32() != Version) return null;
                    return new SavedCalibration
                    {
                        Dpi = r.ReadInt32(),
                        ExposureMs = r.ReadDouble(),
                        X = r.ReadInt32(),
                        Width = r.ReadInt32(),
                        StartX = r.ReadInt32(),
                        TimeUtc = new DateTime(r.ReadInt64(), DateTimeKind.Utc),
                        Gain = r.ReadBytes(3),
                        Offset = r.ReadBytes(3),
                        Reference = ShadingReference.Read(r),
                    };
                }
            }
            catch (Exception e) when (e is IOException || e is EndOfStreamException)
            {
                return null;
            }
        }

        /// <summary>Writes the calibration, replacing the previous one only once the new file is complete.</summary>
        public void Save(SavedCalibration c, string kind = Flatbed)
        {
            Directory.CreateDirectory(Folder);
            string path = PathFor(c.Dpi, kind), temp = path + ".tmp";
            using (var w = new BinaryWriter(File.Create(temp)))
            {
                w.Write(Magic);
                w.Write(Version);
                w.Write(c.Dpi);
                w.Write(c.ExposureMs);
                w.Write(c.X);
                w.Write(c.Width);
                w.Write(c.StartX);
                w.Write(c.TimeUtc.Ticks);
                w.Write(c.Gain);
                w.Write(c.Offset);
                c.Reference.Write(w);
            }
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
            // The history of the lamp and the streaks (CalibrationCheck); a failure there does not spoil the calibration.
            try { CalibrationCheck.Record(Folder, c, kind); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// AFE and white reference for a scan, using the store: the saved AFE values are the starting point of
    /// <see cref="AfeCalibration"/> (one white read when they still hold), and the saved white can stand in for the
    /// white read altogether when recent enough.
    /// </summary>
    public sealed class ScanCalibration
    {
        public const byte MaxGain = 0xFF;

        public ShadingReference Reference { get; private set; }

        /// <summary>The strip read, or null when the saved white was reused.</summary>
        public RawScan Strip { get; private set; }

        /// <summary>The AFE calibration run, or null when the saved white was reused.</summary>
        public AfeCalibration Afe { get; private set; }

        /// <summary>The saved calibration that was reused or that started the AFE, if any.</summary>
        public SavedCalibration Saved { get; private set; }

        public bool WhiteReused => Strip == null;

        /// <param name="reuseWhite">
        /// Age up to which a saved white is used without reading the strip; null never. Only when the lamp was already
        /// on: after a warm-up the lamp is not yet where it was.
        /// </param>
        /// <param name="fixedAfe">Use the AFE values of <paramref name="settings"/> as they are, without calibrating.</param>
        /// <param name="kind">Kind of calibration: <see cref="CalibrationStore.Flatbed"/> or <see cref="CalibrationStore.Film"/>.</param>
        /// <param name="readWhite">The white read; by default the flatbed strip. For film <see cref="Film.ReadWhite"/>.</param>
        /// <param name="targetSpan">Span target of <see cref="AfeCalibration.Run"/>.</param>
        public static ScanCalibration Prepare(Scanner scanner, CanonTables canon, ScanSettings settings, CalibrationStore store,
            TimeSpan? reuseWhite = null, bool fixedAfe = false, Action<string> log = null, string kind = CalibrationStore.Flatbed,
            Func<ScanSettings, RawScan> readWhite = null, double targetSpan = AfeCalibration.TargetSpan)
        {
            var r = new ScanCalibration();
            readWhite = readWhite ?? (s => scanner.ReadWhiteStrip(canon, s));
            int startX = scanner.ReadStartPosition().X;
            var saved = store?.Load(settings.Dpi, kind);

            if (!fixedAfe && Reusable(saved, settings, startX, reuseWhite))
            {
                settings.AfeGain = saved.Gain.ToArray();
                settings.AfeOffset = saved.Offset.ToArray();
                r.Saved = saved;
                r.Reference = saved.Reference;
                return r;
            }

            if (fixedAfe)
            {
                var strip = readWhite(settings);
                r.Strip = strip;
                r.Reference = ShadingReference.FromStrip(strip,
                    scanner.ReadsPadding(settings) ? null : scanner.ReadPaddingBlack(canon, settings));
                return r;
            }

            if (saved != null && saved.AfeSuits(settings) && settings.AfeGain == null && settings.AfeOffset == null)
            {
                settings.AfeGain = saved.Gain.ToArray();
                settings.AfeOffset = saved.Offset.ToArray();
                r.Saved = saved;
            }
            r.Afe = AfeCalibration.Run(scanner, canon, settings, log, readWhite, targetSpan);
            r.Strip = r.Afe.Strip;
            r.Reference = r.Afe.Reference;
            // Targets missed, or reached only at the highest gain: the light was not the usual one (film lamp under the
            // white mat, 2/11/2026: FF/FF/FF instead of D7/9F/BA), and the values would only mislead the next scan.
            if (!r.Afe.Converged || r.Afe.Gain.Contains(MaxGain))
            {
                log?.Invoke("Calibrazione non salvata: obiettivi AFE non raggiunti o guadagno al massimo");
                return r;
            }
            store?.Save(new SavedCalibration
            {
                Dpi = settings.Dpi,
                ExposureMs = SavedCalibration.Exposure(settings),
                X = settings.X,
                Width = settings.Width,
                StartX = startX,
                TimeUtc = DateTime.UtcNow,
                Gain = r.Afe.Gain,
                Offset = r.Afe.Offset,
                Reference = r.Reference,
            }, kind);
            return r;
        }

        /// <summary>
        /// Whether a saved white can stand in for the white read: it suits the scan and is at most
        /// <paramref name="reuseWhite"/> old (never when null).
        /// </summary>
        public static bool Reusable(SavedCalibration saved, ScanSettings settings, int startX, TimeSpan? reuseWhite) =>
            saved != null && reuseWhite != null && saved.WhiteSuits(settings, startX) && DateTime.UtcNow - saved.TimeUtc <= reuseWhite.Value;
    }
}
