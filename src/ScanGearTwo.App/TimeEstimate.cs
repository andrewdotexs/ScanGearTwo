using System;
using System.Collections.Generic;
using ScanGearTwo.Device;

namespace ScanGearTwo.App
{
    /// <summary>
    /// How long a preview or a scan should take, shown on its button. A first guess from how the scanner works, then
    /// corrected by what each real job took on this PC:
    /// - each line read costs its exposure (the carriage moves one line per exposure), or the time to send it over USB
    ///   (about 18 MB/s, 6 bytes a pixel) when that is longer: 3200 dpi at full width;
    /// - each read also has a fixed part: lamp, white and black, AFE, the way out and back home. Film has more of it (the
    ///   lid lamp, the light map, finding the holder);
    /// - a multi-exposure reads again with the long exposure;
    /// - the AI corrections cost about so much per million pixels (on the GPU of this PC; the correction learns the rest).
    /// The correction of each kind is the ratio real / guessed, averaged over the last jobs and kept in app.ini.
    /// </summary>
    internal sealed class TimeEstimate
    {
        public const string FlatbedPreview = "anteprima-piano", FilmPreview = "anteprima-pellicola",
            Flatbed = "piano", Film = "pellicola", Ai = "ai";

        private const double UsbBytesPerSecond = 18e6;
        private const double FlatbedFixedSeconds = 8, FilmFixedSeconds = 20;

        /// <summary>Seconds per million pixels of input: dust, noise and grain, enlargement (the network always at × 4).</summary>
        private const double DustPerMp = 0.8, NoisePerMp = 0.4, ScalePerMp = 2.6;

        private readonly Dictionary<string, double> _factors;

        public TimeEstimate(Dictionary<string, double> factors) => _factors = factors;

        private double Factor(string kind) => _factors.TryGetValue(kind, out double f) ? f : 1;

        /// <summary>The guess for one read, before the correction.</summary>
        public static double ReadSeconds(ScanSettings s, bool film, double longFactor = 0)
        {
            double lines = s.Height * (double)s.Dpi / 3200, pixels = s.Width * (double)s.Dpi / 3200;
            double exposure = (s.ExposureMs ?? FlatbedMode.For(s.Dpi).DefaultExposureMs) / 1000;
            double line = Math.Max(exposure, pixels * 6 / UsbBytesPerSecond);
            double seconds = (film ? FilmFixedSeconds : FlatbedFixedSeconds) + lines * line;
            if (longFactor > 1) seconds += lines * Math.Max(exposure * longFactor, line) + 2;   // the second read and the merge
            return seconds;
        }

        /// <summary>The guess for the AI corrections of an image of so many pixels, before the correction.</summary>
        public static double AiSeconds(long pixels, int scale, bool noise, bool dust, bool colour = false) =>
            pixels / 1e6 * ((dust ? DustPerMp : 0) + (noise ? NoisePerMp : 0) + (scale > 1 ? ScalePerMp : 0) + (colour ? ColourPerMp : 0)) +
            (colour ? ColourFixed : 0);

        /// <summary>The colour steps: a network on a small copy (DDColor about 2 s on the CPU), then a pass over the pixels.</summary>
        private const double ColourPerMp = 0.05, ColourFixed = 2;

        public double Seconds(string kind, double guess) => guess * Factor(kind);

        /// <summary>A job of this kind took <paramref name="real"/> seconds where the guess was <paramref name="guess"/>.</summary>
        public void Learn(string kind, double guess, double real)
        {
            if (guess <= 0 || real <= 0) return;
            double ratio = Math.Max(0.2, Math.Min(5, real / guess));
            _factors[kind] = _factors.TryGetValue(kind, out double f) ? 0.5 * f + 0.5 * ratio : ratio;
        }

        /// <summary>"m:ss", rounded to 5 s (to the second under half a minute).</summary>
        public static string Format(double seconds)
        {
            int s = (int)Math.Round(seconds);
            if (s >= 30) s = (s + 2) / 5 * 5;
            s = Math.Max(1, s);
            return $"{s / 60}:{s % 60:00}";
        }
    }
}
