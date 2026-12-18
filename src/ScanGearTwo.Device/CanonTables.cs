using System;
using System.IO;

namespace ScanGearTwo.Device
{
    /// <summary>
    /// Configuration tables read at run time from Canon's CNQL3203.DLL (x64, sha256 4a432373…c49b): motor
    /// acceleration curves, timing-generator blocks and the exposure table. They are Canon's data and are
    /// never copied into ScanGearTwo. Addresses are virtual addresses of that exact DLL.
    /// </summary>
    public sealed class CanonTables
    {
        private const int CurveLength = 0x600;

        private readonly byte[] _image;
        private readonly ulong _imageBase;
        private readonly (uint va, uint size, uint raw)[] _sections;

        public CanonTables(string dllPath)
        {
            _image = File.ReadAllBytes(dllPath);
            Path = dllPath;
            int pe = BitConverter.ToInt32(_image, 0x3C);
            if (BitConverter.ToUInt32(_image, pe) != 0x00004550 || BitConverter.ToUInt16(_image, pe + 24) != 0x20B)
                throw new InvalidDataException($"{dllPath}: non è una DLL PE a 64 bit.");
            int count = BitConverter.ToUInt16(_image, pe + 6);
            int optSize = BitConverter.ToUInt16(_image, pe + 20);
            _imageBase = BitConverter.ToUInt64(_image, pe + 24 + 24);
            _sections = new (uint, uint, uint)[count];
            for (int i = 0; i < count; i++)
            {
                int o = pe + 24 + optSize + i * 40;
                uint vsize = BitConverter.ToUInt32(_image, o + 8), va = BitConverter.ToUInt32(_image, o + 12);
                uint rsize = BitConverter.ToUInt32(_image, o + 16), raw = BitConverter.ToUInt32(_image, o + 20);
                _sections[i] = (va, Math.Max(vsize, rsize), raw);
            }
        }

        public string Path { get; }

        public byte[] Read(ulong address, int count)
        {
            ulong rva = address - _imageBase;
            foreach (var (va, size, raw) in _sections)
                if (rva >= va && rva < va + size)
                {
                    var r = new byte[count];
                    Buffer.BlockCopy(_image, (int)(raw + rva - va), r, 0, count);
                    return r;
                }
            throw new ArgumentOutOfRangeException(nameof(address), $"0x{address:X} fuori dalla DLL");
        }

        /// <summary>
        /// Raw acceleration table (one period per motor pulse) for a motor step of 0.5, 1 or 2. The "double
        /// rate" variant is used up to 800 dpi. Step 2 tables are twice as long.
        /// </summary>
        public ushort[] Acceleration(double step, bool doubleRate)
        {
            ulong hi, lo;
            if (step == 0.5) (hi, lo) = doubleRate ? (0x43F760UL, 0x43FD60UL) : (0x43EB60UL, 0x43F160UL);
            else if (step == 1.0) (hi, lo) = doubleRate ? (0x43A360UL, 0x43A960UL) : (0x43AF60UL, 0x43B560UL);
            else if (step == 2.0) (hi, lo) = doubleRate ? (0x43D360UL, 0x43DF60UL) : (0x43BB60UL, 0x43C760UL);
            else throw new ArgumentOutOfRangeException(nameof(step));
            int span = step == 2.0 ? 2 * CurveLength : CurveLength;
            byte[] h = Read(hi, span), l = Read(lo, span);
            var acc = new ushort[span];
            for (int i = 0; i < span; i++) acc[i] = (ushort)(h[i] << 8 | l[i]);
            return acc;
        }

        public enum TimingBlock { DoubleRate, Normal, Ccd3200 }

        /// <summary>The 59 bytes copied to offset 0x3000 of the motor table.</summary>
        public byte[] Timing(TimingBlock kind)
        {
            ulong a = kind == TimingBlock.DoubleRate ? 0x43A298UL : kind == TimingBlock.Normal ? 0x43A2D8UL : 0x43A318UL;
            return Read(a, 0x3B);
        }

        /// <summary>
        /// One record of the exposure table at 0x441060 (39 rows of 3 records). The exposure stored there is a
        /// placeholder: the driver replaces it with the ini value (see <see cref="ExposureRecord"/>).
        /// </summary>
        public ExposureRecord Exposure(int row, int record)
        {
            if (row < 0 || row > 38 || record < 0 || record > 2) throw new ArgumentOutOfRangeException(nameof(row));
            var b = Read(0x441060UL + (ulong)(row * 0x68 + record * 32), 32);
            var tail = Read(0x441060UL + (ulong)(row * 0x68 + 0x60), 2);
            return new ExposureRecord
            {
                ExposureMs = BitConverter.ToDouble(b, 0),
                A = BitConverter.ToUInt16(b, 8),
                Int = BitConverter.ToUInt16(b, 10),
                Step = BitConverter.ToDouble(b, 16),
                D8 = BitConverter.ToUInt16(b, 24),
                Dpi = BitConverter.ToUInt16(b, 26),
                CcdMode = BitConverter.ToUInt16(b, 28),
                A16 = BitConverter.ToUInt16(tail, 0),
            };
        }
    }

    public sealed class ExposureRecord
    {
        public double ExposureMs { get; set; }
        public int A { get; set; }
        public int Int { get; set; }
        public double Step { get; set; }
        public int D8 { get; set; }
        public int Dpi { get; set; }
        public int CcdMode { get; set; }

        /// <summary>Row tail, used instead of <see cref="A"/> for 16-bit reads.</summary>
        public int A16 { get; set; }
    }
}
