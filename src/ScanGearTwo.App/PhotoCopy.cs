using System;
using System.Linq;
using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScanGearTwo.Device;

namespace ScanGearTwo.App
{
    /// <summary>
    /// A photocopy: a scan of the glass (or of the selection) sent straight to a printer, as a copier would. At 100 %
    /// the corner of the glass lands on the corner of the sheet and the printer's margins cut what falls under them;
    /// "fit" scales the area to the printable part of the sheet and centres it.
    /// </summary>
    internal sealed class PhotoCopy
    {
        /// <summary>Resolution of a copy: enough for text and pictures on paper, an A4 page in about 45 MB.</summary>
        public const int Dpi = 400;

        /// <summary>
        /// The background (the paper, the lid) is printed white, as on a copier: its level changes with the paper (coated
        /// paper 0.9 times the strip, the lid 1.0, plain paper up to 1.9), so it is found in each copy. A background is a
        /// peak of the brightness histogram holding at least <see cref="BackgroundShare"/> of the pixels, above half the
        /// strip; the darkest one counts, so a lid around a sheet goes white too.
        /// </summary>
        private const double BackgroundShare = 0.05;

        /// <summary>
        /// White point against the background level: a little below it, so that most of the paper's noise (about ±3 %)
        /// goes white as well. The rest of the picture only gets 3 % brighter.
        /// </summary>
        private const double BackgroundMargin = 0.97;

        /// <summary>Bins of the brightness histogram: 64 levels each.</summary>
        private const int Bins = 1024, BinShift = 6;

        private readonly bool _gray;
        private int _width, _height;
        private ushort[] _linear;
        private readonly long[] _histogram = new long[Bins];

        public PhotoCopy(bool gray) => _gray = gray;

        /// <summary>Level printed as white in the last <see cref="Print"/>, as a multiple of the strip.</summary>
        public double White { get; private set; }

        public void Begin(int width, int height)
        {
            _width = width;
            _height = height;
            _linear = new ushort[(long)width * height * (_gray ? 1 : 3)];
        }

        public void Row(int y, ushort[] rgb)
        {
            long o = (long)y * _width * (_gray ? 1 : 3);
            for (int x = 0; x < _width; x++)
            {
                int l = (int)(0.2126 * rgb[x * 3] + 0.7152 * rgb[x * 3 + 1] + 0.0722 * rgb[x * 3 + 2]);
                _histogram[l >> BinShift]++;
                if (_gray) _linear[o++] = (ushort)l;
                else
                {
                    _linear[o++] = rgb[x * 3];
                    _linear[o++] = rgb[x * 3 + 1];
                    _linear[o++] = rgb[x * 3 + 2];
                }
            }
        }

        /// <summary>Linear level printed as white: the background with its margin, or the 99.5th percentile without one.</summary>
        private double FindWhite()
        {
            long total = _histogram.Sum();
            const int half = 8;   // bins on each side counted with a peak: ±512 levels, ±1.6 % of the strip
            int from = (int)(ShadingReference.DefaultTarget / 2) >> BinShift;
            for (int b = Math.Max(from, half); b < Bins - half; b++)
            {
                long mass = 0;
                bool top = true;
                for (int i = b - half; i <= b + half; i++)
                {
                    mass += _histogram[i];
                    if (_histogram[i] > _histogram[b]) top = false;
                }
                if (top && mass >= total * BackgroundShare)
                    return Math.Min(65535, ((b << BinShift) + 32) * BackgroundMargin);
            }
            long acc = 0;
            for (int b = 0; b < Bins; b++)
                if ((acc += _histogram[b]) >= total * 0.995) return Math.Max(ShadingReference.DefaultTarget / 2, (b + 1) << BinShift);
            return 65535;
        }

        /// <summary>
        /// Prints on the printer chosen in <paramref name="dialog"/>, with its copies and paper. <paramref name="area"/>
        /// is the scanned area, for its place on the glass at 100 %.
        /// </summary>
        public void Print(PrintDialog dialog, ScanSettings area, bool fit)
        {
            double white = FindWhite();
            White = white / ShadingReference.DefaultTarget;
            var curve = new byte[65536];
            for (int v = 0; v < 65536; v++)
            {
                double l = Math.Min(1, v / white);
                curve[v] = (byte)Math.Round(255 * (l <= 0.0031308 ? 12.92 * l : 1.055 * Math.Pow(l, 1 / 2.4) - 0.055));
            }
            var pixels = new byte[_linear.Length];
            if (_gray)
                for (long i = 0; i < pixels.Length; i++) pixels[i] = curve[_linear[i]];
            else
                for (long i = 0; i < pixels.Length; i += 3)   // RGB to BGR
                {
                    pixels[i] = curve[_linear[i + 2]];
                    pixels[i + 1] = curve[_linear[i + 1]];
                    pixels[i + 2] = curve[_linear[i]];
                }
            _linear = null;
            var image = BitmapSource.Create(_width, _height, Dpi, Dpi, _gray ? PixelFormats.Gray8 : PixelFormats.Bgr24, null,
                pixels, _width * (_gray ? 1 : 3));
            image.Freeze();
            if (_gray) dialog.PrintTicket.OutputColor = OutputColor.Grayscale;

            // Page coordinates in 1/96", from the corner of the sheet.
            double w = _width * 96.0 / Dpi, h = _height * 96.0 / Dpi;
            Rect place;
            if (fit)
            {
                var page = dialog.PrintQueue.GetPrintCapabilities(dialog.PrintTicket).PageImageableArea;
                double k = Math.Min(page.ExtentWidth / w, page.ExtentHeight / h);
                place = new Rect(page.OriginWidth + (page.ExtentWidth - w * k) / 2, page.OriginHeight + (page.ExtentHeight - h * k) / 2,
                    w * k, h * k);
            }
            else place = new Rect(area.X * 96.0 / 3200, area.Y * 96.0 / 3200, w, h);

            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen()) dc.DrawImage(image, place);
            dialog.PrintVisual(visual, "ScanGearTwo, fotocopia");
        }

        /// <summary>The print queue with this full name, or null (printer removed, or no name saved).</summary>
        public static PrintQueue FindQueue(string fullName)
        {
            if (string.IsNullOrEmpty(fullName)) return null;
            try
            {
                // The server is not disposed: the queue returned keeps using it.
                return new LocalPrintServer().GetPrintQueues(new[] { EnumeratedPrintQueueTypes.Local, EnumeratedPrintQueueTypes.Connections })
                    .FirstOrDefault(q => q.FullName == fullName);
            }
            catch (PrintSystemException) { return null; }
        }
    }
}
