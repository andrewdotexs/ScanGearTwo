using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using static ScanGearTwo.Usb.NativeMethods;

namespace ScanGearTwo.Usb
{
    /// <summary>
    /// Transport through WinUSB, Microsoft's generic USB driver: the definitive one (decision 3). The Canon driver and
    /// stisvc are out of the way, so nobody else talks to the scanner during a read. The wire is the same as with
    /// usbscan: vendor requests 0x40 / 0xC0 with wValue = command and wIndex = index, bRequest 0x0C for one byte and
    /// 0x04 otherwise (the rule of usbscan.sys, docs/re-note.md), bulk OUT 0x02 and bulk IN 0x81.
    /// </summary>
    public sealed unsafe class WinUsbTransport : OverlappedTransport
    {
        private const byte PipeOut = 0x02, PipeIn = 0x81;

        private readonly SafeFileHandle _device;
        private readonly IntPtr _iface;

        private WinUsbTransport(SafeFileHandle device, IntPtr iface)
        {
            _device = device;
            _iface = iface;
        }

        /// <summary>
        /// Opens the scanner if WinUSB is its driver. It is found through the USB device interface, which exists
        /// whatever the driver; with the Canon driver (usbscan) WinUsb_Initialize fails and so does this.
        /// </summary>
        public static WinUsbTransport Open(ushort vendorId = UsbscanTransport.CanonVendorId,
            ushort productId = UsbscanTransport.CanoScan4200FProductId)
        {
            string id = $"vid_{vendorId:x4}&pid_{productId:x4}";
            var paths = DevicePaths(GUID_DEVINTERFACE_USB_DEVICE).FindAll(p => p.ToLowerInvariant().Contains(id));
            if (paths.Count == 0)
                throw new InvalidOperationException($"Nessuno scanner {vendorId:X4}:{productId:X4} collegato.");

            string reason = null;
            foreach (string path in paths)
            {
                var h = CreateFile(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero,
                    OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL | FILE_FLAG_OVERLAPPED, IntPtr.Zero);
                if (h.IsInvalid)
                {
                    reason = new Win32Exception(Marshal.GetLastWin32Error()).Message;
                    continue;
                }
                if (!WinUsb_Initialize(h, out IntPtr iface))
                {
                    reason = "il driver dello scanner non è WinUSB (" + new Win32Exception(Marshal.GetLastWin32Error()).Message + ")";
                    h.Dispose();
                    continue;
                }
                var t = new WinUsbTransport(h, iface);
                try
                {
                    var d = t.DeviceDescriptor();
                    ushort U16(int o) => (ushort)(d[o] | d[o + 1] << 8);
                    t.Identity = new DeviceIdentity(U16(8), U16(10), U16(12), path);
                    return t;
                }
                catch
                {
                    t.Dispose();
                    throw;
                }
            }
            throw new InvalidOperationException($"Scanner {vendorId:X4}:{productId:X4} non apribile con WinUSB: {reason}.");
        }

        private static List<string> DevicePaths(Guid guid)
        {
            var paths = new List<string>();
            IntPtr set = SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (set == new IntPtr(-1)) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                var data = new SP_DEVICE_INTERFACE_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
                for (uint i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref data); i++)
                {
                    SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out uint size, IntPtr.Zero);
                    IntPtr detail = Marshal.AllocHGlobal((int)size);
                    try
                    {
                        Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);   // cbSize of the fixed part
                        if (SetupDiGetDeviceInterfaceDetail(set, ref data, detail, size, out _, IntPtr.Zero))
                            paths.Add(Marshal.PtrToStringUni(detail + 4));
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(detail);
                    }
                }
            }
            finally
            {
                SetupDiDestroyDeviceInfoList(set);
            }
            return paths;
        }

        private byte[] DeviceDescriptor()
        {
            var d = new byte[18];
            fixed (byte* p = d)
                if (!WinUsb_GetDescriptor(_iface, USB_DEVICE_DESCRIPTOR_TYPE, 0, 0, p, (uint)d.Length, out uint n) || n != d.Length)
                    throw new Win32Exception(Marshal.GetLastWin32Error());
            return d;
        }

        private int Control(byte requestType, ushort request, ushort index, byte[] data)
        {
            var setup = new WINUSB_SETUP_PACKET
            {
                RequestType = requestType,
                Request = (byte)(data.Length == 1 ? 0x0C : 0x04),
                Value = request,
                Index = index,
                Length = (ushort)data.Length,
            };
            var ov = NewOverlapped();
            try
            {
                fixed (byte* p = data)
                    return Complete(WinUsb_ControlTransfer(_iface, setup, p, (uint)data.Length, IntPtr.Zero, ov), ov, ControlTimeout);
            }
            finally
            {
                Marshal.FreeHGlobal((IntPtr)ov);
            }
        }

        public override void ControlWrite(ushort request, ushort index, byte[] data)
        {
            if (data == null || data.Length == 0) throw new ArgumentException("Serve almeno un byte.", nameof(data));
            int n = Control(0x40, request, index, data);
            if (n != data.Length) throw new System.IO.IOException($"Controllo {request:X2}: scritti {n} byte su {data.Length}");
        }

        public override byte[] ControlRead(ushort request, ushort index, int length)
        {
            var data = new byte[length];
            int n = Control(0xC0, request, index, data);
            if (n != length) Array.Resize(ref data, n);
            return data;
        }

        protected override bool StartBulkWrite(byte* buffer, uint count, NativeOverlapped* ov) =>
            WinUsb_WritePipe(_iface, PipeOut, buffer, count, IntPtr.Zero, ov);

        protected override bool StartBulkRead(byte* buffer, uint count, NativeOverlapped* ov) =>
            WinUsb_ReadPipe(_iface, PipeIn, buffer, count, IntPtr.Zero, ov);

        protected override bool GetResult(NativeOverlapped* ov, out uint transferred, bool wait) =>
            WinUsb_GetOverlappedResult(_iface, ov, out transferred, wait);

        protected override void Cancel(NativeOverlapped* ov) => CancelIoEx(_device, ov);

        public override void Dispose()
        {
            WinUsb_Free(_iface);
            _device.Dispose();
            base.Dispose();
        }
    }
}
