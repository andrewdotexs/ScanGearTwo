using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using static ScanGearTwo.Usb.NativeMethods;

namespace ScanGearTwo.Usb
{
    /// <summary>
    /// Transport through usbscan.sys (\\.\usbscanN), the kernel driver the Canon INF installs. Uses the same
    /// IOCTLs as the Canon driver, so it works while the Canon driver stays installed as the oracle.
    /// usbscan picks bRequest itself: 0x0C for one byte, 0x04 otherwise.
    /// </summary>
    public sealed unsafe class UsbscanTransport : OverlappedTransport
    {
        public const ushort CanonVendorId = 0x04A9;
        public const ushort CanoScan4200FProductId = 0x221B;

        private const int MaxDevices = 200;

        private readonly SafeFileHandle _handle;

        private UsbscanTransport(SafeFileHandle handle)
        {
            _handle = handle;
        }

        /// <summary>Opens the first \\.\usbscanN whose descriptor matches the given VID/PID.</summary>
        public static UsbscanTransport Open(ushort vendorId = CanonVendorId, ushort productId = CanoScan4200FProductId)
        {
            int lastError = 0;
            for (int n = 0; n < MaxDevices; n++)
            {
                string path = $@"\\.\usbscan{n}";
                var h = CreateFile(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE,
                    IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, IntPtr.Zero);
                if (h.IsInvalid)
                {
                    int e = Marshal.GetLastWin32Error();
                    if (e != 2) lastError = e;   // ERROR_FILE_NOT_FOUND: no device with this number
                    continue;
                }

                var t = new UsbscanTransport(h);
                try
                {
                    var d = t.GetDeviceDescriptor();
                    if (d.usVendorId == vendorId && d.usProductId == productId)
                    {
                        t.Identity = new DeviceIdentity(d.usVendorId, d.usProductId, d.usBcdDevice, path);
                        return t;
                    }
                }
                catch (Win32Exception)
                {
                }
                t.Dispose();
            }

            string hint = lastError == 5 || lastError == 32
                ? " Il dispositivo esiste ma è in uso: fermare il servizio stisvc (Acquisizione di immagini di Windows)."
                : "";
            throw new InvalidOperationException(
                $"Nessuno scanner {vendorId:X4}:{productId:X4} trovato su \\\\.\\usbscan0–{MaxDevices - 1}.{hint}");
        }

        private DEVICE_DESCRIPTOR GetDeviceDescriptor()
        {
            // Canon passes an 8-byte input buffer too; usbscan ignores it.
            DEVICE_DESCRIPTOR inBuf = default, outBuf = default;
            uint size = (uint)sizeof(DEVICE_DESCRIPTOR);
            var ov = NewOverlapped();
            try
            {
                bool ok = DeviceIoControl(_handle, IOCTL_GET_DEVICE_DESCRIPTOR, &inBuf, size, &outBuf, size, out _, ov);
                int n = Complete(ok, ov, ControlTimeout);
                if (n != size) throw new Win32Exception(0, $"IOCTL_GET_DEVICE_DESCRIPTOR ha restituito {n} byte");
                return outBuf;
            }
            finally
            {
                Marshal.FreeHGlobal((IntPtr)ov);
            }
        }

        public override void ControlWrite(ushort request, ushort index, byte[] data)
        {
            if (data == null || data.Length == 0) throw new ArgumentException("Serve almeno un byte.", nameof(data));
            var ov = NewOverlapped();
            try
            {
                fixed (byte* p = data)
                {
                    var block = new IO_BLOCK { uOffset = request, uLength = (uint)data.Length, pbyData = (IntPtr)p, uIndex = index };
                    bool ok = DeviceIoControl(_handle, IOCTL_WRITE_REGISTERS, &block, (uint)sizeof(IO_BLOCK), null, 0, out _, ov);
                    Complete(ok, ov, ControlTimeout);
                }
            }
            finally
            {
                Marshal.FreeHGlobal((IntPtr)ov);
            }
        }

        public override byte[] ControlRead(ushort request, ushort index, int length)
        {
            var data = new byte[length];
            int n;
            var ov = NewOverlapped();
            try
            {
                fixed (byte* p = data)
                {
                    var block = new IO_BLOCK { uOffset = request, uLength = (uint)length, pbyData = (IntPtr)p, uIndex = index };
                    bool ok = DeviceIoControl(_handle, IOCTL_READ_REGISTERS, &block, (uint)sizeof(IO_BLOCK), p, (uint)length, out _, ov);
                    n = Complete(ok, ov, ControlTimeout);
                }
            }
            finally
            {
                Marshal.FreeHGlobal((IntPtr)ov);
            }
            if (n != length) Array.Resize(ref data, n);
            return data;
        }

        protected override bool StartBulkWrite(byte* buffer, uint count, NativeOverlapped* ov) =>
            WriteFile(_handle, buffer, count, IntPtr.Zero, ov);

        protected override bool StartBulkRead(byte* buffer, uint count, NativeOverlapped* ov) =>
            ReadFile(_handle, buffer, count, IntPtr.Zero, ov);

        protected override bool GetResult(NativeOverlapped* ov, out uint transferred, bool wait) =>
            GetOverlappedResult(_handle, ov, out transferred, wait);

        protected override void Cancel(NativeOverlapped* ov) => CancelIoEx(_handle, ov);

        public override void Dispose()
        {
            _handle.Dispose();
            base.Dispose();
        }
    }
}
