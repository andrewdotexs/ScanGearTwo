using System;

namespace ScanGearTwo.Device
{
    /// <summary>
    /// Manual corrections of a picture in linear light, after the inversion of a negative or on a positive as read. Each
    /// value goes from −1 to +1, 0 leaving the picture as it is:
    /// - <see cref="Warmth"/> (cold … warm) and <see cref="Tint"/> (green … magenta): a gain per channel, as a white
    ///   balance, kept at the same luminance so that the picture does not get darker or lighter with it;
    /// - <see cref="Brightness"/>: a curve u^e that moves the middle tones and leaves black and white where they are; +1
    ///   lifts middle grey by about one stop;
    /// - <see cref="Contrast"/>: an S curve (or its inverse) on the tones as seen (sRGB-like, u^(1/2.2)), around the
    ///   middle, again with black and white fixed;
    /// - <see cref="Saturation"/>: the distance of each pixel from its grey (same luminance), −1 grey, +1 doubled.
    /// The first four are a table of 65 536 values per channel; saturation is worked out per pixel.
    /// </summary>
    public sealed class ToneAdjust
    {
        /// <summary>Stops of gain on red and blue (in opposite directions) at <see cref="Warmth"/> ±1, and on green at <see cref="Tint"/> ±1.</summary>
        public const double ColourStops = 0.5;

        /// <summary>Exponent of the brightness curve at ±1: 2^∓0.7, so middle grey (0.18) goes to 0.34 or 0.08.</summary>
        public const double BrightnessStops = 0.7;

        /// <summary>Exponent of each half of the contrast curve at ±1: 2^±1.</summary>
        public const double ContrastStops = 1;

        // Rec. 709 luminance of linear R, G, B.
        private static readonly double[] Luma = { 0.2126, 0.7152, 0.0722 };

        private readonly ushort[][] _lut = new ushort[3][];
        private readonly double _saturation;

        public ToneAdjust(double brightness, double contrast, double saturation, double warmth, double tint)
        {
            Brightness = Clamp(brightness);
            Contrast = Clamp(contrast);
            Saturation = Clamp(saturation);
            Warmth = Clamp(warmth);
            Tint = Clamp(tint);
            _saturation = 1 + Saturation;
            var gain = new[]
            {
                Math.Pow(2, ColourStops * Warmth),
                Math.Pow(2, -ColourStops * Tint),
                Math.Pow(2, -ColourStops * Warmth),
            };
            double luma = Luma[0] * gain[0] + Luma[1] * gain[1] + Luma[2] * gain[2];
            double e = Math.Pow(2, -BrightnessStops * Brightness), k = Math.Pow(2, ContrastStops * Contrast);
            for (int c = 0; c < 3; c++)
            {
                double g = gain[c] / luma;
                var lut = _lut[c] = new ushort[65536];
                for (int v = 0; v < 65536; v++)
                {
                    double u = Math.Pow(Math.Min(1, g * v / 65535.0), e);
                    if (Contrast != 0)
                    {
                        double p = Math.Pow(u, 1 / 2.2);
                        p = p < 0.5 ? 0.5 * Math.Pow(2 * p, k) : 1 - 0.5 * Math.Pow(2 * (1 - p), k);
                        u = Math.Pow(p, 2.2);
                    }
                    lut[v] = (ushort)Math.Round(65535 * u);
                }
            }
        }

        public static readonly ToneAdjust None = new ToneAdjust(0, 0, 0, 0, 0);

        public double Brightness { get; }
        public double Contrast { get; }
        public double Saturation { get; }
        public double Warmth { get; }
        public double Tint { get; }

        /// <summary>The corrections in the order of the window: brightness, contrast, saturation, warmth, tint.</summary>
        public double[] Values => new[] { Brightness, Contrast, Saturation, Warmth, Tint };

        /// <summary>The same corrections with value <paramref name="index"/> (as in <see cref="Values"/>) changed.</summary>
        public ToneAdjust With(int index, double value)
        {
            var v = Values;
            v[index] = value;
            return new ToneAdjust(v[0], v[1], v[2], v[3], v[4]);
        }

        public bool IsNone => Brightness == 0 && Contrast == 0 && Saturation == 0 && Warmth == 0 && Tint == 0;

        /// <summary>Corrects a row of linear RGB in place.</summary>
        public void Row(ushort[] rgb, int pixels)
        {
            if (IsNone) return;
            bool saturate = Saturation != 0;
            for (int i = 0; i < pixels * 3; i += 3)
            {
                int r = _lut[0][rgb[i]], g = _lut[1][rgb[i + 1]], b = _lut[2][rgb[i + 2]];
                if (saturate)
                {
                    double y = Luma[0] * r + Luma[1] * g + Luma[2] * b;
                    r = Clamp16(y + (r - y) * _saturation);
                    g = Clamp16(y + (g - y) * _saturation);
                    b = Clamp16(y + (b - y) * _saturation);
                }
                rgb[i] = (ushort)r;
                rgb[i + 1] = (ushort)g;
                rgb[i + 2] = (ushort)b;
            }
        }

        private static double Clamp(double v) => Math.Max(-1, Math.Min(1, v));

        private static int Clamp16(double v) => v <= 0 ? 0 : v >= 65535 ? 65535 : (int)(v + 0.5);

        public override string ToString() =>
            $"luminosità {Brightness:+0.00;-0.00;0}, contrasto {Contrast:+0.00;-0.00;0}, saturazione {Saturation:+0.00;-0.00;0}, " +
            $"caldo {Warmth:+0.00;-0.00;0}, magenta {Tint:+0.00;-0.00;0}";
    }
}
