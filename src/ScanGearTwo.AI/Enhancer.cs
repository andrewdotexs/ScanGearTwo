using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScanGearTwo.Device;

namespace ScanGearTwo.AI
{
    /// <summary>
    /// The AI corrections of a scan, in the order they are applied: colour cast, colours for black and white, dust and
    /// scratches, noise and grain, then enlargement. A step whose setting is 0 (or 1 for the enlargement) is skipped.
    /// The result is a new image; the colour and dust steps work on the image passed in, which they change.
    /// </summary>
    public sealed class Enhancer : IDisposable
    {
        public const string SuperResolutionModel = "realesr-general-x4v3.onnx", DenoiseModel = "ffdnet-color.onnx";

        /// <summary>Enlargement: 1 (none), 2 or 4. The network always works at ×4; ×2 averages its output 2 × 2.</summary>
        public int Scale { get; set; } = 1;

        /// <summary>How much the enlargement also smooths, 0 to 1 (Real-ESRGAN's denoise strength; 0.5 is its default).</summary>
        public double ScaleSmoothing { get; set; } = 0.5;

        /// <summary>Noise and grain removal: the noise level the cleaner assumes, 0 (off) to 50 in 8-bit steps.</summary>
        public double Noise { get; set; }

        /// <summary>
        /// Dust and scratches, found by our detector: the probability above which a pixel is a defect (0 = off; 0.5
        /// is the usual; lower finds more).
        /// </summary>
        public double Dust { get; set; }

        /// <summary>Colour cast removed by our network (<see cref="CastRemover"/>): 0 (off) to 1 (all of it).</summary>
        public double WhiteBalance { get; set; }

        /// <summary>Black and white pictures coloured by DDColor (<see cref="Colorizer"/>); colour ones are left.</summary>
        public bool Colorize { get; set; }

        /// <summary>What the colour steps did in the last run, for the status line; null if they were off.</summary>
        public string LastColorNote { get; private set; }

        /// <summary>What the defects look like: light on negatives, dark on slides and prints.</summary>
        public DustKind DustKind { get; set; } = DustKind.Light;

        /// <summary>The defects found and filled in the last run (1 = defect), and how many.</summary>
        public byte[] LastDustMask { get; private set; }
        public int LastDustCount { get; private set; }

        public bool CpuOnly { get; set; }

        public Action<string> Log { get; set; }

        private OnnxModel _sr, _denoise;
        private DustDetector _dust;
        private CastRemover _cast;
        private Colorizer _colorizer;

        public bool IsNone => Scale <= 1 && Noise <= 0 && Dust <= 0 && WhiteBalance <= 0 && !Colorize;

        /// <summary>Where the last network loaded runs: "GPU", "CPU", or null before the first.</summary>
        public string Device { get; private set; }

        public (int Width, int Height) OutputSize(int width, int height) =>
            (width * Math.Max(1, Scale), height * Math.Max(1, Scale));

        /// <summary>Runs the steps on an image. <paramref name="progress"/> gets the step name and its fraction done.</summary>
        public void Run(RgbImage image, Action<int, ushort[]> row, Action<string, double> progress = null)
        {
            if (Scale != 1 && Scale != 2 && Scale != 4) throw new ArgumentException("Ingrandimento possibile: 1, 2 o 4.");
            var current = image;
            LastDustMask = null;
            LastDustCount = 0;
            LastColorNote = null;
            if (WhiteBalance > 0 || Colorize)
            {
                // A black and white picture has no cast to speak of: only colouring, if asked, applies.
                bool mono = ColorMath.IsMonochrome(image);
                if (Colorize && mono)
                {
                    if (_colorizer == null)
                    {
                        _colorizer = new Colorizer(CpuOnly);
                        Device = _colorizer.Device;
                    }
                    _colorizer.Run(image, f => progress?.Invoke("Colori del bianco e nero", f));
                    LastColorNote = "colorata";
                }
                else if (WhiteBalance > 0 && !mono)
                {
                    if (_cast == null)
                    {
                        _cast = new CastRemover(CpuOnly);
                        Device = _cast.Device;
                    }
                    var g = _cast.Run(image, WhiteBalance, f => progress?.Invoke("Bilanciamento del bianco", f));
                    LastColorNote = $"dominante tolta (R ×{g[0]:0.00}, G ×{g[1]:0.00}, B ×{g[2]:0.00})";
                }
                else if (Colorize)
                    LastColorNote = "a colori, non colorata";
                if (LastColorNote != null) Log?.Invoke("Colore: " + LastColorNote);
            }
            if (Dust > 0)
            {
                if (_dust == null)
                {
                    _dust = new DustDetector(CpuOnly);
                    Device = _dust.Device;
                }
                _dust.Threshold = Dust;
                var (mask, count) = _dust.Find(image, DustKind, f => progress?.Invoke("Polvere e graffi", f * 0.7));
                DustDetector.Repair(image, mask, f => progress?.Invoke("Polvere e graffi", 0.7 + f * 0.3));
                LastDustMask = mask;
                LastDustCount = count;
                Log?.Invoke($"Polvere e graffi: {count} difetti");
            }
            if (Noise > 0)
            {
                var clean = new RgbImage(current.Width, current.Height, current.Dpi);
                float sigma = (float)(Noise / 255);
                var model = _denoise ?? (_denoise = Load(DenoiseModel));
                Action<int, ushort[]> into = (y, r) => Array.Copy(r, 0, clean.Pixels, (long)y * r.Length, r.Length);
                TileRunner.Run(current, 1, 1, t => model.Run(t, ("sigma", sigma)), Scale > 1 ? into : row,
                    f => progress?.Invoke("Rumore e grana", f));
                if (Scale <= 1) return;
                current = clean;
            }
            if (Scale > 1)
            {
                float smoothing = (float)Math.Max(0, Math.Min(1, ScaleSmoothing));
                var model = _sr ?? (_sr = Load(SuperResolutionModel));
                TileRunner.Run(current, 4, Scale, t => model.Run(t, ("denoise", smoothing)), row,
                    f => progress?.Invoke("Super-risoluzione", f));
                return;
            }
            for (int y = 0; y < image.Height; y++)   // nothing to do: the image as it is
            {
                var r = new ushort[image.Width * 3];
                Array.Copy(image.Pixels, (long)y * r.Length, r, 0, r.Length);
                row(y, r);
            }
        }

        private OnnxModel Load(string file)
        {
            var m = new OnnxModel(file, CpuOnly);
            Device = m.Device;
            Log?.Invoke($"{file}: {m.Device}");
            return m;
        }

        /// <summary>
        /// Reads a file, corrects it and writes the result: 16-bit TIFF for .tif, otherwise PNG or JPEG (8 bit) by the
        /// extension. The resolution grows with the enlargement, so the printed size stays the same.
        /// </summary>
        public void Apply(string input, string output, Action<string, double> progress = null)
        {
            var image = Read(input);
            var (w, h) = OutputSize(image.Width, image.Height);
            int dpi = image.Dpi > 0 ? image.Dpi * Math.Max(1, Scale) : 0;
            string ext = Path.GetExtension(output).ToLowerInvariant();
            if (ext == ".tif" || ext == ".tiff")
            {
                using (var tiff = new TiffWriter(output, w, h, dpi > 0 ? dpi : 300))
                    Run(image, (y, r) => tiff.WriteRow(r), progress);
                return;
            }
            if ((long)w * h * 3 > 0x7FFFFFC7) throw new InvalidOperationException("Risultato troppo grande per PNG o JPEG: usare il TIFF.");
            var bgr = new byte[(long)w * h * 3];
            Run(image, (y, r) =>
            {
                long o = (long)y * w * 3;
                for (int x = 0; x < w; x++, o += 3)
                {
                    bgr[o] = (byte)((r[x * 3 + 2] + 128) / 257);
                    bgr[o + 1] = (byte)((r[x * 3 + 1] + 128) / 257);
                    bgr[o + 2] = (byte)((r[x * 3] + 128) / 257);
                }
            }, progress);
            double d = dpi > 0 ? dpi : 96;
            var bitmap = BitmapSource.Create(w, h, d, d, PixelFormats.Bgr24, null, bgr, w * 3);
            BitmapEncoder encoder = ext == ".png" ? new PngBitmapEncoder() : (BitmapEncoder)new JpegBitmapEncoder { QualityLevel = 92 };
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var f = File.Create(output)) encoder.Save(f);
        }

        public static RgbImage Read(string path) => RgbImage.Read(path);

        public void Dispose()
        {
            _sr?.Dispose();
            _denoise?.Dispose();
            _dust?.Dispose();
            _cast?.Dispose();
            _colorizer?.Dispose();
        }
    }
}
