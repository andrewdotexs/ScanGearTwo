using System;
using System.IO;

namespace ScanGearTwo.Device
{
    /// <summary>A flatbed read request. Coordinates are in 1/3200 inch.</summary>
    public sealed class ScanSettings
    {
        public const int MaxWidth = 0x6A50;    // 8.5"

        /// <summary>
        /// Widest read the driver asks for, from the start position: beyond the 8.5" of the glass, up to the padding past
        /// the end of the sensor (the source of the black). The scanner accepts it.
        /// </summary>
        public const int MaxReadWidth = 0x7300;   // 9.2"

        /// <summary>End of the sensor, absolute X in 1/3200" (start position X + X): the padding begins here.</summary>
        public const int SensorEndX = 28500;

        /// <summary>Padding read beyond <see cref="SensorEndX"/>: 600 = 12 pixels at 67 dpi, at least 8 are needed.</summary>
        public const int BlackMargin = 600;

        /// <summary>
        /// Most pixels per line the scanner sends correctly at 16 bit: 27 216 works at 3200 dpi, 28 672 does not (the
        /// three planes come out misaligned). At 3200 dpi the read therefore cannot reach the padding from the glass
        /// edge, and the black comes from a separate read (<see cref="Scanner.ReadPaddingBlack"/>).
        /// </summary>
        public const int MaxReadPixels = 27216;

        /// <summary>Padding columns read by <see cref="Scanner.ReadPaddingBlack"/>, absolute X: inside 28 540–29 550.</summary>
        public const int PaddingX = 28700, PaddingWidth = 640;
        public const int MaxHeight = 0x9240;   // 11.7"

        public int Dpi { get; set; } = 67;
        public int X { get; set; }
        public int Y { get; set; }
        public int Width { get; set; } = MaxWidth;
        public int Height { get; set; } = MaxHeight;

        /// <summary>
        /// Byte 7 of the 0x30 block. Canon's preview uses 0xF3: 0xC3 (flatbed below 200 dpi) | 0x20
        /// (SSBackTrace) | 0x10 (preview flag). With the preview flag the colour planes come out shifted
        /// horizontally (layout not understood yet), so the default leaves it out.
        /// </summary>
        public byte Mode { get; set; } = 0xE3;

        /// <summary>
        /// Timing-generator pulses per line minus one. Null: the exposure table value (the row tail at 16 bit).
        /// Each step lengthens the line by one exposure.
        /// </summary>
        public int? A { get; set; }

        /// <summary>Bits set in 0xFFE1 before 0x30 (Canon: 0x03 from its first calibration on, later 0x07).</summary>
        public byte Ffe1Bits { get; set; }

        /// <summary>16 bit per sample (ScanGearTwo's default) or 8 bit, as in Canon's preview.</summary>
        public bool Bits16 { get; set; } = true;

        /// <summary>Bytes per bulk read request (Canon: 64 KiB). A multiple of 512.</summary>
        public int ReadChunk { get; set; } = 0x10000;

        /// <summary>
        /// Bulk read requests kept pending at once. With 1 the scanner drops a 512-byte packet now and then. 16 × 64 KiB
        /// cover about 57 ms at 3200 dpi, on top of the scanner's own buffer, before the scanner has to stop.
        /// </summary>
        public int ReadDepth { get; set; } = 16;

        /// <summary>
        /// Ini FB_ExposureTime_67 / _800 (2.8 / 2.5 by default); the driver adds 0.01. Null: the default of the
        /// resolution (<see cref="FlatbedMode.DefaultExposureMs"/>).
        /// </summary>
        public double? ExposureMs { get; set; }

        /// <summary>AFE offsets R, G, B written before 0x30 (registers 0x20–0x22). Null: leave them as they are.</summary>
        public byte[] AfeOffset { get; set; }

        /// <summary>AFE gains R, G, B written before 0x30 (registers 0x28–0x2A). Null: leave them as they are.</summary>
        public byte[] AfeGain { get; set; }

        public ScanSettings Clone() => (ScanSettings)MemberwiseClone();

        /// <summary>Poll the status during the read and keep the changes of byte 0 and position (diagnostics).</summary>
        public bool TraceStatus { get; set; }

        /// <summary>
        /// Bring the carriage to start position + Y with 0x23 and read where it stands (no 0x80 in byte 7), as at 1600
        /// and 3200 dpi, also at the lower resolutions. A seeking read cannot start before a run-up from home: about
        /// 280 half steps at 800 dpi, 1784 at 67 dpi. Refused below 1600 dpi: at 67 dpi the motor stalled and the
        /// return home ground past home (2/11/2026).
        /// </summary>
        public bool MoveFirst { get; set; }
    }

    /// <summary>Raw data as it comes from bulk IN: per line, three planes R, G, B of 16-bit LE samples.</summary>
    public sealed class RawScan
    {
        /// <summary>The data in memory, or null when they are in <see cref="DataPath"/>.</summary>
        public byte[] Data { get; set; }

        /// <summary>File holding the data, for reads too large for memory (3200 dpi over the whole glass: ~6 GB).</summary>
        public string DataPath { get; set; }

        /// <summary>Bytes received: the lines rounded up to whole 512-byte packets.</summary>
        public long DataLength { get; set; }

        public int Lines { get; set; }
        public int Pixels { get; set; }

        /// <summary>Pixels to keep: the driver reads one more when the count is odd.</summary>
        public int OutputPixels { get; set; }

        /// <summary>Distance in lines between the colour lines of the CCD (B at n, G at n + d, R at n + 2d).</summary>
        public int ColorShift { get; set; }

        /// <summary>Lines between the two CCD rows of a plane (6 at 3200 dpi, otherwise 0).</summary>
        public int Stagger { get; set; }

        /// <summary>
        /// Parity of the absolute column of pixel 0 (start position X + X). The columns that are even on the flatbed
        /// come <see cref="Stagger"/> lines later.
        /// </summary>
        public int StaggerPhase { get; set; }

        public int BytesPerSample { get; set; } = 2;

        public int BytesPerLine => Pixels * 3 * BytesPerSample;

        /// <summary>Time from 0x30 at which each bulk read completed, for diagnosing the data rate.</summary>
        public double[] ReadTimesMs { get; set; }

        /// <summary>Garbage collections of generation 0, 1 and 2 during the bulk reads, for diagnosing pauses.</summary>
        public int[] GarbageCollections { get; set; }

        /// <summary>Status changes during the read, with <see cref="ScanSettings.TraceStatus"/>.</summary>
        public string[] StatusTrace { get; set; }

        /// <summary>
        /// Calls <paramref name="line"/> for every line in order with (line number, buffer, offset of the line in the
        /// buffer), from memory or reading the file a few MB at a time. The buffer is reused for the next lines.
        /// </summary>
        public void ForEachLine(Action<int, byte[], int> line)
        {
            int size = BytesPerLine;
            if (Data != null)
            {
                for (int y = 0; y < Lines; y++) line(y, Data, y * size);
                return;
            }
            int batch = Math.Max(1, (8 << 20) / size);
            var buf = new byte[batch * size];
            using (var f = new FileStream(DataPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan))
                for (int y = 0; y < Lines; y += batch)
                {
                    int n = Math.Min(batch, Lines - y), want = n * size, got = 0;
                    while (got < want)
                    {
                        int r = f.Read(buf, got, want - got);
                        if (r == 0) throw new EndOfStreamException($"{DataPath}: mancano righe dopo la {y + got / size}.");
                        got += r;
                    }
                    for (int i = 0; i < n; i++) line(y + i, buf, i * size);
                }
        }
    }

    /// <summary>The 36-byte parameter block of command 0x30 (docs/protocollo-scansione.md §3.1).</summary>
    public sealed class ScanBlock
    {
        public int Timer { get; set; }
        public int DpiX { get; set; }
        public int Channels { get; set; } = 3;
        public byte Bits { get; set; } = 0x44;          // 16 bit
        public byte Shading { get; set; }               // ScanGearTwo: always 0 (decision 4)
        public byte Mode { get; set; }
        public int PixelsField { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public int MotorBits { get; set; }
        public int Pixels { get; set; }
        public int Lines { get; set; }
        public int CcdMode { get; set; }
        public byte MotorCurrent { get; set; }

        public byte[] ToBytes()
        {
            var b = new byte[36];
            void U16(int o, int v) { b[o] = (byte)v; b[o + 1] = (byte)(v >> 8); }
            void U32(int o, int v) { U16(o, v); U16(o + 2, v >> 16); }
            U16(0, Timer);
            U16(2, DpiX);
            b[4] = (byte)Channels;
            b[5] = Bits;
            b[6] = Shading;
            b[7] = Mode;
            U16(8, PixelsField);
            U16(10, X);
            U32(12, Y);
            U16(16, Width);
            U32(20, Height);
            U16(24, MotorBits);
            U16(26, Pixels);
            U32(28, Lines);
            U16(32, CcdMode);
            b[34] = MotorCurrent;
            return b;
        }
    }
}
