using System;
using System.IO;
using System.Threading;

namespace ScanGearTwo.Device
{
    /// <summary>Where Canon's CNQL3203.DLL is: the tables and the firmware are read from it at run time, never copied.</summary>
    public static class CanonDll
    {
        /// <summary>
        /// The DLL next to the program, or vendor\extracted\setupsg\CNQ_X64\CNQL3203.DLL in a parent folder (the
        /// development tree); null if there is none.
        /// </summary>
        public static string Find()
        {
            string beside = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "CNQL3203.DLL");
            if (File.Exists(beside)) return beside;
            for (var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory); dir != null; dir = dir.Parent)
            {
                string p = Path.Combine(dir.FullName, @"vendor\extracted\setupsg\CNQ_X64\CNQL3203.DLL");
                if (File.Exists(p)) return p;
            }
            return null;
        }
    }

    /// <summary>
    /// A whole flatbed scan for a program with a window: opens the scanner, loads the firmware if needed, switches the
    /// flatbed lamp on (warming it up if it was off; it is never switched off), calibrates AFE and white on the strip
    /// with the saved calibration, reads, and hands over the image one shaded row at a time. The same sequence as
    /// <c>sg2 scan</c>, without its test options.
    /// </summary>
    public sealed class FlatbedJob
    {
        /// <summary>Reads above this size go to a temporary file instead of memory.</summary>
        private const long InMemoryLimit = 512L << 20;

        private readonly string _dll;

        public FlatbedJob(string canonDll)
        {
            _dll = canonDll ?? throw new FileNotFoundException("CNQL3203.DLL del pacchetto Canon non trovata.");
        }

        /// <summary>One line per step, for a log.</summary>
        public Action<string> Log { get; set; }

        /// <summary>What the scanner is doing, and how far (0–1, or null when it cannot be told).</summary>
        public Action<string, double?> Progress { get; set; }

        /// <summary>
        /// Age up to which the saved white stands in for the strip read, when the lamp was already on (after a warm-up
        /// it is not where it was). Null: always read the strip.
        /// </summary>
        public TimeSpan? ReuseWhite { get; set; } = TimeSpan.FromMinutes(15);

        /// <summary>Level of the white strip after shading (<see cref="ShadingReference.DefaultTarget"/>).</summary>
        public double Target { get; set; } = ShadingReference.DefaultTarget;

        /// <summary>
        /// Stops the job: a read in progress halfway (<see cref="Scanner.Cancellation"/>), otherwise at the next step or
        /// row. The carriage goes home all the same, and <see cref="OperationCanceledException"/> comes out of
        /// <c>Run</c>.
        /// </summary>
        public CancellationToken Cancellation { get; set; }

        /// <summary>Folder for the temporary file of a large read.</summary>
        public string TempFolder { get; set; } = Path.Combine(Path.GetTempPath(), "ScanGearTwo");

        /// <summary>Width and height in pixels that a read with these settings produces.</summary>
        public static (int Width, int Height) ImageSize(ScanSettings s)
        {
            var mode = FlatbedMode.For(s.Dpi);
            int lines = s.Height * s.Dpi / 3200 + mode.ExtraLines;
            return (s.Width * s.Dpi / 3200, lines - 2 * mode.ColorShift - mode.Stagger);
        }

        /// <summary>
        /// Scans. <paramref name="begin"/> gets the size of the image before the first row; <paramref name="row"/> gets
        /// every row in order (linear RGB, 16 bit, the white strip at <see cref="Target"/>); the array is reused.
        /// </summary>
        public void Run(ScanSettings settings, Action<int, int> begin, Action<int, ushort[]> row)
        {
            var canon = new CanonTables(_dll);
            var fw = Firmware.FromCanonDll(_dll);
            Report("Collegamento allo scanner", null);
            using (var s = Scanner.Open())
            {
                s.Cancellation = Cancellation;
                var init = s.Initialize(fw);
                Log?.Invoke(init.FirmwareLoaded ? "Firmware caricato" : "Firmware già attivo");
                s.WriteDefaultStartPosition();

                try
                {
                    bool lampOn = (s.ReadRegister(Scanner.RegLampLevel) & 0x0C) == 0x0C;
                    s.FilmLampOff();
                    s.FlatbedLampOn();
                    if (!lampOn)
                    {
                        Report("Riscaldamento della lampada", null);
                        var warm = LampWarmUp.Run(s, canon, LampWarmUp.DefaultMaxSeconds, Log);
                        Log?.Invoke(warm.Stable ? $"Lampada stabile dopo {warm.Seconds:0} s"
                            : $"Lampada non ancora stabile dopo {warm.Seconds:0} s");
                    }

                    Report("Calibrazione", null);
                    var cal = ScanCalibration.Prepare(s, canon, settings, new CalibrationStore(), lampOn ? ReuseWhite : null, log: Log);
                    var shading = cal.Reference;
                    Log?.Invoke(cal.WhiteReused ? "Bianco salvato riusato" : $"AFE in {cal.Afe?.Reads} letture");

                    var (w, h) = ImageSize(settings);
                    string rawPath = null;
                    if ((long)w * h * 6 > InMemoryLimit)
                    {
                        Directory.CreateDirectory(TempFolder);
                        rawPath = Path.Combine(TempFolder, $"lettura-{Guid.NewGuid():N}.raw");
                    }
                    try
                    {
                        Report("Lettura", 0);
                        var raw = s.ReadFlatbed(canon, settings, (got, total) => Report("Lettura", (double)got / total), rawPath);
                        Report("Ritorno a casa", null);
                        s.ReturnHome(canon);
                        // At 3200 dpi the read stops before the padding past the sensor: the black is read apart.
                        double[][] black = s.ReadsPadding(settings) ? null : s.ReadPaddingBlack(canon, settings);
                        if (black == null)
                        {
                            black = shading.MeasureBlack(raw, out int shifted);
                            if (shifted >= 0)
                            {
                                Log?.Invoke($"Lettura sfasata dalla riga {shifted}: nero della striscia");
                                black = shading.Black;
                            }
                        }

                        begin(raw.OutputPixels, LineAssembler.Height(raw));
                        int height = LineAssembler.Height(raw);
                        LineAssembler.AssembleRows(raw, shading.LineCorrector(raw, black, Target), (y, rgb) =>
                        {
                            row(y, rgb);
                            if (y % 64 != 0) return;
                            Cancellation.ThrowIfCancellationRequested();
                            Report("Elaborazione", (double)y / height);
                        });
                    }
                    finally
                    {
                        if (rawPath != null) try { File.Delete(rawPath); } catch (IOException) { }
                    }
                }
                finally
                {
                    // After an error or a cancellation too: the carriage is never left out on the glass.
                    try { s.ReturnHome(canon); }
                    catch (Exception e) when (e is ScannerException || e is TimeoutException || e is IOException)
                    {
                        Log?.Invoke($"Ritorno a casa non riuscito: {e.Message}");
                    }
                }
            }
        }

        private void Report(string what, double? fraction) => Progress?.Invoke(what, fraction);
    }
}
