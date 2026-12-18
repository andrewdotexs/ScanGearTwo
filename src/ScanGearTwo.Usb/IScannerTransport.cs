using System;

namespace ScanGearTwo.Usb
{
    /// <summary>
    /// Moves bytes to and from the scanner exactly as they go on the wire. It knows nothing about the
    /// protocol: vendor control requests (bmRequestType 0x40 / 0xC0, wValue = request, wIndex = index),
    /// bulk OUT 0x02 and bulk IN 0x81.
    /// </summary>
    public interface IScannerTransport : IDisposable
    {
        /// <summary>Device identity read when the transport was opened.</summary>
        DeviceIdentity Identity { get; }

        /// <summary>Host-to-device vendor request. <paramref name="data"/> is sent as is (wLength = data.Length).</summary>
        void ControlWrite(ushort request, ushort index, byte[] data);

        /// <summary>Device-to-host vendor request; returns the bytes the device sent.</summary>
        byte[] ControlRead(ushort request, ushort index, int length);

        void BulkWrite(byte[] buffer, int offset, int count, TimeSpan timeout);

        /// <summary>Returns the number of bytes received.</summary>
        int BulkRead(byte[] buffer, int offset, int count, TimeSpan timeout);

        /// <summary>
        /// Reads <paramref name="total"/> bytes from bulk IN keeping <paramref name="depth"/> requests of
        /// <paramref name="chunk"/> bytes always pending, so the device never waits for the host. With one
        /// request at a time the scanner loses a 512-byte packet now and then during a long read.
        /// <paramref name="sink"/> gets every block in order (buffer, byte count); the buffer is reused once it returns,
        /// while the other requests go on, so a read of several GB needs only <paramref name="depth"/> blocks of memory.
        /// </summary>
        void BulkReadStream(long total, int chunk, int depth, TimeSpan timeout, Action<byte[], int> sink);
    }

    public sealed class DeviceIdentity
    {
        public DeviceIdentity(ushort vendorId, ushort productId, ushort bcdDevice, string path)
        {
            VendorId = vendorId;
            ProductId = productId;
            BcdDevice = bcdDevice;
            Path = path;
        }

        public ushort VendorId { get; }
        public ushort ProductId { get; }
        public ushort BcdDevice { get; }
        public string Path { get; }

        public override string ToString() => $"{VendorId:X4}:{ProductId:X4} rev {BcdDevice:X4} ({Path})";
    }
}
