using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using ScanGearTwo.Usb;

namespace ScanGearTwo.Device
{
    /// <summary>
    /// CanoScan 4200F protocol: vendor commands, ASIC registers, AFE, DRAM, firmware and lamps.
    /// See docs/protocollo-scansione.md.
    /// </summary>
    public sealed class Scanner : IDisposable
    {
        // Vendor commands (wValue).
        public const byte CmdStatus = 0x40;
        public const byte CmdVersion = 0x80;
        public const byte CmdStartFirmware = 0xB0;
        public const byte CmdAfeWrite = 0xD0;
        public const byte CmdRegisterWrite = 0xE0;
        public const byte CmdRegisterRead = 0xE1;
        public const byte CmdDramAddress = 0xF0;
        public const byte CmdDramWrite = 0xF3;
        public const byte CmdDramRead = 0xF4;
        public const byte CmdVariableWrite = 0x2B;
        public const byte CmdVariableRead = 0x2C;
        public const byte CmdButton = 0x2D;

        // ASIC registers (wIndex of 0xE0 / 0xE1).
        public const ushort RegModel = 0xFE00;
        public const ushort RegFE1F = 0xFE1F;
        public const ushort RegBootWarmup = 0xFDF6;
        public const ushort RegLampOut = 0xFFB0;
        public const ushort RegLampLevel = 0xFFB1;
        public const ushort RegFFB4 = 0xFFB4;
        public const ushort RegFFBF = 0xFFBF;
        public const ushort RegFirmwareState = 0xFFE2;
        public const ushort RegFFE3 = 0xFFE3;
        public const ushort RegFFED = 0xFFED;
        public const ushort RegFFEF = 0xFFEF;

        /// <summary>DRAM transfers are split into chunks of at most this many bytes.</summary>
        private const int DramChunk = 0x10000;
        private const int StatusTries = 2000;
        private static readonly TimeSpan BulkTimeout = TimeSpan.FromSeconds(180);
        private static readonly TimeSpan MoveTimeout = TimeSpan.FromSeconds(120);

        private readonly IScannerTransport _transport;

        public Scanner(IScannerTransport transport)
        {
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        }

        public static Scanner OpenUsbscan() => new Scanner(UsbscanTransport.Open());

        public static Scanner OpenWinUsb() => new Scanner(WinUsbTransport.Open());

        /// <summary>WinUSB if it is the driver of the scanner, otherwise the Canon driver (usbscan).</summary>
        public static Scanner Open()
        {
            try { return OpenWinUsb(); }
            catch (InvalidOperationException winUsb)
            {
                try { return OpenUsbscan(); }
                catch (InvalidOperationException usbscan)
                {
                    throw new InvalidOperationException($"{winUsb.Message} {usbscan.Message}");
                }
            }
        }

        public DeviceIdentity Identity => _transport.Identity;

        /// <summary>Optional trace of every command, for comparing with USB captures.</summary>
        public Action<string> Log { get; set; }

        /// <summary>
        /// Stops reads halfway: a read checks it before it starts and at every block of data. A read stopped while
        /// the data flow ends as Canon ends one (StopScan, FUN_00423070: the reading thread stopped, then 0x70 and the
        /// return home), with the data already queued in bulk IN read away. The return home is up to the caller.
        /// </summary>
        public CancellationToken Cancellation { get; set; }

        /// <summary>Quiet time after which bulk IN counts as empty, once a read has been stopped halfway.</summary>
        private static readonly TimeSpan DrainQuiet = TimeSpan.FromMilliseconds(500);

        /// <summary>Longest time spent reading away the data of a read stopped halfway.</summary>
        private const double DrainSeconds = 10;

        // ---- Vendor commands -------------------------------------------------------------------------

        /// <summary>
        /// Sends a vendor command. Like the Canon driver, one 0x00 byte is appended (wLength = data + 1).
        /// With <paramref name="wait"/> the status is polled first until the scanner is ready.
        /// </summary>
        public void Send(byte request, ushort index, byte[] data, bool wait)
        {
            if (wait) WaitReady(request);
            var wire = new byte[data.Length + 1];
            Buffer.BlockCopy(data, 0, wire, 0, data.Length);
            Log?.Invoke($"W req=0x{request:x2} idx=0x{index:x4} data={Hex(wire)}");
            _transport.ControlWrite(request, index, wire);
        }

        public byte[] Query(byte request, ushort index, int length, bool wait = false)
        {
            if (wait) WaitReady(request);
            var data = _transport.ControlRead(request, index, length);
            Log?.Invoke($"R req=0x{request:x2} idx=0x{index:x4} data={Hex(data)}");
            return data;
        }

        public ScannerStatus ReadStatus() => new ScannerStatus(_transport.ControlRead(CmdStatus, 0, 8));

        /// <summary>
        /// The front button pressed since the last call (0x2D, one byte), or <see cref="ScannerButton.None"/>: the
        /// firmware keeps the last press until it is read, once per press however long the button is held.
        /// </summary>
        public ScannerButton ReadButton()
        {
            var d = Query(CmdButton, 0, 1);
            return d.Length == 1 && d[0] >= 1 && d[0] <= 4 ? (ScannerButton)d[0] : ScannerButton.None;
        }

        /// <summary>
        /// Polls status 0x40 until byte 0 is 0. Command 0x70 never waits; the move commands 0x23–0x26 wait
        /// for the previous movement to end, so they get a longer limit.
        /// </summary>
        public void WaitReady(byte request)
        {
            if (request == 0x70) return;
            bool move = request >= 0x23 && request <= 0x26;
            var clock = Stopwatch.StartNew();
            for (int i = 0; ; i++)
            {
                var s = ReadStatus();
                if (s.Ready) return;
                if (s.Failed) throw new ScannerException($"Lo scanner ha rifiutato il comando precedente (stato {s}).");
                if (move ? clock.Elapsed > MoveTimeout : i >= StatusTries)
                    throw new ScannerException($"Lo scanner resta occupato prima del comando 0x{request:X2} (stato {s}).");
                Thread.Sleep(10);
            }
        }

        // ---- Registers -------------------------------------------------------------------------------

        public byte ReadRegister(ushort register)
        {
            var d = Query(CmdRegisterRead, register, 1);
            if (d.Length != 1) throw new ScannerException($"Lettura del registro 0x{register:X4} fallita.");
            return d[0];
        }

        public void WriteRegister(ushort register, byte value) => Send(CmdRegisterWrite, register, new[] { value }, wait: false);

        /// <summary>Read-modify-write: value = (value &amp; and) | or. Returns the value written.</summary>
        public byte UpdateRegister(ushort register, byte and, byte or)
        {
            byte v = (byte)((ReadRegister(register) & and) | or);
            WriteRegister(register, v);
            return v;
        }

        /// <summary>Analog front end (Wolfson) register.</summary>
        public void WriteAfe(byte register, byte value) => Send(CmdAfeWrite, register, new byte[] { 0, value }, wait: true);

        // ---- DRAM ------------------------------------------------------------------------------------

        /// <summary>Writes to scanner DRAM. Addresses and lengths count 16-bit words.</summary>
        public void WriteDram(uint wordAddress, byte[] data)
        {
            if (data.Length % 2 != 0) throw new ArgumentException("La lunghezza deve essere pari.", nameof(data));
            for (int offset = 0; offset < data.Length; offset += DramChunk)
            {
                int count = Math.Min(DramChunk, data.Length - offset);
                bool last = offset + count == data.Length;
                Send(CmdDramAddress, 0, BitConverter.GetBytes(wordAddress), wait: true);
                // Canon announces 0x8000 words for every chunk but the last, which carries the remainder.
                uint words = last ? (uint)count / 2 : 0x8000;
                Send(CmdDramWrite, 0, Le24(words), wait: true);
                _transport.BulkWrite(data, offset, count, BulkTimeout);
                wordAddress += 0x8000;
            }
        }

        public byte[] ReadDram(uint wordAddress, int byteCount)
        {
            if (byteCount % 2 != 0) throw new ArgumentException("La lunghezza deve essere pari.", nameof(byteCount));
            Send(CmdDramAddress, 0, BitConverter.GetBytes(wordAddress), wait: true);
            Send(CmdDramRead, 0, Le24((uint)byteCount / 2), wait: true);
            var buf = new byte[byteCount];
            ReadBulk(buf);
            return buf;
        }

        /// <summary>Fills <paramref name="buffer"/> from bulk IN, in blocks of at most 64 KiB like the Canon driver.</summary>
        public void ReadBulk(byte[] buffer)
        {
            for (int got = 0; got < buffer.Length;)
            {
                int n = _transport.BulkRead(buffer, got, Math.Min(DramChunk, buffer.Length - got), BulkTimeout);
                if (n <= 0) throw new ScannerException($"Bulk IN interrotto dopo {got} byte su {buffer.Length}.");
                got += n;
            }
        }

        // ---- Firmware --------------------------------------------------------------------------------

        /// <summary>Bit 7 of 0xFFE2 is set once the firmware runs; it is clear after power-on.</summary>
        public bool IsFirmwareRunning() => (ReadRegister(RegFirmwareState) & 0x80) != 0;

        /// <summary>Four ASCII characters (bytes 4–7 of command 0x80). Valid only while the firmware runs.</summary>
        public string ReadFirmwareVersion()
        {
            var d = Query(CmdVersion, 0, 8);
            if (d.Length != 8) throw new ScannerException("Lettura della versione del firmware fallita.");
            return Encoding.ASCII.GetString(d, 4, 4);
        }

        /// <summary>Uploads the firmware to DRAM address 0, checks it by reading it back and starts it.</summary>
        public void LoadFirmware(Firmware firmware)
        {
            var image = firmware.Padded();
            WriteDram(0, image);
            var back = ReadDram(0, image.Length);
            for (int i = 0; i < image.Length; i++)
                if (back[i] != image[i])
                {
                    int from = Math.Max(0, i - 2);
                    int n = Math.Min(16, image.Length - from);
                    throw new ScannerException($"Verifica del firmware fallita al byte {i}: da 0x{from:X} attesi " +
                        $"{Hex(Slice(image, from, n))}, letti {Hex(Slice(back, from, n))}.");
                }

            byte warmup = ReadRegister(RegBootWarmup);
            Send(CmdStartFirmware, 0, new byte[] { 0, 0 }, wait: true);
            WaitFirmwareStarted();

            // Canon shortens a firmware timer (variable 1) by the time the boot ROM already spent warming up.
            var v = Query(CmdVariableRead, 1, 2);
            if (v.Length < 1) throw new ScannerException("Lettura della variabile 1 fallita.");
            int spent = (int)(warmup / 0.96);
            byte timer = (byte)Math.Max(v[0] - spent, 0);
            Send(CmdVariableWrite, 1, new[] { timer }, wait: false);
        }

        /// <summary>
        /// Not in the Canon traffic, which simply waits ~45 ms before the next command: polls status until
        /// byte 7 reports the firmware running.
        /// </summary>
        private void WaitFirmwareStarted()
        {
            var clock = Stopwatch.StartNew();
            while (!ReadStatus().FirmwareRunning)
            {
                if (clock.Elapsed > TimeSpan.FromSeconds(2)) throw new ScannerException("Il firmware non si è avviato.");
                Thread.Sleep(5);
            }
        }

        // ---- Initialization --------------------------------------------------------------------------

        /// <summary>
        /// Same sequence as the Canon driver when it opens the scanner: USB/ASIC setup, firmware (loaded only
        /// if not already running with the same version), AFE defaults and model flag. Lamps are separate.
        /// </summary>
        /// <param name="forceReload">Reload even if the same version runs, the way Canon does on a version mismatch.</param>
        public InitResult Initialize(Firmware firmware, bool forceReload = false)
        {
            var result = new InitResult();

            byte fe1f = ReadRegister(RegFE1F);
            if ((fe1f & 3) == 1)
            {
                WriteRegister(RegFE1F, (byte)(fe1f & 3));
                WriteRegister(RegFE1F, 3);
                WriteRegister(RegFE1F, 7);
                WriteRegister(RegFE1F, 6);
            }
            UpdateRegister(RegFFEF, 0xFF, 0x20);
            UpdateRegister(RegFFB4, 0xFF, 0x20);
            UpdateRegister(RegFFED, 0x03, 0);
            UpdateRegister(RegFFE3, 0xFD, 0x01);

            if (!IsFirmwareRunning())
            {
                LoadFirmware(firmware);
                result.FirmwareLoaded = true;
            }
            else
            {
                result.PreviousVersion = ReadFirmwareVersion();
                if (forceReload || result.PreviousVersion != firmware.Version)
                {
                    Send(CmdStartFirmware, 0, new byte[] { 0, 0 }, wait: true);
                    LoadFirmware(firmware);
                    result.FirmwareLoaded = true;
                }
            }
            result.FirmwareVersion = ReadFirmwareVersion();

            // AFE defaults: offset 0x60 and gain 0x4B on the three channels.
            for (byte c = 0; c < 3; c++) WriteAfe((byte)(0x20 + c), 0x60);
            for (byte c = 0; c < 3; c++) WriteAfe((byte)(0x28 + c), 0x4B);

            result.ModelFlag = (byte)(~(ReadRegister(RegModel) >> 6) & 1);
            return result;
        }

        // ---- Lamps -----------------------------------------------------------------------------------

        /// <summary>Film (lid) lamp off: 0xFFB0 bit 7 on, 0xFFB1 bit 7 off.</summary>
        public void FilmLampOff()
        {
            UpdateRegister(RegLampOut, 0xFF, 0x80);
            UpdateRegister(RegLampLevel, 0x7F, 0);
        }

        /// <summary>
        /// Film (lid) lamp on: 0xFFB0 bit 7 (output) and 0xFFB1 bit 7. Canon first switches the flatbed lamp off
        /// (FUN_0040e8c0, then FUN_0040ed80): call <see cref="FlatbedLampOff"/> before.
        /// </summary>
        public void FilmLampOn()
        {
            UpdateRegister(RegLampOut, 0xFF, 0x80);
            UpdateRegister(RegLampLevel, 0xFF, 0x80);
        }

        /// <summary>
        /// Flatbed lamp off, as Canon before the film lamp (FUN_0040e8c0): 0xFFB1 bits 3 and 2 off (observed
        /// 0x3D → 0x39 → 0x31), bit 1 off, 0xFFBF bit 2 off. ScanGearTwo switches it off only for film: with it on,
        /// the light reflected by the film adds up to 11 % of the bare-glass white in red (2/11/2026). Never for the
        /// black of the flatbed, which comes from the padding columns.
        /// </summary>
        public void FlatbedLampOff()
        {
            UpdateRegister(RegLampLevel, 0xFB, 0);
            UpdateRegister(RegLampLevel, 0xF7, 0);
            UpdateRegister(RegLampLevel, 0xFD, 0);
            UpdateRegister(RegFFBF, 0xFB, 0);
        }

        /// <summary>
        /// 0xFFB1 bit 6, an input: the film lamp is lit. It follows bit 7 about 1 s later; it stays 0 when the film
        /// unit in the lid is not connected (docs/protocollo-scansione.md §6.2).
        /// </summary>
        public bool FilmLampLit => (ReadRegister(RegLampLevel) & 0x40) != 0;

        /// <summary>Whether the film lamp output is on (0xFFB1 bit 7).</summary>
        public bool FilmLampSwitchedOn => (ReadRegister(RegLampLevel) & 0x80) != 0;

        /// <summary>
        /// Flatbed lamp on, Canon "state 10" (used with warm-up at 800 and 1600 dpi, the defaults).
        /// ScanGearTwo never switches it off for the dark reading, only for film (<see cref="FlatbedLampOff"/>).
        /// </summary>
        public void FlatbedLampOn()
        {
            UpdateRegister(RegLampOut, 0xFF, 0x02);
            UpdateRegister(RegLampLevel, 0xFD, 0);
            UpdateRegister(RegFFBF, 0xFB, 0);
            UpdateRegister(RegLampOut, 0xFF, 0x04);
            UpdateRegister(RegLampLevel, 0xFF, 0x04);
            UpdateRegister(RegLampOut, 0xFF, 0x08);
            UpdateRegister(RegLampLevel, 0xFF, 0x08);
        }

        // ---- Flatbed read ----------------------------------------------------------------------------

        public const ushort RegCompression = 0xFFEB;
        public const ushort RegFilter = 0xFFE1;

        /// <summary>
        /// Reads an area of the flatbed, RGB 16 bit, without hardware shading. Follows Canon's preview sequence
        /// (capture 04, t = 157.8 s): compression off, motor current, motor table, filter off, AFE, 0x30, bulk
        /// IN, 0x70. The carriage returns home by itself (bit 2 of the motor bits). At 1600 and 3200 dpi the
        /// carriage is first brought to start position + Y with 0x23, as in capture 12 (t = 787.8 s).
        /// </summary>
        /// <param name="rawPath">
        /// File that receives the data as it arrives, for reads too large for memory (<see cref="RawScan.DataPath"/>).
        /// Null: the data stay in <see cref="RawScan.Data"/>.
        /// </param>
        public RawScan ReadFlatbed(CanonTables canon, ScanSettings s, Action<long, long> progress = null, string rawPath = null)
        {
            if (s.Height < 0x30 || s.Y + s.Height > ScanSettings.MaxHeight)
                throw new ArgumentOutOfRangeException(nameof(s), "Area fuori dal piano.");
            int lines = s.Height * s.Dpi / 3200 + FlatbedMode.For(s.Dpi).ExtraLines;
            return Read(canon, s, s.Mode, s.Height, lines, progress, rawPath);
        }

        /// <summary>Y of the white reference strip, in half steps from home: it runs from before 100 to about 650.</summary>
        public const int WhiteStripY = 100;

        /// <summary>
        /// Height of the strip read: 10 lines at 67 dpi. With the 2·d extra lines the read ends before about 600 at
        /// every resolution, still on the strip.
        /// </summary>
        public const int WhiteStripHeight = 400;

        /// <summary>
        /// Reads the white reference strip with the settings of the scan (X, width, exposure, AFE), as a normal read
        /// started from a temporary start position at <see cref="WhiteStripY"/>. The start position (0x29) is restored
        /// and the carriage brought home. A read with the carriage standing still (motor bits 0) is not usable: the
        /// carriage still moves by a variable amount and the red row of the CCD ends up beyond the strip.
        /// <para>
        /// At 67 dpi a seeking read cannot start before Y ≈ 1784 (the run-up of the fast motor), past the end of the
        /// strip (1312). There the strip is read at 800 dpi with the exposure of 67 dpi, as Canon does for its preview,
        /// and every 67 dpi pixel is the mean of its ~12 pixels at 800 dpi (<see cref="BinTo67"/>).
        /// </para>
        /// </summary>
        public RawScan ReadWhiteStrip(CanonTables canon, ScanSettings s)
        {
            var strip = s.Clone();
            strip.Y = 0;
            strip.Height = WhiteStripHeight;
            var (y0, x0) = ReadStartPosition();
            bool binned = s.Dpi < 100;
            if (binned)
            {
                strip.Dpi = 800;
                strip.ExposureMs = s.ExposureMs ?? FlatbedMode.For(s.Dpi).DefaultExposureMs;
            }
            WriteStartPosition(WhiteStripY, x0);
            try
            {
                var raw = ReadFlatbed(canon, strip);
                return binned ? BinTo67(raw, FlatbedMode.Pixels(ReadWidth(s, x0), s.Dpi, out _)) : raw;
            }
            finally
            {
                ReturnHome(canon);
                WriteStartPosition(y0, x0);
            }
        }

        /// <summary>
        /// Start position written at every session, in 1/3200" from home: the corner of the glass. The scanner holds
        /// Y 349, X 2661 after power-on, which starts the reads on the white strip and 0.7" right of the glass edge.
        /// These are the values Canon found on this unit (FB_Stagger_StartPos in the .cal, capture 12/15: 0x013E0692).
        /// Y is checked against the end of the white strip by <see cref="MeasureStripEnd"/>: the glass begins
        /// <see cref="GlassAfterStripEnd"/> half steps after it.
        /// </summary>
        public const int DefaultStartY = 1682, DefaultStartX = 318;

        /// <summary>Distance from the end of the white strip to the start of the glass (1682 − 1312 on this unit).</summary>
        public const int GlassAfterStripEnd = 370;

        /// <summary>Writes <see cref="DefaultStartY"/>, <see cref="DefaultStartX"/>.</summary>
        public void WriteDefaultStartPosition() => WriteStartPosition(DefaultStartY, DefaultStartX);

        /// <summary>
        /// Measures where the white strip ends, in half steps from home: an 800 dpi read from 700 to 1900 across the
        /// middle of the glass; per column the first line darker than halfway between the strip and the black band
        /// after it, and the median over the columns. About 1312 on this unit. Restores the start position and brings
        /// the carriage home.
        /// </summary>
        public int MeasureStripEnd(CanonTables canon)
        {
            const int Y0 = 700, Height = 1200;
            var s = new ScanSettings { Dpi = 800, Y = Y0, Height = Height, X = 4000, Width = 16000 };
            var saved = ReadStartPosition();
            WriteStartPosition(0, saved.X);
            RawScan raw;
            try { raw = ReadFlatbed(canon, s); }
            finally
            {
                ReturnHome(canon);
                WriteStartPosition(saved.Y, saved.X);
            }
            int d = raw.ColorShift, cols = raw.OutputPixels, rows = raw.Lines - 2 * d;
            int G(int row, int x) { int i = ((row + d) * 3 + 1) * raw.Pixels * 2 + x * 2; return raw.Data[i] | raw.Data[i + 1] << 8; }
            var edges = new System.Collections.Generic.List<int>();
            for (int x = 0; x < cols; x += 4)
            {
                var top = Enumerable.Range(2, 40).Select(r => G(r, x)).OrderBy(v => v).ToArray();
                int white = top[top.Length / 2], black = Enumerable.Range(0, rows).Min(r => G(r, x));
                if (white < 2 * black) continue;                   // no strip in this column
                int half = (white + black) / 2;
                for (int r = 2; r < rows; r++)
                    if (G(r, x) < half) { edges.Add(r); break; }
            }
            if (edges.Count < 100) throw new ScannerException("Fine della striscia bianca non trovata.");
            edges.Sort();
            return Y0 + edges[edges.Count / 2] * 3200 / s.Dpi;
        }

        /// <summary>
        /// Columns of a 800 dpi read averaged into 67 dpi pixels: pixel x is the mean of the 800 dpi pixels from
        /// x · 11.94 − 10.5 (measured against a 67 dpi read of the same area: levels within 1 %).
        /// </summary>
        private static RawScan BinTo67(RawScan raw, int pixels)
        {
            const double Ratio = 3200.0 / 67 / 4, Offset = -10.5;
            var data = new byte[(long)raw.Lines * 3 * pixels * 2];
            for (int x = 0; x < pixels; x++)
            {
                int lo = Math.Max(0, (int)Math.Round(x * Ratio + Offset));
                int hi = Math.Min(raw.Pixels, (int)Math.Round((x + 1) * Ratio + Offset));
                if (hi <= lo) { lo = Math.Min(lo, raw.Pixels - 1); hi = lo + 1; }
                for (int p = 0; p < raw.Lines * 3; p++)
                {
                    int src = p * raw.Pixels * 2, sum = 0;
                    for (int k = lo; k < hi; k++) sum += raw.Data[src + 2 * k] | raw.Data[src + 2 * k + 1] << 8;
                    int v = sum / (hi - lo), dst = (p * pixels + x) * 2;
                    data[dst] = (byte)v;
                    data[dst + 1] = (byte)(v >> 8);
                }
            }
            return new RawScan
            {
                Data = data, Lines = raw.Lines, Pixels = pixels, OutputPixels = pixels, BytesPerSample = 2,
                ColorShift = raw.ColorShift, ReadTimesMs = raw.ReadTimesMs,
            };
        }

        /// <summary>Start position (0x2A): where Y = 0 and X = 0 of a flatbed read are, in 1/3200".</summary>
        public (int Y, int X) ReadStartPosition()
        {
            var b = Query(0x2A, 0, 4);
            return (b[0] | b[1] << 8, b[2] | b[3] << 8);
        }

        /// <summary>Writes the start position (0x29). Canon writes it after finding the leading edge.</summary>
        public void WriteStartPosition(int y, int x) =>
            Send(0x29, 0, new[] { (byte)y, (byte)(y >> 8), (byte)x, (byte)(x >> 8) }, wait: true);

        /// <summary>Data that may wait in memory for the disk during a read to file: 14 s at 3200 dpi.</summary>
        private const long RawQueueBytes = 256L << 20;

        private RawScan Read(CanonTables canon, ScanSettings s, byte mode, int height, int lines, Action<long, long> progress,
            string rawPath = null)
        {
            var fm = FlatbedMode.For(s.Dpi);
            if (s.Width < 0x30 || s.X + s.Width > ScanSettings.MaxReadWidth)
                throw new ArgumentOutOfRangeException(nameof(s), "Area fuori dal piano.");

            // The read goes on to the right, beyond the requested area, up to the padding past the end of the sensor:
            // the black of the shading comes from there. The image is then cut to the area (OutputPixels).
            var start = ReadStartPosition();
            int readWidth = ReadWidth(s, start.X);
            // Reading where the carriage stands works only at 1600 and 3200 dpi. At 67 dpi it stalled the motor (it
            // cannot start at that speed from standstill): the position counter ran on and the return home ground
            // past home. Never again below 1600 dpi.
            if (s.MoveFirst && fm.SeeksStart)
                throw new NotSupportedException("Lettura senza ricerca della partenza vietata sotto i 1600 dpi: blocca il motore.");
            bool seek = fm.SeeksStart;
            Cancellation.ThrowIfCancellationRequested();

            // Exposure table, record 0. At 16 bit the row tail replaces a.
            var rec = canon.Exposure(fm.ExposureRow, 0);
            int a = s.A ?? rec.A16;
            double exposureMs = s.ExposureMs ?? fm.DefaultExposureMs;
            int pixels = FlatbedMode.Pixels(readWidth, s.Dpi, out _);
            int outputPixels = s.Width * s.Dpi / 3200;

            double step = fm.Step ?? rec.Step;
            var motor = MotorTable.Build(canon, s.Dpi, step, exposureMs + 0.01, a, rec.Int, rec.D8);
            if (!motor.ScanSpeedReachable)
                throw new ArgumentOutOfRangeException(nameof(s),
                    $"Esposizione {exposureMs} ms troppo breve: il motore non regge la velocità di lettura a {s.Dpi} dpi.");
            var block = new ScanBlock
            {
                Timer = motor.Timer,
                DpiX = s.Dpi,
                Bits = (byte)(s.Bits16 ? 0x44 : 0x40),
                Mode = seek ? mode : (byte)(mode & 0x7F),   // 0x63: read where the carriage is
                PixelsField = s.Bits16 ? pixels : pixels / 2,   // 16-bit words per channel
                X = s.X,
                Y = seek ? s.Y : 0,
                Width = readWidth,
                Height = height,
                MotorBits = FlatbedMode.MotorBits(step),
                Pixels = pixels,
                Lines = lines,
                CcdMode = rec.CcdMode,
                MotorCurrent = (byte)(fm.MotorCurrent << 4),
            };

            UpdateRegister(RegCompression, 0x7F, 0);
            UpdateRegister(RegLampOut, 0xFF, 0x30);
            int staggerPhase = (start.X + s.X) & 1;
            if (!seek)
            {
                // Like Canon: motor current 3 for the move, absolute 0x23 to start position + Y.
                UpdateRegister(RegLampLevel, 0xCF, 0x30);
                MoveTo(canon, start.Y + s.Y, MoveAcceleration);
            }
            UpdateRegister(RegLampLevel, 0xCF, (byte)(fm.MotorCurrent << 4));
            Send(CmdVariableWrite, 8, motor.SectionBytes(), wait: true);
            WriteDram(MotorTable.DramAddress, motor.Table);
            UpdateRegister(RegFilter, (byte)(0xF7 & ~0x07), s.Ffe1Bits);
            if (s.AfeOffset != null) for (int c = 0; c < 3; c++) WriteAfe((byte)(0x20 + c), s.AfeOffset[c]);
            if (s.AfeGain != null) for (int c = 0; c < 3; c++) WriteAfe((byte)(0x28 + c), s.AfeGain[c]);
            WriteAfe(8, 0);
            WriteAfe(3, fm.AfeRegister3);
            WaitReady(0x30);

            // Optional status trace (byte 0 and position) from 0x30 until the carriage stops after 0x70.
            var trace = new System.Collections.Generic.List<string>();
            bool stopTrace = false;
            var traceClock = Stopwatch.StartNew();
            Thread tracer = null;
            if (s.TraceStatus)
            {
                tracer = new Thread(() =>
                {
                    string last = null;
                    while (!Volatile.Read(ref stopTrace))
                    {
                        var st = ReadStatus();
                        string e = $"{st.Raw[0]:X2} {st.Raw[4] << 8 | st.Raw[5]}";
                        if (e != last) trace.Add($"{traceClock.Elapsed.TotalMilliseconds,8:0.0} ms  stato {e}");
                        last = e;
                        Thread.Sleep(5);
                    }
                }) { IsBackground = true };
                tracer.Start();
            }
            Send(0x30, 0, block.ToBytes(), wait: false);

            var raw = new RawScan
            {
                Lines = lines, Pixels = pixels, OutputPixels = outputPixels, ColorShift = fm.ColorShift, Stagger = fm.Stagger,
                StaggerPhase = staggerPhase,
                BytesPerSample = s.Bits16 ? 2 : 1,
            };
            // The scanner sends whole 512-byte packets.
            long total = ((long)lines * raw.BytesPerLine + 511) / 512 * 512;
            var clock = Stopwatch.StartNew();
            var times = new System.Collections.Generic.List<double>((int)(total / s.ReadChunk + 1));
            long got = 0;
            Action<byte[], int> store;
            QueuedFileWriter file = null;
            if (rawPath == null)
            {
                raw.Data = new byte[total];
                store = (b, n) => Buffer.BlockCopy(b, 0, raw.Data, (int)got, n);
            }
            else
            {
                // Large reads go to disk (3200 dpi over the whole glass is about 6 GB), through a queue that can
                // hold a few seconds of data while the disk is busy.
                file = new QueuedFileWriter(rawPath, RawQueueBytes);
                raw.DataPath = rawPath;
                store = file.Write;
            }
            // The reading thread must never stop for long: at 3200 dpi the buffer of the scanner lasts under 0.1 s,
            // then the scanner stops and backs up (about 6 s, and a faint seam in the image). So no blocking full
            // collections during the read, and a higher priority than the rest of the process.
            var gc = new[] { GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2) };
            var latency = System.Runtime.GCSettings.LatencyMode;
            var priority = Thread.CurrentThread.Priority;
            System.Runtime.GCSettings.LatencyMode = System.Runtime.GCLatencyMode.SustainedLowLatency;
            Thread.CurrentThread.Priority = ThreadPriority.Highest;
            try
            {
                using (file)
                {
                    try
                    {
                        _transport.BulkReadStream(total, s.ReadChunk, s.ReadDepth, BulkTimeout, (b, n) =>
                        {
                            // Throwing here cancels the requests still pending (BulkReadStream waits for them).
                            Cancellation.ThrowIfCancellationRequested();
                            store(b, n);
                            got += n;
                            times.Add(clock.Elapsed.TotalMilliseconds);
                            progress?.Invoke(got, total);
                        });
                    }
                    catch (OperationCanceledException)
                    {
                        Volatile.Write(ref stopTrace, true);
                        Send(0x70, 0, new byte[0], wait: false);
                        DrainBulkIn();
                        Log?.Invoke($"Lettura interrotta dopo {got} byte su {total}");
                        throw;
                    }
                    file?.Finish();
                }
            }
            finally
            {
                Thread.CurrentThread.Priority = priority;
                System.Runtime.GCSettings.LatencyMode = latency;
            }
            raw.GarbageCollections = Enumerable.Range(0, 3).Select(g => GC.CollectionCount(g) - gc[g]).ToArray();
            raw.DataLength = total;
            raw.ReadTimesMs = times.ToArray();

            Send(0x70, 0, new byte[0], wait: false);
            if (tracer != null)
            {
                for (var t = Stopwatch.StartNew(); t.ElapsedMilliseconds < 5000 && !ReadStatus().Ready;) Thread.Sleep(10);
                Thread.Sleep(50);
                Volatile.Write(ref stopTrace, true);
                tracer.Join();
                raw.StatusTrace = trace.ToArray();
            }
            return raw;
        }

        /// <summary>
        /// Ends a read left halfway by another process (killed while reading): 0x70 and the data still queued in bulk
        /// IN read away, as after a read stopped by <see cref="Cancellation"/>. The return home is up to the caller.
        /// </summary>
        public void StopRead()
        {
            Send(0x70, 0, new byte[0], wait: false);
            DrainBulkIn();
        }

        /// <summary>
        /// After a read stopped halfway: what the scanner had already sent stays in bulk IN and would come first in
        /// the next read. Reads it away until <see cref="DrainQuiet"/> passes without data.
        /// </summary>
        private void DrainBulkIn()
        {
            var buffer = new byte[0x10000];
            long drained = 0;
            for (var clock = Stopwatch.StartNew(); clock.Elapsed.TotalSeconds < DrainSeconds;)
            {
                int n;
                try { n = _transport.BulkRead(buffer, 0, buffer.Length, DrainQuiet); }
                catch (TimeoutException) { break; }
                if (n == 0) break;
                drained += n;
            }
            Log?.Invoke($"Scartati {drained} byte rimasti in bulk IN");
        }

        /// <summary>
        /// Brings the carriage back to position 0 like Canon after a read: return motor table, then 0x24 with
        /// flag 0 (relative) and the current position as the distance. The table is the read table for 1600 dpi,
        /// step 1, 3.0 ms, int 16, d8 24 (identical byte for byte to the one in capture 04).
        /// </summary>
        public void ReturnHome(CanonTables canon)
        {
            WaitReady(0x24);
            int position = ReadPosition();
            if (position == 0) return;
            var motor = MotorTable.Build(canon, 1600, 1.0, 3.0, 0, 16, 24);
            Send(CmdVariableWrite, 8, motor.SectionBytes(), wait: true);
            WriteDram(MotorTable.DramAddress, motor.Table);
            Send(0x24, 0, new byte[] { 0, (byte)(position >> 24), (byte)(position >> 16), (byte)(position >> 8), (byte)position, 1 }, wait: true);
            WaitCarriageHome();
        }

        /// <summary>
        /// Moves the carriage forward by <paramref name="halfSteps"/> (1/3200"), as Canon does before its shading
        /// reads (capture 04, t = 148.0 s): move table (1600 dpi, step 1, 3.0 ms, int 16, d8 24, move variant),
        /// then 0x23 with flag 0 (relative), the distance u32 BE, speed ×1 and no acceleration steps.
        /// </summary>
        public void MoveForward(CanonTables canon, int halfSteps)
        {
            if (halfSteps <= 0 || halfSteps > ScanSettings.MaxHeight)
                throw new ArgumentOutOfRangeException(nameof(halfSteps), "Spostamento fuori dal piano.");
            var motor = MotorTable.Build(canon, 1600, 1.0, 3.0, 0, 16, 24, move: true);
            Send(CmdVariableWrite, 8, motor.SectionBytes(), wait: true);
            WriteDram(MotorTable.DramAddress, motor.Table);
            Send(0x23, 0, new byte[] { 0, (byte)(halfSteps >> 24), (byte)(halfSteps >> 16), (byte)(halfSteps >> 8), (byte)halfSteps, 1, 0, 0 },
                wait: true);
            WaitReady(0x23);
        }

        /// <summary>
        /// Width of the read for <paramref name="s"/>: the requested area, widened on the right up to the padding past
        /// the end of the sensor, within <see cref="ScanSettings.MaxReadWidth"/> and <see cref="ScanSettings.MaxReadPixels"/>.
        /// </summary>
        private static int ReadWidth(ScanSettings s, int startX)
        {
            int end = Math.Min(ScanSettings.MaxReadWidth, ScanSettings.SensorEndX + ScanSettings.BlackMargin - startX);
            end = Math.Min(end, s.X + ScanSettings.MaxReadPixels * 3200 / s.Dpi);
            return Math.Max(s.Width, end - s.X);
        }

        /// <summary>Whether a read with these settings reaches at least 8 padding columns, the source of the black.</summary>
        public bool ReadsPadding(ScanSettings s)
        {
            int startX = ReadStartPosition().X;
            return startX + s.X + ReadWidth(s, startX) - ScanSettings.SensorEndX >= 8 * 3200 / s.Dpi;
        }

        /// <summary>
        /// Black for reads that do not reach the padding (3200 dpi from the glass edge): a short read of padding
        /// columns only, with the settings of <paramref name="s"/>, then home. Per channel and parity, the median over
        /// lines of the per-line median, as <see cref="ShadingReference.MeasureBlack"/>.
        /// </summary>
        public double[][] ReadPaddingBlack(CanonTables canon, ScanSettings s)
        {
            var b = s.Clone();
            b.X = ScanSettings.PaddingX - ReadStartPosition().X;
            if (((b.X - s.X) & 1) != 0) b.X++;   // same column parity as the scan: at 3200 dpi the two CCD rows differ
            b.Width = ScanSettings.PaddingWidth;
            b.Y = 0;
            b.Height = 0x30 * 3200 / Math.Min(s.Dpi, 1600);   // a few dozen lines
            if (b.X < 0 || b.X + b.Width > ScanSettings.MaxReadWidth)
                throw new ScannerException("Colonne di riempimento fuori dalla lettura.");
            RawScan raw;
            try { raw = ReadFlatbed(canon, b); }
            finally { ReturnHome(canon); }
            return ShadingReference.BlackOf(raw, Enumerable.Range(0, raw.OutputPixels).ToArray());
        }

        /// <summary>Acceleration steps of the 0x23 before a high-resolution read (Canon: 300, CropAccStep 900 when cropping).</summary>
        public const int MoveAcceleration = 300;

        /// <summary>
        /// Moves the carriage to the absolute position <paramref name="position"/> (1/3200" from home), as Canon does
        /// before a 3200 dpi read (capture 12, t = 788.0 s): the same move table as <see cref="MoveForward"/>, then
        /// 0x23 with flag 1 (absolute), the position u32 BE, speed ×1 and the acceleration steps u16 BE.
        /// </summary>
        public void MoveTo(CanonTables canon, int position, int acceleration)
        {
            if (position <= 0 || position > ScanSettings.MaxHeight + 0x800)
                throw new ArgumentOutOfRangeException(nameof(position), "Posizione fuori dal piano.");
            var motor = MotorTable.Build(canon, 1600, 1.0, 3.0, 0, 16, 24, move: true);
            Send(CmdVariableWrite, 8, motor.SectionBytes(), wait: true);
            WriteDram(MotorTable.DramAddress, motor.Table);
            Send(0x23, 0, new byte[] { 1, (byte)(position >> 24), (byte)(position >> 16), (byte)(position >> 8), (byte)position, 1,
                (byte)(acceleration >> 8), (byte)acceleration }, wait: true);
            WaitReady(0x23);
        }

        /// <summary>Status bytes 4–5: carriage position in half steps (1/3200").</summary>
        public int ReadPosition()
        {
            var s = ReadStatus();
            return s.Raw[4] << 8 | s.Raw[5];
        }

        private void WaitCarriageHome()
        {
            var clock = Stopwatch.StartNew();
            while (true)
            {
                var s = ReadStatus();
                if (s.Ready && (s.Raw[4] << 8 | s.Raw[5]) == 0) return;
                if (s.Failed) throw new ScannerException($"Errore durante il ritorno del carrello (stato {s}).");
                if (clock.Elapsed > MoveTimeout) throw new ScannerException($"Il carrello non è tornato a casa (stato {s}).");
                Thread.Sleep(50);
            }
        }

        // ---- Helpers ---------------------------------------------------------------------------------

        private static byte[] Slice(byte[] b, int offset, int count)
        {
            var r = new byte[count];
            Buffer.BlockCopy(b, offset, r, 0, count);
            return r;
        }

        private static byte[] Le24(uint v) => new[] { (byte)v, (byte)(v >> 8), (byte)(v >> 16) };

        public static string Hex(byte[] b) => BitConverter.ToString(b).Replace("-", "").ToLowerInvariant();

        public void Dispose() => _transport.Dispose();
    }

    public sealed class InitResult
    {
        public bool FirmwareLoaded { get; set; }
        public string PreviousVersion { get; set; }
        public string FirmwareVersion { get; set; }
        public byte ModelFlag { get; set; }
    }
}
