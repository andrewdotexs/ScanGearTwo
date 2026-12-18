using System;

namespace ScanGearTwo.Device
{
    /// <summary>The 8 bytes returned by command 0x40.</summary>
    public sealed class ScannerStatus
    {
        public ScannerStatus(byte[] raw)
        {
            if (raw == null || raw.Length != 8)
                throw new ScannerException($"Lo stato 0x40 deve essere di 8 byte, ricevuti {raw?.Length ?? 0}.");
            Raw = raw;
        }

        public byte[] Raw { get; }

        /// <summary>Byte 0 = 0: ready for the next command.</summary>
        public bool Ready => Raw[0] == 0;

        /// <summary>Byte 0 = 0x40: the scanner rejected the last command.</summary>
        public bool Failed => Raw[0] == 0x40;

        /// <summary>Byte 7 = 0xAA once Canon's firmware runs; 0 while the boot ROM answers.</summary>
        public bool FirmwareRunning => Raw[7] == 0xAA;

        public override string ToString() => BitConverter.ToString(Raw).Replace("-", " ");
    }

    public sealed class ScannerException : Exception
    {
        public ScannerException(string message) : base(message) { }
    }
}
