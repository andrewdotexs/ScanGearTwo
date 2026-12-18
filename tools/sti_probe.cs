// Repeats, from a 32-bit process, the STI steps SCANINTF.DLL performs under WOW64
// (FUN_10007b40): StiCreateInstance -> GetDeviceList -> CreateDevice(BOTH) -> LockDevice(2000).
// Build: C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe /platform:x86 /out:sti_probe.exe sti_probe.cs
using System;
using System.Runtime.InteropServices;

static class StiProbe
{
    [DllImport("sti.dll", CharSet = CharSet.Unicode)]
    static extern int StiCreateInstanceW(IntPtr hinst, uint ver, out IntPtr sti, IntPtr outer);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int GetDeviceListFn(IntPtr self, uint type, uint flags, out uint count, out IntPtr buf);
    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)]
    delegate int CreateDeviceFn(IntPtr self, string name, uint mode, out IntPtr dev, IntPtr outer);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int OneArgFn(IntPtr self, uint arg);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int NoArgFn(IntPtr self);

    static T Slot<T>(IntPtr obj, int index)
    {
        IntPtr vtbl = Marshal.ReadIntPtr(obj);
        return (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(vtbl, index * IntPtr.Size), typeof(T));
    }

    static string Str(IntPtr p) { return p == IntPtr.Zero ? "(null)" : Marshal.PtrToStringUni(p); }

    static int Main()
    {
        Console.WriteLine("Process is {0}-bit", IntPtr.Size * 8);
        IntPtr sti;
        int hr = StiCreateInstanceW(Marshal.GetHINSTANCE(typeof(StiProbe).Module), 0x01000002, out sti, IntPtr.Zero);
        Console.WriteLine("StiCreateInstanceW hr=0x{0:X8}", hr);
        if (hr < 0) return 1;

        uint count; IntPtr buf;
        hr = Slot<GetDeviceListFn>(sti, 4)(sti, 0, 0, out count, out buf);  // IStillImage::GetDeviceList
        Console.WriteLine("GetDeviceList hr=0x{0:X8} count={1}", hr, count);
        if (hr < 0) return 1;

        const int Size = 0x124;  // sizeof(STI_DEVICE_INFORMATIONW) on x86, as checked by SCANINTF
        string target = null;
        for (int i = 0; i < count; i++)
        {
            IntPtr e = buf + i * Size;
            string name = Marshal.PtrToStringUni(e + 8);
            string desc = Str(Marshal.ReadIntPtr(e, 0x114));
            Console.WriteLine("  [{0}] dwSize=0x{1:X} type=0x{2:X8} name={3} vendor={4} desc={5} port={6} local={7}",
                i, Marshal.ReadInt32(e), Marshal.ReadInt32(e, 4), name, Str(Marshal.ReadIntPtr(e, 0x110)), desc,
                Str(Marshal.ReadIntPtr(e, 0x118)), Str(Marshal.ReadIntPtr(e, 0x120)));
            if (desc.Contains("4200F")) target = name;
        }
        if (target == null) { Console.WriteLine("No CanoScan 4200F in the STI list"); return 1; }

        IntPtr dev;
        hr = Slot<CreateDeviceFn>(sti, 6)(sti, target, 3, out dev, IntPtr.Zero);  // IStillImage::CreateDevice
        Console.WriteLine("CreateDevice({0}) hr=0x{1:X8}", target, hr);
        if (hr < 0) return 1;

        hr = Slot<OneArgFn>(dev, 10)(dev, 2000);  // IStiDevice::LockDevice
        Console.WriteLine("LockDevice hr=0x{0:X8}", hr);
        if (hr >= 0)
            Console.WriteLine("UnLockDevice hr=0x{0:X8}", Slot<NoArgFn>(dev, 11)(dev));
        Slot<NoArgFn>(dev, 2)(dev);
        Slot<NoArgFn>(sti, 2)(sti);
        return 0;
    }
}
