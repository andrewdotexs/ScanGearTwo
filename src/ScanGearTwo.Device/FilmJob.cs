using System;
using System.IO;
using System.Threading;
using System.Linq;

namespace ScanGearTwo.Device
{
    /// <summary>
    /// A whole film scan for a program with a window, the sequence of <c>sg2 pellicola --lampada</c>: opens the scanner,
    /// switches the flatbed lamp off and the film lamp on (the one case where the flatbed lamp goes off; it comes back,
    /// with its warm-up, at the next flatbed scan), warms the film lamp up unless a recent white can stand in, finds the
    /// edge of the holder, calibrates on the bare glass above it, reads, and hands over the image one row at a time,
    /// shaded and corrected with the light map of the holder when there is one. The film lamp stays on afterwards, so
    /// that the next film scan can skip the warm-up.
    /// </summary>
    public sealed class FilmJob
    {
        /// <summary>Reads above this size go to a temporary file instead of memory.</summary>
        private const long InMemoryLimit = 512L << 20;

        /// <summary>Resolution of the preview of the holder: the lowest film resolution, 693 × 2677 pixels.</summary>
        public const int PreviewDpi = 400;

        /// <summary>Resolutions for film: from 400 dpi up (the white read needs it).</summary>
        public static readonly int[] Resolutions = { 400, 800, 1600, 3200 };

        private readonly string _dll;

        public FilmJob(string canonDll)
        {
            _dll = canonDll ?? throw new FileNotFoundException("CNQL3203.DLL del pacchetto Canon non trovata.");
        }

        /// <summary>One line per step, for a log.</summary>
        public Action<string> Log { get; set; }

        /// <summary>What the scanner is doing, and how far (0–1, or null when it cannot be told).</summary>
        public Action<string, double?> Progress { get; set; }

        /// <summary>
        /// Age up to which the saved white and AFE stand in for the warm-up and the white read, when the film lamp was
        /// already on: switched on and warmed up by an earlier film scan. Null: always warm up and read the white.
        /// </summary>
        public TimeSpan? ReuseWhite { get; set; } = TimeSpan.FromMinutes(15);

        /// <summary>
        /// Stops the job: a read in progress halfway (<see cref="Scanner.Cancellation"/>), otherwise at the next step or
        /// row. The carriage goes home all the same, and <see cref="OperationCanceledException"/> comes out of
        /// <c>Run</c>.
        /// </summary>
        public CancellationToken Cancellation { get; set; }

        /// <summary>
        /// Multi-exposure: after the normal read, a second one of the same area with the exposure × this factor and the
        /// same AFE, merged with the first (<see cref="ExposureMerge"/>). 0 or 1: one read. Only for images that fit in
        /// memory twice (<see cref="MultiExposureLimit"/>); the preview, with recognition, is always a single read.
        /// </summary>
        public double LongExposure { get; set; }

        /// <summary>
        /// Slowest carriage allowed for the long read, as time per 1/3200" of travel: Canon's slowest, 20 ms per line in its
        /// 3200 dpi negative scans. The long read is never slower: × 4 up to 1600 dpi, × 2 at 3200.
        /// </summary>
        public const double SlowestMsPer3200 = 20;

        /// <summary>The factor the long read gets at a resolution: the one asked, within <see cref="SlowestMsPer3200"/>.</summary>
        public static double LongFactor(int dpi, double asked) =>
            Math.Min(asked, SlowestMsPer3200 * 3200.0 / dpi / Film.DefaultExposureMs(dpi));

        /// <summary>Largest image (bytes, 16-bit RGB) read with multi-exposure: both reads are kept in memory.</summary>
        public const long MultiExposureLimit = 512L << 20;

        /// <summary>After a run with multi-exposure: the merge measured between the two reads, or null.</summary>
        public ExposureMerge Merge { get; private set; }

        /// <summary>Folder for the temporary file of a large read.</summary>
        public string TempFolder { get; set; } = Path.Combine(Path.GetTempPath(), "ScanGearTwo");

        /// <summary>After a run with recognition: <see cref="Film.StripContent"/> or <see cref="Film.SlideContent"/>.</summary>
        public string Content { get; private set; }

        /// <summary>
        /// After a run with recognition: the window of each frame or slide, in film coordinates. Frames of a strip are
        /// fitted to the opening of the holder (<see cref="StripFrames"/>); slides have their fixed windows.
        /// </summary>
        public (int X, int Y, int Width, int Height)[] Windows { get; private set; }

        /// <summary>After a run: whether the holder has no light map yet, so the light is not corrected along it.</summary>
        public bool MapMissing { get; private set; }

        /// <summary>After a run: whether the edge of the holder was found, or the fixed position was used.</summary>
        public bool HolderFound { get; private set; }

        /// <summary>Settings of the preview: the whole window of the holder.</summary>
        public static ScanSettings PreviewSettings() => Film.Settings(PreviewDpi);

        /// <summary>
        /// Scans the area of <paramref name="settings"/> (film coordinates, as <see cref="Film.Settings"/>).
        /// <paramref name="begin"/> gets the size of the image before the first row; <paramref name="row"/> gets every row
        /// in order (linear RGB, 16 bit, bare glass at <see cref="Film.ShadingTarget"/>); the array is reused.
        /// </summary>
        /// <param name="recognise">Whether to tell slides from a strip (the read must cover the slide openings).</param>
        public void Run(ScanSettings settings, bool recognise, Action<int, int> begin, Action<int, ushort[]> row)
        {
            var canon = new CanonTables(_dll);
            var fw = Firmware.FromCanonDll(_dll);
            var store = new CalibrationStore();
            Report("Collegamento allo scanner", null);
            using (var s = Scanner.Open())
            {
                s.Cancellation = Cancellation;
                var init = s.Initialize(fw);
                Log?.Invoke(init.FirmwareLoaded ? "Firmware caricato" : "Firmware già attivo");
                s.WriteDefaultStartPosition();
                s.WriteStartPosition(Film.StartY, Film.StartX);
                try
                {
                    // As Canon: the flatbed lamp off first, then the film lamp; its light reflected by the film would
                    // add up to 11 % of the white.
                    bool wasOn = s.FilmLampSwitchedOn;
                    s.FlatbedLampOff();
                    s.FilmLampOn();
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    while (!s.FilmLampLit && clock.Elapsed.TotalSeconds < 5) System.Threading.Thread.Sleep(100);
                    if (!s.FilmLampLit)
                        throw new ScannerException("La lampada del coperchio non risulta accesa: il cavo dell'unità pellicola è collegato?");

                    var reuse = wasOn ? ReuseWhite : null;
                    var saved = store.Load(settings.Dpi, CalibrationStore.Film);
                    if (reuse == null || saved == null || DateTime.UtcNow - saved.TimeUtc > reuse.Value)
                    {
                        // Always checked otherwise: an old CCFL may not have struck yet even when it reads as lit.
                        Report("Riscaldamento della lampada del coperchio", null);
                        var warm = LampWarmUp.Run(s, canon, LampWarmUp.DefaultMaxSeconds, Log,
                            w => Film.ReadWhite(s, canon, w), Film.Settings(800));
                        Log?.Invoke(warm.Stable ? $"Lampada stabile dopo {warm.Seconds:0} s"
                            : $"Lampada non ancora stabile dopo {warm.Seconds:0} s");
                    }

                    Report("Ricerca della guida", null);
                    var found = Film.FindHolder(s, canon, Log);
                    HolderFound = found != null;
                    if (found != null) s.WriteStartPosition(found.Value.Y, found.Value.X);
                    else Log?.Invoke("Bordo della guida non trovato: posizione fissa");

                    Report("Calibrazione", null);
                    var cal = ScanCalibration.Prepare(s, canon, settings, store, reuse, log: Log, kind: CalibrationStore.Film,
                        readWhite: w => Film.ReadWhite(s, canon, w), targetSpan: Film.TargetSpan);
                    // Through the white mat the light is a third of the bare lamp's, and even the highest gain falls
                    // short; the calibration is then not saved.
                    if (!cal.WhiteReused && cal.Afe.Gain.Contains(ScanCalibration.MaxGain))
                        throw new ScannerException("Luce della pellicola troppo debole anche al guadagno massimo: " +
                            "togli il tappetino bianco dal coperchio.");
                    var shading = cal.Reference;
                    Log?.Invoke(cal.WhiteReused ? "Bianco salvato riusato" : $"AFE in {cal.Afe.Reads} letture");

                    var (w0, h0) = FlatbedJob.ImageSize(settings);
                    string rawPath = null;
                    if ((long)w0 * h0 * 6 > InMemoryLimit)
                    {
                        Directory.CreateDirectory(TempFolder);
                        rawPath = Path.Combine(TempFolder, $"pellicola-{Guid.NewGuid():N}.raw");
                    }
                    try
                    {
                        Report("Lettura", 0);
                        var raw = s.ReadFlatbed(canon, settings, (got, total) => Report("Lettura", (double)got / total), rawPath);
                        var start = s.ReadStartPosition();
                        Report("Ritorno a casa", null);
                        s.ReturnHome(canon);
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

                        Content = recognise ? Film.RecogniseContent(raw, settings, shading, black) : null;
                        var map = FilmMap.Load(store, FilmMap.DefaultHolder);
                        MapMissing = map == null;
                        var light = map?.RowCorrector(settings, start);

                        int height = LineAssembler.Height(raw);
                        Merge = null;
                        if (LongExposure > 1 && !recognise && (long)raw.OutputPixels * height * 6 <= MultiExposureLimit)
                        {
                            MultiExposure(s, canon, settings, raw, shading, black, light, begin, row);
                            return;
                        }
                        var strip = Content == Film.StripContent ? new StripFrames(settings, raw.OutputPixels) : null;
                        begin(raw.OutputPixels, height);
                        LineAssembler.AssembleRows(raw, shading.LineCorrector(raw, black, Film.ShadingTarget), (y, rgb) =>
                        {
                            light?.Invoke(y, rgb);
                            strip?.Add(y, rgb);
                            row(y, rgb);
                            if (y % 64 != 0) return;
                            Cancellation.ThrowIfCancellationRequested();
                            Report("Elaborazione", (double)y / height);
                        });
                        if (Content == Film.SlideContent)
                            Windows = Enumerable.Range(1, Film.Slides).Select(Film.Slide).ToArray();
                        else if (strip != null)
                        {
                            Windows = Enumerable.Range(1, Film.Frames).Select(strip.Window).ToArray();
                            for (int n = 0; n < Windows.Length; n++)
                                Log?.Invoke($"Fotogramma {n + 1}: X {Windows[n].X}, larghezza {Windows[n].Width}");
                        }
                    }
                    finally
                    {
                        if (rawPath != null) try { File.Delete(rawPath); } catch (IOException) { }
                    }
                }
                finally
                {
                    s.ReturnHome(canon);
                    s.WriteDefaultStartPosition();
                }
            }
        }

        /// <summary>
        /// The second read of a multi-exposure, then both developed in memory, measured against each other and handed
        /// over merged. The carriage is home after the first read; the second starts from home like it.
        /// </summary>
        private void MultiExposure(Scanner s, CanonTables canon, ScanSettings settings, RawScan raw, ShadingReference shading,
            double[][] black, Action<int, ushort[]> light, Action<int, int> begin, Action<int, ushort[]> row)
        {
            int width = raw.OutputPixels, height = LineAssembler.Height(raw);
            var normal = Develop(raw, shading, black, light, "Elaborazione della prima lettura");

            var second = settings.Clone();
            double factor = LongFactor(settings.Dpi, LongExposure);
            second.ExposureMs = (settings.ExposureMs ?? Film.DefaultExposureMs(settings.Dpi)) * factor;
            Log?.Invoke($"Seconda lettura con posa {second.ExposureMs:0.##} ms");
            Report("Seconda lettura (posa lunga)", 0);
            var raw2 = s.ReadFlatbed(canon, second, (got, total) => Report("Seconda lettura (posa lunga)", (double)got / total));
            Report("Ritorno a casa", null);
            s.ReturnHome(canon);
            double[][] black2 = s.ReadsPadding(second) ? null : s.ReadPaddingBlack(canon, second);
            if (black2 == null)
            {
                black2 = shading.MeasureBlack(raw2, out int shifted);
                if (shifted >= 0) black2 = shading.Black;
            }
            if (LineAssembler.Height(raw2) != height || raw2.OutputPixels != width)
                throw new ScannerException("La seconda lettura non ha le dimensioni della prima.");
            var longer = Develop(raw2, shading, black2, light, "Elaborazione della seconda lettura");

            Merge = ExposureMerge.Measure(normal, longer, width, height, factor);
            Log?.Invoke($"Multi-esposizione: {Merge}");
            begin(width, height);
            var line = new ushort[width * 3];
            for (int y = 0; y < height; y++)
            {
                int yb = Math.Max(0, Math.Min(height - 1, y + Merge.ShiftY));
                for (int x = 0; x < width; x++)
                {
                    int xb = Math.Max(0, Math.Min(width - 1, x + Merge.ShiftX));
                    long pa = ((long)y * width + x) * 3, pb = ((long)yb * width + xb) * 3;
                    for (int c = 0; c < 3; c++) line[x * 3 + c] = Merge.Sample(c, normal[pa + c], longer[pb + c]);
                }
                row(y, line);
                if (y % 64 != 0) continue;
                Cancellation.ThrowIfCancellationRequested();
                Report("Unione delle due letture", (double)y / height);
            }
        }

        /// <summary>A whole read shaded and corrected with the light map, in memory.</summary>
        private ushort[] Develop(RawScan raw, ShadingReference shading, double[][] black, Action<int, ushort[]> light, string step)
        {
            int width = raw.OutputPixels, height = LineAssembler.Height(raw);
            var image = new ushort[(long)width * height * 3];
            LineAssembler.AssembleRows(raw, shading.LineCorrector(raw, black, Film.ShadingTarget), (y, rgb) =>
            {
                light?.Invoke(y, rgb);
                Array.Copy(rgb, 0, image, (long)y * width * 3, width * 3);
                if (y % 64 != 0) return;
                Cancellation.ThrowIfCancellationRequested();
                Report(step, (double)y / height);
            });
            return image;
        }

        private void Report(string what, double? fraction) => Progress?.Invoke(what, fraction);
    }
}
