using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace ScanGearTwo.Usb
{
    internal static unsafe class NativeMethods
    {
        public const uint GENERIC_READ = 0x80000000;
        public const uint GENERIC_WRITE = 0x40000000;
        public const uint FILE_SHARE_READ = 1;
        public const uint FILE_SHARE_WRITE = 2;
        public const uint OPEN_EXISTING = 3;
        public const uint FILE_FLAG_OVERLAPPED = 0x40000000;

        public const int ERROR_IO_PENDING = 997;
        public const uint WAIT_OBJECT_0 = 0;
        public const uint WAIT_TIMEOUT = 0x102;

        // usbscan.h: CTL_CODE(FILE_DEVICE_USB_SCAN = 0x8000, IOCTL_INDEX = 0x800 + n, METHOD_BUFFERED, FILE_ANY_ACCESS)
        public const uint IOCTL_READ_REGISTERS = 0x8000200C;
        public const uint IOCTL_WRITE_REGISTERS = 0x80002010;
        public const uint IOCTL_GET_DEVICE_DESCRIPTOR = 0x80002018;

        /// <summary>usbscan.h IO_BLOCK; 24 bytes on x64.</summary>
        [StructLayout(LayoutKind.Sequential)]
        public struct IO_BLOCK
        {
            public uint uOffset;   // wValue
            public uint uLength;   // wLength
            public IntPtr pbyData;
            public uint uIndex;    // wIndex
        }

        /// <summary>usbscan.h DEVICE_DESCRIPTOR (not the USB one).</summary>
        [StructLayout(LayoutKind.Sequential)]
        public struct DEVICE_DESCRIPTOR
        {
            public ushort usVendorId;
            public ushort usProductId;
            public ushort usBcdDevice;
            public ushort usLanguageId;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security,
            uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool DeviceIoControl(SafeFileHandle h, uint code, void* inBuf, uint inSize,
            void* outBuf, uint outSize, out uint returned, NativeOverlapped* overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool ReadFile(SafeFileHandle h, byte* buf, uint size, IntPtr read, NativeOverlapped* overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool WriteFile(SafeFileHandle h, byte* buf, uint size, IntPtr written, NativeOverlapped* overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetOverlappedResult(SafeFileHandle h, NativeOverlapped* overlapped, out uint transferred, bool wait);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CancelIoEx(SafeFileHandle h, NativeOverlapped* overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

        // SetupAPI: device interface paths.
        public const uint DIGCF_PRESENT = 0x02;
        public const uint DIGCF_DEVICEINTERFACE = 0x10;

        /// <summary>GUID_DEVINTERFACE_USB_DEVICE: registered by the hub for every USB device, whatever its driver.</summary>
        public static readonly Guid GUID_DEVINTERFACE_USB_DEVICE = new Guid("A5DCBF10-6530-11D2-901F-00C04FB951ED");

        [StructLayout(LayoutKind.Sequential)]
        public struct SP_DEVICE_INTERFACE_DATA
        {
            public uint cbSize;
            public Guid InterfaceClassGuid;
            public uint Flags;
            public IntPtr Reserved;
        }

        [DllImport("setupapi.dll", SetLastError = true)]
        public static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr parent, uint flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        public static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devInfo, ref Guid classGuid, uint index,
            ref SP_DEVICE_INTERFACE_DATA data);

        /// <summary>The detail is SP_DEVICE_INTERFACE_DETAIL_DATA_W: cbSize (8 on x64), then the path.</summary>
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail,
            uint size, out uint required, IntPtr devInfo);

        [DllImport("setupapi.dll", SetLastError = true)]
        public static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        // WinUSB.
        public const uint FILE_ATTRIBUTE_NORMAL = 0x80;
        public const byte USB_DEVICE_DESCRIPTOR_TYPE = 1;

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        public struct WINUSB_SETUP_PACKET
        {
            public byte RequestType;
            public byte Request;
            public ushort Value;
            public ushort Index;
            public ushort Length;
        }

        [DllImport("winusb.dll", SetLastError = true)]
        public static extern bool WinUsb_Initialize(SafeFileHandle device, out IntPtr iface);

        [DllImport("winusb.dll", SetLastError = true)]
        public static extern bool WinUsb_Free(IntPtr iface);

        [DllImport("winusb.dll", SetLastError = true)]
        public static extern bool WinUsb_GetDescriptor(IntPtr iface, byte type, byte index, ushort languageId, byte* buffer,
            uint length, out uint transferred);

        [DllImport("winusb.dll", SetLastError = true)]
        public static extern bool WinUsb_ControlTransfer(IntPtr iface, WINUSB_SETUP_PACKET setup, byte* buffer, uint length,
            IntPtr transferred, NativeOverlapped* overlapped);

        [DllImport("winusb.dll", SetLastError = true)]
        public static extern bool WinUsb_ReadPipe(IntPtr iface, byte pipe, byte* buffer, uint length, IntPtr transferred,
            NativeOverlapped* overlapped);

        [DllImport("winusb.dll", SetLastError = true)]
        public static extern bool WinUsb_WritePipe(IntPtr iface, byte pipe, byte* buffer, uint length, IntPtr transferred,
            NativeOverlapped* overlapped);

        [DllImport("winusb.dll", SetLastError = true)]
        public static extern bool WinUsb_GetOverlappedResult(IntPtr iface, NativeOverlapped* overlapped, out uint transferred, bool wait);

        [DllImport("winusb.dll", SetLastError = true)]
        public static extern bool WinUsb_AbortPipe(IntPtr iface, byte pipe);
    }
}
