using System;
using System.Linq;

namespace ScanGearTwo.Device
{
    /// <summary>
    /// Flatbed read parameters per resolution (docs/protocollo-scansione.md §2.2, §2.3, §3.3, §4). Up to 800 dpi
    /// the scanner goes to the start position by itself (bit 0x80 of byte 7) and the CCD works at 800 dpi. At 1600
    /// and 3200 dpi the driver moves the carriage with 0x23 and the CCD works at the scan resolution; at 3200 dpi
    /// its even and odd pixels come from two rows 6 lines apart.
    /// </summary>
    public sealed class FlatbedMode
    {
        public static readonly int[] Supported = { 67, 200, 400, 800, 1600, 3200 };

        public int Dpi { get; private set; }

        /// <summary>Row of the exposure table (0x441060): Canon's thresholds on the X dpi, with the model flag at 1.</summary>
        public int ExposureRow { get; private set; }

        /// <summary>
        /// Motor step that replaces the one in the exposure table, or null. Canon overwrites the table at start-up
        /// with MotorSpeedMode&lt;dpi&gt; (FUN_0040b5f0): the default 2 at 1600 and 3200 dpi gives step 2.
        /// </summary>
        public double? Step { get; private set; }

        /// <summary>Lines between the colour rows of the CCD: 48 at 3200 dpi, scaled (1 at 67 dpi).</summary>
        public int ColorShift { get; private set; }

        /// <summary>Lines between the odd and the even pixels of a plane: 6 at 3200 dpi, 0 below (binning).</summary>
        public int Stagger { get; private set; }

        /// <summary>Lines read beyond the area to compose the colours: 2·d, plus the stagger.</summary>
        public int ExtraLines => 2 * ColorShift + Stagger;

        /// <summary>Motor current during the read, bits 4–5 of 0xFFB1 and byte 34 of 0x30 (3 at 67 dpi, 2 above).</summary>
        public int MotorCurrent { get; private set; }

        /// <summary>Ini default of FB_ExposureTime_67 / _800 / _1600 / _3200, before the 0.01 the driver adds.</summary>
        public double DefaultExposureMs { get; private set; }

        /// <summary>The scanner seeks the start position by itself (bit 0x80 of byte 7): up to 800 dpi.</summary>
        public bool SeeksStart => Dpi <= 800;

        /// <summary>AFE register 3 = CDSREF &lt;&lt; 4 | RLCV: 0·16 + 4 up to 800 dpi, 1·16 + 8 at 1600, 1·16 + 12 at 3200.</summary>
        public byte AfeRegister3 => (byte)(Dpi <= 800 ? 0x04 : Dpi <= 1600 ? 0x18 : 0x1C);

        public static FlatbedMode For(int dpi)
        {
            if (!Supported.Contains(dpi))
                throw new NotSupportedException($"Risoluzione {dpi} dpi non supportata (solo {string.Join(", ", Supported)}).");
            return new FlatbedMode
            {
                Dpi = dpi,
                ExposureRow = dpi < 68 ? 9 : dpi <= 100 ? 10 : dpi <= 200 ? 11 : dpi <= 400 ? 12 : dpi <= 800 ? 13 : dpi <= 1600 ? 14 : 15,
                Step = dpi >= 1600 ? 2.0 : (double?)null,
                ColorShift = Math.Max(1, 48 * dpi / 3200),
                Stagger = dpi >= 3200 ? 6 : 0,
                MotorCurrent = dpi < 68 ? 3 : 2,
                DefaultExposureMs = dpi < 68 ? 2.8 : dpi <= 800 ? 2.5 : dpi <= 1600 ? 5.0 : 8.9,
            };
        }

        /// <summary>Byte 24 of 0x30: the motor step (8 = 0.5, 0 = 1, 4 = 2) and bit 1, return home at normal speed.</summary>
        public static int MotorBits(double step) => (step == 0.5 ? 0x08 : step == 2.0 ? 0x04 : 0) | 0x02;

        /// <summary>Pixels per line read: width · dpi / 3200, plus one when odd (dropped in the output).</summary>
        public static int Pixels(int width, int dpi, out int outputPixels)
        {
            int pixels = width * dpi / 3200;
            outputPixels = pixels;
            return pixels % 2 != 0 ? pixels + 1 : pixels;
        }
    }
}
